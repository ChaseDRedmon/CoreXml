using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Xml.Internal;

namespace System.Text.Xml.Internal.Writer;

internal sealed partial class CoreUtf8XmlWriter
{
    private void Name(string? prefix, string localName, string? ns, bool attribute)
    {
        if (_namespaceAware)
        {
            NamespaceName(prefix ?? string.Empty, localName, ns ?? string.Empty, attribute);
            return;
        }
        if (!string.IsNullOrEmpty(prefix) || !string.IsNullOrEmpty(ns))
            ThrowHelper.ThrowNotSupportedException("Namespaces are not supported.");
        ArgumentNullException.ThrowIfNull(localName);
        if (localName.Length == 0 || localName.Length > _maxNameLength || localName.Contains(':', StringComparison.Ordinal))
            ThrowHelper.ThrowArgumentException("A bounded, unqualified NCName is required.", nameof(localName));
        if (attribute && string.Equals(localName, "xmlns", StringComparison.Ordinal)) ThrowHelper.ThrowNotSupportedException("Namespace declarations are not supported.");
        // Attribute events are buffered, so validate the name before accepting value fragments.
        if (attribute)
            for (int i = 0; i < localName.Length; i++)
            {
                bool first = i == 0;
                int scalar = char.ConvertToUtf32(localName, i);
                if (!(first ? XmlNameCharacters.IsStart(scalar, _fourthEdition) : XmlNameCharacters.IsCharacter(scalar, _fourthEdition)))
                    ThrowHelper.ThrowArgumentException("Invalid XML attribute name.", nameof(localName));
                if (scalar > char.MaxValue) i++;
            }
    }

    private static string QName(string? prefix, string localName) =>
        string.IsNullOrEmpty(prefix) ? localName : prefix + ":" + localName;

    private static long QNameLength(string? prefix, string localName) =>
        (long)localName.Length + (string.IsNullOrEmpty(prefix) ? 0L : (long)prefix.Length + 1);

    private void CheckUri(string uri)
    {
        if (uri.Length > _maxNamespaceUriLength)
            ThrowHelper.ThrowArgumentException("Namespace URI exceeds the document bound.", nameof(uri));
    }

    private bool SameUri(string inherited, string supplied)
    {
        if (ReferenceEquals(inherited, supplied)) return true;
        ChargeUriWork(supplied.Length);
        return string.Equals(inherited, supplied, StringComparison.Ordinal);
    }

    private void ChargeUriWork(long count)
    {
        // Shared cumulative UTF-16 work policy, independent of emitted-byte accounting.
        if (count > _maxNamespaceWork - _uriWorkCharacters)
            ThrowHelper.ThrowInvalidOperationException("Namespace work quota exceeded.");
        _uriWorkCharacters += count;
    }

