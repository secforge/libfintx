#nullable enable
using System;
using System.Text;
using System.Threading.Tasks;
using libfintx.FinTS.Data;
using libfintx.FinTS.Message;
using libfintx.FinTS.Segments;
using libfintx.Sepa;
using Microsoft.Extensions.Logging;

namespace libfintx.FinTS
{
    /// <summary>
    /// SEPA instant transfer (HKIPZ v1, CR0482) with the payee name check: HKVPP (check) or HKVPA (confirmation) goes
    /// first, then the order, then HKTAN process 4 — one message ("FinTS 3.0 Messages – Geschäftsvorfälle VOP" V1.02,
    /// E.8.1). HKIPZ has the layout of HKCCS: debtor account, pain descriptor, pain.001 (no execution date: 1999-01-01).
    /// </summary>
    public static class HKIPZ
    {
        internal const string Pain001 = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.03";

        /// <summary>A payee BIC: 8 or 11 characters (bank, country, location, branch); empty means IBAN only.</summary>
        private static readonly System.Text.RegularExpressions.Regex Bic =
            new System.Text.RegularExpressions.Regex(@"\A[A-Z]{6}[A-Z0-9]{2}([A-Z0-9]{3})?\z");

        /// <summary>An IBAN: country, check digits, 11 to 30 letters or digits (the checksum is checked separately).</summary>
        private static readonly System.Text.RegularExpressions.Regex Iban =
            new System.Text.RegularExpressions.Regex(@"\A[A-Z]{2}[0-9]{2}[A-Z0-9]{11,30}\z");

        /// <summary>A payee BIC as the pain.001 takes it, or empty (IBAN only).</summary>
        public static bool IsValidBic(string? bic) => string.IsNullOrEmpty(bic) || Bic.IsMatch(bic);

        /// <summary>A well-formed IBAN with a correct mod-97 checksum.</summary>
        public static bool IsValidIban(string? iban)
        {
            if (iban == null || !Iban.IsMatch(iban))
                return false;
            var remainder = 0;
            foreach (var c in iban.Substring(4) + iban.Substring(0, 4))
            {
                var value = c <= '9' ? c - '0' : c - 'A' + 10;
                remainder = value >= 10 ? (remainder * 100 + value) % 97 : (remainder * 10 + value) % 97;
            }
            return remainder == 1;
        }

        /// <summary>
        /// The pain.001 of the order, built once: the confirmation (HKVPA) must send exactly the message that was checked
        /// ("Die ursprüngliche pain-Nachricht muss dabei erneut eingereicht werden", VOP C.10.7.1.2).
        /// </summary>
        public static string CreatePain(FinTsClient client, string receiverName, string receiverIban, string receiverBic,
            decimal amount, string purpose)
        {
            // IBAN and BIC go into the XML as they are: anything else is refused rather than escaped.
            if (!IsValidIban(receiverIban))
                throw new ArgumentException("Keine gültige Empfänger-IBAN.", nameof(receiverIban));
            if (!string.IsNullOrEmpty(receiverBic) && !Bic.IsMatch(receiverBic))
                throw new ArgumentException("Keine gültige BIC.", nameof(receiverBic));
            var details = client.ConnectionDetails;
            var seg = new SEG();
            var pain = pain00100103.Create(details.AccountHolder, details.Iban, details.Bic, receiverName, receiverIban,
                receiverBic, amount, purpose, new DateTime(1999, 1, 1));
            // The pain builder ends the message with the segment terminator; the binary element excludes it.
            return pain.EndsWith(seg.Terminator, StringComparison.Ordinal) ? pain.Substring(0, pain.Length - 1) : pain;
        }

        /// <summary>The segments of the message, without sending it.</summary>
        public static string Build(FinTsClient client, string receiverName, string receiverIban, string receiverBic,
            decimal amount, string purpose, VopStep vop) =>
            Build(client, CreatePain(client, receiverName, receiverIban, receiverBic, amount, purpose), vop);

