#if !STX_PACKAGE_BENCH
using System.Buffers;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Text.Unicode;
using System.Text.Xml;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Internal;
using System.Text.Xml.Internal.Reader;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;

namespace P4Performance;

/// <summary>
/// Isolated per-width BenchmarkDotNet microbenchmarks (P25.10 / #811, extended in P29.10 / #888) comparing
/// Scalar (<c>DOTNET_EnableHWIntrinsic=0</c>), <c>Vector128</c> (<c>DOTNET_EnableAVX2=0</c>),
/// and host default width (AVX2 on x64 AVX2, AVX-512 on AVX-512, AdvSimd on ARM64)
/// alongside in-process scalar and highest-level .NET BCL equivalents across small and large spans.
/// </summary>
public sealed class SimdWidthConfig : ManualConfig
{
    public SimdWidthConfig()
    {
        Job baseJob = Job.ShortRun.WithWarmupCount(3).WithIterationCount(6).WithLaunchCount(1);

        AddJob(baseJob.WithId("Scalar")
            .WithEnvironmentVariable("DOTNET_EnableHWIntrinsic", "0")
            .AsBaseline());

        AddJob(baseJob.WithId("Vector128")
            .WithEnvironmentVariable("DOTNET_EnableAVX2", "0")
            .WithEnvironmentVariable("DOTNET_EnableAVX512F", "0"));

        if (Avx512F.IsSupported)
        {
            AddJob(baseJob.WithId("Vector256")
                .WithEnvironmentVariable("DOTNET_EnableAVX512F", "0"));
        }

        AddJob(baseJob.WithId("HostDefault"));
    }
}

[Config(typeof(SimdWidthConfig))]
public class SimdKernelMicrobenchmarks
{
    private static readonly SearchValues<byte> s_base64MarkerOrLow = CreateBase64MarkerOrLow();
    private static readonly byte[] s_mixedUtf8Cycle = "a\u00E9\u6F22\U0001F600"u8.ToArray(); // 1 + 2 + 3 + 4 = 10 bytes = 5 UTF-16 chars

    private byte[] _base64WithWs = [];
    private byte[] _base64CleanWithTerminator = [];
    private byte[] _base64Dst = [];
    private byte[] _xmlUtf8Clean = [];
    private byte[] _attrUtf8 = [];
    private char[] _attrChars = [];
    private char[] _crlfChars = [];
    private char[] _plainAsciiChars = [];
    private byte[] _narrowDst = [];
    private char[] _twoByteChars = [];
    private char[] _threeByteChars = [];
    private byte[] _transcodeDst = [];
    private byte[] _cp1252Bytes = [];
    private char[] _cp1252Dst = [];
    private byte[] _preflightUtf8 = [];
    private byte[] _preflightAttrUtf8 = [];
    private byte[] _mixedUtf8 = [];
    private char[] _nameChars = [];
    private char[] _horizontalWsChars = [];
    private char[] _highTextChars = [];
    private byte[] _allWhitespaceUtf8 = [];
    private char[] _wsChars = [];
    private char[] _wsCharDst = [];
    private string _wsReplaceString = string.Empty;

    [ParamsSource(nameof(LengthValues))]
    public int Length { get; set; }

