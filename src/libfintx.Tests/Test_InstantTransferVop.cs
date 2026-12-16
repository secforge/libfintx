using System;
using System.Collections.Generic;
using System.Linq;
using libfintx.FinTS;
using libfintx.FinTS.BankParameterData;
using libfintx.FinTS.Data;
using Xunit;

namespace libfintx.Tests;

/// <summary>
/// SEPA instant transfer (HKIPZ, CR0482) with the payee name check (Verification of Payee: HKVPP/HIVPP/HKVPA,
/// "FinTS 3.0 Messages – Geschäftsvorfälle VOP" V1.02). Parameters as the Kreissparkasse Saarpfalz sends them.
/// </summary>
public class Test_InstantTransferVop
{
    private const string Pain002 = "urn:iso:std:iso:20022:tech:xsd:pain.002.001.10";

    // HIVPPS v1: max orders, signatures, security class, then the DEG: max CT-transactions, notice structured,
    // delivery (V complete), batch with one order allowed, number of entries allowed, report formats, VOP orders.
    private const string Hivpps =
        "HIVPPS:82:1:4+1+0+0+1000:N:V:J:N:urn?:iso?:std?:iso?:20022?:tech?:xsd?:pain.002.001.10:HKCCS:HKIPZ:HKCCM'";
    private const string Hipins = "HIPINS:143:1:4+1+1+0+5:38:6:USERID:CUSTID:HKIPZ:J:HKCCS:J:HKVPP:N:HKVPA:N'";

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

    [Fact]
    public void Parameters_name_the_report_format_and_the_orders_that_need_the_check()
    {
        var p = VopParameters.FromBpd(Hipins + Hivpps);

        Assert.NotNull(p);
        Assert.Equal(Pain002, p!.ReportDescriptor);
        Assert.Contains("HKIPZ", p.Orders);
        Assert.Contains("HKCCS", p.Orders);
        Assert.True(p.Requires("HKIPZ"));
        Assert.False(p.Requires("HKCDE"));
    }

    [Fact]
    public void Without_HIVPPS_no_check_is_required()
    {
        Assert.Null(VopParameters.FromBpd(Hipins));
    }

    [Fact]
    public void Check_sends_HKVPP_then_HKIPZ_then_HKTAN_for_HKIPZ()
    {
        var segments = HKIPZ.Build(Client(), "Rohde & Schwarz GmbH", "DE89370400440532013000", "COBADEFFXXX", 17.85m,
            "RE 27910/2026", VopStep.Check(Pain002));

        var list = Helper.SplitSegments(segments).ToList();
        Assert.Equal(3, list.Count);
        Assert.Equal("HKVPP:3:1+urn?:iso?:std?:iso?:20022?:tech?:xsd?:pain.002.001.10", list[0]);   // split drops the "'"
        Assert.StartsWith("HKIPZ:4:1+DE15594500101030227159:SALADE51HOM+urn?:iso?:std?:iso?:20022?:tech?:xsd?:pain.001.001.03+@", list[1]);
        Assert.StartsWith("HKTAN:5:7+4+HKIPZ", list[2]);
    }

    [Fact]
    public void Pain_message_is_a_complete_binary_element_with_the_payment()
    {
        var segments = HKIPZ.Build(Client(), "ServiceKontor Andrea Mueller", "DE89370400440532013000", "COBADEFFXXX",
            17.85m, "RE 27910/2026", VopStep.Check(Pain002));
        var hkipz = Helper.SplitSegments(segments).ElementAt(1);

        var at = hkipz.IndexOf("+@", StringComparison.Ordinal) + 2;
        var end = hkipz.IndexOf('@', at);
        var length = int.Parse(hkipz.Substring(at, end - at));
        var xml = hkipz.Substring(end + 1, length);
        Assert.Equal(hkipz.Length, end + 1 + length);   // exactly the binary element ends the segment
        Assert.Contains("<InstdAmt Ccy=\"EUR\">17.85</InstdAmt>", xml);
        Assert.Contains("<IBAN>DE89370400440532013000</IBAN>", xml);
        Assert.Contains("<ReqdExctnDt>1999-01-01</ReqdExctnDt>", xml);   // never a date for a non-scheduled order
    }

