using System.Buffers;
using System.Text;
using CoreXml.Iso20022;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Iso20022.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [Test]
    public void EnvelopeWriter_PreservesFractionalTicks_AndKeepsWholeSecondUnchanged()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Iso20022EnvelopeWriter(buffer))
        {
            writer.WriteEnvelopeStart();
            writer.WriteAppHdr(new Iso20022MessageHeader
            {
                NamespaceUri = Iso20022Constants.Head001V03Namespace,
                BizMsgIdr = "BIZ-FRAC-1",
                MsgDefIdr = "pain.001.001.11",
                CreationDateTimeUtc = new DateTimeOffset(2026, 6, 15, 10, 20, 30, TimeSpan.Zero).AddTicks(1234567),
            });
            writer.WriteDocumentStart("urn:iso:std:iso:20022:tech:xsd:pain.001.001.11");
            writer.WriteDateTimeElement("WholeSec", new DateTimeOffset(2026, 6, 15, 10, 20, 30, TimeSpan.Zero));
            writer.WriteDateTimeElement("FracSec", new DateTimeOffset(2026, 6, 15, 10, 20, 30, TimeSpan.Zero).AddTicks(5000000));
            writer.WriteDocumentEnd();
            writer.WriteEnvelopeEnd();
        }

        string xml = Encoding.UTF8.GetString(buffer.WrittenSpan);
        xml.ShouldContain("<CreDt>2026-06-15T10:20:30.1234567Z</CreDt>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<WholeSec>2026-06-15T10:20:30Z</WholeSec>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<FracSec>2026-06-15T10:20:30.5Z</FracSec>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void EnvelopeWriter_RawCreationDateTime_PreservesFractionalTicks()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Iso20022EnvelopeWriter(buffer))
        {
            writer.WriteEnvelopeStart();
            writer.WriteAppHdr(new Iso20022MessageHeader
            {
                NamespaceUri = Iso20022Constants.Head001V03Namespace,
                BizMsgIdr = "BIZ-RAW-1",
                MsgDefIdr = "pain.001.001.11",
                RawCreationDateTime = "2026-06-15T12:20:30.0042000+02:00",
            });
            writer.WriteDocumentStart("urn:iso:std:iso:20022:tech:xsd:pain.001.001.11");
            writer.WriteDocumentEnd();
            writer.WriteEnvelopeEnd();
        }

        string xml = Encoding.UTF8.GetString(buffer.WrittenSpan);
        xml.ShouldContain("<CreDt>2026-06-15T10:20:30.0042Z</CreDt>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void DateTimeValidator_Utf8_ThrowsOnNegativeMaxFractionDigits()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            Iso20022DateTimeValidator.TryParseUtc("2026-06-15T10:20:30Z"u8, out _, out _, maxFractionDigits: -1));
    }

    [Test]
    public void DateTimeValidator_Utf8_HandlesLongTrailingZerosBeyond64Bytes_AndBoundsHugeLimits()
    {
        byte[] longZeros = Encoding.UTF8.GetBytes("2026-06-15T10:20:30.1234567" + new string('0', 80) + "Z");
        Iso20022DateTimeValidator.TryParseUtc(longZeros, out DateTimeOffset utc, out Iso20022ValidationDiagnostic? err, maxFractionDigits: 120).ShouldBeTrue();
        err.ShouldBeNull();
        utc.ShouldBe(new DateTimeOffset(2026, 6, 15, 10, 20, 30, TimeSpan.Zero).AddTicks(1234567));

        // Non-zero sub-tick beyond 7 digits fails closed even when length > 64.
        byte[] nonZeroSubTick = Encoding.UTF8.GetBytes("2026-06-15T10:20:30.1234567" + new string('0', 60) + "1Z");
        Iso20022DateTimeValidator.TryParseUtc(nonZeroSubTick, out _, out Iso20022ValidationDiagnostic? errSub, maxFractionDigits: 120).ShouldBeFalse();
        errSub!.ErrorCode.ShouldBe(Iso20022ErrorCode.DateTimeFormatViolation);

        // Huge maxFractionDigits must not overflow or allocate unboundedly.
        Iso20022DateTimeValidator.TryParseUtc("2026-06-15T10:20:30.5Z"u8, out _, out _, maxFractionDigits: int.MaxValue).ShouldBeTrue();
        byte[] tooLong = Encoding.UTF8.GetBytes("2026-06-15T10:20:30." + new string('0', 4100) + "Z");
        Iso20022DateTimeValidator.TryParseUtc(tooLong, out _, out _, maxFractionDigits: int.MaxValue).ShouldBeFalse();
    }
}
