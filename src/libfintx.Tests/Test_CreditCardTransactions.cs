using libfintx.FinTS;
using Xunit;

namespace libfintx.Tests
{
    /// <summary>
    /// DIKKU transaction records as the Kreissparkasse Saarpfalz sends them (card numbers masked). A purchase in a
    /// foreign currency carries the original amount in columns 4–6 and the booked EUR amount in columns 8–10.
    /// </summary>
    public class Test_CreditCardTransactions
    {
        private const string Usd =
            "XXXXXXXXXXXX6200:20260511:20260512::10,:USD:D:1,174601:8,6:EUR:D:GITHUB, INC.SAN FRANCISCOUS:10,00 USD, EURO-KURS  1,174601::::::::J:XXXXXXXXXXXXXXXX0001:7372:20260525::inkl. 1,00% Einsatz Fremdw. EUR   0,09-";
        private const string Eur =
            "XXXXXXXXXXXX6200:20261010:20261012::278,31:EUR:D:1,:278,31:EUR:D:C24* C24 MIETWAGEN SCHAUGSBURG     DE:::::::::J:XXXXXXXXXXXXXXXX0001:4121:20261025";
        private const string Repayment =
            "XXXXXXXXXXXX6200:20260522:20260522::8,6:EUR:C:1,:8,6:EUR:C:Einzug des Rechnungsbetrages:::::::::J:XXXXXXXXXXXXXXXX0001::20260525";
        private const string Short = "XXXXXXXXXXXX6200:20260511:20260512::29,6:EUR:D";

        [Fact]
        public void A_foreign_purchase_is_booked_in_euro_and_keeps_the_original_amount()
        {
            var tx = FinTsClient.TryParseTxDeg(Usd);
            Assert.Equal(-8.6m, tx.Amount);
            Assert.Equal("EUR", tx.Currency);
            Assert.Equal(-10m, tx.OriginalAmount);
            Assert.Equal("USD", tx.OriginalCurrency);
            Assert.Equal(1.174601m, tx.ExchangeRate);
            Assert.Equal("GITHUB, INC.SAN FRANCISCOUS", tx.MerchantName);
            Assert.Equal("10,00 USD, EURO-KURS  1,174601", tx.Description);
            Assert.Equal("inkl. 1,00% Einsatz Fremdw. EUR   0,09-", tx.FeeText);
            Assert.Equal("7372", tx.TransactionId);
        }

        [Fact]
        public void A_euro_purchase_and_a_repayment_are_unchanged()
        {
            var eur = FinTsClient.TryParseTxDeg(Eur);
            Assert.Equal(-278.31m, eur.Amount);
            Assert.Equal("EUR", eur.Currency);
            Assert.Null(eur.Description);
            Assert.Null(eur.FeeText);
            var repayment = FinTsClient.TryParseTxDeg(Repayment);
            Assert.Equal(8.6m, repayment.Amount);
            Assert.Equal("Einzug des Rechnungsbetrages", repayment.MerchantName);
        }

        [Fact]
        public void A_record_without_the_booked_amount_falls_back_to_the_original()
        {
            var tx = FinTsClient.TryParseTxDeg(Short);
            Assert.Equal(-29.6m, tx.Amount);
            Assert.Equal("EUR", tx.Currency);
        }
    }
}