    [Fact]
    public void Confirmation_sends_HKVPA_with_the_VOP_ID_then_the_same_HKIPZ()
    {
        var segments = HKIPZ.Build(Client(), "X", "DE89370400440532013000", "COBADEFFXXX", 1m, "Y",
            VopStep.Confirm("AB+C'D:E"));

        var list = Helper.SplitSegments(segments).ToList();
        Assert.Equal("HKVPA:3:1+@8@AB+C'D:E", list[0]);
        Assert.StartsWith("HKIPZ:4:1+", list[1]);
        Assert.StartsWith("HKTAN:5:7+4+HKIPZ", list[2]);
    }

    [Fact]
    public void Without_a_check_HKIPZ_comes_first()
    {
        var segments = HKIPZ.Build(Client(), "X", "DE89370400440532013000", "COBADEFFXXX", 1m, "Y", VopStep.None);

        var list = Helper.SplitSegments(segments).ToList();
        Assert.StartsWith("HKIPZ:3:1+", list[0]);
        Assert.StartsWith("HKTAN:4:7+4+HKIPZ", list[1]);
    }

    [Fact]
    public void Result_of_a_single_transaction_is_read_from_its_DEG()
    {
        const string response = "HIRMG:2:2+3060::Bitte beachten Sie die enthaltenen Warnungen/Hinweise.'"
            + "HIRMS:4:2:3+3945::Freigabe kann nicht erteilt werden'"
            + "HIVPP:5:1:3+@6@VOP-01+20261103:235959+++"
            + "+DE89370400440532013000::ServiceKontor Andrea Müller::RVMC+Der Name weicht ab?: bitte prüfen.'";

        var r = VopResult.Parse(response);

        Assert.NotNull(r);
        Assert.Equal("VOP-01", r!.VopId);
        Assert.Equal(VopMatch.CloseMatch, r.Match);
        Assert.Equal("DE89370400440532013000", r.Iban);
        Assert.Equal("ServiceKontor Andrea Müller", r.BankName);
        Assert.Equal("Der Name weicht ab: bitte prüfen.", r.Notice);
    }

    [Fact]
    public void Binary_VOP_ID_may_contain_syntax_characters()
    {
        var r = VopResult.Parse("HIVPP:5:1:3+@9@a+b:c'd?e+++++DE89370400440532013000::::RCVC'");

        Assert.Equal("a+b:c'd?e", r!.VopId);
        Assert.Equal(VopMatch.Match, r.Match);
    }

    [Theory]
    [InlineData("RCVC", VopMatch.Match)]
    [InlineData("RVMC", VopMatch.CloseMatch)]
    [InlineData("RVNM", VopMatch.NoMatch)]
    [InlineData("RVNA", VopMatch.NotApplicable)]
    [InlineData("PDNG", VopMatch.Pending)]
    public void Result_codes_map(string code, VopMatch match)
    {
        Assert.Equal(match, VopResult.Parse($"HIVPP:5:1:3+@2@id+++++DE89370400440532013000::::{code}'")!.Match);
    }

    [Fact]
    public void Result_is_read_from_a_pain002_when_the_bank_sends_one()
    {
        const string xml = "<?xml version=\"1.0\"?><Document><CstmrPmtStsRpt><OrgnlPmtInfAndSts><TxInfAndSts>"
            + "<TxSts>RVNM</TxSts><OrgnlTxRef><Cdtr><Pty><Nm>Max Muster</Nm></Pty></Cdtr></OrgnlTxRef>"
            + "</TxInfAndSts></OrgnlPmtInfAndSts></CstmrPmtStsRpt></Document>";
        var response = $"HIVPP:5:1:3+@3@xyz+++{Pain002.Replace(":", "?:")}+@{xml.Length}@{xml}'";

        var r = VopResult.Parse(response);

        Assert.Equal(VopMatch.NoMatch, r!.Match);
        Assert.Equal(xml, r.PaymentStatusReport);
    }

