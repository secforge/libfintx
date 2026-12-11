/*	
 * 	
 *  This file is part of libfintx.
 *  
 *  Copyright (C) 2016 - 2022 Torsten Klinger
 * 	E-Mail: torsten.klinger@googlemail.com
 *  
 *  This program is free software; you can redistribute it and/or
 *  modify it under the terms of the GNU Lesser General Public
 *  License as published by the Free Software Foundation; either
 *  version 3 of the License, or (at your option) any later version.
 *
 *  This program is distributed in the hope that it will be useful,
 *  but WITHOUT ANY WARRANTY; without even the implied warranty of
 *  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU
 *  Lesser General Public License for more details.
 *
 *  You should have received a copy of the GNU Lesser General Public License
 *  along with this program; if not, write to the Free Software Foundation,
 *  Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.
 * 	
 */

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security;
using libfintx.Globals;
using libfintx.Sepa.Helper;

namespace libfintx.Sepa
{
    /// <summary>One credit transfer of a collective order (CreateCollective).</summary>
#nullable enable
    public sealed record CollectiveItem(string Name, string Iban, string? Bic, decimal Amount, string Purpose, string EndToEndId);
#nullable restore

    public static class pain00100103
    {
        /// <summary>
        /// A collective credit transfer (HKIPM, also HKCCM): one payment info with <paramref name="items"/>, batch booking, the
        /// sum in group header and payment info; requested day 1999-01-01 like a non-scheduled single order (HKIPZ).
        /// </summary>
        public static string CreateCollective(string debtorName, string debtorIban, string debtorBic, IReadOnlyList<CollectiveItem> items)
        {
            var now = DateTime.Now;
            var msgId = $"{now:yyyy-MM-dd HH:mm:ss.fff}";
            string Money(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);
            var sum = Money(items.Sum(i => i.Amount));
            var debtor = SepaHelper.Escape(debtorName);
            var count = items.Count.ToString(CultureInfo.InvariantCulture);
            var sb = new System.Text.StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>")
              .Append("<Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:pain.001.001.03\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:schemaLocation=\"urn:iso:std:iso:20022:tech:xsd:pain.001.001.03 pain.001.001.03.xsd\">")
              .Append("<CstmrCdtTrfInitn><GrpHdr><MsgId>").Append(msgId).Append("</MsgId><CreDtTm>").Append($"{now:s}").Append("</CreDtTm>")
              .Append("<NbOfTxs>").Append(count).Append("</NbOfTxs><CtrlSum>").Append(sum).Append("</CtrlSum>")
              .Append("<InitgPty><Nm>").Append(debtor).Append("</Nm></InitgPty></GrpHdr>")
              .Append("<PmtInf><PmtInfId>").Append(msgId).Append("</PmtInfId><PmtMtd>TRF</PmtMtd><BtchBookg>true</BtchBookg>")
              .Append("<NbOfTxs>").Append(count).Append("</NbOfTxs><CtrlSum>").Append(sum).Append("</CtrlSum>")
              .Append("<PmtTpInf><SvcLvl><Cd>SEPA</Cd></SvcLvl></PmtTpInf><ReqdExctnDt>1999-01-01</ReqdExctnDt>")
              .Append("<Dbtr><Nm>").Append(debtor).Append("</Nm></Dbtr><DbtrAcct><Id><IBAN>").Append(debtorIban).Append("</IBAN></Id></DbtrAcct>")
              .Append("<DbtrAgt><FinInstnId><BIC>").Append(debtorBic).Append("</BIC></FinInstnId></DbtrAgt><ChrgBr>SLEV</ChrgBr>");
            foreach (var item in items)
            {
                sb.Append("<CdtTrfTxInf><PmtId><EndToEndId>").Append(SepaHelper.Escape(item.EndToEndId)).Append("</EndToEndId></PmtId>")
                  .Append("<Amt><InstdAmt Ccy=\"EUR\">").Append(Money(item.Amount)).Append("</InstdAmt></Amt>");
                if (!string.IsNullOrWhiteSpace(item.Bic))
                    sb.Append("<CdtrAgt><FinInstnId><BIC>").Append(item.Bic).Append("</BIC></FinInstnId></CdtrAgt>");
                sb.Append("<Cdtr><Nm>").Append(SepaHelper.Escape(item.Name)).Append("</Nm></Cdtr>")
                  .Append("<CdtrAcct><Id><IBAN>").Append(item.Iban).Append("</IBAN></Id></CdtrAcct>")
                  .Append("<RmtInf><Ustrd>").Append(SepaHelper.Escape(item.Purpose)).Append("</Ustrd></RmtInf></CdtTrfTxInf>");
            }
            sb.Append("</PmtInf></CstmrCdtTrfInitn></Document>");
            return sb.ToString();
        }

