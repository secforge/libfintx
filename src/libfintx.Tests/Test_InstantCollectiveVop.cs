#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using libfintx.FinTS;
using libfintx.FinTS.BankParameterData;
using libfintx.FinTS.Data;
using libfintx.Sepa;
using Xunit;

namespace libfintx.Tests;

/// <summary>
/// SEPA collective instant transfer (HKIPM) with the payee name check, as the Kreissparkasse Saarpfalz offers it
/// (HIIPMS:128:1 up to 1000 items; HIVPPS lists HKIPM). Reimbursing employees' Auslagen in one order with one TAN.
/// </summary>
public class Test_InstantCollectiveVop
{
    private const string Pain002 = "urn:iso:std:iso:20022:tech:xsd:pain.002.001.10";
    private const string Hivpps =
        "HIVPPS:82:1:4+1+0+0+1000:N:V:J:N:urn?:iso?:std?:iso?:20022?:tech?:xsd?:pain.002.001.10:HKIPZ:HKIPM'";
    private const string Hipins = "HIPINS:143:1:4+1+1+0+5:38:6:USERID:CUSTID:HKIPZ:J:HKIPM:J:HKVPP:N:HKVPA:N'";

    private static FinTsClient Client()
    {
        var client = TestHelper.CreateTestClient(new ConnectionDetails
        {
            Url = "http://127.0.0.1:1/",
            Blz = 59450010,
            UserId = "testuser",
            Pin = "testpin",
            CustomerSystemId = "0",
            Iban = "DE15594500101030227159",
            Bic = "SALADE51HOM",
            AccountHolder = "secforge GmbH",
        });
        client.HIRMS = "911";
        client.HITANS = 7;
        client.BPD = BPD.Parse(Hipins + Hivpps);
        return client;
    }

    private static readonly CollectiveItem Leon =
        new("Leon Alexander Becker", "DE89370400440532013000", null, 150.00m, "Auslagenerstattung 12/2026", "finance-17");
    private static readonly CollectiveItem Yassir =
        new("Yassir Kozha", "DE02120300000000202051", "BYLADEM1001", 34.50m, "Auslagenerstattung 12/2026", "finance-18");

    [Fact]
    public void Collective_pain_holds_every_item_and_the_sum()
    {
        var xml = pain00100103.CreateCollective("secforge GmbH", "DE15594500101030227159", "SALADE51HOM", [Leon, Yassir]);

        Assert.Equal(2, CountOf(xml, "<NbOfTxs>2</NbOfTxs>"));   // group header and payment info
        Assert.Equal(2, CountOf(xml, "<CtrlSum>184.50</CtrlSum>"));
        Assert.Equal(2, CountOf(xml, "<CdtTrfTxInf>"));
        Assert.Contains("<BtchBookg>true</BtchBookg>", xml);
        Assert.Contains("<InstdAmt Ccy=\"EUR\">150.00</InstdAmt>", xml);
        Assert.Contains("<InstdAmt Ccy=\"EUR\">34.50</InstdAmt>", xml);
        Assert.Contains("<EndToEndId>finance-17</EndToEndId>", xml);
        Assert.Contains("<IBAN>DE02120300000000202051</IBAN>", xml);
        Assert.Contains("<BIC>BYLADEM1001</BIC>", xml);
        Assert.Contains("<ReqdExctnDt>1999-01-01</ReqdExctnDt>", xml);
    }

