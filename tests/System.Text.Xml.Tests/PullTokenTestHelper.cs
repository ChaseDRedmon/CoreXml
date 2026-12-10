using System.Text.Xml;

namespace SystemTextXml.Tests;

internal enum PullTokenKind
{
    StartElement,
    Attribute,
    NamespaceDeclaration,
    Text,
    EndElement,
    XmlDeclaration,
    Comment,
    ProcessingInstruction,
    CData
}

internal readonly record struct PullToken(PullTokenKind Kind, string Name, string Value, string NamespaceUri = "");

/// <summary>
/// Test projection helper that drives the zero-allocation pull <see cref="Utf8XmlReader"/>
/// (optionally across arbitrary 2-chunk splits with namespace projection) for writer/corpus tests.
/// </summary>
internal static class PullTokenTestHelper
{
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private const string XmlNs = "http://www.w3.org/XML/1998/namespace";

    internal static PullToken[] ReadAll(ReadOnlySpan<byte> bytes, Xml10Edition edition = Xml10Edition.Fifth, bool resolveNamespaces = true, int maxDepth = 64, int maxNameLength = 4096)
    {
        var opts = new Utf8XmlReaderOptions { Edition = edition, MaxDepth = maxDepth, MaxNameLength = maxNameLength };
        var reader = new Utf8XmlReader(bytes, isFinalBlock: true, new Utf8XmlReaderState(opts));
        var tokens = new List<PullToken>();
        var projector = new Projector(resolveNamespaces);
        while (reader.Read()) projector.OnToken(ref reader, tokens);
        projector.FlushPendingStart(tokens);
        return tokens.ToArray();
    }

    internal static PullToken[] ReadSplit(byte[] bytes, int split, Xml10Edition edition = Xml10Edition.Fifth, bool resolveNamespaces = true, int maxDepth = 64, int maxNameLength = 4096)
    {
        var opts = new Utf8XmlReaderOptions { Edition = edition, MaxDepth = maxDepth, MaxNameLength = maxNameLength };
        var state = new Utf8XmlReaderState(opts);
        var tokens = new List<PullToken>();
        var projector = new Projector(resolveNamespaces);

        var r1 = new Utf8XmlReader(bytes.AsSpan(0, split), isFinalBlock: false, state);
        while (r1.Read()) projector.OnToken(ref r1, tokens);
        int consumed1 = (int)r1.BytesConsumed;
        state = r1.CurrentState;

        var r2 = new Utf8XmlReader(bytes.AsSpan(consumed1), isFinalBlock: true, state);
        while (r2.Read()) projector.OnToken(ref r2, tokens);
        projector.FlushPendingStart(tokens);
        if (consumed1 + r2.BytesConsumed != bytes.Length)
            throw new InvalidOperationException($"Incomplete split consumption: {consumed1 + r2.BytesConsumed} != {bytes.Length}");
        return tokens.ToArray();
    }

    private sealed class Projector(bool resolveNamespaces)
    {
        private readonly List<(int Depth, string Prefix, string Uri)> _bindings = [];
        private readonly List<(string Name, string Prefix, string Value, bool IsNs)> _pendingAttrs = [];
        private string? _pendingElemName;
        private string? _pendingElemPrefix;
        private int _pendingDepth;

        internal void OnToken(ref Utf8XmlReader reader, List<PullToken> tokens)
        {
            switch (reader.TokenType)
            {
                case XmlTokenType.StartElement:
                    FlushPendingStart(tokens);
                    _pendingElemName = reader.GetName();
                    _pendingElemPrefix = reader.GetPrefix();
                    _pendingDepth = reader.CurrentDepth;
                    _pendingAttrs.Clear();
                    break;
                case XmlTokenType.Attribute:
                    string attrName = reader.GetName();
                    string attrPrefix = reader.GetPrefix();
                    string attrVal = reader.GetString();
                    bool isNs = resolveNamespaces &&
                        (string.Equals(attrName, "xmlns", StringComparison.Ordinal) ||
                         string.Equals(attrPrefix, "xmlns", StringComparison.Ordinal));
                    if (isNs)
                    {
                        string declPrefix = string.Equals(attrName, "xmlns", StringComparison.Ordinal) ? "" : reader.GetLocalName();
                        _bindings.Add((_pendingDepth, declPrefix, attrVal));
                    }
                    _pendingAttrs.Add((attrName, attrPrefix, attrVal, isNs));
                    break;
                case XmlTokenType.EndElement:
                    FlushPendingStart(tokens);
                    string endName = reader.GetName();
                    string endPrefix = reader.GetPrefix();
                    tokens.Add(new(PullTokenKind.EndElement, endName, "", resolveNamespaces ? Resolve(endPrefix, isAttr: false) : ""));
                    if (resolveNamespaces)
                    {
                        int poppedDepth = reader.CurrentDepth + 1;
                        while (_bindings.Count > 0 && _bindings[^1].Depth >= poppedDepth)
                            _bindings.RemoveAt(_bindings.Count - 1);
                    }
                    break;
                case XmlTokenType.Text:
                    FlushPendingStart(tokens);
                    string text = reader.GetString();
                    if (tokens.Count > 0 && tokens[^1].Kind == PullTokenKind.Text)
                        tokens[^1] = tokens[^1] with { Value = tokens[^1].Value + text };
                    else
                        tokens.Add(new(PullTokenKind.Text, "", text));
                    break;
                case XmlTokenType.CData:
                    FlushPendingStart(tokens);
                    tokens.Add(new(PullTokenKind.CData, "", reader.GetString()));
                    break;
                case XmlTokenType.Comment:
                    FlushPendingStart(tokens);
                    tokens.Add(new(PullTokenKind.Comment, "", reader.GetString()));
                    break;
                case XmlTokenType.ProcessingInstruction:
                    FlushPendingStart(tokens);
                    tokens.Add(new(PullTokenKind.ProcessingInstruction, reader.GetName(), reader.GetString()));
                    break;
                case XmlTokenType.XmlDeclaration:
                    FlushPendingStart(tokens);
                    tokens.Add(new(PullTokenKind.XmlDeclaration, "xml", reader.GetString()));
                    break;
            }
        }

        internal void FlushPendingStart(List<PullToken> tokens)
        {
            if (_pendingElemName is null) return;
            tokens.Add(new(PullTokenKind.StartElement, _pendingElemName, "", resolveNamespaces ? Resolve(_pendingElemPrefix!, isAttr: false) : ""));
            foreach (var attr in _pendingAttrs)
            {
                tokens.Add(attr.IsNs
                    ? new(PullTokenKind.NamespaceDeclaration, attr.Name, attr.Value, Xmlns)
                    : new(PullTokenKind.Attribute, attr.Name, attr.Value, resolveNamespaces ? Resolve(attr.Prefix, isAttr: true) : ""));
            }
            _pendingElemName = null;
            _pendingElemPrefix = null;
            _pendingAttrs.Clear();
        }

        private string Resolve(string prefix, bool isAttr)
        {
            if (isAttr && prefix.Length == 0) return "";
            if (string.Equals(prefix, "xml", StringComparison.Ordinal)) return XmlNs;
            for (int i = _bindings.Count - 1; i >= 0; i--)
                if (string.Equals(_bindings[i].Prefix, prefix, StringComparison.Ordinal))
                    return _bindings[i].Uri;
            return "";
        }
    }
}