        /// <summary>
        /// Create pain version 00100103
        /// </summary>
        /// <param name="Accountholder"></param>
        /// <param name="AccountholderIBAN"></param>
        /// <param name="AccountholderBIC"></param>
        /// <param name="Receiver"></param>
        /// <param name="ReceiverIBAN"></param>
        /// <param name="ReceiverBIC"></param>
        /// <param name="Amount"></param>
        /// <param name="Usage"></param>
        /// <param name="ExecutionDay"></param>
        /// <returns></returns>
        public static string Create(string Accountholder, string AccountholderIBAN, string AccountholderBIC, string Receiver, string ReceiverIBAN, string ReceiverBIC, decimal Amount, string Usage, DateTime ExecutionDay)
        {
            DateTime datetime = DateTime.Now;
            var creDtTm = $"{datetime:s}";
            var msgId = $"{datetime:yyyy-MM-dd HH:mm:ss.fff}";
            var pmtInfId = msgId;

            var Amount_ = Amount.ToString(CultureInfo.InvariantCulture);

            var Accountholder_ = SepaHelper.Escape(Accountholder);
            var Receiver_ = SepaHelper.Escape(Receiver);
            var Usage_ = SepaHelper.Escape(Usage);

            string Message = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:pain.001.001.03\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:schemaLocation=\"urn:iso:std:iso:20022:tech:xsd:pain.001.001.03 pain.001.001.03.xsd\">" +
                "<CstmrCdtTrfInitn>" +
                    "<GrpHdr>" +
                        "<MsgId>" + msgId + "</MsgId>" +
                        "<CreDtTm>" + creDtTm + "</CreDtTm>" +
                        "<NbOfTxs>1</NbOfTxs>" +
                        "<CtrlSum>" + Amount_ + "</CtrlSum>" +
                        "<InitgPty>" +
                        "<Nm>" + Accountholder_ + "</Nm>" +
                        "</InitgPty>" +
                    "</GrpHdr>" +
                    "<PmtInf>" +
                        "<PmtInfId>" + pmtInfId + "</PmtInfId>" +
                        "<PmtMtd>TRF</PmtMtd>" +
                        "<NbOfTxs>1</NbOfTxs>" +
                        "<CtrlSum>" + Amount_ + "</CtrlSum>" +
                        "<PmtTpInf>" +
                            "<SvcLvl>" +
                                "<Cd>SEPA</Cd>" +
                            "</SvcLvl>" +
                        "</PmtTpInf>" +
                        "<ReqdExctnDt>" + $"{ExecutionDay:yyyy-MM-dd}" + "</ReqdExctnDt>" +
                        "<Dbtr>" +
                            "<Nm>" + Accountholder_ + "</Nm>" +
                        "</Dbtr>" +
                        "<DbtrAcct>" +
                            "<Id>" +
                                "<IBAN>" + AccountholderIBAN + "</IBAN>" +
                            "</Id>" +
                        "</DbtrAcct>" +
                        "<DbtrAgt>" +
                            "<FinInstnId>" +
                                "<BIC>" + AccountholderBIC + "</BIC>" +
                            "</FinInstnId>" +
                        "</DbtrAgt>" +
                        "<ChrgBr>SLEV</ChrgBr>" +
                        "<CdtTrfTxInf>" +
                            "<PmtId>" +
                                "<EndToEndId>NOTPROVIDED</EndToEndId>" +
                            "</PmtId>" +
                            "<Amt>" +
                                "<InstdAmt Ccy=\"EUR\">" + Amount_ + "</InstdAmt>" +
                            "</Amt>" +
                            // IBAN only within the SEPA area: without a BIC the creditor agent is left out.
                            (string.IsNullOrWhiteSpace(ReceiverBIC) ? "" :
                            "<CdtrAgt>" +
                                "<FinInstnId>" +
                                    "<BIC>" + ReceiverBIC + "</BIC>" +
                                "</FinInstnId>" +
                            "</CdtrAgt>") +
                            "<Cdtr>" +
                                "<Nm>" + Receiver_ + "</Nm>" +
                            "</Cdtr>" +
                            "<CdtrAcct>" +
                                "<Id>" +
                                    "<IBAN>" + ReceiverIBAN + "</IBAN>" +
                                "</Id>" +
                            "</CdtrAcct>" +
                            "<RmtInf>" +
                                "<Ustrd>" + Usage_ + "</Ustrd>" +
                            "</RmtInf>" +
                        "</CdtTrfTxInf>" +
                    "</PmtInf>" +
                "</CstmrCdtTrfInitn>" +
                "</Document>" +
                "'";

            return Message;
        }