    [Fact]
    public void Pending_answer_carries_polling_id_and_waiting_time_but_no_VOP_ID()
    {
        var r = VopResult.Parse("HIVPP:5:1:3+++@4@P-01+++++2'");

        Assert.Null(r!.VopId);
        Assert.Equal("P-01", r.PollingId);
        Assert.Equal(2, r.WaitSeconds);
    }

    // The Kreissparkasse's first answer to a collective check (2026-12-11): still in progress, with a restart point in 3040. A poll
    // without that restart point was refused with 9210 "VOP-Auftrag ungültig".
    private const string InProgress = "HIRMG:3:2+3060::Bitte beachten Sie die enthaltenen Warnungen/Hinweise.'"
        + "HIRMS:4:2:3+3093::Namensabgleich ist noch in Bearbeitung+3040::Auftrag nur teilweise ausgeführt:notprovided'"
        + "HIRMS:5:2:5+3945::Freigabe kann nicht erteilt werden'HIVPP:6:1:3+++@4@P-01+++++3'";

    [Fact]
    public void The_restart_point_of_3040_is_read()
    {
        Assert.Equal("notprovided", VopResult.RestartPoint(InProgress));
        Assert.Null(VopResult.RestartPoint("HIRMS:4:2:3+3093::Namensabgleich ist noch in Bearbeitung'"));
    }

    [Fact]
    public void A_poll_sends_descriptor_polling_id_and_restart_point()
    {
        var poll = HKIPZ.BuildPoll(Client(), "urn:iso:std:iso:20022:tech:xsd:pain.002.001.10", "P-01", "notprovided");

        Assert.Equal("HKVPP:3:1+urn?:iso?:std?:iso?:20022?:tech?:xsd?:pain.002.001.10+@4@P-01++notprovided'", poll);
    }

    [Fact]
    public void Polled_parts_of_a_collective_result_are_combined()
    {
        static string Item(string id, string status) =>
            $"<TxInfAndSts><OrgnlEndToEndId>{id}</OrgnlEndToEndId><TxSts>{status}</TxSts></TxInfAndSts>";
        static string Hivpp(string items)
        {
            var xml = $"<Document><CstmrPmtStsRpt>{items}</CstmrPmtStsRpt></Document>";
            return $"HIVPP:5:1:3+@6@VOP-02+++urn?:iso?:std?:iso?:20022?:tech?:xsd?:pain.002.001.10+@{xml.Length}@{xml}'";
        }
        var first = VopResult.Parse(Hivpp(Item("finance-22", "RCVC") + Item("finance-23", "RCVC")))!;
        var second = VopResult.Parse(Hivpp(Item("finance-24", "RVMC")))!;

        var all = VopResult.Combine(first, second);

        Assert.Equal(new[] { "finance-22", "finance-23", "finance-24" }, all.Items.Select(i => i.EndToEndId));
        Assert.Equal(VopMatch.CloseMatch, all.Match);
        Assert.Equal("VOP-02", all.VopId);
    }

    [Fact]
    public void No_HIVPP_no_result()
    {
        Assert.Null(VopResult.Parse("HIRMG:2:2+0010::Nachricht entgegengenommen.'"));
    }

    [Theory]
    [InlineData(new[] { "3091", "0030" }, true, false)]    // match: TAN only
    [InlineData(new[] { "3945", "3090" }, false, true)]    // close/no match: confirm first
    [InlineData(new[] { "3945", "0030" }, true, true)]     // 3945 voids even a challenge, also with a match
    [InlineData(new[] { "3090" }, false, true)]            // no challenge, no 3091: confirm first
    [InlineData(new[] { "0030" }, true, false)]            // a challenge without 3945: TAN
    public void Consent_follows_the_return_codes(string[] codes, bool challengeSent, bool consent)
    {
        Assert.Equal(consent, FinTsClient.ConsentRequired(codes, challengeSent));
    }

