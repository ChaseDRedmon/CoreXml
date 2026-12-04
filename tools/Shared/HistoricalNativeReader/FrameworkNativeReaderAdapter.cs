using System.Xml;
using System.Text.Xml;

namespace XmlTools.Shared.HistoricalNativeReader;

/// <summary>Nonshipping historical native control, relocated from Core without changing its forwarding behavior.</summary>
// All native helpers run on reader itself: a selected guard must never be bypassed.
internal sealed class FrameworkNativeReaderAdapter(XmlReader reader) : CoreXmlReader, IXmlNamespaceResolver
{
    internal XmlReader FrameworkReader => reader;
    internal void ThrowIfFailed()
    {
        if (reader is FrameworkNativeReaderGuard guard) guard.ThrowIfFailed();
    }

    private CoreXmlNameTable? _nameTable;
    public override CoreXmlNameTable NameTable => _nameTable ??= new NativeNameTable(reader.NameTable);
    // Native guard Settings were absent; do not invent an owned policy observation.
    public override CoreXmlReaderSettings? Settings => null;
    public override int LineNumber => (reader as IXmlLineInfo)?.LineNumber ?? 0;
    public override int LinePosition => (reader as IXmlLineInfo)?.LinePosition ?? 0;
    public override bool HasLineInfo() => reader is IXmlLineInfo info && info.HasLineInfo();

