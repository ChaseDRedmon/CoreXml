using System.Collections.Immutable;
using CoreXml.InternalAnalyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace CoreXml.Analyzers.Tests;

public sealed class MemorySafetyAnalyzerTests
{
    [Fact]
    public async Task CXMS001_flags_omitted_and_constant_false_ArrayPool_returns_including_subclasses_and_aliases()
    {
        const string source = """
            using System;
            using System.Buffers;
            using BytePool = System.Buffers.ArrayPool<byte>;

            internal sealed class CustomPool : ArrayPool<byte>
            {
                public override byte[] Rent(int minimumLength) => ArrayPool<byte>.Shared.Rent(minimumLength);
                public override void Return(byte[] array, bool clear = false) => ArrayPool<byte>.Shared.Return(array, clearArray: true);
            }

            internal static class BadReturns
            {
                private const bool ClearFalse = false;

                internal static void Trigger(ArrayPool<char> genericPool, CustomPool customPool)
                {
                    byte[] a = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(a);

                    byte[] b = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(b, false);

                    byte[] c = BytePool.Shared.Rent(16);
                    BytePool.Shared.Return(c, clearArray: false);

                    byte[] d = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(d, ClearFalse);

                    byte[] e = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(e, !true);

                    byte[] f = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(f, default);

                    byte[] f2 = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(f2, default(bool));

                    byte[] f3 = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(f3, (false));

                    byte[] f4 = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(f4, new bool());

                    byte[] f5 = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(f5, new());

                    byte[] f6 = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(clearArray: false, array: f6);

                    char[] g = genericPool.Rent(16);
                    genericPool.Return(g);

                    byte[] h = customPool.Rent(16);
                    customPool.Return(h);

                    byte[] i = customPool.Rent(16);
                    customPool.Return(i, clear: false);
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzeAsync(source);
        Assert.Equal(14, diags.Length);
        Assert.All(diags, static d =>
        {
            Assert.Equal(MemorySafetyAnalyzer.ArrayPoolReturnMustClearId, d.Id);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        });
    }

    [Fact]
    public async Task CXMS001_allows_clearArray_true_configurable_flags_user_defined_bool_operators_and_unrelated_Return_methods()
    {
        const string source = """
            using System.Buffers;

            internal readonly struct AlwaysClearFlag
            {
                public static implicit operator bool(AlwaysClearFlag _) => true;
            }

            internal readonly struct InvertedFlag
            {
                private readonly bool _value;
                public InvertedFlag(bool value) => _value = value;
                public static implicit operator InvertedFlag(bool value) => new(value);
                public static implicit operator bool(InvertedFlag flag) => !flag._value;
            }

            internal sealed class NonPoolHandle
            {
                public void Return() { }
                public void Return(byte[] array) { }
                public void Return(byte[] array, bool clearArray = false) { }
            }

            internal static class GoodReturns
            {
                private const bool AlwaysClear = true;

                internal static void Allowed(ArrayPool<byte> pool, NonPoolHandle handle, bool zeroOnDispose)
                {
                    byte[] a = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(a, clearArray: true);

                    byte[] b = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(b, true);

                    byte[] c = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(c, AlwaysClear);

                    byte[] d = pool.Rent(16);
                    pool.Return(d, clearArray: zeroOnDispose);

                    byte[] e = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(e, default(AlwaysClearFlag));

                    byte[] f = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(f, (InvertedFlag)false);

                    handle.Return();
                    handle.Return(a);
                    handle.Return(a, false);
                    handle.Return(a, clearArray: false);
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzeAsync(source);
        Assert.Empty(diags);
    }

    [Fact]
    public async Task CXMS002_flags_explicit_implicit_and_nested_stackalloc_and_allows_inline_array_buffers()
    {
        const string badSource = """
            using System;

            internal static class StackAllocSample
            {
                internal static int Trigger(bool flag)
                {
                    Span<byte> explicitBuf = stackalloc byte[32];
                    Span<int> implicitBuf = stackalloc[] { 1, 2, 3 };
                    Span<byte> ternaryBuf = flag ? stackalloc byte[8] : explicitBuf;
                    Func<int> lambda = () =>
                    {
                        Span<char> nested = stackalloc char[4];
                        return nested.Length;
                    };
                    return explicitBuf.Length + implicitBuf.Length + ternaryBuf.Length + lambda();
                }
            }
            """;

        ImmutableArray<Diagnostic> badDiags = await AnalyzeAsync(badSource);
        Assert.Equal(4, badDiags.Length);
        Assert.All(badDiags, static d =>
        {
            Assert.Equal(MemorySafetyAnalyzer.ForbiddenStackAllocId, d.Id);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        });

        const string safeSource = """
            using System;
            using System.Runtime.CompilerServices;

            internal static class InlineArraySample
            {
                [InlineArray(32)]
                private struct Buffer32 { private byte _e0; }

                internal static int Safe()
                {
                    Buffer32 buf = default;
                    Span<byte> span = buf;
                    return span.Length;
                }
            }
            """;

        ImmutableArray<Diagnostic> safeDiags = await AnalyzeAsync(safeSource);
        Assert.Empty(safeDiags);
    }

    [Fact]
    public async Task CXMS003_flags_constant_false_zeroBuffersOnDispose_and_allows_default_true_or_variable()
    {
        const string source = """
            internal sealed class PooledThing
            {
                public PooledThing(int capacity = 16, bool zeroBuffersOnDispose = true) { }
                public void Configure(bool zeroBuffersOnDispose = true) { }
            }

            internal static class Samples
            {
                private const bool DisableZeroing = false;

                internal static void Trigger(bool callerChoice)
                {
                    var a = new PooledThing(16, false);
                    var b = new PooledThing(zeroBuffersOnDispose: DisableZeroing);
                    var c = new PooledThing(zeroBuffersOnDispose: default);
                    a.Configure(false);
                    b.Configure(zeroBuffersOnDispose: !true);

                    // Allowed: omitted default, explicit true, or forwarded non-constant bool
                    var ok1 = new PooledThing();
                    var ok2 = new PooledThing(32, zeroBuffersOnDispose: true);
                    var ok3 = new PooledThing(32, zeroBuffersOnDispose: callerChoice);
                    ok1.Configure();
                    ok2.Configure(true);
                    ok3.Configure(callerChoice);
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzeAsync(source);
        Assert.Equal(5, diags.Length);
        Assert.All(diags, static d =>
        {
            Assert.Equal(MemorySafetyAnalyzer.ZeroBuffersOnDisposeMustNotBeFalseId, d.Id);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        });
    }

    [Fact]
    public async Task CXMS004_flags_Regex_constructors_and_static_methods_without_TimeSpan_timeout()
    {
        const string source = """
            using System;
            using System.Text.RegularExpressions;

            internal static class RegexSamples
            {
                internal static void Trigger()
                {
                    var r1 = new Regex("abc");
                    var r2 = new Regex("abc", RegexOptions.CultureInvariant);
                    _ = Regex.IsMatch("abc", "a");
                    _ = Regex.Match("abc", "a", RegexOptions.CultureInvariant);
                    _ = Regex.Matches("abc", "a");
                    _ = Regex.Replace("abc", "a", "b");
                    _ = Regex.Split("a,b", ",");

                    // Allowed: explicit TimeSpan match timeout
                    var ok = new Regex("abc", RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));
                    _ = ok.IsMatch("abc");
                    _ = Regex.IsMatch("abc", "a", RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));
                    _ = Regex.Match("abc", "a", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                    _ = Regex.Matches("abc", "a", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                    _ = Regex.Replace("abc", "a", "b", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                    _ = Regex.Split("a,b", ",", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzeAsync(source);
        Assert.Equal(7, diags.Length);
        Assert.All(diags, static d =>
        {
            Assert.Equal(MemorySafetyAnalyzer.RegexMustSpecifyTimeoutId, d.Id);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        });
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        string[] trustedPaths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        PortableExecutableReference[] references = trustedPaths
            .Distinct(StringComparer.Ordinal)
            .Select(static p => MetadataReference.CreateFromFile(p))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            "InternalMemorySafetyAnalyzerTests",
            [tree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        Diagnostic[] compilerErrors = compilation.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.Empty(compilerErrors);

        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new MemorySafetyAnalyzer()));
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }
}
