using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace CoreXml.Analyzers.Tests;

public sealed class BannedApiEnforcementTests
{
    [Fact]
    public async Task BannedSymbols_emits_RS0030_for_all_banned_categories_including_aliases_and_allows_safe_equivalents()
    {
        string repoRoot = FindRepoRoot();
        string bannedSymbolsPath = Path.Combine(repoRoot, "src", "BannedSymbols.txt");
        Assert.True(File.Exists(bannedSymbolsPath), $"Expected '{bannedSymbolsPath}' to exist.");

        ImmutableArray<DiagnosticAnalyzer> analyzers = LoadBannedApiAnalyzers();
        Assert.NotEmpty(analyzers);

        var additionalTexts = ImmutableArray.Create<AdditionalText>(
            new FileAdditionalText(bannedSymbolsPath));

        const string violatingSource = """
            using System;
            using System.Collections.Generic;
            using System.Numerics;
            using System.Runtime.CompilerServices;
            using System.Runtime.InteropServices;
            using System.Runtime.Intrinsics;
            using UnsafeAlias = System.Runtime.CompilerServices.Unsafe;

            internal static class ViolatingSample
            {
                internal static int TriggerBannedApis(Span<byte> span, ReadOnlySpan<byte> roSpan, List<int> list, Dictionary<string, int> dict)
                {
                    int x = 42;
                    int y = UnsafeAlias.As<int, int>(ref x);
                    byte[] uninit = GC.AllocateUninitializedArray<byte>(16);
                    CollectionsMarshal.SetCount(list, 0);
                    ref int nullRef = ref CollectionsMarshal.GetValueRefOrNullRef(dict, "k");
                    ref byte r0 = ref MemoryMarshal.GetReference(span);
                    ref byte r1 = ref MemoryMarshal.GetArrayDataReference(uninit);
                    Span<int> forged = MemoryMarshal.CreateSpan(ref x, 1);
                    int readVal = MemoryMarshal.Read<int>(roSpan);
                    IntPtr ptr = Marshal.AllocHGlobal(8);
                    Marshal.FreeHGlobal(ptr);
                    GCHandle handle = GCHandle.Alloc(uninit);
                    handle.Free();
                    Vector128<byte> v128 = Vector128.LoadUnsafe(ref r0);
                    v128.StoreUnsafe(ref r1);
                    Vector256<byte> v256 = Vector256.CreateScalarUnsafe((byte)1);
                    Vector512<byte> v512 = v256.ToVector512Unsafe();
                    Vector<byte> vn = Vector.LoadUnsafe(ref r0);
                    return y + forged.Length + readVal + v512.GetElement(0) + vn[0] + (Unsafe.IsNullRef(ref nullRef) ? 0 : 1);
                }
            }
            """;

        ImmutableArray<Diagnostic> violatingDiags = await AnalyzeAsync(violatingSource, analyzers, additionalTexts, allowUnsafe: false);
        Assert.DoesNotContain(violatingDiags, static d => string.Equals(d.Id, "RS0031", StringComparison.Ordinal));

        Diagnostic[] rs0030 = violatingDiags.Where(static d => string.Equals(d.Id, "RS0030", StringComparison.Ordinal)).ToArray();
        Assert.True(rs0030.Length >= 16, $"Expected at least 16 RS0030 diagnostics, got {rs0030.Length}:{Environment.NewLine}{string.Join(Environment.NewLine, rs0030)}");

        string joinedMessages = string.Join("\n", rs0030.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)));
        Assert.Contains("Unsafe", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("AllocateUninitializedArray", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("SetCount", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("GetValueRefOrNullRef", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("GetReference", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("GetArrayDataReference", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("CreateSpan", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("Marshal", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("GCHandle", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("LoadUnsafe", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("StoreUnsafe", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("CreateScalarUnsafe", joinedMessages, StringComparison.Ordinal);
        Assert.Contains("ToVector512Unsafe", joinedMessages, StringComparison.Ordinal);

        const string unsafeConstructsSource = """
            using System.Runtime.CompilerServices;
            using System.Runtime.InteropServices;

            internal static class UnsafeConstructsSample
            {
                [SkipLocalsInit]
                internal static unsafe void TriggerUnsafeBannedTypes()
                {
                    void* p = NativeMemory.Alloc(16);
                    NativeMemory.Free(p);
                }
            }
            """;

        // 1) With allowUnsafe: false (default across src/), CS0227 blocks unsafe/SkipLocalsInit at the compiler level.
        SyntaxTree unsafeTree = CSharpSyntaxTree.ParseText(unsafeConstructsSource, new CSharpParseOptions(LanguageVersion.Preview));
        var disallowUnsafeComp = CreateCompilation(unsafeTree, allowUnsafe: false);
        Assert.Contains(disallowUnsafeComp.GetDiagnostics(), static d => string.Equals(d.Id, "CS0227", StringComparison.Ordinal));

        // 2) Even if allowUnsafe were true, BannedSymbols.txt independently emits RS0030 for SkipLocalsInitAttribute and NativeMemory.
        ImmutableArray<Diagnostic> unsafeBannedDiags = await AnalyzeAsync(unsafeConstructsSource, analyzers, additionalTexts, allowUnsafe: true);
        string unsafeMessages = string.Join("\n", unsafeBannedDiags.Where(static d => string.Equals(d.Id, "RS0030", StringComparison.Ordinal))
            .Select(static d => d.GetMessage(CultureInfo.InvariantCulture)));
        Assert.Contains("SkipLocalsInitAttribute", unsafeMessages, StringComparison.Ordinal);
        Assert.Contains("NativeMemory", unsafeMessages, StringComparison.Ordinal);

        const string safeSource = """
            using System;
            using System.Buffers;
            using System.Buffers.Binary;
            using System.Collections.Generic;
            using System.Runtime.InteropServices;
            using System.Runtime.Intrinsics;

            internal static class SafeSample
            {
                internal static int UseApprovedSafeApis(ReadOnlySpan<byte> src, Span<byte> dst, Dictionary<string, int> dict)
                {
                    byte[] zeroed = new byte[32];
                    byte[] pooled = ArrayPool<byte>.Shared.Rent(32);
                    try
                    {
                        if (src.Length >= Vector128<byte>.Count && dst.Length >= Vector128<byte>.Count)
                        {
                            Vector128<byte> v = Vector128.Create(src);
                            v.CopyTo(dst);
                        }

                        ReadOnlySpan<ushort> shorts = MemoryMarshal.Cast<byte, ushort>(src);
                        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(shorts);
                        ref int count = ref CollectionsMarshal.GetValueRefOrAddDefault(dict, "ok", out _);
                        count++;
                        int le = bytes.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(bytes) : 0;
                        return zeroed.Length + le + count;
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(pooled, clearArray: true);
                    }
                }
            }
            """;

        ImmutableArray<Diagnostic> safeDiags = await AnalyzeAsync(safeSource, analyzers, additionalTexts, allowUnsafe: false);
        Assert.Empty(safeDiags.Where(static d => d.Id is "RS0030" or "RS0031"));
    }

    private static CSharpCompilation CreateCompilation(SyntaxTree tree, bool allowUnsafe)
    {
        string[] trustedPaths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        PortableExecutableReference[] references = trustedPaths
            .Distinct(StringComparer.Ordinal)
            .Select(static p => MetadataReference.CreateFromFile(p))
            .ToArray();

        return CSharpCompilation.Create(
            "BannedApiTestAssembly",
            [tree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: allowUnsafe));
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string source,
        ImmutableArray<DiagnosticAnalyzer> analyzers,
        ImmutableArray<AdditionalText> additionalTexts,
        bool allowUnsafe)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        CSharpCompilation compilation = CreateCompilation(tree, allowUnsafe);

        Diagnostic[] compilerErrors = compilation.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.Empty(compilerErrors);

        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            analyzers,
            new AnalyzerOptions(additionalTexts));
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    private static ImmutableArray<DiagnosticAnalyzer> LoadBannedApiAnalyzers()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "BannedApiAnalyzers");
        string baseDll = Path.Combine(dir, "Microsoft.CodeAnalysis.BannedApiAnalyzers.dll");
        string csharpDll = Path.Combine(dir, "Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll");
        Assert.True(File.Exists(baseDll), $"Missing analyzer binary '{baseDll}'.");
        Assert.True(File.Exists(csharpDll), $"Missing analyzer binary '{csharpDll}'.");

        _ = AssemblyLoadContext.Default.LoadFromAssemblyPath(baseDll);
        Assembly csharpAsm = AssemblyLoadContext.Default.LoadFromAssemblyPath(csharpDll);
        Type analyzerType = csharpAsm.GetType(
            "Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.CSharpSymbolIsBannedAnalyzer",
            throwOnError: true)!;
        var analyzer = (DiagnosticAnalyzer)Activator.CreateInstance(analyzerType)!;
        return [analyzer];
    }

    private static string FindRepoRoot()
    {
        string? envRoot = Environment.GetEnvironmentVariable("STX_XML_TEST_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot) &&
            File.Exists(Path.Combine(envRoot, "CoreXml.slnx")) &&
            Directory.Exists(Path.Combine(envRoot, "src")))
        {
            return envRoot;
        }

        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CoreXml.slnx")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing CoreXml.slnx.");
    }

    private sealed class FileAdditionalText(string path) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText? GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(File.ReadAllText(Path));
    }
}
