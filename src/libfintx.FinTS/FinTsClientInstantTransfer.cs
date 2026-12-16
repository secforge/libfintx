#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using libfintx.FinTS.Data;

namespace libfintx.FinTS
{
    /// <summary>Outcome of an instant transfer: the bank's answer, the name check (if any), and how it ended.</summary>
    public sealed class InstantTransferOutcome
    {
        public HBCIDialogResult Result { get; }
        public VopResult? Verification { get; }
        /// <summary>The person declined after seeing the name check; no order was authorised.</summary>
        public bool Declined { get; }
        /// <summary>The bank executed the order without a TAN (3076 / 0020 on the order message, VOP E.8.1 point 2).</summary>
        public bool ExecutedWithoutTan { get; }
        /// <summary>The name check did not finish (no VOP-ID after polling): nothing was authorised.</summary>
        public bool VerificationIncomplete { get; }
        /// <summary>The bank's order identification (HIIPZ): the order was accepted for execution.</summary>
        public string? OrderId { get; }

        public InstantTransferOutcome(HBCIDialogResult result, VopResult? verification, bool declined,
            bool executedWithoutTan = false, bool verificationIncomplete = false, string? orderId = null)
        {
            OrderId = orderId ?? FinTsClient.InstantOrderId(result.RawData);
            Result = result;
            Verification = verification;
            Declined = declined;
            ExecutedWithoutTan = executedWithoutTan;
            VerificationIncomplete = verificationIncomplete;
        }
    }

    public partial class FinTsClient
    {
        /// <summary>
        /// Whether the bank wants the person's explicit consent (HKVPA with the order again) before a TAN: 3945 voids the
        /// challenge sent with the check (close/no match, not applicable — or even a match); 3091 says the TAN alone
        /// suffices. Without either, a challenge (0030/decoupled) means TAN only, none means consent first (VOP E.8.1).
        /// </summary>
        public static bool ConsentRequired(System.Collections.Generic.IReadOnlyCollection<string> codes, bool challengeSent) =>
            codes.Contains("3945") || (!codes.Contains("3091") && !challengeSent);

        /// <summary>Set once a message carrying the order (HKIPZ) has been handed over: from then on it may be executed.</summary>
        public bool InstantOrderSubmitted { get; internal set; }

        /// <summary>
        /// How long to poll (HKVPP) for one name check result; the bank tells how long to wait in between. hbci4java (GVVoP) polls
        /// without limit; a collective of 8 payees at the Kreissparkasse was still "3093 Namensabgleich ist noch in Bearbeitung"
        /// after 20 polls in one minute (2026-12-16), so the limit is time, generous but finite.
        /// </summary>
        private static readonly TimeSpan MaxVopPolling = TimeSpan.FromMinutes(5);

        /// <summary>
        /// SEPA instant transfer (HKIPZ) with the payee name check where the bank requires it (HIVPPS):
        /// <list type="number">
        /// <item>HKVPP + HKIPZ + HKTAN(4); a pending result is polled with HKVPP alone.</item>
        /// <item><paramref name="onVerification"/> shows the result; its second argument says whether the bank needs
        /// the person's consent (3945, or no challenge without 3091). Returning false ends without an order.</item>
        /// <item>With consent required: HKVPA(VOP-ID) + the same HKIPZ + HKTAN(4) again.</item>
        /// <item>The TAN through <paramref name="tanDialog"/> (HKTAN process 2).</item>
        /// </list>
        /// The flow follows the return codes, not the result ("FinTS 3.0 Messages – Geschäftsvorfälle VOP" V1.02, E.8.1).
        /// Nothing is ever sent twice without the person: no retry after an error.
        /// </summary>
        public async Task<InstantTransferOutcome> InstantTransfer(TANDialog tanDialog,
            Func<VopResult, bool, Task<bool>> onVerification, string receiverName, string receiverIban, string receiverBic,
            decimal amount, string purpose, string hirms)
        {
            InstantOrderSubmitted = false;
            var result = await InitializeConnection();
            if (result.HasError)
                return new InstantTransferOutcome(result, null, false);

            result = await ProcessSCA(result, tanDialog, true);
            if (!result.IsSuccess)
                return new InstantTransferOutcome(result, null, false);

            if (!string.IsNullOrEmpty(hirms))
                HIRMS = hirms;

            // One pain.001 for the whole conversation: the confirmation must resend exactly the checked order.
            var xml = HKIPZ.CreatePain(this, receiverName, receiverIban, receiverBic, amount, purpose);
            return await InstantOrder(tanDialog, onVerification, "HKIPZ", vop => HKIPZ.Init_HKIPZ(this, xml, vop), queryStatus: true);
        }

        /// <summary>
        /// SEPA collective instant transfer (HKIPM): the flow of <see cref="InstantTransfer"/> — one name check for all
        /// <paramref name="items"/> (each item's result in <see cref="VopResult.Items"/>), consent when the bank asks for it,
        /// one TAN. Without a status query: the collective order's identification is not read (the debit comes with the sync).
        /// </summary>
        public async Task<InstantTransferOutcome> InstantCollectiveTransfer(TANDialog tanDialog,
            Func<VopResult, bool, Task<bool>> onVerification, System.Collections.Generic.IReadOnlyList<libfintx.Sepa.CollectiveItem> items,
            string hirms)
        {
            InstantOrderSubmitted = false;
            var result = await InitializeConnection();
            if (result.HasError)
                return new InstantTransferOutcome(result, null, false);

            result = await ProcessSCA(result, tanDialog, true);
            if (!result.IsSuccess)
                return new InstantTransferOutcome(result, null, false);

            if (!string.IsNullOrEmpty(hirms))
                HIRMS = hirms;

            var xml = HKIPM.CreatePain(this, items);
            var total = items.Sum(i => i.Amount);
            return await InstantOrder(tanDialog, onVerification, "HKIPM", vop => HKIPM.Init_HKIPM(this, xml, total, vop), queryStatus: false);
        }

