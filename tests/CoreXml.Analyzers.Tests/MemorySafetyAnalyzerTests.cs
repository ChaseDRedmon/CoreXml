using System.Collections.Immutable;
using CoreXml.InternalAnalyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Analyzers.Tests;

public sealed class MemorySafetyAnalyzerTests
{
    [Test]
    public async Task CXMS001_flags_omitted_and_constant_false_ArrayPool_returns_including_subclasses_and_aliases()
    {
        const string source = """
            using System;
            using System.Buffers;
            using BytePool = System.Buffers.ArrayPool<byte>;

            internal sealed class CustomPool : ArrayPool<byte>
            {
                public override byte[] Rent(int minimumLength) => new byte[minimumLength];
                public override void Return(byte[] array, bool clear = false) { }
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
        diags.Length.ShouldBe(14);
        diags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.ArrayPoolReturnMustClearId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });
    }

    [Test]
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

                internal static void Allowed(ArrayPool<int> pool, NonPoolHandle handle, bool zeroOnDispose)
                {
                    int[] a = ArrayPool<int>.Shared.Rent(16);
                    ArrayPool<int>.Shared.Return(a, clearArray: true);

                    int[] b = ArrayPool<int>.Shared.Rent(16);
                    ArrayPool<int>.Shared.Return(b, true);

                    int[] c = ArrayPool<int>.Shared.Rent(16);
                    ArrayPool<int>.Shared.Return(c, AlwaysClear);

                    int[] d = pool.Rent(16);
                    pool.Return(d, clearArray: zeroOnDispose);

                    int[] e = ArrayPool<int>.Shared.Rent(16);
                    ArrayPool<int>.Shared.Return(e, default(AlwaysClearFlag));

                    int[] f = ArrayPool<int>.Shared.Rent(16);
                    ArrayPool<int>.Shared.Return(f, (InvertedFlag)false);

                    byte[] sampleBytes = new byte[4];
                    handle.Return();
                    handle.Return(sampleBytes);
                    handle.Return(sampleBytes, false);
                    handle.Return(sampleBytes, clearArray: false);
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzeAsync(source);
        diags.ShouldBeEmpty();
    }

    [Test]
    public async Task CXMS001_rejects_raw_byte_and_char_ArrayPool_Return_even_with_clearArray_true_or_variable()
    {
        const string source = """
            using System.Buffers;

            internal static class DisallowedRawByteCharReturns
            {
                internal static void Trigger(ArrayPool<byte> bytePool, ArrayPool<char> charPool, bool zeroOnDispose)
                {
                    byte[] b1 = ArrayPool<byte>.Shared.Rent(16);
                    ArrayPool<byte>.Shared.Return(b1, clearArray: true);

                    byte[] b2 = bytePool.Rent(16);
                    bytePool.Return(b2, clearArray: zeroOnDispose);

                    char[] c1 = ArrayPool<char>.Shared.Rent(16);
                    ArrayPool<char>.Shared.Return(c1, clearArray: true);

                    char[] c2 = charPool.Rent(16);
                    charPool.Return(c2, clearArray: zeroOnDispose);
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzeAsync(source);
        diags.Length.ShouldBe(4);
        diags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.ArrayPoolReturnMustClearId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });
    }

