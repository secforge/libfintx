#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using libfintx.FinTS.Data;

namespace libfintx.FinTS
{
    /// <summary>
    /// What the status queries (HKIPS) after an accepted instant order found. Only <see cref="Executed"/> and <see cref="Failed"/> settle
    /// the order; everything else leaves it as the order's own answer left it.
    /// </summary>
    public enum InstantStatus
    {
        /// <summary>The bank has not decided yet (3045, or no clear answer): ask again.</summary>
        Pending,
        /// <summary>The bank says executed (0020 without 3045, no error, no reason for non-execution).</summary>
        Executed,
        /// <summary>The bank says not executed: HIIPS carries a reason for non-execution (ccode).</summary>
        Failed,
        /// <summary>The status query itself failed (9xxx without a reason for non-execution, transport error): says nothing about the order.</summary>
        QueryFailed,
        /// <summary>The queries were stopped (the person closed the window) before the bank decided.</summary>
        Cancelled
    }

    /// <summary>One status answer (HIIPS, CR0482): how it is read, and what the bank said.</summary>
    public sealed class InstantStatusAnswer
    {
        public InstantStatus Status { get; }
        /// <summary>HIIPS "orderstatus" (code 1–9), as the bank sent it; not interpreted.</summary>
        public string? OrderStatus { get; }
        /// <summary>HIIPS "ccode": the reason for non-execution (code 1–4), when the order was not executed.</summary>
        public string? CancellationCode { get; }
        /// <summary>The bank's return codes and texts of the answer, or the error.</summary>
        public string Message { get; }

        public InstantStatusAnswer(InstantStatus status, string? orderStatus, string? cancellationCode, string message)
        {
            Status = status;
            OrderStatus = orderStatus;
            CancellationCode = cancellationCode;
            Message = message;
        }
    }

    /// <summary>How an instant order's status is watched after the bank accepted it.</summary>
    public sealed class InstantStatusWatch
    {
        /// <summary>The bank accepted the order and gave its identification: called once, before the first status query.</summary>
        public Func<string, Task>? Accepted { get; set; }
        /// <summary>Called before each status query with its number (1, 2, …).</summary>
        public Func<int, Task>? Querying { get; set; }
        /// <summary>Stops the queries (the person closed the window): the order stays as its own answer left it.</summary>
        public CancellationToken Cancellation { get; set; }
    }

    /// <summary>Outcome of an instant transfer: the bank's answer, the name check (if any), and how it ended.</summary>
    public sealed class InstantTransferOutcome
    {
        /// <summary>The order's own answer (after the TAN); a status query never replaces it.</summary>
        public HBCIDialogResult Result { get; }
        public VopResult? Verification { get; }
        /// <summary>The person declined after seeing the name check; no order was authorised.</summary>
        public bool Declined { get; }
        /// <summary>The bank executed the order without a TAN (3076 / 0020 on the order message, VOP E.8.1 point 2).</summary>
        public bool ExecutedWithoutTan { get; }
        /// <summary>The name check did not finish (no VOP-ID after polling): nothing was authorised.</summary>
        public bool VerificationIncomplete { get; }
        /// <summary>The bank's order identification (HIIPZ or HIIPM): the order was accepted for execution.</summary>
        public string? OrderId { get; }
        /// <summary>What the status queries found; null when none was sent (the order's answer was final, or no order id).</summary>
        public InstantStatusAnswer? Status { get; }
        /// <summary>How many status queries (HKIPS) were sent.</summary>
        public int StatusQueries { get; }
        /// <summary>The last status answer, if one came.</summary>
        public HBCIDialogResult? StatusResult { get; }
        /// <summary>The status query itself failed: nothing is known beyond the order's own answer.</summary>
        public bool StatusQueryFailed => Status?.Status == InstantStatus.QueryFailed;

