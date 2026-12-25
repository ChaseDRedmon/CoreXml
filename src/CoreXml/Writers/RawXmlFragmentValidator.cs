using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using CoreXml.Internal;
using CoreXml.Internal.Reader;
using System.Text;

namespace CoreXml;

// Private raw-only policy. Structured writes do not consume these limits.
internal sealed class RawXmlFragmentValidator : IDisposable
{
    internal const int MaxContentLength = 1024 * 1024;
    internal const int MaxContextLength = 1024 * 1024;
    internal const int MaxBindings = 4096;
    private int _remainingWork = 16 * 1024 * 1024;
    private Utf8XmlNamespaceResolver? _cachedUtf8Resolver;
    private Utf8XmlStartTag? _cachedStartTag;
    private long _cachedScopeVersion = -1;
    private bool _cachedXml11;

    public void Dispose() => InvalidateCachedResolver();

    private void InvalidateCachedResolver()
    {
        _cachedStartTag?.Dispose();
        _cachedStartTag = null;
        _cachedUtf8Resolver?.Dispose();
        _cachedUtf8Resolver = null;
        _cachedScopeVersion = -1;
        _cachedXml11 = false;
    }

    internal void Charge(long units)
    {
        if (units < 0 || units > _remainingWork)
            ThrowHelper.ThrowXmlProcessingException("Raw XML validation work quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
        _remainingWork -= (int)units;
    }

    internal void InspectScope(Utf8XmlNamespaceScope scope)
    {
        CheckBindingCount(scope);
        foreach (var binding in scope.RawBindings())
            Charge(1L + binding.Key.Length + binding.Value.Length);
    }

    private static void CheckBindingCount(Utf8XmlNamespaceScope scope)
    {
        if (scope.RawBindingCount > MaxBindings)
            ThrowHelper.ThrowXmlProcessingException("Raw XML namespace binding quota exceeded.", XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
    }

    internal void Validate(string content, Utf8XmlNamespaceScope scope, int bracketSuffix,
        int depthLimit, int maxNameLength, int maxAttributes, bool fourthEdition, bool xml11 = false)
    {
        if (xml11 && content.AsSpan().IndexOfAnyInRange('\u007F', '\u009F') >= 0)
            ThrowHelper.ThrowXmlProcessingException("Raw XML 1.1 fragment cannot contain literal C1 control characters (U+007F-U+009F).");

        CheckBindingCount(scope);
        const string Xml11Declaration = "<?xml version=\"1.1\"?>";
        // Measure before allocating the escaped context. Charge before scanning each URI.
        long contextLength = (xml11 ? Xml11Declaration.Length : 0) + "<r>".Length + "</r>".Length + bracketSuffix;
        string defaultNamespace = string.Empty;
        foreach (var binding in scope.RawBindings())
        {
            Charge(1L + binding.Key.Length + binding.Value.Length);
            if (binding.Key.Length == 0) defaultNamespace = binding.Value;
            contextLength += binding.Key.Length == 0 ? " xmlns=\"\"".Length
                : " xmlns:=\"\"".Length + (long)binding.Key.Length;
            // Every escape is ASCII, so its expansion is the same in UTF-16
            // code units and UTF-8 bytes. Never inspect an unbounded URI.
            contextLength += binding.Value.Length;
            if (contextLength > MaxContextLength) ContextLimit();
            contextLength += xml11 ? MeasureXml11AttributeExpansion(binding.Value) : XmlEscapeScan.AttributeExpansion(binding.Value);
            if (contextLength > MaxContextLength) ContextLimit();
        }
        // Charge the entire synthetic input before allocation, location inspection or parsing.
        int inputLength = checked((int)contextLength + content.Length);
        Charge(inputLength);
        string input = string.Create(inputLength, (scope, bracketSuffix, content, xml11), static (target, state) =>
        {
            if (state.xml11) Copy(ref target, Xml11Declaration);
            Copy(ref target, "<r");
            foreach (var binding in state.scope.RawBindings())
            {
                Copy(ref target, " xmlns");
                if (binding.Key.Length != 0)
                {
                    Copy(ref target, ":");
                    Copy(ref target, binding.Key);
                }
                Copy(ref target, "=\"");
                CopyAttribute(ref target, binding.Value, state.xml11);
                Copy(ref target, "\"");
            }
            Copy(ref target, ">");
            target[..state.bracketSuffix].Fill(']');
            target = target[state.bracketSuffix..];
            Copy(ref target, state.content);
            if (target.Length != "</r>".Length) InvalidFragment();
            "</r>".CopyTo(target);
        });

        var closingOrigin = ClosingOrigin(input.AsSpan(0, inputLength - "</r>".Length), xml11);
        using var source = new StringReader(input);
        using var reader = new StandardXmlReader(source, allowDtd: false,
            documentLimit: inputLength, entityLimit: inputLength, elementDepthLimit: depthLimit,
            xml11: xml11, fourthEdition: !xml11 && fourthEdition);
        if (xml11 && (!reader.Read() || reader.NodeType != CoreXmlNodeType.XmlDeclaration))
            InvalidFragment();
        var wrapperOrigin = xml11 ? new SourceLocation("", 1, 1 + Xml11Declaration.Length, 0) : new SourceLocation("", 1, 1, 0);
        if (!reader.Read() || !IsWrapper(reader, CoreXmlNodeType.Element, defaultNamespace) ||
            reader.IsEmptyElement || reader.ValidationLocation != wrapperOrigin)
            InvalidFragment();
        bool closed = false;
        while (reader.Read())
        {
            if (reader.Depth == 0)
            {
                if (closed || !IsWrapper(reader, CoreXmlNodeType.EndElement, defaultNamespace) ||
                    reader.ValidationLocation != closingOrigin)
                    InvalidFragment();
                closed = true;
                continue;
            }
            if (closed) InvalidFragment();
            if (reader.Name.Length > maxNameLength)
                ThrowHelper.ThrowXmlProcessingException("Raw XML fragment name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
            if (reader.NodeType == CoreXmlNodeType.Element && reader.AttributeCount > maxAttributes)
                ThrowHelper.ThrowAttributeQuotaExceeded();
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                for (int i = 0; i < reader.AttributeCount; i++)
                {
                    reader.MoveToAttribute(i);
                    if (reader.Name.Length > maxNameLength)
                        ThrowHelper.ThrowXmlProcessingException("Raw XML fragment attribute name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
                }
                reader.MoveToElement();
            }
        }
        if (!closed || reader.ReadState != CoreXmlReadState.EndOfFile) InvalidFragment();
    }

    private static bool IsWrapper(StandardXmlReader reader, CoreXmlNodeType type, string uri) =>
        reader.NodeType == type && reader.Depth == 0 && string.Equals(reader.Name, "r", StringComparison.Ordinal) &&
string.Equals(reader.LocalName, "r", StringComparison.Ordinal) && reader.Prefix.Length == 0 && string.Equals(reader.NamespaceURI, uri, StringComparison.Ordinal);

    private static void Copy(ref Span<char> target, scoped ReadOnlySpan<char> value)
    {
        value.CopyTo(target);
        target = target[value.Length..];
    }

    private static long MeasureXml11AttributeExpansion(ReadOnlySpan<char> value)
    {
        long extra = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (Utf8XmlWriter.CharacterEscape(c, attribute: true) is { } escape)
                extra += escape.Length - 1;
            else if (Utf8XmlWriter.NeedsXml11NumericEscape(c))
                extra += (c < 0x10 ? 5 : c < 0x100 ? 6 : 8) - 1;
        }
        return extra;
    }

    private static void CopyAttribute(ref Span<char> target, scoped ReadOnlySpan<char> value, bool xml11)
    {
        if (xml11)
        {
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (Utf8XmlWriter.CharacterEscape(c, attribute: true) is { } escape)
                {
                    Copy(ref target, escape);
                }
                else if (Utf8XmlWriter.NeedsXml11NumericEscape(c))
                {
                    Copy(ref target, "&#x");
                    _ = ((int)c).TryFormat(target, out int digits, "X", System.Globalization.CultureInfo.InvariantCulture);
                    target = target[digits..];
                    target[0] = ';';
                    target = target[1..];
                }
                else
                {
                    target[0] = c;
                    target = target[1..];
                }
            }
            return;
        }

        while (!value.IsEmpty)
        {
            if (Utf8XmlWriter.CharacterEscape(value[0], attribute: true) is { } escape)
            {
                Copy(ref target, escape);
                value = value[1..];
                continue;
            }
            int end = XmlEscapeScan.IndexOf(value[1..], attribute: true);
            end = end < 0 ? value.Length : end + 1;
            Copy(ref target, value[..end]);
            value = value[end..];
        }
    }

    // Match ParserInput's one-based physical UTF-16 coordinates. CRLF (and CR+NEL in XML 1.1) counts once.
    private static SourceLocation ClosingOrigin(ReadOnlySpan<char> input, bool xml11)
    {
        if (!xml11)
        {
            int first = input.IndexOfAny('\r', '\n');
            if (first < 0) return new SourceLocation("", 1, input.Length + 1, 0);
            int lines = XmlBufferedScan.CountLineBreaks(input[first..], previousCr: false, out int column);
            return new SourceLocation("", lines + 1, column, 0);
        }

        int line = 1;
        int col = 1;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '\r')
            {
                line++;
                col = 1;
                if (i + 1 < input.Length && (input[i + 1] == '\n' || input[i + 1] == '\u0085'))
                    i++;
            }
            else if (c is '\n' or '\u0085' or '\u2028')
            {
                line++;
                col = 1;
            }
            else
            {
                col++;
            }
        }
        return new SourceLocation("", line, col, 0);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ContextLimit() =>
        ThrowHelper.ThrowXmlProcessingException("Raw XML escaped namespace context quota exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InvalidFragment() =>
        ThrowHelper.ThrowXmlProcessingException("A complete XML element-content fragment is required per raw call.");

    internal void ValidateUtf8(
        ReadOnlySpan<byte> utf8XmlFragment,
        Utf8XmlNamespaceScope? scope,
        int bracketSuffix,
        int remainingDepth,
        int maxNameLength,
        int maxAttributes,
        bool fourthEdition,
        bool lexicalMode,
        int maxNamespaceDeclarations = 0,
        bool xml11 = false,
        long scopeVersion = -1,
        bool cacheScope = false)
    {
        // Validate in Utf8XmlReader FragmentMode with optional leading clampedBrackets (0..2 ']')
        // so ]]> split across adjacent Text / WriteRawUtf8 boundaries is still detected.
        int clampedBrackets = Math.Clamp(bracketSuffix, 0, 2);
        Charge((long)clampedBrackets + utf8XmlFragment.Length);
        byte[]? staged = null;
        ReadOnlySpan<byte> inputSpan;
        if (clampedBrackets > 0)
        {
            int stagedLen = checked(clampedBrackets + utf8XmlFragment.Length);
            staged = ArrayPool<byte>.Shared.Rent(stagedLen);
            staged.AsSpan(0, clampedBrackets).Fill((byte)']');
            utf8XmlFragment.CopyTo(staged.AsSpan(clampedBrackets));
            inputSpan = staged.AsSpan(0, stagedLen);
        }
        else
        {
            inputSpan = utf8XmlFragment;
        }

        Utf8XmlNamespaceResolver? resolver = null;
        Utf8XmlStartTag? startTag = null;
        bool usingCached = false;
        bool completed = false;
        int openDepth = 0;
        XmlVersion xmlVersion = xml11 ? XmlVersion.Xml11 : XmlVersion.Xml10;
        try
        {
            if (scope is not null)
            {
                if (cacheScope && scopeVersion >= 0 &&
                    _cachedUtf8Resolver is not null &&
                    _cachedScopeVersion == scopeVersion &&
                    _cachedXml11 == xml11)
                {
                    resolver = _cachedUtf8Resolver;
                    startTag = _cachedStartTag ??= new Utf8XmlStartTag();
                    usingCached = true;
                }
                else
                {
                    InspectScope(scope);
                    resolver = new Utf8XmlNamespaceResolver(int.MaxValue, xmlVersion);
                    SeedResolverFromScope(resolver, scope);
                    startTag = new Utf8XmlStartTag();
                    if (cacheScope && scopeVersion >= 0)
                    {
                        InvalidateCachedResolver();
                        _cachedUtf8Resolver = resolver;
                        _cachedStartTag = startTag;
                        _cachedScopeVersion = scopeVersion;
                        _cachedXml11 = xml11;
                        usingCached = true;
                    }
                }
            }

            // Utf8XmlReader measures MaxNameLength in UTF-8 bytes, while Utf8XmlWriter enforces UTF-16 code units.
            // A valid XML Name char takes at most 3 UTF-8 bytes per UTF-16 code unit (BMP <= 3 B; astral = 4 B / 2 chars).
            int readerMaxNameBytes = (int)Math.Min(int.MaxValue, (long)maxNameLength * 3L);
            var readerOptions = new Utf8XmlReaderOptions
            {
                Version = xmlVersion,
                Edition = xml11 ? Xml10Edition.Fifth : (fourthEdition ? Xml10Edition.Fourth : Xml10Edition.Fifth),
                FragmentMode = true,
                MaxDepth = Math.Max(1, remainingDepth),
                MaxNameLength = readerMaxNameBytes,
                MaxAttributes = maxAttributes,
                MaxNamespaceDeclarations = (scope is not null && maxNamespaceDeclarations > 0) ? maxNamespaceDeclarations : null,
            };

            var reader = new Utf8XmlReader(inputSpan, isFinalBlock: true, new Utf8XmlReaderState(readerOptions));

            try
            {
                bool hasToken = reader.Read();
                while (hasToken)
                {
                    switch (reader.TokenType)
                    {
                        case XmlTokenType.StartElement:
                        {
                            if (remainingDepth == 0)
                                ThrowHelper.ThrowElementDepthQuotaExceeded();

                            if (resolver is null)
                            {
                                ReadOnlySpan<byte> name = reader.NameSpan;
                                if (ExceedsUtf16NameLength(name, maxNameLength))
                                    ThrowHelper.ThrowXmlProcessingException("Raw XML fragment name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
                                if (name.IndexOf((byte)':') >= 0)
                                    InvalidFragment();
                                hasToken = reader.Read();
                            }
                            else
                            {
                                if (!startTag!.TryReadStartTag(ref reader, resolver, stageNamespaceDeclarations: true, checkDuplicateExpandedAttributes: true))
                                    InvalidFragment();
                                openDepth++;

                                if (ExceedsUtf16NameLength(startTag.ElementNameUtf8, maxNameLength))
                                    ThrowHelper.ThrowXmlProcessingException("Raw XML fragment name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
                                for (int i = 0; i < startTag.AttributeCount; i++)
                                {
                                    if (ExceedsUtf16NameLength(startTag.GetAttributeNameUtf8(i), maxNameLength))
                                        ThrowHelper.ThrowXmlProcessingException("Raw XML fragment attribute name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
                                }
                                hasToken = true;
                            }
                            continue;
                        }

                        case XmlTokenType.Attribute:
                        {
                            ReadOnlySpan<byte> attrName = reader.NameSpan;
                            if (ExceedsUtf16NameLength(attrName, maxNameLength))
                                ThrowHelper.ThrowXmlProcessingException("Raw XML fragment attribute name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
                            if (attrName.IndexOf((byte)':') >= 0)
                                InvalidFragment();
                            break;
                        }

                        case XmlTokenType.EndElement:
                            if (resolver is not null)
                            {
                                resolver.PopScope();
                                openDepth--;
                            }
                            break;

                        case XmlTokenType.Comment:
                        case XmlTokenType.CData:
                            if (!lexicalMode)
                                ThrowHelper.ThrowInvalidOperationException("Lexical mode is required for comments, processing instructions, or CDATA in raw XML fragments.");
                            break;

                        case XmlTokenType.ProcessingInstruction:
                            if (!lexicalMode)
                                ThrowHelper.ThrowInvalidOperationException("Lexical mode is required for comments, processing instructions, or CDATA in raw XML fragments.");
                            if (ExceedsUtf16NameLength(reader.NameSpan, maxNameLength))
                                ThrowHelper.ThrowXmlProcessingException("Raw XML fragment processing instruction target length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);
                            if (reader.NameSpan.IndexOf((byte)':') >= 0)
                                InvalidFragment();
                            break;

                        case XmlTokenType.XmlDeclaration:
                            InvalidFragment();
                            break;
                    }

                    hasToken = reader.Read();
                }

                completed = openDepth == 0;
            }
            catch (FormatException ex)
            {
                throw new XmlProcessingException(ex.Message, ex);
            }
            catch (NotSupportedException ex)
            {
                throw new XmlProcessingException(ex.Message, ex);
            }
        }
        finally
        {
            if (usingCached)
            {
                if (!completed)
                    InvalidateCachedResolver();
                else
                    _cachedStartTag?.Clear();
            }
            else
            {
                startTag?.Dispose();
                resolver?.Dispose();
            }
            if (staged is not null)
                ArrayPool<byte>.Shared.Return(staged, clearArray: true);
        }
    }

    private static void SeedResolverFromScope(Utf8XmlNamespaceResolver resolver, Utf8XmlNamespaceScope scope)
    {
        resolver.PushScope();
        foreach (KeyValuePair<string, string> binding in scope.RawBindings())
            resolver.Declare(binding.Key.AsSpan(), binding.Value.AsSpan());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ExceedsUtf16NameLength(ReadOnlySpan<byte> utf8Name, int maxNameLength) =>
        utf8Name.Length > maxNameLength && Encoding.UTF8.GetCharCount(utf8Name) > maxNameLength;
}
