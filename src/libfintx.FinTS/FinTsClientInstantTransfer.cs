#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using libfintx.FinTS.Data;

namespace libfintx.FinTS
{
    /// <summary>Outcome of an instant transfer: the bank's answer, the name check (if any), and whether the person stopped.</summary>
    public sealed class InstantTransferOutcome
    {
        public HBCIDialogResult Result { get; }
        public VopResult? Verification { get; }
        /// <summary>The person declined after seeing the name check; no order was authorised.</summary>
        public bool Declined { get; }

        public InstantTransferOutcome(HBCIDialogResult result, VopResult? verification, bool declined)
        {
            Result = result;
            Verification = verification;
            Declined = declined;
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

        /// <summary>Most HKVPP polls for one result; the bank tells how long to wait in between.</summary>
        private const int MaxVopPolls = 20;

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
            var result = await InitializeConnection();
            if (result.HasError)
                return new InstantTransferOutcome(result, null, false);

            result = await ProcessSCA(result, tanDialog, true);
            if (!result.IsSuccess)
                return new InstantTransferOutcome(result, null, false);

            if (!string.IsNullOrEmpty(hirms))
                HIRMS = hirms;

            var parameters = VopParameters.FromBpd(BPD?.Raw);
            var check = parameters != null && parameters.Requires("HKIPZ") ? VopStep.Check(parameters.ReportDescriptor) : VopStep.None;

            var raw = await HKIPZ.Init_HKIPZ(this, receiverName, receiverIban, receiverBic, amount, purpose, check);
            result = new HBCIDialogResult(Parse_BankCode(raw), raw);
            if (result.HasError)
                return new InstantTransferOutcome(result, VopResult.Parse(raw), false);

            VopResult? verification = null;
            if (check != VopStep.None)
            {
                verification = VopResult.Parse(raw);
                var polls = 0;
                while (verification != null && verification.VopId == null && verification.PollingId != null && polls++ < MaxVopPolls)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, verification.WaitSeconds ?? 2)));
                    raw = await HKIPZ.Init_HKVPP_Poll(this, parameters!.ReportDescriptor, verification.PollingId);
                    result = new HBCIDialogResult(Parse_BankCode(raw), raw);
                    if (result.HasError)
                        return new InstantTransferOutcome(result, VopResult.Parse(raw) ?? verification, false);
                    verification = VopResult.Parse(raw) ?? verification;
                }
                if (verification == null || verification.VopId == null)
                    return new InstantTransferOutcome(result, verification, false);

                var consentRequired = ConsentRequired(result.Messages.Select(m => m.Code).ToList(), result.IsSCARequired);
                if (!await onVerification(verification, consentRequired))
                    return new InstantTransferOutcome(result, verification, true);

                if (consentRequired)
                {
                    raw = await HKIPZ.Init_HKIPZ(this, receiverName, receiverIban, receiverBic, amount, purpose,
                        VopStep.Confirm(verification.VopId));
                    result = new HBCIDialogResult(Parse_BankCode(raw), raw);
                    if (result.HasError)
                        return new InstantTransferOutcome(result, verification, false);
                }
            }

            result = await ProcessSCA(result, tanDialog);
            return new InstantTransferOutcome(result, verification, false);
        }
    }
}
