using System.Collections.Generic;
using System.Globalization;
using System.Text;
using CoreXml.Iso20022;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Iso20022.Tests;

public sealed class Iso20022EnvelopeOptimizationTests
{
    private static string BuildPain001(
        int txCount = 1,
        string extraInnerXml = "",
        string nmText = "Acme Corp",
        string firstAmount = "10.00")
    {
        var sb = new StringBuilder(txCount * 256 + 1024);
        sb.Append(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<BizMsg>" +
            "<AppHdr xmlns=\"urn:iso:std:iso:20022:tech:xsd:head.001.001.03\">" +
            "<Fr><FIId><FinInstnId><BICFI>AAAAGB2LXXX</BICFI></FinInstnId></FIId></Fr>" +
            "<To><FIId><FinInstnId><BICFI>BBBBGB2LXXX</BICFI></FinInstnId></FIId></To>" +
            "<BizMsgIdr>MSG-OPT-001</BizMsgIdr>" +
            "<MsgDefIdr>pain.001.001.11</MsgDefIdr>" +
            "<CreDt>2026-12-21T12:00:00Z</CreDt>" +
            "</AppHdr>" +
            "<Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:pain.001.001.11\">" +
            "<CstmrCdtTrfInitn>" +
            "<GrpHdr>" +
            "<MsgId>GRP-OPT-001</MsgId>" +
            "<CreDtTm>2026-12-21T12:00:00Z</CreDtTm>" +
            "<NbOfTxs>");
        sb.Append(CultureInfo.InvariantCulture, $"{txCount}</NbOfTxs></GrpHdr><PmtInf>");
        sb.Append(extraInnerXml);
        for (int i = 0; i < txCount; i++)
        {
            string amt = i == 0 ? firstAmount : "25.50";
            sb.Append(CultureInfo.InvariantCulture,
                $"<CdtTrfTxInf><PmtId><EndToEndId>E2E-{i:D5}</EndToEndId></PmtId><Amt><InstdAmt Ccy=\"USD\">{amt}</InstdAmt></Amt><Cdtr><Nm>{nmText}</Nm></Cdtr><Purp><Cd>SALA</Cd></Purp></CdtTrfTxInf>");
        }
        sb.Append("</PmtInf></CstmrCdtTrfInitn></Document></BizMsg>");
        return sb.ToString();
    }

    [Test]
    public void Non_ascii_charset_violation_preserves_exact_utf16_position_and_message()
    {
        // "café😀": 'c'(0) 'a'(1) 'f'(2) 'é'(3) 😀(UTF-16 index 4; UTF-8 byte offset 5).
        byte[] xml = Encoding.UTF8.GetBytes(BuildPain001(nmText: "café😀"));
        Iso20022EnvelopeValidationResult result = Iso20022EnvelopeReader.ValidateEnvelope(
            xml,
            new Iso20022EnvelopeValidationOptions { CharacterSet = Iso20022CharacterSet.ExtendedUtf8 });

        result.IsValid.ShouldBeFalse();
        Iso20022ValidationDiagnostic diag = result.Diagnostics.ShouldHaveSingleItem();
        diag.ErrorCode.ShouldBe(Iso20022ErrorCode.CharacterSetViolation);
        diag.ElementPath.ShouldBe("/BizMsg/Document/CstmrCdtTrfInitn/PmtInf/CdtTrfTxInf/Cdtr/Nm");
        diag.Position.ShouldBe(4);
        diag.OffendingCodePoint.ShouldBe(0x1F600);
        diag.Message.ShouldContain("at position 4",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Unknown_nested_element_preserves_full_diagnostic_path()
    {
        const string badNested = "<CustomWrapper><InnerBox><CreDtTm>not-a-date</CreDtTm></InnerBox></CustomWrapper>";
        byte[] xml = Encoding.UTF8.GetBytes(BuildPain001(extraInnerXml: badNested));
        Iso20022EnvelopeValidationResult result = Iso20022EnvelopeReader.ValidateEnvelope(xml);

        result.IsValid.ShouldBeFalse();
        Iso20022ValidationDiagnostic diag = result.Diagnostics.ShouldHaveSingleItem();
        diag.ElementPath.ShouldBe("/BizMsg/Document/CstmrCdtTrfInitn/PmtInf/CustomWrapper/InnerBox/CreDtTm");
    }

    [Test]
    public void Nested_critical_depth_counter_tracks_additional_critical_elements_accurately()
    {
        // Enter outer custom critical element -> nested default critical element -> exit inner -> comment still rejected -> exit outer -> comment allowed.
        const string extra = "<OuterCrit><MsgId>M1</MsgId><!--bad--></OuterCrit><!--ok-->";
        byte[] xml = Encoding.UTF8.GetBytes(BuildPain001(extraInnerXml: extra));
        var options = new Iso20022EnvelopeValidationOptions
        {
            AdditionalCriticalElements = new HashSet<string>(StringComparer.Ordinal) { "OuterCrit" },
        };
        Iso20022EnvelopeValidationResult result = Iso20022EnvelopeReader.ValidateEnvelope(xml, options);

        result.IsValid.ShouldBeFalse();
        Iso20022ValidationDiagnostic diag = result.Diagnostics.ShouldHaveSingleItem();
        diag.ErrorCode.ShouldBe(Iso20022ErrorCode.ForbiddenNodeInCriticalElement);
        diag.ElementPath.ShouldBe("/BizMsg/Document/CstmrCdtTrfInitn/PmtInf/OuterCrit");
    }

    [Test]
    public void Escaped_text_and_streaming_pain001_batch_validate_cleanly()
    {
        var summaries = new List<Iso20022TransactionSummary>();
        byte[] xml = Encoding.UTF8.GetBytes(BuildPain001(
            txCount: 250,
            nmText: "Smith &amp; Jones &#x41;",
            firstAmount: "&#x31;&#x32;.34"));
        Iso20022EnvelopeValidationResult result = Iso20022EnvelopeReader.ValidateEnvelope(
            xml,
            options: null,
            onTransaction: summaries.Add);

        result.IsValid.ShouldBeTrue();
        result.TransactionCount.ShouldBe(250);
        summaries.Count.ShouldBe(250);
        summaries[0].EndToEndId.ShouldBe("E2E-00000");
        summaries[0].Amount.ShouldBe("12.34");
        summaries[0].Currency.ShouldBe("USD");
        summaries[0].PurposeCode.ShouldBe("SALA");
        summaries[249].EndToEndId.ShouldBe("E2E-00249");
        summaries[249].Amount.ShouldBe("25.50");
        (result.Header?.FromBic).ShouldBe("AAAAGB2LXXX");
        (result.Header?.ToBic).ShouldBe("BBBBGB2LXXX");
        (result.Header?.BizMsgIdr).ShouldBe("MSG-OPT-001");
        (result.Document?.GroupMessageId).ShouldBe("GRP-OPT-001");
    }
}