    [Fact]
    public void Confirmation_resends_exactly_the_checked_pain_message()
    {
        var client = Client();
        var xml = HKIPZ.CreatePain(client, "ServiceKontor", "DE89370400440532013000", "", 17.85m, "RE 27910/2026");
        System.Threading.Thread.Sleep(5);   // a rebuilt message would carry a new MsgId/CreDtTm

        var check = Helper.SplitSegments(HKIPZ.Build(client, xml, VopStep.Check(Pain002))).ElementAt(1);
        var confirm = Helper.SplitSegments(HKIPZ.Build(client, xml, VopStep.Confirm("VOP-01"))).ElementAt(1);

        Assert.Equal(check, confirm);
    }

    [Theory]
    [InlineData("COBADEFF")]
    [InlineData("COBADEFFXXX")]
    [InlineData("")]
    public void A_BIC_or_none_is_accepted(string bic)
    {
        HKIPZ.CreatePain(Client(), "X", "DE89370400440532013000", bic, 1m, "Y");
    }

    [Theory]
    [InlineData("COBADEFF</BIC></FinInstnId></CdtrAgt>")]
    [InlineData("cobadeff")]
    [InlineData("COBADEF")]
    [InlineData("COBADEFF\n")]
    public void Anything_but_a_BIC_is_refused_before_it_reaches_the_XML(string bic)
    {
        Assert.Throws<ArgumentException>(() => HKIPZ.CreatePain(Client(), "X", "DE89370400440532013000", bic, 1m, "Y"));
    }

    private static HBCIDialogResult Answer(params string[] codes) =>
        new HBCIDialogResult(codes.Select(c => new HBCIBankMessage(c, "")), "");

    [Fact]
    public void Execution_without_TAN_is_recognised_only_without_a_challenge()
    {
        // VOP E.8.1 point 2: executed directly means 3091 (no HKVPA needed) together with 3076 (no SCA).
        Assert.True(FinTsClient.ExecutedWithoutTan(Answer("3091", "3076", "0020")));
        Assert.True(FinTsClient.ExecutedWithoutTan(Answer("3091", "3076")));
        // Kreissparkasse, 2026-11-03, no match: 3076 on HKTAN only says the step needs no SCA — 3945 voids it.
        Assert.False(FinTsClient.ExecutedWithoutTan(Answer("3060", "3090", "3945", "3076")));
        Assert.False(FinTsClient.ExecutedWithoutTan(Answer("0010", "0020")));      // 0020 alone may be the check's
        Assert.False(FinTsClient.ExecutedWithoutTan(Answer("3091", "0030")));      // match: TAN still needed
        Assert.False(FinTsClient.ExecutedWithoutTan(Answer("0020", "0030")));      // a challenge comes first
        Assert.False(FinTsClient.ExecutedWithoutTan(Answer("3945", "3090")));
    }

    [Theory]
    [InlineData("DE89370400440532013000</IBAN></Id>")]
    [InlineData("DE89370400440532013000\n")]
    [InlineData("DE89370400440532013001")]   // checksum
    [InlineData("de89370400440532013000")]
    [InlineData("")]
    public void Anything_but_a_valid_IBAN_is_refused_before_it_reaches_the_XML(string iban)
    {
        Assert.Throws<ArgumentException>(() => HKIPZ.CreatePain(Client(), "X", iban, "", 1m, "Y"));
    }

