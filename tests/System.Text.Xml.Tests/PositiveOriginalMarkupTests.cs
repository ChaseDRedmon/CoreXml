using System.Text.Xml;
using XmlConformance;
using Xunit;
using static SystemTextXml.Tests.P3InternalDtdValidationTests;

namespace SystemTextXml.Tests;

public sealed class PositiveOriginalMarkupTests
{
    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_internal_processing_instruction_delivers_exact_metadata_not_document_event()
    {
        byte[] original = ReadOriginal(new DtdCasePin("ibm-valid-P02-ibm02v01.xml", "valid", "XML 1.0 §§2.2, 2.6, 2.11",
            new DtdFilePin("xmlconf/ibm/valid/P02/ibm02v01.xml",
                "5baa979a00fc368794a8fa26e7003990dabacad90030ccdea575863f3fa72e9a", 345), []));

        // The target's tab separator is not data; physical CRLF becomes LF, including inside the PI.
        const string data = "_0A-\n_0D-\n_20- _D7FF-\uD7FF_6c0f-\u6C0F_E000-\uE000_FFFD-\uFFFD_effe-\uEFFE" +
            "_010000-\U00010000_10FFFF-\U0010FFFF_08ffff-\U0008FFFF This is a PI target ";
        AssertDelivery(original, "book", true,
            [new("NAME_09-", data, "", 6, 1)],
            ["\n", "\n", "\n"],
            [(CoreXmlNodeType.Element, "book", "")]);
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_cdata_preserves_comment_order_text_and_whitespace_boundaries()
    {
        byte[] original = ReadOriginal(new DtdCasePin("ibm-valid-P18-ibm18v01.xml", "valid", "XML 1.0 §§2.4, 2.5, 2.7, 2.10",
            new DtdFilePin("xmlconf/ibm/valid/P18/ibm18v01.xml",
                "fc5ddfa1fc80109253c8d142bb8e3b6b9fd3ab8e6084d36b58c49e4e3d39ae41", 211), []));

        // The literal angle brackets in CDATA are character data; the following space is a separate event.
        AssertDelivery(original, "student", false, [], ["\n", "\n\n", "\n\n", "\n\n"],
        [
            (CoreXmlNodeType.Comment, "", " testing CDSect with CDStart CData CDEnd "),
            (CoreXmlNodeType.Element, "student", ""),
            (CoreXmlNodeType.Text, "", "My Name is SnowMan. "),
            (CoreXmlNodeType.CDATA, "", "This is <normal> text"),
            (CoreXmlNodeType.Whitespace, "", " "),
            (CoreXmlNodeType.EndElement, "student", "")
        ]);
    }

    private static void AssertDelivery(byte[] original, string root, bool empty,
        XmlDtdProcessingInstruction[] expectedInstructions, string[] expectedOutsideWhitespace,
        (CoreXmlNodeType Type, string Name, string Value)[] expectedEvents)
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool eventReader in new[] { false, true })
        foreach (int cap in new[] { int.MaxValue, 1 })
        {
            using var stream = new BorrowedStream(original, cap);
            var options = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            using (var reader = eventReader ? options.CreateEventReader(stream) : options.CreateReader(stream))
            {
                Assert.True(options.IsReadOnly);
                var settings = Assert.IsType<CoreXmlReaderSettings>(reader.Settings);
                Assert.Equal(edition, settings.XmlEdition);
                Assert.Equal(eventReader, settings.EventObservation);
                Assert.True(settings.AllowDtd);
                Assert.False(settings.CloseInput);
                Assert.Null(reader.DtdMetadata);
                XmlDtdMetadata? metadata = null;
                var events = new List<(CoreXmlNodeType, string, string)>();
                var outsideWhitespace = new List<string>();
                while (reader.Read())
                {
                    switch (reader.NodeType)
                    {
                        case CoreXmlNodeType.XmlDeclaration:
                            continue;
                        case CoreXmlNodeType.DocumentType:
                            Assert.Null(metadata);
                            Assert.Equal(root, reader.Name);
                            int reads = stream.Reads;
                            metadata = Assert.IsType<XmlDtdMetadata>(reader.DtdMetadata);
                            Assert.Equal(expectedInstructions, metadata.ProcessingInstructions);
                            Assert.Same(metadata, reader.DtdMetadata);
                            Assert.Equal(reads, stream.Reads);
                            continue;
                        case CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace when reader.Depth == 0:
                            outsideWhitespace.Add(reader.Value);
                            continue;
                        case CoreXmlNodeType.Element:
                            Assert.Equal(root, reader.Name);
                            Assert.Equal(0, reader.Depth);
                            Assert.Equal(0, reader.AttributeCount);
                            Assert.Equal(empty, reader.IsEmptyElement);
                            break;
                    }
                    events.Add((reader.NodeType, reader.Name, reader.Value));
                }
                Assert.Equal(expectedEvents, events);
                Assert.Equal(expectedOutsideWhitespace, outsideWhitespace, StringComparer.Ordinal);
                Assert.NotNull(metadata);
                Assert.Same(metadata, reader.DtdMetadata);
                Assert.True(reader.EOF);
                Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
                Assert.False(reader.Read());
                Assert.False(reader.Read());
                reader.Close();
                Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
                Assert.Equal(expectedInstructions, metadata.ProcessingInstructions);
            }
            Assert.Equal(0, stream.Disposals);
            Assert.True(stream.CanRead);
            Assert.True(stream.Reads > 0);
            if (cap == 1) Assert.True(stream.Reads > 1);
            Assert.Equal(-1, stream.ReadByte());
        }
    }
}
