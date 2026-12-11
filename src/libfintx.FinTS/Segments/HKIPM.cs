#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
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
    /// SEPA collective instant transfer (HKIPM v1, C.10.3.5) with the payee name check: debtor account, sum field (the
    /// Kreissparkasse's HIIPMS "1000:J" requires it), pain descriptor, pain.001 of several credit transfers as binary element —
    /// unlike HKCCM no "single booking wanted" field: with it the Kreissparkasse refused the first real order (9110 "Unbekannter
    /// Aufbau", 9160 "Pflichtfeld nicht gefunden", 2026-12-11). HKVPP or HKVPA goes in front, HKTAN (process 4) behind, as for
    /// HKIPZ. One TAN authorises every item.
    /// </summary>
    public static class HKIPM
    {
        /// <summary>The pain.001 of the order, built once (the confirmation must resend the checked message unchanged).</summary>
        public static string CreatePain(FinTsClient client, IReadOnlyList<CollectiveItem> items)
        {
            if (items.Count == 0)
                throw new ArgumentException("Keine Posten.", nameof(items));
            foreach (var item in items)
            {
                if (!HKIPZ.IsValidIban(item.Iban))
                    throw new ArgumentException($"Keine gültige Empfänger-IBAN für {item.Name}.", nameof(items));
                if (!HKIPZ.IsValidBic(item.Bic))
                    throw new ArgumentException($"Keine gültige BIC für {item.Name}.", nameof(items));
                if (item.Amount <= 0)
                    throw new ArgumentException($"Kein Betrag für {item.Name}.", nameof(items));
                if (decimal.Round(item.Amount, 2) != item.Amount)
                    throw new ArgumentException($"Mehr als zwei Nachkommastellen für {item.Name}.", nameof(items));
            }
            var details = client.ConnectionDetails;
            return pain00100103.CreateCollective(details.AccountHolder, details.Iban, details.Bic, items);
        }

        /// <summary>The segments of the message for a pain.001 built by <see cref="CreatePain"/>.</summary>
        public static string Build(FinTsClient client, string xml, decimal total, VopStep vop)
        {
            var details = client.ConnectionDetails;
            var seg = new SEG();
            var segments = new StringBuilder();
            client.SEGNUM = 3;
            if (vop.VopId != null)
            {
                segments.Append(seg.toSEG(new SEG_DATA
                {
                    Header = "HKVPA", Num = client.SEGNUM, Version = 1, RefNum = 0, RawData = $"@{vop.VopId.Length}@{vop.VopId}"
                })).Append(seg.Terminator);
                client.SEGNUM++;
            }
            else if (vop.ReportDescriptor != null)
            {
                segments.Append(seg.toSEG(new SEG_DATA
                {
                    Header = "HKVPP", Num = client.SEGNUM, Version = 1, RefNum = 0, RawData = Helper.EscapeEdifactString(vop.ReportDescriptor)
                })).Append(seg.Terminator);
                client.SEGNUM++;
            }
            segments.Append(seg.toSEG(new SEG_DATA
            {
                Header = "HKIPM", Num = client.SEGNUM, Version = 1, RefNum = 0,
                RawData = $"{details.Iban}{DEG.Separator}{details.Bic}+{Sum(total)}:EUR+{Helper.EscapeEdifactString(HKIPZ.Pain001)}+@{xml.Length}@{xml}"
            })).Append(seg.Terminator);
            var result = segments.ToString();
            if (client.BPD?.IsTANRequired("HKIPM") == true)
            {
                client.SEGNUM++;
                result = HKTAN.Init_HKTAN(client, result, "HKIPM");
            }
            return result;
        }

        /// <summary>A FinTS amount (BTG value): decimal comma, two places.</summary>
        public static string Sum(decimal total) => total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');

        public static async Task<string> Init_HKIPM(FinTsClient client, string xml, decimal total, VopStep vop)
        {
            client.Logger.LogInformation("Starting job HKIPM: Collective instant transfer");
            var segments = Build(client, xml, total, vop);
            // From here on the bank may execute the order (even without a TAN, VOP E.8.1 point 2).
            client.InstantOrderSubmitted = true;
            return await HKIPZ.SendAsync(client, segments);
        }
    }
}