    [Fact]
    public void Kreissparkasse_no_match_answer_is_read_and_asks_for_consent()
    {
        // The answer of 2026-11-03 (VOP-ID and IBAN replaced, same lengths and layout).
        const string answer = "HIRMG:3:2+3060::Bitte beachten Sie die enthaltenen Warnungen/Hinweise.'"
            + "HIRMS:4:2:3+3090::Bitte Ergebnis des Namensabgleichs prüfen'"
            + "HIRMS:5:2:5+3945::Freigabe kann nicht erteilt werden+3076::Starke Kundenauthentifizierung nicht notwendig.'"
            + "HIVPP:6:1:3+@32@5165-11-03-19.58.41.123456784826+++++DE75590501010210035390::::RVNM"
            + "+Ohne die Beachtung des Ergebnisses der Empfängerüberprüfung könnte der Betrag auf ein Konto gelangen.'"
            + "HITAN:7:6:5+4++noref+nochallenge'";

        var r = VopResult.Parse(answer);
        Assert.Equal(VopMatch.NoMatch, r!.Match);
        Assert.Equal("5165-11-03-19.58.41.123456784826", r.VopId);
        Assert.Equal("DE75590501010210035390", r.Iban);
        Assert.StartsWith("Ohne die Beachtung", r.Notice);

        var codes = new[] { "3060", "3090", "3945", "3076" };
        Assert.True(FinTsClient.ConsentRequired(codes, false));
        Assert.False(FinTsClient.ExecutedWithoutTan(Answer(codes)));
    }

    [Fact]
    public void HIVPP_inside_the_encryption_envelope_is_found()
    {
        // Bank answers come wrapped: HNHBK, HNVSK, HNVSD with the segments as one binary element, HNHBS.
        const string inner = "HIRMG:3:2+3060::Hinweise.'HIRMS:4:2:3+3090::Bitte Ergebnis des Namensabgleichs prüfen'"
            + "HIVPP:6:1:3+@5@VOP-1+++++DE75590501010210035390::::RVNM+Text'";
        var message = "HNHBK:1:3+000000000999+300+DIALOG+2'HNVSK:998:3+PIN:2+998+1+2::SYS+1:20261103:195841+2:2:13:@8@00000000:5:1+280:59450010:USER:V:0:0+0'"
            + $"HNVSD:999:1+@{inner.Length}@{inner}'HNHBS:3:1+2'";

        var r = VopResult.Parse(message);

        Assert.NotNull(r);
        Assert.Equal(VopMatch.NoMatch, r!.Match);
        Assert.Equal("VOP-1", r.VopId);
    }

    [Fact]
    public void A_nested_envelope_is_not_unpacked_again()
    {
        var message = "HNVSD:999:1+@4@HNVS'";
        for (var i = 0; i < 20_000; i++)
            message = $"HNVSD:999:1+@{message.Length}@{message}'";

        Assert.Null(VopResult.Parse(message));   // no stack overflow, nothing found
    }

    [Fact]
    public void Order_identification_is_read_from_HIIPZ()
    {
        // Kreissparkasse, 2026-11-03, answer to the TAN of an instant transfer (order id shortened).
        const string answer = "HIRMG:3:2+0010::Nachricht entgegengenommen.'HIRMS:4:2:3+0010::Der Auftrag wurde entgegengenommen.'"
            + "HITAN:5:6:3+2++3379-11-03-20.33.04.904805'HIIPZ:6:1:3+SALADE51HOM-M12345678904958b2'";

        Assert.Equal("SALADE51HOM-M12345678904958b2", FinTsClient.InstantOrderId(answer));
        Assert.Null(FinTsClient.InstantOrderId("HIRMG:3:2+0010::Nachricht entgegengenommen.'"));
    }

    [Fact]
    public void Order_identification_is_read_from_HIIPM()
    {
        // Kreissparkasse, 2026-12-16, answer to the TAN of an 8-payee salary collective (HKIPM): only 0010, but HIIPM with the id.
        const string answer = "HIRMG:3:2+0010::Nachricht entgegengenommen.'HIRMS:4:2:3+0010::Der Auftrag wurde entgegengenommen.'"
            + "HITAN:5:6:3+2++7187-12-16-19.01.28.950486'HIIPM:6:1:3+7187-12-16-19.01.28.950486'";

        Assert.Equal("7187-12-16-19.01.28.950486", FinTsClient.InstantOrderId(answer));
    }

