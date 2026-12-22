using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests;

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
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.XmlSerializer).Assembly.Location);

    public static MetadataReference HttpXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Net.Http.Xml.XmlContent).Assembly.Location);

    public static MetadataReference AspNetCoreXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.AspNetCore.SystemTextXmlOptions).Assembly.Location);

    public static MetadataReference JsonXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.Json.XmlJsonTranscoder).Assembly.Location);

    public static MetadataReference JsonAspNetCoreXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.Json.AspNetCore.FhirDirectoryBridge).Assembly.Location);

    public static MetadataReference CryptographyXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.Cryptography.Utf8Canonicalizer).Assembly.Location);

    public static MetadataReference XPathXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.XPath.XmlXPathExpression).Assembly.Location);

    public static MetadataReference SchemaXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.Schema.XmlCompiledSchema).Assembly.Location);

    public static MetadataReference SchematronXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.Schematron.SchematronSchema).Assembly.Location);

    public static MetadataReference SvgSanitizerXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.Svg.Sanitizer.SvgSanitizer).Assembly.Location);

    public static MetadataReference TriviaXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.Trivia.XmlTriviaDocument).Assembly.Location);

    public static MetadataReference LocalizationXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.Localization.Xliff12Document).Assembly.Location);

#if NET11_0_OR_GREATER
    public static MetadataReference CompressionXmlReference { get; } =
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.Compression.ZstandardPipeReader).Assembly.Location);
#endif

    private static ImmutableArray<MetadataReference> BuildBclReferences()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (string rawPath in tpa.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
                {
                    continue;
                }

                string fileName = Path.GetFileName(rawPath);
                if (fileName.StartsWith("System.Text.Xml", StringComparison.OrdinalIgnoreCase)
                    || fileName.StartsWith("System.Net.Http.Xml", StringComparison.OrdinalIgnoreCase)
                    || fileName.StartsWith("xunit", StringComparison.OrdinalIgnoreCase)
                    || fileName.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase)
                    || fileName.StartsWith("Microsoft.TestPlatform", StringComparison.OrdinalIgnoreCase)
                    || fileName.StartsWith("testhost", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                paths.Add(rawPath);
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
            if (!string.IsNullOrEmpty(location) && File.Exists(location))
            {
                paths.Add(location);
            }
        }

        return [.. paths.Select(static p => (MetadataReference)MetadataReference.CreateFromFile(p))];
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
        Assert.NotEmpty(diagnostics);
        Diagnostic targetDiagnostic = diagnostics.FirstOrDefault(d => codeFixProvider.FixableDiagnosticIds.Contains(d.Id, StringComparer.Ordinal)) ?? diagnostics[0];
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(
            document,
            targetDiagnostic,
            (action, _) => actions.Add(action),
            CancellationToken.None);

        await codeFixProvider.RegisterCodeFixesAsync(context).ConfigureAwait(false);

        CodeAction selectedAction = equivalenceKey is null
            ? Assert.Single(actions)
            : Assert.Single(actions, a => string.Equals(a.EquivalenceKey, equivalenceKey, StringComparison.Ordinal));

        ImmutableArray<CodeActionOperation> operations = await selectedAction.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        ApplyChangesOperation applyOp = Assert.Single(operations.OfType<ApplyChangesOperation>());
        Document updatedDocument = applyOp.ChangedSolution.GetDocument(document.Id)!;
        SourceText updatedText = await updatedDocument.GetTextAsync().ConfigureAwait(false);

        Assert.Equal(NormalizeLineEndings(expectedFixedSource), NormalizeLineEndings(updatedText.ToString()));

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
        Assert.NotNull(fixAllProvider);
        Assert.NotEmpty(diagnostics);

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
            resolvedEquivalenceKey = Assert.Single(discoveredActions).EquivalenceKey;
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
        Assert.NotNull(fixAllAction);

        ImmutableArray<CodeActionOperation> operations = await fixAllAction.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        ApplyChangesOperation applyOp = Assert.Single(operations.OfType<ApplyChangesOperation>());
        Document updatedDocument = applyOp.ChangedSolution.GetDocument(document.Id)!;
        SourceText updatedText = await updatedDocument.GetTextAsync().ConfigureAwait(false);

        Assert.Equal(NormalizeLineEndings(expectedFixedSource), NormalizeLineEndings(updatedText.ToString()));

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

        var generator = new System.Text.Xml.SourceGeneration.XmlSerializerGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            parseOptions: (CSharpParseOptions?)document.Project.ParseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out ImmutableArray<Diagnostic> diagnostics);

        diagnostics = [.. diagnostics.OrderBy(static d => d.Location.SourceSpan.Start).ThenBy(static d => d.Id, StringComparer.Ordinal)];
        AssertDiagnosticsMatch(expectedDiagnostics, diagnostics);
        Assert.NotEmpty(diagnostics);

        var codeFixProvider = new TCodeFix();
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(
            document,
            diagnostics[0],
            (action, _) => actions.Add(action),
            CancellationToken.None);

        await codeFixProvider.RegisterCodeFixesAsync(context).ConfigureAwait(false);

        CodeAction selectedAction = equivalenceKey is null
            ? Assert.Single(actions)
            : Assert.Single(actions, a => string.Equals(a.EquivalenceKey, equivalenceKey, StringComparison.Ordinal));

        ImmutableArray<CodeActionOperation> operations = await selectedAction.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        ApplyChangesOperation applyOp = Assert.Single(operations.OfType<ApplyChangesOperation>());
        Document updatedDocument = applyOp.ChangedSolution.GetDocument(document.Id)!;
        SourceText updatedText = await updatedDocument.GetTextAsync().ConfigureAwait(false);

        Assert.Equal(NormalizeLineEndings(expectedFixedSource), NormalizeLineEndings(updatedText.ToString()));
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
            Assert.Fail($"Unexpected compiler errors in test compilation:{Environment.NewLine}{formatted}");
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
            Assert.Fail($"Diagnostic count mismatch. Expected {expected.Length}, got {actual.Length}.{Environment.NewLine}Expected:{Environment.NewLine}{expectedList}{Environment.NewLine}Actual:{Environment.NewLine}{actualList}");
        }

        for (int i = 0; i < expected.Length; i++)
        {
            ExpectedDiagnostic exp = expected[i];
            Diagnostic act = actual[i];
            Assert.Equal(exp.Id, act.Id);

            if (exp.Severity.HasValue)
            {
                Assert.Equal(exp.Severity.Value, act.Severity);
            }

            if (exp.Line.HasValue || exp.Column.HasValue)
            {
                FileLinePositionSpan span = act.Location.GetLineSpan();
                if (exp.Line.HasValue)
                {
                    Assert.Equal(exp.Line.Value, span.StartLinePosition.Line + 1);
                }

                if (exp.Column.HasValue)
                {
                    Assert.Equal(exp.Column.Value, span.StartLinePosition.Character + 1);
                }
            }

            if (exp.MessageContains is not null)
            {
                Assert.Contains(exp.MessageContains, act.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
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
