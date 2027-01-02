using System.Globalization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Internal.Reader;
using CoreXml.Nodes;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class XmlElementNodeQuota1488Tests
{
    public sealed class ElementNodeQuota1488Holder
    {
        public XmlElementNode? Payload { get; set; }
    }

    [Test]
    public void TryReadFastUtf8Snapshot_ElementNameLengthQuota_MatchesUtf8CoreXmlReader()
    {
        var options = new XmlSerializerOptions();

        // Exact boundary: 4096 ASCII bytes succeeds
        string exactName = new('a', Utf8CoreXmlReader.MaxNameBytes);
        byte[] exactUtf8 = Encoding.UTF8.GetBytes($"<{exactName}/>");
        long budget = options.MaxCharactersInDocument;
        XmlElementNodeConverter.TryReadFastUtf8Snapshot(exactUtf8, ancestorNamespaces: null, remainingMaxDepth: 16, options, ref budget, out XmlElementNode? exactNode)
            .ShouldBeTrue();
        exactNode.ShouldNotBeNull();
        exactNode.LocalName.ShouldBe(exactName);

        // Exact boundary: 4096 multi-byte UTF-8 bytes (1365 * 3 + 1 = 4096) succeeds
        string exactMultibyte = new string('中', 1365) + "a";
        Encoding.UTF8.GetByteCount(exactMultibyte).ShouldBe(Utf8CoreXmlReader.MaxNameBytes);
        byte[] exactMultiUtf8 = Encoding.UTF8.GetBytes($"<{exactMultibyte}/>");
        budget = options.MaxCharactersInDocument;
        XmlElementNodeConverter.TryReadFastUtf8Snapshot(exactMultiUtf8, ancestorNamespaces: null, remainingMaxDepth: 16, options, ref budget, out XmlElementNode? exactMultiNode)
            .ShouldBeTrue();
        exactMultiNode.ShouldNotBeNull();
        exactMultiNode.LocalName.ShouldBe(exactMultibyte);

        // Over boundary: 4097 ASCII bytes throws MaxNameLengthExceeded
        string overName = new('a', Utf8CoreXmlReader.MaxNameBytes + 1);
        byte[] overUtf8 = Encoding.UTF8.GetBytes($"<{overName}/>");
        long untouchedBudget = 12_345;
        XmlProcessingException exAscii = Should.Throw<XmlProcessingException>(() =>
        {
            _ = XmlElementNodeConverter.TryReadFastUtf8Snapshot(overUtf8, ancestorNamespaces: null, remainingMaxDepth: 16, options, ref untouchedBudget, out _);
        });
        exAscii.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        untouchedBudget.ShouldBe(12_345);

        // Over boundary: 4098 multi-byte UTF-8 bytes (1366 * 3 = 4098, only 1366 chars) throws MaxNameLengthExceeded
        string overMultibyte = new('中', 1366);
        Encoding.UTF8.GetByteCount(overMultibyte).ShouldBe(4098);
        byte[] overMultiUtf8 = Encoding.UTF8.GetBytes($"<{overMultibyte}/>");
        XmlProcessingException exMulti = Should.Throw<XmlProcessingException>(() =>
        {
            _ = XmlElementNodeConverter.TryReadFastUtf8Snapshot(overMultiUtf8, ancestorNamespaces: null, remainingMaxDepth: 16, options, ref untouchedBudget, out _);
        });
        exMulti.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        untouchedBudget.ShouldBe(12_345);

        // End-to-end XmlSerializer.Deserialize<T>(ReadOnlySpan<byte>) fast UTF-8 path
        byte[] exactHolderUtf8 = Encoding.UTF8.GetBytes($"<ElementNodeQuota1488Holder><Payload><{exactName}/></Payload></ElementNodeQuota1488Holder>");
        ElementNodeQuota1488Holder? okHolder = XmlSerializer.Deserialize<ElementNodeQuota1488Holder>(exactHolderUtf8.AsSpan(), options);
        okHolder.ShouldNotBeNull();
        okHolder.Payload.ShouldNotBeNull();
        okHolder.Payload.ChildNodes.Count.ShouldBe(1);
        ((XmlElementNode)okHolder.Payload.ChildNodes[0]).LocalName.ShouldBe(exactName);

        byte[] overHolderUtf8 = Encoding.UTF8.GetBytes($"<ElementNodeQuota1488Holder><Payload><{overName}/></Payload></ElementNodeQuota1488Holder>");
        XmlProcessingException exEndToEnd = Should.Throw<XmlProcessingException>(() =>
        {
            _ = XmlSerializer.Deserialize<ElementNodeQuota1488Holder>(overHolderUtf8.AsSpan(), options);
        });
        exEndToEnd.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
    }

    [Test]
    public void TryReadFastUtf8Snapshot_AttributeNameAndPiTargetLengthQuota_Enforced()
    {
        var options = new XmlSerializerOptions();
        string exactName = new('k', Utf8CoreXmlReader.MaxNameBytes);
        string overName = new('k', Utf8CoreXmlReader.MaxNameBytes + 1);

        // Attribute name at 4096 bytes succeeds
        byte[] exactAttrUtf8 = Encoding.UTF8.GetBytes($"<r {exactName}=\"v\"/>");
        long budget = options.MaxCharactersInDocument;
        XmlElementNodeConverter.TryReadFastUtf8Snapshot(exactAttrUtf8, ancestorNamespaces: null, remainingMaxDepth: 16, options, ref budget, out XmlElementNode? attrNode)
            .ShouldBeTrue();
        attrNode.ShouldNotBeNull();
        attrNode.Attributes.Count.ShouldBe(1);
        attrNode.Attributes[0].LocalName.ShouldBe(exactName);

        // Attribute name at 4097 bytes throws MaxNameLengthExceeded (direct + end-to-end)
        byte[] overAttrUtf8 = Encoding.UTF8.GetBytes($"<r {overName}=\"v\"/>");
        XmlProcessingException exAttr = Should.Throw<XmlProcessingException>(() =>
        {
            _ = XmlElementNodeConverter.TryReadFastUtf8Snapshot(overAttrUtf8, ancestorNamespaces: null, remainingMaxDepth: 16, options, ref budget, out _);
        });
        exAttr.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);

        byte[] overAttrHolderUtf8 = Encoding.UTF8.GetBytes($"<ElementNodeQuota1488Holder><Payload><r {overName}=\"v\"/></Payload></ElementNodeQuota1488Holder>");
        XmlProcessingException exAttrHolder = Should.Throw<XmlProcessingException>(() =>
        {
            _ = XmlSerializer.Deserialize<ElementNodeQuota1488Holder>(overAttrHolderUtf8.AsSpan(), options);
        });
        exAttrHolder.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);

        // PI target at 4096 bytes succeeds
        byte[] exactPiUtf8 = Encoding.UTF8.GetBytes($"<r><?{exactName} data?></r>");
        budget = options.MaxCharactersInDocument;
        XmlElementNodeConverter.TryReadFastUtf8Snapshot(exactPiUtf8, ancestorNamespaces: null, remainingMaxDepth: 16, options, ref budget, out XmlElementNode? piNode)
            .ShouldBeTrue();
        piNode.ShouldNotBeNull();
        piNode.ChildNodes.Count.ShouldBe(1);
        ((XmlProcessingInstructionNode)piNode.ChildNodes[0]).Target.ShouldBe(exactName);

        // PI target at 4097 bytes throws MaxNameLengthExceeded (direct + end-to-end)
        byte[] overPiUtf8 = Encoding.UTF8.GetBytes($"<r><?{overName} data?></r>");
        XmlProcessingException exPi = Should.Throw<XmlProcessingException>(() =>
        {
            _ = XmlElementNodeConverter.TryReadFastUtf8Snapshot(overPiUtf8, ancestorNamespaces: null, remainingMaxDepth: 16, options, ref budget, out _);
        });
        exPi.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);

        byte[] overPiHolderUtf8 = Encoding.UTF8.GetBytes($"<ElementNodeQuota1488Holder><Payload><?{overName} data?></Payload></ElementNodeQuota1488Holder>");
        XmlProcessingException exPiHolder = Should.Throw<XmlProcessingException>(() =>
        {
            _ = XmlSerializer.Deserialize<ElementNodeQuota1488Holder>(overPiHolderUtf8.AsSpan(), options);
        });
        exPiHolder.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
    }

    [Test]
    public void TryReadFastUtf8Snapshot_AttributeCountQuota_SeparatesDefaultNamespaceDeclaration()
    {
        var options = new XmlSerializerOptions();

        // 256 ordinary attributes succeeds
        byte[] exact256Utf8 = BuildElementWithAttributes("r", Utf8CoreXmlReader.MaxOrdinaryAttributes, defaultNamespace: null);
        long budget = options.MaxCharactersInDocument;
        XmlElementNodeConverter.TryReadFastUtf8Snapshot(exact256Utf8, ancestorNamespaces: null, remainingMaxDepth: 16, options, ref budget, out XmlElementNode? node256)
            .ShouldBeTrue();
        node256.ShouldNotBeNull();
        node256.Attributes.Count.ShouldBe(Utf8CoreXmlReader.MaxOrdinaryAttributes);

        // 256 ordinary attributes + default xmlns="..." (257 lexical attributes) MUST ALSO succeed (MaxNamespaceDeclarations separation)
        byte[] exact256PlusDefaultNsUtf8 = BuildElementWithAttributes("r", Utf8CoreXmlReader.MaxOrdinaryAttributes, defaultNamespace: "urn:test");
        budget = options.MaxCharactersInDocument;
        XmlElementNodeConverter.TryReadFastUtf8Snapshot(exact256PlusDefaultNsUtf8, ancestorNamespaces: null, remainingMaxDepth: 16, options, ref budget, out XmlElementNode? nodeWithNs)
            .ShouldBeTrue();
        nodeWithNs.ShouldNotBeNull();
        nodeWithNs.Attributes.Count.ShouldBe(Utf8CoreXmlReader.MaxOrdinaryAttributes);
        nodeWithNs.NamespaceUri.ShouldBe("urn:test");

        // Same 256 ordinary + default xmlns="..." succeeds end-to-end via XmlSerializer.Deserialize
        byte[] okHolderUtf8 = Encoding.UTF8.GetBytes(
            "<ElementNodeQuota1488Holder><Payload>" + Encoding.UTF8.GetString(exact256PlusDefaultNsUtf8) + "</Payload></ElementNodeQuota1488Holder>");
        ElementNodeQuota1488Holder? okHolder = XmlSerializer.Deserialize<ElementNodeQuota1488Holder>(okHolderUtf8.AsSpan(), options);
        okHolder.ShouldNotBeNull();
        okHolder.Payload.ShouldNotBeNull();
        XmlElementNode childWithNs = (XmlElementNode)okHolder.Payload.ChildNodes[0];
        childWithNs.Attributes.Count.ShouldBe(Utf8CoreXmlReader.MaxOrdinaryAttributes);
        childWithNs.NamespaceUri.ShouldBe("urn:test");

        // 257 ordinary attributes throws MaxAttributesExceeded on direct fast path, FastConverterBridge, and XmlSerializer.Deserialize
        byte[] over257Utf8 = BuildElementWithAttributes("r", Utf8CoreXmlReader.MaxOrdinaryAttributes + 1, defaultNamespace: null);
        XmlProcessingException exDirect = Should.Throw<XmlProcessingException>(() =>
        {
            _ = XmlElementNodeConverter.TryReadFastUtf8Snapshot(over257Utf8, ancestorNamespaces: null, remainingMaxDepth: 16, options, ref budget, out _);
        });
        exDirect.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        var converter = new XmlElementNodeConverter();
        XmlProcessingException exBridge = Should.Throw<XmlProcessingException>(() =>
        {
            _ = FastConverterBridge.ReadLeafWithConverter(converter, typeof(XmlElementNode), over257Utf8, ancestorNamespaces: null, remainingMaxDepth: 16, options);
        });
        exBridge.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        byte[] overHolderUtf8 = Encoding.UTF8.GetBytes(
            "<ElementNodeQuota1488Holder><Payload>" + Encoding.UTF8.GetString(over257Utf8) + "</Payload></ElementNodeQuota1488Holder>");
        XmlProcessingException exEndToEnd = Should.Throw<XmlProcessingException>(() =>
        {
            _ = XmlSerializer.Deserialize<ElementNodeQuota1488Holder>(overHolderUtf8.AsSpan(), options);
        });
        exEndToEnd.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        // Parity with prefixed fallback (Utf8CoreXmlReader)
        byte[] prefixedOver257Utf8 = BuildElementWithAttributes("p:r", Utf8CoreXmlReader.MaxOrdinaryAttributes + 1, defaultNamespace: null, extraDecl: " xmlns:p=\"urn:p\"");
        XmlProcessingException exPrefixed = Should.Throw<XmlProcessingException>(() =>
        {
            _ = FastConverterBridge.ReadLeafWithConverter(converter, typeof(XmlElementNode), prefixedOver257Utf8, ancestorNamespaces: null, remainingMaxDepth: 16, options);
        });
        exPrefixed.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
    }

    [Test]
    public void TryReadFastUtf8Snapshot_QuotaViolationOrFallback_DoesNotMutateNamespaceBudget()
    {
        var options = new XmlSerializerOptions();
        KeyValuePair<string, string>[] ancestors =
        [
            new(string.Empty, "urn:outer:default"),
            new("p", "urn:outer:p"),
        ];

        // Child exceeds MaxNameLength AFTER root CommitPendingStart charged tentativeBudget
        string overName = new('z', Utf8CoreXmlReader.MaxNameBytes + 1);
        byte[] overChildNameUtf8 = Encoding.UTF8.GetBytes($"<root><{overName}/></root>");
        long budget = 50_000;
        XmlProcessingException exName = Should.Throw<XmlProcessingException>(() =>
        {
            _ = XmlElementNodeConverter.TryReadFastUtf8Snapshot(overChildNameUtf8, ancestors, remainingMaxDepth: 16, options, ref budget, out _);
        });
        exName.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        budget.ShouldBe(50_000);

        // Child exceeds MaxAttributes AFTER root CommitPendingStart charged tentativeBudget
        string childWith257Attrs = Encoding.UTF8.GetString(BuildElementWithAttributes("child", Utf8CoreXmlReader.MaxOrdinaryAttributes + 1, defaultNamespace: null));
        byte[] overChildAttrsUtf8 = Encoding.UTF8.GetBytes($"<root>{childWith257Attrs}</root>");
        XmlProcessingException exAttrs = Should.Throw<XmlProcessingException>(() =>
        {
            _ = XmlElementNodeConverter.TryReadFastUtf8Snapshot(overChildAttrsUtf8, ancestors, remainingMaxDepth: 16, options, ref budget, out _);
        });
        exAttrs.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        budget.ShouldBe(50_000);

        // Prefixed child returns false (clean fallback) without mutating namespaceBudget
        byte[] prefixedChildUtf8 = "<root><p:child/></root>"u8.ToArray();
        XmlElementNodeConverter.TryReadFastUtf8Snapshot(prefixedChildUtf8, ancestors, remainingMaxDepth: 16, options, ref budget, out XmlElementNode? fallbackResult)
            .ShouldBeFalse();
        fallbackResult.ShouldBeNull();
        budget.ShouldBe(50_000);
    }

    private static byte[] BuildElementWithAttributes(string elementName, int ordinaryAttributeCount, string? defaultNamespace, string extraDecl = "")
    {
        var sb = new StringBuilder();
        sb.Append('<').Append(elementName);
        if (defaultNamespace is not null)
            sb.Append(" xmlns=\"").Append(defaultNamespace).Append('"');
        if (extraDecl.Length > 0)
            sb.Append(extraDecl);
        for (int i = 0; i < ordinaryAttributeCount; i++)
            sb.Append(CultureInfo.InvariantCulture, $" a{i}=\"{i}\"");
        sb.Append("/>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}