        /// <summary>The name check, consent, TAN and (for HKIPZ) status queries of an instant order, after the dialog is open.</summary>
        private async Task<InstantTransferOutcome> InstantOrder(TANDialog tanDialog, Func<VopResult, bool, Task<bool>> onVerification,
            string order, Func<VopStep, Task<string>> send, bool queryStatus)
        {
            var parameters = VopParameters.FromBpd(BPD?.Raw);
            var check = parameters != null && parameters.Requires(order) ? VopStep.Check(parameters.ReportDescriptor) : VopStep.None;

            var raw = await send(check);
            HBCIDialogResult result = new HBCIDialogResult(Parse_BankCode(raw), raw);
            if (result.HasError)
                return new InstantTransferOutcome(result, VopResult.Parse(raw), false);
            if (ExecutedWithoutTan(result))
                return new InstantTransferOutcome(result, VopResult.Parse(raw), false, executedWithoutTan: true);

            VopResult? verification = null;
            // Without an HIVPP the bank processed the order as if no HKVPP had been sent (VOP C.10.7.1.1): TAN as usual.
            if (check != VopStep.None && VopResult.Parse(raw) is { } first)
            {
                verification = first;
                var polled = false;
                var pollingUntil = DateTime.UtcNow + MaxVopPolling;
                while (verification.VopId == null && verification.PollingId != null && DateTime.UtcNow < pollingUntil)
                {
                    polled = true;
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, verification.WaitSeconds ?? 2)));
                    // The restart point of the last answer's 3040 goes back with the polling id (9210 without it, 2026-12-11).
                    raw = await HKIPZ.Init_HKVPP_Poll(this, parameters!.ReportDescriptor, verification.PollingId, VopResult.RestartPoint(raw));
                    result = new HBCIDialogResult(Parse_BankCode(raw), raw);
                    if (result.HasError)
                        return new InstantTransferOutcome(result, VopResult.Parse(raw) ?? verification, false);
                    verification = VopResult.Parse(raw) is { } next ? VopResult.Combine(verification, next) : verification;
                }
                if (verification.VopId == null)
                    return new InstantTransferOutcome(result, verification, false, verificationIncomplete: true);

                var codes = result.Messages.Select(m => m.Code).ToList();
                // After polling the challenge of the first message is gone: the order goes again with HKVPA (E.8.1 point 5).
                var resend = polled || ConsentRequired(codes, result.IsSCARequired);
                var ask = ConsentRequired(codes, result.IsSCARequired) || (polled && verification.Match != VopMatch.Match);
                if (!await onVerification(verification, ask))
                    return new InstantTransferOutcome(result, verification, true);

                if (resend)
                {
                    raw = await send(VopStep.Confirm(verification.VopId));
                    result = new HBCIDialogResult(Parse_BankCode(raw), raw);
                    if (result.HasError)
                        return new InstantTransferOutcome(result, verification, false);
                    if (ExecutedWithoutTan(result))
                        return new InstantTransferOutcome(result, verification, false, executedWithoutTan: true);
                }
            }

            result = await ProcessSCA(result, tanDialog);

            // Accepted but not confirmed as executed (0010, or 3045): ask for the status until the bank says executed or
            // failed — an instant transfer settles within seconds. HKIPS needs no TAN; it only reads.
            var orderId = InstantOrderId(result.RawData);
            for (var queries = 0; queryStatus && orderId != null && !result.HasError && !InstantStatusFinal(result) && queries < MaxStatusQueries; queries++)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                var status = await HKIPZ.Init_HKIPS(this, orderId);
                result = new HBCIDialogResult(Parse_BankCode(status), status);
            }
            return new InstantTransferOutcome(result, verification, false, orderId: orderId);
        }

        /// <summary>Most status queries (HKIPS) after an accepted instant transfer, two seconds apart.</summary>
        private const int MaxStatusQueries = 5;

        /// <summary>Whether a bank answer settles an instant transfer: executed (0020) or an error; 3045 means ask again.</summary>
        public static bool InstantStatusFinal(HBCIDialogResult result)
        {
            var codes = result.Messages.Select(m => m.Code).ToList();
            return !codes.Contains("3045") && (codes.Contains("0020") || codes.Any(c => c.StartsWith("9", StringComparison.Ordinal)));
        }

        /// <summary>The order identification of an accepted instant transfer (HIIPZ, first data element), or null.</summary>
        public static string? InstantOrderId(string? message)
        {
            if (string.IsNullOrEmpty(message))
                return null;
            var segment = Data.FinTsTokens.Parse(message).FirstOrDefault(s => s.Count > 1 && s[0].Count > 0 && s[0][0] == "HIIPZ");
            var id = segment?[1].FirstOrDefault();
            return string.IsNullOrWhiteSpace(id) ? null : id;
        }

        /// <summary>
        /// The bank executed the order without a challenge (VOP E.8.1 point 2): 3091 (no HKVPA needed) together with
        /// 3076 (no SCA needed), no 3945 and no TAN request. 3076 alone is not enough — the Kreissparkasse sends it on
        /// the HKTAN of a no-match check together with 3945 ("Freigabe kann nicht erteilt werden"); 0020 may be the
        /// check's own answer.
        /// </summary>
        public static bool ExecutedWithoutTan(HBCIDialogResult result)
        {
            var codes = result.Messages.Select(m => m.Code).ToList();
            return !result.IsSCARequired && codes.Contains("3091") && codes.Contains("3076") && !codes.Contains("3945");
        }
    }
}
