using System.Collections.Immutable;
using System.Text.Xml.CodeFixes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests;

public sealed class InfrastructureTests
{
    [Fact]
    public void WellKnownSymbols_ResolvesCoreAndLegacyTypes()
    {
        CSharpCompilation withCore = AnalyzerTestHarness.CreateCompilation("public sealed class C { }", includeSystemTextXml: true);
        var coreSymbols = new WellKnownSymbols(withCore);
        Assert.True(coreSymbols.HasCore);
        Assert.NotNull(coreSymbols.StxXmlSerializer);
        Assert.NotNull(coreSymbols.StxXmlSerializerOptions);
        Assert.NotNull(coreSymbols.StxXmlSerializerContext);
        Assert.NotNull(coreSymbols.StxDomXmlDocument);
        Assert.NotNull(coreSymbols.BclXmlSerializer);
        Assert.NotNull(coreSymbols.BclXElement);

        CSharpCompilation legacyOnly = AnalyzerTestHarness.CreateCompilation("public sealed class C { }", includeSystemTextXml: false);
        var legacySymbols = new WellKnownSymbols(legacyOnly);
        Assert.False(legacySymbols.HasCore);
        Assert.Null(legacySymbols.StxXmlSerializer);
        Assert.NotNull(legacySymbols.BclXmlSerializer);
        Assert.NotNull(legacySymbols.BclXmlDocument);
    }

    [Theory]
    [InlineData("Order", true)]
    [InlineData("_item-1.2", true)]
    [InlineData("Éclair", true)]
    [InlineData("\U00010000Valid", true)]
    [InlineData("\U000F0000Invalid", false)]
    [InlineData("", false)]
    [InlineData("123bad", false)]
    [InlineData("ns:local", false)]
    [InlineData("bad name", false)]
    [InlineData("-leadingDash", false)]
    public void XmlNameValidator_ValidatesNCNames(string name, bool expected)
    {
        Assert.Equal(expected, XmlNameValidator.IsValidNCName(name));
    }

    [Fact]
    public void XmlNameValidator_RejectsUnpairedSurrogates()
    {
        Assert.False(XmlNameValidator.IsValidNCName("\uD800"));
        Assert.False(XmlNameValidator.IsValidNCName("\uDC00"));
        Assert.False(XmlNameValidator.IsValidNCName("a\uD800b"));
    }

    [Fact]
    public void DiagnosticMetadata_FormatsHelpLinkAndCategories()
    {
        Assert.Equal("System.Text.Xml.Usage", DiagnosticCategories.Usage);
        Assert.Equal("System.Text.Xml.Security", DiagnosticCategories.Security);
        Assert.Equal("System.Text.Xml.Performance", DiagnosticCategories.Performance);
        Assert.Equal("System.Text.Xml.AOT", DiagnosticCategories.Aot);
        Assert.Equal("System.Text.Xml.Migration", DiagnosticCategories.Migration);
        Assert.EndsWith("/docs/analyzers/STX1001.md", DiagnosticIds.HelpLink("STX1001"), StringComparison.Ordinal);
    }

    [Fact]
    public void CodeFixHelper_EnsureUsingDirective_IsIdempotent()
    {
        CompilationUnitSyntax root = SyntaxFactory.ParseCompilationUnit("public sealed class C { }\n");
        CompilationUnitSyntax added = CodeFixHelper.EnsureUsingDirective(root, "System.Text.Xml");
        Assert.Single(added.Usings);
        Assert.Equal("System.Text.Xml", added.Usings[0].Name?.ToString());
        Assert.Contains("using System.Text.Xml;", added.ToFullString(), StringComparison.Ordinal);

        CompilationUnitSyntax second = CodeFixHelper.EnsureUsingDirective(added, "System.Text.Xml");
        Assert.Single(second.Usings);
    }

