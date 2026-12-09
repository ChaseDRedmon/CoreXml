using System.IO;
using System.Linq;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Serialization;
using System.Text.Xml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace SystemTextXml.Tests;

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

    [Fact]
    public void TableOutput_MatchesTheReplacedChains_ForEveryCodeUnit()
    {
        // Exhaustive per-code-unit parity in both contexts. Escaping is independent of legality: the
        // table passes illegal units through exactly as the chains did (validation is a separate gate).
        for (int u = 0; u <= 0xFFFF; u++)
        {
            string s = "a" + (char)u + "b";
            Assert.Equal(Reference(s, attribute: false), Table(s, attribute: false));
            Assert.Equal(Reference(s, attribute: true), Table(s, attribute: true));
        }
    }

    [Fact]
    public void TableOutput_MatchesTheReplacedChains_ForMixedAndAstralContent()
    {
        foreach (var s in new[]
                 {
                     "", "plain", "&<>\">\r\n\tall-seven", "\U0001F600 astral \U0001F600",
                     "a\u0000b\u0001c\u001Fd", "\uFFFD\uE000\uD7FF", "]]>", "&amp; is not double-escaped",
                 })
        {
            Assert.Equal(Reference(s, attribute: false), Table(s, attribute: false));
            Assert.Equal(Reference(s, attribute: true), Table(s, attribute: true));
        }
        // Literal pins of the entity spellings the chains produced.
        Assert.Equal("&amp;&lt;&gt;&#xD;", Table("&<>\r", attribute: false));
        Assert.Equal("\" is &amp; legal&#xD;\n\t in text", Table("\" is & legal\r\n\t in text", attribute: false));
        Assert.Equal("&quot;&amp;&lt;&gt;&#xD;&#xA;&#x9;", Table("\"&<>\r\n\t", attribute: true));
    }

    [Fact]
    public void Emission_UsesLibraryEscapeHelpers_AndCarriesNoInlineChains()
    {
        string source = """
            using System.Text.Xml.Serialization;
            public class EscapeTableModel { [XmlElement("T")] public string T { get; set; } = ""; [XmlAttribute("A")] public string A { get; set; } = ""; }
            [XmlSerializable(typeof(EscapeTableModel))]
            public partial class EscapeTableCtx : XmlSerializerContext;
            """;
        string core = typeof(XmlSerializerOptions).Assembly.Location;
        MetadataReference[] references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Distinct(StringComparer.Ordinal).Where(p => !string.Equals(p, core, StringComparison.Ordinal))
            .Select(p => MetadataReference.CreateFromFile(p)).Append(MetadataReference.CreateFromFile(core)).ToArray();
        var compilation = CSharpCompilation.Create("EscapeTable" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, path: "input.cs", encoding: Encoding.UTF8)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);
        Assert.Empty(generatorDiagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
        // The generated calls must bind: a broken helper name or arity surfaces here, not at runtime.
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        string generated = string.Concat(driver.GetRunResult().Results.SelectMany(r => r.GeneratedSources).Select(x => x.SourceText.ToString()));
        // The helpers keep their names and shape; the chains are gone; each library call sits directly
        // after its legality guard (the #385/#273 ordering: validate, then escape).
        Assert.Contains("private static void AppendEscaped(ref global::System.Text.Xml.Internal.FastUtf8Buffer sb, string? value)", generated);
        Assert.Contains("private static void AppendEscapedAttr(ref global::System.Text.Xml.Internal.FastUtf8Buffer sb, string? value)", generated);
        Assert.DoesNotContain("(char)38", generated);
        Assert.DoesNotContain("else if (__c ==", generated);
        string normalized = generated.Replace("\r\n", "\n");
        Assert.Equal(1, CountOccurrences(normalized, "global::System.Text.Xml.Internal.FastWriteValidation.Validate(value);\nglobal::System.Text.Xml.Internal.FastXmlEscape.WriteText(ref sb, value);"));
        Assert.Equal(1, CountOccurrences(normalized, "global::System.Text.Xml.Internal.FastWriteValidation.Validate(value);\nglobal::System.Text.Xml.Internal.FastXmlEscape.WriteAttribute(ref sb, value);"));
    }

    /// <summary>The pre-#273 per-character decision of Utf8XmlWriter's switch, re-expressed independently.</summary>
    private static string? ReferenceDecision(char c, bool attribute) => c switch
    {
        '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", '\r' => "&#xD;",
        '"' when attribute => "&quot;", '\n' when attribute => "&#xA;", '\t' when attribute => "&#x9;",
        _ => null,
    };

    [Fact]
    public void CharacterEscape_PositionGate_MatchesTheReplacedSwitch()
    {
        // Per-code-unit decision parity for the writer's own gate in both positions (review P3):
        // kinds 1-4 always escape, kinds 5-7 only in attribute position, everything else returns null.
        for (int u = 0; u <= 0xFFFF; u++)
        {
            char c = (char)u;
            Assert.Equal(ReferenceDecision(c, attribute: false), Utf8XmlWriter.CharacterEscape(c, attribute: false));
            Assert.Equal(ReferenceDecision(c, attribute: true), Utf8XmlWriter.CharacterEscape(c, attribute: true));
        }
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0, i = 0;
        while ((i = haystack.IndexOf(needle, i, System.StringComparison.Ordinal)) >= 0) { count++; i += needle.Length; }
        return count;
    }
}