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
        private const string Pain001 = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.03";

        /// <summary>The segments of the message, without sending it.</summary>
        public static string Build(FinTsClient client, string receiverName, string receiverIban, string receiverBic,
            decimal amount, string purpose, VopStep vop)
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

            var pain = pain00100103.Create(details.AccountHolder, details.Iban, details.Bic, receiverName, receiverIban,
                receiverBic, amount, purpose, new DateTime(1999, 1, 1));
            // The pain builder ends the message with the segment terminator; the binary length excludes it.
            var xml = pain.EndsWith(seg.Terminator, StringComparison.Ordinal) ? pain.Substring(0, pain.Length - 1) : pain;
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

        /// <summary>HKVPP alone, to fetch a result the bank had not finished (Polling-ID from HIVPP).</summary>
        public static string BuildPoll(FinTsClient client, string reportDescriptor, string pollingId)
        {
            var seg = new SEG();
            client.SEGNUM = 3;
            return seg.toSEG(new SEG_DATA
            {
                Header = "HKVPP", Num = client.SEGNUM, Version = 1, RefNum = 0,
                RawData = $"{Helper.EscapeEdifactString(reportDescriptor)}+@{pollingId.Length}@{pollingId}"
            }) + seg.Terminator;
        }

        public static async Task<string> Init_HKIPZ(FinTsClient client, string receiverName, string receiverIban,
            string receiverBic, decimal amount, string purpose, VopStep vop)
        {
            client.Logger.LogInformation("Starting job HKIPZ: Instant transfer");
            return await SendAsync(client, Build(client, receiverName, receiverIban, receiverBic, amount, purpose, vop));
        }

        public static async Task<string> Init_HKVPP_Poll(FinTsClient client, string reportDescriptor, string pollingId)
        {
            client.Logger.LogInformation("Polling the payee name check (HKVPP)");
            return await SendAsync(client, BuildPoll(client, reportDescriptor, pollingId));
        }

        private static async Task<string> SendAsync(FinTsClient client, string segments)
        {
            var message = FinTSMessage.Create(client, client.HNHBS, client.HNHBK, segments, client.HIRMS);
            var response = await FinTSMessage.Send(client, message);
            client.Parse_Message(response);
            return response;
        }
    }
}