    [Fact]
    public async Task Harness_VerifiesAnalyzer_CodeFix_AndFixAll()
    {
        const string Source = """
            public sealed class Sample
            {
                public string First() => "LEGACY";
                public string Second() => "LEGACY";
            }
            """;

        const string FixedSingle = """
            public sealed class Sample
            {
                public string First() => "MODERN";
                public string Second() => "LEGACY";
            }
            """;

        const string FixedAll = """
            public sealed class Sample
            {
                public string First() => "MODERN";
                public string Second() => "MODERN";
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new("STXTEST001", Line: 3, Column: 30, Severity: DiagnosticSeverity.Warning),
            new("STXTEST001", Line: 4, Column: 31, Severity: DiagnosticSeverity.Warning),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<HarnessSmokeAnalyzer>(Source, expected);
        await AnalyzerTestHarness.VerifyCodeFixAsync<HarnessSmokeAnalyzer, HarnessSmokeCodeFixProvider>(Source, FixedSingle, expected);
        await AnalyzerTestHarness.VerifyFixAllAsync<HarnessSmokeAnalyzer, HarnessSmokeCodeFixProvider>(Source, FixedAll, expected);
    }

    [Fact]
    public void XmlSerializerContextIndex_RecognizesBuiltInScalarsWithoutDisplayStrings()
    {
        const string source = """
            using System;
            using System.Xml;
            using System.Text.Xml.Serialization;

            public sealed class ScalarBag
            {
                public Guid Id { get; set; }
                public DateTime Created { get; set; }
                public Half Ratio { get; set; }
                public XmlQualifiedName QName { get; set; } = XmlQualifiedName.Empty;
            }

            [XmlSerializable(typeof(ScalarBag))]
            public sealed partial class BagContext : XmlSerializerContext { }
            """;

        CSharpCompilation compilation = AnalyzerTestHarness.CreateCompilation(source, includeSystemTextXml: true);
        var symbols = new WellKnownSymbols(compilation);
        var index = System.Text.Xml.Analyzers.Core.XmlSerializerContextIndex.Build(compilation, symbols);
        INamedTypeSymbol bagType = compilation.GetTypeByMetadataName("ScalarBag")!;
        INamedTypeSymbol ctxType = compilation.GetTypeByMetadataName("BagContext")!;

        Assert.True(index.IsKnownGeneratedContext(ctxType));
        foreach (IPropertySymbol prop in bagType.GetMembers().OfType<IPropertySymbol>())
        {
            Assert.True(System.Text.Xml.Analyzers.Core.XmlSerializerContextIndex.IsNativelySupportedScalarOrObject(prop.Type));
        }

        Assert.False(System.Text.Xml.Analyzers.Core.XmlSerializerContextIndex.IsNativelySupportedScalarOrObject(bagType));
    }

#pragma warning disable RS1001 // Test-only smoke analyzer, never loaded as a Roslyn extension
    private sealed class HarnessSmokeAnalyzer : DiagnosticAnalyzer
#pragma warning restore RS1001
    {
#pragma warning disable RS2008 // Test-only smoke descriptor, not a shipped analyzer rule
        private static readonly DiagnosticDescriptor s_rule = new(
            "STXTEST001",
            "Smoke diagnostic",
            "Replace LEGACY literal",
            DiagnosticCategories.Usage,
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);
#pragma warning restore RS2008

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [s_rule];

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSyntaxNodeAction(static ctx =>
            {
                var literal = (LiteralExpressionSyntax)ctx.Node;
                if (string.Equals(literal.Token.ValueText, "LEGACY", StringComparison.Ordinal))
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(s_rule, literal.GetLocation()));
                }
            }, SyntaxKind.StringLiteralExpression);
        }
    }

    private sealed class HarnessSmokeCodeFixProvider : CodeFixProvider
    {
        public override ImmutableArray<string> FixableDiagnosticIds => ["STXTEST001"];

        public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

        public override async Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            SyntaxNode? root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
            if (root?.FindNode(context.Span) is not LiteralExpressionSyntax literal)
            {
                return;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    "Replace with MODERN",
                    ct => ReplaceAsync(context.Document, literal, ct),
                    equivalenceKey: "ReplaceWithModern"),
                context.Diagnostics);
        }

        private static async Task<Document> ReplaceAsync(Document document, LiteralExpressionSyntax literal, CancellationToken cancellationToken)
        {
            SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root is null)
            {
                return document;
            }

            LiteralExpressionSyntax replacement = SyntaxFactory.LiteralExpression(
                SyntaxKind.StringLiteralExpression,
                SyntaxFactory.Literal("MODERN")).WithTriviaFrom(literal);
            return document.WithSyntaxRoot(root.ReplaceNode(literal, replacement));
        }
    }
}