        /// <summary>The segments of the message for a pain.001 built by <see cref="CreatePain"/>.</summary>
        public static string Build(FinTsClient client, string xml, VopStep vop)
        {
            var details = client.ConnectionDetails;
            var seg = new SEG();
            var segments = new StringBuilder();
            client.SEGNUM = 3;

            if (vop.VopId != null)
            {
                segments.Append(seg.toSEG(new SEG_DATA
                {
                    Header = "HKVPA", Num = client.SEGNUM, Version = 1, RefNum = 0,
                    RawData = $"@{vop.VopId.Length}@{vop.VopId}"
                })).Append(seg.Terminator);
                client.SEGNUM++;
            }
            else if (vop.ReportDescriptor != null)
            {
                segments.Append(seg.toSEG(new SEG_DATA
                {
                    Header = "HKVPP", Num = client.SEGNUM, Version = 1, RefNum = 0,
                    RawData = Helper.EscapeEdifactString(vop.ReportDescriptor)
                })).Append(seg.Terminator);
                client.SEGNUM++;
            }

            segments.Append(seg.toSEG(new SEG_DATA
            {
                Header = "HKIPZ", Num = client.SEGNUM, Version = 1, RefNum = 0,
                RawData = $"{details.Iban}{DEG.Separator}{details.Bic}+{Helper.EscapeEdifactString(Pain001)}+@{xml.Length}@{xml}"
            })).Append(seg.Terminator);

            var result = segments.ToString();
            if (client.BPD?.IsTANRequired("HKIPZ") == true)
            {
                client.SEGNUM++;
                result = HKTAN.Init_HKTAN(client, result, "HKIPZ");
            }
            return result;
        }

        /// <summary>
        /// HKIPS v1 (CR0482): the status of an instant transfer the bank accepted — ordering account, the pain format of
        /// the order, the bank's order identification from HIIPZ. Needs no TAN at the Kreissparkasse (HIPINS HKIPS:N).
        /// </summary>
        public static string BuildStatusQuery(FinTsClient client, string orderId)
        {
            var details = client.ConnectionDetails;
            var seg = new SEG();
            client.SEGNUM = 3;
            return seg.toSEG(new SEG_DATA
            {
                Header = "HKIPS", Num = client.SEGNUM, Version = 1, RefNum = 0,
                RawData = $"{details.Iban}{DEG.Separator}{details.Bic}+{Helper.EscapeEdifactString(Pain001)}+{Helper.EscapeEdifactString(orderId)}"
            }) + seg.Terminator;
        }

        public static async Task<string> Init_HKIPS(FinTsClient client, string orderId)
        {
            client.Logger.LogInformation("Instant transfer status (HKIPS)");
            return await SendAsync(client, BuildStatusQuery(client, orderId));
        }

        /// <summary>
        /// HKVPP alone, to fetch a result the bank had not finished or sent in parts: report descriptor, Polling-ID from HIVPP,
        /// maximum entries (empty), and the restart point of the bank's 3040 when it sent one (<see cref="VopResult.RestartPoint"/>).
        /// </summary>
        public static string BuildPoll(FinTsClient client, string reportDescriptor, string pollingId, string? restartPoint = null)
        {
            var seg = new SEG();
            client.SEGNUM = 3;
            var restart = string.IsNullOrEmpty(restartPoint) ? "" : $"++{Helper.EscapeEdifactString(restartPoint)}";
            return seg.toSEG(new SEG_DATA
            {
                Header = "HKVPP", Num = client.SEGNUM, Version = 1, RefNum = 0,
                RawData = $"{Helper.EscapeEdifactString(reportDescriptor)}+@{pollingId.Length}@{pollingId}{restart}"
            }) + seg.Terminator;
        }

        public static async Task<string> Init_HKIPZ(FinTsClient client, string xml, VopStep vop)
        {
            client.Logger.LogInformation("Starting job HKIPZ: Instant transfer");
            var segments = Build(client, xml, vop);
            // From here on the bank may execute the order (even without a TAN, VOP E.8.1 point 2).
            client.InstantOrderSubmitted = true;
            return await SendAsync(client, segments);
        }

        public static async Task<string> Init_HKVPP_Poll(FinTsClient client, string reportDescriptor, string pollingId, string? restartPoint)
        {
            client.Logger.LogInformation("Polling the payee name check (HKVPP)");
            return await SendAsync(client, BuildPoll(client, reportDescriptor, pollingId, restartPoint));
        }

        internal static async Task<string> SendAsync(FinTsClient client, string segments)
        {
            var message = FinTSMessage.Create(client, client.HNHBS, client.HNHBK, segments, client.HIRMS);
            var response = await FinTSMessage.Send(client, message);
            client.Parse_Message(response);
            return response;
        }
    }
}
