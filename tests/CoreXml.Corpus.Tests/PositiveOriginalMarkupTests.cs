using CoreXml;
using XmlConformance;
using static CoreXml.Tests.P3InternalDtdValidationTests;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class PositiveOriginalMarkupTests
{
    [CorpusFact, Category("Corpus")]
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

    [CorpusFact, Category("Corpus")]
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
                options.IsReadOnly.ShouldBeTrue();
                var settings = reader.Settings.ShouldBeOfType<CoreXmlReaderSettings>();
                settings.XmlEdition.ShouldBe(edition);
                settings.EventObservation.ShouldBe(eventReader);
                settings.AllowDtd.ShouldBeTrue();
                settings.CloseInput.ShouldBeFalse();
                reader.DtdMetadata.ShouldBeNull();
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
                            metadata.ShouldBeNull();
                            reader.Name.ShouldBe(root);
                            int reads = stream.Reads;
                            metadata = reader.DtdMetadata.ShouldBeOfType<XmlDtdMetadata>();
                            metadata.ProcessingInstructions.ShouldBe(expectedInstructions);
                            reader.DtdMetadata.ShouldBeSameAs(metadata);
                            stream.Reads.ShouldBe(reads);
                            continue;
                        case CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace when reader.Depth == 0:
                            outsideWhitespace.Add(reader.Value);
                            continue;
                        case CoreXmlNodeType.Element:
                            reader.Name.ShouldBe(root);
                            reader.Depth.ShouldBe(0);
                            reader.AttributeCount.ShouldBe(0);
                            reader.IsEmptyElement.ShouldBe(empty);
                            break;
                    }
                    events.Add((reader.NodeType, reader.Name, reader.Value));
                }
                events.ShouldBe(expectedEvents);
                (outsideWhitespace).ToArray().ShouldBe((expectedOutsideWhitespace).ToArray());
                metadata.ShouldNotBeNull();
                reader.DtdMetadata.ShouldBeSameAs(metadata);
                reader.EOF.ShouldBeTrue();
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
                reader.Read().ShouldBeFalse();
                reader.Read().ShouldBeFalse();
                reader.Close();
                reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
                metadata.ProcessingInstructions.ShouldBe(expectedInstructions);
            }
            stream.Disposals.ShouldBe(0);
            stream.CanRead.ShouldBeTrue();
            (stream.Reads > 0).ShouldBeTrue();
            if (cap == 1) (stream.Reads > 1).ShouldBeTrue();
            stream.ReadByte().ShouldBe(-1);
        }
    }
}
