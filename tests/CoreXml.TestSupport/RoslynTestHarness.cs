using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace CoreXml.TestSupport;

/// <summary>
/// Shared Roslyn compilation, source-generator execution, and collectible assembly loading helpers.
/// Defaults to in-memory PE emission unless <c>STX_XML_ARCHIVE_TEST_IMAGES=1</c> is set.
/// </summary>
public static class RoslynTestHarness
{
    public static bool ArchiveImagesEnabled =>
        string.Equals(Environment.GetEnvironmentVariable("STX_XML_ARCHIVE_TEST_IMAGES"), "1", StringComparison.Ordinal);

    public static CSharpCompilation CreateCompilation(
        IEnumerable<string> sources,
        string? assemblyNamePrefix = null,
        IEnumerable<MetadataReference>? references = null,
        NullableContextOptions nullable = NullableContextOptions.Enable,
        LanguageVersion languageVersion = LanguageVersion.Latest,
        OptimizationLevel optimizationLevel = OptimizationLevel.Release,
        bool allowUnsafe = false)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(languageVersion);
        var trees = sources.Select((source, i) =>
            CSharpSyntaxTree.ParseText(source, parseOptions, path: $"input{i}.cs", encoding: Encoding.UTF8));

        return CSharpCompilation.Create(
            (assemblyNamePrefix ?? "CoreXmlTestAsm") + Guid.NewGuid().ToString("N"),
            trees,
            references ?? RoslynTestReferences.Full,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: optimizationLevel,
                allowUnsafe: allowUnsafe,
                nullableContextOptions: nullable));
    }

    public static (Compilation Output, GeneratorDriverRunResult Run) RunGenerator(Compilation input)
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out Compilation output, out _);
        return (output, driver.GetRunResult());
    }

    public static byte[] EmitToBytes(Compilation compilation, bool expectSuccess = true)
    {
        using var peStream = new MemoryStream();
        EmitResult result = compilation.Emit(peStream);
        if (expectSuccess && !result.Success)
        {
            string diagnostics = string.Join('\n', result.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error));
            throw new InvalidOperationException($"Roslyn emit failed unexpectedly:\n{diagnostics}");
        }
        return peStream.ToArray();
    }

    public static EmitResult EmitToFile(Compilation compilation, string outputPath, string? pdbPath = null)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(outputPath)) is { Length: > 0 } outputDir)
            Directory.CreateDirectory(outputDir);
        using var peStream = File.Create(outputPath);
        if (pdbPath is null)
            return compilation.Emit(peStream);

        if (Path.GetDirectoryName(Path.GetFullPath(pdbPath)) is { Length: > 0 } pdbDir)
            Directory.CreateDirectory(pdbDir);
        using var pdbStream = File.Create(pdbPath);
        return compilation.Emit(peStream, pdbStream);
    }

    public static ImmutableArray<Diagnostic> GetErrorDiagnostics(Compilation compilation) =>
        compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ToImmutableArray();

    public static AssemblyLoadContext CreateCollectibleContext(string name) => new(name, isCollectible: true);

    public static Assembly LoadFromBytes(AssemblyLoadContext alc, byte[] peBytes)
    {
        using var ms = new MemoryStream(peBytes, writable: false);
        return alc.LoadFromStream(ms);
    }
}