    [Fact]
    public void Status_queries_back_off_to_every_30_seconds_without_end()
    {
        var waits = Enumerable.Range(1, 8).Select(q => FinTsClient.InstantStatusDelay(q).TotalSeconds).ToArray();

        Assert.Equal(new[] { 2.0, 4, 8, 15, 30, 30, 30, 30 }, waits);
        Assert.Equal(30, FinTsClient.InstantStatusDelay(10_000).TotalSeconds);
    }

    // Kreissparkasse BPD, 2026-12-16 (hbci4java InstUebSEPAStatusPar1: max orders, min signatures, security class, ParInstUebSEPAStatus
    // with minwait first, then the pain formats).
    private const string Hiipss =
        "HIIPSS:23:1:4+1+1+0+10:urn?:iso?:std?:iso?:20022?:tech?:xsd?:pain.001.001.03:urn?:iso?:std?:iso?:20022?:tech?:xsd?:pain.001.001.09'";

    [Fact]
    public void Minimum_wait_between_status_queries_is_read_from_HIIPSS()
    {
        Assert.Equal(10, FinTsClient.InstantStatusMinWait(Hipins + Hiipss + Hivpps).TotalSeconds);
        Assert.Equal(25, FinTsClient.InstantStatusMinWait(Hiipss.Replace("+0+10:", "+0+25:", StringComparison.Ordinal)).TotalSeconds);
        Assert.Equal(0, FinTsClient.InstantStatusMinWait("HIIPSS:23:1:4+1+1+0+0'").TotalSeconds);
    }

    [Fact]
    public void Without_a_readable_HIIPSS_the_minimum_wait_is_10_seconds()
    {
        Assert.Equal(10, FinTsClient.InstantStatusMinWait(null).TotalSeconds);
        Assert.Equal(10, FinTsClient.InstantStatusMinWait(Hipins + Hivpps).TotalSeconds);
        Assert.Equal(10, FinTsClient.InstantStatusMinWait("HIIPSS:23:1:4+1+1+0+x:urn'").TotalSeconds);
        Assert.Equal(10, FinTsClient.InstantStatusMinWait("HIIPSS:23:1:4+1+1+0'").TotalSeconds);
    }

    [Fact]
    public void Status_queries_never_come_sooner_than_the_banks_minimum_wait()
    {
        var minWait = FinTsClient.InstantStatusMinWait(Hiipss);
        var waits = Enumerable.Range(1, 6).Select(q => FinTsClient.InstantStatusDelay(q, minWait).TotalSeconds).ToArray();

        Assert.Equal(new[] { 10.0, 10, 10, 15, 30, 30 }, waits);
        Assert.Equal(new[] { 2.0, 4, 8, 15, 30 },
            Enumerable.Range(1, 5).Select(q => FinTsClient.InstantStatusDelay(q, TimeSpan.Zero).TotalSeconds).ToArray());
    }

    private static HBCIDialogResult StatusAnswer(string raw) =>
        new HBCIDialogResult(Helper.SplitSegments(raw).Where(s => s.StartsWith("HIRMS", StringComparison.Ordinal) || s.StartsWith("HIRMG", StringComparison.Ordinal))
            .SelectMany(s => s.Split('+').Skip(1)).Select(e => e.Split(':')).Select(p => new HBCIBankMessage(p[0], p.Length > 2 ? p[2] : "")), raw);

    // HIIPS v1 (hbci4java InstUebSEPAStatusRes1): account, pain descriptor, pain (binary), order id, ccode, orderstatus.
    private const string Pain = "<Document/>";
    private static string Hiips(string ccode, string orderStatus) =>
        "HIIPS:5:1:3+DE15594500101030227159:SALADE51HOM+urn?:iso?:std?:iso?:20022?:tech?:xsd?:pain.001.001.03"
        + $"+@{Pain.Length}@{Pain}+7187-12-16-19.01.28.950486+{ccode}+{orderStatus}'";

