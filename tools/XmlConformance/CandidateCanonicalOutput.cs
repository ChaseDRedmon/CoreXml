using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Token = XmlConformance.CanonicalToken;
using TokenKind = XmlConformance.CanonicalTokenKind;

namespace XmlConformance;

internal enum CanonicalTokenKind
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

internal readonly record struct CanonicalToken(CanonicalTokenKind Kind, string Name, string Value, string NamespaceUri = "");

/// <summary>Finite xmltest second canonical form, not W3C C14N.</summary>
internal static class CandidateCanonicalOutput
{
    // Keep the candidate's finite grammar, depth, attribute, token and character quotas.
    private const int MaxInputBytes = 64 * 1024 * 1024;

    public static byte[] Render(ReadOnlyMemory<byte> input, int maxOutputBytes, bool dtdAware = false,
        string? documentFileName = null, Uri? documentUri = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxOutputBytes);
        if (input.Length > MaxInputBytes) throw new CanonicalResourceLimitException("Canonical input byte limit.");

        using var output = new MemoryStream();
        var attributes = new List<Token>();
        string? startName = null;
        long reservedPrologBytes = 0;

        void ReserveInstruction(Token instruction, bool reserve)
        {
            // <? + target + space + data + ?>, including the mandatory empty-data separator.
            long count = 5L + Encoding.UTF8.GetByteCount(instruction.Name)
                + Encoding.UTF8.GetByteCount(instruction.Value);
            if (reserve && count > maxOutputBytes - output.Length - reservedPrologBytes)
                throw new CanonicalResourceLimitException("Canonical output byte limit.");
            reservedPrologBytes += reserve ? count : -count;
        }

        // Never construct an escaped string, or grow the output buffer past its quota.
        void Write(ReadOnlySpan<char> value)
        {
            int count = Encoding.UTF8.GetByteCount(value);
            if (count > maxOutputBytes - output.Length - reservedPrologBytes)
                throw new CanonicalResourceLimitException("Canonical output byte limit.");
            int end = checked((int)output.Length + count);
            if (end > output.Capacity)
                output.Capacity = (int)Math.Min(maxOutputBytes,
                    Math.Max(end, Math.Max(256L, (long)output.Capacity * 2)));
            int offset = (int)output.Length;
            output.SetLength(end);
            Encoding.UTF8.GetBytes(value, output.GetBuffer().AsSpan(offset, count));
        }

        void Escaped(string value)
        {
            int start = 0;
            for (int i = 0; i < value.Length; i++)
            {
                string? replacement = value[i] switch
                {
                    '"' => "&quot;",
                    '&' => "&amp;",
                    '<' => "&lt;",
                    '>' => "&gt;",
                    '\t' => "&#9;",
                    '\n' => "&#10;",
                    '\r' => "&#13;",
                    _ => null
                };
                if (replacement == null) continue;
                Write(value.AsSpan(start, i - start));
                Write(replacement);
                start = i + 1;
            }
            Write(value.AsSpan(start));
        }

        void FinishStart()
        {
            if (startName == null) return;
            Write("<");
            Write(startName);
            // Namespace declarations participate as lexical attributes, not URI/local-name keys.
            attributes.Sort((a, b) => CompareNames(a.Name, b.Name));
            foreach (Token attribute in attributes)
            {
                Write(" ");
                Write(attribute.Name);
                Write("=\"");
                Escaped(attribute.Value);
                Write("\"");
            }
            Write(">");
            startName = null;
            attributes.Clear();
        }

        void Emit(Token token)
        {
            if (token.Kind is TokenKind.Attribute or TokenKind.NamespaceDeclaration)
            {
                if (startName == null) throw new InvalidDataException("Attribute without a start tag.");
                attributes.Add(token);
                return;
            }
            FinishStart();
            switch (token.Kind)
            {
                case TokenKind.StartElement:
                    startName = token.Name;
                    break;
                case TokenKind.EndElement:
                    Write("</");
                    Write(token.Name);
                    Write(">");
                    break;
                case TokenKind.Text:
                case TokenKind.CData:
                    Escaped(token.Value);
                    break;
                case TokenKind.ProcessingInstruction:
                    Write("<?");
                    Write(token.Name);
                    // xmltest requires this separator even when the PI data is empty.
                    Write(" ");
                    Write(token.Value);
                    Write("?>");
                    break;
                case TokenKind.Comment:
                case TokenKind.XmlDeclaration:
                    break;
                default:
                    throw new NotSupportedException("Unsupported canonical token.");
            }
        }

