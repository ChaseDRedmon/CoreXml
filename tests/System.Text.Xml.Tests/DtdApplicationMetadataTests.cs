using System.Text;
using System.Text.Xml;
using Xunit;
using static SystemTextXml.Tests.P3InternalDtdValidationTests;

namespace SystemTextXml.Tests;

public sealed class DtdApplicationMetadataTests
{
    // Identifiers are inert metadata only. Neither the reader nor validator invokes these resources.
    private const string Subset = "<!ELEMENT r EMPTY>" +
        "<!ENTITY asset PUBLIC '  asset  id  ' 'urn:example:asset' NDATA image>" +
        "<!ENTITY asset SYSTEM 'urn:example:later' NDATA unused>" +
        "<!ENTITY alternate SYSTEM '' NDATA other>" +
        "<!ENTITY unused SYSTEM 'urn:example:unused' NDATA unused>" +
        "<!ENTITY ordinary 'plain'>" +
        "<!ENTITY ordinary SYSTEM 'urn:example:losing' NDATA image>" +
        "<!NOTATION image PUBLIC '  image  format  ' 'urn:example:format'>" +
        "<!NOTATION other SYSTEM ''>" +
        "<!NOTATION unused PUBLIC ''>" +
        "<!ATTLIST r a ENTITY #IMPLIED others ENTITIES 'asset alternate asset' label CDATA 'asset'>";
    private const string Document = "<!DOCTYPE r [" + Subset + "]><r a='asset'/>";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Public_reader_metadata_is_an_immutable_document_snapshot(bool asynchronous)
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        foreach (bool events in new[] { false, true })
        foreach (int cap in new[] { int.MaxValue, 1 })
        {
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(Document), cap);
            using var text = new BorrowedText(Document, cap);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            using var reader = bytes ? (events ? options.CreateEventReader(stream) : options.CreateReader(stream))
                : (events ? options.CreateEventReader(text) : options.CreateReader(text));
            Task<bool> Read() => asynchronous ? reader.ReadAsync() : Task.FromResult(reader.Read());
            Assert.Null(reader.DtdMetadata);
            Assert.True(await Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
            int reads = stream.Reads + text.Reads;
            var metadata = Assert.IsType<XmlDtdMetadata>(reader.DtdMetadata);
            AssertMetadata(metadata);
            Assert.Same(metadata, reader.DtdMetadata);
            Assert.Equal(reads, stream.Reads + text.Reads);
            Assert.True(await Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            if (!events)
            {
                using var subtree = reader.ReadSubtree();
                Assert.Same(metadata, subtree.DtdMetadata);
                Assert.True(subtree.Read()); Assert.Same(metadata, subtree.DtdMetadata);
                subtree.Close(); Assert.Null(subtree.DtdMetadata);
            }
            Assert.Same(metadata, reader.DtdMetadata);
            Assert.False(await Read()); Assert.True(reader.EOF);
            Assert.Same(metadata, reader.DtdMetadata);
            reader.Close(); Assert.Null(reader.DtdMetadata);
            AssertMetadata(metadata);
            Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);
        }
    }

    [Fact]
    public void Validation_reports_actual_typed_uses_and_not_unused_declarations()
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        foreach (int cap in new[] { int.MaxValue, 1 })
        {
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(Document), cap);
            using var text = new BorrowedText(Document, cap);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            var result = bytes ? options.ValidateInternalDtd(stream) : options.ValidateInternalDtd(text);
            AssertVerdict(result, null);
            Assert.True(result.IsEntityUseComplete);
            AssertMetadata(Assert.IsType<XmlDtdMetadata>(result.DtdMetadata));
            Assert.Equal(new XmlDtdEntityUse[]
            {
                new("r", "a", "asset", false),
                new("r", "others", "asset", true),
                new("r", "others", "alternate", true),
                new("r", "others", "asset", true)
            }, result.EntityUses);
            Assert.Throws<NotSupportedException>(() => ((IList<XmlDtdEntityUse>)result.EntityUses).Clear());
            Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);
        }
    }

    [Fact]
    public void Notification_ceiling_does_not_change_complete_validity()
    {
        // Each ordinary use costs 4 units (one token + three single-letter names).
        // All declarations and observed values stay within the existing validity evidence bounds.
        const string start = "<!DOCTYPE r [<!ELEMENT r (i*)><!ELEMENT i EMPTY>" +
            "<!ATTLIST i a ENTITY 'e'><!ENTITY e SYSTEM 'urn:example:e' NDATA n>" +
            "<!NOTATION n PUBLIC 'n'>]><r>";
        foreach (int count in new[] { 1024, 1025 })
        {
            using var text = new StringReader(start + string.Concat(Enumerable.Repeat("<i/>", count)) + "</r>");
            var options = new XmlSerializerOptions { AllowDtd = true };
            var result = options.ValidateInternalDtd(text);
            AssertVerdict(result, null);
            Assert.Equal(count == 1024, result.IsEntityUseComplete);
            Assert.Equal(1024, result.EntityUses.Count);
            Assert.All(result.EntityUses, use => Assert.Equal(new XmlDtdEntityUse("i", "a", "e", true), use));
        }
    }

    [Fact]
    public void No_DTD_does_not_invent_metadata_or_complete_notifications()
    {
        using var text = new StringReader("<r/>");
        var result = new XmlSerializerOptions { AllowDtd = true }.ValidateInternalDtd(text);
        Assert.Equal(XmlDtdValidity.Incomplete, result.Validity);
        Assert.Null(result.DtdMetadata); Assert.Empty(result.EntityUses); Assert.False(result.IsEntityUseComplete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Metadata_is_passive_during_QName_context_lookup(bool asynchronous)
    {
        using var text = new StringReader("<!DOCTYPE r [<!NOTATION n PUBLIC 'image'>]><r>p:value</r>");
        using var reader = new XmlSerializerOptions { AllowDtd = true }.CreateReader(text);
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
        var context = new MetadataContext(reader);
        object value = asynchronous ? await reader.ReadContentAsAsync(typeof(XmlExpandedName), context)
            : reader.ReadContentAs(typeof(XmlExpandedName), context);
        Assert.Equal(new XmlExpandedName("value", "urn:example:values"), value);
        Assert.Equal(1, context.Calls);
        Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.False(reader.Read()); Assert.True(reader.EOF);
    }

    private sealed class MetadataContext(CoreXmlReader reader) : ICoreXmlNamespaceResolver
    {
        public int Calls;
        public string? LookupNamespace(string prefix)
        {
            Assert.Equal("p", prefix); Calls++;
            var snapshot = Assert.IsType<XmlDtdMetadata>(reader.DtdMetadata);
            Assert.Equal(new XmlDtdNotation("n", "image", null), snapshot.Notations["n"]);
            return "urn:example:values";
        }
        public string? LookupPrefix(string namespaceName) => null;
        public IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private static void AssertMetadata(XmlDtdMetadata metadata)
    {
        Assert.Equal(3, metadata.Notations.Count); Assert.Equal(3, metadata.UnparsedEntities.Count);
        Assert.Equal(new XmlDtdNotation("image", "image format", "urn:example:format"), metadata.Notations["image"]);
        Assert.Equal(new XmlDtdNotation("other", null, ""), metadata.Notations["other"]);
        Assert.Equal(new XmlDtdNotation("unused", "", null), metadata.Notations["unused"]);
        Assert.Equal(new XmlDtdUnparsedEntity("asset", "asset id", "urn:example:asset", "image"), metadata.UnparsedEntities["asset"]);
        Assert.Equal(new XmlDtdUnparsedEntity("alternate", null, "", "other"), metadata.UnparsedEntities["alternate"]);
        Assert.Equal(new XmlDtdUnparsedEntity("unused", null, "urn:example:unused", "unused"), metadata.UnparsedEntities["unused"]);
        Assert.False(metadata.UnparsedEntities.ContainsKey("ordinary")); Assert.False(metadata.Notations.ContainsKey("IMAGE"));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, XmlDtdNotation>)metadata.Notations).Clear());
    }
}