    [Fact]
    public void Status_answer_fields_are_read_from_HIIPS()
    {
        Assert.Equal(("7", (string?) "2"), FinTsClient.InstantStatusSegment(Hiips("2", "7")));
        Assert.Equal(("5", (string?) null), FinTsClient.InstantStatusSegment(Hiips("", "5")));
        Assert.Equal(((string?) null, (string?) null), FinTsClient.InstantStatusSegment("HIRMG:3:2+0010::ok'"));
    }

    [Fact]
    public void Status_answer_executed_settles_the_order()
    {
        var answer = StatusAnswer("HIRMG:3:2+0010::Nachricht entgegengenommen.'HIRMS:4:2:3+0020::Auftrag ausgeführt.'" + Hiips("", "5"));

        var status = FinTsClient.ClassifyInstantStatus(answer);

        Assert.Equal(InstantStatus.Executed, status.Status);
        Assert.Equal("5", status.OrderStatus);
    }

    [Fact]
    public void Status_answer_3045_asks_again()
    {
        var answer = StatusAnswer("HIRMG:3:2+0010::Nachricht entgegengenommen.'HIRMS:4:2:3+0020::Ok.+3045::Statusabfrage HKIPS veranlassen.'"
            + Hiips("", "3"));

        Assert.Equal(InstantStatus.Pending, FinTsClient.ClassifyInstantStatus(answer).Status);
        Assert.Equal(InstantStatus.Pending, FinTsClient.ClassifyInstantStatus(Answer("0010")).Status);
    }

    [Fact]
    public void Status_answer_with_a_reason_for_non_execution_fails_the_order()
    {
        var answer = StatusAnswer("HIRMG:3:2+0010::Nachricht entgegengenommen.'HIRMS:4:2:3+0020::Ok.'" + Hiips("2", "7"));

        var status = FinTsClient.ClassifyInstantStatus(answer);

        Assert.Equal(InstantStatus.Failed, status.Status);
        Assert.Equal("2", status.CancellationCode);
    }

    [Theory]
    [InlineData("9210")]   // the bank does not accept the id for HKIPS
    [InlineData("9800")]   // dialog ended
    [InlineData("9050")]
    public void An_error_answer_to_the_status_query_never_fails_the_order(string code)
    {
        var status = FinTsClient.ClassifyInstantStatus(Answer("0010", code));

        Assert.Equal(InstantStatus.QueryFailed, status.Status);
        Assert.Null(status.CancellationCode);
        Assert.False(status.Status is InstantStatus.Failed or InstantStatus.Executed);
    }

    [Fact]
    public void An_error_answer_together_with_0020_is_still_only_a_failed_query()
    {
        Assert.Equal(InstantStatus.QueryFailed, FinTsClient.ClassifyInstantStatus(Answer("0020", "9010")).Status);
    }

    [Fact]
    public void Status_query_sends_account_pain_format_and_order_id()
    {
        var segments = HKIPZ.BuildStatusQuery(Client(), "SALADE51HOM-M1234:5+6'7");

        Assert.Equal("HKIPS:3:1+DE15594500101030227159:SALADE51HOM+urn?:iso?:std?:iso?:20022?:tech?:xsd?:pain.001.001.03"
            + "+SALADE51HOM-M1234?:5?+6?'7", Helper.SplitSegments(segments).Single());
    }

    [Theory]
    [InlineData(new[] { "0010", "0020" }, true)]
    [InlineData(new[] { "9210" }, true)]
    [InlineData(new[] { "0010", "3045" }, false)]   // ask again
    [InlineData(new[] { "0010" }, false)]           // accepted, not yet executed
    public void Status_is_final_on_execution_or_error(string[] codes, bool final)
    {
        Assert.Equal(final, FinTsClient.InstantStatusFinal(Answer(codes)));
    }
}