    private IXmlNamespaceResolver NamespaceResolver => reader as IXmlNamespaceResolver
        ?? throw new NotSupportedException("The underlying reader does not expose namespace scope information.");
    public override string? LookupPrefix(string namespaceName) => NamespaceResolver.LookupPrefix(namespaceName);
    public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) =>
        NamespaceResolver.GetNamespacesInScope((XmlNamespaceScope)scope);
    IDictionary<string, string> IXmlNamespaceResolver.GetNamespacesInScope(XmlNamespaceScope scope) =>
        NamespaceResolver.GetNamespacesInScope(scope);

    public override CoreXmlNodeType NodeType => (CoreXmlNodeType)reader.NodeType;
    public override string Name => reader.Name;
    public override string LocalName => reader.LocalName;
    public override string Prefix => reader.Prefix;
    public override string NamespaceURI => reader.NamespaceURI;
    public override string Value => reader.Value;
    public override string BaseURI => reader.BaseURI;
    public override int Depth => reader.Depth;
    public override int AttributeCount => reader.AttributeCount;
    public override bool HasValue => reader.HasValue;
    public override bool IsEmptyElement => reader.IsEmptyElement;
    public override bool IsDefault => reader.IsDefault;
    public override char QuoteChar => reader.QuoteChar;
    public override string XmlLang => reader.XmlLang;
    public override CoreXmlSpace XmlSpace => (CoreXmlSpace)reader.XmlSpace;
    public override bool EOF => reader.EOF;
    public override CoreXmlReadState ReadState => (CoreXmlReadState)reader.ReadState;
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
    public override Task<bool> ReadAsync() => reader.ReadAsync();
    public override void Close() => reader.Close();
    public override string? LookupNamespace(string prefix) => reader.LookupNamespace(prefix);
    public override void ResolveEntity() => reader.ResolveEntity();
    public override int ReadValueChunk(char[] buffer, int index, int count) => reader.ReadValueChunk(buffer, index, count);
    public override Task<int> ReadValueChunkAsync(char[] buffer, int index, int count) => reader.ReadValueChunkAsync(buffer, index, count);
    public override int ReadContentAsBase64(byte[] buffer, int index, int count) => reader.ReadContentAsBase64(buffer, index, count);
    public override int ReadElementContentAsBase64(byte[] buffer, int index, int count) => reader.ReadElementContentAsBase64(buffer, index, count);
    public override int ReadContentAsBinHex(byte[] buffer, int index, int count) => reader.ReadContentAsBinHex(buffer, index, count);
    public override int ReadElementContentAsBinHex(byte[] buffer, int index, int count) => reader.ReadElementContentAsBinHex(buffer, index, count);
    public override Task<int> ReadContentAsBase64Async(byte[] buffer, int index, int count) => reader.ReadContentAsBase64Async(buffer, index, count);
    public override Task<int> ReadElementContentAsBase64Async(byte[] buffer, int index, int count) => reader.ReadElementContentAsBase64Async(buffer, index, count);
    public override Task<int> ReadContentAsBinHexAsync(byte[] buffer, int index, int count) => reader.ReadContentAsBinHexAsync(buffer, index, count);
    public override Task<int> ReadElementContentAsBinHexAsync(byte[] buffer, int index, int count) => reader.ReadElementContentAsBinHexAsync(buffer, index, count);
    public override CoreXmlReader ReadSubtree() => new FrameworkNativeReaderAdapter(reader.ReadSubtree());
    public override string ReadInnerXml() => reader.ReadInnerXml();
    public override string ReadOuterXml() => reader.ReadOuterXml();
    public override Task<string> ReadInnerXmlAsync() => reader.ReadInnerXmlAsync();
    public override Task<string> ReadOuterXmlAsync() => reader.ReadOuterXmlAsync();
    public override object ReadContentAsObject() => reader.ReadContentAsObject();
    public override object ReadElementContentAsObject() => reader.ReadElementContentAsObject();
    public override object ReadElementContentAsObject(string localName, string namespaceURI) => reader.ReadElementContentAsObject(localName, namespaceURI);
    public override bool ReadContentAsBoolean() => reader.ReadContentAsBoolean();
    public override bool ReadElementContentAsBoolean() => reader.ReadElementContentAsBoolean();
    public override bool ReadElementContentAsBoolean(string localName, string namespaceURI) => reader.ReadElementContentAsBoolean(localName, namespaceURI);
    public override DateTime ReadContentAsDateTime() => reader.ReadContentAsDateTime();
    public override DateTime ReadElementContentAsDateTime() => reader.ReadElementContentAsDateTime();
    public override DateTime ReadElementContentAsDateTime(string localName, string namespaceURI) => reader.ReadElementContentAsDateTime(localName, namespaceURI);
    public override DateTimeOffset ReadContentAsDateTimeOffset() => reader.ReadContentAsDateTimeOffset();
    public override double ReadContentAsDouble() => reader.ReadContentAsDouble();
    public override double ReadElementContentAsDouble() => reader.ReadElementContentAsDouble();
    public override double ReadElementContentAsDouble(string localName, string namespaceURI) => reader.ReadElementContentAsDouble(localName, namespaceURI);
    public override float ReadContentAsFloat() => reader.ReadContentAsFloat();
    public override float ReadElementContentAsFloat() => reader.ReadElementContentAsFloat();
    public override float ReadElementContentAsFloat(string localName, string namespaceURI) => reader.ReadElementContentAsFloat(localName, namespaceURI);
    public override decimal ReadContentAsDecimal() => reader.ReadContentAsDecimal();
    public override decimal ReadElementContentAsDecimal() => reader.ReadElementContentAsDecimal();
    public override decimal ReadElementContentAsDecimal(string localName, string namespaceURI) => reader.ReadElementContentAsDecimal(localName, namespaceURI);
    public override int ReadContentAsInt() => reader.ReadContentAsInt();
    public override int ReadElementContentAsInt() => reader.ReadElementContentAsInt();
    public override int ReadElementContentAsInt(string localName, string namespaceURI) => reader.ReadElementContentAsInt(localName, namespaceURI);
    public override long ReadContentAsLong() => reader.ReadContentAsLong();
    public override long ReadElementContentAsLong() => reader.ReadElementContentAsLong();
    public override long ReadElementContentAsLong(string localName, string namespaceURI) => reader.ReadElementContentAsLong(localName, namespaceURI);
    public override string ReadContentAsString() => reader.ReadContentAsString();
    public override string ReadElementContentAsString() => reader.ReadElementContentAsString();
    public override string ReadElementContentAsString(string localName, string namespaceURI) => reader.ReadElementContentAsString(localName, namespaceURI);
    public override void Skip() => reader.Skip();
    public override string ReadString() => reader.ReadString();
    public override CoreXmlNodeType MoveToContent() => (CoreXmlNodeType)reader.MoveToContent();
    public override void ReadStartElement() => reader.ReadStartElement();
    public override void ReadStartElement(string name) => reader.ReadStartElement(name);
    public override void ReadStartElement(string localname, string ns) => reader.ReadStartElement(localname, ns);
    public override string ReadElementString() => reader.ReadElementString();
    public override string ReadElementString(string name) => reader.ReadElementString(name);
    public override string ReadElementString(string localname, string ns) => reader.ReadElementString(localname, ns);
    public override void ReadEndElement() => reader.ReadEndElement();
    public override bool IsStartElement() => reader.IsStartElement();
    public override bool IsStartElement(string name) => reader.IsStartElement(name);
    public override bool IsStartElement(string localname, string ns) => reader.IsStartElement(localname, ns);
    public override bool ReadToFollowing(string name) => reader.ReadToFollowing(name);
    public override bool ReadToFollowing(string localName, string namespaceURI) => reader.ReadToFollowing(localName, namespaceURI);
    public override bool ReadToDescendant(string name) => reader.ReadToDescendant(name);
    public override bool ReadToDescendant(string localName, string namespaceURI) => reader.ReadToDescendant(localName, namespaceURI);
    public override bool ReadToNextSibling(string name) => reader.ReadToNextSibling(name);
    public override bool ReadToNextSibling(string localName, string namespaceURI) => reader.ReadToNextSibling(localName, namespaceURI);
    public override Task<string> GetValueAsync() => reader.GetValueAsync();
    public override Task<object> ReadContentAsObjectAsync() => reader.ReadContentAsObjectAsync();
    public override Task<string> ReadContentAsStringAsync() => reader.ReadContentAsStringAsync();
    public override Task<object> ReadElementContentAsObjectAsync() => reader.ReadElementContentAsObjectAsync();
    public override Task<string> ReadElementContentAsStringAsync() => reader.ReadElementContentAsStringAsync();
    public override async Task<CoreXmlNodeType> MoveToContentAsync() => (CoreXmlNodeType)await reader.MoveToContentAsync().ConfigureAwait(false);
    public override Task SkipAsync() => reader.SkipAsync();
    public override bool HasAttributes => reader.HasAttributes;
    public override Type ValueType => reader.ValueType;
    public override bool CanResolveEntity => reader.CanResolveEntity;
    public override bool CanReadValueChunk => reader.CanReadValueChunk;
    public override bool CanReadBinaryContent => reader.CanReadBinaryContent;

    public override string? this[string name] => reader[name];
    public override string? this[string name, string? namespaceURI] => reader[name, namespaceURI];
    public override string this[int i] => reader[i];

    public override object ReadContentAs(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver) =>
        OwnedResult(reader.ReadContentAs(NativeTarget(returnType), NativeResolver(namespaceResolver)), returnType);
    public override object ReadElementContentAs(Type returnType, ICoreXmlNamespaceResolver namespaceResolver) =>
        OwnedResult(reader.ReadElementContentAs(NativeTarget(returnType), NativeResolver(namespaceResolver)!), returnType);
    public override object ReadElementContentAs(Type returnType, ICoreXmlNamespaceResolver namespaceResolver, string localName, string namespaceURI) =>
        OwnedResult(reader.ReadElementContentAs(NativeTarget(returnType), NativeResolver(namespaceResolver)!, localName, namespaceURI), returnType);

    public override Task<object> ReadContentAsAsync(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver) =>
        OwnedResultAsync(reader.ReadContentAsAsync(NativeTarget(returnType), NativeResolver(namespaceResolver)), returnType);
    public override Task<object> ReadElementContentAsAsync(Type returnType, ICoreXmlNamespaceResolver namespaceResolver) =>
        OwnedResultAsync(reader.ReadElementContentAsAsync(NativeTarget(returnType), NativeResolver(namespaceResolver)!), returnType);

    private IXmlNamespaceResolver? NativeResolver(ICoreXmlNamespaceResolver? resolver) =>
        resolver is null ? null : ReferenceEquals(resolver, this)
            ? reader as IXmlNamespaceResolver ?? this
            : new NativeResolverBridge(resolver);

    private static Type NativeTarget(Type target) =>
        ReferenceEquals(target, typeof(XmlExpandedName)) ? typeof(XmlQualifiedName) :
        ReferenceEquals(target, typeof(XmlExpandedName[])) ? typeof(XmlQualifiedName[]) : target;

    private static object OwnedResult(object value, Type target) => value switch
    {
        XmlQualifiedName name when ReferenceEquals(target, typeof(XmlExpandedName)) => new XmlExpandedName(name.Name, name.Namespace),
        XmlQualifiedName[] names when ReferenceEquals(target, typeof(XmlExpandedName[])) => Array.ConvertAll(names, name => new XmlExpandedName(name.Name, name.Namespace)),
        _ => value
    };

    private static async Task<object> OwnedResultAsync(Task<object> operation, Type target) =>
        OwnedResult(await operation.ConfigureAwait(false), target);

    // Bridges do not catch caller faults or project namespace bindings.
    private sealed class NativeResolverBridge(ICoreXmlNamespaceResolver resolver) : IXmlNamespaceResolver
    {
        public IDictionary<string, string> GetNamespacesInScope(XmlNamespaceScope scope) =>
            resolver.GetNamespacesInScope((CoreXmlNamespaceScope)scope);
        public string? LookupNamespace(string prefix) => resolver.LookupNamespace(prefix);
        public string? LookupPrefix(string namespaceName) => resolver.LookupPrefix(namespaceName);
    }

    private sealed class NativeNameTable(XmlNameTable table) : CoreXmlNameTable
    {
        public override string Add(string value) => table.Add(value);
        public override string Add(char[] array, int offset, int length) => table.Add(array, offset, length);
        public override string? Get(string value) => table.Get(value);
        public override string? Get(char[] array, int offset, int length) => table.Get(array, offset, length);
    }
}