    [Fact]
    public void HKIPM_message_has_account_sum_descriptor_and_pain()
    {
        var client = Client();
        var segments = HKIPM.Build(client, HKIPM.CreatePain(client, [Leon, Yassir]), 184.50m, VopStep.Check(Pain002));

        var list = Helper.SplitSegments(segments).ToList();
        Assert.Equal(3, list.Count);
        Assert.StartsWith("HKVPP:3:1+", list[0]);
        // HKIPM v1 (C.10.3.5): account, sum field (HIIPMS "1000:J": required), descriptor, pain — no "single booking" field as in
        // HKCCM: with it the Kreissparkasse refused the first real order (9110 "Unbekannter Aufbau", 9160, 2026-12-11).
        Assert.StartsWith("HKIPM:4:1+DE15594500101030227159:SALADE51HOM+184,50:EUR+urn?:iso?:std?:iso?:20022?:tech?:xsd?:pain.001.001.03+@", list[1]);
        Assert.StartsWith("HKTAN:5:7+4+HKIPM", list[2]);
        var at = list[1].IndexOf("+@", StringComparison.Ordinal) + 2;
        var end = list[1].IndexOf('@', at);
        Assert.Equal(list[1].Length, end + 1 + int.Parse(list[1].Substring(at, end - at)));   // the binary element ends the segment
    }

    [Fact]
    public void An_amount_with_more_than_two_decimals_is_refused()
    {
        Assert.Throws<ArgumentException>(() => HKIPM.CreatePain(Client(), [Leon with { Amount = 150.005m }]));
    }

    [Fact]
    public void The_payee_iban_is_read_from_the_creditor_account()
    {
        var xml = "<?xml version=\"1.0\"?><Document><CstmrPmtStsRpt><OrgnlPmtInfAndSts><TxInfAndSts><OrgnlEndToEndId>finance-17</OrgnlEndToEndId>"
            + "<TxSts>RCVC</TxSts><OrgnlTxRef><DbtrAcct><Id><IBAN>DE15594500101030227159</IBAN></Id></DbtrAcct>"
            + "<CdtrAcct><Id><IBAN>DE89370400440532013000</IBAN></Id></CdtrAcct></OrgnlTxRef></TxInfAndSts>"
            + "<TxInfAndSts><OrgnlEndToEndId>finance-18</OrgnlEndToEndId><TxSts>RCVC</TxSts></TxInfAndSts></OrgnlPmtInfAndSts></CstmrPmtStsRpt></Document>";
        Assert.Equal("DE89370400440532013000", VopResult.Parse(Hivpp(xml))!.Items[0].Iban);
    }

    [Fact]
    public void An_invalid_iban_in_one_item_refuses_the_whole_order()
    {
        Assert.Throws<ArgumentException>(() => HKIPM.CreatePain(Client(), [Leon, Yassir with { Iban = "DE00123" }]));
    }

    private static string Report(params (string EndToEnd, string Status, string Iban, string? Name)[] items) =>
        "<?xml version=\"1.0\"?><Document><CstmrPmtStsRpt><OrgnlPmtInfAndSts>"
        + string.Concat(items.Select(i => $"<TxInfAndSts><OrgnlEndToEndId>{i.EndToEnd}</OrgnlEndToEndId><TxSts>{i.Status}</TxSts>"
            + (i.Name == null ? "" : $"<StsRsnInf><AddtlInf>{i.Name}</AddtlInf></StsRsnInf>")
            + $"<OrgnlTxRef><CdtrAcct><Id><IBAN>{i.Iban}</IBAN></Id></CdtrAcct></OrgnlTxRef></TxInfAndSts>"))
        + "</OrgnlPmtInfAndSts></CstmrPmtStsRpt></Document>";

    private static string Hivpp(string xml) => $"HIVPP:5:1:3+@6@VOP-02+++{Pain002.Replace(":", "?:")}+@{xml.Length}@{xml}'";

