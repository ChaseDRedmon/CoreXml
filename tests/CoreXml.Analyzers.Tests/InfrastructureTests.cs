using System.Collections.Immutable;
using CoreXml.CodeFixes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Analyzers.Tests;

public sealed class InfrastructureTests
{
    [Test]
    public void WellKnownSymbols_ResolvesCoreAndLegacyTypes()
    {
        CSharpCompilation withCore = AnalyzerTestHarness.CreateCompilation("public sealed class C { }", includeSystemTextXml: true);
        var coreSymbols = new WellKnownSymbols(withCore);
        coreSymbols.HasCore.ShouldBeTrue();
        coreSymbols.StxXmlSerializer.ShouldNotBeNull();
        coreSymbols.StxXmlSerializerOptions.ShouldNotBeNull();
        coreSymbols.StxXmlSerializerContext.ShouldNotBeNull();
        coreSymbols.StxDomXmlDocument.ShouldNotBeNull();
        coreSymbols.BclXmlSerializer.ShouldNotBeNull();
        coreSymbols.BclXElement.ShouldNotBeNull();

        CSharpCompilation legacyOnly = AnalyzerTestHarness.CreateCompilation("public sealed class C { }", includeSystemTextXml: false);
        var legacySymbols = new WellKnownSymbols(legacyOnly);
        legacySymbols.HasCore.ShouldBeFalse();
        legacySymbols.StxXmlSerializer.ShouldBeNull();
        legacySymbols.BclXmlSerializer.ShouldNotBeNull();
        legacySymbols.BclXmlDocument.ShouldNotBeNull();
    }
    [TestCase("Order",true)]
    [TestCase("_item-1.2",true)]
    [TestCase("Éclair",true)]
    [TestCase("\U00010000Valid",true)]
    [TestCase("\U000F0000Invalid",false)]
    [TestCase("",false)]
    [TestCase("123bad",false)]
    [TestCase("ns:local",false)]
    [TestCase("bad name",false)]
    [TestCase("-leadingDash",false)]
    public void XmlNameValidator_ValidatesNCNames(string name, bool expected)
    {
        XmlNameValidator.IsValidNCName(name).ShouldBe(expected);
    }

    [Test]
    public void XmlNameValidator_RejectsUnpairedSurrogates()
    {
        XmlNameValidator.IsValidNCName("\uD800").ShouldBeFalse();
        XmlNameValidator.IsValidNCName("\uDC00").ShouldBeFalse();
        XmlNameValidator.IsValidNCName("a\uD800b").ShouldBeFalse();
    }

    [Test]
    public void DiagnosticMetadata_FormatsHelpLinkAndCategories()
    {
        DiagnosticCategories.Usage.ShouldBe("CoreXml.Usage");
        DiagnosticCategories.Security.ShouldBe("CoreXml.Security");
        DiagnosticCategories.Performance.ShouldBe("CoreXml.Performance");
        DiagnosticCategories.Aot.ShouldBe("CoreXml.AOT");
        DiagnosticCategories.Migration.ShouldBe("CoreXml.Migration");
        DiagnosticIds.HelpLink("CXML1001").ShouldEndWith("/docs/analyzers/CXML1001.md",Case.Sensitive);
    }

    [Test]
    public void CodeFixHelper_EnsureUsingDirective_IsIdempotent()
    {
        CompilationUnitSyntax root = SyntaxFactory.ParseCompilationUnit("public sealed class C { }\n");
        CompilationUnitSyntax added = CodeFixHelper.EnsureUsingDirective(root, "CoreXml");
        added.Usings.ShouldHaveSingleItem();
        (added.Usings[0].Name?.ToString()).ShouldBe("CoreXml");
        added.ToFullString().ShouldContain("using CoreXml;",Case.Sensitive);

        CompilationUnitSyntax second = CodeFixHelper.EnsureUsingDirective(added, "CoreXml");
        second.Usings.ShouldHaveSingleItem();
    }

    [Test]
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

    [Test]
    public void XmlSerializerContextIndex_RecognizesBuiltInScalarsWithoutDisplayStrings()
    {
        const string source = """
            using System;
            using System.Xml;
            using CoreXml.Serialization;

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
        var index = CoreXml.Analyzers.Core.XmlSerializerContextIndex.Build(compilation, symbols);
        INamedTypeSymbol bagType = compilation.GetTypeByMetadataName("ScalarBag")!;
        INamedTypeSymbol ctxType = compilation.GetTypeByMetadataName("BagContext")!;

        index.IsKnownGeneratedContext(ctxType).ShouldBeTrue();
        foreach (IPropertySymbol prop in bagType.GetMembers().OfType<IPropertySymbol>())
        {
            CoreXml.Analyzers.Core.XmlSerializerContextIndex.IsNativelySupportedScalarOrObject(prop.Type).ShouldBeTrue();
        }

        CoreXml.Analyzers.Core.XmlSerializerContextIndex.IsNativelySupportedScalarOrObject(bagType).ShouldBeFalse();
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
