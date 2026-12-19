using System.Text;
using System.Text.Xml.Catalogs;
using System.Text.Xml.RelaxNg;
using System.Text.Xml.RelaxNg.Nvdl;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private const string RelaxNgCatalogXml = """
        <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
          <uri name="http://example.invalid/rng/cat-include.rng" uri="schemas/cat-include.rng"/>
        </catalog>
        """;

    private const string RelaxNgCatalogInclude = """
        <grammar xmlns="http://relaxng.org/ns/structure/1.0"
                 datatypeLibrary="http://www.w3.org/2001/XMLSchema-datatypes"
                 ns="urn:stx:cat">
          <define name="itemPrice">
            <attribute name="price"><data type="positiveInteger"/></attribute>
          </define>
        </grammar>
        """;

    private static readonly RelaxNgSchema s_compiledCatalogRng = RelaxNgSchema.CompileXml(
        """
        <grammar xmlns="http://relaxng.org/ns/structure/1.0" ns="urn:stx:cat">
          <include href="http://example.invalid/rng/cat-include.rng"/>
          <start>
            <element name="catalog">
              <oneOrMore>
                <element name="item">
                  <ref name="itemPrice"/>
                  <text/>
                </element>
              </oneOrMore>
            </element>
          </start>
        </grammar>
        """,
        new RelaxNgCompilationOptions
        {
            ResourceResolver = new CatalogRelaxNgResourceResolver(
                XmlCatalog.Parse(RelaxNgCatalogXml),
                static key =>
                {
                    if (string.Equals(key, "schemas/cat-include.rng", StringComparison.Ordinal))
                        return Encoding.UTF8.GetBytes(RelaxNgCatalogInclude);
                    return null;
                }),
        });

    private static readonly RelaxNgSchema s_compiledRng = RelaxNgSchema.CompileXml(
        """
        <grammar xmlns="http://relaxng.org/ns/structure/1.0"
                 xmlns:a="http://relaxng.org/ns/compatibility/annotations/1.0"
                 datatypeLibrary="http://www.w3.org/2001/XMLSchema-datatypes"
                 ns="urn:stx:cat">
          <start>
            <element name="catalog">
              <oneOrMore>
                <element name="item">
                  <attribute name="price"><data type="positiveInteger"/></attribute>
                  <optional><attribute name="class" a:defaultValue="- cat/item "><text/></attribute></optional>
                  <text/>
                </element>
              </oneOrMore>
            </element>
          </start>
        </grammar>
        """);

    private static readonly RelaxNgSchema s_compiledRnc = RelaxNgSchema.CompileCompact(
        """
        default namespace = "urn:stx:cat"
        datatypes xsd = "http://www.w3.org/2001/XMLSchema-datatypes"
        start = element catalog {
          element item {
            attribute price { xsd:positiveInteger },
            text
          }+
        }
        """);

    private static readonly NvdlSchema s_compiledNvdl = NvdlSchema.Compile(
        """
        <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
          <namespace ns="urn:stx:cat">
            <validate schema="cat.rnc" schemaType="application/relax-ng-compact-syntax"/>
            <validate schema="cat.xsd" schemaType="http://www.w3.org/2001/XMLSchema"/>
            <validate schema="cat.sch" schemaType="http://purl.oclc.org/dsdl/schematron"/>
          </namespace>
        </rules>
        """,
        new NvdlCompilationOptions
        {
            ResourceResolver = new DictionaryRelaxNgResourceResolver()
                .Add("cat.rnc",
                    """
                    default namespace = "urn:stx:cat"
                    datatypes xsd = "http://www.w3.org/2001/XMLSchema-datatypes"
                    start = element catalog { element item { attribute price { xsd:positiveInteger }, text }+ }
                    """)
                .Add("cat.xsd", CatalogXsd)
                .Add("cat.sch", CatalogSchematron),
        });

    private static void VerifyRelaxNgAndNvdl()
    {
        const string catalogXml = "<d:catalog xmlns:d=\"urn:stx:cat\"><d:item price=\"3\">pen</d:item><d:item price=\"12\">book</d:item><d:item price=\"25\">lamp</d:item></d:catalog>";

        RelaxNgValidationResult rngOk = s_compiledRng.Validate(catalogXml, new RelaxNgValidationOptions { CollectInfosetAnnotations = true });
        Require(rngOk.IsValid && rngOk.DefaultedAttributes.Count == 3, "RELAX NG XML infoset annotation check failed");
        Require(!s_compiledRng.Validate("<d:catalog xmlns:d=\"urn:stx:cat\"><d:item price=\"0\">free</d:item></d:catalog>").IsValid, "RELAX NG XML invalid doc accepted");
        Require(s_compiledRnc.Validate(catalogXml).IsValid, "RELAX NG compact valid doc rejected");
        Require(!s_compiledRnc.Validate("<d:catalog xmlns:d=\"urn:stx:cat\"><d:item price=\"0\">free</d:item></d:catalog>").IsValid, "RELAX NG compact invalid doc accepted");
        Require(s_compiledNvdl.Validate(catalogXml).IsValid, "NVDL valid doc rejected");
        NvdlValidationResult nvdlBad = s_compiledNvdl.Validate("<d:catalog xmlns:d=\"urn:stx:cat\"><d:item price=\"0\">free</d:item></d:catalog>");
        Require(!nvdlBad.IsValid && nvdlBad.Diagnostics.Count >= 2, "NVDL invalid doc did not surface multi-validator diagnostics");
        Require(s_compiledCatalogRng.Validate(catalogXml).IsValid, "CatalogRelaxNgResourceResolver valid doc rejected");
        Require(!s_compiledCatalogRng.Validate("<d:catalog xmlns:d=\"urn:stx:cat\"><d:item price=\"0\">free</d:item></d:catalog>").IsValid, "CatalogRelaxNgResourceResolver invalid doc accepted");

        Console.WriteLine("  OK System.Text.Xml.RelaxNg + NVDL + CatalogRelaxNgResourceResolver");
    }
}
