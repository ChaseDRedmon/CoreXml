using System.Text;
using CoreXml;
using static CoreXml.Tests.DtdVerdictAssertions;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(false)]
    [TestCase(true)]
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
            reader.DtdMetadata.ShouldBeNull();
            (await Read()).ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
            int reads = stream.Reads + text.Reads;
            var metadata = reader.DtdMetadata.ShouldBeOfType<XmlDtdMetadata>();
            AssertMetadata(metadata);
            reader.DtdMetadata.ShouldBeSameAs(metadata);
            (stream.Reads + text.Reads).ShouldBe(reads);
            (await Read()).ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            if (!events)
            {
                using var subtree = reader.ReadSubtree();
                subtree.DtdMetadata.ShouldBeSameAs(metadata);
                subtree.Read().ShouldBeTrue(); subtree.DtdMetadata.ShouldBeSameAs(metadata);
                subtree.Close(); subtree.DtdMetadata.ShouldBeNull();
            }
            reader.DtdMetadata.ShouldBeSameAs(metadata);
            (await Read()).ShouldBeFalse(); reader.EOF.ShouldBeTrue();
            reader.DtdMetadata.ShouldBeSameAs(metadata);
            reader.Close(); reader.DtdMetadata.ShouldBeNull();
            AssertMetadata(metadata);
            stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);
        }
    }

    [Test]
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
            result.IsEntityUseComplete.ShouldBeTrue();
            AssertMetadata(result.DtdMetadata.ShouldBeOfType<XmlDtdMetadata>());
            result.EntityUses.ShouldBe(new XmlDtdEntityUse[]
            {
                new("r", "a", "asset", false),
                new("r", "others", "asset", true),
                new("r", "others", "alternate", true),
                new("r", "others", "asset", true)
            });
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IList<XmlDtdEntityUse>)result.EntityUses).Clear());
            stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);
        }
    }

    [Test]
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
            result.IsEntityUseComplete.ShouldBe(count == 1024);
            result.EntityUses.Count.ShouldBe(1024);
            result.EntityUses.ShouldAllMatch(use => use.ShouldBe(new XmlDtdEntityUse("i", "a", "e", true)));
        }
    }

    [Test]
    public void No_DTD_does_not_invent_metadata_or_complete_notifications()
    {
        using var text = new StringReader("<r/>");
        var result = new XmlSerializerOptions { AllowDtd = true }.ValidateInternalDtd(text);
        result.Validity.ShouldBe(XmlDtdValidity.Incomplete);
        result.DtdMetadata.ShouldBeNull(); result.EntityUses.ShouldBeEmpty(); result.IsEntityUseComplete.ShouldBeFalse();
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Metadata_is_passive_during_QName_context_lookup(bool asynchronous)
    {
        using var text = new StringReader("<!DOCTYPE r [<!NOTATION n PUBLIC 'image'>]><r>p:value</r>");
        using var reader = new XmlSerializerOptions { AllowDtd = true }.CreateReader(text);
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
        var context = new MetadataContext(reader);
        object value = asynchronous ? await reader.ReadContentAsAsync(typeof(XmlExpandedName), context)
            : reader.ReadContentAs(typeof(XmlExpandedName), context);
        value.ShouldBe(new XmlExpandedName("value", "urn:example:values"));
        context.Calls.ShouldBe(1);
        reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
        reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
    }

    private sealed class MetadataContext(CoreXmlReader reader) : ICoreXmlNamespaceResolver
    {
        public int Calls;
        public string? LookupNamespace(string prefix)
        {
            prefix.ShouldBe("p"); Calls++;
            var snapshot = reader.DtdMetadata.ShouldBeOfType<XmlDtdMetadata>();
            snapshot.Notations["n"].ShouldBe(new XmlDtdNotation("n", "image", null));
            return "urn:example:values";
        }
        public string? LookupPrefix(string namespaceName) => null;
        public IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private static void AssertMetadata(XmlDtdMetadata metadata)
    {
        metadata.Notations.Count.ShouldBe(3); metadata.UnparsedEntities.Count.ShouldBe(3);
        metadata.Notations["image"].ShouldBe(new XmlDtdNotation("image", "image format", "urn:example:format"));
        metadata.Notations["other"].ShouldBe(new XmlDtdNotation("other", null, ""));
        metadata.Notations["unused"].ShouldBe(new XmlDtdNotation("unused", "", null));
        metadata.UnparsedEntities["asset"].ShouldBe(new XmlDtdUnparsedEntity("asset", "asset id", "urn:example:asset", "image"));
        metadata.UnparsedEntities["alternate"].ShouldBe(new XmlDtdUnparsedEntity("alternate", null, "", "other"));
        metadata.UnparsedEntities["unused"].ShouldBe(new XmlDtdUnparsedEntity("unused", null, "urn:example:unused", "unused"));
        metadata.UnparsedEntities.ContainsKey("ordinary").ShouldBeFalse(); metadata.Notations.ContainsKey("IMAGE").ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IDictionary<string, XmlDtdNotation>)metadata.Notations).Clear());
    }
}
