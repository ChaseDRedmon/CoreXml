using System.IO.Pipelines;
using System.Text;
using CoreXml.Catalogs;
using CoreXml.RelaxNg;
using CoreXml.RelaxNg.Nvdl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.RelaxNg.Tests;

public sealed class CatalogRelaxNgResourceResolverTests
{
    private const string IncludedRng = """
        <grammar xmlns="http://relaxng.org/ns/structure/1.0"
                 datatypeLibrary="http://www.w3.org/2001/XMLSchema-datatypes"
                 ns="urn:test:cat">
          <define name="idAttr">
            <attribute name="id"><data type="positiveInteger"/></attribute>
          </define>
        </grammar>
        """;

    private static string MainRng(string href) => $$"""
        <grammar xmlns="http://relaxng.org/ns/structure/1.0" ns="urn:test:cat">
          <include href="{{href}}"/>
          <start>
            <element name="item">
              <ref name="idAttr"/>
              <text/>
            </element>
          </start>
        </grammar>
        """;

    [Test]
    public void VirtualContainer_ResolvesUri_System_AndBaseUriCombined()
    {
        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/rng/common.rng" uri="schemas/common.rng"/>
              <system systemId="urn:example:sys-part" uri="schemas/part.rng"/>
            </catalog>
            """;

        int providerCalls = 0;
        var catalog = XmlCatalog.Parse(catalogXml);
        var resolver = new CatalogRelaxNgResourceResolver(
            catalog,
            key =>
            {
                providerCalls++;
                return key switch
                {
                    "schemas/common.rng" => (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(IncludedRng),
                    "schemas/part.rng" => (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(IncludedRng),
                    _ => null,
                };
            });

        resolver.Resolver.IsVirtual.ShouldBeTrue();

        // Relative href combined with BaseUri resolves via <uri>
        RelaxNgSchema compiled = RelaxNgSchema.CompileXml(
            MainRng("common.rng"),
            new RelaxNgCompilationOptions
            {
                BaseUri = "http://example.invalid/rng/main.rng",
                ResourceResolver = resolver,
            });
        compiled.Validate("<item xmlns=\"urn:test:cat\" id=\"42\">ok</item>").IsValid.ShouldBeTrue();
        compiled.Validate("<item xmlns=\"urn:test:cat\" id=\"0\">bad</item>").IsValid.ShouldBeFalse();

        // Falls through to <system> when <uri> is NotMapped
        RelaxNgSchema compiledSys = RelaxNgSchema.CompileXml(
            MainRng("urn:example:sys-part"),
            new RelaxNgCompilationOptions { ResourceResolver = resolver });
        compiledSys.Validate("<item xmlns=\"urn:test:cat\" id=\"7\">ok</item>").IsValid.ShouldBeTrue();
        providerCalls.ShouldBe(2);

        // Wrapping constructor preserves exact inner resolver instance
        var wrapped = new CatalogRelaxNgResourceResolver(resolver.Resolver);
        wrapped.Resolver.ShouldBeSameAs(resolver.Resolver);
        wrapped.ResolveResource("urn:example:sys-part", baseUri: null).ShouldNotBeNull();
        wrapped.ResolveResource(string.Empty, baseUri: null).ShouldBeNull();
    }

    [Test]
    public void DirectoryJailed_ResolvesInsideRoot_AndRejectsEscapingPaths()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"stx-rng-cat-{Guid.NewGuid():N}");
        string jailDir = Path.Combine(tempRoot, "jail");
        string schemasDir = Path.Combine(jailDir, "schemas");
        Directory.CreateDirectory(schemasDir);
        string outsideFile = Path.Combine(tempRoot, "secret.rng");
        string insideFile = Path.Combine(schemasDir, "common.rng");
        File.WriteAllText(outsideFile, IncludedRng, Encoding.UTF8);
        File.WriteAllText(insideFile, IncludedRng, Encoding.UTF8);

        try
        {
            const string catalogXml = """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://example.invalid/rng/common.rng" uri="schemas/common.rng"/>
                  <uri name="http://example.invalid/rng/escape.rng" uri="../secret.rng"/>
                  <uri name="http://example.invalid/rng/remote.rng" uri="https://evil.example.invalid/x.rng"/>
                </catalog>
                """;

            var catalog = XmlCatalog.Parse(catalogXml);
            var resolver = new CatalogRelaxNgResourceResolver(catalog, jailDir);
            resolver.Resolver.IsVirtual.ShouldBeFalse();

            RelaxNgSchema compiled = RelaxNgSchema.CompileXml(
                MainRng("http://example.invalid/rng/common.rng"),
                new RelaxNgCompilationOptions { ResourceResolver = resolver });
            compiled.Validate("<item xmlns=\"urn:test:cat\" id=\"1\">ok</item>").IsValid.ShouldBeTrue();

            // Escaping relative path must propagate XmlCatalogException (policy failure)
            XmlCatalogException escapeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                RelaxNgSchema.CompileXml(MainRng("http://example.invalid/rng/escape.rng"), new RelaxNgCompilationOptions { ResourceResolver = resolver }));
            escapeEx.FailureKind.ShouldBe(XmlCatalogFailureKind.PathTraversal);

            // Non-local remote URI scheme must propagate XmlCatalogException
            XmlCatalogException remoteEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                RelaxNgSchema.CompileXml(MainRng("http://example.invalid/rng/remote.rng"), new RelaxNgCompilationOptions { ResourceResolver = resolver }));
            remoteEx.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Test]
    public void NotMapped_And_MappedNotFound_FailClosed_WithoutFallback()
    {
        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/rng/broken.rng" uri="schemas/missing.rng"/>
              <system systemId="http://example.invalid/rng/broken.rng" uri="schemas/fallback.rng"/>
            </catalog>
            """;

        var requestedKeys = new List<string>();
        var catalog = XmlCatalog.Parse(catalogXml);
        var resolver = new CatalogRelaxNgResourceResolver(
            catalog,
            key =>
            {
                requestedKeys.Add(key);
                if (string.Equals(key, "schemas/fallback.rng", StringComparison.Ordinal))
                    return Encoding.UTF8.GetBytes(IncludedRng);
                return null;
            });

        // NotMapped: must return null without calling virtual provider
        resolver.ResolveResource("schemas/fallback.rng", baseUri: null).ShouldBeNull();
        requestedKeys.ShouldBeEmpty();

        RelaxNgException unmappedEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileXml(
                MainRng("schemas/fallback.rng"),
                new RelaxNgCompilationOptions { ResourceResolver = resolver }));
        unmappedEx.ErrorCode.ShouldBe(RelaxNgErrorCode.UnresolvedResource);
        requestedKeys.ShouldBeEmpty();

