using System.Collections;
using System.Diagnostics.CodeAnalysis;
using CoreXml.Internal;
using System.Xml;

namespace CoreXml.Serialization;

/// <summary>
/// Stores validated XML namespace prefix-to-URI mappings for root-hoisted prefix declarations
/// and <see cref="XmlNamespaceDeclarationsAttribute"/> round-tripping.
/// </summary>
[SuppressMessage("Naming", "CA1710:Identifiers should have correct suffix", Justification = "Matches BCL System.Xml.Serialization.XmlSerializerNamespaces naming.")]
public sealed class XmlSerializerNamespaces : IReadOnlyCollection<KeyValuePair<string, string>>
{
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsNamespace = Utf8XmlNamespaceScope.XmlnsNamespace;

    private List<KeyValuePair<string, string>>? _entries;
    private readonly KeyValuePair<string, string>[]? _frozenEntries;
    private readonly bool _isReadOnly;

    /// <summary>Initializes an empty <see cref="XmlSerializerNamespaces"/> collection.</summary>
    public XmlSerializerNamespaces()
    {
    }

    /// <summary>Initializes a new <see cref="XmlSerializerNamespaces"/> collection with the specified prefix-to-URI pairs.</summary>
    public XmlSerializerNamespaces(IEnumerable<KeyValuePair<string, string>> namespaces)
    {
        ArgumentNullException.ThrowIfNull(namespaces);
        foreach (KeyValuePair<string, string> entry in namespaces)
        {
            Add(entry.Key, entry.Value);
        }
    }

    /// <summary>Initializes a new <see cref="XmlSerializerNamespaces"/> collection from a <see cref="System.Xml.Serialization.XmlSerializerNamespaces"/> instance.</summary>
    public XmlSerializerNamespaces(System.Xml.Serialization.XmlSerializerNamespaces namespaces)
    {
        ArgumentNullException.ThrowIfNull(namespaces);
        XmlQualifiedName[] entries = namespaces.ToArray();
        for (int i = 0; i < entries.Length; i++)
        {
            Add(entries[i].Name, entries[i].Namespace);
        }
    }

    private XmlSerializerNamespaces(KeyValuePair<string, string>[] frozenEntries)
    {
        _frozenEntries = frozenEntries;
        _isReadOnly = true;
    }

    /// <summary>Gets the number of prefix-to-URI mappings.</summary>
    public int Count => _frozenEntries is not null ? _frozenEntries.Length : (_entries?.Count ?? 0);

    /// <summary>Gets a value indicating whether this collection is read-only.</summary>
    public bool IsReadOnly => _isReadOnly;

    /// <summary>Adds or updates a validated XML namespace prefix mapping.</summary>
    /// <param name="prefix">The XML namespace prefix (or <see cref="string.Empty"/> for the default namespace).</param>
    /// <param name="ns">The XML namespace URI (or <see cref="string.Empty"/> only when <paramref name="prefix"/> is empty).</param>
    public void Add(string prefix, string ns)
    {
        VerifyMutable();
        ValidateBinding(prefix, ns, Xml10Edition.Fifth);
        _entries ??= [with(4)];
        for (int i = 0; i < _entries.Count; i++)
        {
            if (string.Equals(_entries[i].Key, prefix, StringComparison.Ordinal))
            {
                _entries[i] = new KeyValuePair<string, string>(prefix, ns);
                return;
            }
        }
        _entries.Add(new KeyValuePair<string, string>(prefix, ns));
    }

    /// <summary>Removes the mapping for the specified <paramref name="prefix"/>.</summary>
    public bool Remove(string prefix)
    {
        VerifyMutable();
        ArgumentNullException.ThrowIfNull(prefix);
        if (_entries is null) return false;
        for (int i = 0; i < _entries.Count; i++)
        {
            if (string.Equals(_entries[i].Key, prefix, StringComparison.Ordinal))
            {
                _entries.RemoveAt(i);
                return true;
            }
        }
        return false;
    }

    /// <summary>Removes all namespace mappings.</summary>
    public void Clear()
    {
        VerifyMutable();
        _entries?.Clear();
    }

