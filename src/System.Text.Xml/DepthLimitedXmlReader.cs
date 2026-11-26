using System.Xml;
using System.Net;
using System.Runtime.ExceptionServices;

namespace System.Text.Xml;

/// <summary>Checks all consumed nodes, including skipped subtrees and converter reads.</summary>
internal sealed class DepthLimitedXmlReader(XmlReader inner, int maxDepth, BomObservingStream? transport = null) : XmlReader, IXmlLineInfo, IXmlNamespaceResolver
{
    private ExceptionDispatchInfo? _failure;

    internal void ThrowIfFailed() => _failure?.Throw();

    public override bool Read()
    {
        if (_failure is not null) return false;
        try
        {
            bool result = inner.Read();
            if (!result) return false;
            RejectEntityReference();
            if (inner.NodeType == XmlNodeType.Element)
            {
                if (inner.Depth >= maxDepth)
                    throw new XmlException($"XML depth exceeds the limit of {maxDepth}.");
                // Namespaces 1.0 §3: xmlns declares bindings; it cannot prefix an element.
                if (inner.Prefix == "xmlns")
                    throw new XmlException("Element names must not have the reserved 'xmlns' prefix.", null, LineNumber, LinePosition);
                // Value/GetAttribute can flatten incomplete values; inspect their events before exposing the element.
                if (inner.MoveToFirstAttribute())
                {
                    do
                    {
                        while (inner.ReadAttributeValue()) RejectEntityReference();
                    } while (inner.MoveToNextAttribute());
                    inner.MoveToElement();
                }
            }
            else if (inner.NodeType == XmlNodeType.XmlDeclaration && DeclarationError(inner, transport?.HasUtf8Bom == true) is string error)
                throw new XmlException(error, null, LineNumber, LinePosition);
            return true;
        }
        catch (Exception error)
        {
            _failure ??= ExceptionDispatchInfo.Capture(error);
            throw;
        }
    }
    internal static string? DeclarationError(XmlReader reader, bool hasUtf8Bom = false)
    {
        ReadOnlySpan<char> version = reader.GetAttribute("version").AsSpan();
        if (version.Length < 3 || !version.StartsWith("1.") || version[2..].ContainsAnyExceptInRange('0', '9'))
            return "An XML version must match '1.' followed by ASCII digits.";
        // XML 1.0 [81] also applies when a TextReader has already decoded the input.
        if (reader.GetAttribute("encoding") is string name)
        {
            if (name.Length == 0 || !char.IsAsciiLetter(name[0])) return "Invalid XML encoding name.";
            foreach (char ch in name.AsSpan(1))
                if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-')) return "Invalid XML encoding name.";
            if (hasUtf8Bom && BomObservingStream.ConflictsWithUtf8(name))
                return "The XML encoding declaration conflicts with the UTF-8 byte order mark.";
        }
        return null;
    }

    private void RejectEntityReference()
    {
        if (inner.NodeType == XmlNodeType.EntityReference)
            throw new XmlException("Unexpanded XML entity references cannot be consumed as complete values.", null, LineNumber, LinePosition);
    }

    public override int AttributeCount => inner.AttributeCount;
    public override string BaseURI => inner.BaseURI;
    public override int Depth => inner.Depth;
    public override bool EOF => inner.EOF;
    public override bool HasValue => inner.HasValue;
    public override bool IsEmptyElement => inner.IsEmptyElement;
    public override bool IsDefault => inner.IsDefault;
    public override string LocalName => inner.LocalName;
    public override string NamespaceURI => inner.NamespaceURI;
    public override XmlNameTable NameTable => inner.NameTable;
    public override XmlNodeType NodeType => inner.NodeType;
    public override string Prefix => inner.Prefix;
    public override ReadState ReadState => inner.ReadState == ReadState.Closed ? ReadState.Closed : _failure is not null ? ReadState.Error : inner.ReadState;
    public override string Value => inner.Value;
    public override string Name => inner.Name;
    public override char QuoteChar => inner.QuoteChar;
    public override string XmlLang => inner.XmlLang;
    public override XmlSpace XmlSpace => inner.XmlSpace;
    public override string? GetAttribute(string name) => inner.GetAttribute(name);
    public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
    public override string GetAttribute(int i) => inner.GetAttribute(i);
    public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
    private IXmlNamespaceResolver NamespaceResolver => inner as IXmlNamespaceResolver
        ?? throw new NotSupportedException("The underlying reader does not expose namespace scope information.");
    IDictionary<string, string> IXmlNamespaceResolver.GetNamespacesInScope(XmlNamespaceScope scope) => NamespaceResolver.GetNamespacesInScope(scope);
    string? IXmlNamespaceResolver.LookupPrefix(string namespaceName) => NamespaceResolver.LookupPrefix(namespaceName);
    public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
    public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
    public override bool MoveToElement() => inner.MoveToElement();
    public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
    public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
    public override bool ReadAttributeValue() => inner.ReadAttributeValue();
    public override bool CanResolveEntity => inner.CanResolveEntity;
    public override void ResolveEntity() => inner.ResolveEntity();
    public override void Close() => inner.Close();
    public bool HasLineInfo() => inner is IXmlLineInfo info && info.HasLineInfo();
    public int LineNumber => (inner as IXmlLineInfo)?.LineNumber ?? 0;
    public int LinePosition => (inner as IXmlLineInfo)?.LinePosition ?? 0;
}

/// <summary>DTD parsing may expand internal entities, but external resolution always fails without I/O.</summary>
internal sealed class RejectingXmlResolver : XmlResolver
{
    internal static RejectingXmlResolver Instance { get; } = new();
    public override ICredentials? Credentials { set { } }
    public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn) =>
        throw new XmlException("External XML entities and DTDs are not permitted.");
}