    private void NamespaceName(string prefix, string localName, string uri, bool attribute)
    {
        CheckUri(uri); // Before URI equality, scope scans or staging.
        NcName(localName);
        if (prefix.Length != 0) NcName(prefix);
        if (QNameLength(prefix, localName) > _maxNameLength)
            ThrowHelper.ThrowArgumentException("QName exceeds the name quota.", nameof(localName));
        bool inferPrefix = _autoAttributePrefixes && attribute && prefix.Length == 0;
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal) || (attribute && prefix.Length == 0 && string.Equals(localName, "xmlns", StringComparison.Ordinal)) ||
string.Equals(uri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
            (string.Equals(prefix, "xml", StringComparison.Ordinal) ? !string.Equals(uri, XmlNamespace, StringComparison.Ordinal) : string.Equals(uri, XmlNamespace, StringComparison.Ordinal) && !inferPrefix) ||
            (prefix.Length != 0 && uri.Length == 0) ||
            (attribute && prefix.Length == 0 && uri.Length != 0 && !inferPrefix))
            ThrowHelper.ThrowArgumentException("Invalid namespace binding or explicit namespace declaration.", nameof(uri));
    }

    private void NcName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        NcName(name.AsSpan());
    }

    private void NcName(ReadOnlySpan<char> name)
    {
        if (name.Length == 0 || name.Length > _maxNameLength)
            ThrowHelper.ThrowArgumentException("A bounded NCName is required.", nameof(name));
        if (!XmlNameCharacters.IsNCName(name, _fourthEdition))
            ThrowHelper.ThrowArgumentException("Invalid NCName.", nameof(name));
    }

    private void MaterializeNamespaces(int existingDepth)
    {
        if (_namespacesActive) return;
        _namespacesActive = true;
        _scopeFrames ??= new List<ScopeFrame>();
        _scopeEntries ??= new List<(string Prefix, string Uri)>();
        if (_settings is not null)
        {
            _namespaceHistory ??= new List<(string Prefix, string Uri)>();
            _namespaceScopeStarts ??= new List<int>();
        }
        for (int i = 0; i < existingDepth; i++)
        {
            _scopeFrames.Add(new ScopeFrame { Start = _scopeEntries.Count });
            _scopeEntries.Add((string.Empty, string.Empty));
            if (_settings is not null)
            {
                _namespaceScopeStarts!.Add(_namespaceHistory!.Count);
                _namespaceHistory.Add((string.Empty, string.Empty));
            }
        }
    }

    internal bool HasCurrentElementPrefixBinding(string prefix, out string? uri)
    {
        if (_namespacesActive && _scopeFrames is { Count: > 0 })
            return TryGetScopeBinding(_scopeFrames.Count - 1, prefix, out uri);
        uri = null;
        return false;
    }

    internal bool HasCurrentElementPrefixConflict(string prefix, string uri) =>
        HasCurrentElementPrefixBinding(prefix, out string? used) && !SameUri(used!, uri);

    private bool TryGetScopeBinding(int frameIndex, string prefix, out string? uri)
    {
        var frame = _scopeFrames![frameIndex];
        if (frame.WideMap is not null)
            return frame.WideMap.TryGetValue(prefix, out uri);
        int end = frameIndex + 1 < _scopeFrames.Count ? _scopeFrames[frameIndex + 1].Start : _scopeEntries!.Count;
        var entries = _scopeEntries!;
        for (int j = frame.Start; j < end; j++)
        {
            if (string.Equals(entries[j].Prefix, prefix, StringComparison.Ordinal))
            {
                uri = entries[j].Uri;
                return true;
            }
        }
        uri = null;
        return false;
    }

    private void AddCurrentScopeBinding(string prefix, string uri)
    {
        int lastIdx = _scopeFrames!.Count - 1;
        var frame = _scopeFrames[lastIdx];
        var entries = _scopeEntries!;
        entries.Add((prefix, uri));
        if (frame.WideMap is not null)
        {
            frame.WideMap.Add(prefix, uri);
        }
        else if (entries.Count - frame.Start > WideScopeThreshold)
        {
            var map = new Dictionary<string, string>(entries.Count - frame.Start, StringComparer.Ordinal);
            for (int j = frame.Start; j < entries.Count; j++)
                map[entries[j].Prefix] = entries[j].Uri;
            frame.WideMap = map;
            _scopeFrames[lastIdx] = frame;
        }
    }

    private void SetCurrentScopeBinding(string prefix, string uri)
    {
        int lastIdx = _scopeFrames!.Count - 1;
        var frame = _scopeFrames[lastIdx];
        var entries = _scopeEntries!;
        if (frame.WideMap is not null)
        {
            ref string? slot = ref CollectionsMarshal.GetValueRefOrAddDefault(frame.WideMap, prefix, out bool exists);
            slot = uri;
            if (exists)
            {
                for (int j = frame.Start; j < entries.Count; j++)
                {
                    if (string.Equals(entries[j].Prefix, prefix, StringComparison.Ordinal))
                    {
                        entries[j] = (prefix, uri);
                        return;
                    }
                }
                return;
            }
            entries.Add((prefix, uri));
            return;
        }
        for (int j = frame.Start; j < entries.Count; j++)
        {
            if (string.Equals(entries[j].Prefix, prefix, StringComparison.Ordinal))
            {
                entries[j] = (prefix, uri);
                return;
            }
        }
        AddCurrentScopeBinding(prefix, uri);
    }

    private void MaterializeContexts(int existingDepth)
    {
        if (_contextsActive) return;
        _contextsActive = true;
        _contexts ??= new List<(string Lang, CoreXmlSpace Space)>();
        for (int i = 0; i < existingDepth; i++)
            _contexts.Add((string.Empty, CoreXmlSpace.None));
    }

    private void Bind(string prefix, string uri)
    {
        MaterializeNamespaces(_depth);
        int currentIdx = _scopeFrames!.Count - 1;
        if (_asyncStage) ChargeUriWork(checked(prefix.Length + 1));
        if (TryGetScopeBinding(currentIdx, prefix, out string? used))
        {
            if (!SameUri(used!, uri)) ThrowHelper.ThrowArgumentException("Conflicting prefix use on one start tag.", nameof(prefix));
            return;
        }
        string? inherited = string.Equals(prefix, "xml", StringComparison.Ordinal) ? XmlNamespace : prefix.Length == 0 ? string.Empty : null;
        for (int i = currentIdx - 1; i >= 0; i--)
        {
            if (_asyncStage) ChargeUriWork(checked(prefix.Length + 1));
            if (TryGetScopeBinding(i, prefix, out string? binding)) { inherited = binding; break; }
        }
        AddCurrentScopeBinding(prefix, uri); // Record inherited uses too: they cannot be rebound on this tag.
        if (_settings is not null) _namespaceHistory!.Add((prefix, uri));
        if (inherited is not null && SameUri(inherited, uri)) return;
        long declarationNameLength = prefix.Length == 0 ? 5L : 6L + prefix.Length;
        if (_asyncStage && declarationNameLength > _maxNameLength)
            ThrowHelper.ThrowArgumentException("Namespace declaration name exceeds the name quota.", nameof(prefix));
        Reserve((long)uri.Length + (_asyncStage ? declarationNameLength : 0L));
        if (_asyncStage) ChargeUriWork(uri.Length); // Core's retained declaration hashes this URI too.
        string name = prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix;
        if (_settings is not null) _writer.AutomaticNamespaceDeclaration(name, uri);
        else
            _writer.Attribute(name, uri);
        if (_explicitNamespaceDeclarations) (_generatedDeclarations ??= new HashSet<string>(StringComparer.Ordinal)).Add(prefix);
    }

    private bool DeclarationName(string? prefix, string localName, string? ns)
    {
        if (!_explicitNamespaceDeclarations) return false;
        bool defaultName = string.IsNullOrEmpty(prefix) && string.Equals(localName, "xmlns", StringComparison.Ordinal);
        bool named = string.Equals(prefix, "xmlns", StringComparison.Ordinal);
        if (!defaultName && !named && !string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal)) return false;
        if ((!defaultName && !named) || (!string.IsNullOrEmpty(ns) && !string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal)))
            ThrowHelper.ThrowArgumentException("Invalid namespace declaration name or namespace URI.", nameof(ns));
        NcName(localName);
        if (QNameLength(prefix, localName) > _maxNameLength)
            ThrowHelper.ThrowArgumentException("QName exceeds the name quota.", nameof(localName));
        _declarationPrefix = defaultName ? string.Empty : localName;
        return true;
    }

    private void EndDeclaration(string uri)
    {
        string prefix = _declarationPrefix!;
        CheckUri(uri);
        ChargeUriWork(uri.Length);
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal) || string.Equals(uri, XmlnsNamespace, StringComparison.Ordinal) ||
            (string.Equals(prefix, "xml", StringComparison.Ordinal) ? !string.Equals(uri, XmlNamespace, StringComparison.Ordinal) : string.Equals(uri, XmlNamespace, StringComparison.Ordinal)) ||
            (!_xml11 && prefix.Length != 0 && uri.Length == 0))
        {
            ThrowHelper.ThrowArgumentException("Illegal reserved namespace binding.");
        }
        MaterializeNamespaces(_depth);
        int currentIdx = _scopeFrames!.Count - 1;
        if (_asyncStage) ChargeUriWork(checked(prefix.Length + 1));
        bool exists = TryGetScopeBinding(currentIdx, prefix, out string? used);
        if (exists && !SameUri(used!, uri))
        {
            ThrowHelper.ThrowArgumentException("Conflicting prefix use on one start tag.");
        }
        // An automatic declaration is already pending in Core. An inherited use is not:
        // explicit redundant declarations must still be preserved on this tag.
        if (_generatedDeclarations is null || !_generatedDeclarations.Contains(prefix)) _writer.Attribute(_attribute!, uri);
        else if (_settings is not null) _writer.MakeNamespaceDeclarationExplicit(_attribute!);
        if (_settings is not null && !exists) _namespaceHistory!.Add((prefix, uri));
        SetCurrentScopeBinding(prefix, uri);
    }

    private string? LookupNamespaceCore(string prefix)
    {
        if (prefix.Length != 0) NcName(prefix);
        if (!_namespacesActive)
        {
            if (prefix.Length == 0)
            {
                if (_depth > 0) ChargeUriWork(1);
                return string.Empty;
            }
            if (_depth > 0) ChargeUriWork((long)_depth * (1L + prefix.Length));
            return string.Equals(prefix, "xml", StringComparison.Ordinal) ? XmlNamespace : string.Equals(prefix, "xmlns", StringComparison.Ordinal) ? XmlnsNamespace : null;
        }
        for (int i = _scopeFrames!.Count - 1; i >= 0; i--)
        {
            ChargeUriWork(1);
            ChargeUriWork(prefix.Length);
            if (TryGetScopeBinding(i, prefix, out string? uri))
                return _xml11 && prefix.Length != 0 && uri!.Length == 0 ? null : uri;
        }
        return string.Equals(prefix, "xml", StringComparison.Ordinal) ? XmlNamespace : string.Equals(prefix, "xmlns", StringComparison.Ordinal) ? XmlnsNamespace : prefix.Length == 0 ? string.Empty : null;
    }

    internal bool TryLookupActiveNamespace(string prefix, out string? uri)
    {
        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
        {
            uri = XmlNamespace;
            return true;
        }
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal))
        {
            uri = XmlnsNamespace;
            return true;
        }
        if (_namespacesActive && _scopeFrames is not null)
        {
            for (int i = _scopeFrames.Count - 1; i >= 0; i--)
            {
                if (TryGetScopeBinding(i, prefix, out uri))
                {
                    if (_xml11 && prefix.Length != 0 && uri!.Length == 0)
                    {
                        uri = null;
                        return false;
                    }
                    return true;
                }
            }
        }
        if (prefix.Length == 0)
        {
            uri = string.Empty;
            return true;
        }
        uri = null;
        return false;
    }

    private string GenerateNativePrefix()
    {
        MaterializeNamespaces(_depth);
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in _namespaceHistory!)
        {
            ChargeUriWork(binding.Prefix.Length);
            ChargeUriWork(1);
            active.Add(binding.Prefix);
        }
        // Native _nsTop includes the three special/default slots (indices 0..2).
        string stem = "p" + _namespaceHistory.Count.ToString(CultureInfo.InvariantCulture);
        string prefix = stem;
        int suffix = 0;
        while (true)
        {
            ChargeUriWork(1);
            if (!active.Contains(prefix)) return prefix;
            prefix = stem + suffix.ToString(CultureInfo.InvariantCulture);
            suffix = checked(suffix + 1);
        }
    }

    private string AttributePrefix(string uri)
    {
        if (_settings is not null)
        {
            string? prefix = LookupPrefixCore(uri, chargeVisits: true);
            return string.IsNullOrEmpty(prefix) ? GenerateNativePrefix() : prefix;
        }
        if (string.Equals(uri, XmlNamespace, StringComparison.Ordinal)) return "xml";
        MaterializeNamespaces(_depth);
        var active = new HashSet<string>(StringComparer.Ordinal) { "xml" };
        // Charge every scope/mapping visit, even identical-reference URI matches and
        // shadowed bindings. The shared document work bound also limits failed probes.
        for (int i = _scopeFrames!.Count - 1; i >= 0; i--)
        {
            ChargeUriWork(1);
            int start = _scopeFrames[i].Start;
            int end = i + 1 < _scopeFrames.Count ? _scopeFrames[i + 1].Start : _scopeEntries!.Count;
            for (int j = start; j < end; j++)
            {
                var binding = _scopeEntries![j];
                ChargeUriWork(binding.Prefix.Length);
                ChargeUriWork(1);
                if (active.Add(binding.Prefix) && binding.Prefix.Length != 0 && (!_xml11 || binding.Uri.Length != 0) && SameUri(binding.Uri, uri))
                    return binding.Prefix;
            }
        }
        // Build active names once, rather than rescan all scopes for each collision.
        while (true)
        {
            ChargeUriWork(1);
            _generatedPrefixNumber = checked(_generatedPrefixNumber + 1);
            string prefix = "p" + _generatedPrefixNumber.ToString(CultureInfo.InvariantCulture);
            if (!active.Contains(prefix)) return prefix;
        }
    }

    public override string? LookupPrefix(string ns) =>
        Run(ns, static (writer, value) => writer.LookupPrefixCore(value, chargeVisits: false), allowBase64: true);
    private string? LookupPrefixCore(string ns, bool chargeVisits)
    {
        if (!_namespaceAware) ThrowHelper.ThrowNotSupportedException("Namespace lookup is not supported.");
        ArgumentNullException.ThrowIfNull(ns);
        CheckUri(ns);
        chargeVisits |= _asyncStage; // Async queries must not bypass cumulative scan accounting.
        if (!_namespacesActive)
        {
            if (_settings is not null)
            {
                if (ns.Length == 0)
                {
                    if (chargeVisits && _depth > 0) ChargeUriWork(1);
                    return string.Empty;
                }
                if (_depth > 0) ChargeUriWork((long)_depth * ((chargeVisits ? 1L : 0L) + ns.Length));
                return string.Equals(ns, XmlNamespace, StringComparison.Ordinal) ? "xml" : string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal) ? "xmlns" : null;
            }
            if (string.Equals(ns, XmlNamespace, StringComparison.Ordinal)) return "xml";
            if (ns.Length == 0)
            {
                if (chargeVisits && _depth > 0) ChargeUriWork(2);
                return string.Empty;
            }
            if (_depth > 0) ChargeUriWork((chargeVisits ? 2L * _depth : 0L) + ns.Length);
            return null;
        }
        if (_settings is not null)
        {
            // An empty history or newest-binding match cannot have a shadowed alias.
            // Track empty prefix and first non-empty prefix inline; allocate HashSet only on a 2nd distinct non-empty prefix.
            bool sawEmptyPrefix = false;
            string? firstNonEmptyPrefix = null;
            HashSet<string>? shadowed = null;
            for (int i = _namespaceHistory!.Count - 1; i >= 0; i--)
            {
                var binding = _namespaceHistory[i];
                if (chargeVisits) { ChargeUriWork(binding.Prefix.Length); ChargeUriWork(1); }
                bool visible;
                if (binding.Prefix.Length == 0)
                {
                    visible = !sawEmptyPrefix;
                    sawEmptyPrefix = true;
                }
                else if (shadowed is not null)
                {
                    visible = shadowed.Add(binding.Prefix);
                }
                else if (firstNonEmptyPrefix is null)
                {
                    visible = true;
                    firstNonEmptyPrefix = binding.Prefix;
                }
                else if (string.Equals(firstNonEmptyPrefix, binding.Prefix, StringComparison.Ordinal))
                {
                    visible = false;
                }
                else
                {
                    shadowed = new HashSet<string>(StringComparer.Ordinal) { firstNonEmptyPrefix, binding.Prefix };
                    visible = true;
                }
                // Native stops at the newest URI match, even if that alias is shadowed.
                if ((!_xml11 || binding.Prefix.Length == 0 || binding.Uri.Length != 0) && SameUri(binding.Uri, ns)) return visible ? binding.Prefix : null;
            }
            if (string.Equals(ns, XmlNamespace, StringComparison.Ordinal))
                return (shadowed is not null ? shadowed.Contains("xml") : string.Equals(firstNonEmptyPrefix, "xml", StringComparison.Ordinal)) ? null : "xml";
            if (string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal))
                return (shadowed is not null ? shadowed.Contains("xmlns") : string.Equals(firstNonEmptyPrefix, "xmlns", StringComparison.Ordinal)) ? null : "xmlns";
            return ns.Length == 0 && !sawEmptyPrefix ? string.Empty : null;
        }
        if (string.Equals(ns, XmlNamespace, StringComparison.Ordinal)) return "xml";
        var seen = new HashSet<string>(StringComparer.Ordinal) { "xml" };
        // Only QName emission charges visits; preserve the existing LookupPrefix work policy.
        for (int i = _scopeFrames!.Count - 1; i >= 0; i--)
        {
            if (chargeVisits) ChargeUriWork(1);
            int start = _scopeFrames[i].Start;
            int end = i + 1 < _scopeFrames.Count ? _scopeFrames[i + 1].Start : _scopeEntries!.Count;
            for (int j = start; j < end; j++)
            {
                var binding = _scopeEntries![j];
                if (chargeVisits) { ChargeUriWork(binding.Prefix.Length); ChargeUriWork(1); }
                if (seen.Add(binding.Prefix) && (!_xml11 || binding.Prefix.Length == 0 || binding.Uri.Length != 0) && SameUri(binding.Uri, ns)) return binding.Prefix;
            }
        }
        return !seen.Contains(string.Empty) && ns.Length == 0 ? string.Empty : null;
    }
}
