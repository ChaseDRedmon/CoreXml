using System.IO;
using System.Linq;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

// Issue #273: the generated fast-path escape helpers inlined a per-character comparison chain (up to
// seven comparisons before an ordinary character was copied) and Utf8XmlWriter.CharacterEscape used a
// switch expression. Both now classify through one shared 128-entry table. These facts pin the two
// contracts that matter: the table's output is byte-identical to the chains it replaced for every
// UTF-16 code unit in both contexts, and the generator emits the library calls with no inline chains.
public sealed class FastPathEscapeTableTests
{
    /// <summary>Independent re-expression of the pre-#273 emitted chain semantics (text: &amp; &lt; &gt; CR; attribute adds " LF TAB).</summary>
    private static string Reference(string s, bool attribute)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '\r': sb.Append("&#xD;"); break;
                case '"': if (attribute) sb.Append("&quot;"); else sb.Append(c); break;
                case '\n': if (attribute) sb.Append("&#xA;"); else sb.Append(c); break;
                case '\t': if (attribute) sb.Append("&#x9;"); else sb.Append(c); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    private static string Table(string s, bool attribute)
    {
        var sb = new StringBuilder(s.Length + 8);
        if (attribute) FastXmlEscape.AppendAttribute(sb, s);
        else FastXmlEscape.AppendText(sb, s);
        return sb.ToString();
    }

    [Test]
    public void TableOutput_MatchesTheReplacedChains_ForEveryCodeUnit()
    {
        // Exhaustive per-code-unit parity in both contexts. Escaping is independent of legality: the
        // table passes illegal units through exactly as the chains did (validation is a separate gate).
        for (int u = 0; u <= 0xFFFF; u++)
        {
            string s = "a" + (char)u + "b";
            Table(s, attribute: false).ShouldBe(Reference(s, attribute: false));
            Table(s, attribute: true).ShouldBe(Reference(s, attribute: true));
        }
    }

    [Test]
    public void TableOutput_MatchesTheReplacedChains_ForMixedAndAstralContent()
    {
        foreach (var s in new[]
                 {
                     "", "plain", "&<>\">\r\n\tall-seven", "\U0001F600 astral \U0001F600",
                     "a\u0000b\u0001c\u001Fd", "\uFFFD\uE000\uD7FF", "]]>", "&amp; is not double-escaped",
                 })
        {
            Table(s, attribute: false).ShouldBe(Reference(s, attribute: false));
            Table(s, attribute: true).ShouldBe(Reference(s, attribute: true));
        }
        // Literal pins of the entity spellings the chains produced.
        Table("&<>\r", attribute: false).ShouldBe("&amp;&lt;&gt;&#xD;");
        Table("\" is & legal\r\n\t in text", attribute: false).ShouldBe("\" is &amp; legal&#xD;\n\t in text");
        Table("\"&<>\r\n\t", attribute: true).ShouldBe("&quot;&amp;&lt;&gt;&#xD;&#xA;&#x9;");
    }

    [Test]
    public void Emission_UsesLibraryEscapeHelpers_AndCarriesNoInlineChains()
    {
        string source = """
            using CoreXml.Serialization;
            public class EscapeTableModel { [XmlElement("T")] public string T { get; set; } = ""; [XmlAttribute("A")] public string A { get; set; } = ""; }
            [XmlSerializable(typeof(EscapeTableModel))]
            public partial class EscapeTableCtx : XmlSerializerContext;
            """;
        var references = CoreXml.TestSupport.RoslynTestReferences.Full;
        var compilation = CSharpCompilation.Create("EscapeTable" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, path: "input.cs", encoding: Encoding.UTF8)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);
        generatorDiagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeEmpty();
        // The generated calls must bind: a broken helper name or arity surfaces here, not at runtime.
        output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        // The helpers keep their names and shape; the chains are gone; each library call sits directly
        // after its legality guard (the #385/#273 ordering: validate, then escape).
        var generatedTrees = driver.GetRunResult().GeneratedTrees;
        generatedTrees.ShouldNotBeEmpty();
        var escapeHelpers = new List<(Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax Method, SemanticModel Semantic)>();
        foreach (SyntaxTree tree in generatedTrees)
        {
            SemanticModel semantic = output.GetSemanticModel(tree);
            SyntaxNode root = tree.GetRoot();
            root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.CastExpressionSyntax>()
                .Any(c =>
                    semantic.GetTypeInfo(c.Type).Type?.SpecialType == SpecialType.System_Char &&
                    semantic.GetConstantValue(c.Expression) is { HasValue: true, Value: 38 })
                .ShouldBeFalse();
            root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ElseClauseSyntax>()
                .Where(e => e.Statement is Microsoft.CodeAnalysis.CSharp.Syntax.IfStatementSyntax ifs &&
                            ifs.Condition is Microsoft.CodeAnalysis.CSharp.Syntax.BinaryExpressionSyntax bin &&
                            bin.IsKind(SyntaxKind.EqualsExpression) &&
                            string.Equals(bin.Left.ToString(), "__c", StringComparison.Ordinal))
                .ShouldBeEmpty();
            foreach (var method in root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>())
            {
                if (method.Identifier.ValueText is "AppendEscaped" or "AppendEscapedAttr")
                    escapeHelpers.Add((method, semantic));
            }
        }