    [Test]
    public async Task CXMS005_flags_undisposed_local_pooled_disposables_and_allows_using_finally_transfer_and_stream_ownership()
    {
        const string badSource = """
            using System;
            using System.IO;
            using CoreXml;

            internal static class BadPooledDisposables
            {
                internal static void MissingCandidateDispose(Stream dest)
                {
                    Utf8XmlStreamWriter? candidate = null;
                    try
                    {
                        candidate = new Utf8XmlStreamWriter(dest);
                    }
                    finally
                    {
                        // Missing candidate?.Dispose()
                    }
                }

                internal static void UndisposedLocal()
                {
                    var buf = new XmlPooledBufferWriter(64);
                    _ = buf.WrittenCount;
                }

                internal static void DiscardedCreation()
                {
                    new XmlPooledBufferWriter(64);
                }

                internal static void UndisposedWriter()
                {
                    using var buf = new XmlPooledBufferWriter(64);
                    var writer = new Utf8XmlWriter(buf);
                    writer.StartElement("a");
                    writer.EndElement();
                }

                internal static void LocalCreatedInsideLambdaWithoutFinally()
                {
                    Action a = () =>
                    {
                        var leaked = new XmlPooledBufferWriter(64);
                        leaked.Dispose(); // Not in finally or using
                    };
                    a();
                }
            }
            """;

        ImmutableArray<Diagnostic> badDiags = await AnalyzeAsync(badSource);
        badDiags.Length.ShouldBe(5);
        badDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.PooledDisposableMustBeDisposedId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });

        const string goodSource = """
            using System;
            using System.IO;
            using System.Threading.Tasks;
            using CoreXml;

            internal sealed class GoodPooledDisposables
            {
                private XmlPooledBufferWriter? _owned;

                internal static void UsingDeclaration()
                {
                    using var buf = new XmlPooledBufferWriter(64);
                    using var writer = new Utf8XmlWriter(buf);
                    writer.StartElement("ok");
                    writer.EndElement();
                }

                internal static async Task AwaitUsingAndFinallyDispose(Stream dest)
                {
                    await using var sw = new XmlStreamBufferWriter(dest);

                    Utf8XmlStreamWriter? candidate = null;
                    try
                    {
                        candidate = new Utf8XmlStreamWriter(dest);
                    }
                    finally
                    {
                        candidate?.Dispose();
                    }

                    await using (var configured = new XmlStreamBufferWriter(dest))
                    {
                        _ = configured.BufferedBytes;
                    }
                }

                internal static Stream TransferViaReadStream()
                {
                    var buf = new XmlPooledBufferWriter(64);
                    return buf.AsReadStream(leaveOpen: false);
                }

                internal static Stream TransferViaWriteStream()
                {
                    var buf = new XmlPooledBufferWriter(64);
                    return buf.AsWriteStream(leaveOpen: false);
                }

                internal static XmlPooledBufferWriter ReturnOwnership()
                {
                    var buf = new XmlPooledBufferWriter(64);
                    return buf;
                }

                internal void StoreInField()
                {
                    var buf = new XmlPooledBufferWriter(64);
                    _owned = buf;
                }

                internal static void OutParameter(out XmlPooledBufferWriter result)
                {
                    var buf = new XmlPooledBufferWriter(64);
                    result = buf;
                }

                internal static Action CapturedCleanupCallback()
                {
                    var buf = new XmlPooledBufferWriter(64);
                    return () => buf.Dispose();
                }
            }
            """;

        ImmutableArray<Diagnostic> goodDiags = await AnalyzeAsync(goodSource);
        goodDiags.ShouldBeEmpty();
    }

    [Test]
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
        badDiags.Length.ShouldBe(4);
        badDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.ForbiddenStackAllocId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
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
        safeDiags.ShouldBeEmpty();
    }

    [Test]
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
        diags.Length.ShouldBe(5);
        diags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.ZeroBuffersOnDisposeMustNotBeFalseId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });
    }

    [Test]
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
        diags.Length.ShouldBe(7);
        diags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.RegexMustSpecifyTimeoutId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });
    }

    [Test]
    public async Task CXMS001_allows_clearArray_false_only_inside_CoreXml_Internal_ZeroingArrayPool_after_ZeroMemory()
    {
        const string validSource = """
            using System.Buffers;
            using System.Security.Cryptography;

            namespace CoreXml.Internal;

            internal static class ZeroingArrayPool
            {
                public static void ReturnUnconditional(byte[] array, ArrayPool<byte> pool)
                {
                    if (array.Length > 0)
                        CryptographicOperations.ZeroMemory(array);
                    pool.Return(array, clearArray: false);
                }

                public static void ReturnConditional(byte[] array, ArrayPool<byte> pool, bool zeroBuffersOnDispose)
                {
                    if (zeroBuffersOnDispose && array.Length > 0)
                        CryptographicOperations.ZeroMemory(array);
                    pool.Return(array, clearArray: false);
                }
            }
            """;

        (await AnalyzeAsync(validSource, assemblyName: "CoreXml")).ShouldBeEmpty();

        // Wrong assembly name must still fail CXMS001 even with identical namespace/type/ZeroMemory call.
        ImmutableArray<Diagnostic> wrongAsmDiags = await AnalyzeAsync(validSource, assemblyName: "CoreXml.Saml2");
        wrongAsmDiags.Length.ShouldBe(2);
        wrongAsmDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.ArrayPoolReturnMustClearId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });

        const string invalidInHelperSource = """
            using System;
            using System.Buffers;
            using System.Security.Cryptography;

            namespace CoreXml.Internal
            {
            internal static class ZeroingArrayPool
            {
                public static void NoZeroMemory(byte[] array, ArrayPool<byte> pool)
                {
                    pool.Return(array, clearArray: false);
                }

                public static void ZeroMemoryAfterReturn(byte[] array, ArrayPool<byte> pool)
                {
                    pool.Return(array, clearArray: false);
                    CryptographicOperations.ZeroMemory(array);
                }

                public static void ZeroMemoryOnlyInLambda(byte[] array, ArrayPool<byte> pool)
                {
                    Action wipe = () => CryptographicOperations.ZeroMemory(array);
                    wipe();
                    pool.Return(array, clearArray: false);
                }

                public static void NonBytePool(char[] chars)
                {
                    CryptographicOperations.ZeroMemory(new byte[1]);
                    ArrayPool<char>.Shared.Return(chars, clearArray: false);
                }

                public static void OmittedClearArg(byte[] array, ArrayPool<byte> pool)
                {
                    CryptographicOperations.ZeroMemory(array);
                    pool.Return(array);
                }

                public static void DeadBranchIfFalse(byte[] array, ArrayPool<byte> pool)
                {
                    if (false)
                        CryptographicOperations.ZeroMemory(array);
                    pool.Return(array, clearArray: false);
                }

                public static void MutuallyExclusiveElse(byte[] array, ArrayPool<byte> pool, bool cond)
                {
                    if (cond)
                    {
                        CryptographicOperations.ZeroMemory(array);
                    }
                    else
                    {
                        pool.Return(array, clearArray: false);
                    }
                }

                public static void SkippedViaGoto(byte[] array, ArrayPool<byte> pool)
                {
                    goto skip;
                    CryptographicOperations.ZeroMemory(array);
                skip:
                    pool.Return(array, clearArray: false);
                }

                public static void WrongArgumentOnByteArray(byte[] array, byte[] other, ArrayPool<byte> pool)
                {
                    CryptographicOperations.ZeroMemory(other);
                    pool.Return(array, clearArray: false);
                }

                public static void ReturnInsideLambda(byte[] array, ArrayPool<byte> pool)
                {
                    CryptographicOperations.ZeroMemory(array);
                    Action returnLater = () => pool.Return(array, clearArray: false);
                    returnLater();
                }

                public static void ReturnInsideLocalFunction(byte[] array, ArrayPool<byte> pool)
                {
                    CryptographicOperations.ZeroMemory(array);
                    void ReturnLater() => pool.Return(array, clearArray: false);
                    ReturnLater();
                }

                public static void LabeledReturn(byte[] array, ArrayPool<byte> pool)
                {
                    CryptographicOperations.ZeroMemory(array);
                label:
                    pool.Return(array, clearArray: false);
                    if (false) goto label;
                }
            }

            internal static class Outer
            {
                internal static class ZeroingArrayPool
                {
                    public static void Nested(byte[] array, ArrayPool<byte> pool)
                    {
                        CryptographicOperations.ZeroMemory(array);
                        pool.Return(array, clearArray: false);
                    }
                }
            }

            }

            namespace CoreXml.Internal.Sub
            {
                internal static class ZeroingArrayPool
                {
                    public static void SubNamespace(byte[] array, ArrayPool<byte> pool)
                    {
                        CryptographicOperations.ZeroMemory(array);
                        pool.Return(array, clearArray: false);
                    }
                }
            }
            """;

        ImmutableArray<Diagnostic> invalidDiags = await AnalyzeAsync(invalidInHelperSource, assemblyName: "CoreXml");
        invalidDiags.Length.ShouldBe(14);
        invalidDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.ArrayPoolReturnMustClearId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });
    }

    [Test]
    public async Task CXMS001_allows_char_array_clearArray_false_only_inside_CoreXml_Internal_ZeroingArrayPool_with_full_MemoryMarshal_AsBytes()
    {
        const string validSource = """
            using System;
            using System.Buffers;
            using System.Runtime.InteropServices;
            using System.Security.Cryptography;

            namespace CoreXml.Internal;

            internal static class ZeroingArrayPool
            {
                public static void ReturnCharSpan(char[] array, ArrayPool<char> pool)
                {
                    if (array.Length > 0)
                        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(array.AsSpan()));
                    pool.Return(array, clearArray: false);
                }

                public static void ReturnCharDirect(char[] array, ArrayPool<char> pool)
                {
                    CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(array.AsSpan()));
                    pool.Return(array, clearArray: false);
                }
            }
            """;

        (await AnalyzeAsync(validSource, assemblyName: "CoreXml")).ShouldBeEmpty();

        // Wrong assembly must fail CXMS001.
        ImmutableArray<Diagnostic> wrongAsmDiags = await AnalyzeAsync(validSource, assemblyName: "CoreXml.Saml2");
        wrongAsmDiags.Length.ShouldBe(2);
        wrongAsmDiags.ShouldAllMatch(static d => d.Id.ShouldBe(MemorySafetyAnalyzer.ArrayPoolReturnMustClearId));

        // Partial slice or missing ZeroMemory or different symbol must fail CXMS001 even inside CoreXml.Internal.ZeroingArrayPool.
        const string invalidSource = """
            using System;
            using System.Buffers;
            using System.Runtime.InteropServices;
            using System.Security.Cryptography;

            namespace CoreXml.Internal;

            internal static class ZeroingArrayPool
            {
                public static void SlicedCharSpan(char[] array, ArrayPool<char> pool)
                {
                    if (array.Length > 0)
                        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(array.AsSpan(0, 1)));
                    pool.Return(array, clearArray: false);
                }

                public static void SlicedBytesRange(char[] array, ArrayPool<char> pool)
                {
                    if (array.Length > 0)
                        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(array.AsSpan())[..1]);
                    pool.Return(array, clearArray: false);
                }

                public static void SlicedNewSpan(char[] array, ArrayPool<char> pool)
                {
                    if (array.Length > 0)
                        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(new Span<char>(array, 0, 1)));
                    pool.Return(array, clearArray: false);
                }

                public static void WrongSymbol(char[] array, char[] other, ArrayPool<char> pool)
                {
                    if (array.Length > 0)
                        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(other.AsSpan()));
                    pool.Return(array, clearArray: false);
                }

                public static void NoZeroMemory(char[] array, ArrayPool<char> pool)
                {
                    pool.Return(array, clearArray: false);
                }
            }
            """;

        ImmutableArray<Diagnostic> invalidDiags = await AnalyzeAsync(invalidSource, assemblyName: "CoreXml");
        invalidDiags.Length.ShouldBe(5);
        invalidDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.ArrayPoolReturnMustClearId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string source,
        string assemblyName = "InternalMemorySafetyAnalyzerTests")
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [tree],
            CoreXml.TestSupport.RoslynTestReferences.Full,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        Diagnostic[] compilerErrors = compilation.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        compilerErrors.ShouldBeEmpty();

        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new MemorySafetyAnalyzer()));
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }
}
