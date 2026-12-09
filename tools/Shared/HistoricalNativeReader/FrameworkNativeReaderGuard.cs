using System.Xml;
using System.Text.Xml;
using System.Net;
using System.Runtime.ExceptionServices;

namespace XmlTools.Shared.HistoricalNativeReader;

/// <summary>Nonshipping historical native/injected guard, preserving the retired Core control.</summary>
internal sealed class FrameworkNativeReaderGuard(XmlReader inner, int maxDepth, BomObservingStream? transport = null, bool trustedDtdSubset = false, bool factoryNativeReader = false)
    : global::System.Xml.XmlReader, IXmlLineInfo, IXmlNamespaceResolver
{
    private ExceptionDispatchInfo? _failure;
    private bool FactoryValueChunks => factoryNativeReader && !trustedDtdSubset;
    private bool _factoryOperationPending;
    private bool _published;

    // Inherit framework helpers so every consuming virtual call returns through this guard,
    // not inner. Keep null Settings and unsupported base ReadAsync/GetValueAsync.
    private void CheckFactoryOperationPending()
    {
        if (!_factoryOperationPending) return;
        var error = new InvalidOperationException("Nested reads are not supported while a native reader operation is pending.");
        _failure ??= ExceptionDispatchInfo.Capture(error);
        _failure.Throw();
    }

    public override bool CanReadValueChunk => FactoryValueChunks;

    public override int ReadValueChunk(char[] buffer, int index, int count)
    {
        CheckFactoryOperationPending();
        if (!FactoryValueChunks) return base.ReadValueChunk(buffer, index, count);
        ThrowIfFailed();
        if (!_published || inner.ReadState != ReadState.Interactive)
            throw new InvalidOperationException("A successfully published node is required to read a value chunk.");
        if (!inner.HasValue) throw new InvalidOperationException("The current node has no value to read in chunks.");
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        _factoryOperationPending = true;
        try
        {
            int result = inner.ReadValueChunk(buffer, index, count);
            // Borrowed input can swallow a rejected reentrant call. Never publish success.
            ThrowIfFailed();
            return result;
        }
        catch (Exception error)
        {
            ThrowIfFailed();
            _failure ??= CaptureFailure(error);
            throw;
        }
        finally
        {
            _factoryOperationPending = false;
        }
    }
    private bool _checkDtdNamespaces;
    private Dictionary<string, string>? _namespaceOverrides;
    private List<(int Depth, string Prefix, string? Previous)>? _namespaceChanges;
    private int _scopeExitDepth = -1;
    private readonly long _namespaceWorkLimit = inner.Settings is { MaxCharactersInDocument: > 0 } settings ? settings.MaxCharactersInDocument : 1024 * 1024;
    private long _namespaceWork;
    private bool _namespaceWorkExceeded;
    private bool _namespaceWorkRequired;

    private void ChargeNamespaceWork(long units)
    {
        // Saturate while corrections are absent: ordinary native documents have no new limit.
        if (units > _namespaceWorkLimit - _namespaceWork) _namespaceWorkExceeded = true;
        else _namespaceWork += units;
        CheckNamespaceWork();
    }

    private void CheckNamespaceWork()
    {
        if (_namespaceWorkRequired && _namespaceWorkExceeded)
            throw new XmlException("XML namespace comparison resource limit exceeded.", null, LineNumber, LinePosition);
    }

    private bool NamespaceEquals(string? left, string? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null || left.Length != right.Length) return false;
        ChargeNamespaceWork((long)left.Length + right.Length);
        return string.Equals(left, right, StringComparison.Ordinal);
    }

    private sealed class NamespaceComparer(FrameworkNativeReaderGuard owner) : IEqualityComparer<string>
    {
        public bool Equals(string? left, string? right) => owner.NamespaceEquals(left, right);
        public int GetHashCode(string value)
        {
            owner.ChargeNamespaceWork(value.Length);
            return StringComparer.Ordinal.GetHashCode(value);
        }
    }

    internal void ThrowIfFailed() => _failure?.Throw();

    private static ExceptionDispatchInfo CaptureFailure(Exception error) => ExceptionDispatchInfo.Capture(error);

    private static XmlException GuardError(string message, int lineNumber = 0, int linePosition = 0) =>
        new(message, null, lineNumber, linePosition);

    public override bool Read()
    {
        CheckFactoryOperationPending();
        if (_failure is not null) return false;
        if (factoryNativeReader) _factoryOperationPending = true;
        if (FactoryValueChunks) _published = false;
        try
        {
            if (_checkDtdNamespaces) RestoreNamespaceOverrides();
            bool result = inner.Read();
            if (factoryNativeReader) ThrowIfFailed();
            if (!result) return false;
            RejectEntityReference();
            // Observe the document, not Settings: injected readers need not expose settings.
            if (inner.NodeType == XmlNodeType.DocumentType)
            {
                if (trustedDtdSubset && NativeDtdNameGuard.GetNameError(inner.Value.AsSpan()) is string dtdError)
                    throw new XmlException(dtdError, null, LineNumber, LinePosition);
                _checkDtdNamespaces = true;
            }
            if (inner.NodeType == XmlNodeType.Element)
            {
                if (inner.Depth >= maxDepth)
                    throw GuardError($"XML depth exceeds the limit of {maxDepth}.");
                // Namespaces 1.0 §3: xmlns declares bindings; it cannot prefix an element.
                if (string.Equals(inner.Prefix, "xmlns", StringComparison.Ordinal))
                    throw GuardError("Element names must not have the reserved 'xmlns' prefix.", LineNumber, LinePosition);
                // Value/GetAttribute can flatten incomplete values; inspect their events before exposing the element.
                if (inner.MoveToFirstAttribute())
                {
                    do
                    {
                        while (inner.ReadAttributeValue()) RejectEntityReference();
                    } while (inner.MoveToNextAttribute());
                    inner.MoveToElement();
                }
                if (_checkDtdNamespaces)
                {
                    CheckExpandedAttributeNames();
                    if (inner.IsEmptyElement) _scopeExitDepth = inner.Depth;
                }
            }
            else if (inner.NodeType == XmlNodeType.XmlDeclaration && DeclarationError(inner, transport: transport) is string error)
                throw new XmlException(error, null, LineNumber, LinePosition);
            if (_checkDtdNamespaces && inner.NodeType == XmlNodeType.EndElement) _scopeExitDepth = inner.Depth;
            if (factoryNativeReader) ThrowIfFailed();
            if (FactoryValueChunks) _published = true;
            return true;
        }
        catch (Exception error)
        {
            if (factoryNativeReader) ThrowIfFailed();
            _failure ??= CaptureFailure(error);
            throw;
        }
        finally
        {
            if (factoryNativeReader) _factoryOperationPending = false;
        }
    }
    private void RestoreNamespaceOverrides()
    {
        if (_scopeExitDepth < 0) return;
        while (_namespaceChanges is { Count: > 0 } changes && changes[^1].Depth >= _scopeExitDepth)
        {
            var change = changes[^1];
            if (change.Previous is null) _namespaceOverrides!.Remove(change.Prefix);
            else _namespaceOverrides![change.Prefix] = change.Previous;
            changes.RemoveAt(changes.Count - 1);
        }
        _scopeExitDepth = -1;
    }

    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private static bool InvalidBinding(string prefix, string uri) => string.Equals(prefix, "xmlns", StringComparison.Ordinal) || string.Equals(uri, Xmlns, StringComparison.Ordinal) ||
        (string.Equals(prefix, "xml", StringComparison.Ordinal) ? !string.Equals(uri, Xml, StringComparison.Ordinal) : string.Equals(uri, Xml, StringComparison.Ordinal)) || (prefix.Length != 0 && uri.Length == 0);

    private void CheckExpandedAttributeNames()
    {
        if (inner.MoveToFirstAttribute())
        {
            do
            {
                bool prefixed = string.Equals(inner.Prefix, "xmlns", StringComparison.Ordinal);
                if (!prefixed && !(inner.Prefix.Length == 0 && string.Equals(inner.LocalName, "xmlns", StringComparison.Ordinal))) continue;
                string prefix = prefixed ? inner.LocalName : string.Empty;
                string uri = inner.Value;
                // Namespaces 1.0 §3 applies to the actual normalized value, even
                // when native binding checks used a different, pre-DTD value.
                // Constant comparisons are length-gated ordinal checks, bounded
                // by the reserved names/URIs; no arbitrary URI scan is added.
                if (InvalidBinding(prefix, uri))
                    throw new XmlException("Invalid namespace declaration.", null, LineNumber, LinePosition);
                // Default bindings do not qualify attributes and need no override.
                if (!prefixed) continue;
                string? previous = null;
                _namespaceOverrides?.TryGetValue(prefix, out previous);
                // Value is already normalized by the native DTD-aware reader. Do not
                // trim or expand it again, or use it to project the reader's DOM/URI APIs.
                string? corrected = NamespaceEquals(uri, inner.LookupNamespace(prefix))
                    ? null : uri;
                if (corrected is not null)
                {
                    _namespaceWorkRequired = true;
                    CheckNamespaceWork();
                }
                if (NamespaceEquals(previous, corrected)) continue;
                _namespaceOverrides ??= new(StringComparer.Ordinal);
                _namespaceChanges ??= new();
                _namespaceChanges.Add((inner.Depth - 1, prefix, previous));
                if (corrected is null) _namespaceOverrides.Remove(prefix);
                else _namespaceOverrides[prefix] = corrected;
            } while (inner.MoveToNextAttribute());
            inner.MoveToElement();
        }
        // Native duplicate checking remains sufficient unless a binding differs.
        if (_namespaceOverrides is not { Count: > 0 }) return;
        Dictionary<string, string>? firstNamespaces = null;
        HashSet<(string LocalName, int NamespaceId)>? names = null;
        Dictionary<string, int>? namespaceIds = null;
        Dictionary<string, int>? namespaceReferences = null;

        int NamespaceId(string uri)
        {
            namespaceReferences ??= new(ReferenceEqualityComparer.Instance);
            if (namespaceReferences.TryGetValue(uri, out int id)) return id;
            namespaceIds ??= new(new NamespaceComparer(this));
            if (!namespaceIds.TryGetValue(uri, out id))
            {
                id = namespaceIds.Count;
                namespaceIds.Add(uri, id);
            }
            namespaceReferences.Add(uri, id);
            return id;
        }

        // Reference hits stay cheap. Content hashes and comparisons (including
        // collision probes) are cumulatively charged before ordinal work. Caches
        // expire per tag; sibling rehashing spends the same document-wide budget.
        // This bounds URI-content work, not all dictionary/name/native-reader work.
        if (inner.MoveToFirstAttribute())
        {
            do
            {
                if (string.Equals(inner.Prefix, "xmlns", StringComparison.Ordinal) || (inner.Prefix.Length == 0 && string.Equals(inner.LocalName, "xmlns", StringComparison.Ordinal))) continue;
                string ns = inner.Prefix.Length == 0 ? string.Empty
                    : _namespaceOverrides.TryGetValue(inner.Prefix, out var corrected) ? corrected : inner.NamespaceURI;
                firstNamespaces ??= new(StringComparer.Ordinal);
                string localName = inner.LocalName;
                if (firstNamespaces.TryAdd(localName, ns)) continue;
                names ??= new();
                names.Add((localName, NamespaceId(firstNamespaces[localName])));
                if (!names.Add((localName, NamespaceId(ns))))
                    throw new XmlException("Duplicate expanded XML attribute name.", null, LineNumber, LinePosition);
            } while (inner.MoveToNextAttribute());
            inner.MoveToElement();
        }
    }

    internal static string? DeclarationError(XmlReader reader, bool hasUtf8Bom = false, BomObservingStream? transport = null)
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
            if ((hasUtf8Bom || transport?.HasUtf8Bom == true) && EncodingDeclarationPolicy.ConflictsWithUtf8(name))
                return "The XML encoding declaration conflicts with the UTF-8 byte order mark.";
            if (transport is not null && transport.ConflictsWithDeclaration(name, out bool isSignature))
                return isSignature
                    ? "The XML encoding declaration conflicts with the initial byte signature."
                    : "The XML encoding declaration conflicts with the byte order mark.";
        }
        return null;
    }

    private void RejectEntityReference()
    {
        if (inner.NodeType == XmlNodeType.EntityReference)
            throw GuardError("Unexpanded XML entity references cannot be consumed as complete values.", LineNumber, LinePosition);
    }

    private XmlReader NodeCursor
    {
        get
        {
            CheckFactoryOperationPending();
            return inner;
        }
    }

    public override int AttributeCount => NodeCursor.AttributeCount;
    public override string BaseURI => NodeCursor.BaseURI;
    public override int Depth => NodeCursor.Depth;
    public override bool EOF => inner.EOF;
    public override bool HasValue => NodeCursor.HasValue;
    public override bool IsEmptyElement => NodeCursor.IsEmptyElement;
    public override bool IsDefault => NodeCursor.IsDefault;

    public override string LocalName => NodeCursor.LocalName;
    public override string NamespaceURI => NodeCursor.NamespaceURI;
    public override XmlNameTable NameTable => inner.NameTable;
    public override XmlNodeType NodeType => NodeCursor.NodeType;
    public override string Prefix => NodeCursor.Prefix;
    public override ReadState ReadState => inner.ReadState == ReadState.Closed ? ReadState.Closed : _failure is not null ? ReadState.Error : inner.ReadState;
    public override string Value
    {
        get
        {
            CheckFactoryOperationPending();
            if (!factoryNativeReader) return inner.Value;
            // Native Value can finish partial text; retain factory operation exclusion.
            ThrowIfFailed();
            _factoryOperationPending = true;
            try { return ReadGuardedValueCore(); }
            finally { _factoryOperationPending = false; }
        }
    }

    // The caller owns operation exclusion.
    private string ReadGuardedValueCore()
    {
        ThrowIfFailed();
        try
        {
            string value = inner.Value;
            ThrowIfFailed();
            return value;
        }
        catch (Exception error)
        {
            ThrowIfFailed();
            _failure ??= CaptureFailure(error);
            throw;
        }
    }
    public override string Name => NodeCursor.Name;
    public override char QuoteChar => NodeCursor.QuoteChar;
    public override string XmlLang => NodeCursor.XmlLang;
    public override XmlSpace XmlSpace => NodeCursor.XmlSpace;
    public override string? GetAttribute(string name)
    {
        CheckFactoryOperationPending();
        return inner.GetAttribute(name);
    }
    public override string? GetAttribute(string name, string? namespaceURI)
    {
        CheckFactoryOperationPending();
        return inner.GetAttribute(name, namespaceURI);
    }
    public override string GetAttribute(int i)
    {
        CheckFactoryOperationPending();
        return inner.GetAttribute(i);
    }
    public override string? LookupNamespace(string prefix)
    {
        CheckFactoryOperationPending();
        return inner.LookupNamespace(prefix);
    }
    private IXmlNamespaceResolver NamespaceResolver
    {
        get
        {
            CheckFactoryOperationPending();
            return inner as IXmlNamespaceResolver
                ?? throw new NotSupportedException("The underlying reader does not expose namespace scope information.");
        }
    }
    IDictionary<string, string> IXmlNamespaceResolver.GetNamespacesInScope(XmlNamespaceScope scope) => NamespaceResolver.GetNamespacesInScope(scope);
    string? IXmlNamespaceResolver.LookupPrefix(string namespaceName) => NamespaceResolver.LookupPrefix(namespaceName);
    public override bool MoveToAttribute(string name)
    {
        CheckFactoryOperationPending();
        return inner.MoveToAttribute(name);
    }
    public override bool MoveToAttribute(string name, string? ns)
    {
        CheckFactoryOperationPending();
        return inner.MoveToAttribute(name, ns);
    }
    public override void MoveToAttribute(int i)
    {
        CheckFactoryOperationPending();
        if (factoryNativeReader) inner.MoveToAttribute(i);
        else base.MoveToAttribute(i);
    }
    public override bool MoveToElement()
    {
        CheckFactoryOperationPending();
        return inner.MoveToElement();
    }
    public override bool MoveToFirstAttribute()
    {
        CheckFactoryOperationPending();
        return inner.MoveToFirstAttribute();
    }
    public override bool MoveToNextAttribute()
    {
        CheckFactoryOperationPending();
        return inner.MoveToNextAttribute();
    }
    public override bool ReadAttributeValue()
    {
        CheckFactoryOperationPending();
        return inner.ReadAttributeValue();
    }
    public override bool CanResolveEntity => inner.CanResolveEntity;
    public override void ResolveEntity()
    {
        CheckFactoryOperationPending();
        inner.ResolveEntity();
    }
    public override void Close()
    {
        CheckFactoryOperationPending();
        inner.Close();
    }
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
