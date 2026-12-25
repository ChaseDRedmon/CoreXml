using System.IO.Pipelines;
using System.Text;
using CoreXml.Dom;
using CoreXml.RelaxNg;
using CoreXml.Schema;
using CoreXml.XPath;
using CoreXml.XPath2;

namespace CoreXml.Fuzzing.Targets;

internal static class SchemaValidationFuzzTarget
{
    private const string PrecompiledXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="doc">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="when" type="xs:dateTime" minOccurs="0" maxOccurs="unbounded"/>
                <xs:element name="span" type="xs:duration" minOccurs="0" maxOccurs="unbounded"/>
                <xs:element name="amount" type="xs:decimal" minOccurs="0" maxOccurs="unbounded"/>
                <xs:element name="code" minOccurs="0" maxOccurs="unbounded">
                  <xs:simpleType>
                    <xs:restriction base="xs:string">
                      <xs:pattern value="[A-Z]{2,6}-[0-9]{1,4}"/>
                    </xs:restriction>
                  </xs:simpleType>
                </xs:element>
                <xs:element name="item" minOccurs="0" maxOccurs="unbounded">
                  <xs:complexType>
                    <xs:attribute name="id" type="xs:string" use="required"/>
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
            </xs:complexType>
            <xs:unique name="uniqItem">
              <xs:selector xpath="item"/>
              <xs:field xpath="@id"/>
            </xs:unique>
          </xs:element>
        </xs:schema>
        """;

    private const string PrecompiledRngCompact = """
        datatypes xsd = "http://www.w3.org/2001/XMLSchema-datatypes"
        start = element doc {
          element when { xsd:dateTime }*,
          element span { xsd:duration }*,
          element year { xsd:gYear }*,
          element amount { xsd:decimal }*,
          element item { attribute id { xsd:NCName } }*
        }
        """;

    private static readonly XmlCompiledSchema s_xsdSchema = XmlCompiledSchema.Compile(PrecompiledXsd);
    private static readonly RelaxNgSchema s_rngSchema = RelaxNgSchema.CompileCompact(PrecompiledRngCompact);
    private static readonly XmlDocument s_xpathDoc = XmlDocument.Parse(
        "<doc><when>2026-06-15T12:00:00Z</when><span/><item id=\"a\">10</item><item id=\"b\">20</item></doc>");

    private static readonly XmlSchemaCompilationOptions s_xsdCompileOpts = new()
    {
        MaxSchemaDocuments = 4,
        MaxSchemaBytes = 65_536,
        MaxIncludeDepth = 2,
        MaxComponents = 512,
        MaxCompilationDepth = 32,
        MaxParticles = 1_024,
        MaxPatternLength = 256,
        RegexMatchTimeout = TimeSpan.FromMilliseconds(50),
    };

    private static readonly XmlSchemaValidationOptions s_xsdValidateOpts = new()
    {
        MaxDiagnostics = 16,
        MaxDepth = 32,
        MaxDocumentBytes = 65_536,
        MaxIdentityKeyCount = 256,
        MaxElementTextChars = 8_192,
        MaxAttributeValueChars = 2_048,
    };

    private static readonly RelaxNgCompilationOptions s_rngCompileOpts = new()
    {
        MaxSchemaBytes = 65_536,
        MaxIncludeDepth = 2,
        MaxIncludeDocuments = 4,
        MaxPatterns = 1_024,
        MaxRecursionDepth = 24,
        MaxPatternExpansionSteps = 5_000,
        MaxRegexPatternLength = 256,
        RegexMatchTimeout = TimeSpan.FromMilliseconds(50),
    };

    private static readonly RelaxNgValidationOptions s_rngValidateOpts = new()
    {
        MaxDocumentBytes = 65_536,
        MaxDepth = 32,
        MaxDiagnostics = 16,
        MaxActiveDerivativeStates = 128,
        MaxDerivativeSteps = 10_000,
        MaxElementTextChars = 8_192,
        ReaderOptions = new Utf8XmlReaderOptions { MaxDepth = 32 },
    };

    private static readonly XmlXPath2Options s_xpath2Options = new()
    {
        MaxExpressionLength = 1_024,
        MaxAstDepth = 24,
        MaxEvaluationDepth = 24,
        MaxEvaluationSteps = 2_000,
        MaxSequenceLength = 256,
        MaxStringLength = 4_096,
        MaxTotalStringChars = 16_384,
        MaxRegexPatternLength = 128,
        RegexMatchTimeout = TimeSpan.FromMilliseconds(50),
    };

    public static void Run(FuzzInput input)
    {
        byte[] payload = input.Payload.ToArray();
        int chunkSize = input.EffectiveChunkSize;
        byte mode = (byte)(input.MutationSelector & 0x03);

        switch (mode)
        {
            case 0:
                ExerciseXsd(payload, chunkSize);
                break;

            case 1:
                ExerciseRelaxNg(payload, chunkSize);
                break;

            case 2:
                ExerciseXPath2(payload);
                break;

            default:
                ExerciseXsd(payload, chunkSize);
                ExerciseRelaxNg(payload, chunkSize);
                ExerciseXPath2(payload);
                break;
        }
    }

    private static void ExerciseXsd(byte[] payload, int chunkSize)
    {
        // Validate against precompiled XSD (sync + chunked PipeReader)
        try
        {
            _ = s_xsdSchema.Validate(payload, s_xsdValidateOpts);
        }
        catch (Exception ex) when (IsExpectedSchemaException(ex))
        {
        }

        PipeFuzzTarget.RunAsyncBounded(async () =>
        {
            var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048, useSynchronizationContext: false));
            Task producer = ChunkedSequenceHelper.WriteChunkedToPipeAsync(pipe.Writer, payload, chunkSize);
            try
            {
                _ = await s_xsdSchema.ValidateAsync(pipe.Reader, s_xsdValidateOpts).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsExpectedSchemaException(ex))
            {
            }
            finally
            {
                await pipe.Reader.CompleteAsync().ConfigureAwait(false);
                await producer.ConfigureAwait(false);
            }
        });

        // Compile mutated payload as XSD under tight quotas (fail-closed resolver)
        try
        {
            _ = XmlCompiledSchema.Compile(payload, s_xsdCompileOpts);
        }
        catch (Exception ex) when (IsExpectedSchemaException(ex))
        {
        }
    }

    private static void ExerciseRelaxNg(byte[] payload, int chunkSize)
    {
        try
        {
            _ = s_rngSchema.Validate(payload, s_rngValidateOpts);
        }
        catch (Exception ex) when (IsExpectedSchemaException(ex))
        {
        }

        PipeFuzzTarget.RunAsyncBounded(async () =>
        {
            var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048, useSynchronizationContext: false));
            Task producer = ChunkedSequenceHelper.WriteChunkedToPipeAsync(pipe.Writer, payload, chunkSize);
            try
            {
                _ = await s_rngSchema.ValidateAsync(pipe.Reader, s_rngValidateOpts).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsExpectedSchemaException(ex))
            {
            }
            finally
            {
                await pipe.Reader.CompleteAsync().ConfigureAwait(false);
                await producer.ConfigureAwait(false);
            }
        });

        try
        {
            _ = RelaxNgSchema.Compile(payload, RelaxNgSyntax.Auto, s_rngCompileOpts);
        }
        catch (Exception ex) when (IsExpectedSchemaException(ex))
        {
        }
    }

    private static void ExerciseXPath2(byte[] payload)
    {
        string expr = Encoding.UTF8.GetString(payload);
        if (string.IsNullOrWhiteSpace(expr))
            return;

        try
        {
            XmlXPath2Expression compiled = XmlXPath2Expression.Compile(expr, namespaces: null, s_xpath2Options);
            _ = compiled.Evaluate(s_xpathDoc, new XmlXPath2Context { Options = s_xpath2Options });
        }
        catch (Exception ex) when (IsExpectedSchemaException(ex))
        {
        }
    }

    private static bool IsExpectedSchemaException(Exception ex) =>
        ex is XmlSchemaException
            or RelaxNgException
            or XmlXPathException
            or System.Text.RegularExpressions.RegexMatchTimeoutException
            || ReaderFuzzTarget.IsExpectedXmlException(ex);
}
