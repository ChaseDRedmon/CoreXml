using System.Text;
using CoreXml;
using XmlConformance;
using static CoreXml.Tests.P3InternalDtdValidationTests;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P3PublicEventReaderTests
{
    [TestCase(false)] [TestCase(true)]
    public void Public_event_reader_observes_ordinary_DTD_defaults_and_complete_document_EOF(bool bytes)
    {
        const string xml = "<!DOCTYPE r [<!ELEMENT r (#PCDATA|item)*><!ELEMENT item EMPTY><!ATTLIST r mode NMTOKENS ' one  two '>]>\n<r>before<item/>after</r>";
        using var text = new BorrowedText(xml, 1);
        using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
        var options = new XmlSerializerOptions { AllowDtd = true };
        using (var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text))
        {
            options.IsReadOnly.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.AllowDtd = false);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.XmlEdition = Xml10Edition.Fourth);
            reader.ReadState.ShouldBe(CoreXmlReadState.Initial);
            reader.EOF.ShouldBeFalse();
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType); reader.Name.ShouldBe("r");
            var nodes = new List<(CoreXmlNodeType Type, string Name, string Value)>();
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.Element && string.Equals(reader.Name, "r", StringComparison.Ordinal))
                {
                    reader.GetAttribute("mode").ShouldBe("one two");
                    reader.MoveToAttribute("mode").ShouldBeTrue(); reader.IsDefault.ShouldBeTrue();
                    reader.ReadAttributeValue().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
                    reader.Value.ShouldBe("one two"); reader.ReadAttributeValue().ShouldBeFalse();
                    reader.MoveToElement().ShouldBeTrue();
                }
                if (reader.NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.EndElement or CoreXmlNodeType.Text)
                    nodes.Add((reader.NodeType, reader.Name, reader.Value));
            }
            nodes.ShouldBe(new[]
            {
                (CoreXmlNodeType.Element, "r", ""), (CoreXmlNodeType.Text, "", "before"),
                (CoreXmlNodeType.Element, "item", ""), (CoreXmlNodeType.Text, "", "after"),
                (CoreXmlNodeType.EndElement, "r", "")
            });
            reader.EOF.ShouldBeTrue(); reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse();
            reader.Close(); reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
        }
        text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0);
        if (bytes) { stream.CanRead.ShouldBeTrue(); stream.ReadByte().ShouldBe(-1); }
        else text.Peek().ShouldBe(-1);
    }
    [TestCase(false)] [TestCase(true)]
    public void Event_only_composite_and_typed_materialization_is_unsupported_without_moving_the_cursor(bool bytes)
    {
        const string xml = "<r>42</r>";
        using var text = new BorrowedText(xml);
        using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml));
        var options = new XmlSerializerOptions();
        using var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text);
        reader.Read().ShouldBeTrue();
        var cursor = (reader.NodeType, reader.Name, reader.Depth, reader.Value);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => reader.ReadElementContentAsInt());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => reader.ReadElementContentAsString());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => reader.ReadElementContentAsObject());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => reader.ReadElementContentAs(typeof(int), null!));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => reader.ReadString());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => reader.ReadInnerXml());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => reader.ReadOuterXml());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => reader.ReadSubtree());
        ((reader.NodeType, reader.Name, reader.Depth, reader.Value)).ShouldBe(cursor);
        reader.ReadState.ShouldBe(CoreXmlReadState.Interactive);
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text); reader.Value.ShouldBe("42");
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => reader.ReadContentAsInt());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => reader.ReadContentAsString());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => reader.ReadContentAsObject());
        reader.NodeType.ShouldBe(CoreXmlNodeType.Text); reader.Value.ShouldBe("42");
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
        reader.Close(); stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);
    }
    [TestCase(false)] [TestCase(true)]
    public void Event_factory_rejects_native_selection_before_input_and_freezes_options(bool bytes)
    {
        using var text = new BorrowedText("<r/>");
        using var stream = new BorrowedStream(Encoding.UTF8.GetBytes("<r/>"));
        // Historical method/row identities remain; the selector refusal was retired by the API break.
        typeof(XmlSerializerOptions).GetProperty("UseNativeReader").ShouldBeNull();
        var options = new XmlSerializerOptions();
        text.Reads.ShouldBe(0); stream.Reads.ShouldBe(0);
        using (var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text))
        {
            reader.ShouldBeOfType<DepthLimitedXmlReader>();
            options.IsReadOnly.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.AllowDtd = true);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.XmlEdition = Xml10Edition.Fourth);
            var settings = reader.Settings.ShouldBeOfType<CoreXmlReaderSettings>();
            settings.EventObservation.ShouldBeTrue(); settings.AllowDtd.ShouldBeFalse();
            settings.XmlEdition.ShouldBe(Xml10Edition.Fifth); settings.CloseInput.ShouldBeFalse();
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            reader.Name.ShouldBe("r"); reader.IsEmptyElement.ShouldBeTrue();
            reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile); reader.Read().ShouldBeFalse();
        }
        (bytes ? stream.Reads > 0 : text.Reads > 0).ShouldBeTrue();
        (bytes ? text.Reads : stream.Reads).ShouldBe(0);
        text.Disposals.ShouldBe(0); stream.Disposals.ShouldBe(0);
        stream.CanRead.ShouldBeTrue();
        if (!bytes) text.Peek().ShouldBe(-1);
    }
    [TestCase(false)] [TestCase(true)]
    public void Event_reader_reports_actual_syntax_location_without_claiming_EOF(bool bytes)
    {
        const string xml = "\n<r></s>";
        using var text = new BorrowedText(xml, 1);
        using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
        var options = new XmlSerializerOptions();
        using var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text);
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (reader.Read()) { } });
        error.ShouldBeOfType<XmlProcessingException>();
        error.LineNumber.ShouldBe(2); error.LinePosition.ShouldBe(8);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.EOF.ShouldBeFalse();
        int reads = bytes ? stream.Reads : text.Reads;
        reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse();
        (bytes ? stream.Reads : text.Reads).ShouldBe(reads);
        reader.Close(); stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);
    }

    [CorpusFact, Category("Corpus")]
    public void Original_E13_has_a_public_reference_witness_but_not_a_complete_value_or_complete_validity_result()
    {
        var pin = DtdValidationOracle.ProductionEntityDeclaredCase;
        pin.Id.ShouldBe("rmt-e3e-13");
        pin.Input.Path.ShouldBe("xmlconf/eduni/errata-3e/E13.xml");
        pin.Input.Length.ShouldBe(252);
        pin.Input.Sha256.ShouldBe("40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14");
        byte[] original = ReadOriginal(pin);
        using var decoder = new StreamReader(new MemoryStream(original, writable: false), Encoding.UTF8, true);
        string decoded = decoder.ReadToEnd();
        foreach (bool bytes in new[] { false, true })
        foreach (int chunk in new[] { 1, 7 })
        {
            using var stream = new BorrowedStream(original, chunk);
            using var text = new BorrowedText(decoded, chunk);
            var options = new XmlSerializerOptions { AllowDtd = true };
            using (var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text))
            {
                var references = new List<(string Name, string Value, string BaseUri, int Line, int Column)>();
                int doctypes = 0;
                while (reader.Read())
                {
                    if (reader.NodeType == CoreXmlNodeType.DocumentType) doctypes++;
                    if (reader.NodeType != CoreXmlNodeType.EntityReference) continue;
                    var location = reader;
                    location.HasLineInfo().ShouldBeTrue();
                    references.Add((reader.Name, reader.Value, reader.BaseURI, location.LineNumber, location.LinePosition));
                }
                doctypes.ShouldBe(1);
                references.ShouldHaveSingleItem().ShouldBe(("ent2", "", "", 7, 6));
                reader.EOF.ShouldBeTrue(); reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile); reader.Read().ShouldBeFalse();
            }
            options.IsReadOnly.ShouldBeTrue();
            stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);

            using var validationStream = new BorrowedStream(original, chunk);
            using var validationText = new BorrowedText(decoded, chunk);
            var validationOptions = new XmlSerializerOptions { AllowDtd = true };
            var result = bytes ? validationOptions.ValidateInternalDtd(validationStream) : validationOptions.ValidateInternalDtd(validationText);
            result.Validity.ShouldBe(XmlDtdValidity.Invalid);
            result.ReachedEndOfFile.ShouldBeTrue(); result.IsComplete.ShouldBeFalse();
            string.IsNullOrEmpty(result.DocumentTypeName).ShouldBeFalse(); result.Standalone.ShouldBeNull();
            result.Rule.ShouldBe("EntityDeclared"); string.IsNullOrWhiteSpace(result.Message).ShouldBeFalse();
            result.BaseUri.ShouldBe(""); result.LineNumber.ShouldBe(7); result.LinePosition.ShouldBe(6);
            validationStream.Disposals.ShouldBe(0); validationText.Disposals.ShouldBe(0);

            // Preserve complete-value rejection on the same original, not a reconstructed variant.
            using var completeStream = new BorrowedStream(original, chunk);
            using var completeText = new BorrowedText(decoded, chunk);
            var completeOptions = new XmlSerializerOptions { AllowDtd = true };
            using var complete = bytes ? completeOptions.CreateReader(completeStream) : completeOptions.CreateReader(completeText);
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (complete.Read()) { } });
            error.Message.ShouldContain("Unexpanded XML entity references cannot be consumed as complete values.",Shouldly.Case.Sensitive);
            error.LineNumber.ShouldBe(7); error.LinePosition.ShouldBe(6);
            complete.ReadState.ShouldBe(CoreXmlReadState.Error); complete.EOF.ShouldBeFalse();
            complete.Close(); completeStream.Disposals.ShouldBe(0); completeText.Disposals.ShouldBe(0);
        }
    }
}
