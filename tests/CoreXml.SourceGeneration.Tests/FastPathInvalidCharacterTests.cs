using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Issue #356: the one-pass fast-path writer used to append runtime string content without checking XML
// character legality, so e.g. U+0001 was emitted raw and produced non-well-formed XML while reflection
// threw ArgumentException("An invalid XML character was supplied.", "value"). The generated escape helpers
// now enforce the same rules inline (mirroring Utf8XmlWriter.ReadScalar/IsXmlCharacter), including the
// separate "Unpaired UTF-16 surrogate." message. Each fact pins fast-path ENGAGEMENT by calling
// TrySerialize directly: a decline would return false and hide a regression, while the fix surfaces as
// the same exception reflection raises. Legal-output bytes stay identical to both the reflection writer
// and their pre-fix values (controls escape as before; astral pairs append unchanged).
public sealed class FastPathInvalidCharacterTests
{
    private static ArgumentException RejectFast(XmlSerializerContext context, object value, string message)
    {
        var ex = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => context.TrySerialize(value.GetType(), value, out _));
        ex.Message.ShouldBe(message + " (Parameter 'value')");
        ex.ParamName.ShouldBe("value");
        return ex;
    }

    private static ArgumentException RejectReflection<T>(T value, string message)
    {
        var ex = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.SerializeToUtf8Bytes(value));
        ex.Message.ShouldBe(message + " (Parameter 'value')");
        ex.ParamName.ShouldBe("value");
        return ex;
    }

    private const string InvalidChar = "An invalid XML character was supplied.";
    private const string UnpairedSurrogate = "Unpaired UTF-16 surrogate.";

    [Test]
    public void ControlCharacterInElementTextRejectsWithReflectionParity()
    {
        var instance = new InvalidCharModel { T = "a\u0001b" };
        RejectFast(new InvalidCharCtx(), instance, InvalidChar);
        RejectReflection(instance, InvalidChar);

        // Control: ordinary text still engages and matches reflection byte-for-byte.
        var ok = new InvalidCharModel { T = "a&<z" };
        new InvalidCharCtx().TrySerialize(typeof(InvalidCharModel), ok, out var bytes).ShouldBeTrue();
        bytes.ShouldBe(S.SerializeToUtf8Bytes(ok));
    }

    [Test]
    public void ControlCharacterInAttributeValueRejectsWithReflectionParity()
    {
        var instance = new InvalidCharAttrModel { K = "q\u001Fr" };
        RejectFast(new InvalidCharAttrCtx(), instance, InvalidChar);
        RejectReflection(instance, InvalidChar);
    }

    [Test]
    public void InvalidCharacterInCollectionItemRejectsWithReflectionParity()
    {
        var instance = new InvalidCharItemsModel { L = new List<string> { "ok", "\u0002" } };
        RejectFast(new InvalidCharItemsCtx(), instance, InvalidChar);
        RejectReflection(instance, InvalidChar);
    }

    [Test]
    public void LoneSurrogatesRejectWithUnpairedParityOnBothSides()
    {
        // A low surrogate as the first unit and a high surrogate at the end both reject.
        var leading = new InvalidCharModel { T = "\uDC00x" };
        RejectFast(new InvalidCharCtx(), leading, UnpairedSurrogate);
        RejectReflection(leading, UnpairedSurrogate);

        var trailing = new InvalidCharModel { T = "x\uD83D" };
        RejectFast(new InvalidCharCtx(), trailing, UnpairedSurrogate);
        RejectReflection(trailing, UnpairedSurrogate);
    }

    [Test]
    public void CharacterLegalityBoundariesMatchReflectionOnBothSides()
    {
        // (character, throws?) pins the exact legal set: controls other than 9/A/D, surrogates and
        // FFFE/FFFF reject; 0x20 and 0xD7FF/0xE000/0xFFFD pass.
        foreach (var (c, throws) in new[] { ('\u001F', true), (' ', false), ('\u0009', false), ('\u000A', false), ('\u000D', false), ('\uD7FF', false), ('\uE000', false), ('\uFFFD', false), ('\uFFFE', true) })
        {
            var instance = new InvalidCharModel { T = c.ToString() };
            if (throws)
            {
                RejectFast(new InvalidCharCtx(), instance, c >= 0xD800 && c <= 0xDFFF ? UnpairedSurrogate : InvalidChar);
                RejectReflection(instance, c >= 0xD800 && c <= 0xDFFF ? UnpairedSurrogate : InvalidChar);
            }
            else
            {
                new InvalidCharCtx().TrySerialize(typeof(InvalidCharModel), instance, out var bytes).ShouldBeTrue();
                bytes.ShouldBe(S.SerializeToUtf8Bytes(instance));
            }
        }
    }

    [Test]
    public void LegalControlCharactersEscapeAsBefore()
    {
        var instance = new InvalidCharModel { T = "\t\u000A\r" };
        new InvalidCharCtx().TrySerialize(typeof(InvalidCharModel), instance, out var bytes).ShouldBeTrue();
        bytes.ShouldBe(S.SerializeToUtf8Bytes(instance));
        // Literal pin: the pre-fix escaping (CR becomes an entity in text) is unchanged.
        Encoding.UTF8.GetString(bytes!).ShouldBe("<InvalidCharModel><T>\t\n&#xD;</T></InvalidCharModel>");
    }

    [Test]
    public void AstralPairsPassThroughUnchanged()
    {
        // The paired-surrogate branch appends both units and skips the low half; bytes must not move.
        var instance = new InvalidCharModel { T = "\U0001F600x" };
        new InvalidCharCtx().TrySerialize(typeof(InvalidCharModel), instance, out var bytes).ShouldBeTrue();
        bytes.ShouldBe(S.SerializeToUtf8Bytes(instance));
        Encoding.UTF8.GetString(bytes!).ShouldBe("<InvalidCharModel><T>\U0001F600x</T></InvalidCharModel>");
    }

    [Test]
    public void LegalityValidation_EmitsLibraryGuardCall_WithoutNumericCasts()
    {
        // Issue #385 moved legality enforcement out of the emitted per-character tail into the
        // library-side FastWriteValidation guard (vector band scan + scalar oracle fallback), so the
        // overflow-checked-consumer concern is resolved structurally. This pins the wiring: both
        // escape helpers call the guard exactly, and the generated source carries no numeric casts.
        string source = """
            using CoreXml.Serialization;
            public class CastFreeModel { [XmlElement("T")] public string T { get; set; } = ""; [XmlAttribute("A")] public string A { get; set; } = ""; }
            [XmlSerializable(typeof(CastFreeModel))]
            public partial class CastFreeCtx : XmlSerializerContext;
            """;
        var references = CoreXml.TestSupport.RoslynTestReferences.Full;
        var compilation = CSharpCompilation.Create("CastFree" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, path: "input.cs", encoding: Encoding.UTF8)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);
        generatorDiagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeEmpty();
        // Both the text and the attribute helper carry the fused library guard+escape call
        // directly after the null check (issues #385 / #1203), with no numeric casts or checked blocks.
        var generatedTrees = driver.GetRunResult().GeneratedTrees;
        generatedTrees.ShouldNotBeEmpty();
        var escapeHelpers = new List<(Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax Method, SemanticModel Semantic)>();
        foreach (SyntaxTree tree in generatedTrees)
        {
            SemanticModel semantic = output.GetSemanticModel(tree);
            SyntaxNode root = tree.GetRoot();
            root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.CastExpressionSyntax>()
                .Any(c =>
                    semantic.GetTypeInfo(c.Type).Type?.SpecialType == SpecialType.System_UInt32 ||
                    string.Equals(c.Type.ToString(), "uint", StringComparison.Ordinal))
                .ShouldBeFalse();
            root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.CheckedExpressionSyntax>().ShouldBeEmpty();
            root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.CheckedStatementSyntax>().ShouldBeEmpty();
            foreach (var method in root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>())
            {
                if (method.Identifier.ValueText is "AppendEscaped" or "AppendEscapedAttr")
                    escapeHelpers.Add((method, semantic));
            }
        }

        AssertGuardedHelper(escapeHelpers, "AppendEscaped", "CoreXml.Internal.FastXmlEscape.WriteValidatedText");
        AssertGuardedHelper(escapeHelpers, "AppendEscapedAttr", "CoreXml.Internal.FastXmlEscape.WriteValidatedAttribute");
    }

    private static void AssertGuardedHelper(
        List<(Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax Method, SemanticModel Semantic)> helpers,
        string methodName,
        string expectedCallee)
    {
        var (method, semantic) = helpers.Where(h => string.Equals(h.Method.Identifier.ValueText, methodName, StringComparison.Ordinal)).ShouldHaveSingleItem();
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

    [Test]
    public void EveryCodeUnit_MatchesTheReflectionValidatorContract()
    {
        // The vector band pre-scan must never let an illegal unit through: for every code unit in a
        // plain string, FastWriteValidation.Validate throws exactly when the authoritative scalar
        // validator does, with the same type, message and parameter (issues #356/#385 oracle).
        for (int u = 0; u <= 0xFFFF; u++) AssertValidationParity("x" + (char)u + "y");
        foreach (var s in new[] { "\U0001F600", "a\U0001F600b", "\uD83D\uDE00x", "\uFFFD", "\uFFFE", "\t\n\r", "" })
            AssertValidationParity(s);
    }
    [TestCase(4)]
    [TestCase(8)]
    [TestCase(16)]
    [TestCase(32)]
    public void PairBoundaries_PreserveFirstErrorAcrossVectorWidths(int width)
    {
        // Exercise every dispatch boundary even on hosts where a wider vector isn't accelerated.
        foreach (var s in new[]
                 {
                     "\uD800\uDC00", "\uDC00\uD800", "\uD800x\uDC00", "\uDBFF\uDC00\u0001",
                     new string('x', width - 1) + "\uD83D\uDE00", new string('x', width) + "\uD83D\uDE00",
                     "\uD83D\uDE00" + new string('x', width - 1),
                     new string('\uD83D', width) + "\uDE00", "\uDBFF" + new string('\uDC00', width),
                 })
            AssertValidationParity(s);
        // Multi-vector lane coverage (review finding for #385): every unit position across two or
        // more chunks gets the pair, invalid-control and split-pair treatments so chunk-window
        // edges and first-failure ordering are pinned at each lane, not only in short strings.
        for (int i = 0; i <= 2 * width + 3; i++)
        {
            string pad = new string('a', i);
            AssertValidationParity(pad + "\uD83D\uDE00");         // valid pair starting at lane i
            AssertValidationParity(pad + "\uFFFE");               // invalid control at lane i
            AssertValidationParity(pad + "\uD800b");              // high whose successor is not a low
            AssertValidationParity(pad + "\uD83D\uDE00\uFFFE");   // valid pair then an invalid unit
            AssertValidationParity(pad + "\uD83D\uDE00\r\n\uDBFF\uDFFF" + new string('b', 96));
            AssertValidationParity(pad + "\uD800\uD800\uDC00" + new string('b', 96) + "\u0001");
        }
    }

    private static void AssertValidationParity(string value)
    {
        Exception? shim = null, oracle = null;
        try { CoreXml.Internal.FastWriteValidation.Validate(value); } catch (Exception e) { shim = e; }
        try { Utf8XmlWriter.ValidateCharacters(value); } catch (Exception e) { oracle = e; }
        (shim?.GetType()).ShouldBe(oracle?.GetType());
        (shim?.Message).ShouldBe(oracle?.Message);
        ((shim as ArgumentException)?.ParamName).ShouldBe((oracle as ArgumentException)?.ParamName);
    }

    [Test]
    public void CharMembersEncodeDecimalCodeUnitOnFastWriterWithReflectionParity()
    {
        // XML encodes char as its decimal UTF-16 code unit (e.g. '\u0001' -> "1"), so control code
        // points in a char member are valid ASCII digits on the wire and engage the fast writer directly.
        var instance = new InvalidCharCharModel { C = '\u0001' };
        var ctx = new InvalidCharModelCtx();
        ctx.TrySerialize(typeof(InvalidCharCharModel), instance, out byte[]? fastBytes).ShouldBeTrue();
        byte[] reflectionBytes = S.SerializeToUtf8Bytes(instance, ctx.Options);
        fastBytes.ShouldBe(reflectionBytes);
        Encoding.UTF8.GetString(fastBytes!).ShouldBe("<InvalidCharCharModel><C>1</C></InvalidCharCharModel>");
        S.SerializeToUtf8Bytes(instance, ctx).ShouldBe(reflectionBytes);
    }

    [Test]
    public void HighSurrogateFollowedByNonLowUnitRejectsWithUnpairedParity()
    {
        // A high surrogate whose next unit is ordinary text (or absent at the end) rejects; this is the
        // sequence the pair branch's lookahead decides, so it pins the comparison without arithmetic casts.
        var mid = new InvalidCharModel { T = "a\uD800b" };
        RejectFast(new InvalidCharCtx(), mid, UnpairedSurrogate);
        RejectReflection(mid, UnpairedSurrogate);

        var end = new InvalidCharModel { T = "\uDBFF" };
        RejectFast(new InvalidCharCtx(), end, UnpairedSurrogate);
        RejectReflection(end, UnpairedSurrogate);
    }

    [Test]
    public void InvalidCharacterInTextOnlyContentRejectsWithReflectionParity()
    {
        var instance = new InvalidCharTextModel { Text = "ok\u0000bad" };
        RejectFast(new InvalidCharTextCtx(), instance, InvalidChar);
        RejectReflection(instance, InvalidChar);

        // Control: legal text content engages and matches reflection.
        var ok = new InvalidCharTextModel { Text = "&<>\t" };
        new InvalidCharTextCtx().TrySerialize(typeof(InvalidCharTextModel), ok, out var bytes).ShouldBeTrue();
        bytes.ShouldBe(S.SerializeToUtf8Bytes(ok));
    }

    [Test]
    public void LegalAttributeControlsEscapeAsBefore()
    {
        var instance = new InvalidCharAttrModel { K = "\t\n\r\"&<>z" };
        new InvalidCharAttrCtx().TrySerialize(typeof(InvalidCharAttrModel), instance, out var bytes).ShouldBeTrue();
        bytes.ShouldBe(S.SerializeToUtf8Bytes(instance));
        string xml = Encoding.UTF8.GetString(bytes!);
        foreach (string entity in new[] { "&#x9;", "&#xA;", "&#xD;", "&quot;", "&amp;", "&lt;", "&gt;" })
            xml.ShouldContain(entity,Shouldly.Case.Sensitive);
    }

}

public class InvalidCharModel
{
    [XmlElement("T")] public string T { get; set; } = "";
}

[XmlSerializable(typeof(InvalidCharModel))]
public partial class InvalidCharCtx : XmlSerializerContext;

public class InvalidCharAttrModel
{
    [XmlAttribute("K")] public string K { get; set; } = "";
}

[XmlSerializable(typeof(InvalidCharAttrModel))]
public partial class InvalidCharAttrCtx : XmlSerializerContext;

public class InvalidCharItemsModel
{
    [XmlElement("Item")] public List<string> L { get; set; } = new();
}

[XmlSerializable(typeof(InvalidCharItemsModel))]
public partial class InvalidCharItemsCtx : XmlSerializerContext;

public class InvalidCharTextModel
{
    [XmlText] public string Text { get; set; } = "";
}

[XmlSerializable(typeof(InvalidCharTextModel))]
public partial class InvalidCharTextCtx : XmlSerializerContext;

public class InvalidCharCharModel
{
    [XmlElement("C")] public char C { get; set; }
}

[XmlSerializable(typeof(InvalidCharCharModel))]
public partial class InvalidCharModelCtx : XmlSerializerContext;