    /// <summary>Looks up the namespace URI associated with <paramref name="prefix"/>.</summary>
    public bool TryGetNamespace(string prefix, [NotNullWhen(true)] out string? ns)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ReadOnlySpan<KeyValuePair<string, string>> entries = AsSpan();
        for (int i = 0; i < entries.Length; i++)
        {
            if (string.Equals(entries[i].Key, prefix, StringComparison.Ordinal))
            {
                ns = entries[i].Value;
                return true;
            }
        }
        ns = null;
        return false;
    }

    /// <summary>Looks up the first configured prefix associated with <paramref name="ns"/>.</summary>
    public bool TryGetPrefix(string ns, [NotNullWhen(true)] out string? prefix)
    {
        ArgumentNullException.ThrowIfNull(ns);
        ReadOnlySpan<KeyValuePair<string, string>> entries = AsSpan();
        for (int i = 0; i < entries.Length; i++)
        {
            if (string.Equals(entries[i].Value, ns, StringComparison.Ordinal))
            {
                prefix = entries[i].Key;
                return true;
            }
        }
        prefix = null;
        return false;
    }

    internal bool TryGetNonEmptyPrefix(string ns, [NotNullWhen(true)] out string? prefix)
    {
        ReadOnlySpan<KeyValuePair<string, string>> entries = AsSpan();
        for (int i = 0; i < entries.Length; i++)
        {
            if (entries[i].Key.Length != 0 && string.Equals(entries[i].Value, ns, StringComparison.Ordinal))
            {
                prefix = entries[i].Key;
                return true;
            }
        }
        prefix = null;
        return false;
    }

    /// <summary>Returns an array of <see cref="XmlQualifiedName"/> pairs where <see cref="XmlQualifiedName.Name"/> is the prefix and <see cref="XmlQualifiedName.Namespace"/> is the URI.</summary>
    public XmlQualifiedName[] ToArray()
    {
        ReadOnlySpan<KeyValuePair<string, string>> entries = AsSpan();
        if (entries.Length == 0) return [];
        var result = new XmlQualifiedName[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            result[i] = new XmlQualifiedName(entries[i].Key, entries[i].Value);
        }
        return result;
    }

    /// <summary>Converts these mappings into a <see cref="System.Xml.Serialization.XmlSerializerNamespaces"/> instance.</summary>
    public System.Xml.Serialization.XmlSerializerNamespaces ToBclNamespaces()
    {
        var bcl = new System.Xml.Serialization.XmlSerializerNamespaces();
        ReadOnlySpan<KeyValuePair<string, string>> entries = AsSpan();
        for (int i = 0; i < entries.Length; i++)
        {
            bcl.Add(entries[i].Key, entries[i].Value);
        }
        return bcl;
    }

    /// <summary>Creates a mutable copy of these namespace mappings.</summary>
    public XmlSerializerNamespaces Clone()
    {
        var copy = new XmlSerializerNamespaces();
        ReadOnlySpan<KeyValuePair<string, string>> entries = AsSpan();
        if (entries.Length > 0)
        {
            copy._entries = [with(entries.Length)];
            for (int i = 0; i < entries.Length; i++)
            {
                copy._entries.Add(entries[i]);
            }
        }
        return copy;
    }

    internal XmlSerializerNamespaces FreezeClone()
    {
        if (_isReadOnly && _frozenEntries is not null) return this;
        ReadOnlySpan<KeyValuePair<string, string>> entries = AsSpan();
#pragma warning disable IDE0028 // Preserve explicit private freezing constructor call for readability
        if (entries.Length == 0) return new XmlSerializerNamespaces(Array.Empty<KeyValuePair<string, string>>());
        return new XmlSerializerNamespaces(entries.ToArray());
#pragma warning restore IDE0028
    }

    internal ReadOnlySpan<KeyValuePair<string, string>> AsSpan() =>
        _frozenEntries is not null
            ? _frozenEntries.AsSpan()
            : _entries is not null
                ? System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_entries)
                : ReadOnlySpan<KeyValuePair<string, string>>.Empty;

    internal void ValidateForEdition(Xml10Edition edition)
    {
        if (edition != Xml10Edition.Fourth) return;
        ReadOnlySpan<KeyValuePair<string, string>> entries = AsSpan();
        for (int i = 0; i < entries.Length; i++)
        {
            string prefix = entries[i].Key;
            if (prefix.Length != 0 && !XmlName.IsValidNCName(prefix, Xml10Edition.Fourth))
            {
                ThrowHelper.ThrowArgumentException($"'{prefix}' is not a valid XML 1.0 Fourth Edition namespace prefix.", nameof(prefix));
            }
        }
    }

    internal static void ValidateBinding(string prefix, string ns, Xml10Edition edition)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(ns);
        if (prefix.Length != 0)
        {
            if (string.Equals(prefix, "xml", StringComparison.Ordinal) ||
                string.Equals(prefix, "xmlns", StringComparison.Ordinal))
            {
                ThrowHelper.ThrowArgumentException($"Reserved XML namespace prefix '{prefix}' cannot be declared.", nameof(prefix));
            }
            if (!XmlName.IsValidNCName(prefix, edition))
            {
                ThrowHelper.ThrowArgumentException($"'{prefix}' is not a valid XML namespace prefix.", nameof(prefix));
            }
            if (ns.Length == 0)
            {
                ThrowHelper.ThrowArgumentException($"Prefix '{prefix}' cannot be bound to an empty namespace URI.", nameof(ns));
            }
        }
        if (string.Equals(ns, XmlNamespace, StringComparison.Ordinal) ||
            string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal))
        {
            ThrowHelper.ThrowArgumentException($"Reserved XML namespace URI '{ns}' cannot be explicitly bound.", nameof(ns));
        }
        ValidateXmlCharacters(ns, nameof(ns));
    }

    internal static void ValidateXmlCharacters(string value, string paramName)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    ThrowHelper.ThrowArgumentException("Namespace URI contains an unpaired surrogate character.", paramName);
                }
                int scalar = char.ConvertToUtf32(c, value[++i]);
                if (!Utf8XmlPrimitives.IsXmlChar(scalar))
                {
                    ThrowHelper.ThrowArgumentException("Namespace URI contains an invalid XML character.", paramName);
                }
            }
            else if (char.IsLowSurrogate(c) || !Utf8XmlPrimitives.IsXmlChar(c))
            {
                ThrowHelper.ThrowArgumentException("Namespace URI contains an invalid XML character.", paramName);
            }
        }
    }

    private void VerifyMutable()
    {
        if (_isReadOnly)
        {
            ThrowHelper.ThrowInvalidOperationException("XmlSerializerNamespaces is read-only.");
        }
    }

    /// <summary>Returns a value-type enumerator over the prefix-to-URI mappings.</summary>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<KeyValuePair<string, string>> IEnumerable<KeyValuePair<string, string>>.GetEnumerator()
    {
        if (_frozenEntries is not null)
        {
            for (int i = 0; i < _frozenEntries.Length; i++) yield return _frozenEntries[i];
            yield break;
        }
        if (_entries is not null)
        {
            for (int i = 0; i < _entries.Count; i++) yield return _entries[i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<KeyValuePair<string, string>>)this).GetEnumerator();

    /// <summary>Enumerates prefix-to-URI mappings without heap allocation.</summary>
    public struct Enumerator : IEnumerator<KeyValuePair<string, string>>
    {
        private readonly XmlSerializerNamespaces? _owner;
        private int _index;

        internal Enumerator(XmlSerializerNamespaces owner)
        {
            _owner = owner;
            _index = -1;
        }

        /// <inheritdoc />
        public readonly KeyValuePair<string, string> Current
        {
            get
            {
                if (_owner is null) return default;
                ReadOnlySpan<KeyValuePair<string, string>> span = _owner.AsSpan();
                return (uint)_index < (uint)span.Length ? span[_index] : default;
            }
        }

        readonly object IEnumerator.Current => Current;

        /// <inheritdoc />
        public bool MoveNext()
        {
            if (_owner is null) return false;
            int next = _index + 1;
            if (next < _owner.Count)
            {
                _index = next;
                return true;
            }
            return false;
        }

        /// <inheritdoc />
        public void Reset() => _index = -1;

        /// <inheritdoc />
        public readonly void Dispose() { }
    }
}