        public InstantTransferOutcome(HBCIDialogResult result, VopResult? verification, bool declined,
            bool executedWithoutTan = false, bool verificationIncomplete = false, string? orderId = null,
            InstantStatusAnswer? status = null, int statusQueries = 0, HBCIDialogResult? statusResult = null)
        {
            OrderId = orderId ?? FinTsClient.InstantOrderId(result.RawData);
            Result = result;
            Verification = verification;
            Declined = declined;
            ExecutedWithoutTan = executedWithoutTan;
            VerificationIncomplete = verificationIncomplete;
            Status = status;
            StatusQueries = statusQueries;
            StatusResult = statusResult;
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
            decimal amount, string purpose, string hirms, InstantStatusWatch? watch = null)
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
            return await InstantOrder(tanDialog, onVerification, "HKIPZ", vop => HKIPZ.Init_HKIPZ(this, xml, vop), watch);
        }

        /// <summary>
        /// SEPA collective instant transfer (HKIPM): the flow of <see cref="InstantTransfer"/> — one name check for all
        /// <paramref name="items"/> (each item's result in <see cref="VopResult.Items"/>), consent when the bank asks for it,
        /// one TAN, then status queries for the order identification of HIIPM as for a single transfer (Steffen, 2026-12-16: an 8-payee
        /// salary collective ended "unknown" with only 0010 although the bank had returned HIIPM with an identification).
        /// </summary>
        public async Task<InstantTransferOutcome> InstantCollectiveTransfer(TANDialog tanDialog,
            Func<VopResult, bool, Task<bool>> onVerification, System.Collections.Generic.IReadOnlyList<libfintx.Sepa.CollectiveItem> items,
            string hirms, InstantStatusWatch? watch = null)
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
            return await InstantOrder(tanDialog, onVerification, "HKIPM", vop => HKIPM.Init_HKIPM(this, xml, total, vop), watch);
        }

        /// <summary>The name check, consent, TAN and status queries of an instant order, after the dialog is open.</summary>
        private async Task<InstantTransferOutcome> InstantOrder(TANDialog tanDialog, Func<VopResult, bool, Task<bool>> onVerification,
            string order, Func<VopStep, Task<string>> send, InstantStatusWatch? watch)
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

            // Accepted but not confirmed as executed (0010, or 3045): ask for the status (HKIPS: no TAN, read only) until the bank says
            // executed or failed, or the person stops it — without a count limit (Steffen, 2026-12-16: "unendlich lange, bis erledigt
            // oder der Benutzer abbricht"). hbci4java (GVInstUebSEPAStatus) sends the same query and reads orderid, orderstatus, ccode.
            var orderId = InstantOrderId(result.RawData);
            if (orderId == null || result.HasError || InstantStatusFinal(result))
                return new InstantTransferOutcome(result, verification, false, orderId: orderId);
            if (watch?.Accepted != null)
                await watch.Accepted(orderId);
            var (status, queries, statusResult) = await PollInstantStatus(orderId, watch, immediately: false);
            return new InstantTransferOutcome(result, verification, false, orderId: orderId, status: status, statusQueries: queries,
                statusResult: statusResult);
        }

        /// <summary>
        /// The status of an instant order the bank accepted earlier ("Status abfragen"): a dialog of its own, then HKIPS for
        /// <paramref name="orderId"/> as after the order — never a TAN (a dialog opening that asks for one ends here), never the order again.
        /// The ordering account comes from the connection details (IBAN, BIC).
        /// </summary>
        public async Task<InstantTransferOutcome> InstantTransferStatus(string orderId, InstantStatusWatch? watch = null)
        {
            var result = await InitializeConnection();
            if (result.HasError || !result.IsSuccess)
                return new InstantTransferOutcome(result, null, false, orderId: orderId,
                    status: new InstantStatusAnswer(InstantStatus.QueryFailed, null, null, Describe(result)));
            if (result.IsSCARequired)
                return new InstantTransferOutcome(result, null, false, orderId: orderId,
                    status: new InstantStatusAnswer(InstantStatus.QueryFailed, null, null,
                        "Die Bank verlangt für die Anmeldung eine TAN; die Statusabfrage fragt nie nach einer TAN."));
            var (status, queries, statusResult) = await PollInstantStatus(orderId, watch, immediately: true);
            return new InstantTransferOutcome(result, null, false, orderId: orderId, status: status, statusQueries: queries,
                statusResult: statusResult);
        }

        /// <summary>
        /// HKIPS until the answer settles the order (<see cref="ClassifyInstantStatus"/>), the query fails, or the watch is cancelled:
        /// waits <see cref="InstantStatusDelay(int, TimeSpan)"/> before each query (<paramref name="immediately"/>: not before the
        /// first), never less than the bank's minimum wait from HIIPSS.
        /// </summary>
        private async Task<(InstantStatusAnswer Status, int Queries, HBCIDialogResult? Last)> PollInstantStatus(string orderId,
            InstantStatusWatch? watch, bool immediately)
        {
            var cancel = watch?.Cancellation ?? CancellationToken.None;
            var minWait = InstantStatusMinWait(BPD?.Raw);
            Logger.LogInformation("HKIPS: minimum wait between status queries {MinWait} s (HIIPSS)", minWait.TotalSeconds);
            HBCIDialogResult? last = null;
            var lastPending = "";
            for (var query = 1; ; query++)
            {
                try
                {
                    if (!immediately || query > 1)
                        await Task.Delay(InstantStatusDelay(query, minWait), cancel);
                    if (watch?.Querying != null)
                        await watch.Querying(query);
                }
                catch (OperationCanceledException)
                {
                    return (new InstantStatusAnswer(InstantStatus.Cancelled, null, null, lastPending), query - 1, last);
                }
                if (cancel.IsCancellationRequested)
                    return (new InstantStatusAnswer(InstantStatus.Cancelled, null, null, lastPending), query - 1, last);

                string raw;
                try
                {
                    raw = await HKIPZ.Init_HKIPS(this, orderId);
                }
                catch (Exception e)
                {
                    // A query that did not get through says nothing about the order: never failed because of it.
                    return (new InstantStatusAnswer(InstantStatus.QueryFailed, null, null, e.Message), query, last);
                }
                last = new HBCIDialogResult(Parse_BankCode(raw), raw);
                var answer = ClassifyInstantStatus(last);
                // orderstatus is not interpreted yet: logged so its meaning can be read from real answers (no secret in it).
                Logger.LogInformation("HIIPS {Query}: orderstatus {OrderStatus}, ccode {CancellationCode} -> {Status}", query,
                    answer.OrderStatus ?? "-", answer.CancellationCode ?? "-", answer.Status);
                if (answer.Status != InstantStatus.Pending)
                    return (answer, query, last);
                lastPending = answer.Message;
            }
        }

        /// <summary>
        /// The wait before status query <paramref name="query"/> (1, 2, …): 2, 4, 8, 15 seconds, then every 30 seconds without end.
        /// </summary>
        public static TimeSpan InstantStatusDelay(int query) => TimeSpan.FromSeconds(query switch
        {
            <= 1 => 2,
            2 => 4,
            3 => 8,
            4 => 15,
            _ => 30
        });

        /// <summary>
        /// The wait before status query <paramref name="query"/>: <see cref="InstantStatusDelay(int)"/>, but never less than the
        /// bank's minimum wait between queries (<see cref="InstantStatusMinWait"/>).
        /// </summary>
        public static TimeSpan InstantStatusDelay(int query, TimeSpan minWait)
        {
            var delay = InstantStatusDelay(query);
            return delay < minWait ? minWait : delay;
        }

        /// <summary>The minimum wait when the BPD carry no HIIPSS (or no readable value): 10 seconds.</summary>
        public static readonly TimeSpan DefaultInstantStatusMinWait = TimeSpan.FromSeconds(10);

        /// <summary>
        /// The bank's minimum wait between HKIPS queries from the raw BPD: HIIPSS v1 as hbci4java's InstUebSEPAStatusPar1 defines it —
        /// max orders, min signatures, security class, then ParInstUebSEPAStatus with minwait (Num, 2 digits, seconds) first and the
        /// supported pain formats. The Kreissparkasse sends <c>HIIPSS:23:1:4+1+1+0+10:urn…</c>: 10 s. Several HIIPSS: the largest;
        /// none or unreadable: <see cref="DefaultInstantStatusMinWait"/>.
        /// </summary>
        public static TimeSpan InstantStatusMinWait(string? rawBpd)
        {
            if (string.IsNullOrEmpty(rawBpd))
                return DefaultInstantStatusMinWait;
            var waits = Data.FinTsTokens.Parse(rawBpd)
                .Where(s => s.Count > 4 && s[0].Count > 0 && s[0][0] == "HIIPSS" && s[4].Count > 0)
                .Select(s => int.TryParse(s[4][0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                    out var seconds) ? seconds : (int?) null)
                .Where(w => w != null).Select(w => w!.Value).ToList();
            return waits.Count == 0 ? DefaultInstantStatusMinWait : TimeSpan.FromSeconds(waits.Max());
        }

        /// <summary>
        /// How a status answer (HKIPS → HIIPS) is read. Money safety: only a clear answer settles the order —
        /// a reason for non-execution in HIIPS (ccode) means failed; 0020 without 3045 and without an error means executed;
        /// 3045 (or no decision) means ask again. An error answer without a reason (9xxx: the bank does not accept the id for HKIPS,
        /// the dialog ended …) is a failed QUERY, never a failed order.
        /// </summary>
        public static InstantStatusAnswer ClassifyInstantStatus(HBCIDialogResult answer)
        {
            var (orderStatus, ccode) = InstantStatusSegment(answer.RawData);
            var codes = answer.Messages.Select(m => m.Code).ToList();
            var message = Describe(answer);
            if (!string.IsNullOrEmpty(ccode))
                return new InstantStatusAnswer(InstantStatus.Failed, orderStatus, ccode, message);
            if (codes.Any(c => c.StartsWith("9", StringComparison.Ordinal)))
                return new InstantStatusAnswer(InstantStatus.QueryFailed, orderStatus, null, message);
            if (codes.Contains("3045"))
                return new InstantStatusAnswer(InstantStatus.Pending, orderStatus, null, message);
            return new InstantStatusAnswer(codes.Contains("0020") ? InstantStatus.Executed : InstantStatus.Pending, orderStatus, null, message);
        }

        /// <summary>
        /// HIIPS v1 as hbci4java's InstUebSEPAStatusRes1 defines it: account (IBAN:BIC), pain descriptor, pain (binary), order id,
        /// ccode (reason for non-execution, 1–4), orderstatus (1–9). Returns orderstatus and ccode, null where absent.
        /// </summary>
        public static (string? OrderStatus, string? CancellationCode) InstantStatusSegment(string? message)
        {
            if (string.IsNullOrEmpty(message))
                return (null, null);
            var segment = Data.FinTsTokens.Parse(message).FirstOrDefault(s => s.Count > 0 && s[0].Count > 0 && s[0][0] == "HIIPS");
            if (segment == null)
                return (null, null);
            string? At(int i) => segment.Count > i && segment[i].Count > 0 && !string.IsNullOrWhiteSpace(segment[i][0]) ? segment[i][0] : null;
            return (At(6), At(5));
        }

        private static string Describe(HBCIDialogResult result) =>
            string.Join(" | ", result.Messages.Select(m => $"{m.Code} {m.Message}".Trim()));

        /// <summary>Whether a bank answer settles an instant transfer: executed (0020) or an error; 3045 means ask again.</summary>
        public static bool InstantStatusFinal(HBCIDialogResult result)
        {
            var codes = result.Messages.Select(m => m.Code).ToList();
            return !codes.Contains("3045") && (codes.Contains("0020") || codes.Any(c => c.StartsWith("9", StringComparison.Ordinal)));
        }

        /// <summary>
        /// The order identification of an accepted instant order — HIIPZ (single) or HIIPM (collective), first data element — or null.
        /// </summary>
        public static string? InstantOrderId(string? message)
        {
            if (string.IsNullOrEmpty(message))
                return null;
            var segment = Data.FinTsTokens.Parse(message)
                .FirstOrDefault(s => s.Count > 1 && s[0].Count > 0 && s[0][0] is "HIIPZ" or "HIIPM");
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
