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
    public async Task CXMS001_allows_clearArray_false_only_inside_CoreXml_XmlZeroingArrayPool_after_ZeroMemory()
    {
        const string validSource = """
            using System.Buffers;
            using System.Security.Cryptography;

            namespace CoreXml;

            internal static class XmlZeroingArrayPool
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

        // Legacy CoreXml.Internal.ZeroingArrayPool must no longer call ArrayPool.Return(..., clearArray: false) directly.
        const string legacyHelperDirectReturn = """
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
            }
            """;

        ImmutableArray<Diagnostic> legacyDiags = await AnalyzeAsync(legacyHelperDirectReturn, assemblyName: "CoreXml");
        legacyDiags.Length.ShouldBe(1);
        legacyDiags[0].Id.ShouldBe(MemorySafetyAnalyzer.ArrayPoolReturnMustClearId);
        legacyDiags[0].Severity.ShouldBe(DiagnosticSeverity.Error);

        const string invalidInHelperSource = """
            using System;
            using System.Buffers;
            using System.Security.Cryptography;

            namespace CoreXml
            {
            internal static class XmlZeroingArrayPool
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
                internal static class XmlZeroingArrayPool
                {
                    public static void Nested(byte[] array, ArrayPool<byte> pool)
                    {
                        CryptographicOperations.ZeroMemory(array);
                        pool.Return(array, clearArray: false);
                    }
                }
            }

            }

            namespace CoreXml.Sub
            {
                internal static class XmlZeroingArrayPool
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
    public async Task CXMS001_allows_char_array_clearArray_false_only_inside_CoreXml_XmlZeroingArrayPool_with_full_MemoryMarshal_AsBytes()
    {
        const string validSource = """
            using System;
            using System.Buffers;
            using System.Runtime.InteropServices;
            using System.Security.Cryptography;

            namespace CoreXml;

            internal static class XmlZeroingArrayPool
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

        // Partial slice or missing ZeroMemory or different symbol must fail CXMS001 even inside CoreXml.XmlZeroingArrayPool.
        const string invalidSource = """
            using System;
            using System.Buffers;
            using System.Runtime.InteropServices;
            using System.Security.Cryptography;

            namespace CoreXml;

            internal static class XmlZeroingArrayPool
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

    [Test]
    public async Task CXMS005_tracks_XmlZeroingMemoryPool_Rent_and_static_factory_helpers()
    {
        const string badSource = """
            using System;
            using System.Buffers;
            using CoreXml;

            internal static class PooledFactory
            {
                internal static XmlPooledBufferWriter CreateWriter() => new XmlPooledBufferWriter(64);
                internal static XmlPooledBufferWriter RentWriter() => new XmlPooledBufferWriter(64);
            }

            internal static class BadCallers
            {
                internal static void UndisposedRentLease()
                {
                    IMemoryOwner<byte> lease = XmlZeroingMemoryPool.Shared.Rent(32);
                    _ = lease.Memory.Length;
                }

                internal static void UndisposedFactoryResult()
                {
                    var w1 = PooledFactory.CreateWriter();
                    var w2 = PooledFactory.RentWriter();
                    _ = w1.WrittenCount + w2.WrittenCount;
                }
            }
            """;

        ImmutableArray<Diagnostic> badDiags = await AnalyzeAsync(badSource);
        badDiags.Length.ShouldBe(3);
        badDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.PooledDisposableMustBeDisposedId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });

        const string goodSource = """
            using System;
            using System.Buffers;
            using CoreXml;

            internal static class PooledFactory
            {
                internal static XmlPooledBufferWriter CreateWriter() => new XmlPooledBufferWriter(64);
            }

            internal static class GoodCallers
            {
                internal static void ProperlyDisposed()
                {
                    using IMemoryOwner<byte> lease = XmlZeroingMemoryPool.Shared.Rent(32);
                    using var w = PooledFactory.CreateWriter();
                    _ = lease.Memory.Length + w.WrittenCount;
                }
            }
            """;

        (await AnalyzeAsync(goodSource)).ShouldBeEmpty();
    }

    [Test]
    public async Task CXMS005_tracks_XmlEncryptedSpillBuffer_and_XmlMultipartWriter()
    {
        const string badSource = """
            using System.IO;
            using CoreXml;
            using CoreXml.Mtom;

            internal static class BadNewPrimitives
            {
                internal static void UndisposedSpillAndMultipart(Stream dest)
                {
                    var spill = new XmlEncryptedSpillBuffer(64, 1024);
                    _ = spill.Length;

                    var writer = new XmlMultipartWriter(dest);
                    _ = writer.Boundary;
                }
            }
            """;

        ImmutableArray<Diagnostic> badDiags = await AnalyzeAsync(badSource);
        badDiags.Length.ShouldBe(2);
        badDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.PooledDisposableMustBeDisposedId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });

        const string goodSource = """
            using System.IO;
            using System.Threading.Tasks;
            using CoreXml;
            using CoreXml.Mtom;

            internal static class GoodNewPrimitives
            {
                internal static async Task ProperlyDisposedAsync(Stream dest)
                {
                    await using var spill = new XmlEncryptedSpillBuffer(64, 1024);
                    using var writer = new XmlMultipartWriter(dest);
                    _ = spill.Length + writer.PartCount;
                }
            }
            """;

        (await AnalyzeAsync(goodSource)).ShouldBeEmpty();
    }

    [Test]
    public async Task CXMS006_flags_direct_mutable_field_in_pool_Return_and_allows_local_swap_or_readonly_field()
    {
        const string badSource = """
            using System.Buffers;
            using CoreXml;
            using CoreXml.Internal;

            internal sealed class BadPoolOwner
            {
                private byte[]? _bytes;
                private byte[]? _publicBytes;
                private int[]? _ints;

                internal void ReturnDirectly()
                {
                    if (_bytes is not null)
                    {
                        ZeroingArrayPool.Return(_bytes);
                        _bytes = null;
                    }

                    if (_publicBytes is not null)
                    {
                        XmlZeroingArrayPool.Return(_publicBytes);
                        _publicBytes = null;
                    }

                    if (_ints is not null)
                    {
                        ArrayPool<int>.Shared.Return(_ints, clearArray: true);
                        _ints = null;
                    }
                }
            }
            """;

        ImmutableArray<Diagnostic> badDiags = await AnalyzeAsync(badSource);
        badDiags.Length.ShouldBe(3);
        badDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.PoolReturnMustClearFieldFirstId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });

        const string goodSource = """
            using System.Buffers;
            using CoreXml;
            using CoreXml.Internal;

            internal sealed class GoodPoolOwner
            {
                private readonly int[] _fixed = ArrayPool<int>.Shared.Rent(8);
                private byte[]? _bytes;
                private byte[]? _publicBytes;
                private int[]? _ints;

                internal void ReturnSafely()
                {
                    byte[]? bytes = _bytes;
                    _bytes = null;
                    if (bytes is not null)
                        ZeroingArrayPool.Return(bytes);

                    byte[]? publicBytes = _publicBytes;
                    _publicBytes = null;
                    if (publicBytes is not null)
                        XmlZeroingArrayPool.Return(publicBytes);

                    int[]? ints = _ints;
                    _ints = null;
                    if (ints is not null)
                        ArrayPool<int>.Shared.Return(ints, clearArray: true);

                    ArrayPool<int>.Shared.Return(_fixed, clearArray: true);
                }
            }
            """;

        (await AnalyzeAsync(goodSource)).ShouldBeEmpty();
    }

    [Test]
    public async Task CXMS007_flags_IOException_catch_without_InvalidDataException_on_ZIP_or_deflate()
    {
        const string badSource = """
            using System;
            using System.IO;
            using System.IO.Compression;

            internal static class BadZipCatch
            {
                internal static void DirectIoCatch(Stream s)
                {
                    try
                    {
                        using var z = new DeflateStream(s, CompressionMode.Decompress, leaveOpen: true);
                        _ = z.ReadByte();
                    }
                    catch (IOException)
                    {
                    }
                }

                internal static void FilteredIoCatch(Stream s)
                {
                    try
                    {
                        using var z = new GZipStream(s, CompressionMode.Decompress, leaveOpen: true);
                        _ = z.ReadByte();
                    }
                    catch (IOException ex) when (ex.HResult != 0)
                    {
                    }
                }

                internal static void ExceptionFilterIoOnly(Stream s)
                {
                    try
                    {
                        using var a = new ZipArchive(s, ZipArchiveMode.Read, leaveOpen: true);
                        _ = a.Entries.Count;
                    }
                    catch (Exception ex) when (ex is IOException)
                    {
                    }
                }
            }
            """;

        ImmutableArray<Diagnostic> badDiags = await AnalyzeAsync(badSource);
        badDiags.Length.ShouldBe(3);
        badDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.CatchIoWithoutInvalidDataOnZipOrDeflateId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });

        const string goodSource = """
            using System;
            using System.IO;
            using System.IO.Compression;

            internal static class GoodZipCatch
            {
                internal static void CombinedFilter(Stream s)
                {
                    try
                    {
                        using var z = new DeflateStream(s, CompressionMode.Decompress, leaveOpen: true);
                        _ = z.ReadByte();
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException)
                    {
                    }
                }

                internal static void SeparateInvalidDataCatch(Stream s)
                {
                    try
                    {
                        using var z = new GZipStream(s, CompressionMode.Decompress, leaveOpen: true);
                        _ = z.ReadByte();
                    }
                    catch (IOException) { }
                    catch (InvalidDataException) { }
                }

                internal static void CatchAllException(Stream s)
                {
                    try
                    {
                        using var a = new ZipArchive(s, ZipArchiveMode.Read, leaveOpen: true);
                        _ = a.Entries.Count;
                    }
                    catch (Exception) { }
                }

                internal static void NonZipIoCatch(Stream s)
                {
                    try
                    {
                        _ = s.ReadByte();
                    }
                    catch (IOException) { }
                }
            }
            """;

        (await AnalyzeAsync(goodSource)).ShouldBeEmpty();
    }

    [Test]
    public async Task CXMS008_flags_unisolated_multi_field_Dispose_and_DisposeAsync_and_allows_nested_try_finally()
    {
        const string badSource = """
            using System;
            using System.IO;
            using System.Threading.Tasks;

            internal sealed class BadDisposer : IDisposable, IAsyncDisposable
            {
                private readonly MemoryStream _a = new();
                private readonly MemoryStream _b = new();

                public void Dispose()
                {
                    _a.Dispose();
                    _b.Dispose();
                }

                public async ValueTask DisposeAsync()
                {
                    await _a.DisposeAsync().ConfigureAwait(false);
                    await _b.DisposeAsync().ConfigureAwait(false);
                }
            }

            internal sealed class BadNullGuardedAndSwappedDisposer : IDisposable, IAsyncDisposable
            {
                private MemoryStream? _a = new();
                private MemoryStream? _b = new();

                public void Dispose()
                {
                    MemoryStream? a = _a;
                    _a = null;
                    MemoryStream? b = _b;
                    _b = null;
                    a?.Dispose();
                    b?.Dispose();
                }

                public async ValueTask DisposeAsync()
                {
                    if (_a is not null)
                    {
                        await _a.DisposeAsync().ConfigureAwait(false);
                        _a = null;
                    }
                    if (_b is not null)
                    {
                        await _b.DisposeAsync().ConfigureAwait(false);
                        _b = null;
                    }
                }
            }
            """;

        ImmutableArray<Diagnostic> badDiags = await AnalyzeAsync(badSource);
        badDiags.Length.ShouldBe(4);
        badDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.DisposeMustIsolateMultipleOwnedResourcesId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });

        const string goodSource = """
            using System;
            using System.IO;
            using System.Threading.Tasks;

            internal sealed class GoodDisposer : IDisposable, IAsyncDisposable
            {
                private readonly MemoryStream _a = new();
                private readonly MemoryStream _b = new();

                public void Dispose()
                {
                    try
                    {
                        _a.Dispose();
                    }
                    finally
                    {
                        _b.Dispose();
                    }
                }

                public async ValueTask DisposeAsync()
                {
                    try
                    {
                        await _a.DisposeAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        await _b.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
            """;

        (await AnalyzeAsync(goodSource)).ShouldBeEmpty();
    }

    [Test]
    public async Task CXMS009_flags_unguarded_dual_pooled_rentals_and_allows_try_using_and_sequential_return()
    {
        const string badSource = """
            using System.Buffers;
            using CoreXml.Internal;

            internal static class BadRentals
            {
                internal static void TwoLiveRentals()
                {
                    byte[] a = ArrayPool<byte>.Shared.Rent(16);
                    byte[] b = ArrayPool<byte>.Shared.Rent(32);
                    try
                    {
                        _ = a.Length + b.Length;
                    }
                    finally
                    {
                        ZeroingArrayPool.Return(a);
                        ZeroingArrayPool.Return(b);
                    }
                }

                internal static void MultiDeclaratorRentals()
                {
                    int[] x = ArrayPool<int>.Shared.Rent(8), y = ArrayPool<int>.Shared.Rent(16);
                    try
                    {
                        _ = x.Length + y.Length;
                    }
                    finally
                    {
                        ArrayPool<int>.Shared.Return(x, clearArray: true);
                        ArrayPool<int>.Shared.Return(y, clearArray: true);
                    }
                }

                internal static void InnerLocalFollowedByOuterTargetInsideTry()
                {
                    byte[]? b = null;
                    try
                    {
                        byte[] a = ArrayPool<byte>.Shared.Rent(16);
                        b = ArrayPool<byte>.Shared.Rent(32);
                        ZeroingArrayPool.Return(a);
                    }
                    finally
                    {
                        if (b is not null) ZeroingArrayPool.Return(b);
                    }
                }
            }
            """;

        ImmutableArray<Diagnostic> badDiags = await AnalyzeAsync(badSource);
        badDiags.Length.ShouldBe(3);
        badDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.DualPooledRentalMustBeGuardedId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });

        const string goodSource = """
            using System.Buffers;
            using CoreXml;
            using CoreXml.Internal;

            internal sealed class GoodRentals
            {
                private readonly byte[] _a;
                private readonly byte[] _b;

                internal GoodRentals()
                {
                    _a = ArrayPool<byte>.Shared.Rent(16);
                    _b = ArrayPool<byte>.Shared.Rent(32);
                }

                internal static void GuardedSecondRent()
                {
                    byte[] a = ArrayPool<byte>.Shared.Rent(16);
                    byte[]? b = null;
                    try
                    {
                        b = ArrayPool<byte>.Shared.Rent(32);
                        _ = a.Length + b.Length;
                    }
                    finally
                    {
                        try { XmlZeroingArrayPool.Return(a); }
                        finally { if (b is not null) XmlZeroingArrayPool.Return(b); }
                    }
                }

                internal static void UsingMemoryPoolRent()
                {
                    using var a = MemoryPool<byte>.Shared.Rent(16);
                    using var b = MemoryPool<byte>.Shared.Rent(32);
                    _ = a.Memory.Length + b.Memory.Length;
                }

                internal static void ReturnedBeforeSecondRent()
                {
                    byte[] a = ArrayPool<byte>.Shared.Rent(16);
                    ZeroingArrayPool.Return(a);
                    byte[] b = ArrayPool<byte>.Shared.Rent(32);
                    XmlZeroingArrayPool.Return(b);
                    byte[] c = ArrayPool<byte>.Shared.Rent(64);
                    XmlZeroingArrayPool.Return(c);
                }

                internal static void OuterDeclaredInsideTryFinally()
                {
                    byte[]? a = null;
                    byte[]? b = null;
                    try
                    {
                        a = ArrayPool<byte>.Shared.Rent(16);
                        b = ArrayPool<byte>.Shared.Rent(32);
                        _ = a.Length + b.Length;
                    }
                    finally
                    {
                        try { if (a is not null) ZeroingArrayPool.Return(a); }
                        finally { if (b is not null) ZeroingArrayPool.Return(b); }
                    }
                }
            }
            """;

        (await AnalyzeAsync(goodSource)).ShouldBeEmpty();
    }

    [Test]
    public async Task CXMS010_flags_exception_Message_interpolation_and_concatenation_in_throw_and_allows_PrivacySafe_guard()
    {
        const string badSource = """
            using System;
            using System.Globalization;

            internal static class BadThrows
            {
                internal static void Interpolated()
                {
                    try { throw new InvalidOperationException("raw"); }
                    catch (InvalidOperationException ex)
                    {
                        throw new FormatException($"Failed: {ex.Message}", ex);
                    }
                }

                internal static void StringCreateInterpolated()
                {
                    try { throw new InvalidOperationException("raw"); }
                    catch (InvalidOperationException ex)
                    {
                        throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"Failed: {ex.Message}"), ex);
                    }
                }

                internal static void Concatenated()
                {
                    try { throw new InvalidOperationException("raw"); }
                    catch (InvalidOperationException ex)
                    {
                        throw new FormatException("Failed: " + ex.Message, ex);
                    }
                }
            }
            """;

        ImmutableArray<Diagnostic> badDiags = await AnalyzeAsync(badSource);
        badDiags.Length.ShouldBe(3);
        badDiags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe(MemorySafetyAnalyzer.CatchMustNotInterpolateExceptionMessageInThrowId);
            d.Severity.ShouldBe(DiagnosticSeverity.Error);
        });

        const string goodSource = """
            using System;

            internal static class GoodThrows
            {
                internal static void Scrubbed()
                {
                    try { throw new InvalidOperationException("raw"); }
                    catch (InvalidOperationException ex)
                    {
                        throw new FormatException("Input could not be parsed.", ex);
                    }
                }

                internal static void PrivacySafeOptOut(bool privacySafe)
                {
                    try { throw new InvalidOperationException("raw"); }
                    catch (InvalidOperationException ex)
                    {
                        if (privacySafe)
                            throw new FormatException("Input could not be parsed.");
                        else
                            throw new FormatException($"Verbose diagnostic: {ex.Message}", ex);
                    }
                }

                internal static void PrivacySafeTernaryOptOut(bool privacySafeDiagnostics)
                {
                    try { throw new InvalidOperationException("raw"); }
                    catch (InvalidOperationException ex)
                    {
                        throw new FormatException(
                            privacySafeDiagnostics
                                ? "Input could not be parsed."
                                : $"Verbose diagnostic: {ex.Message}",
                            ex);
                    }
                }
            }
            """;

        (await AnalyzeAsync(goodSource)).ShouldBeEmpty();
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