        // MappedNotFound on <uri>: must fail closed immediately without falling through to <system>
        resolver.Resolver.ResolveUriBytes("http://example.invalid/rng/broken.rng", out _, out _).ShouldBe(CatalogResolutionStatus.MappedNotFound);
        requestedKeys.Clear();
        resolver.ResolveResource("http://example.invalid/rng/broken.rng", baseUri: null).ShouldBeNull();
        requestedKeys.ShouldBe(["schemas/missing.rng"]);

        RelaxNgException missingEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileXml(
                MainRng("http://example.invalid/rng/broken.rng"),
                new RelaxNgCompilationOptions { ResourceResolver = resolver }));
        missingEx.ErrorCode.ShouldBe(RelaxNgErrorCode.UnresolvedResource);
        requestedKeys.ShouldBe(["schemas/missing.rng", "schemas/missing.rng"]);
    }

    [Test]
    public void CatalogPolicy_Limit_AndCycleExceptions_Propagate()
    {
        // Cyclic nextCatalog loaded lazily through CatalogRestrictedResolver
        const string rootCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <nextCatalog catalog="cat-a.xml"/>
            </catalog>
            """;
        const string catAXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <nextCatalog catalog="cat-a.xml"/>
            </catalog>
            """;

        var cycleCatalog = XmlCatalog.Parse(rootCatalogXml);
        var cycleResolver = new CatalogRelaxNgResourceResolver(
            cycleCatalog,
            key =>
            {
                if (string.Equals(key, "cat-a.xml", StringComparison.Ordinal))
                    return Encoding.UTF8.GetBytes(catAXml);
                return null;
            });

        XmlCatalogException cycleEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            RelaxNgSchema.CompileXml(
                MainRng("http://example.invalid/rng/any.rng"),
                new RelaxNgCompilationOptions { ResourceResolver = cycleResolver }));
        cycleEx.FailureKind.ShouldBe(XmlCatalogFailureKind.CyclicReference);

        XmlCatalogException nvdlCycleEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            NvdlSchema.Compile(
                "<rules xmlns=\"http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0\"><namespace ns=\"urn:x\"><validate schema=\"http://example.invalid/rng/any.rng\"/></namespace></rules>",
                new NvdlCompilationOptions { ResourceResolver = cycleResolver }));
        nvdlCycleEx.FailureKind.ShouldBe(XmlCatalogFailureKind.CyclicReference);

        // MaxCatalogBytes limit violation propagates directly
        const string sizeCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/rng/big.rng" uri="schemas/big.rng"/>
            </catalog>
            """;
        var sizeResolver = new CatalogRelaxNgResourceResolver(
            XmlCatalog.Parse(sizeCatalogXml),
            key =>
            {
                if (string.Equals(key, "schemas/big.rng", StringComparison.Ordinal))
                    return Encoding.UTF8.GetBytes(IncludedRng);
                return null;
            },
            new XmlCatalogOptions { MaxCatalogBytes = 16 });

        XmlCatalogException limitEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            RelaxNgSchema.CompileXml(
                MainRng("http://example.invalid/rng/big.rng"),
                new RelaxNgCompilationOptions { ResourceResolver = sizeResolver }));
        limitEx.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);
    }

    [Test]
    public async Task Nvdl_PooledBufferWriter_StreamAndPipeReader_EnforceMaxDocumentBytes()
    {
        NvdlSchema nvdl = NvdlSchema.Compile("""
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a">
                <validate schema="a.rnc" schemaType="application/relax-ng-compact-syntax"/>
              </namespace>
            </rules>
            """,
            new NvdlCompilationOptions
            {
                ResourceResolver = new DictionaryRelaxNgResourceResolver()
                    .Add("a.rnc", "default namespace = \"urn:a\"\nstart = element a { text }"),
            });

        byte[] valid = "<a xmlns=\"urn:a\">ok</a>"u8.ToArray();
        byte[] tooBig = Encoding.UTF8.GetBytes("<a xmlns=\"urn:a\">" + new string('x', 512) + "</a>");
        var tightOptions = new NvdlValidationOptions { MaxDocumentBytes = 64 };

        using (var okStream = new MemoryStream(valid))
            nvdl.Validate(okStream, tightOptions).IsValid.ShouldBeTrue();

        using (var bigStream = new MemoryStream(tooBig))
        {
            NvdlValidationResult res = nvdl.Validate(bigStream, tightOptions);
            res.IsValid.ShouldBeFalse();
            res.Truncated.ShouldBeTrue();
            res.Diagnostics.Any(d => string.Equals(d.Code, "stx-limit-max-document-bytes", StringComparison.Ordinal)).ShouldBeTrue();
        }

        using (var bigAsyncStream = new MemoryStream(tooBig))
        {
            NvdlValidationResult res = await nvdl.ValidateAsync(bigAsyncStream, tightOptions);
            res.IsValid.ShouldBeFalse();
            res.Truncated.ShouldBeTrue();
            res.Diagnostics.Any(d => string.Equals(d.Code, "stx-limit-max-document-bytes", StringComparison.Ordinal)).ShouldBeTrue();
        }

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(tooBig);
        await pipe.Writer.CompleteAsync();
        NvdlValidationResult pipeRes = await nvdl.ValidateAsync(pipe.Reader, tightOptions);
        await pipe.Reader.CompleteAsync();
        pipeRes.IsValid.ShouldBeFalse();
        pipeRes.Truncated.ShouldBeTrue();
        pipeRes.Diagnostics.Any(d => string.Equals(d.Code, "stx-limit-max-document-bytes", StringComparison.Ordinal)).ShouldBeTrue();

        // Ensure projected section exceeding MaxDocumentBytes (due to synthetic namespace re-declarations) hits stx-limit-max-projected-bytes cleanly.
        byte[] attrDoc = "<a xmlns=\"urn:a\" xmlns:p=\"urn:p\" p:k=\"1234567890\">hi</a>"u8.ToArray();
        NvdlSchema attrNvdl = NvdlSchema.Compile("""
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a"><allow/></namespace>
              <namespace ns="urn:p" match="attributes">
                <validate schema="p.rnc" schemaType="application/relax-ng-compact-syntax"/>
              </namespace>
            </rules>
            """,
            new NvdlCompilationOptions
            {
                ResourceResolver = new DictionaryRelaxNgResourceResolver()
                    .Add("p.rnc", "namespace nvdl = \"http://purl.oclc.org/dsdl/nvdl/ns/instance/1.0\"\nnamespace p = \"urn:p\"\nstart = element nvdl:attributes { attribute p:k { text } }"),
            });
        NvdlValidationResult projRes = attrNvdl.Validate(attrDoc, new NvdlValidationOptions { MaxDocumentBytes = attrDoc.Length });
        projRes.IsValid.ShouldBeFalse();
        projRes.Truncated.ShouldBeTrue();
        projRes.Diagnostics.Any(d => string.Equals(d.Code, "stx-limit-max-projected-bytes", StringComparison.Ordinal)).ShouldBeTrue();
    }
}