        if (dtdAware)
        {
            foreach (Token token in DecodedTokens(input, (name, model) =>
            {
                if (model.Notations.Count == 0) return;
                Write("<!DOCTYPE ");
                Write(name);
                Write(" [\n");
                var notations = model.Notations.Values.ToList();
                notations.Sort((a, b) => CompareNames(a.Name, b.Name));
                foreach (var notation in notations)
                {
                    Write("<!NOTATION ");
                    Write(notation.Name);
                    if (notation.NormalizedPublicId is { } publicId)
                    {
                        // The canonical grammar has no escape for a single quote in a literal.
                        if (publicId.Contains('\''))
                            throw new NotSupportedException("Canonical public identifier cannot contain a single quote.");
                        Write(" PUBLIC '");
                        Write(publicId);
                        Write("'");
                    }
                    if (notation.SystemId is { } systemId)
                    {
                        // Relative paths need no physical base when declared directly in the
                        // document. Exclude a self-reference: the empty URI could be shorter.
                        bool documentOrigin = notation.Origin.Location.EntityId == 0
                            && notation.Origin.Location.BaseUri.Length == 0
                            && !notation.Origin.IsFromParameterEntity;
                        bool relative = documentOrigin && !string.IsNullOrEmpty(documentFileName)
                            && !string.Equals(systemId, documentFileName, StringComparison.OrdinalIgnoreCase)
                            && IsShortestRelativePath(systemId);
                        if (!relative && documentOrigin
                            && TryRelativeFileIdentifier(systemId, documentUri, out string fileRelative))
                        {
                            systemId = fileRelative;
                            relative = true;
                        }
                        // Preserve the existing finite remote authority-root profile.
                        if (!relative && (!Uri.TryCreate(systemId, UriKind.Absolute, out var uri)
                            || (!string.Equals(uri.Scheme, "http", StringComparison.Ordinal) && !string.Equals(uri.Scheme, "https", StringComparison.Ordinal))
                            || uri.UserInfo.Length != 0 || !string.Equals(uri.AbsolutePath, "/"
, StringComparison.Ordinal) || uri.Query.Length != 0 || uri.Fragment.Length != 0
                            || !string.Equals(systemId, uri.AbsoluteUri
, StringComparison.Ordinal) || systemId.Any(c => c > 127 || c == '\'' || c == '%')))
                            throw new NotSupportedException("Canonical notation system identifier is outside the finite ASCII authority-root, direct document-relative or local file shortest-path profile.");
                        Write(notation.PublicId is null ? " SYSTEM '" : " '");
                        Write(systemId);
                        Write("'");
                    }
                    else if (notation.PublicId is null)
                        throw new NotSupportedException("Canonical notation requires a declared public or system identifier.");
                    Write(">\n");
                }
                Write("]>\n");
            }, ReserveInstruction)) Emit(token);
        }
        else
        {
            var reader = new Utf8XmlReader(input.Span, isFinalBlock: true, new Utf8XmlReaderState(
                new Utf8XmlReaderOptions { MaxDepth = 64, MaxAttributes = 256, SkipWhitespace = true }));
            while (reader.Read())
            {
                if (reader.TokenType == XmlTokenType.XmlDeclaration && !IsXml10ZeroVersion(reader.GetString()))
                    throw new NotSupportedException("Only XML 1.0 version declarations are supported in canonical profile.");
                Token token = reader.TokenType switch
                {
                    XmlTokenType.StartElement => new(TokenKind.StartElement, reader.GetName(), ""),
                    XmlTokenType.EndElement => new(TokenKind.EndElement, reader.GetName(), ""),
                    XmlTokenType.Attribute => new(
                        reader.NameEquals("xmlns"u8) || reader.PrefixEquals("xmlns"u8)
                            ? TokenKind.NamespaceDeclaration : TokenKind.Attribute,
                        reader.GetName(), reader.GetString()),
                    XmlTokenType.Text => new(TokenKind.Text, "", reader.GetString()),
                    XmlTokenType.CData => new(TokenKind.CData, "", reader.GetString()),
                    XmlTokenType.ProcessingInstruction => new(TokenKind.ProcessingInstruction, reader.GetName(), reader.GetString()),
                    XmlTokenType.Comment => new(TokenKind.Comment, "", reader.GetString()),
                    XmlTokenType.XmlDeclaration => new(TokenKind.XmlDeclaration, "xml", reader.GetString()),
                    _ => throw new NotSupportedException("Unsupported canonical token: " + reader.TokenType)
                };
                Emit(token);
            }
            if (reader.BytesConsumed != input.Length) throw new InvalidDataException("Incomplete candidate consumption.");
        }
        FinishStart();
        // Earlier events are provisional: only successful final EOF exposes any bytes.
        return output.ToArray();
    }

    // The decoded reader expands internal entities and supplies normalized/default attributes.
    // Reject incomplete information before reading Value, which can flatten unresolved segments.
    private static IEnumerable<Token> DecodedTokens(ReadOnlyMemory<byte> input,
        Action<string, DtdModel> emitDtd, Action<Token, bool> reserveInstruction)
    {
        // CanonXML2 puts DTD2 before CanonXML, including PIs preceding the source DTD.
        var prolog = new List<Token>();
        bool rootSeen = false;
        void CaptureInstruction(string target, string value)
        {
            var instruction = new Token(TokenKind.ProcessingInstruction, target, value);
            // Charge before retaining an event, including while Read() consumes the subset.
            reserveInstruction(instruction, true);
            prolog.Add(instruction);
        }
        using var source = new MemoryStream(input.ToArray(), writable: false);
        using var reader = new StandardXmlReader(source, historicalExperimentalSemantics: true, allowDtd: true,
            documentLimit: 16 * 1024 * 1024, entityLimit: 1024 * 1024,
            elementDepthLimit: 64, entityDepthLimit: 64, contentModelDepthLimit: 64);
        reader.InternalSubsetProcessingInstruction = CaptureInstruction;
        void RequireResolved()
        {
            if (reader.UnresolvedReference is { } reference)
                throw new NotSupportedException($"Unresolved entity '{reference.Name}' in {reference.Context} at {reference.Location}; canonical output requires complete replacement text.");
            if (reader.NodeType == CoreXmlNodeType.EntityReference)
                throw new NotSupportedException($"Unresolved entity '{reader.Name}'; canonical output requires complete replacement text.");
        }
        while (reader.Read())
        {
            RequireResolved();
            switch (reader.NodeType)
            {
                case CoreXmlNodeType.DocumentType:
                    if (reader.Dtd!.HasParameterEntityReferences)
                        throw new NotSupportedException("Parameter entity references may leave declarations/default attributes incomplete; canonical DTD profile unsupported.");
                    emitDtd(reader.Name, reader.Dtd);
                    break;
                case CoreXmlNodeType.Element:
                    if (!rootSeen)
                    {
                        rootSeen = true;
                        foreach (var pi in prolog)
                        {
                            reserveInstruction(pi, false);
                            yield return pi;
                        }
                        prolog.Clear();
                    }
                    string name = reader.Name;
                    bool empty = reader.IsEmptyElement;
                    yield return new Token(TokenKind.StartElement, name, "");
                    for (int i = 0; i < reader.AttributeCount; i++)
                    {
                        reader.MoveToAttribute(i);
                        string attributeName = reader.Name;
                        while (reader.ReadAttributeValue()) RequireResolved();
                        reader.MoveToAttribute(i);
                        yield return new Token(TokenKind.Attribute, attributeName, reader.Value);
                    }
                    reader.MoveToElement();
                    if (empty) yield return new Token(TokenKind.EndElement, name, "");
                    break;
                case CoreXmlNodeType.EndElement:
                    yield return new Token(TokenKind.EndElement, reader.Name, "");
                    break;
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.CDATA:
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.SignificantWhitespace:
                    if (reader.Depth > 0) yield return new Token(TokenKind.Text, "", reader.Value);
                    break;
                case CoreXmlNodeType.ProcessingInstruction:
                    if (rootSeen)
                        yield return new Token(TokenKind.ProcessingInstruction, reader.Name, reader.Value);
                    else CaptureInstruction(reader.Name, reader.Value);
                    break;
                case CoreXmlNodeType.XmlDeclaration:
                    if (!string.Equals(reader.GetAttribute("version"), "1.0", StringComparison.Ordinal))
                        throw new NotSupportedException("Decoded canonical output requires XML version 1.0.");
                    break;
                case CoreXmlNodeType.Comment:
                    break;
                default:
                    throw new NotSupportedException($"Unsupported decoded canonical node {reader.NodeType}.");
            }
        }
    }

    private static bool TryRelativeFileIdentifier(string value, Uri? documentUri, out string relative)
    {
        relative = "";
        // URI arithmetic only: never probe or reinterpret the notation target as an OS path.
        // Bound per-declaration work even when a long document base is repeated many times.
        const int pathLimit = 4096;
        if (value.Length > pathLimit || !value.StartsWith("file:/", StringComparison.Ordinal)
            || !IsShortestRelativePath(value[6..])
            || documentUri is null || documentUri.OriginalString.Length > pathLimit
            || !documentUri.IsAbsoluteUri || !documentUri.IsFile
            || documentUri.IsUnc || documentUri.Host.Length != 0
            || documentUri.Query.Length != 0 || documentUri.Fragment.Length != 0)
            return false;
        string basis = documentUri.AbsoluteUri;
        if (basis.Length > pathLimit || !basis.StartsWith("file:///", StringComparison.Ordinal)
            || !IsShortestRelativePath(basis[8..])) return false;

        string targetPath = value[5..];
        string documentPath = basis[7..];
        if (string.Equals(targetPath, documentPath
, StringComparison.Ordinal) || targetPath.StartsWith(documentPath + "/", StringComparison.Ordinal)) return false;
        string[] directories = documentPath[1..].Split('/');
        string[] target = targetPath[1..].Split('/');
        int directoryCount = directories.Length - 1;
        int common = 0;
        while (common < directoryCount && common < target.Length
            && string.Equals(directories[common], target[common], StringComparison.Ordinal)) common++;
        // A target naming a containing directory has no unambiguous file-path spelling.
        if (common == target.Length) return false;
        relative = string.Join("/", Enumerable.Repeat("..", directoryCount - common)
            .Concat(target.Skip(common)));
        // An absolute-path reference also inherits the base scheme and authority.
        if (targetPath.Length < relative.Length) relative = targetPath;
        // Verify the exact URI path, ordinally; file-URI/platform case rules are not an oracle.
        if (!Uri.TryCreate(documentUri, relative, out var resolved)
            || !string.Equals(resolved.AbsoluteUri, "file://" + targetPath, StringComparison.Ordinal))
        {
            relative = "";
            return false;
        }
        return true;
    }

    private static bool IsShortestRelativePath(string value)
    {
        // Unreserved ASCII only: no scheme, authority, escaping, query or fragment.
        // Nonempty segments without dot/parent segments need no URI normalization.
        foreach (string segment in value.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..") return false;
            foreach (char c in segment)
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'
                    or '-' or '.' or '_' or '~')) return false;
        }
        return true;
    }

    private static bool IsXml10ZeroVersion(string decl)
    {
        ReadOnlySpan<char> span = decl.AsSpan().TrimStart(" \t\r\n");
        if (!span.StartsWith("version", StringComparison.Ordinal)) return false;
        span = span[7..].TrimStart(" \t\r\n");
        if (span.IsEmpty || span[0] != '=') return false;
        span = span[1..].TrimStart(" \t\r\n");
        if (span.Length < 5 || (span[0] != '\'' && span[0] != '"')) return false;
        char q = span[0];
        return span[1..4].SequenceEqual("1.0") && span[4] == q;
    }

    private static int CompareNames(string left, string right)
    {
        var a = left.EnumerateRunes();
        var b = right.EnumerateRunes();
        while (a.MoveNext())
        {
            if (!b.MoveNext()) return 1;
            int order = a.Current.Value.CompareTo(b.Current.Value);
            if (order != 0) return order;
        }
        return b.MoveNext() ? -1 : 0;
    }
}
