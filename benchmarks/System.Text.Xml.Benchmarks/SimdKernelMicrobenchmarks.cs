#if !STX_PACKAGE_BENCH
using System.Buffers;
using System.Runtime.Intrinsics.X86;
using System.Text.Unicode;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Internal;
using System.Text.Xml.Internal.Reader;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;

namespace P4Performance;

/// <summary>
/// Isolated per-width BenchmarkDotNet microbenchmarks (P25.10 / #811) comparing
/// Scalar (<c>DOTNET_EnableHWIntrinsic=0</c>), <c>Vector128</c> (<c>DOTNET_EnableAVX2=0</c>),
/// and host default width (AVX2 on x64 AVX2, AVX-512 on AVX-512, AdvSimd on ARM64)
/// alongside highest-level .NET BCL equivalents across small and large spans.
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
        }

        if (Length > 0)
            _base64CleanWithTerminator[^1] = (byte)'<';
    }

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
    public int CharScan_CountCrLf_Simd() => XmlCharacterScan.CountCrLf(_crlfChars);

    [Benchmark]
    public int CharScan_CountCrLf_BclCount() => _crlfChars.AsSpan().Count("\r\n");

    [Benchmark]
    public int CharScan_ValidPrefixLength_Simd() => XmlCharacterScan.ValidPrefixLength(_plainAsciiChars);

    [Benchmark]
    public bool ByteScan_HasNoForbiddenXmlBytes_Simd() => XmlByteScan.HasNoForbiddenXmlBytes(_xmlUtf8Clean);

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
    public long EscapeScan_AttributeExpansion_Bytes_Simd() => XmlEscapeScan.AttributeExpansion(_attrUtf8);

    [Benchmark]
    public long EscapeScan_AttributeExpansion_Chars_Simd() => XmlEscapeScan.AttributeExpansion(_attrChars);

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

    [Benchmark]
    public int BufferedScan_CountLineBreaks_Simd() =>
        XmlBufferedScan.CountLineBreaks(_crlfChars, previousCr: false, out _);

    [Benchmark]
    public int BufferedScan_CountText_Simd() => XmlBufferedScan.CountText(_plainAsciiChars);

    [Benchmark]
    public int SingleByteDecoder_Win1252_Simd() =>
        XmlSingleByteDecoder.Decode(_cp1252Bytes, _cp1252Dst, windows1252: true);

    [Benchmark]
    public int SingleByteDecoder_Win1252_BclGetChars() =>
        XmlTranscodingReadStream.Windows1252.GetChars(_cp1252Bytes, _cp1252Dst);

    [Benchmark]
    public int PreflightSimd_CountCharsAndCanonicalText() =>
        XmlPreflightSimd.CountCharsAndCanonicalTextBytes(_preflightUtf8, out _);

    public static void Verify()
    {
        foreach (int len in new[] { 8, 24, 64, 256 })
        {
            var bench = new SimdKernelMicrobenchmarks { Length = len };
            bench.Setup();
            if (bench.Base64_WhitespaceCount_Simd() != bench.Base64_WhitespaceCount_BclCountAny())
                throw new InvalidOperationException($"WhitespaceCount mismatch at len={len}");
            if (bench.Base64_FindMarkup_Simd() != bench.Base64_FindMarkup_BclSearchValues())
                throw new InvalidOperationException($"FindMarkup mismatch at len={len}");
            if (bench.CharScan_CountCrLf_Simd() != bench.CharScan_CountCrLf_BclCount())
                throw new InvalidOperationException($"CountCrLf mismatch at len={len}");
            if (!bench.ByteScan_HasNoForbiddenXmlBytes_Simd())
                throw new InvalidOperationException($"HasNoForbiddenXmlBytes failed at len={len}");
            if (bench.EscapeScan_AttributeExpansion_Bytes_Simd() != bench.EscapeScan_AttributeExpansion_Chars_Simd())
                throw new InvalidOperationException($"AttributeExpansion mismatch at len={len}");
            if (bench.SingleByteDecoder_Win1252_Simd() != bench.SingleByteDecoder_Win1252_BclGetChars())
                throw new InvalidOperationException($"SingleByteDecoder mismatch at len={len}");
            if (bench.PreflightSimd_CountCharsAndCanonicalText() != len)
                throw new InvalidOperationException($"PreflightSimd mismatch at len={len}");
            _ = bench.Base64_RemoveSpacing_Simd();
            _ = bench.CharScan_ValidPrefixLength_Simd();
            _ = bench.AsciiWrite_ValidateAndNarrow_Simd();
            _ = bench.Utf8Transcoder_TwoByte_Simd();
            _ = bench.Utf8Transcoder_ThreeByte_Simd();
            _ = bench.BufferedScan_CountLineBreaks_Simd();
            _ = bench.BufferedScan_CountText_Simd();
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
