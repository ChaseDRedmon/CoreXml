using System.Text;
using CoreXml.Localization;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Localization.Tests;

public sealed class Low2ResxCarriageReturnTests
{
    [TestCase("line1\rline2")]
    [TestCase("line1\r\nline2")]
    [TestCase("\r")]
    public void ResxSafeWriter_UpdateAndAppendPaths_EscapeCarriageReturnConsistently_AndRoundTripLosslessly(string payload)
    {
        const string existing =
            "<?xml version='1.0' encoding='utf-8'?>\r\n" +
            "<root>\r\n" +
            "  <resheader name=\"resmimetype\"><value>text/microsoft-resx</value></resheader>\r\n" +
            "  <data name=\"Existing\" xml:space=\"preserve\">\r\n" +
            "    <value>old</value>\r\n" +
            "    <comment>old-comment</comment>\r\n" +
            "  </data>\r\n" +
            "</root>\r\n";

        // Update path (uses XmlSpanPatcher / XmlTriviaTextCodec)
        byte[] updated = ResxSafeWriter.UpdateEntryMinimalDiff(
            Encoding.UTF8.GetBytes(existing),
            "Existing",
            payload,
            comment: "c\r1");

        // Append path (uses Utf8XmlWriter)
        byte[] updatedAndAppended = ResxSafeWriter.UpdateEntryMinimalDiff(
            updated,
            "Appended",
            payload,
            comment: "c\r1");

        string xml = Encoding.UTF8.GetString(updatedAndAppended);
        xml.ShouldContain("&#xD;",Shouldly.Case.Sensitive);

        // Untouched CRLF formatting outside element text remains intact.
        xml.ShouldStartWith("<?xml version='1.0' encoding='utf-8'?>\r\n<root>\r\n",Shouldly.Case.Sensitive);

        // Both updated and appended entries must round-trip with identical exact '\r' values.
        IReadOnlyList<ResxEntry> entries = ResxSafeReader.Read(updatedAndAppended);
        ResxEntry existingEntry = entries.Single(e => string.Equals(e.Name, "Existing", StringComparison.Ordinal));
        ResxEntry appendedEntry = entries.Single(e => string.Equals(e.Name, "Appended", StringComparison.Ordinal));
        existingEntry.Value.ShouldBe(payload);
        appendedEntry.Value.ShouldBe(payload);
        existingEntry.Comment.ShouldBe("c\r1");
        appendedEntry.Comment.ShouldBe("c\r1");

        // Fresh WriteToUtf8Bytes path matches too.
        byte[] fresh = ResxSafeWriter.WriteToUtf8Bytes([new ResxEntry("Fresh", ResxEntryKind.Text, payload, "c\r1")]);
        ResxEntry freshEntry = ResxSafeReader.Read(fresh).ShouldHaveSingleItem();
        freshEntry.Value.ShouldBe(payload);
        freshEntry.Comment.ShouldBe("c\r1");
    }
}
