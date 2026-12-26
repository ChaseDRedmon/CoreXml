using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Xml;
using System.Xml.Linq;
using CoreXml.TestSupport;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Analyzers.Tests;

internal readonly record struct ExpectedDiagnostic(
    string Id,
    int? Line = null,
    int? Column = null,
    DiagnosticSeverity? Severity = null,
    string? MessageContains = null);

internal static class AnalyzerTestHarness
{
    private static readonly ImmutableArray<MetadataReference> s_bclReferences = BuildBclReferences();
    private static readonly MetadataReference s_stxCoreReference =
        MetadataReference.CreateFromFile(typeof(CoreXml.XmlSerializer).Assembly.Location);

    public static MetadataReference HttpXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.Http.XmlContent).Assembly.Location);

    public static MetadataReference AspNetCoreXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.AspNetCore.CoreXmlOptions).Assembly.Location);

    public static MetadataReference JsonXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.Json.XmlJsonTranscoder).Assembly.Location);

    public static MetadataReference JsonAspNetCoreXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.Json.AspNetCore.FhirDirectoryBridge).Assembly.Location);

    public static MetadataReference CryptographyXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.Cryptography.Utf8Canonicalizer).Assembly.Location);

    public static MetadataReference XPathXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.XPath.XmlXPathExpression).Assembly.Location);

    public static MetadataReference SchemaXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.Schema.XmlCompiledSchema).Assembly.Location);

    public static MetadataReference SchematronXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.Schematron.SchematronSchema).Assembly.Location);

    public static MetadataReference SvgSanitizerXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.Svg.Sanitizer.SvgSanitizer).Assembly.Location);

    public static MetadataReference TriviaXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.Trivia.XmlTriviaDocument).Assembly.Location);

    public static MetadataReference LocalizationXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.Localization.Xliff12Document).Assembly.Location);

#if NET11_0_OR_GREATER
    public static MetadataReference CompressionXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(CoreXml.Compression.ZstandardPipeReader).Assembly.Location);