    // The Kreissparkasse's result of 2026-12-11 (orders 26–29): no TxInfAndSts, no PmtInfSts — only the number per status and the
    // group status. finance showed it as a problem although all four matched.
    private const string KskAllMatch = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:pain.002.001.10\"> "
        + "<CstmrPmtStsRpt><GrpHdr><MsgId>FI-HBCI-2026-12-11T16:24:07+01:00</MsgId></GrpHdr><OrgnlGrpInfAndSts><OrgnlMsgId>2026-12-11 16:23:30.903</OrgnlMsgId>"
        + "<OrgnlMsgNmId>pain.001</OrgnlMsgNmId><OrgnlNbOfTxs>4</OrgnlNbOfTxs><GrpSts>RCVC</GrpSts><NbOfTxsPerSts><DtldNbOfTxs>4</DtldNbOfTxs>"
        + "<DtldSts>RCVC</DtldSts></NbOfTxsPerSts> </OrgnlGrpInfAndSts><OrgnlPmtInfAndSts><OrgnlPmtInfId>2026-12-11 16:23:30.903</OrgnlPmtInfId>"
        + "<OrgnlNbOfTxs>4</OrgnlNbOfTxs><NbOfTxsPerSts><DtldNbOfTxs>4</DtldNbOfTxs><DtldSts>RCVC</DtldSts></NbOfTxsPerSts>  </OrgnlPmtInfAndSts> "
        + "</CstmrPmtStsRpt></Document> ";

    [Fact]
    public void A_collective_result_without_items_is_read_from_the_counts_per_status()
    {
        var r = VopResult.Parse(Hivpp(KskAllMatch))!;

        Assert.Empty(r.Items);
        Assert.Equal(VopMatch.Match, r.Match);
    }

    [Fact]
    public void Without_items_the_worst_status_counted_wins()
    {
        var xml = KskAllMatch.Replace("<NbOfTxsPerSts><DtldNbOfTxs>4</DtldNbOfTxs><DtldSts>RCVC</DtldSts></NbOfTxsPerSts>  </OrgnlPmtInfAndSts>",
            "<NbOfTxsPerSts><DtldNbOfTxs>3</DtldNbOfTxs><DtldSts>RCVC</DtldSts></NbOfTxsPerSts><NbOfTxsPerSts><DtldNbOfTxs>1</DtldNbOfTxs>"
            + "<DtldSts>RVNM</DtldSts></NbOfTxsPerSts></OrgnlPmtInfAndSts>");

        Assert.Equal(VopMatch.NoMatch, VopResult.Parse(Hivpp(xml))!.Match);
    }

    [Fact]
    public void Without_items_the_payment_block_status_counts_as_in_hbci4java()
    {
        var xml = KskAllMatch.Replace("<OrgnlNbOfTxs>4</OrgnlNbOfTxs><NbOfTxsPerSts>", "<OrgnlNbOfTxs>4</OrgnlNbOfTxs><PmtInfSts>RVMC</PmtInfSts><NbOfTxsPerSts>");

        Assert.Equal(VopMatch.CloseMatch, VopResult.Parse(Hivpp(xml))!.Match);
    }

    [Fact]
    public void A_collective_check_reports_each_item()
    {
        var r = VopResult.Parse(Hivpp(Report(("finance-17", "RCVC", Leon.Iban, null), ("finance-18", "RVMC", Yassir.Iban, "Yasir Kozha"))))!;

        Assert.Equal(2, r.Items.Count);
        Assert.Equal(new VopItemResult("finance-17", Leon.Iban, VopMatch.Match, null), r.Items[0]);
        Assert.Equal(new VopItemResult("finance-18", Yassir.Iban, VopMatch.CloseMatch, "Yasir Kozha"), r.Items[1]);
        Assert.Equal(VopMatch.CloseMatch, r.Match);   // the worst of all items
    }

    [Fact]
    public void A_collective_check_with_one_deviation_asks_for_consent()
    {
        var raw = "HIRMS:4:2:3+3945::Freigabe kann nicht erteilt werden'"
            + Hivpp(Report(("finance-17", "RCVC", Leon.Iban, null), ("finance-18", "RVNM", Yassir.Iban, null)));
        var r = VopResult.Parse(raw)!;

        Assert.Equal(VopMatch.NoMatch, r.Match);
        Assert.True(FinTsClient.ConsentRequired(["3945"], challengeSent: false));
    }

    private static int CountOf(string s, string part)
    {
        var n = 0;
        for (var i = s.IndexOf(part, StringComparison.Ordinal); i >= 0; i = s.IndexOf(part, i + part.Length, StringComparison.Ordinal))
            n++;
        return n;
    }
}
