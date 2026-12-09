using System.Text.Xml;
using System.Xml;

namespace XmlTools.Shared;

// Nonshipping, synchronous boundary adapter for the existing framework tree loaders,
// serializer and XmlWriter.WriteNode. It never reparses input or changes reader policy.
// The caller's using Core reader/subtree owns disposal: disposing this view does nothing;
// an explicit Close still forwards, just as it did when the consumer received the reader.
// Settings stays null: Core policy cannot be faithfully described by XmlReaderSettings.
// This is not a general framework reader clone (no async/schema/typed-object adaptation).
internal sealed class CoreXmlFrameworkReader : XmlReader, IXmlLineInfo, IXmlNamespaceResolver
{
    private readonly CoreXmlReader reader;
    private readonly XmlNameTable nameTable;

    internal CoreXmlFrameworkReader(CoreXmlReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        this.reader = reader;
        nameTable = new AtomTable(reader.NameTable);
    }

    // Core's owned enum contracts use the corresponding framework numeric values.
    public override XmlNodeType NodeType => (XmlNodeType)reader.NodeType;
    public override ReadState ReadState => (ReadState)reader.ReadState;
    public override XmlSpace XmlSpace => (XmlSpace)reader.XmlSpace;
    public override string Name => reader.Name;
    public override string LocalName => reader.LocalName;
    public override string Prefix => reader.Prefix;
    public override string NamespaceURI => reader.NamespaceURI;
    public override string Value => reader.Value;
    public override string BaseURI => reader.BaseURI;
    public override int Depth => reader.Depth;
    public override int AttributeCount => reader.AttributeCount;
    public override bool HasValue => reader.HasValue;
    public override bool HasAttributes => reader.HasAttributes;
    public override bool IsEmptyElement => reader.IsEmptyElement;
    public override bool IsDefault => reader.IsDefault;
    public override char QuoteChar => reader.QuoteChar;
    public override string XmlLang => reader.XmlLang;
    public override bool EOF => reader.EOF;
    public override Type ValueType => reader.ValueType;
    public override XmlNameTable NameTable => nameTable;
    public int LineNumber => reader.LineNumber;
    public int LinePosition => reader.LinePosition;
    public bool HasLineInfo() => reader.HasLineInfo();
    public override string? GetAttribute(string name) => reader.GetAttribute(name);
    public override string? GetAttribute(string name, string? namespaceURI) => reader.GetAttribute(name, namespaceURI);
    public override string GetAttribute(int i) => reader.GetAttribute(i);
    public override bool MoveToAttribute(string name) => reader.MoveToAttribute(name);
    public override bool MoveToAttribute(string name, string? ns) => reader.MoveToAttribute(name, ns);
    public override void MoveToAttribute(int i) => reader.MoveToAttribute(i);
    public override bool MoveToFirstAttribute() => reader.MoveToFirstAttribute();
    public override bool MoveToNextAttribute() => reader.MoveToNextAttribute();
    public override bool MoveToElement() => reader.MoveToElement();
    public override bool ReadAttributeValue() => reader.ReadAttributeValue();
    public override bool Read() => reader.Read();
    public override void Close() => reader.Close();
#pragma warning disable CA2215 // The Core owner disposes exactly once; base XmlReader.Dispose(true) would close the borrowed cursor.
    protected override void Dispose(bool disposing) { }
#pragma warning restore CA2215
    public override string? LookupNamespace(string prefix) => reader.LookupNamespace(prefix);
    public string? LookupPrefix(string namespaceName) => reader.LookupPrefix(namespaceName);
    public IDictionary<string, string> GetNamespacesInScope(XmlNamespaceScope scope) =>
        reader.GetNamespacesInScope((CoreXmlNamespaceScope)scope);
    public override bool CanResolveEntity => reader.CanResolveEntity;
    public override void ResolveEntity() => reader.ResolveEntity();
    public override bool CanReadValueChunk => reader.CanReadValueChunk;
    public override int ReadValueChunk(char[] buffer, int index, int count) => reader.ReadValueChunk(buffer, index, count);
    public override bool CanReadBinaryContent => reader.CanReadBinaryContent;
    public override int ReadContentAsBase64(byte[] buffer, int index, int count) => reader.ReadContentAsBase64(buffer, index, count);
    public override int ReadElementContentAsBase64(byte[] buffer, int index, int count) => reader.ReadElementContentAsBase64(buffer, index, count);
    public override int ReadContentAsBinHex(byte[] buffer, int index, int count) => reader.ReadContentAsBinHex(buffer, index, count);
    public override int ReadElementContentAsBinHex(byte[] buffer, int index, int count) => reader.ReadElementContentAsBinHex(buffer, index, count);

    // Keep the supported consumers' compound operations on the owned guarded cursor,
    // rather than inheriting framework string collectors and navigation implementations.
    public override XmlNodeType MoveToContent() => (XmlNodeType)reader.MoveToContent();
    public override void Skip() => reader.Skip();
    public override void ReadStartElement() => reader.ReadStartElement();
    public override void ReadStartElement(string name) => reader.ReadStartElement(name);
    public override void ReadStartElement(string localname, string ns) => reader.ReadStartElement(localname, ns);
    public override void ReadEndElement() => reader.ReadEndElement();
    public override bool IsStartElement() => reader.IsStartElement();
    public override bool IsStartElement(string name) => reader.IsStartElement(name);
    public override bool IsStartElement(string localname, string ns) => reader.IsStartElement(localname, ns);
    public override string ReadString() => reader.ReadString();
    public override string ReadElementString() => reader.ReadElementString();
    public override string ReadElementString(string name) => reader.ReadElementString(name);
    public override string ReadElementString(string localname, string ns) => reader.ReadElementString(localname, ns);
    public override string ReadContentAsString() => reader.ReadContentAsString();
    public override string ReadElementContentAsString() => reader.ReadElementContentAsString();
    public override string ReadElementContentAsString(string localName, string namespaceURI) => reader.ReadElementContentAsString(localName, namespaceURI);

    private sealed class AtomTable(CoreXmlNameTable table) : XmlNameTable
    {
        public override string Add(string value) => table.Add(value);
        public override string Add(char[] array, int offset, int length) => table.Add(array, offset, length);
        public override string? Get(string value) => table.Get(value);
        public override string? Get(char[] array, int offset, int length) => table.Get(array, offset, length);
    }
}
