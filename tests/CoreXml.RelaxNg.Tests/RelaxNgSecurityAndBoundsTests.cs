using System.Globalization;
using System.Text;
using CoreXml.RelaxNg;
using CoreXml.RelaxNg.Nvdl;
using Xunit;

namespace CoreXml.RelaxNg.Tests;

public sealed class RelaxNgSecurityAndBoundsTests
{
    [Fact]
    public void UnresolvedInclude_ExternalRef_AndNvdlSchema_FailClosed()
    {
        RelaxNgException ex1 = Assert.Throws<RelaxNgException>(() =>
            RelaxNgSchema.CompileXml("<grammar xmlns=\"http://relaxng.org/ns/structure/1.0\"><include href=\"missing.rng\"/></grammar>"));
        Assert.Equal(RelaxNgErrorCode.UnresolvedResource, ex1.ErrorCode);

        RelaxNgException ex2 = Assert.Throws<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("external \"missing.rnc\""));
        Assert.Equal(RelaxNgErrorCode.UnresolvedResource, ex2.ErrorCode);

        RelaxNgException ex3 = Assert.Throws<RelaxNgException>(() =>
            NvdlSchema.Compile("<rules xmlns=\"http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0\"><namespace ns=\"urn:x\"><validate schema=\"missing.rng\"/></namespace></rules>"));
        Assert.Equal(RelaxNgErrorCode.UnresolvedResource, ex3.ErrorCode);
    }

    [Fact]
    public void CyclicInclude_ThrowsCyclicReference()
    {
        var resolver = new DictionaryRelaxNgResourceResolver()
            .Add("a.rng", "<grammar xmlns=\"http://relaxng.org/ns/structure/1.0\"><include href=\"b.rng\"/></grammar>")
            .Add("b.rng", "<grammar xmlns=\"http://relaxng.org/ns/structure/1.0\"><include href=\"a.rng\"/></grammar>");

        RelaxNgException ex = Assert.Throws<RelaxNgException>(() =>
            RelaxNgSchema.CompileXml(
                "<grammar xmlns=\"http://relaxng.org/ns/structure/1.0\"><include href=\"a.rng\"/></grammar>",
                new RelaxNgCompilationOptions { ResourceResolver = resolver }));
        Assert.Equal(RelaxNgErrorCode.CyclicReference, ex.ErrorCode);
    }

    [Fact]
    public void UnguardedRecursion_AndDuplicateAttributes_FailRestrictionChecks()
    {
        RelaxNgException exCycle = Assert.Throws<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("""
                start = element root { loop }
                loop = loop
                """));
        Assert.Equal(RelaxNgErrorCode.InvalidGrammarRestriction, exCycle.ErrorCode);

        RelaxNgException exDupAttr = Assert.Throws<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("""
                start = element root { attribute a { text }, attribute a { text } }
                """));
        Assert.Equal(RelaxNgErrorCode.InvalidGrammarRestriction, exDupAttr.ErrorCode);

        RelaxNgException exAttrInAttr = Assert.Throws<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("""
                start = element root { attribute a { attribute b { text } } }
                """));
        Assert.Equal(RelaxNgErrorCode.InvalidGrammarRestriction, exAttrInAttr.ErrorCode);
    }

    [Fact]
    public void PathologicalInterleave_HitsDerivativeBudgetCleanly()
    {
        // 12-way optional interleave of identical/overlapping elements creates combinatorial derivative explosion
        var sb = new StringBuilder("start = element r { ");
        for (int i = 0; i < 12; i++)
        {
            if (i > 0) sb.Append(" & ");
            sb.Append(CultureInfo.InvariantCulture, $"element a{i} {{ empty }}?");
        }
        sb.Append(" }");

        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(sb.ToString());
        var doc = new StringBuilder("<r>");
        for (int i = 11; i >= 0; i--)
            doc.Append(CultureInfo.InvariantCulture, $"<a{i}/>");
        doc.Append("</r>");

        RelaxNgValidationResult res = schema.Validate(
            doc.ToString(),
            new RelaxNgValidationOptions { MaxActiveDerivativeStates = 32, MaxDerivativeSteps = 500 });
        Assert.False(res.IsValid);
        Assert.True(res.Truncated);
        Assert.Contains(res.Diagnostics, d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded);
    }

    [Fact]
    public void ReDoSPattern_ExecutesLinearly_AndBackreferencesFailClosed()
    {
        const string redosRnc = """
            element s { xsd:string { pattern = "(a+)+b" } }
            """;
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(redosRnc);
        string attack = "<s >" + new string('a', 5_000) + "!</s>";
        RelaxNgValidationResult res = schema.Validate(attack);
        Assert.False(res.IsValid);

        // Backreference is unsupported in RegexOptions.NonBacktracking and MUST fail closed (never fall back).
        const string backrefRnc = """
            element s { xsd:string { pattern = "(a)\1" } }
            """;
        RelaxNgException ex = Assert.Throws<RelaxNgException>(() => RelaxNgSchema.CompileCompact(backrefRnc));
        Assert.Equal(RelaxNgErrorCode.SchemaCompileError, ex.ErrorCode);

        // Pattern exceeding MaxRegexPatternLength fails closed with LimitExceeded.
        RelaxNgException exLen = Assert.Throws<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact(
                "element s { xsd:string { pattern = \"abcdefghij\" } }",
                new RelaxNgCompilationOptions { MaxRegexPatternLength = 4 }));
        Assert.Equal(RelaxNgErrorCode.LimitExceeded, exLen.ErrorCode);
    }

    [Fact]
    public void MaxDepth_MaxDocumentBytes_MaxSections_AndCancellation_Enforced()
    {
        RelaxNgSchema tree = RelaxNgSchema.CompileCompact("start = n\nn = element n { n* }");

        RelaxNgValidationResult depthRes = tree.Validate("<n><n><n><n/></n></n></n>", new RelaxNgValidationOptions { MaxDepth = 2 });
        Assert.False(depthRes.IsValid);
        Assert.Contains(depthRes.Diagnostics, d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded);

        RelaxNgValidationResult byteRes = tree.Validate("<n><n/></n>", new RelaxNgValidationOptions { MaxDocumentBytes = 4 });
        Assert.False(byteRes.IsValid);
        Assert.Contains(byteRes.Diagnostics, d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        RelaxNgValidationResult cancelRes = tree.Validate("<n/>", new RelaxNgValidationOptions { CancellationToken = cts.Token });
        Assert.False(cancelRes.IsValid);
        Assert.Contains(cancelRes.Diagnostics, d => d.ErrorCode == RelaxNgErrorCode.Cancelled);

        NvdlSchema nvdl = NvdlSchema.Compile("""
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a"><allow/></namespace>
              <namespace ns="urn:b"><allow/></namespace>
            </rules>
            """);
        NvdlValidationResult secRes = nvdl.Validate(
            "<a xmlns=\"urn:a\"><b xmlns=\"urn:b\"><c xmlns=\"urn:a\"/></b></a>",
            new NvdlValidationOptions { MaxSections = 2 });
        Assert.False(secRes.IsValid);
        Assert.Contains(secRes.Diagnostics, d => string.Equals(d.Code, "stx-limit-max-sections", StringComparison.Ordinal));

        // NvdlValidationOptions.MaxDepth upper clamp prevents unbounded C# call-stack recursion
        Assert.Throws<InvalidOperationException>(() =>
            nvdl.Validate("<a xmlns=\"urn:a\"/>", new NvdlValidationOptions { MaxDepth = 2048 }));

        // NVDL Schematron sub-schema honors MaxSchemaBytes cap across Schematron <include>
        const string nvdlWithSch = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a">
                <validate schemaType="application/schematron+xml">
                  <schema xmlns="http://purl.oclc.org/dsdl/schematron">
                    <include href="inc.sch"/>
                    <pattern><rule context="*"><assert test="true()">ok</assert></rule></pattern>
                  </schema>
                </validate>
              </namespace>
            </rules>
            """;
        string largeInc = "<pattern xmlns=\"http://purl.oclc.org/dsdl/schematron\" id=\"p2\">" +
                          new string(' ', 2048) +
                          "<rule context=\"*\"><assert test=\"true()\">ok</assert></rule></pattern>";
        var nvdlRes = new DictionaryRelaxNgResourceResolver().Add("inc.sch", Encoding.UTF8.GetBytes(largeInc));
        Assert.ThrowsAny<Exception>(() => NvdlSchema.Compile(nvdlWithSch, new NvdlCompilationOptions
        {
            ResourceResolver = nvdlRes,
            MaxSchemaBytes = 1024,
        }));
    }
}