        /// <summary>
        /// Create pain version 00100103
        /// Collective -> approximately 1.000 payments in the order are possible -> This depends on the bank
        /// </summary>
        /// <param name="Accountholder"></param>
        /// <param name="AccountholderIBAN"></param>
        /// <param name="AccountholderBIC"></param>
        /// <param name="PainData"></param>
        /// <param name="NumberofTransactions"></param>
        /// <param name="TotalAmount"></param>
        /// <param name="ExecutionDay"></param>
        /// <returns></returns>
        public static string Create(string Accountholder, string AccountholderIBAN, string AccountholderBIC, List<Pain00100203CtData> PainData, string NumberofTransactions, decimal TotalAmount, DateTime ExecutionDay)
        {
            var RndNr = Guid.NewGuid().ToString();

            if (RndNr.Length > 20)
                RndNr = RndNr.Substring(0, 20);

            var RndNr_ = Guid.NewGuid().ToString();

            if (RndNr_.Length > 20)
                RndNr_ = RndNr_.Substring(0, 20);

            DateTime datetime = DateTime.Now;
            var datetime_ = string.Format("{0:s}", datetime);

            var Amount_ = TotalAmount.ToString(CultureInfo.InvariantCulture);

            string Message = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:pain.001.001.03\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:schemaLocation=\"urn:iso:std:iso:20022:tech:xsd:pain.001.001.03 pain.001.001.03.xsd\">" +
                "<CstmrCdtTrfInitn>" +
                "<GrpHdr>" +
                "<MsgId>" + FinTsGlobals.Buildname + "-" + RndNr.ToString().Replace("-", "") + "</MsgId>" +
                "<CreDtTm>" + datetime_ + "</CreDtTm>" +
                "<NbOfTxs>" + NumberofTransactions + "</NbOfTxs>" +
                "<CtrlSum>" + Amount_ + "</CtrlSum>" +
                "<InitgPty>" +
                "<Nm>" + SepaHelper.Escape(Accountholder) + "</Nm>" +
                "</InitgPty>" +
                "</GrpHdr>" +
                "<PmtInf>" +
                "<PmtInfId>" + FinTsGlobals.Buildname + "-" + RndNr_.ToString().Replace("-", "") + "</PmtInfId>" +
                "<PmtMtd>TRF</PmtMtd>" +
                "<Cd>SEPA</Cd>" +
                "</SvcLvl>" +
                "</PmtTpInf>" +
                "<ReqdExctnDt>" + ExecutionDay.ToString("yyyy-MM-dd") + "</ReqdExctnDt>" +
                "<Dbtr>" +
                "<Nm>" + SepaHelper.Escape(Accountholder) + "</Nm>" +
                "</Dbtr>" +
                "<DbtrAcct>" +
                "<Id>" +
                "<IBAN>" + AccountholderIBAN + "</IBAN>" +
                "</Id>" +
                "</DbtrAcct>" +
                "<DbtrAgt>" +
                "<FinInstnId>" +
                "<BIC>" + AccountholderBIC + "</BIC>" +
                "</FinInstnId>" +
                "</DbtrAgt>" +
                "<ChrgBr>SLEV</ChrgBr>" +
                "<CdtTrfTxInf>";

            foreach (var transaction in PainData)
            {
                var Amount__ = transaction.Amount.ToString(CultureInfo.InvariantCulture);

                string Message_ = "<PmtId>" +
                    "<EndToEndId>NOTPROVIDED</EndToEndId>" +
                    "</PmtId>" +
                    "<Amt>" +
                    "<InstdAmt Ccy=\"EUR\">" + Amount__ + "</InstdAmt>" +
                    "</Amt>" +
                    (string.IsNullOrWhiteSpace(transaction.ReceiverBic) ? "" :
                    "<CdtrAgt>" +
                    "<FinInstnId>" +
                    "<BIC>" + transaction.ReceiverBic + "</BIC>" +
                    "</FinInstnId>" +
                    "</CdtrAgt>") +
                    "<Cdtr>" +
                    "<Nm>" + SepaHelper.Escape(transaction.Receiver) + "</Nm>" +
                    "</Cdtr>" +
                    "<CdtrAcct>" +
                    "<Id>" +
                    "<IBAN>" + transaction.ReceiverIban + "</IBAN>" +
                    "</Id>" + "</CdtrAcct>" +
                    "<RmtInf>" +
                    "<Ustrd>" + SepaHelper.Escape(transaction.Usage) + "</Ustrd>" +
                    "</RmtInf>" +
                    "</CdtTrfTxInf>" +
                    "</PmtInf>";

                Message = Message + Message_;
            }

            string Message__ = "</CstmrCdtTrfInitn>" +
                "</Document>" +
                "'";

            Message = Message + Message__;

            return Message;
        }
    }
}
