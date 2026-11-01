using System.Linq;
using libfintx.Swift;
using Xunit;

namespace libfintx.Tests
{
    /// <summary>
    /// The purpose (SVWZ) comes in lines of at most 27 characters (?20 … ?29). SVWZ joins them as they are, because a
    /// full line may break a word; SVWZText puts a space after a line the bank ended early, where it broke on purpose.
    /// </summary>
    public class Test_PurposeLines
    {
        private static SwiftTransaction Parse(string field86) =>
            MT940.Deserialize($@"
:20:STARTUMSE
:25:59450010/1030728404
:28C:00000/001
:60F:C261029EUR100,00
:61:2610301030DR133,33N005NONREF
:86:{field86}
:62F:C261030EUR-33,33
").Single().SwiftTransactions.Single();

        [Fact]
        public void A_line_ended_early_is_followed_by_a_space()
        {
            // As the Kreissparkasse sends it: ?23 ends early (26 characters), ?24 and ?25 are full and break "Ve|rtrag".
            var tx = Parse("105?00FOLGELASTSCHRIFT?109248?20EREF+AB226299-E01884562?21MREF+XXXXXXXXXXXXXXXX0564?22CRED+XXXXXXXXXXXXXX3475?23SVWZ+Vertrag MF-1912503045?24Weber Philipp bisheriger Ve?25rtrag 6 332541 7 01.11.26 -?26 30.11.26?32MetallRente (Allianz Pensio?33nsfonds AG)");
            Assert.Equal("Vertrag MF-1912503045Weber Philipp bisheriger Vertrag 6 332541 7 01.11.26 - 30.11.26", tx.SVWZ);
            Assert.Equal("Vertrag MF-1912503045 Weber Philipp bisheriger Vertrag 6 332541 7 01.11.26 - 30.11.26", tx.SVWZText);
        }

        [Fact]
        public void A_word_broken_across_a_full_line_stays_whole()
        {
            var tx = Parse("106?00KARTENZAHLUNG?109248?20SVWZ+2026-04-03T17.29?21Debitk.0 2027-12 Original 5?224,00 USD 1 Euro=1,15089514?23USD Wiederkehrende Zahlung?24    Zahl.System VISA Debit?25ABWA+GITHUB, INC.//GITHUB.C?26OM/US/3?32Landesbank Hessen-Thuering");
            Assert.Equal("2026-04-03T17.29 Debitk.0 2027-12 Original 54,00 USD 1 Euro=1,15089514 USD Wiederkehrende Zahlung    Zahl.System VISA Debit", tx.SVWZText);
            Assert.Equal("GITHUB, INC.//GITHUB.COM/US/3", tx.ABWA);
        }
    }
}
