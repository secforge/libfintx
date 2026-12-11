#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace libfintx.FinTS.Data
{
    /// <summary>Result of the payee name check (VOP-Prüfergebnis).</summary>
    public enum VopMatch
    {
        /// <summary>No result given.</summary>
        None,
        /// <summary>RCVC: name and IBAN belong together.</summary>
        Match,
        /// <summary>RVMC: the name is close; the bank tells the name it has.</summary>
        CloseMatch,
        /// <summary>RVNM: the name does not belong to the IBAN.</summary>
        NoMatch,
        /// <summary>RVNA: the check was not possible.</summary>
        NotApplicable,
        /// <summary>PDNG: the answer is still outstanding.</summary>
        Pending
    }

    /// <summary>
    /// The bank's parameters for the payee name check (HIVPPS v1, "FinTS 3.0 Messages – Geschäftsvorfälle VOP" V1.02,
    /// C.10.7.1.1): the pain.002 format it reports in and the orders that need the check.
    /// </summary>
    public sealed class VopParameters
    {
        public string ReportDescriptor { get; }
        public IReadOnlyList<string> Orders { get; }

        private VopParameters(string reportDescriptor, IReadOnlyList<string> orders)
        {
            ReportDescriptor = reportDescriptor;
            Orders = orders;
        }

        /// <summary>Whether an order (e.g. "HKIPZ") must be sent with HKVPP/HKVPA.</summary>
        public bool Requires(string order) => Orders.Contains(order, StringComparer.Ordinal);

        /// <summary>From the raw BPD; null when the bank sends no HIVPPS (then no check is done).</summary>
        public static VopParameters? FromBpd(string? rawBpd)
        {
            if (string.IsNullOrEmpty(rawBpd))
                return null;
            var segment = FinTsTokens.Parse(rawBpd).FirstOrDefault(s => s.Count > 0 && s[0].Count > 0 && s[0][0] == "HIVPPS");
            // 1 header, 2 max orders, 3 signatures, 4 security class, 5 parameter DEG:
            // max CT transactions, notice structured, delivery, batch with one order, entries allowed, report formats, orders…
            if (segment == null || segment.Count < 5 || segment[4].Count < 7)
                return null;
            var parameter = segment[4];
            return new VopParameters(parameter[5], parameter.Skip(6).Where(o => o.Length > 0).ToList());
        }
    }

    /// <summary>What goes before a payment order: nothing, the check (HKVPP) or the confirmation (HKVPA).</summary>
    public sealed class VopStep
    {
        public string? ReportDescriptor { get; }
        public string? VopId { get; }

        private VopStep(string? reportDescriptor, string? vopId)
        {
            ReportDescriptor = reportDescriptor;
            VopId = vopId;
        }

        public static VopStep None { get; } = new VopStep(null, null);

        /// <summary>HKVPP: ask for the name check, results as <paramref name="reportDescriptor"/> (from HIVPPS).</summary>
        public static VopStep Check(string reportDescriptor) => new VopStep(reportDescriptor, null);

        /// <summary>HKVPA: the person confirmed the result of the check with this VOP-ID (from HIVPP).</summary>
        public static VopStep Confirm(string vopId) => new VopStep(null, vopId);
    }

    /// <summary>One credit transfer's result of a collective check (a pain.002 TxInfAndSts).</summary>
    public sealed record VopItemResult(string? EndToEndId, string? Iban, VopMatch Match, string? BankName);

    /// <summary>The bank's answer to HKVPP (HIVPP v1).</summary>
    public sealed class VopResult
    {
        /// <summary>
        /// Each credit transfer's result when the bank reports them in a pain.002 (a collective order); empty otherwise. The
        /// overall <see cref="Match"/> is then the worst of them.
        /// </summary>
        public IReadOnlyList<VopItemResult> Items { get; private set; } = Array.Empty<VopItemResult>();

        /// <summary>Identifies the checked order; set once the result is complete. Sent back in HKVPA.</summary>
        public string? VopId { get; private set; }
        public string? PollingId { get; private set; }
        public string? ReportDescriptor { get; private set; }
        /// <summary>The pain.002 with the result, when the bank sends one instead of the single-transaction result.</summary>
        public string? PaymentStatusReport { get; private set; }
        public VopMatch Match { get; private set; }
        public string? Iban { get; private set; }
        /// <summary>The name the payee's bank has (close match).</summary>
        public string? BankName { get; private set; }
        public string? OtherIdentification { get; private set; }
        /// <summary>Why the check was not possible (RVNA).</summary>
        public string? ReasonNotApplicable { get; private set; }
        /// <summary>The text the person must see before authorising despite a deviation.</summary>
        public string? Notice { get; private set; }
        public int? WaitSeconds { get; private set; }

        /// <summary>The first HIVPP of a bank message, or null when there is none.</summary>
        public static VopResult? Parse(string message)
        {
            var segment = FinTsTokens.Parse(message).FirstOrDefault(s => s.Count > 0 && s[0].Count > 0 && s[0][0] == "HIVPP");
            if (segment == null)
                return null;

            string? Field(int index, int component = 0) =>
                index < segment.Count && component < segment[index].Count && segment[index][component].Length > 0
                    ? segment[index][component]
                    : null;

            var result = new VopResult
            {
                VopId = Field(1),
                PollingId = Field(3),
                ReportDescriptor = Field(4),
                PaymentStatusReport = Field(5),
                Iban = Field(6, 0),
                BankName = Field(6, 2),
                OtherIdentification = Field(6, 3),
                ReasonNotApplicable = Field(6, 5),
                Notice = Field(7),
                WaitSeconds = int.TryParse(Field(8), NumberStyles.None, CultureInfo.InvariantCulture, out var wait) ? wait : null,
            };
            result.Items = ItemsInReport(result.PaymentStatusReport);
            result.Match = MatchOf(Field(6, 4))
                ?? (result.Items.Count > 1 ? (VopMatch?) Worst(result.Items.Select(i => i.Match)) : null)
                ?? MatchOf(StatusInReport(result.PaymentStatusReport))
                ?? (result.Items.Count == 0 ? SummaryInReport(result.PaymentStatusReport) : null)
                ?? VopMatch.None;
            return result;
        }

        /// <summary>
        /// The restart point (Aufsetzpunkt) of a 3040 "Auftrag nur teilweise ausgeführt" in the bank's answer, or null: a poll of an
        /// unfinished or partial result must send it back with the polling id (the Kreissparkasse refused a poll without it with
        /// 9210 "VOP-Auftrag ungültig", 2026-12-11).
        /// </summary>
        public static string? RestartPoint(string message) =>
            FinTsTokens.Parse(message)
                .Where(s => s.Count > 0 && s[0].Count > 0 && (s[0][0] == "HIRMS" || s[0][0] == "HIRMG"))
                .SelectMany(s => s.Skip(1))
                .Where(e => e.Count > 3 && e[0] == "3040" && e[3].Length > 0)
                .Select(e => e[3])
                .FirstOrDefault();

        /// <summary>
        /// A result polled in parts: the items of both, each end-to-end id once (the later answer wins), the overall match the worst
        /// of them; everything else from the later answer, ids the later one lacks from the earlier.
        /// </summary>
        public static VopResult Combine(VopResult earlier, VopResult later)
        {
            var laterIds = later.Items.Select(i => i.EndToEndId).ToHashSet();
            var items = earlier.Items.Where(i => !laterIds.Contains(i.EndToEndId)).Concat(later.Items).ToList();
            return new VopResult
            {
                VopId = later.VopId ?? earlier.VopId,
                PollingId = later.PollingId ?? earlier.PollingId,
                ReportDescriptor = later.ReportDescriptor ?? earlier.ReportDescriptor,
                PaymentStatusReport = later.PaymentStatusReport ?? earlier.PaymentStatusReport,
                Iban = later.Iban ?? earlier.Iban,
                BankName = later.BankName ?? earlier.BankName,
                OtherIdentification = later.OtherIdentification ?? earlier.OtherIdentification,
                ReasonNotApplicable = later.ReasonNotApplicable ?? earlier.ReasonNotApplicable,
                Notice = later.Notice ?? earlier.Notice,
                WaitSeconds = later.WaitSeconds,
                Items = items,
                Match = items.Count > 1 ? Worst(items.Select(i => i.Match)) : later.Match,
            };
        }

        private static VopMatch? MatchOf(string? code) => code switch
        {
            "RCVC" => VopMatch.Match,
            "RVMC" => VopMatch.CloseMatch,
            "RVNM" => VopMatch.NoMatch,
            "RVNA" => VopMatch.NotApplicable,
            "PDNG" => VopMatch.Pending,
            _ => null
        };

        /// <summary>Pending first (not finished), then the deviations from bad to good.</summary>
        private static VopMatch Worst(IEnumerable<VopMatch> matches)
        {
            var all = matches.ToList();
            foreach (var m in new[] { VopMatch.Pending, VopMatch.NoMatch, VopMatch.NotApplicable, VopMatch.CloseMatch, VopMatch.Match })
                if (all.Contains(m))
                    return m;
            return VopMatch.None;
        }

        /// <summary>
        /// Every TxInfAndSts of a pain.002: its OrgnlEndToEndId, status, the creditor IBAN of the original transaction and, for a
        /// deviation, the name the payee's bank has (StsRsnInf/AddtlInf).
        /// </summary>
        private static IReadOnlyList<VopItemResult> ItemsInReport(string? xml)
        {
            if (string.IsNullOrEmpty(xml))
                return Array.Empty<VopItemResult>();
            string? Tag(string part, string name)
            {
                var m = Regex.Match(part, $@"<{name}>(.*?)</{name}>", RegexOptions.Singleline);
                return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim()) : null;
            }
            return Regex.Matches(xml, @"<TxInfAndSts>(.*?)</TxInfAndSts>", RegexOptions.Singleline).Cast<Match>()
                .Select(m => m.Groups[1].Value)
                .Select(part => new VopItemResult(Tag(part, "OrgnlEndToEndId"), Tag(Tag(part, "CdtrAcct") ?? "", "IBAN"),
                    MatchOf(Tag(part, "TxSts")) ?? VopMatch.None,
                    Tag(part, "AddtlInf")))
                .ToList();
        }

        /// <summary>
        /// The result of a pain.002 without any TxInfAndSts: the payment block's status (PmtInfSts, as hbci4java's ParsePain00200110
        /// reads it — the HypoVereinsbank omits the items), else the worst status counted in NbOfTxsPerSts/DtldSts, else the group
        /// status GrpSts. The Kreissparkasse sends only the counts and GrpSts ("4 × RCVC", 2026-12-11); null when none is there.
        /// </summary>
        private static VopMatch? SummaryInReport(string? xml)
        {
            if (string.IsNullOrEmpty(xml))
                return null;
            var block = Regex.Match(xml, @"<PmtInfSts>(\w{4})</PmtInfSts>");
            if (block.Success && MatchOf(block.Groups[1].Value) is { } fromBlock)
                return fromBlock;
            var counted = Regex.Matches(xml, @"<DtldSts>(\w{4})</DtldSts>").Cast<Match>()
                .Select(m => MatchOf(m.Groups[1].Value)).Where(m => m != null).Select(m => m!.Value).ToList();
            if (counted.Count > 0)
                return Worst(counted);
            var group = Regex.Match(xml, @"<GrpSts>(\w{4})</GrpSts>");
            return group.Success ? MatchOf(group.Groups[1].Value) : null;
        }

        /// <summary>The transaction status of a pain.002 with one transaction (TxInfAndSts/TxSts).</summary>
        private static string? StatusInReport(string? xml)
        {
            if (string.IsNullOrEmpty(xml))
                return null;
            var match = Regex.Match(xml, @"<TxInfAndSts>.*?<TxSts>(\w{4})</TxSts>", RegexOptions.Singleline);
            return match.Success ? match.Groups[1].Value : null;
        }
    }

    /// <summary>
    /// Splits a FinTS message into segments → data elements → components, with escapes ("?x") resolved and binary
    /// elements ("@len@…") taken as they are — they may contain any syntax character.
    /// </summary>
    internal static class FinTsTokens
    {
        /// <summary>
        /// The segments of a message; those inside the encryption envelope (HNVSD, whose data element is one binary
        /// element holding the actual segments) are unpacked in place.
        /// </summary>
        public static List<List<List<string>>> Parse(string message)
        {
            var result = new List<List<List<string>>>();
            foreach (var segment in ParseFlat(message))
            {
                if (segment.Count > 1 && segment[0].Count > 0 && segment[0][0] == "HNVSD" && segment[1].Count > 0)
                    // One envelope only: its content is never unpacked again (no recursion on a nested HNVSD).
                    result.AddRange(ParseFlat(segment[1][0]));
                else
                    result.Add(segment);
            }
            return result;
        }

        private static List<List<List<string>>> ParseFlat(string message)
        {
            var segments = new List<List<List<string>>>();
            var segment = new List<List<string>>();
            var element = new List<string>();
            var current = new StringBuilder();
            var startOfComponent = true;

            void EndComponent()
            {
                element.Add(current.ToString());
                current.Clear();
                startOfComponent = true;
            }

            void EndElement()
            {
                EndComponent();
                segment.Add(element);
                element = new List<string>();
            }

            for (var i = 0; i < message.Length; i++)
            {
                var c = message[i];
                if (c == '?' && i + 1 < message.Length)
                {
                    current.Append(message[++i]);
                    startOfComponent = false;
                }
                else if (c == '@' && startOfComponent && BinaryLength(message, i) is { } bin)
                {
                    current.Append(message, bin.Start, bin.Length);
                    i = bin.Start + bin.Length - 1;
                    startOfComponent = false;
                }
                else if (c == ':')
                {
                    EndComponent();
                }
                else if (c == '+')
                {
                    EndElement();
                }
                else if (c == '\'')
                {
                    EndElement();
                    segments.Add(segment);
                    segment = new List<List<string>>();
                }
                else
                {
                    current.Append(c);
                    startOfComponent = false;
                }
            }

            if (current.Length > 0 || element.Count > 0 || segment.Count > 0)
            {
                EndElement();
                segments.Add(segment);
            }

            return segments;
        }

        /// <summary>"@123@" at <paramref name="at"/>: where the 123 characters start, or null if it is no binary header.</summary>
        private static (int Start, int Length)? BinaryLength(string message, int at)
        {
            var end = message.IndexOf('@', at + 1);
            if (end <= at + 1 || end - at > 10)
                return null;
            if (!int.TryParse(message.AsSpan(at + 1, end - at - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var length))
                return null;
            return end + 1 + length <= message.Length ? (end + 1, length) : null;
        }
    }
}