#endif

    private static ImmutableArray<MetadataReference> BuildBclReferences()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ImmutableArray<MetadataReference>.Builder builder = ImmutableArray.CreateBuilder<MetadataReference>();

        foreach (MetadataReference reference in RoslynTestReferences.WithoutCore)
        {
            if (reference is not PortableExecutableReference { FilePath: { } rawPath } || !File.Exists(rawPath))
            {
                continue;
            }

            string fileName = Path.GetFileName(rawPath);
            if (fileName.StartsWith("CoreXml", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("xunit", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("nunit", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("Shouldly", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("Microsoft.Testing", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("Microsoft.TestPlatform", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("testhost", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (seen.Add(rawPath))
            {
                builder.Add(reference);
            }
        }

        // Ensure core XML & Pipelines BCL assemblies are always loaded and referenced.
        Type[] anchorTypes =
        [
            typeof(object),
            typeof(Console),
            typeof(Enumerable),
            typeof(PipeReader),
            typeof(XmlDocument),
            typeof(System.Xml.Serialization.XmlSerializer),
            typeof(XElement),
            typeof(DataContractSerializer),
        ];

        foreach (Type anchor in anchorTypes)
        {
            string location = anchor.Assembly.Location;
            if (!string.IsNullOrEmpty(location) && File.Exists(location) && seen.Add(location))
            {
                builder.Add(RoslynTestReferences.GetCachedFileReference(location));
            }
        }

        return builder.ToImmutable();
    }

    public static ImmutableArray<MetadataReference> GetReferences(
        bool includeSystemTextXml = true,
        IEnumerable<MetadataReference>? additionalReferences = null)
    {
        ImmutableArray<MetadataReference>.Builder builder = ImmutableArray.CreateBuilder<MetadataReference>();
        builder.AddRange(s_bclReferences);

        if (includeSystemTextXml)
        {
            builder.Add(s_stxCoreReference);
        }

        if (additionalReferences is not null)
        {
            builder.AddRange(additionalReferences);
        }

        return builder.ToImmutable();
    }

    public static CSharpCompilation CreateCompilation(
        string source,
        bool includeSystemTextXml = true,
        IEnumerable<MetadataReference>? additionalReferences = null,
        string assemblyName = "AnalyzerTestAssembly",
        IReadOnlyDictionary<string, ReportDiagnostic>? specificDiagnosticOptions = null)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "Test0.cs");

        CSharpCompilationOptions compilationOptions = new(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable);
        if (specificDiagnosticOptions is not null)
        {
            compilationOptions = compilationOptions.WithSpecificDiagnosticOptions(specificDiagnosticOptions);
        }

        return CSharpCompilation.Create(
            assemblyName,
            [syntaxTree],
            GetReferences(includeSystemTextXml, additionalReferences),
            compilationOptions);
    }

    public static async Task<ImmutableArray<Diagnostic>> GetAnalyzerDiagnosticsAsync<TAnalyzer>(
        string source,
        bool includeSystemTextXml = true,
        IEnumerable<MetadataReference>? additionalReferences = null,
        IReadOnlyDictionary<string, string>? globalOptions = null,
        bool assertNoCompilerErrors = true,
        IReadOnlyDictionary<string, ReportDiagnostic>? specificDiagnosticOptions = null)
        where TAnalyzer : DiagnosticAnalyzer, new()
    {
        CSharpCompilation compilation = CreateCompilation(
            source,
            includeSystemTextXml,
            additionalReferences,
            specificDiagnosticOptions: specificDiagnosticOptions);

        if (assertNoCompilerErrors)
        {
            AssertNoCompilerErrors(compilation);
        }

        var analyzer = new TAnalyzer();
        var options = globalOptions is not null
            ? new AnalyzerOptions([], new DictionaryAnalyzerConfigOptionsProvider(globalOptions))
            : null;

        CompilationWithAnalyzers compilationWithAnalyzers = compilation.WithAnalyzers([analyzer], options);
        ImmutableArray<Diagnostic> diagnostics = await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync().ConfigureAwait(false);
        return [.. diagnostics.OrderBy(static d => d.Location.SourceSpan.Start).ThenBy(static d => d.Id, StringComparer.Ordinal)];
    }

    public static async Task VerifyAnalyzerAsync<TAnalyzer>(
        string source,
        ExpectedDiagnostic[] expected,
        bool includeSystemTextXml = true,
        IEnumerable<MetadataReference>? additionalReferences = null,
        IReadOnlyDictionary<string, string>? globalOptions = null,
        bool assertNoCompilerErrors = true,
        IReadOnlyDictionary<string, ReportDiagnostic>? specificDiagnosticOptions = null)
        where TAnalyzer : DiagnosticAnalyzer, new()
    {
        ImmutableArray<Diagnostic> actual = await GetAnalyzerDiagnosticsAsync<TAnalyzer>(
            source,
            includeSystemTextXml,
            additionalReferences,
            globalOptions,
            assertNoCompilerErrors,
            specificDiagnosticOptions).ConfigureAwait(false);

        AssertDiagnosticsMatch(expected, actual);
    }

    public static async Task VerifyCodeFixAsync<TAnalyzer, TCodeFix>(
        string source,
        string expectedFixedSource,
        ExpectedDiagnostic[] expectedDiagnostics,
        string? equivalenceKey = null,
        bool includeSystemTextXml = true,
        IEnumerable<MetadataReference>? additionalReferences = null,
        IReadOnlyDictionary<string, string>? globalOptions = null,
        bool assertNoCompilerErrors = true,
        IReadOnlyDictionary<string, ReportDiagnostic>? specificDiagnosticOptions = null)
        where TAnalyzer : DiagnosticAnalyzer, new()
        where TCodeFix : CodeFixProvider, new()
    {
        using var workspace = new AdhocWorkspace();
        Document document = CreateDocument(workspace, source, includeSystemTextXml, additionalReferences, specificDiagnosticOptions);
        Compilation compilation = (await document.Project.GetCompilationAsync().ConfigureAwait(false))!;

        if (assertNoCompilerErrors)
        {
            AssertNoCompilerErrors(compilation);
        }

        var analyzer = new TAnalyzer();
        var analyzerOptions = globalOptions is not null
            ? new AnalyzerOptions([], new DictionaryAnalyzerConfigOptionsProvider(globalOptions))
            : null;
        ImmutableArray<Diagnostic> diagnostics = await compilation
            .WithAnalyzers([analyzer], analyzerOptions)
            .GetAnalyzerDiagnosticsAsync()
            .ConfigureAwait(false);

        diagnostics = [.. diagnostics.OrderBy(static d => d.Location.SourceSpan.Start).ThenBy(static d => d.Id, StringComparer.Ordinal)];
        AssertDiagnosticsMatch(expectedDiagnostics, diagnostics);

        var codeFixProvider = new TCodeFix();
        diagnostics.ShouldNotBeEmpty();
        Diagnostic targetDiagnostic = diagnostics.FirstOrDefault(d => codeFixProvider.FixableDiagnosticIds.Contains(d.Id, StringComparer.Ordinal)) ?? diagnostics[0];
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(
            document,
            targetDiagnostic,
            (action, _) => actions.Add(action),
            CancellationToken.None);

        await codeFixProvider.RegisterCodeFixesAsync(context).ConfigureAwait(false);

        CodeAction selectedAction = equivalenceKey is null
            ? actions.ShouldHaveSingleItem()
            : actions.Where(a => string.Equals(a.EquivalenceKey, equivalenceKey, StringComparison.Ordinal)).ShouldHaveSingleItem();

        ImmutableArray<CodeActionOperation> operations = await selectedAction.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        ApplyChangesOperation applyOp = operations.OfType<ApplyChangesOperation>().ShouldHaveSingleItem();
        Document updatedDocument = applyOp.ChangedSolution.GetDocument(document.Id)!;
        SourceText updatedText = await updatedDocument.GetTextAsync().ConfigureAwait(false);

        NormalizeLineEndings(updatedText.ToString()).ShouldBe(NormalizeLineEndings(expectedFixedSource));

        if (assertNoCompilerErrors)
        {
            Compilation updatedCompilation = (await updatedDocument.Project.GetCompilationAsync().ConfigureAwait(false))!;
            AssertNoCompilerErrors(updatedCompilation);
        }
    }

    public static async Task VerifyFixAllAsync<TAnalyzer, TCodeFix>(
        string source,
        string expectedFixedSource,
        ExpectedDiagnostic[] expectedDiagnostics,
        string? equivalenceKey = null,
        bool includeSystemTextXml = true,
        IEnumerable<MetadataReference>? additionalReferences = null,
        IReadOnlyDictionary<string, string>? globalOptions = null,
        bool assertNoCompilerErrors = true,
        IReadOnlyDictionary<string, ReportDiagnostic>? specificDiagnosticOptions = null)
        where TAnalyzer : DiagnosticAnalyzer, new()
        where TCodeFix : CodeFixProvider, new()
    {
        using var workspace = new AdhocWorkspace();
        Document document = CreateDocument(workspace, source, includeSystemTextXml, additionalReferences, specificDiagnosticOptions);
        Compilation compilation = (await document.Project.GetCompilationAsync().ConfigureAwait(false))!;

        if (assertNoCompilerErrors)
        {
            AssertNoCompilerErrors(compilation);
        }

        var analyzer = new TAnalyzer();
        var analyzerOptions = globalOptions is not null
            ? new AnalyzerOptions([], new DictionaryAnalyzerConfigOptionsProvider(globalOptions))
            : null;
        ImmutableArray<Diagnostic> diagnostics = await compilation
            .WithAnalyzers([analyzer], analyzerOptions)
            .GetAnalyzerDiagnosticsAsync()
            .ConfigureAwait(false);

        diagnostics = [.. diagnostics.OrderBy(static d => d.Location.SourceSpan.Start).ThenBy(static d => d.Id, StringComparer.Ordinal)];
        AssertDiagnosticsMatch(expectedDiagnostics, diagnostics);

        var codeFixProvider = new TCodeFix();
        FixAllProvider? fixAllProvider = codeFixProvider.GetFixAllProvider();
        fixAllProvider.ShouldNotBeNull();
        diagnostics.ShouldNotBeEmpty();

        string? resolvedEquivalenceKey = equivalenceKey;
        if (resolvedEquivalenceKey is null)
        {
            var discoveredActions = new List<CodeAction>();
            var probeContext = new CodeFixContext(
                document,
                diagnostics[0],
                (action, _) => discoveredActions.Add(action),
                CancellationToken.None);
            await codeFixProvider.RegisterCodeFixesAsync(probeContext).ConfigureAwait(false);
            resolvedEquivalenceKey = discoveredActions.ShouldHaveSingleItem().EquivalenceKey;
        }

        var diagnosticProvider = new StaticFixAllDiagnosticProvider(diagnostics);
        var fixAllContext = new FixAllContext(
            document,
            codeFixProvider,
            FixAllScope.Document,
            resolvedEquivalenceKey,
            codeFixProvider.FixableDiagnosticIds,
            diagnosticProvider,
            CancellationToken.None);

        CodeAction? fixAllAction = await fixAllProvider.GetFixAsync(fixAllContext).ConfigureAwait(false);
        fixAllAction.ShouldNotBeNull();

        ImmutableArray<CodeActionOperation> operations = await fixAllAction.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        ApplyChangesOperation applyOp = operations.OfType<ApplyChangesOperation>().ShouldHaveSingleItem();
        Document updatedDocument = applyOp.ChangedSolution.GetDocument(document.Id)!;
        SourceText updatedText = await updatedDocument.GetTextAsync().ConfigureAwait(false);

        NormalizeLineEndings(updatedText.ToString()).ShouldBe(NormalizeLineEndings(expectedFixedSource));

        if (assertNoCompilerErrors)
        {
            Compilation updatedCompilation = (await updatedDocument.Project.GetCompilationAsync().ConfigureAwait(false))!;
            AssertNoCompilerErrors(updatedCompilation);
        }
    }

    public static async Task VerifyGeneratorCodeFixAsync<TCodeFix>(
        string source,
        string expectedFixedSource,
        ExpectedDiagnostic[] expectedDiagnostics,
        string? equivalenceKey = null,
        IEnumerable<MetadataReference>? additionalReferences = null)
        where TCodeFix : CodeFixProvider, new()
    {
        using var workspace = new AdhocWorkspace();
        Document document = CreateDocument(workspace, source, includeSystemTextXml: true, additionalReferences);
        var compilation = (CSharpCompilation)(await document.Project.GetCompilationAsync().ConfigureAwait(false))!;

        var generator = new CoreXml.SourceGeneration.XmlSerializerGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            parseOptions: (CSharpParseOptions?)document.Project.ParseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out ImmutableArray<Diagnostic> diagnostics);

        diagnostics = [.. diagnostics.OrderBy(static d => d.Location.SourceSpan.Start).ThenBy(static d => d.Id, StringComparer.Ordinal)];
        AssertDiagnosticsMatch(expectedDiagnostics, diagnostics);
        diagnostics.ShouldNotBeEmpty();

        var codeFixProvider = new TCodeFix();
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(
            document,
            diagnostics[0],
            (action, _) => actions.Add(action),
            CancellationToken.None);

        await codeFixProvider.RegisterCodeFixesAsync(context).ConfigureAwait(false);

        CodeAction selectedAction = equivalenceKey is null
            ? actions.ShouldHaveSingleItem()
            : actions.Where(a => string.Equals(a.EquivalenceKey, equivalenceKey, StringComparison.Ordinal)).ShouldHaveSingleItem();

        ImmutableArray<CodeActionOperation> operations = await selectedAction.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        ApplyChangesOperation applyOp = operations.OfType<ApplyChangesOperation>().ShouldHaveSingleItem();
        Document updatedDocument = applyOp.ChangedSolution.GetDocument(document.Id)!;
        SourceText updatedText = await updatedDocument.GetTextAsync().ConfigureAwait(false);

        NormalizeLineEndings(updatedText.ToString()).ShouldBe(NormalizeLineEndings(expectedFixedSource));
    }

    private static Document CreateDocument(
        AdhocWorkspace workspace,
        string source,
        bool includeSystemTextXml,
        IEnumerable<MetadataReference>? additionalReferences,
        IReadOnlyDictionary<string, ReportDiagnostic>? specificDiagnosticOptions = null)
    {
        CSharpCompilationOptions compilationOptions = new(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable);
        if (specificDiagnosticOptions is not null)
        {
            compilationOptions = compilationOptions.WithSpecificDiagnosticOptions(specificDiagnosticOptions);
        }

        var projectId = ProjectId.CreateNewId();
        var projectInfo = ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            "AnalyzerTestProject",
            "AnalyzerTestAssembly",
            LanguageNames.CSharp,
            compilationOptions: compilationOptions,
            parseOptions: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview),
            metadataReferences: GetReferences(includeSystemTextXml, additionalReferences));

        workspace.AddProject(projectInfo);
        return workspace.AddDocument(projectId, "Test0.cs", SourceText.From(source));
    }

    private static void AssertNoCompilerErrors(Compilation compilation)
    {
        Diagnostic[] errors = [.. compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error)];
        if (errors.Length > 0)
        {
            string formatted = string.Join(Environment.NewLine, errors.Select(static e => e.ToString()));
            NUnit.Framework.Assert.Fail($"Unexpected compiler errors in test compilation:{Environment.NewLine}{formatted}");
        }
    }

    private static void AssertDiagnosticsMatch(ExpectedDiagnostic[] expected, ImmutableArray<Diagnostic> actual)
    {
        if (expected.Length != actual.Length)
        {
            string actualList = actual.Length == 0
                ? "<none>"
                : string.Join(Environment.NewLine, actual.Select(static d => FormatDiagnostic(d)));
            string expectedList = expected.Length == 0
                ? "<none>"
                : string.Join(Environment.NewLine, expected.Select(static e => $"{e.Id}@{e.Line}:{e.Column}"));
            NUnit.Framework.Assert.Fail($"Diagnostic count mismatch. Expected {expected.Length}, got {actual.Length}.{Environment.NewLine}Expected:{Environment.NewLine}{expectedList}{Environment.NewLine}Actual:{Environment.NewLine}{actualList}");
        }

        for (int i = 0; i < expected.Length; i++)
        {
            ExpectedDiagnostic exp = expected[i];
            Diagnostic act = actual[i];
            act.Id.ShouldBe(exp.Id);

            if (exp.Severity.HasValue)
            {
                act.Severity.ShouldBe(exp.Severity.Value);
            }

            if (exp.Line.HasValue || exp.Column.HasValue)
            {
                FileLinePositionSpan span = act.Location.GetLineSpan();
                if (exp.Line.HasValue)
                {
                    (span.StartLinePosition.Line + 1).ShouldBe(exp.Line.Value);
                }

                if (exp.Column.HasValue)
                {
                    (span.StartLinePosition.Character + 1).ShouldBe(exp.Column.Value);
                }
            }

            if (exp.MessageContains is not null)
            {
                act.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldContain(exp.MessageContains,Case.Sensitive);
            }
        }
    }

    private static string FormatDiagnostic(Diagnostic diagnostic)
    {
        FileLinePositionSpan span = diagnostic.Location.GetLineSpan();
        return $"{diagnostic.Id} ({diagnostic.Severity}) at ({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): {diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}";
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private sealed class DictionaryAnalyzerConfigOptionsProvider(IReadOnlyDictionary<string, string> globalValues) : AnalyzerConfigOptionsProvider
    {
        private readonly DictionaryAnalyzerConfigOptions _global = new(new Dictionary<string, string>(globalValues, StringComparer.OrdinalIgnoreCase));
        private readonly DictionaryAnalyzerConfigOptions _empty = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

        public override AnalyzerConfigOptions GlobalOptions => _global;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _empty;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _empty;
    }

    private sealed class DictionaryAnalyzerConfigOptions(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
            values.TryGetValue(key, out value);
    }

    private sealed class StaticFixAllDiagnosticProvider(ImmutableArray<Diagnostic> diagnostics) : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>([]);
    }
}
