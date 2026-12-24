// Native ABI edge behavior adapted from .NET runtime v10.0.8 (MIT).
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.
// Authority: NameTable.cs and XmlNamespacemanager.cs at runtime commit
// b82454cad0aaaae3db2cf18fbf2cccc36e201ccc. Storage and scope algorithms are owned.

namespace CoreXml.Internal.Reader;

// Atoms belong to one reader, including after its namespace context is cleared.
internal sealed class ReaderAtomTable : CoreXmlNameTable
{
    private readonly HashSet<string> _atoms = new(StringComparer.Ordinal);
    public override string Add(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length == 0) return string.Empty;
        if (_atoms.TryGetValue(key, out string? atom)) return atom;
        _atoms.Add(key);
        return key;
    }

    internal string Add(ReadOnlySpan<char> key)
    {
        if (key.IsEmpty) return string.Empty;
        var lookup = _atoms.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(key, out string? atom)) return atom;
        atom = key.ToString();
        _atoms.Add(atom);
        return atom;
    }

    internal string AddUtf8(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty) return string.Empty;
        if (utf8.Length <= 128)
        {
            StackBuffer128<char> bufStorage = default;
            Span<char> buf = bufStorage.AsSpan(utf8.Length);
            int len = System.Text.Ascii.ToUtf16(utf8, buf, out int written) == System.Buffers.OperationStatus.Done
                ? written
                : System.Text.Encoding.UTF8.GetChars(utf8, buf);
            return Add(buf.Slice(0, len));
        }
        char[] rented = System.Buffers.ArrayPool<char>.Shared.Rent(utf8.Length);
        try
        {
            int len = System.Text.Ascii.ToUtf16(utf8, rented, out int written) == System.Buffers.OperationStatus.Done
                ? written
                : System.Text.Encoding.UTF8.GetChars(utf8, rented);
            return Add(rented.AsSpan(0, len));
        }
        finally
        {
            System.Buffers.ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    public override string? Get(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Length == 0 ? string.Empty : _atoms.TryGetValue(value, out string? atom) ? atom : null;
    }

    private string? Get(ReadOnlySpan<char> key) => key.IsEmpty ? string.Empty
        : _atoms.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(key, out string? atom) ? atom : null;

    public override string Add(char[] key, int start, int len)
    {
        // Native order is observable: zero ignores even null/invalid ranges;
        // otherwise null precedes index checks, which precede negative length.
        if (len == 0) return string.Empty;
        if (start >= key.Length || start < 0 || (long)start + len > key.Length)
        {
            ThrowHelper.ThrowIndexOutOfRangeException();
        }
        ArgumentOutOfRangeException.ThrowIfNegative(len);
        return Add(key.AsSpan(start, len));
    }

    public override string? Get(char[] key, int start, int len)
    {
        if (len == 0) return string.Empty;
        if (start >= key.Length || start < 0 || (long)start + len > key.Length)
        {
            ThrowHelper.ThrowIndexOutOfRangeException();
        }
        if (len < 0) return null;
        return Get(key.AsSpan(start, len));
    }
}

// Only live declarations are retained. The index serves forward lookups; each
// declaration carries its undo index, and each scope marks its first declaration.
internal sealed class ReaderNamespaceContext
{
    internal const int DefaultMaxActiveBindings = 65_536;
    private const int ImplicitDeclarationCount = 3;
    private const string XmlUri = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsUri = "http://www.w3.org/2000/xmlns/";
    private readonly record struct Declaration(string Prefix, string Uri, int Previous);
    private readonly CoreXmlNameTable _atoms;
    private readonly List<Declaration> _declarations = [];
    private readonly Dictionary<string, int> _active = new(StringComparer.Ordinal);
    private readonly Stack<int> _scopes = new();

    internal int ExplicitDeclarationCount => Math.Max(0, _declarations.Count - ImplicitDeclarationCount);

    internal ReaderNamespaceContext(CoreXmlNameTable atoms)
    {
        _atoms = atoms;
        // Preserve native atomization and declaration order independently.
        string xml = atoms.Add("xml");
        string xmlns = atoms.Add("xmlns");
        string empty = atoms.Add(string.Empty);
        Append(empty, empty, -1);
        Append(xmlns, atoms.Add(XmlnsUri), -1);
        Append(xml, atoms.Add(XmlUri), -1);
        _scopes.Push(_declarations.Count);
    }

    internal void PushScope() => _scopes.Push(_declarations.Count);

    internal bool PopScope()
    {
        if (_scopes.Count == 1) return false;
        int first = _scopes.Pop();
        for (int i = _declarations.Count - 1; i >= first; i--)
        {
            Declaration declaration = _declarations[i];
            if (declaration.Previous < 0) _active.Remove(declaration.Prefix);
            else _active[declaration.Prefix] = declaration.Previous;
        }
        _declarations.RemoveRange(first, _declarations.Count - first);
        return true;
    }

    internal void AddNamespace(string prefix, string uri)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(uri);
        prefix = _atoms.Add(prefix);
        uri = _atoms.Add(uri);
        // Parser validation remains at the existing call site, before atomization.
        if (string.Equals(prefix, "xml", StringComparison.Ordinal) && !string.Equals(uri, XmlUri, StringComparison.Ordinal) || string.Equals(prefix, "xmlns", StringComparison.Ordinal))
            ThrowHelper.ThrowArgumentException("Invalid reserved namespace prefix.", nameof(prefix));
        int previous = _active.TryGetValue(prefix, out int index) ? index : -1;
        if (previous >= _scopes.Peek())
            _declarations[previous] = _declarations[previous] with { Uri = uri };
        else
            Append(prefix, uri, previous);
    }

    private void Append(string prefix, string uri, int previous)
    {
        if (_declarations.Count >= ImplicitDeclarationCount &&
            _declarations.Count - ImplicitDeclarationCount >= DefaultMaxActiveBindings)
        {
            throw new ParserFailure(ParserErrorCode.NamespaceDeclarationLimit, "XML namespace declaration quota exceeded.", default);
        }
        _active[prefix] = _declarations.Count;
        _declarations.Add(new(prefix, uri, previous));
    }

    internal string? LookupNamespace(string prefix) =>
        _active.TryGetValue(prefix, out int index) ? _declarations[index].Uri : null;

    internal string? LookupNamespace(ReadOnlySpan<char> prefix) =>
        _active.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(prefix, out int index) ? _declarations[index].Uri : null;

    internal string? LookupPrefix(string uri)
    {
        for (int i = _declarations.Count - 1; i >= 0; i--)
        {
            Declaration declaration = _declarations[i];
            if (string.Equals(declaration.Uri, uri, StringComparison.Ordinal) && _active[declaration.Prefix] == i)
                return declaration.Prefix;
        }
        return null;
    }

    internal IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope)
    {
        // Invalid native enum values start at declaration zero (including xmlns),
        // rather than throwing. ExcludeXml excludes only the implicit xml record.
        int first = scope switch
        {
            CoreXmlNamespaceScope.All => 2,
            CoreXmlNamespaceScope.ExcludeXml => 3,
            CoreXmlNamespaceScope.Local => _scopes.Peek(),
            _ => 0
        };
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = first; i < _declarations.Count; i++)
        {
            Declaration declaration = _declarations[i];
            if (declaration.Prefix.Length == 0 && declaration.Uri.Length == 0 && scope != CoreXmlNamespaceScope.Local)
                result.Remove(declaration.Prefix);
            else
                result[declaration.Prefix] = declaration.Uri;
        }
        return result;
    }
}