        AssertEscapeHelper(escapeHelpers, "AppendEscaped", "CoreXml.Internal.FastXmlEscape.WriteValidatedText");
        AssertEscapeHelper(escapeHelpers, "AppendEscapedAttr", "CoreXml.Internal.FastXmlEscape.WriteValidatedAttribute");
    }

    private static void AssertEscapeHelper(
        List<(Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax Method, SemanticModel Semantic)> helpers,
        string methodName,
        string expectedCallee)
    {
        var (method, semantic) = helpers.Where(h => string.Equals(h.Method.Identifier.ValueText, methodName, StringComparison.Ordinal)).ShouldHaveSingleItem();
        IMethodSymbol symbol = semantic.GetDeclaredSymbol(method).ShouldNotBeNull();
        symbol.DeclaredAccessibility.ShouldBe(Accessibility.Private);
        symbol.IsStatic.ShouldBeTrue();
        symbol.ReturnsVoid.ShouldBeTrue();
        symbol.Parameters.Length.ShouldBe(2);
        symbol.Parameters[0].RefKind.ShouldBe(RefKind.Ref);
        symbol.Parameters[0].Name.ShouldBe("sb");
        symbol.Parameters[0].Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).ShouldBe("global::CoreXml.Internal.FastUtf8Buffer");
        symbol.Parameters[1].RefKind.ShouldBe(RefKind.None);
        symbol.Parameters[1].Name.ShouldBe("value");
        symbol.Parameters[1].Type.SpecialType.ShouldBe(SpecialType.System_String);
        symbol.Parameters[1].NullableAnnotation.ShouldBe(NullableAnnotation.Annotated);

        method.Body.ShouldNotBeNull();
        method.Body!.Statements.Count.ShouldBe(2);
        var guard = method.Body.Statements[0].ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.IfStatementSyntax>();
        var isNullPattern = guard.Condition.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.IsPatternExpressionSyntax>();
        isNullPattern.Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax>().Identifier.ValueText.ShouldBe("value");
        isNullPattern.Pattern.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ConstantPatternSyntax>().Expression.IsKind(SyntaxKind.NullLiteralExpression).ShouldBeTrue();
        guard.Statement.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ReturnStatementSyntax>().Expression.ShouldBeNull();

        var callStmt = method.Body.Statements[1].ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>();
        var call = callStmt.Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>();
        var callee = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
        $"{callee.ContainingType.ToDisplayString()}.{callee.Name}".ShouldBe(expectedCallee);
        call.ArgumentList.Arguments.Count.ShouldBe(2);
        call.ArgumentList.Arguments[0].RefKindKeyword.IsKind(SyntaxKind.RefKeyword).ShouldBeTrue();
        call.ArgumentList.Arguments[0].Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax>().Identifier.ValueText.ShouldBe("sb");
        call.ArgumentList.Arguments[1].RefKindKeyword.IsKind(SyntaxKind.None).ShouldBeTrue();
        call.ArgumentList.Arguments[1].Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax>().Identifier.ValueText.ShouldBe("value");
    }

    /// <summary>The pre-#273 per-character decision of Utf8XmlWriter's switch, re-expressed independently.</summary>
    private static string? ReferenceDecision(char c, bool attribute) => c switch
    {
        '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", '\r' => "&#xD;",
        '"' when attribute => "&quot;", '\n' when attribute => "&#xA;", '\t' when attribute => "&#x9;",
        _ => null,
    };

    [Test]
    public void CharacterEscape_PositionGate_MatchesTheReplacedSwitch()
    {
        // Per-code-unit decision parity for the writer's own gate in both positions (review P3):
        // kinds 1-4 always escape, kinds 5-7 only in attribute position, everything else returns null.
        for (int u = 0; u <= 0xFFFF; u++)
        {
            char c = (char)u;
            Utf8XmlWriter.CharacterEscape(c, attribute: false).ShouldBe(ReferenceDecision(c, attribute: false));
            Utf8XmlWriter.CharacterEscape(c, attribute: true).ShouldBe(ReferenceDecision(c, attribute: true));
        }
    }
}