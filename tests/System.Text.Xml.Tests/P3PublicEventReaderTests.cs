using System.Text;
using System.Text.Xml;
using XmlConformance;
using Xunit;
using static SystemTextXml.Tests.P3InternalDtdValidationTests;

namespace SystemTextXml.Tests;

public sealed class P3PublicEventReaderTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Public_event_reader_observes_ordinary_DTD_defaults_and_complete_document_EOF(bool bytes)
    {
        const string xml = "<!DOCTYPE r [<!ELEMENT r (#PCDATA|item)*><!ELEMENT item EMPTY><!ATTLIST r mode NMTOKENS ' one  two '>]>\n<r>before<item/>after</r>";
        using var text = new BorrowedText(xml, 1);
        using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
        var options = new XmlSerializerOptions { AllowDtd = true };
        using (var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text))
        {
            Assert.True(options.IsReadOnly);
            Assert.Throws<InvalidOperationException>(() => options.AllowDtd = false);
            Assert.Throws<InvalidOperationException>(() => options.XmlEdition = Xml10Edition.Fourth);
            Assert.Equal(CoreXmlReadState.Initial, reader.ReadState);
            Assert.False(reader.EOF);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType); Assert.Equal("r", reader.Name);
            var nodes = new List<(CoreXmlNodeType Type, string Name, string Value)>();
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.Element && string.Equals(reader.Name, "r", StringComparison.Ordinal))
                {
                    Assert.Equal("one two", reader.GetAttribute("mode"));
                    Assert.True(reader.MoveToAttribute("mode")); Assert.True(reader.IsDefault);
                    Assert.True(reader.ReadAttributeValue()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
                    Assert.Equal("one two", reader.Value); Assert.False(reader.ReadAttributeValue());
                    Assert.True(reader.MoveToElement());
                }
                if (reader.NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.EndElement or CoreXmlNodeType.Text)
                    nodes.Add((reader.NodeType, reader.Name, reader.Value));
            }
            Assert.Equal(new[]
            {
                (CoreXmlNodeType.Element, "r", ""), (CoreXmlNodeType.Text, "", "before"),
                (CoreXmlNodeType.Element, "item", ""), (CoreXmlNodeType.Text, "", "after"),
                (CoreXmlNodeType.EndElement, "r", "")
            }, nodes);
            Assert.True(reader.EOF); Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            Assert.False(reader.Read()); Assert.False(reader.Read());
            reader.Close(); Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
        }
        Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals);
        if (bytes) { Assert.True(stream.CanRead); Assert.Equal(-1, stream.ReadByte()); }
        else Assert.Equal(-1, text.Peek());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Event_only_composite_and_typed_materialization_is_unsupported_without_moving_the_cursor(bool bytes)
    {
        const string xml = "<r>42</r>";
        using var text = new BorrowedText(xml);
        using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml));
        var options = new XmlSerializerOptions();
        using var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text);
        Assert.True(reader.Read());
        var cursor = (reader.NodeType, reader.Name, reader.Depth, reader.Value);
        Assert.Throws<NotSupportedException>(() => reader.ReadElementContentAsInt());
        Assert.Throws<NotSupportedException>(() => reader.ReadElementContentAsString());
        Assert.Throws<NotSupportedException>(() => reader.ReadElementContentAsObject());
        Assert.Throws<NotSupportedException>(() => reader.ReadElementContentAs(typeof(int), null!));
        Assert.Throws<NotSupportedException>(() => reader.ReadString());
        Assert.Throws<NotSupportedException>(() => reader.ReadInnerXml());
        Assert.Throws<NotSupportedException>(() => reader.ReadOuterXml());
        Assert.Throws<NotSupportedException>(() => reader.ReadSubtree());
        Assert.Equal(cursor, (reader.NodeType, reader.Name, reader.Depth, reader.Value));
        Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState);
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType); Assert.Equal("42", reader.Value);
        Assert.Throws<NotSupportedException>(() => reader.ReadContentAsInt());
        Assert.Throws<NotSupportedException>(() => reader.ReadContentAsString());
        Assert.Throws<NotSupportedException>(() => reader.ReadContentAsObject());
        Assert.Equal(CoreXmlNodeType.Text, reader.NodeType); Assert.Equal("42", reader.Value);
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.False(reader.Read()); Assert.True(reader.EOF);
        reader.Close(); Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Event_factory_rejects_native_selection_before_input_and_freezes_options(bool bytes)
    {
        using var text = new BorrowedText("<r/>");
        using var stream = new BorrowedStream(Encoding.UTF8.GetBytes("<r/>"));
        // Historical method/row identities remain; the selector refusal was retired by the API break.
        Assert.Null(typeof(XmlSerializerOptions).GetProperty("UseNativeReader"));
        var options = new XmlSerializerOptions();
        Assert.Equal(0, text.Reads); Assert.Equal(0, stream.Reads);
        using (var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text))
        {
            Assert.IsType<DepthLimitedXmlReader>(reader);
            Assert.True(options.IsReadOnly);
            Assert.Throws<InvalidOperationException>(() => options.AllowDtd = true);
            Assert.Throws<InvalidOperationException>(() => options.XmlEdition = Xml10Edition.Fourth);
            var settings = Assert.IsType<CoreXmlReaderSettings>(reader.Settings);
            Assert.True(settings.EventObservation); Assert.False(settings.AllowDtd);
            Assert.Equal(Xml10Edition.Fifth, settings.XmlEdition); Assert.False(settings.CloseInput);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            Assert.Equal("r", reader.Name); Assert.True(reader.IsEmptyElement);
            Assert.False(reader.Read()); Assert.True(reader.EOF);
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState); Assert.False(reader.Read());
        }
        Assert.True(bytes ? stream.Reads > 0 : text.Reads > 0);
        Assert.Equal(0, bytes ? text.Reads : stream.Reads);
        Assert.Equal(0, text.Disposals); Assert.Equal(0, stream.Disposals);
        Assert.True(stream.CanRead);
        if (!bytes) Assert.Equal(-1, text.Peek());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Event_reader_reports_actual_syntax_location_without_claiming_EOF(bool bytes)
    {
        const string xml = "\n<r></s>";
        using var text = new BorrowedText(xml, 1);
        using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(xml), 1);
        var options = new XmlSerializerOptions();
        using var reader = bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text);
        var error = Assert.Throws<XmlProcessingException>(() => { while (reader.Read()) { } });
        Assert.IsType<XmlProcessingException>(error);
        Assert.Equal(2, error.LineNumber); Assert.Equal(8, error.LinePosition);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.EOF);
        int reads = bytes ? stream.Reads : text.Reads;
        Assert.False(reader.Read()); Assert.False(reader.Read());
        Assert.Equal(reads, bytes ? stream.Reads : text.Reads);
        reader.Close(); Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_E13_has_a_public_reference_witness_but_not_a_complete_value_or_complete_validity_result()
    {
        var pin = DtdValidationOracle.ProductionEntityDeclaredCase;
        Assert.Equal("rmt-e3e-13", pin.Id);
        Assert.Equal("xmlconf/eduni/errata-3e/E13.xml", pin.Input.Path);
        Assert.Equal(252, pin.Input.Length);
        Assert.Equal("40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14", pin.Input.Sha256);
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
                    Assert.True(location.HasLineInfo());
                    references.Add((reader.Name, reader.Value, reader.BaseURI, location.LineNumber, location.LinePosition));
                }
                Assert.Equal(1, doctypes);
                Assert.Equal(("ent2", "", "", 7, 6), Assert.Single(references));
                Assert.True(reader.EOF); Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState); Assert.False(reader.Read());
            }
            Assert.True(options.IsReadOnly);
            Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);

            using var validationStream = new BorrowedStream(original, chunk);
            using var validationText = new BorrowedText(decoded, chunk);
            var validationOptions = new XmlSerializerOptions { AllowDtd = true };
            var result = bytes ? validationOptions.ValidateInternalDtd(validationStream) : validationOptions.ValidateInternalDtd(validationText);
            Assert.Equal(XmlDtdValidity.Invalid, result.Validity);
            Assert.True(result.ReachedEndOfFile); Assert.False(result.IsComplete);
            Assert.False(string.IsNullOrEmpty(result.DocumentTypeName)); Assert.Null(result.Standalone);
            Assert.Equal("EntityDeclared", result.Rule); Assert.False(string.IsNullOrWhiteSpace(result.Message));
            Assert.Equal("", result.BaseUri); Assert.Equal(7, result.LineNumber); Assert.Equal(6, result.LinePosition);
            Assert.Equal(0, validationStream.Disposals); Assert.Equal(0, validationText.Disposals);

            // Preserve complete-value rejection on the same original, not a reconstructed variant.
            using var completeStream = new BorrowedStream(original, chunk);
            using var completeText = new BorrowedText(decoded, chunk);
            var completeOptions = new XmlSerializerOptions { AllowDtd = true };
            using var complete = bytes ? completeOptions.CreateReader(completeStream) : completeOptions.CreateReader(completeText);
            var error = Assert.Throws<XmlProcessingException>(() => { while (complete.Read()) { } });
            Assert.Contains("Unexpanded XML entity references cannot be consumed as complete values.", error.Message);
            Assert.Equal(7, error.LineNumber); Assert.Equal(6, error.LinePosition);
            Assert.Equal(CoreXmlReadState.Error, complete.ReadState); Assert.False(complete.EOF);
            complete.Close(); Assert.Equal(0, completeStream.Disposals); Assert.Equal(0, completeText.Disposals);
        }
    }
}