    public static IEnumerable<int> LengthValues()
    {
        string? env = Environment.GetEnvironmentVariable("STX_SIMD_BENCH_LENGTHS");
        if (string.IsNullOrWhiteSpace(env))
            return [8, 24, 64, 256, 4096, 16384];

        var list = new List<int>();
        foreach (string part in env.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, System.Globalization.CultureInfo.InvariantCulture, out int v) && v > 0)
                list.Add(v);
        }
        return list.Count > 0 ? list : [8, 24, 64, 256, 4096, 16384];
    }

    private static SearchValues<byte> CreateBase64MarkerOrLow()
    {
        Span<byte> bytes = stackalloc byte[40];
        for (int b = 0; b <= '&'; b++)
            bytes[b] = (byte)b;
        bytes[39] = (byte)'<';
        return SearchValues.Create(bytes);
    }

    [GlobalSetup]
    public void Setup()
    {
        _base64WithWs = new byte[Length];
        _base64CleanWithTerminator = new byte[Length];
        _base64Dst = new byte[Length];
        _xmlUtf8Clean = new byte[Length];
        _attrUtf8 = new byte[Length];
        _attrChars = new char[Length];
        _crlfChars = new char[Length];
        _plainAsciiChars = new char[Length];
        _narrowDst = new byte[Length];
        _twoByteChars = new char[Length];
        _threeByteChars = new char[Length];
        _transcodeDst = new byte[Length * 3];
        _cp1252Bytes = new byte[Length];
        _cp1252Dst = new char[Length];
        _preflightUtf8 = new byte[Length];
        _preflightAttrUtf8 = new byte[Length];
        _mixedUtf8 = new byte[Length];
        _nameChars = new char[Length];
        _horizontalWsChars = new char[Length];
        _highTextChars = new char[Length];
        _allWhitespaceUtf8 = new byte[Length];
        _wsChars = new char[Length];
        _wsCharDst = new char[Length];

        int mixedEnd = Length - (Length % s_mixedUtf8Cycle.Length);
        for (int i = 0; i < Length; i++)
        {
            _base64WithWs[i] = (i % 65 == 64) ? (byte)'\n' : (i % 19 == 0 ? (byte)' ' : (byte)'A');
            _base64CleanWithTerminator[i] = (byte)'Q';
            _xmlUtf8Clean[i] = (byte)('a' + (i % 26));
            byte attr = (i % 23) switch
            {
                0 => (byte)'"',
                7 => (byte)'&',
                14 => (byte)'<',
                _ => (byte)('a' + (i % 26)),
            };
            _attrUtf8[i] = attr;
            _attrChars[i] = (char)attr;
            _crlfChars[i] = (i % 32 == 30) ? '\r' : (i % 32 == 31 ? '\n' : 'x');
            _plainAsciiChars[i] = (char)('a' + (i % 26));
            _twoByteChars[i] = 'é';
            _threeByteChars[i] = '漢';
            _cp1252Bytes[i] = (i % 17 == 0) ? (byte)0x80 : (byte)('a' + (i % 26));
            _preflightUtf8[i] = (i % 31 == 0) ? (byte)'&' : (byte)('a' + (i % 26));
            _preflightAttrUtf8[i] = (i % 29) switch
            {
                0 => (byte)'"',
                5 => (byte)'\t',
                11 => (byte)'\n',
                17 => (byte)'<',
                23 => (byte)'&',
                _ => (byte)('a' + (i % 26)),
            };
            _mixedUtf8[i] = i < mixedEnd ? s_mixedUtf8Cycle[i % s_mixedUtf8Cycle.Length] : (byte)'a';
            _nameChars[i] = i == 0 ? 'n' : (i % 13) switch
            {
                0 => '_',
                4 => '-',
                8 => '.',
                _ => (char)('a' + (i % 26)),
            };
            _horizontalWsChars[i] = (i % 5 == 0) ? '\t' : ' ';
            _highTextChars[i] = (char)(0xE000 + (i % 64));
            _allWhitespaceUtf8[i] = (i % 4) switch
            {
                0 => (byte)' ',
                1 => (byte)'\t',
                2 => (byte)'\n',
                _ => (byte)'\r',
            };
            _wsChars[i] = (i % 17 == 0) ? '\n' : (i % 7 == 0 ? ' ' : (char)('a' + (i % 26)));
        }

        if (Length > 0)
            _base64CleanWithTerminator[^1] = (byte)'<';

        _wsReplaceString = new string(Array.ConvertAll(_wsChars, static c => c == ' ' ? '\t' : c));
    }

    // --- XmlBase64Whitespace ---

    [Benchmark]
    public int Base64_WhitespaceCount_Simd() => XmlBase64Whitespace.WhitespaceCount(_base64WithWs);

    [Benchmark]
    public int Base64_WhitespaceCount_BclCountAny() =>
        MemoryExtensions.CountAny<byte>(_base64WithWs, Utf8XmlPrimitives.XmlWhitespaceBytes);

    [Benchmark]
    public int Base64_FindMarkup_Simd() => XmlBase64Whitespace.FindMarkup(_base64CleanWithTerminator, out _);

    [Benchmark]
    public int Base64_FindMarkup_BclSearchValues() =>
        _base64CleanWithTerminator.AsSpan().IndexOfAny(s_base64MarkerOrLow);

    [Benchmark]
    public int Base64_RemoveSpacing_Simd() => XmlBase64Whitespace.RemoveSpacing(_base64WithWs, _base64Dst);

    [Benchmark]
    public int Base64_RemoveSpacing_Scalar()
    {
        byte[] src = _base64WithWs;
        byte[] dst = _base64Dst;
        int written = 0;
        for (int i = 0; i < src.Length; i++)
        {
            byte b = src[i];
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r'))
                dst[written++] = b;
        }
        return written;
    }

    // --- XmlCharacterScan ---

    [Benchmark]
    public int CharScan_CountCrLf_Simd() => XmlCharacterScan.CountCrLf(_crlfChars);

    [Benchmark]
    public int CharScan_CountCrLf_BclCount() => _crlfChars.AsSpan().Count("\r\n");

    [Benchmark]
    public int CharScan_ValidPrefixLength_Simd() => XmlCharacterScan.ValidPrefixLength(_plainAsciiChars);

    [Benchmark]
    public int CharScan_ValidPrefixLength_Scalar()
    {
        char[] text = _plainAsciiChars;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c is '\t' or '\n' or '\r' or >= ' ' and <= '\uD7FF' or >= '\uE000' and <= '\uFFFD')
                i++;
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                i += 2;
            else
                break;
        }
        return i;
    }

    // --- XmlByteScan ---

    [Benchmark]
    public bool ByteScan_HasNoForbiddenXmlBytes_Simd() => XmlByteScan.HasNoForbiddenXmlBytes(_xmlUtf8Clean);

    [Benchmark]
    public bool ByteScan_HasNoForbiddenXmlBytes_Scalar()
    {
        byte[] bytes = _xmlUtf8Clean;
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if (b < 0x20 && b is not ((byte)'\t' or (byte)'\n' or (byte)'\r'))
                return false;
            if (b == 0xEF && i <= bytes.Length - 3 && bytes[i + 1] == 0xBF && bytes[i + 2] >= 0xBE)
                return false;
        }
        return true;
    }

    // --- XmlAsciiWrite ---

    [Benchmark]
    public int AsciiWrite_ValidateAndNarrow_Simd() =>
        XmlAsciiWrite.ValidateAndNarrowPlainText(_plainAsciiChars, _narrowDst);

    [Benchmark]
    public int AsciiWrite_BclUtf8FromUtf16()
    {
        Utf8.FromUtf16(_plainAsciiChars, _narrowDst, out _, out int written);
        return written;
    }

    [Benchmark]
    public int AsciiWrite_ValidateAndNarrowPlainAttribute_Simd() =>
        XmlAsciiWrite.ValidateAndNarrowPlainAttribute(_plainAsciiChars, _narrowDst);

    [Benchmark]
    public int AsciiWrite_ValidateAndNarrowPlainAttribute_Scalar()
    {
        char[] src = _plainAsciiChars;
        byte[] dst = _narrowDst;
        int limit = Math.Min(src.Length, dst.Length);
        for (int i = 0; i < limit; i++)
        {
            char c = src[i];
            if (!XmlAsciiWrite.IsPlainAttributeAscii(c))
                return i;
            dst[i] = (byte)c;
        }
        return limit;
    }

    // --- XmlEscapeScan ---

    [Benchmark]
    public long EscapeScan_AttributeExpansion_Bytes_Simd() => XmlEscapeScan.AttributeExpansion(_attrUtf8);

    [Benchmark]
    public long EscapeScan_AttributeExpansion_Bytes_Scalar()
    {
        byte[] data = _attrUtf8;
        long total = 0;
        for (int i = 0; i < data.Length; i++)
        {
            total += data[i] switch
            {
                (byte)'"' => 5,
                (byte)'&' or (byte)'\t' or (byte)'\n' or (byte)'\r' => 4,
                (byte)'<' or (byte)'>' => 3,
                _ => 0,
            };
        }
        return total;
    }

    [Benchmark]
    public long EscapeScan_AttributeExpansion_Chars_Simd() => XmlEscapeScan.AttributeExpansion(_attrChars);

    [Benchmark]
    public long EscapeScan_AttributeExpansion_Chars_Scalar()
    {
        char[] data = _attrChars;
        long total = 0;
        for (int i = 0; i < data.Length; i++)
        {
            total += data[i] switch
            {
                '"' => 5,
                '&' or '\t' or '\n' or '\r' => 4,
                '<' or '>' => 3,
                _ => 0,
            };
        }
        return total;
    }

    // --- XmlUtf8Transcoder ---

    [Benchmark]
    public int Utf8Transcoder_TwoByte_Simd()
    {
        _ = XmlUtf8Transcoder.EncodeUniformPrefix(_twoByteChars, _transcodeDst, out int written);
        return written;
    }

    [Benchmark]
    public int Utf8Transcoder_TwoByte_BclUtf8FromUtf16()
    {
        Utf8.FromUtf16(_twoByteChars, _transcodeDst, out _, out int written);
        return written;
    }

    [Benchmark]
    public int Utf8Transcoder_ThreeByte_Simd()
    {
        _ = XmlUtf8Transcoder.EncodeUniformPrefix(_threeByteChars, _transcodeDst, out int written);
        return written;
    }

    [Benchmark]
    public int Utf8Transcoder_ThreeByte_BclUtf8FromUtf16()
    {
        Utf8.FromUtf16(_threeByteChars, _transcodeDst, out _, out int written);
        return written;
    }

    // --- XmlBufferedScan ---

    [Benchmark]
    public int BufferedScan_CountName_Simd() => XmlBufferedScan.CountName(_nameChars);

    [Benchmark]
    public int BufferedScan_CountName_Scalar()
    {
        char[] chars = _nameChars;
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (c > 0x7F || !XmlNameCharacters.IsAsciiNcNameCharacterByte((byte)c))
                return i;
        }
        return chars.Length;
    }

    [Benchmark]
    public int BufferedScan_CountHorizontalWhitespace_Simd() =>
        XmlBufferedScan.CountHorizontalWhitespace(_horizontalWsChars);

    [Benchmark]
    public int BufferedScan_CountHorizontalWhitespace_Scalar()
    {
        char[] chars = _horizontalWsChars;
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] is not (' ' or '\t'))
                return i;
        }
        return chars.Length;
    }

    [Benchmark]
    public int BufferedScan_CountLineBreaks_Simd() =>
        XmlBufferedScan.CountLineBreaks(_crlfChars, previousCr: false, out _);

    [Benchmark]
    public int BufferedScan_CountLineBreaks_Scalar() =>
        CountLineBreaksScalar(_crlfChars, previousCr: false, out _);

    private static int CountLineBreaksScalar(ReadOnlySpan<char> text, bool previousCr, out int column)
    {
        int lines = 0, last = -1;
        bool carry = previousCr;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\r' or '\n')
            {
                if (c == '\r' || !carry)
                    lines++;
                last = i;
            }
            carry = c == '\r';
        }
        column = text.Length - last;
        return lines;
    }

    [Benchmark]
    public int BufferedScan_CountHighText_Simd() => XmlBufferedScan.CountHighText(_highTextChars);

    [Benchmark]
    public int BufferedScan_CountHighText_Scalar()
    {
        char[] chars = _highTextChars;
        if (chars.Length < 4) return 0;
        int i = 0;
        while (i < chars.Length)
        {
            char ch = chars[i];
            if (ch is >= '\uE000' and <= '\uFFFD')
                i++;
            else if (i + 1 < chars.Length && char.IsSurrogatePair(ch, chars[i + 1]))
                i += 2;
            else
                break;
        }
        return i;
    }

    [Benchmark]
    public int BufferedScan_CountLiteral_Simd() => XmlBufferedScan.CountLiteral(_plainAsciiChars, '"');

    [Benchmark]
    public int BufferedScan_CountLiteral_Scalar()
    {
        ReadOnlySpan<char> value = _plainAsciiChars;
        if (value.IsEmpty) return 0;
        if (value[0] < ' ' || value[0] >= '\uD800')
            return 0;
        int limit = Math.Min(value.Length, 512);
        for (int i = 0; i < limit; i++)
        {
            char c = value[i];
            if (c is '"' or '<' or '&' or < ' ' or > '\uD7FF')
                return i;
        }
        return limit;
    }

    [Benchmark]
    public int BufferedScan_CountText_Simd() => XmlBufferedScan.CountText(_plainAsciiChars);

    [Benchmark]
    public int BufferedScan_CountText_Scalar()
    {
        char[] chars = _plainAsciiChars;
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (c is not (>= ' ' and <= '\uD7FF' and not ('<' or '>' or '&' or ']')))
                return i;
        }
        return chars.Length;
    }

    [Benchmark]
    public int BufferedScan_CountTextWithClosingMarks_Simd() =>
        XmlBufferedScan.CountTextWithClosingMarks(_plainAsciiChars);

    [Benchmark]
    public int BufferedScan_CountTextWithClosingMarks_Scalar()
    {
        ReadOnlySpan<char> value = _plainAsciiChars;
        if (value.Length < 4) return 0;
        int limit = Math.Min(value.Length, 512);
        int count = 0;
        for (; count < limit; count++)
        {
            char c = value[count];
            if (c is '<' or '&' or < ' ' or > '\uD7FF')
                break;
            if (c == '>' && count >= 2 && value[count - 1] == ']' && value[count - 2] == ']')
            {
                count -= 2;
                return count;
            }
        }
        if (count > 0 && value[count - 1] == ']')
        {
            count--;
            if (count > 0 && value[count - 1] == ']')
                count--;
        }
        return count;
    }

    // --- XmlSingleByteDecoder ---

    [Benchmark]
    public int SingleByteDecoder_Win1252_Simd() =>
        XmlSingleByteDecoder.Decode(_cp1252Bytes, _cp1252Dst, windows1252: true);

    [Benchmark]
    public int SingleByteDecoder_Win1252_BclGetChars() =>
        XmlTranscodingReadStream.Windows1252.GetChars(_cp1252Bytes, _cp1252Dst);

    // --- XmlPreflightSimd & XmlEncoding.CountUtf16Chars ---

    [Benchmark]
    public int PreflightSimd_CountCharsAndCanonicalText() =>
        XmlPreflightSimd.CountCharsAndCanonicalTextBytes(_preflightUtf8, out _);

    [Benchmark]
    public int PreflightSimd_CountCharsAndCanonicalText_Scalar() =>
        CountCharsAndCanonicalTextScalar(_preflightUtf8, out _);

    private static int CountCharsAndCanonicalTextScalar(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int delta = 0;
        long extra = 0;
        for (int i = 0; i < validUtf8.Length; i++)
        {
            byte b = validUtf8[i];
            if (b >= 0x80)
            {
                if ((b & 0xC0) == 0x80) delta--;
                else if (b >= 0xF0) delta++;
            }
            else if (b is (byte)'&' or (byte)'\r')
            {
                extra += 4;
            }
            else if (b is (byte)'<' or (byte)'>')
            {
                extra += 3;
            }
        }
        canonicalBytes = (long)validUtf8.Length + extra;
        return validUtf8.Length + delta;
    }

    [Benchmark]
    public int PreflightSimd_CountCharsAndCanonicalAttr() =>
        XmlPreflightSimd.CountCharsAndCanonicalAttributeValueBytes(_preflightAttrUtf8, out _);

    [Benchmark]
    public int PreflightSimd_CountCharsAndCanonicalAttr_Scalar() =>
        CountCharsAndCanonicalAttrScalar(_preflightAttrUtf8, out _);

    private static int CountCharsAndCanonicalAttrScalar(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int delta = 0;
        long extra = 0;
        for (int i = 0; i < validUtf8.Length; i++)
        {
            byte b = validUtf8[i];
            if (b >= 0x80)
            {
                if ((b & 0xC0) == 0x80) delta--;
                else if (b >= 0xF0) delta++;
            }
            else
            {
                extra += b switch
                {
                    (byte)'"' => 5,
                    (byte)'&' or (byte)'\t' or (byte)'\n' or (byte)'\r' => 4,
                    (byte)'<' => 3,
                    _ => 0,
                };
            }
        }
        canonicalBytes = (long)validUtf8.Length + extra;
        return validUtf8.Length + delta;
    }

    [Benchmark]
    public long PreflightSimd_CountCanonicalAttrBytes() =>
        XmlPreflightSimd.CountCanonicalAttributeValueBytes(_preflightAttrUtf8);

    [Benchmark]
    public long PreflightSimd_CountCanonicalAttrBytes_Scalar()
    {
        byte[] data = _preflightAttrUtf8;
        long extra = 0;
        for (int i = 0; i < data.Length; i++)
        {
            extra += data[i] switch
            {
                (byte)'"' => 5,
                (byte)'&' or (byte)'\t' or (byte)'\n' or (byte)'\r' => 4,
                (byte)'<' => 3,
                _ => 0,
            };
        }
        return (long)data.Length + extra;
    }

    [Benchmark]
    public int Encoding_CountUtf16Chars_Simd() => XmlEncoding.CountUtf16Chars(_mixedUtf8);

    [Benchmark]
    public int Encoding_CountUtf16Chars_BclGetCharCount() => Encoding.UTF8.GetCharCount(_mixedUtf8);

    // --- XmlName ---

    [Benchmark]
    public bool XmlName_IsValidXmlChars_Simd() => XmlName.IsValidXmlChars(_plainAsciiChars);

    [Benchmark]
    public bool XmlName_IsValidXmlChars_Scalar()
    {
        ReadOnlySpan<char> value = _plainAsciiChars;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c is '\t' or '\n' or '\r' or >= ' ' and <= '\uD7FF' or >= '\uE000' and <= '\uFFFD')
                continue;
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }
            return false;
        }
        return true;
    }

    [Benchmark]
    public bool XmlName_IsValidName_Simd() => XmlName.IsValidName(_nameChars);

    [Benchmark]
    public bool XmlName_IsValidName_Scalar()
    {
        ReadOnlySpan<char> name = _nameChars;
        if (name.IsEmpty) return false;
        if (Rune.DecodeFromUtf16(name, out Rune first, out int offset) != OperationStatus.Done ||
            !XmlNameCharacters.IsStart(first.Value, fourthEdition: false))
            return false;
        while (offset < name.Length)
        {
            if (Rune.DecodeFromUtf16(name[offset..], out Rune next, out int c) != OperationStatus.Done ||
                !XmlNameCharacters.IsCharacter(next.Value, fourthEdition: false))
                return false;
            offset += c;
        }
        return true;
    }

    [Benchmark]
    public bool XmlName_IsValidNmToken_Simd() => XmlName.IsValidNmToken(_nameChars);

    [Benchmark]
    public bool XmlName_IsValidNmToken_Scalar()
    {
        ReadOnlySpan<char> token = _nameChars;
        if (token.IsEmpty) return false;
        int offset = 0;
        while (offset < token.Length)
        {
            if (Rune.DecodeFromUtf16(token[offset..], out Rune next, out int c) != OperationStatus.Done ||
                !XmlNameCharacters.IsCharacter(next.Value, fourthEdition: false))
                return false;
            offset += c;
        }
        return true;
    }

    // --- XmlWhitespace ---

    [Benchmark]
    public bool XmlWhitespace_IsAllXmlWhitespace_Bytes_Simd() =>
        XmlWhitespace.IsAllXmlWhitespace(_allWhitespaceUtf8);

    [Benchmark]
    public bool XmlWhitespace_IsAllXmlWhitespace_Bytes_Scalar()
    {
        byte[] bytes = _allWhitespaceUtf8;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] is not ((byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r'))
                return false;
        }
        return true;
    }

    [Benchmark]
    public int XmlWhitespace_RemoveChars_Simd() => XmlWhitespace.Remove(_wsChars, _wsCharDst);

    [Benchmark]
    public int XmlWhitespace_RemoveChars_Scalar()
    {
        char[] src = _wsChars;
        char[] dst = _wsCharDst;
        int written = 0;
        for (int i = 0; i < src.Length; i++)
        {
            char c = src[i];
            if (!XmlWhitespace.IsXmlWhitespace(c))
                dst[written++] = c;
        }
        return written;
    }

    [Benchmark]
    public string XmlWhitespace_Replace_Simd() => XmlWhitespace.Replace(_wsReplaceString);

    [Benchmark]
    public string XmlWhitespace_Replace_Scalar()
    {
        string value = _wsReplaceString;
        return string.Create(value.Length, value, static (dest, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                dest[i] = c is '\t' or '\n' or '\r' ? ' ' : c;
            }
        });
    }

    public static void Verify()
    {
        foreach (int len in new[] { 1, 8, 15, 16, 17, 24, 31, 32, 33, 64, 65, 256 })
        {
            var bench = new SimdKernelMicrobenchmarks { Length = len };
            bench.Setup();

            if (bench.Base64_WhitespaceCount_Simd() != bench.Base64_WhitespaceCount_BclCountAny())
                throw new InvalidOperationException($"WhitespaceCount mismatch at len={len}");
            if (bench.Base64_FindMarkup_Simd() != bench.Base64_FindMarkup_BclSearchValues())
                throw new InvalidOperationException($"FindMarkup mismatch at len={len}");

            int rmSimd = bench.Base64_RemoveSpacing_Simd();
            byte[] rmSimdCopy = bench._base64Dst.AsSpan(0, rmSimd).ToArray();
            int rmScalar = bench.Base64_RemoveSpacing_Scalar();
            if (rmSimd != rmScalar || !rmSimdCopy.AsSpan().SequenceEqual(bench._base64Dst.AsSpan(0, rmScalar)))
                throw new InvalidOperationException($"RemoveSpacing mismatch at len={len}");

            int crlfSimd = XmlBufferedScan.CountLineBreaks(bench._crlfChars, previousCr: false, out int colSimd);
            int crlfScalar = CountLineBreaksScalar(bench._crlfChars, previousCr: false, out int colScalar);
            if (bench.CharScan_CountCrLf_Simd() != bench.CharScan_CountCrLf_BclCount())
                throw new InvalidOperationException($"CountCrLf mismatch at len={len}");
            if (crlfSimd != crlfScalar || colSimd != colScalar)
                throw new InvalidOperationException($"BufferedScan.CountLineBreaks mismatch at len={len}");

            int validSimd = bench.CharScan_ValidPrefixLength_Simd();
            int validScalar = bench.CharScan_ValidPrefixLength_Scalar();
            if ((Vector128.IsHardwareAccelerated || Vector64.IsHardwareAccelerated) ? validSimd != validScalar : validSimd != 0)
                throw new InvalidOperationException($"ValidPrefixLength mismatch at len={len}");

            if (bench.ByteScan_HasNoForbiddenXmlBytes_Simd() != bench.ByteScan_HasNoForbiddenXmlBytes_Scalar() ||
                !bench.ByteScan_HasNoForbiddenXmlBytes_Simd())
                throw new InvalidOperationException($"HasNoForbiddenXmlBytes failed at len={len}");

            int narrowTextSimd = bench.AsciiWrite_ValidateAndNarrow_Simd();
            byte[] narrowTextSimdCopy = bench._narrowDst.AsSpan(0, narrowTextSimd).ToArray();
            int narrowTextBcl = bench.AsciiWrite_BclUtf8FromUtf16();
            if (len >= Vector128<byte>.Count
                ? (narrowTextSimd != narrowTextBcl || !narrowTextSimdCopy.AsSpan().SequenceEqual(bench._narrowDst.AsSpan(0, narrowTextBcl)))
                : narrowTextSimd != 0)
                throw new InvalidOperationException($"ValidateAndNarrowPlainText mismatch at len={len}");

            int narrowAttrSimd = bench.AsciiWrite_ValidateAndNarrowPlainAttribute_Simd();
            byte[] narrowAttrSimdCopy = bench._narrowDst.AsSpan(0, narrowAttrSimd).ToArray();
            int narrowAttrScalar = bench.AsciiWrite_ValidateAndNarrowPlainAttribute_Scalar();
            if (len >= Vector128<byte>.Count
                ? (narrowAttrSimd != narrowAttrScalar || !narrowAttrSimdCopy.AsSpan().SequenceEqual(bench._narrowDst.AsSpan(0, narrowAttrScalar)))
                : narrowAttrSimd != 0)
                throw new InvalidOperationException($"ValidateAndNarrowPlainAttribute mismatch at len={len}");

            // Also verify ValidateAndNarrowPlainAttribute stops cleanly at '"' / '&' / '<' / '>' across non-multiple offsets.
            if (len >= 20)
            {
                char[] attrWithStop = (char[])bench._plainAsciiChars.Clone();
                attrWithStop[len - 3] = '"';
                byte[] dstA = new byte[len];
                byte[] dstB = new byte[len];
                int stopSimd = XmlAsciiWrite.ValidateAndNarrowPlainAttribute(attrWithStop, dstA);
                int stopExpected = len - 3;
                Encoding.ASCII.GetBytes(attrWithStop.AsSpan(0, stopExpected), dstB);
                if (stopSimd != stopExpected || !dstA.AsSpan(0, stopSimd).SequenceEqual(dstB.AsSpan(0, stopExpected)))
                    throw new InvalidOperationException($"ValidateAndNarrowPlainAttribute stop-char mismatch at len={len}");
            }

            if (bench.EscapeScan_AttributeExpansion_Bytes_Simd() != bench.EscapeScan_AttributeExpansion_Bytes_Scalar() ||
                bench.EscapeScan_AttributeExpansion_Chars_Simd() != bench.EscapeScan_AttributeExpansion_Chars_Scalar() ||
                bench.EscapeScan_AttributeExpansion_Bytes_Simd() != bench.EscapeScan_AttributeExpansion_Chars_Simd())
                throw new InvalidOperationException($"AttributeExpansion mismatch at len={len}");

            int twoSimd = bench.Utf8Transcoder_TwoByte_Simd();
            byte[] twoSimdCopy = bench._transcodeDst.AsSpan(0, twoSimd).ToArray();
            int twoBcl = bench.Utf8Transcoder_TwoByte_BclUtf8FromUtf16();
            if (len >= 64
                ? (twoSimd != twoBcl || !twoSimdCopy.AsSpan().SequenceEqual(bench._transcodeDst.AsSpan(0, twoBcl)))
                : twoSimd != 0)
                throw new InvalidOperationException($"Utf8Transcoder_TwoByte mismatch at len={len}");

            int threeSimd = bench.Utf8Transcoder_ThreeByte_Simd();
            byte[] threeSimdCopy = bench._transcodeDst.AsSpan(0, threeSimd).ToArray();
            int threeBcl = bench.Utf8Transcoder_ThreeByte_BclUtf8FromUtf16();
            if (len >= 64
                ? (threeSimd != threeBcl || !threeSimdCopy.AsSpan().SequenceEqual(bench._transcodeDst.AsSpan(0, threeBcl)))
                : threeSimd != 0)
                throw new InvalidOperationException($"Utf8Transcoder_ThreeByte mismatch at len={len}");

            if (bench.BufferedScan_CountName_Simd() != bench.BufferedScan_CountName_Scalar())
                throw new InvalidOperationException($"BufferedScan.CountName mismatch at len={len}");
            if (bench.BufferedScan_CountHorizontalWhitespace_Simd() != bench.BufferedScan_CountHorizontalWhitespace_Scalar())
                throw new InvalidOperationException($"BufferedScan.CountHorizontalWhitespace mismatch at len={len}");
            if (bench.BufferedScan_CountHighText_Simd() != bench.BufferedScan_CountHighText_Scalar())
                throw new InvalidOperationException($"BufferedScan.CountHighText mismatch at len={len}");
            if (bench.BufferedScan_CountLiteral_Simd() != bench.BufferedScan_CountLiteral_Scalar())
                throw new InvalidOperationException($"BufferedScan.CountLiteral mismatch at len={len}");
            if (bench.BufferedScan_CountText_Simd() != bench.BufferedScan_CountText_Scalar())
                throw new InvalidOperationException($"BufferedScan.CountText mismatch at len={len}");
            if (bench.BufferedScan_CountTextWithClosingMarks_Simd() != bench.BufferedScan_CountTextWithClosingMarks_Scalar())
                throw new InvalidOperationException($"BufferedScan.CountTextWithClosingMarks mismatch at len={len}");

            int decSimd = bench.SingleByteDecoder_Win1252_Simd();
            char[] decSimdCopy = bench._cp1252Dst.AsSpan(0, decSimd).ToArray();
            int decBcl = bench.SingleByteDecoder_Win1252_BclGetChars();
            if (decSimd != decBcl || !decSimdCopy.AsSpan().SequenceEqual(bench._cp1252Dst.AsSpan(0, decBcl)))
                throw new InvalidOperationException($"SingleByteDecoder mismatch at len={len}");

            int pfTextSimd = XmlPreflightSimd.CountCharsAndCanonicalTextBytes(bench._preflightUtf8, out long pfTextCanonSimd);
            int pfTextScalar = CountCharsAndCanonicalTextScalar(bench._preflightUtf8, out long pfTextCanonScalar);
            if (pfTextSimd != pfTextScalar || pfTextCanonSimd != pfTextCanonScalar || pfTextSimd != len)
                throw new InvalidOperationException($"PreflightSimd Text mismatch at len={len}");

            int pfMixedTextSimd = XmlPreflightSimd.CountCharsAndCanonicalTextBytes(bench._mixedUtf8, out long pfMixedTextCanonSimd);
            int pfMixedTextScalar = CountCharsAndCanonicalTextScalar(bench._mixedUtf8, out long pfMixedTextCanonScalar);
            if (pfMixedTextSimd != pfMixedTextScalar || pfMixedTextCanonSimd != pfMixedTextCanonScalar)
                throw new InvalidOperationException($"PreflightSimd Mixed Text mismatch at len={len}");

            int pfAttrSimd = XmlPreflightSimd.CountCharsAndCanonicalAttributeValueBytes(bench._preflightAttrUtf8, out long pfAttrCanonSimd);
            int pfAttrScalar = CountCharsAndCanonicalAttrScalar(bench._preflightAttrUtf8, out long pfAttrCanonScalar);
            if (pfAttrSimd != pfAttrScalar || pfAttrCanonSimd != pfAttrCanonScalar)
                throw new InvalidOperationException($"PreflightSimd Attr mismatch at len={len}");

            int pfMixedAttrSimd = XmlPreflightSimd.CountCharsAndCanonicalAttributeValueBytes(bench._mixedUtf8, out long pfMixedAttrCanonSimd);
            int pfMixedAttrScalar = CountCharsAndCanonicalAttrScalar(bench._mixedUtf8, out long pfMixedAttrCanonScalar);
            if (pfMixedAttrSimd != pfMixedAttrScalar || pfMixedAttrCanonSimd != pfMixedAttrCanonScalar)
                throw new InvalidOperationException($"PreflightSimd Mixed Attr mismatch at len={len}");

            if (bench.PreflightSimd_CountCanonicalAttrBytes() != bench.PreflightSimd_CountCanonicalAttrBytes_Scalar())
                throw new InvalidOperationException($"PreflightSimd CountCanonicalAttributeValueBytes mismatch at len={len}");

            if (bench.Encoding_CountUtf16Chars_Simd() != bench.Encoding_CountUtf16Chars_BclGetCharCount())
                throw new InvalidOperationException($"XmlEncoding.CountUtf16Chars mismatch at len={len}");

            if (bench.XmlName_IsValidXmlChars_Simd() != bench.XmlName_IsValidXmlChars_Scalar() || !bench.XmlName_IsValidXmlChars_Simd())
                throw new InvalidOperationException($"XmlName.IsValidXmlChars mismatch at len={len}");
            if (bench.XmlName_IsValidName_Simd() != bench.XmlName_IsValidName_Scalar() || !bench.XmlName_IsValidName_Simd())
                throw new InvalidOperationException($"XmlName.IsValidName mismatch at len={len}");
            if (bench.XmlName_IsValidNmToken_Simd() != bench.XmlName_IsValidNmToken_Scalar() || !bench.XmlName_IsValidNmToken_Simd())
                throw new InvalidOperationException($"XmlName.IsValidNmToken mismatch at len={len}");

            if (bench.XmlWhitespace_IsAllXmlWhitespace_Bytes_Simd() != bench.XmlWhitespace_IsAllXmlWhitespace_Bytes_Scalar() ||
                !bench.XmlWhitespace_IsAllXmlWhitespace_Bytes_Simd())
                throw new InvalidOperationException($"XmlWhitespace.IsAllXmlWhitespace mismatch at len={len}");

            int wsRmSimd = bench.XmlWhitespace_RemoveChars_Simd();
            char[] wsRmSimdCopy = bench._wsCharDst.AsSpan(0, wsRmSimd).ToArray();
            int wsRmScalar = bench.XmlWhitespace_RemoveChars_Scalar();
            if (wsRmSimd != wsRmScalar || !wsRmSimdCopy.AsSpan().SequenceEqual(bench._wsCharDst.AsSpan(0, wsRmScalar)))
                throw new InvalidOperationException($"XmlWhitespace.RemoveChars mismatch at len={len}");

            if (!string.Equals(bench.XmlWhitespace_Replace_Simd(), bench.XmlWhitespace_Replace_Scalar(), StringComparison.Ordinal))
                throw new InvalidOperationException($"XmlWhitespace.Replace mismatch at len={len}");
        }
        Console.WriteLine("SimdKernelMicrobenchmarks verification passed.");
    }

    public static int Run(string[] args)
    {
        bool hasFilter = args.Any(static a =>
            string.Equals(a, "--filter", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "-f", StringComparison.OrdinalIgnoreCase));
        string[] effectiveArgs = hasFilter ? args : ["--filter", "*", .. args];
        var reports = BenchmarkSwitcher.FromTypes([typeof(SimdKernelMicrobenchmarks)])
            .Run(effectiveArgs).ToArray();
        return reports.Length > 0 && reports.All(s => !s.HasCriticalValidationErrors &&
            s.Reports.Any() && s.Reports.All(r => r.Success)) ? 0 : 1;
    }
}
#endif
