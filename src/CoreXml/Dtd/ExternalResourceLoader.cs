using System.Buffers;
using System.Text;

namespace CoreXml.Internal.Reader;

internal sealed class ExternalResourceLoader
{
    private readonly IXmlExternalResourceResolver _resolver;
    private readonly XmlExternalDtdLimits _limits;
    private readonly bool _strictUtf8Utf16;
    private readonly bool _allowLatin1AndWindows1252;
    private readonly bool _allowAdditionalEncodings;
    private readonly EncodingProvider? _encodingProvider;
    private readonly bool _fourthEdition;
    private int _resourcesLoaded;
    private long _totalBytesLoaded;

    internal ExternalResourceLoader(
        IXmlExternalResourceResolver resolver,
        XmlExternalDtdLimits limits,
        bool strictUtf8Utf16,
        bool allowLatin1AndWindows1252,
        bool allowAdditionalEncodings,
        EncodingProvider? encodingProvider,
        bool fourthEdition)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _strictUtf8Utf16 = strictUtf8Utf16;
        _allowLatin1AndWindows1252 = allowLatin1AndWindows1252;
        _allowAdditionalEncodings = allowAdditionalEncodings;
        _encodingProvider = encodingProvider;
        _fourthEdition = fourthEdition;
    }

    internal XmlExternalDtdLimits Limits => _limits;

    internal (string Text, string ResolvedUri) Load(XmlExternalResourceRequest request, Utf16ParserInput input) =>
        Utf16ParserInput.Complete(LoadCoreAsync(request, input, asynchronous: false, CancellationToken.None));

    internal ValueTask<(string Text, string ResolvedUri)> LoadAsync(
        XmlExternalResourceRequest request,
        Utf16ParserInput input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LoadCoreAsync(request, input, asynchronous: true, cancellationToken);
    }

    private async ValueTask<(string Text, string ResolvedUri)> LoadCoreAsync(
        XmlExternalResourceRequest request,
        Utf16ParserInput input,
        bool asynchronous,
        CancellationToken cancellationToken)
    {
        if (input.ExternalEntityDepth >= _limits.MaxExternalEntityDepth)
            input.Throw(ParserErrorCode.EntityNestingLimit, "External XML entity nesting limit exceeded.");

        if (_resourcesLoaded >= _limits.MaxExternalResources)
            input.Throw(ParserErrorCode.ExternalResource, "External XML resource count limit exceeded.");

        XmlExternalResource? resource = asynchronous
            ? await input.InvokeCallbackAsync(() => _resolver.ResolveAsync(request, cancellationToken)).ConfigureAwait(false)
            : input.InvokeCallback(() => _resolver.Resolve(request));

        if (resource is null)
            input.Throw(ParserErrorCode.ExternalResource, $"External XML resource '{request.SystemId}' was denied or could not be resolved.");

        using (resource)
        {
            _resourcesLoaded++;
            string resolvedUri = ComputeResolvedUri(request, resource.ResolvedUri);
            long remainingTotal = _limits.MaxTotalExternalBytes - _totalBytesLoaded;
            if (remainingTotal < 0)
                input.Throw(ParserErrorCode.DocumentLimit, "Total external XML resource byte limit exceeded.");
            long maxBytes = Math.Min(_limits.MaxExternalBytesPerResource, remainingTotal);

            if (resource.StringContent is { } textContent)
            {
                long estimatedBytes = (long)textContent.Length * sizeof(char);
                if (estimatedBytes > _limits.MaxExternalBytesPerResource)
                    input.Throw(ParserErrorCode.DocumentLimit, "External XML resource byte limit exceeded.");
                if (estimatedBytes > remainingTotal)
                    input.Throw(ParserErrorCode.DocumentLimit, "Total external XML resource byte limit exceeded.");
                _totalBytesLoaded += estimatedBytes;
                string body = ProcessTextContent(textContent, input);
                return (body, resolvedUri);
            }

            if (resource.ByteContent is { } byteContent)
            {
                if (byteContent.Length > _limits.MaxExternalBytesPerResource)
                    input.Throw(ParserErrorCode.DocumentLimit, "External XML resource byte limit exceeded.");
                if (byteContent.Length > remainingTotal)
                    input.Throw(ParserErrorCode.DocumentLimit, "Total external XML resource byte limit exceeded.");
                _totalBytesLoaded += byteContent.Length;
                string body = DecodeBytes(byteContent.Span, input);
                return (body, resolvedUri);
            }

            if (resource.StreamContent is { } stream)
            {
                byte[] buffer = await ReadBoundedStreamAsync(stream, maxBytes, input, asynchronous, cancellationToken).ConfigureAwait(false);
                _totalBytesLoaded += buffer.Length;
                string body = DecodeBytes(buffer, input);
                return (body, resolvedUri);
            }

            input.Throw(ParserErrorCode.ExternalResource, "External XML resource returned no readable content.");
            return default;
        }
    }

    private static async ValueTask<byte[]> ReadBoundedStreamAsync(
        Stream stream,
        long maxBytes,
        Utf16ParserInput input,
        bool asynchronous,
        CancellationToken cancellationToken)
    {
        int cappedMax = maxBytes > int.MaxValue - 1 ? int.MaxValue - 1 : (int)maxBytes;
        using var pooled = new XmlPooledBufferWriter(Math.Min(cappedMax, 4096), zeroBuffersOnDispose: true, maxBytes: Math.Max(cappedMax, 1));
        byte[] chunk = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            long total = 0;
            while (true)
            {
                long remainingWithProbe = cappedMax - total + 1;
                int toRead = (int)Math.Min(chunk.Length, remainingWithProbe);
                int read = asynchronous
                    ? await input.InvokeCallbackAsync(() => stream.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken)).ConfigureAwait(false)
                    : input.InvokeCallback(() => stream.Read(chunk, 0, toRead));
                if (read < 0 || read > toRead)
                    ThrowHelper.ThrowIOException("Stream returned an invalid byte count.");
                if (read == 0)
                    break;
                total += read;
                if (total > cappedMax)
                    input.Throw(ParserErrorCode.DocumentLimit, "External XML resource byte limit exceeded.");
                pooled.Write(chunk.AsSpan(0, read));
            }
            return pooled.ToArray();
        }
        finally
        {
            ZeroingArrayPool.Return(chunk);
        }
    }

    private string ProcessTextContent(string content, Utf16ParserInput input)
    {
        string normalized = Utf8XmlPrimitives.NormalizeLineEndings(content, input.Xml11);
        if (StartsWithTextDecl(normalized.AsSpan()))
        {
            int endIndex = ParseAndValidateTextDecl(normalized.AsSpan(), out _, input);
            return normalized[endIndex..];
        }
        return normalized;
    }

    private string DecodeBytes(ReadOnlySpan<byte> rawBytes, Utf16ParserInput input)
    {
        if (rawBytes.IsEmpty)
            return string.Empty;

        // Detect EBCDIC "<?xml" signature (0x4C 0x6F 0xA7 0x94)
        bool isEbcdic = rawBytes.Length >= 4 &&
            rawBytes[0] == 0x4C && rawBytes[1] == 0x6F && rawBytes[2] == 0xA7 && rawBytes[3] == 0x94;

        if (isEbcdic)
        {
            if (!_allowAdditionalEncodings)
                input.Throw(ParserErrorCode.UnsupportedEncoding, "EBCDIC external XML entity encoding requires AllowAdditionalEncodings or EncodingProvider.");

            Encoding? ebcdicBootstrap = XmlEncoding.ResolveXmlEncoding("IBM037", _encodingProvider);
            if (ebcdicBootstrap is null)
                input.Throw(ParserErrorCode.UnsupportedEncoding, "EBCDIC encoding provider is unavailable.");

            string headerPreview = DecodePrefixForTextDecl(rawBytes, ebcdicBootstrap, input);
            if (!StartsWithTextDecl(headerPreview.AsSpan()))
                input.Throw(ParserErrorCode.MalformedDocument, "EBCDIC external XML entity requires a text declaration.");

            ParseAndValidateTextDecl(headerPreview.AsSpan(), out string declaredEbcdic, input);
            Encoding? resolvedEbcdic = XmlEncoding.ResolveXmlEncoding(declaredEbcdic, _encodingProvider);
            if (resolvedEbcdic is null || !XmlEncoding.IsEbcdicCompatibleForXmlDecl(resolvedEbcdic))
                input.Throw(ParserErrorCode.UnsupportedEncoding, $"Unsupported or incompatible EBCDIC encoding '{declaredEbcdic}'.");

            string decodedEbcdic = DecodeStrict(rawBytes, resolvedEbcdic, input);
            int ebcdicBodyStart = ParseAndValidateTextDecl(decodedEbcdic.AsSpan(), out _, input);
            return Utf8XmlPrimitives.NormalizeLineEndings(decodedEbcdic[ebcdicBodyStart..], input.Xml11);
        }

        XmlDetectedEncoding detected = XmlEncoding.DetectEncoding(rawBytes);
        int bomLength = detected switch
        {
            XmlDetectedEncoding.Utf8WithBom => 3,
            XmlDetectedEncoding.Utf16LittleEndianWithBom or XmlDetectedEncoding.Utf16BigEndianWithBom => 2,
            XmlDetectedEncoding.Utf32LittleEndianWithBom or XmlDetectedEncoding.Utf32BigEndianWithBom => 4,
            _ => 0,
        };
        ReadOnlySpan<byte> payload = rawBytes[bomLength..];

        if (XmlEncoding.IsUtf32(detected))
        {
            if (!_allowAdditionalEncodings)
                input.Throw(ParserErrorCode.UnsupportedEncoding, "UTF-32 external XML entity encoding requires AllowAdditionalEncodings.");

            Encoding utf32 = detected is XmlDetectedEncoding.Utf32BigEndian or XmlDetectedEncoding.Utf32BigEndianWithBom
                ? XmlEncoding.StrictUtf32BeNoBom
                : XmlEncoding.StrictUtf32LeNoBom;

            string decoded32 = DecodeStrict(payload, utf32, input);
            if (!StartsWithTextDecl(decoded32.AsSpan()))
                input.Throw(ParserErrorCode.InvalidEncoding, "UTF-32 external XML entity requires an explicit text declaration.");
            int bodyStart = ParseAndValidateTextDecl(decoded32.AsSpan(), out string declared32, input);
            ValidateUtf32DeclaredName(declared32, detected, input);
            return Utf8XmlPrimitives.NormalizeLineEndings(decoded32[bodyStart..], input.Xml11);
        }

        if (XmlEncoding.IsUtf16(detected))
        {
            bool hasBom = detected is XmlDetectedEncoding.Utf16LittleEndianWithBom or XmlDetectedEncoding.Utf16BigEndianWithBom;
            Encoding utf16 = XmlEncoding.GetStrictEncoding(detected is XmlDetectedEncoding.Utf16BigEndian or XmlDetectedEncoding.Utf16BigEndianWithBom
                ? XmlDetectedEncoding.Utf16BigEndian
                : XmlDetectedEncoding.Utf16LittleEndian);

            string decoded16 = DecodeStrict(payload, utf16, input);
            if (StartsWithTextDecl(decoded16.AsSpan()))
            {
                int bodyStart = ParseAndValidateTextDecl(decoded16.AsSpan(), out string declared16, input);
                ValidateUtf16DeclaredName(declared16, detected, input);
                return Utf8XmlPrimitives.NormalizeLineEndings(decoded16[bodyStart..], input.Xml11);
            }
            if (!hasBom)
                input.Throw(ParserErrorCode.InvalidEncoding, "UTF-16 external XML entity without a BOM requires an explicit text declaration.");
            return Utf8XmlPrimitives.NormalizeLineEndings(decoded16, input.Xml11);
        }

        // ASCII-compatible stream (UTF-8 default unless TextDecl selects another encoding).
        Encoding chosen = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8);
        bool hasTextDecl = payload.Length >= 6 &&
            payload[0] == (byte)'<' && payload[1] == (byte)'?' &&
            payload[2] == (byte)'x' && payload[3] == (byte)'m' && payload[4] == (byte)'l' &&
            payload[5] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

        if (hasTextDecl)
        {
            int declEndByte = FindAsciiTextDeclEnd(payload, input);
            string asciiDecl = Encoding.ASCII.GetString(payload[..declEndByte]);
            ParseAndValidateTextDecl(asciiDecl.AsSpan(), out string declaredEncoding, input);
            chosen = ResolveAsciiCompatibleEncoding(declaredEncoding, detected == XmlDetectedEncoding.Utf8WithBom, input);
            string fullDecoded = DecodeStrict(payload, chosen, input);
            int bodyStart = ParseAndValidateTextDecl(fullDecoded.AsSpan(), out _, input);
            return Utf8XmlPrimitives.NormalizeLineEndings(fullDecoded[bodyStart..], input.Xml11);
        }

        return Utf8XmlPrimitives.NormalizeLineEndings(DecodeStrict(payload, chosen, input), input.Xml11);
    }

    private static int FindAsciiTextDeclEnd(ReadOnlySpan<byte> payload, Utf16ParserInput input)
    {
        int maxScan = Math.Min(payload.Length, 512);
        for (int i = 5; i < maxScan - 1; i++)
        {
            byte b = payload[i];
            if (b > 127)
                input.Throw(ParserErrorCode.MalformedDocument, "Invalid non-ASCII byte in external XML text declaration.");
            if (b == (byte)'?' && payload[i + 1] == (byte)'>')
                return i + 2;
        }
        input.Throw(ParserErrorCode.MalformedDocument, "Unterminated external XML text declaration.");
        return 0;
    }

    private static string DecodePrefixForTextDecl(ReadOnlySpan<byte> rawBytes, Encoding encoding, Utf16ParserInput input)
    {
        int len = Math.Min(rawBytes.Length, 256);
        return DecodeStrict(rawBytes[..len], encoding, input);
    }

    private static string DecodeStrict(ReadOnlySpan<byte> bytes, Encoding encoding, Utf16ParserInput input)
    {
        try
        {
            return encoding.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            input.Throw(ParserErrorCode.InvalidEncoding, "Invalid byte sequence in external XML resource.", ex);
            return string.Empty;
        }
    }

    private Encoding ResolveAsciiCompatibleEncoding(string declaredEncoding, bool hasUtf8Bom, Utf16ParserInput input)
    {
        StackBuffer64<char> lowerStorage = default;
        Span<char> lowerBuf = lowerStorage.AsSpan();
        ReadOnlySpan<char> lower = declaredEncoding.Length <= lowerBuf.Length &&
            Ascii.ToLower(declaredEncoding, lowerBuf, out int written) == OperationStatus.Done
            ? lowerBuf[..written]
            : ReadOnlySpan<char>.Empty;

        bool isUtf8 = lower is "utf-8";
        bool isUtf8Alias = lower is "unicode-1-1-utf-8" or "unicode-2-0-utf-8" or "x-unicode-1-1-utf-8" or "x-unicode-2-0-utf-8";

        if (hasUtf8Bom)
        {
            if (isUtf8 || (_allowAdditionalEncodings && isUtf8Alias))
                return XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8);
            input.Throw(ParserErrorCode.InvalidEncoding, $"UTF-8 BOM conflicts with declared encoding '{declaredEncoding}'.");
        }

        if (isUtf8)
            return XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8);

        if (lower is "utf-16" or "utf-16le" or "utf-16be" or "unicode" or "ucs-2" or "iso-10646-ucs-2" or "unicodefffe"
            or "utf-32" or "utf-32le" or "utf-32be" or "ucs-4" or "iso-10646-ucs-4")
            input.Throw(ParserErrorCode.InvalidEncoding, $"Declared multi-byte encoding '{declaredEncoding}' conflicts with byte signature.");

        if (_allowLatin1AndWindows1252)
        {
            if (lower is "iso-8859-1" or "latin1")
                return XmlEncoding.ResolveXmlEncoding("iso-8859-1")!;
            if (lower is "windows-1252" or "cp1252")
                return XmlEncoding.Windows1252;
        }

        if (!_allowAdditionalEncodings)
        {
            if (_strictUtf8Utf16)
                input.Throw(ParserErrorCode.UnsupportedEncoding, $"External XML resource encoding '{declaredEncoding}' is not enabled.");
        }

        Encoding? resolved = XmlEncoding.ResolveXmlEncoding(declaredEncoding, _encodingProvider);
        if (resolved is null)
            input.Throw(ParserErrorCode.UnsupportedEncoding, $"Unsupported external XML resource encoding '{declaredEncoding}'.");

        if (!XmlEncoding.IsAsciiCompatibleForXmlDecl(resolved))
            input.Throw(ParserErrorCode.InvalidEncoding, $"Declared encoding '{declaredEncoding}' is not compatible with ASCII text declaration bytes.");

        return resolved;
    }

    private void ValidateUtf16DeclaredName(string declared, XmlDetectedEncoding detected, Utf16ParserInput input)
    {
        StackBuffer64<char> lowerStorage = default;
        Span<char> lowerBuf = lowerStorage.AsSpan();
        ReadOnlySpan<char> lower = declared.Length <= lowerBuf.Length &&
            Ascii.ToLower(declared, lowerBuf, out int written) == OperationStatus.Done
            ? lowerBuf[..written]
            : ReadOnlySpan<char>.Empty;

        bool isBe = detected is XmlDetectedEncoding.Utf16BigEndian or XmlDetectedEncoding.Utf16BigEndianWithBom;
        bool valid = lower switch
        {
            "utf-16" => detected is XmlDetectedEncoding.Utf16LittleEndianWithBom or XmlDetectedEncoding.Utf16BigEndianWithBom,
            "utf-16le" => !isBe,
            "utf-16be" => isBe,
            "unicode" or "ucs-2" or "iso-10646-ucs-2" => _allowAdditionalEncodings && !isBe,
            "unicodefffe" => _allowAdditionalEncodings && isBe,
            _ => false,
        };
        if (!valid)
            input.Throw(ParserErrorCode.InvalidEncoding, $"Declared encoding '{declared}' conflicts with UTF-16 byte signature.");
    }

    private static void ValidateUtf32DeclaredName(string declared, XmlDetectedEncoding detected, Utf16ParserInput input)
    {
        StackBuffer64<char> lowerStorage = default;
        Span<char> lowerBuf = lowerStorage.AsSpan();
        ReadOnlySpan<char> lower = declared.Length <= lowerBuf.Length &&
            Ascii.ToLower(declared, lowerBuf, out int written) == OperationStatus.Done
            ? lowerBuf[..written]
            : ReadOnlySpan<char>.Empty;

        bool isBe = detected is XmlDetectedEncoding.Utf32BigEndian or XmlDetectedEncoding.Utf32BigEndianWithBom;
        bool valid = lower switch
        {
            "utf-32" or "ucs-4" or "iso-10646-ucs-4" => true,
            "utf-32le" => !isBe,
            "utf-32be" => isBe,
            _ => false,
        };
        if (!valid)
            input.Throw(ParserErrorCode.InvalidEncoding, $"Declared encoding '{declared}' conflicts with UTF-32 byte signature.");
    }

    private static bool StartsWithTextDecl(ReadOnlySpan<char> text) =>
        text.Length >= 6 &&
        text[0] == '<' && text[1] == '?' && text[2] == 'x' && text[3] == 'm' && text[4] == 'l' &&
        text[5] is ' ' or '\t' or '\r' or '\n';

    // XML 1.0 §4.3.1 [77]: TextDecl ::= '<?xml' VersionInfo? EncodingDecl S? '?>'
    private int ParseAndValidateTextDecl(ReadOnlySpan<char> text, out string encodingName, Utf16ParserInput input)
    {
        int pos = 5; // past "<?xml"
        if (!SkipRequiredWhitespace(text, ref pos))
            input.Throw(ParserErrorCode.MalformedDocument, "Whitespace required in external XML text declaration.");

        // Optional VersionInfo
        if (MatchesKeyword(text, pos, "version"))
        {
            pos += "version".Length;
            SkipWhitespace(text, ref pos);
            if (pos >= text.Length || text[pos] != '=')
                input.Throw(ParserErrorCode.MalformedDocument, "Expected '=' after 'version' in text declaration.");
            pos++;
            SkipWhitespace(text, ref pos);
            string version = ReadQuotedAsciiValue(text, ref pos, input);
            if (!Utf8XmlPrimitives.IsValidXmlVersion(version.AsSpan()))
                input.Throw(ParserErrorCode.MalformedDocument, "Invalid XML version in text declaration.");
            if (_fourthEdition && !string.Equals(version, "1.0", StringComparison.Ordinal))
                input.Throw(ParserErrorCode.MalformedDocument, "XML 1.0 Fourth Edition requires version='1.0' in text declaration.");
            if (!SkipRequiredWhitespace(text, ref pos))
                input.Throw(ParserErrorCode.MalformedDocument, "Whitespace required before encoding in text declaration.");
        }

        // Required EncodingDecl
        if (!MatchesKeyword(text, pos, "encoding"))
            input.Throw(ParserErrorCode.MalformedDocument, "External XML text declaration requires an encoding attribute.");
        pos += "encoding".Length;
        SkipWhitespace(text, ref pos);
        if (pos >= text.Length || text[pos] != '=')
            input.Throw(ParserErrorCode.MalformedDocument, "Expected '=' after 'encoding' in text declaration.");
        pos++;
        SkipWhitespace(text, ref pos);
        encodingName = ReadQuotedAsciiValue(text, ref pos, input);
        if (!Utf8XmlPrimitives.IsValidXmlEncodingName(encodingName.AsSpan()))
            input.Throw(ParserErrorCode.MalformedDocument, "Invalid XML encoding name in text declaration.");

        SkipWhitespace(text, ref pos);
        if (pos + 1 >= text.Length || text[pos] != '?' || text[pos + 1] != '>')
            input.Throw(ParserErrorCode.MalformedDocument, "External XML text declaration must end with '?>' and must not contain standalone or extra attributes.");
        return pos + 2;
    }

    private static bool SkipRequiredWhitespace(ReadOnlySpan<char> text, ref int pos)
    {
        int start = pos;
        SkipWhitespace(text, ref pos);
        return pos > start;
    }

    private static void SkipWhitespace(ReadOnlySpan<char> text, ref int pos)
    {
        while (pos < text.Length && text[pos] is ' ' or '\t' or '\r' or '\n')
            pos++;
    }

    private static bool MatchesKeyword(ReadOnlySpan<char> text, int pos, string keyword) =>
        pos + keyword.Length <= text.Length &&
        text.Slice(pos, keyword.Length).SequenceEqual(keyword.AsSpan());

    private static string ReadQuotedAsciiValue(ReadOnlySpan<char> text, ref int pos, Utf16ParserInput input)
    {
        if (pos >= text.Length || text[pos] is not ('\'' or '"'))
            input.Throw(ParserErrorCode.MalformedDocument, "Quoted value required in external XML text declaration.");
        char quote = text[pos++];
        int start = pos;
        while (pos < text.Length && text[pos] != quote)
        {
            char c = text[pos];
            if (c > 127 || c < 0x20 || c is '&' or '<')
                input.Throw(ParserErrorCode.MalformedDocument, "Invalid character in external XML text declaration value.");
            pos++;
        }
        if (pos >= text.Length)
            input.Throw(ParserErrorCode.TruncatedToken, "Unterminated value in external XML text declaration.");
        string value = text[start..pos].ToString();
        pos++; // consume closing quote
        return value;
    }

    private static string ComputeResolvedUri(XmlExternalResourceRequest request, string resolverUri)
    {
        if (!string.IsNullOrEmpty(resolverUri))
            return resolverUri;

        if (!string.IsNullOrEmpty(request.BaseUri) &&
            Uri.TryCreate(request.BaseUri, UriKind.Absolute, out Uri? baseUri) &&
            Uri.TryCreate(baseUri, request.SystemId, out Uri? combined))
        {
            return combined.AbsoluteUri;
        }

        return request.SystemId;
    }
}
