using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using CoreXml.Http;
using CoreXml.Mtom;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.AspNetCore;
using CoreXml.Catalogs;
#if NET11_0_OR_GREATER
using CoreXml.Compression;
#endif
using CoreXml.Cryptography;
using CoreXml.Dom;
using CoreXml.Json;
using CoreXml.Json.AspNetCore;
using CoreXml.Linking;
using CoreXml.Packaging.Zip;
using CoreXml.Schema;
using CoreXml.Schematron;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.Svg.Sanitizer;
using CoreXml.Trivia;
using CoreXml.XPath;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Serializer = CoreXml.XmlSerializer;

namespace CoreXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private const string CatalogXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:stx:cat" xmlns:d="urn:stx:cat" elementFormDefault="qualified">
          <xs:element name="catalog">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="item" maxOccurs="unbounded">
                  <xs:complexType>
                    <xs:simpleContent>
                      <xs:extension base="xs:string">
                        <xs:attribute name="price" type="xs:int" use="required"/>
                      </xs:extension>
                    </xs:simpleContent>
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string CatalogSchematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron">
          <ns prefix="d" uri="urn:stx:cat"/>
          <pattern id="p-price">
            <rule context="d:item">
              <assert id="a-positive" test="number(@price) > 0">Price must be positive.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private static readonly PrefixTagConverter s_prefixTagConverter = new();
    private static readonly XmlSerializerOptions s_converterOptions = new() { Converters = { s_prefixTagConverter } };
    private static readonly MetadataFastReadGateContext s_metadataOptionsCtx = new(new XmlSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        UseCollectionPropertyNameAsItemName = true,
        RespectNullableAnnotations = true,
        ApplyDefaultValuesOnRead = true,
    });
    private static readonly GatePolyDefaultContext s_polyXsiCtx = new(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });
    private static readonly GatePolyMetadataContext s_polyXsiMetaCtx = new(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });
    private static readonly GatePolyDefaultContext s_polyCustomCtx = new(new XmlSerializerOptions { TypeDiscriminatorAttribute = new("kind", "urn:stx:aot-poly-disc") });
    private static readonly GatePolyMetadataContext s_polyCustomMetaCtx = new(new XmlSerializerOptions { TypeDiscriminatorAttribute = new("kind", "urn:stx:aot-poly-disc") });
#if NET11_0_OR_GREATER
    private static readonly GateChoicesUnionsDefaultContext s_unionXsiCtx = new(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });
    private static readonly GateChoicesUnionsMetadataContext s_unionXsiMetaCtx = new(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });
#endif
    private static readonly XmlNamespaceContext s_catalogNs = new XmlNamespaceContext().AddNamespace("d", "urn:stx:cat");
    private static readonly XmlXPathExpression s_xpathFilterExpr = XmlXPathExpression.Compile("//d:item[@price > 5]", s_catalogNs);
    private static readonly XmlXPathExpression s_xpathSumExpr = XmlXPathExpression.Compile("sum(//d:item/@price)", s_catalogNs);
    private static readonly XmlCompiledSchema s_compiledSchema = XmlCompiledSchema.Compile(CatalogXsd);
    private static readonly SchematronSchema s_compiledSchematron = SchematronSchema.Compile(CatalogSchematron);
    private static readonly XmlJsonTranscoder s_lineTranscoder = XmlJsonTranscoder.FromContext<GateLine>(GateContext.Default);
    private static readonly FhirDirectoryBridge s_fhirBridge = new();

    private static async Task<int> Main(string[] args)
    {
        try
        {
            Require(args.Length == 1 && args[0] is "jit" or "aot", "Expected: jit|aot");
#if NET11_0_OR_GREATER
            Require(Environment.Version == new Version(11, 0, 1), "Expected runtime 11.0.1");
#else
            Require(Environment.Version == new Version(10, 0, 16), "Expected runtime 10.0.16");
#endif
            Require(RuntimeFeature.IsDynamicCodeSupported == string.Equals(args[0], "jit", StringComparison.Ordinal), "Unexpected dynamic-code runtime mode");
            Console.WriteLine($"RUNTIME {Environment.Version} {args[0]}");

            await VerifySourceGeneratedCoreRoundTripsAsync();
            VerifyMetadataAotFastRead();
            await VerifyExtendedScalarsFastPathAsync();
            await VerifyModernScalarsAndQNameFastPathAsync();
            await VerifyDictionariesAndModernCollectionsFastPathAsync();
            await VerifyNestedParameterizedRecordsFastPathAsync();
            await VerifyStructsAndTuplesFastPathAsync();
            await VerifyPolymorphicFastPathAsync();
            await VerifyChoicesAndUnionsFastPathAsync();
            await VerifyPolymorphismAndConverterAsync();
            await VerifyUnionContractsAsync();
            await VerifyHttpXmlContextOverloadsAsync();
            await VerifyAspNetCoreContextFormattersAsync();
            VerifyXPathSchemaAndSchematron();
            VerifyDataContractCollectionsAot();
            await VerifyDataContractFastPathParityAotAsync();
            VerifyXPath2AndSchematron();
            VerifyRelaxNgAndNvdl();
            VerifyLinkingAndXPointer();
            VerifyCatalogsOfflineSchema();
            VerifySvgSanitizer();
            VerifyTriviaRoundTripAndPatch();
            VerifyS4_8BuildToolsAndLocalization();
            VerifyDtdInfoset();
            VerifyCryptographyRoundTrips();
            AotGatePq.VerifyPostQuantum();
            AotGateLegacy.VerifyLegacy();
            VerifyPackagingZipRoundTrips();
            await AotGateXades.VerifyXadesRoundTripsAsync();
            Saml2AotGate.Run();
            await AotGateAs4.VerifyAs4Async();
            await VerifyJsonAndAspNetCoreBridgeAsync();
            await VerifyIso20022Async();
            VerifyS4_1XbrlAndFpml();
            VerifyS4_2GovLegalTax();
            VerifyS4_3EnterpriseB2B();
            VerifyS4_4PublishingAndEpub();
            VerifyS4_5AerospaceAndManufacturing();
            VerifyS4_6Geospatial();
            VerifyS4_7MediaBroadcast();
#if NET11_0_OR_GREATER
            await VerifyCompressionNet11Async();
#endif

            Console.WriteLine("PASS aot-gate");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static GateOrder CreateSampleOrder()
    {
        byte[] payload = new byte[4096];
        for (int i = 0; i < payload.Length; i++)
            payload[i] = (byte)((i * 31 + 7) & 0xFF);

        return new GateOrder
        {
            Id = "ORD-42",
            Revision = 3,
            Status = GateOrderStatus.Approved,
            Flags = GateOrderFlags.Express | GateOrderFlags.Insured,
            Codes = [10, 20, 30],
            Tags = new HashSet<string>(StringComparer.Ordinal) { "urgent", "xml" },
            Lines =
            [
                new GateLine { Sku = "SKU-1", Quantity = 2, Price = 19.95m },
                new GateLine { Sku = "SKU-2", Quantity = 5, Price = 4.50m },
            ],
            UnwrappedEntries =
            [
                new GateLine { Sku = "UW-1", Quantity = 1, Price = 99.00m },
                new GateLine { Sku = "UW-2", Quantity = 3, Price = 12.25m },
            ],
            Lookup = new Dictionary<string, GateLine>(StringComparer.Ordinal)
            {
                ["primary"] = new GateLine { Sku = "MAP-1", Quantity = 4, Price = 7.75m },
            },
            Attachment = payload,
        };
    }

    private static void AssertOrderEqual(GateOrder expected, GateOrder? actual, string stage)
    {
        Require(actual is not null, $"{stage}: null deserialized order");
        Require(string.Equals(actual!.Id, expected.Id, StringComparison.Ordinal), $"{stage}: Id mismatch");
        Require(actual.Revision == expected.Revision, $"{stage}: Revision mismatch");
        Require(actual.Status == expected.Status, $"{stage}: Status mismatch");
        Require(actual.Flags == expected.Flags, $"{stage}: Flags mismatch");
        Require(actual.Codes.SequenceEqual(expected.Codes), $"{stage}: int[] Codes mismatch");
        Require(actual.Tags.SetEquals(expected.Tags), $"{stage}: HashSet Tags mismatch");
        Require(actual.Lines.Count == expected.Lines.Count && string.Equals(actual.Lines[1].Sku, "SKU-2", StringComparison.Ordinal) && actual.Lines[1].Price == 4.50m, $"{stage}: Lines mismatch");
        Require(actual.UnwrappedEntries.Count == 2 && string.Equals(actual.UnwrappedEntries[0].Sku, "UW-1", StringComparison.Ordinal) && actual.UnwrappedEntries[1].Quantity == 3, $"{stage}: UnwrappedEntries mismatch");
        Require(actual.Lookup.Count == 1 && string.Equals(actual.Lookup["primary"].Sku, "MAP-1", StringComparison.Ordinal), $"{stage}: Dictionary Lookup mismatch");
        Require(actual.Attachment.AsSpan().SequenceEqual(expected.Attachment), $"{stage}: Base64 Attachment mismatch");
    }

    private static async Task VerifySourceGeneratedCoreRoundTripsAsync()
    {
        GateContext context = GateContext.Default;
        GateOrder sample = CreateSampleOrder();

        // 1. Sync string + ReadOnlySpan<char>
        string xml = Serializer.Serialize(sample, context);
        Require(xml.Contains("xmlns=\"urn:stx:aot-gate\"", StringComparison.Ordinal), "Expected namespace in serialized XML");
        AssertOrderEqual(sample, Serializer.Deserialize<GateOrder>(xml, context), "sync-string");
        AssertOrderEqual(sample, Serializer.Deserialize<GateOrder>(xml.AsSpan(), context), "sync-char-span");

        // 2. Sync UTF-8 bytes + ReadOnlySpan<byte>
        byte[] utf8 = Serializer.SerializeToUtf8Bytes(sample, context);
        AssertOrderEqual(sample, Serializer.Deserialize<GateOrder>(utf8.AsSpan(), context), "sync-utf8-span");

        // 3. Sync Stream
        using (var ms = new MemoryStream())
        {
            Serializer.Serialize(ms, sample, context);
            ms.Position = 0;
            AssertOrderEqual(sample, Serializer.Deserialize<GateOrder>(ms, context), "sync-stream");
        }

        // 4. Async PipeWriter + PipeReader (exercises generated chunked PipeWriter + streaming PipeReader)
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1024, resumeWriterThreshold: 512));
        Task writeTask = Task.Run(async () =>
        {
            await Serializer.SerializeAsync(pipe.Writer, sample, context);
            await pipe.Writer.CompleteAsync();
        });
        GateOrder? fromPipe = await Serializer.DeserializeAsync<GateOrder>(pipe.Reader, context);
        await pipe.Reader.CompleteAsync();
        await writeTask;
        AssertOrderEqual(sample, fromPipe, "async-pipe");

        // 5. Async Stream
        using (var ms = new MemoryStream())
        {
            await Serializer.SerializeAsync(ms, sample, context);
            ms.Position = 0;
            GateOrder? fromStream = await Serializer.DeserializeAsync<GateOrder>(ms, context);
            AssertOrderEqual(sample, fromStream, "async-stream");
        }

        // 6. Unreferenced enum values deserialized from raw XML (verifies enum field preservation under trimming/AOT)
        const string unrefEnumXml = "<Order id=\"E-1\" rev=\"1\" xmlns=\"urn:stx:aot-gate\"><Status>Archived</Status><Flags>SignatureRequired</Flags></Order>";
        GateOrder? enumOrder = Serializer.Deserialize<GateOrder>(unrefEnumXml, context);
        Require(enumOrder is not null && enumOrder.Status == GateOrderStatus.Archived && enumOrder.Flags == GateOrderFlags.SignatureRequired,
            "Unreferenced enum deserialization mismatch");

        Console.WriteLine("  OK core sync + async PipeReader/PipeWriter round-trips");
    }

    private static async Task VerifyExtendedScalarsFastPathAsync()
    {
        var ctx = ExtendedScalarsGateContext.Default;
        var sample = new GateExtendedScalars
        {
            AttrChar = 'Ω',
            AttrUri = new Uri("https://aot.local/ext?a=1&b=2", UriKind.Absolute),
            AttrVer = new Version(2, 5, 1),
            C = '\u2603',
            H = (Half)3.5f,
            I128 = ((Int128)(-1) << 90) + 42,
            U128 = ((UInt128)1 << 100) + 99,
            D = new DateOnly(2026, 12, 25),
            T = new TimeOnly(14, 30, 45, 123, 456),
            U = new Uri("/rel/path?x=1&y=two", UriKind.Relative),
            EmptyU = new Uri(string.Empty, UriKind.Relative),
            V = new Version(10, 0, 16),
            Hex = new XmlHexBinary(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }),
            EmptyHex = new XmlHexBinary(Array.Empty<byte>()),
            Mem = new Memory<byte>([1, 2, 3, 4]),
            Rom = new ReadOnlyMemory<byte>([5, 6, 7]),
            NullableHalf = Half.NegativeZero,
            Halfs = [(Half)0.5f, Half.PositiveInfinity, Half.NegativeInfinity],
            Uris = [new Uri("urn:aot:1", UriKind.Absolute), null, new Uri(string.Empty, UriKind.Relative)],
        };

        Require(ctx.TrySerialize(typeof(GateExtendedScalars), sample, out byte[]? utf8) && utf8 is not null,
            "Extended scalars TrySerialize(byte[]) did not engage fast path");
        var abw = new ArrayBufferWriter<byte>();
        Require(ctx.TrySerialize(typeof(GateExtendedScalars), sample, abw) && abw.WrittenSpan.SequenceEqual(utf8!),
            "Extended scalars TrySerialize(IBufferWriter<byte>) mismatch");
        Require(ctx.TrySerializeToString(typeof(GateExtendedScalars), sample, out string? xmlStr) &&
            string.Equals(xmlStr, Encoding.UTF8.GetString(utf8!), StringComparison.Ordinal),
            "Extended scalars TrySerializeToString mismatch");
        Require(ctx.TryDeserialize(typeof(GateExtendedScalars), utf8!, out object? backObj) && backObj is GateExtendedScalars,
            "Extended scalars TryDeserialize(span) did not engage fast path");
        AssertGateExtendedScalarsEqual(sample, (GateExtendedScalars)backObj!, "utf8-span");

        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(xmlStr!)))
        {
            cr.MoveToContent();
            Require(ctx.TryDeserialize(typeof(GateExtendedScalars), cr, out object? coreObj) && coreObj is GateExtendedScalars,
                "Extended scalars CoreXmlReader fast path declined");
            AssertGateExtendedScalarsEqual(sample, (GateExtendedScalars)coreObj!, "core-reader");
        }

        var pipe = new Pipe();
        Require(ctx.TrySerializeAsync(typeof(GateExtendedScalars), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask) && pipeTask is not null,
            "Extended scalars PipeWriter fast path declined");
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        GateExtendedScalars? pipeBack = await Serializer.DeserializeAsync<GateExtendedScalars>(pipe.Reader, ctx);
        await pipe.Reader.CompleteAsync();
        Require(pipeBack is not null, "Extended scalars PipeReader returned null");
        AssertGateExtendedScalarsEqual(sample, pipeBack!, "async-pipe");

#if NET11_0_OR_GREATER
        var numCtx = Net11FastNumericsGateContext.Default;
        var numSample = new GateNet11FastNumerics
        {
            AttrBf = (BFloat16)2.5f,
            Bf = (BFloat16)(-0.0f),
            D32 = Decimal32.Parse("12.34", System.Globalization.CultureInfo.InvariantCulture),
            D64 = Decimal64.PositiveInfinity,
            D128 = Decimal128.Parse("98765432109876543210.000125", System.Globalization.CultureInfo.InvariantCulture),
            NullableD128 = Decimal128.NegativeZero,
            Bfs = [(BFloat16)1.5f, BFloat16.NaN, BFloat16.NegativeInfinity],
        };
        Require(numCtx.TrySerialize(typeof(GateNet11FastNumerics), numSample, out byte[]? numUtf8) && numUtf8 is not null,
            "NET11 extended numerics TrySerialize(byte[]) did not engage fast path");
        Require(numCtx.TryDeserialize(typeof(GateNet11FastNumerics), numUtf8!, out object? numBackObj) && numBackObj is GateNet11FastNumerics,
            "NET11 extended numerics TryDeserialize(span) did not engage fast path");
        var numBack = (GateNet11FastNumerics)numBackObj!;
        Require(numBack.AttrBf == numSample.AttrBf && BFloat16.IsNegative(numBack.Bf) && numBack.D32 == numSample.D32 &&
            Decimal64.IsPositiveInfinity(numBack.D64) && numBack.D128 == numSample.D128 &&
            numBack.NullableD128.HasValue && Decimal128.IsNegative(numBack.NullableD128.Value) &&
            numBack.Bfs is { Length: 3 } && BFloat16.IsNaN(numBack.Bfs[1]) && BFloat16.IsNegativeInfinity(numBack.Bfs[2]),
            "NET11 extended numerics UTF-8 fast round-trip mismatch");

        using (CoreXmlReader cr = numCtx.Options.CreateReader(new StringReader(Encoding.UTF8.GetString(numUtf8!))))
        {
            cr.MoveToContent();
            Require(numCtx.TryDeserialize(typeof(GateNet11FastNumerics), cr, out object? nCoreObj) && nCoreObj is GateNet11FastNumerics nCore &&
                nCore.D128 == numSample.D128 && Decimal64.IsPositiveInfinity(nCore.D64),
                "NET11 extended numerics CoreXmlReader round-trip mismatch");
        }

        var nPipe = new Pipe();
        Require(numCtx.TrySerializeAsync(typeof(GateNet11FastNumerics), numSample, nPipe.Writer, CancellationToken.None, out Task? nPipeTask) && nPipeTask is not null,
            "NET11 extended numerics PipeWriter fast path declined");
        await nPipeTask!;
        await nPipe.Writer.CompleteAsync();
        GateNet11FastNumerics? nPipeBack = await Serializer.DeserializeAsync<GateNet11FastNumerics>(nPipe.Reader, numCtx);
        await nPipe.Reader.CompleteAsync();
        Require(nPipeBack is not null && nPipeBack.D128 == numSample.D128 && BFloat16.IsNegative(nPipeBack.Bf),
            "NET11 extended numerics async pipe round-trip mismatch");
#endif

        Console.WriteLine("  OK extended scalars direct UTF-8 fast path");
    }

    private static void AssertGateExtendedScalarsEqual(GateExtendedScalars expected, GateExtendedScalars actual, string stage)
    {
        Require(actual.AttrChar == expected.AttrChar && actual.AttrUri == expected.AttrUri && actual.AttrVer == expected.AttrVer,
            $"{stage}: attribute mismatch");
        Require(actual.C == expected.C && actual.H == expected.H && actual.I128 == expected.I128 && actual.U128 == expected.U128 &&
            actual.D == expected.D && actual.T == expected.T && actual.U == expected.U && actual.EmptyU == expected.EmptyU &&
            actual.V == expected.V && actual.Hex.Equals(expected.Hex) && actual.EmptyHex.Bytes.IsEmpty &&
            actual.Mem.Span.SequenceEqual(expected.Mem.Span) && actual.Rom.Span.SequenceEqual(expected.Rom.Span) &&
            actual.NullableHalf.HasValue && Half.IsNegative(actual.NullableHalf.Value) &&
            actual.Halfs is { Length: 3 } && Half.IsPositiveInfinity(actual.Halfs[1]) && Half.IsNegativeInfinity(actual.Halfs[2]) &&
            actual.Uris is { Length: 3 } && actual.Uris[0] == expected.Uris![0] && actual.Uris[1] is null && actual.Uris[2] == expected.Uris[2],
            $"{stage}: extended scalar value mismatch");
    }

    private static async Task VerifyModernScalarsAndQNameFastPathAsync()
    {
        var ctx = ModernScalarsGateContext.Default;
        var sample = new GateModernScalarsAndQName
        {
            AttrBigInt = BigInteger.Parse("-987654321098765432109876543210", CultureInfo.InvariantCulture),
            AttrRune = new Rune(0x1F600),
            AttrQName = new System.Xml.XmlQualifiedName("GateAttr", "urn:aot-q1"),
            Big = BigInteger.Pow(10, 40) + 123,
            Symbol = new Rune('Ω'),
            Ip = IPAddress.Loopback,
            Net = new IPNetwork(IPAddress.Parse("10.0.0.0"), 8),
            Ep = new IPEndPoint(IPAddress.IPv6Loopback, 8443),
            Tz = TimeZoneInfo.Utc,
            Ci = CultureInfo.InvariantCulture,
            Cx = new Complex(1.5, -2.25),
            Seg = new ArraySegment<byte>([0, 10, 20, 30, 99], 1, 3),
            QName = new System.Xml.XmlQualifiedName("GateElem", "urn:aot-q1"),
            EName = new XmlExpandedName("GateExp", "urn:aot-q2"),
            BigList = [BigInteger.Zero, BigInteger.MinusOne],
            IpArray = [IPAddress.Loopback, null, IPAddress.Parse("2001:db8::1")],
        };

        Require(ctx.TrySerialize(typeof(GateModernScalarsAndQName), sample, out byte[]? utf8) && utf8 is not null,
            "Modern scalars & QName TrySerialize(byte[]) did not engage fast path");
        var abw = new ArrayBufferWriter<byte>();
        Require(ctx.TrySerialize(typeof(GateModernScalarsAndQName), sample, abw) && abw.WrittenSpan.SequenceEqual(utf8!),
            "Modern scalars & QName TrySerialize(IBufferWriter<byte>) mismatch");
        using (var syncMs = new MemoryStream())
        {
            Require(ctx.TrySerialize(typeof(GateModernScalarsAndQName), sample, syncMs) && syncMs.ToArray().AsSpan().SequenceEqual(utf8!),
                "Modern scalars & QName TrySerialize(Stream) mismatch");
        }
        Require(ctx.TrySerializeToString(typeof(GateModernScalarsAndQName), sample, out string? xmlStr) &&
            string.Equals(xmlStr, Encoding.UTF8.GetString(utf8!), StringComparison.Ordinal),
            "Modern scalars & QName TrySerializeToString mismatch");

        var cwBuf = new ArrayBufferWriter<byte>();
        using (var coreWriter = new GateUtf8CoreXmlWriter(cwBuf))
        {
            Require(ctx.TrySerialize(typeof(GateModernScalarsAndQName), sample, coreWriter),
                "Modern scalars & QName CoreXmlWriter TrySerialize did not engage fast path");
            coreWriter.Flush();
        }
        GateModernScalarsAndQName? cwBack = Serializer.Deserialize<GateModernScalarsAndQName>(cwBuf.WrittenSpan, ctx);
        Require(cwBack is not null, "Modern scalars & QName CoreXmlWriter output failed to deserialize");
        AssertGateModernScalarsEqual(sample, cwBack!, "core-writer");

        Require(ctx.TryDeserialize(typeof(GateModernScalarsAndQName), utf8!, out object? backObj) && backObj is GateModernScalarsAndQName,
            "Modern scalars & QName TryDeserialize(span) did not engage fast path");
        AssertGateModernScalarsEqual(sample, (GateModernScalarsAndQName)backObj!, "utf8-span");

        using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(xmlStr!)))
        {
            cr.MoveToContent();
            Require(ctx.TryDeserialize(typeof(GateModernScalarsAndQName), cr, out object? crObj) && crObj is GateModernScalarsAndQName,
                "Modern scalars & QName CoreXmlReader fast path declined");
            AssertGateModernScalarsEqual(sample, (GateModernScalarsAndQName)crObj!, "core-reader");
        }

        var pipe = new Pipe();
        await Serializer.SerializeAsync(pipe.Writer, sample, ctx);
        await pipe.Writer.CompleteAsync();
        GateModernScalarsAndQName? pipeBack = await Serializer.DeserializeAsync<GateModernScalarsAndQName>(pipe.Reader, ctx);
        await pipe.Reader.CompleteAsync();
        Require(pipeBack is not null, "Modern scalars & QName async pipe returned null");
        AssertGateModernScalarsEqual(sample, pipeBack!, "async-pipe");

        Console.WriteLine("  OK modern BCL scalars & prefix-aware QName direct UTF-8 fast path");
    }

    private static async Task VerifyDictionariesAndModernCollectionsFastPathAsync()
    {
        var defaultCtx = GateDictAndModernDefaultContext.Default;
        var metaCtx = GateDictAndModernMetadataContext.Default;
        var dcCtx = GateDcDictAndModernContext.Default;

        var sample = new GateDictAndModernEnvelope
        {
            Id = "AOT-1356",
            IntMap = new Dictionary<string, int>(StringComparer.Ordinal) { ["one"] = 1, ["two"] = 2 },
            FrozenMap = new Dictionary<string, GateDictItem>(StringComparer.Ordinal)
            {
                ["a"] = new GateDictItem { Code = "A1", Quantity = 3 },
            }.ToFrozenDictionary(StringComparer.Ordinal),
            ImmMap = ImmutableDictionary<string, string?>.Empty.Add("k", "val").Add("nil", null),
            NestedMap = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal)
            {
                ["outer"] = new Dictionary<string, int>(StringComparer.Ordinal) { ["inner"] = 9 },
            },
            FrozenCodes = new[] { 10, 20, 30 }.ToFrozenSet(),
            EmptyFrozenCodes = FrozenSet<int>.Empty,
            RoItems = new([new GateDictItem { Code = "R1", Quantity = 5 }]),
            EmptyRoItems = ReadOnlyCollection<GateDictItem>.Empty,
        };

        // 1. GenerationMode.Default direct fast paths (TrySerialize, CoreXmlWriter, PipeWriter, TryDeserialize, CoreXmlReader)
        Require(defaultCtx.TrySerialize(typeof(GateDictAndModernEnvelope), sample, out byte[]? utf8) && utf8 is not null,
            "Dict/modern TrySerialize(byte[]) did not engage fast path");
        string xml = Encoding.UTF8.GetString(utf8!);

        string metaXml = Serializer.Serialize(sample, metaCtx);
        Require(string.Equals(xml, metaXml, StringComparison.Ordinal),
            "Dict/modern Default fast path XML differed from Metadata mode");

        var cwBuf = new ArrayBufferWriter<byte>();
        using (var coreWriter = new GateUtf8CoreXmlWriter(cwBuf))
        {
            Require(defaultCtx.TrySerialize(typeof(GateDictAndModernEnvelope), sample, coreWriter),
                "Dict/modern CoreXmlWriter fast path declined");
            coreWriter.Flush();
        }
        GateDictAndModernEnvelope? cwBack = Serializer.Deserialize<GateDictAndModernEnvelope>(cwBuf.WrittenSpan, defaultCtx);
        Require(cwBack is not null, "Dict/modern CoreXmlWriter output failed to deserialize");
        AssertGateDictAndModernEqual(sample, cwBack!, "default-core-writer");

        Require(defaultCtx.TryDeserialize(typeof(GateDictAndModernEnvelope), utf8!, out object? fastObj) && fastObj is GateDictAndModernEnvelope,
            "Dict/modern TryDeserialize(span) did not engage fast path");
        AssertGateDictAndModernEqual(sample, (GateDictAndModernEnvelope)fastObj!, "default-utf8");

        using (CoreXmlReader cr = defaultCtx.Options.CreateReader(new StringReader(xml)))
        {
            cr.MoveToContent();
            Require(defaultCtx.TryDeserialize(typeof(GateDictAndModernEnvelope), cr, out object? coreObj) && coreObj is GateDictAndModernEnvelope,
                "Dict/modern CoreXmlReader fast path declined");
            AssertGateDictAndModernEqual(sample, (GateDictAndModernEnvelope)coreObj!, "default-core-reader");
        }

        var pipe = new Pipe();
        Require(defaultCtx.TrySerializeAsync(typeof(GateDictAndModernEnvelope), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask) && pipeTask is not null,
            "Dict/modern PipeWriter fast path declined");
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        GateDictAndModernEnvelope? pipeBack = await Serializer.DeserializeAsync<GateDictAndModernEnvelope>(pipe.Reader, defaultCtx);
        await pipe.Reader.CompleteAsync();
        Require(pipeBack is not null, "Dict/modern async pipe returned null");
        AssertGateDictAndModernEqual(sample, pipeBack!, "default-pipe");

        // 2. GenerationMode.Metadata AOT rooting round-trip (zero reflection MakeGenericType/MakeGenericMethod failure under NativeAOT)
        GateDictAndModernEnvelope? metaBack = Serializer.Deserialize<GateDictAndModernEnvelope>(metaXml, metaCtx);
        Require(metaBack is not null, "Dict/modern Metadata deserialization returned null");
        AssertGateDictAndModernEqual(sample, metaBack!, "metadata-aot");

        // 3. Root FrozenDictionary, ImmutableDictionary, FrozenSet, ReadOnlyCollection (both Default fast path & Metadata AOT)
        var rootFrozenDict = new Dictionary<string, GateDictItem>(StringComparer.Ordinal) { ["r"] = new GateDictItem { Code = "RD", Quantity = 7 } }.ToFrozenDictionary(StringComparer.Ordinal);
        Require(defaultCtx.TrySerialize(typeof(FrozenDictionary<string, GateDictItem>), rootFrozenDict, out byte[]? rfdUtf8) && rfdUtf8 is not null,
            "Root FrozenDictionary TrySerialize did not engage fast path");
        Require(defaultCtx.TryDeserialize(typeof(FrozenDictionary<string, GateDictItem>), rfdUtf8!, out object? rfdObj) &&
                rfdObj is FrozenDictionary<string, GateDictItem> rfdBack && string.Equals(rfdBack["r"].Code, "RD", StringComparison.Ordinal),
            "Root FrozenDictionary TryDeserialize mismatch");
        FrozenDictionary<string, GateDictItem>? rfdMeta = Serializer.Deserialize<FrozenDictionary<string, GateDictItem>>(rfdUtf8!, metaCtx);
        Require(rfdMeta is not null && string.Equals(rfdMeta["r"].Code, "RD", StringComparison.Ordinal),
            "Root FrozenDictionary Metadata AOT mismatch");

        var rootFrozenSet = new[] { 101, 202 }.ToFrozenSet();
        Require(defaultCtx.TrySerialize(typeof(FrozenSet<int>), rootFrozenSet, out byte[]? rfsUtf8) && rfsUtf8 is not null,
            "Root FrozenSet TrySerialize did not engage fast path");
        Require(defaultCtx.TryDeserialize(typeof(FrozenSet<int>), rfsUtf8!, out object? rfsObj) &&
                rfsObj is FrozenSet<int> rfsBack && rfsBack.SetEquals(rootFrozenSet),
            "Root FrozenSet TryDeserialize mismatch");
        FrozenSet<int>? rfsMeta = Serializer.Deserialize<FrozenSet<int>>(rfsUtf8!, metaCtx);
        Require(rfsMeta is not null && rfsMeta.SetEquals(rootFrozenSet), "Root FrozenSet Metadata AOT mismatch");

        var rootRo = new ReadOnlyCollection<GateDictItem>([new GateDictItem { Code = "RR", Quantity = 11 }]);
        Require(defaultCtx.TrySerialize(typeof(ReadOnlyCollection<GateDictItem>), rootRo, out byte[]? rroUtf8) && rroUtf8 is not null,
            "Root ReadOnlyCollection TrySerialize did not engage fast path");
        Require(defaultCtx.TryDeserialize(typeof(ReadOnlyCollection<GateDictItem>), rroUtf8!, out object? rroObj) &&
                rroObj is ReadOnlyCollection<GateDictItem> rroBack && rroBack.Count == 1 && string.Equals(rroBack[0].Code, "RR", StringComparison.Ordinal),
            "Root ReadOnlyCollection TryDeserialize mismatch");
        ReadOnlyCollection<GateDictItem>? rroMeta = Serializer.Deserialize<ReadOnlyCollection<GateDictItem>>(rroUtf8!, metaCtx);
        Require(rroMeta is not null && rroMeta.Count == 1 && string.Equals(rroMeta[0].Code, "RR", StringComparison.Ordinal),
            "Root ReadOnlyCollection Metadata AOT mismatch");

        // 4. DataContract dictionary + FrozenSet + ReadOnlyCollection direct UTF-8 fast path under NativeAOT
        var dcSample = new GateDcDictAndModernRecord
        {
            Scores = new Dictionary<string, int>(StringComparer.Ordinal) { ["x"] = 12, ["y"] = 34 },
            FrozenMap = new Dictionary<string, string?>(StringComparer.Ordinal) { ["k"] = "v", ["n"] = null }.ToFrozenDictionary(StringComparer.Ordinal),
            ImmMap = ImmutableDictionary<string, int>.Empty.Add("m", 5),
            Codes = new[] { 7, 8 }.ToFrozenSet(),
            Tags = new(["dc-a", "dc-b"]),
        };
        Require(dcCtx.TrySerialize(typeof(GateDcDictAndModernRecord), dcSample, out byte[]? dcUtf8) && dcUtf8 is not null,
            "DC dict/modern TrySerialize did not engage fast path");
        Require(dcCtx.TryDeserialize(typeof(GateDcDictAndModernRecord), dcUtf8!, out object? dcObj) && dcObj is GateDcDictAndModernRecord,
            "DC dict/modern TryDeserialize did not engage fast path");
        var dcBack = (GateDcDictAndModernRecord)dcObj!;
        Require(dcBack.Scores is { Count: 2 } && dcBack.Scores["y"] == 34 &&
                dcBack.FrozenMap is { Count: 2 } && string.Equals(dcBack.FrozenMap["k"], "v", StringComparison.Ordinal) && dcBack.FrozenMap["n"] is null &&
                dcBack.ImmMap is { Count: 1 } && dcBack.ImmMap["m"] == 5 &&
                dcBack.Codes is { Count: 2 } && dcBack.Codes.Contains(8) &&
                dcBack.Tags is { Count: 2 } && string.Equals(dcBack.Tags[1], "dc-b", StringComparison.Ordinal),
            "DC dict/modern round-trip mismatch");

        var dcPipe = new Pipe();
        Require(dcCtx.TrySerializeAsync(typeof(GateDcDictAndModernRecord), dcSample, dcPipe.Writer, CancellationToken.None, out Task? dcPipeTask) && dcPipeTask is not null,
            "DC dict/modern PipeWriter fast path declined");
        await dcPipeTask!;
        await dcPipe.Writer.CompleteAsync();
        GateDcDictAndModernRecord? dcPipeBack = await Serializer.DeserializeAsync<GateDcDictAndModernRecord>(dcPipe.Reader, dcCtx);
        await dcPipe.Reader.CompleteAsync();
        Require(dcPipeBack is not null && dcPipeBack.Scores is { Count: 2 } && dcPipeBack.Codes is { Count: 2 },
            "DC dict/modern async pipe mismatch");

        Console.WriteLine("  OK dictionaries, FrozenSet<T>, FrozenDictionary<string, T>, and ReadOnlyCollection<T> AOT fast paths");
    }

    private static async Task VerifyNestedParameterizedRecordsFastPathAsync()
    {
        var defaultCtx = GateNestedCtorDefaultContext.Default;
        var metaCtx = GateNestedCtorMetadataContext.Default;

        var line1 = new GateRecOrderLine("SKU-A", 2, 14.50m);
        var line2 = new GateRecOrderLine("SKU-B", 5, 3.25m);
        var order = new GateRecOrder(
            Id: "AOT-ORD-1",
            Customer: new GateRecCustomer(
                Id: "C-7",
                Name: "Ada",
                Billing: new GateRecAddress("10 Main", "London", "SW1"),
                Shipping: new GateRecAddress("20 Side", "Oxford", "OX1")),
            Lines: [line1, line2],
            BySku: new Dictionary<string, GateRecOrderLine>(StringComparer.Ordinal) { ["SKU-A"] = line1, ["SKU-B"] = line2 },
            Note: "aot-ok");

        // 1. FastWrite + Metadata wire parity
        Require(defaultCtx.TrySerialize(typeof(GateRecOrder), order, out byte[]? utf8) && utf8 is not null,
            "Nested positional record TrySerialize did not engage fast path");
        string fastXml = Encoding.UTF8.GetString(utf8!);
        string metaXml = Serializer.Serialize(order, metaCtx);
        Require(string.Equals(fastXml, metaXml, StringComparison.Ordinal),
            "Nested positional record FastWrite vs Metadata XML mismatch");

        // 2. CoreXmlWriter fast path
        var cwBuf = new ArrayBufferWriter<byte>();
        using (var coreWriter = new GateUtf8CoreXmlWriter(cwBuf))
        {
            Require(defaultCtx.TrySerialize(typeof(GateRecOrder), order, coreWriter),
                "Nested positional record CoreXmlWriter fast path declined");
            coreWriter.Flush();
        }
        GateRecOrder? cwBack = Serializer.Deserialize<GateRecOrder>(cwBuf.WrittenSpan, defaultCtx);
        Require(cwBack is not null, "Nested positional record CoreXmlWriter output failed to deserialize");
        AssertGateRecOrderEqual(order, cwBack!, "aot-core-writer");

        // 3. PipeWriter fast path
        var pipe = new Pipe();
        Require(defaultCtx.TrySerializeAsync(typeof(GateRecOrder), order, pipe.Writer, CancellationToken.None, out Task? pipeTask) && pipeTask is not null,
            "Nested positional record PipeWriter fast path declined");
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        GateRecOrder? pipeBack = await Serializer.DeserializeAsync<GateRecOrder>(pipe.Reader, defaultCtx);
        await pipe.Reader.CompleteAsync();
        Require(pipeBack is not null, "Nested positional record PipeReader returned null");
        AssertGateRecOrderEqual(order, pipeBack!, "aot-pipe");

        // 4. FastRead + CoreReader + Metadata deserialization parity
        Require(defaultCtx.TryDeserialize(typeof(GateRecOrder), utf8!, out object? fastObj) && fastObj is GateRecOrder,
            "Nested positional record TryDeserialize(span) did not engage fast path");
        AssertGateRecOrderEqual(order, (GateRecOrder)fastObj!, "aot-fast-read");

        using (CoreXmlReader cr = defaultCtx.Options.CreateReader(new StringReader(fastXml)))
        {
            cr.MoveToContent();
            Require(defaultCtx.TryDeserialize(typeof(GateRecOrder), cr, out object? coreObj) && coreObj is GateRecOrder,
                "Nested positional record CoreXmlReader fast path declined");
            AssertGateRecOrderEqual(order, (GateRecOrder)coreObj!, "aot-core-reader");
        }

        GateRecOrder? metaBack = Serializer.Deserialize<GateRecOrder>(metaXml, metaCtx);
        Require(metaBack is not null, "Nested positional record Metadata deserialization returned null");
        AssertGateRecOrderEqual(order, metaBack!, "aot-metadata");

        // 5. Cyclic positional record TreeNode across FastRead, CoreReader, and Metadata under NativeAOT
        var tree = new GateRecTreeNode(
            "root",
            new GateRecTreeNode("left", new GateRecTreeNode("leaf")),
            [new GateRecTreeNode("c1"), new GateRecTreeNode("c2", new GateRecTreeNode("c2-sub"))]);
        byte[] treeUtf8 = Serializer.SerializeToUtf8Bytes(tree, metaCtx);
        Require(defaultCtx.TryDeserialize(typeof(GateRecTreeNode), treeUtf8, out object? treeFastObj) && treeFastObj is GateRecTreeNode,
            "Cyclic TreeNode TryDeserialize(span) did not engage fast path");
        var treeFast = (GateRecTreeNode)treeFastObj!;
        Require(string.Equals(treeFast.Name, "root", StringComparison.Ordinal) &&
                string.Equals(treeFast.Child?.Child?.Name, "leaf", StringComparison.Ordinal) &&
                treeFast.Children is { Count: 2 } &&
                string.Equals(treeFast.Children[1].Child?.Name, "c2-sub", StringComparison.Ordinal),
            "Cyclic TreeNode FastRead mismatch");

        using (CoreXmlReader tcr = defaultCtx.Options.CreateReader(new StringReader(Encoding.UTF8.GetString(treeUtf8))))
        {
            tcr.MoveToContent();
            Require(defaultCtx.TryDeserialize(typeof(GateRecTreeNode), tcr, out object? treeCoreObj) && treeCoreObj is GateRecTreeNode treeCore &&
                    string.Equals(treeCore.Child?.Child?.Name, "leaf", StringComparison.Ordinal) &&
                    treeCore.Children is { Count: 2 },
                "Cyclic TreeNode CoreXmlReader fast path mismatch");
        }

        GateRecTreeNode? treeMeta = Serializer.Deserialize<GateRecTreeNode>(treeUtf8, metaCtx);
        Require(treeMeta is not null && string.Equals(treeMeta.Child?.Child?.Name, "leaf", StringComparison.Ordinal) && treeMeta.Children is { Count: 2 },
            "Cyclic TreeNode Metadata mismatch");

        Console.WriteLine("  OK nested positional records & cyclic TreeNode AOT fast paths");
    }

    private static async Task VerifyStructsAndTuplesFastPathAsync()
    {
        var defCtx = GateStructDefaultContext.Default;
        var metaCtx = GateStructMetadataContext.Default;
        var dcCtx = GateDcStructContext.Default;

        // 1. Verify zero-boxing IXmlTypedFastPath<T> interface emitted on both XmlSerializer & DataContract contexts
        Require(defCtx is CoreXml.Internal.IXmlTypedFastPath<GateStructPoint> &&
                defCtx is CoreXml.Internal.IXmlTypedFastPath<GateStructPoint?> &&
                defCtx is CoreXml.Internal.IXmlTypedFastPath<GateStructMoney> &&
                defCtx is CoreXml.Internal.IXmlTypedFastPath<KeyValuePair<string, int>> &&
                defCtx is CoreXml.Internal.IXmlTypedFastPath<(int, string, bool)> &&
                defCtx is CoreXml.Internal.IXmlTypedFastPath<(int, int, int, int, int, int, int, int, string)> &&
                dcCtx is CoreXml.Internal.IXmlTypedFastPath<GateDcPointStruct> &&
                dcCtx is CoreXml.Internal.IXmlTypedFastPath<GateDcPointStruct?> &&
                dcCtx is CoreXml.Internal.IXmlTypedFastPath<GateDcRecordStruct>,
            "Structs/tuples AOT contexts missing IXmlTypedFastPath<T>");

        // 2. Root user struct, readonly record struct, Nullable<TStruct> (non-null & null), KeyValuePair, ValueTuple (incl. 9-arity), Tuple
        var pt = new GateStructPoint { X = 11, Y = -22L, Active = true };
        var money = new GateStructMoney(19.95m, "USD");
        var kvp = new KeyValuePair<string, int>("k", 42);
        var vt3 = (7, "seven", true);
        var vt9 = (1, 2, 3, 4, 5, 6, 7, 8, "nine");
        var refTuple = Tuple.Create(3, "three");

        // IBufferWriter<byte>, Stream, string, CoreXmlWriter, CoreXmlReader across Default & Metadata
        var ptBuf = new ArrayBufferWriter<byte>(128);
        Serializer.Serialize(ptBuf, pt, defCtx);
        Require(string.Equals(Encoding.UTF8.GetString(ptBuf.WrittenSpan), Serializer.Serialize(pt, metaCtx), StringComparison.Ordinal),
            "GateStructPoint FastWrite vs Metadata mismatch");
        Require(Serializer.Deserialize<GateStructPoint>(ptBuf.WrittenSpan, defCtx).Equals(pt),
            "GateStructPoint FastRead mismatch");
        Require(Serializer.Deserialize<GateStructPoint>(ptBuf.WrittenSpan, metaCtx).Equals(pt),
            "GateStructPoint Metadata read mismatch");

        GateStructPoint? nullPt = null;
        byte[] nullPtUtf8 = Serializer.SerializeToUtf8Bytes(nullPt, defCtx);
        Require(Encoding.UTF8.GetString(nullPtUtf8).Contains("xsi:nil=\"true\"", StringComparison.Ordinal),
            "Nullable<GateStructPoint> null did not emit xsi:nil");
        Require(Serializer.Deserialize<GateStructPoint?>(nullPtUtf8.AsSpan(), defCtx) is null,
            "Nullable<GateStructPoint> null FastRead mismatch");

        using (var ms = new MemoryStream())
        {
            Serializer.Serialize(ms, money, defCtx);
            ms.Position = 0;
            Require(Serializer.Deserialize<GateStructMoney>(ms, defCtx) == money,
                "GateStructMoney Stream round-trip mismatch");
            ms.Position = 0;
            Require(Serializer.Deserialize<GateStructMoney>(ms, metaCtx) == money,
                "GateStructMoney Metadata Stream round-trip mismatch");
        }

        byte[] kvpUtf8 = Serializer.SerializeToUtf8Bytes(kvp, defCtx);
        KeyValuePair<string, int> kvpFast = Serializer.Deserialize<KeyValuePair<string, int>>(kvpUtf8.AsSpan(), defCtx);
        KeyValuePair<string, int> kvpMeta = Serializer.Deserialize<KeyValuePair<string, int>>(kvpUtf8.AsSpan(), metaCtx);
        Require(string.Equals(Encoding.UTF8.GetString(kvpUtf8), Serializer.Serialize(kvp, metaCtx), StringComparison.Ordinal) &&
                string.Equals(kvpFast.Key, kvp.Key, StringComparison.Ordinal) && kvpFast.Value == kvp.Value &&
                string.Equals(kvpMeta.Key, kvp.Key, StringComparison.Ordinal) && kvpMeta.Value == kvp.Value,
            "KeyValuePair AOT round-trip mismatch");

        byte[] vt3Utf8 = Serializer.SerializeToUtf8Bytes(vt3, defCtx);
        Require(string.Equals(Encoding.UTF8.GetString(vt3Utf8), Serializer.Serialize(vt3, metaCtx), StringComparison.Ordinal) &&
                Serializer.Deserialize<(int, string, bool)>(vt3Utf8.AsSpan(), defCtx) == vt3 &&
                Serializer.Deserialize<(int, string, bool)>(vt3Utf8.AsSpan(), metaCtx) == vt3,
            "ValueTuple 3-arity AOT round-trip mismatch");

        byte[] vt9Utf8 = Serializer.SerializeToUtf8Bytes(vt9, defCtx);
        Require(string.Equals(Encoding.UTF8.GetString(vt9Utf8), Serializer.Serialize(vt9, metaCtx), StringComparison.Ordinal) &&
                Serializer.Deserialize<(int, int, int, int, int, int, int, int, string)>(vt9Utf8.AsSpan(), defCtx) == vt9 &&
                Serializer.Deserialize<(int, int, int, int, int, int, int, int, string)>(vt9Utf8.AsSpan(), metaCtx) == vt9,
            "ValueTuple 9-arity AOT round-trip mismatch");

        byte[] refTupleUtf8 = Serializer.SerializeToUtf8Bytes(refTuple, defCtx);
        Require(string.Equals(Encoding.UTF8.GetString(refTupleUtf8), Serializer.Serialize(refTuple, metaCtx), StringComparison.Ordinal) &&
                Equals(Serializer.Deserialize<Tuple<int, string>>(refTupleUtf8.AsSpan(), defCtx), refTuple) &&
                Equals(Serializer.Deserialize<Tuple<int, string>>(refTupleUtf8.AsSpan(), metaCtx), refTuple),
            "Tuple 2-arity AOT round-trip mismatch");

        // 3. Composite struct/tuple envelope across CoreXmlWriter, CoreXmlReader, PipeWriter, and Metadata
        var env = new GateStructEnvelope
        {
            Direct = pt,
            Optional = new GateStructPoint { X = 33, Y = 44L, Active = false },
            Money = money,
            Points = [pt, null, new GateStructPoint { X = 55, Y = 66L, Active = true }],
            Map = new Dictionary<string, GateStructPoint?>(StringComparer.Ordinal) { ["a"] = pt, ["nil"] = null },
            Pair = kvp,
            Triple = vt3,
        };
        Require(defCtx.TrySerialize(typeof(GateStructEnvelope), env, out byte[]? envUtf8) && envUtf8 is not null,
            "GateStructEnvelope TrySerialize declined");
        string envXml = Encoding.UTF8.GetString(envUtf8!);
        Require(string.Equals(envXml, Serializer.Serialize(env, metaCtx), StringComparison.Ordinal),
            "GateStructEnvelope FastWrite vs Metadata mismatch");

        var cwBuf = new ArrayBufferWriter<byte>();
        using (var cw = new GateUtf8CoreXmlWriter(cwBuf))
        {
            Require(defCtx.TrySerialize(typeof(GateStructEnvelope), env, cw),
                "GateStructEnvelope CoreXmlWriter fast path declined");
            cw.Flush();
        }
        using (CoreXmlReader cr = defCtx.Options.CreateReader(new StringReader(Encoding.UTF8.GetString(cwBuf.WrittenSpan))))
        {
            cr.MoveToContent();
            Require(defCtx.TryDeserialize(typeof(GateStructEnvelope), cr, out object? crObj) && crObj is GateStructEnvelope crEnv &&
                    crEnv.Direct.Equals(pt) && crEnv.Points is { Count: 3 } && crEnv.Points[1] is null && crEnv.Map!["nil"] is null && crEnv.Triple == vt3,
                "GateStructEnvelope CoreXmlReader mismatch");
        }

        var pipe = new Pipe();
        Require(defCtx.TrySerializeAsync(typeof(GateStructEnvelope), env, pipe.Writer, CancellationToken.None, out Task? pipeTask) && pipeTask is not null,
            "GateStructEnvelope PipeWriter fast path declined");
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        GateStructEnvelope? pipeEnv = await Serializer.DeserializeAsync<GateStructEnvelope>(pipe.Reader, defCtx);
        await pipe.Reader.CompleteAsync();
        Require(pipeEnv is not null && pipeEnv.Direct.Equals(pt) && pipeEnv.Money == money && pipeEnv.Points is { Count: 3 } && pipeEnv.Points[1] is null,
            "GateStructEnvelope async Pipe mismatch");

        GateStructEnvelope? metaEnv = Serializer.Deserialize<GateStructEnvelope>(envXml, metaCtx);
        Require(metaEnv is not null && metaEnv.Direct.Equals(pt) && metaEnv.Money == money && metaEnv.Map!["a"]!.Value.Equals(pt),
            "GateStructEnvelope Metadata read mismatch");

        // 4. DataContract [DataContract] struct & readonly record struct (including C# 10 explicit .ctor() default(T) parity!)
        var dcPt = new GateDcPointStruct { X = 123, Y = 456L };
        var dcRec = new GateDcRecordStruct(7, "dc-rec");
        var dcBuf = new ArrayBufferWriter<byte>(128);
        Serializer.Serialize(dcBuf, dcPt, dcCtx);
        Require(Serializer.Deserialize<GateDcPointStruct>(dcBuf.WrittenSpan, dcCtx).Equals(dcPt),
            "GateDcPointStruct AOT round-trip mismatch");

        byte[] dcRecUtf8 = Serializer.SerializeToUtf8Bytes(dcRec, dcCtx);
        Require(Serializer.Deserialize<GateDcRecordStruct>(dcRecUtf8.AsSpan(), dcCtx) == dcRec,
            "GateDcRecordStruct AOT round-trip mismatch");

        GateDcPointStruct? dcNull = null;
        byte[] dcNullUtf8 = Serializer.SerializeToUtf8Bytes(dcNull, dcCtx);
        Require(Serializer.Deserialize<GateDcPointStruct?>(dcNullUtf8.AsSpan(), dcCtx) is null,
            "Nullable<GateDcPointStruct> null AOT round-trip mismatch");

        byte[] dcExplicitOmitted = "<GateDcExplicitCtorStruct xmlns=\"urn:stx:aot-dc-struct\"><Label>ok</Label></GateDcExplicitCtorStruct>"u8.ToArray();
        GateDcExplicitCtorStruct dcExp = Serializer.Deserialize<GateDcExplicitCtorStruct>(dcExplicitOmitted, dcCtx);
        Require(dcExp.X == 0 && string.Equals(dcExp.Label, "ok", StringComparison.Ordinal),
            "GateDcExplicitCtorStruct must use default(T) without calling C# 10 explicit .ctor()");

        Console.WriteLine("  OK zero-boxing structs, Nullable<TStruct>, KeyValuePair, ValueTuple (0..9), Tuple, and [DataContract] struct AOT fast paths");
    }

    private static async Task VerifyPolymorphicFastPathAsync()
    {
        var defaultCtx = GatePolyDefaultContext.Default;
        var metaCtx = GatePolyMetadataContext.Default;
        var xsiCtx = s_polyXsiCtx;
        var xsiMetaCtx = s_polyXsiMetaCtx;
        var customCtx = s_polyCustomCtx;
        var customMetaCtx = s_polyCustomMetaCtx;

        // 1. Default root-only stx:type fast path (abstract & concrete bases)
        GatePolyShape rootShape = new GatePolyFilledCircle { Radius = 4, Fill = "teal" };
        Require(defaultCtx.TrySerialize(typeof(GatePolyShape), rootShape, out byte[]? stxBytes) && stxBytes is not null,
            "Polymorphic stx:type root TrySerialize declined");
        string stxXml = Encoding.UTF8.GetString(stxBytes!);
        Require(string.Equals(stxXml, Serializer.Serialize(rootShape, metaCtx), StringComparison.Ordinal),
            "Polymorphic stx:type FastWrite vs Metadata mismatch");
        Require(defaultCtx.TryDeserialize(typeof(GatePolyShape), stxBytes!, out object? stxBackObj) &&
                stxBackObj is GatePolyFilledCircle { Radius: 4, Fill: "teal" },
            "Polymorphic stx:type TryDeserialize mismatch");

        GatePolyParcelBase concreteBase = new GatePolyParcelBase { Code = "BASE-1" };
        Require(defaultCtx.TrySerialize(typeof(GatePolyParcelBase), concreteBase, out byte[]? baseBytes) && baseBytes is not null,
            "Polymorphic concrete base TrySerialize declined");
        Require(string.Equals(Encoding.UTF8.GetString(baseBytes!), Serializer.Serialize(concreteBase, metaCtx), StringComparison.Ordinal),
            "Polymorphic concrete base FastWrite vs Metadata mismatch");
        Require(defaultCtx.TryDeserialize(typeof(GatePolyParcelBase), baseBytes!, out object? baseBackObj) &&
                baseBackObj is GatePolyParcelBase bBack && bBack.GetType() == typeof(GatePolyParcelBase) && string.Equals(bBack.Code, "BASE-1", StringComparison.Ordinal),
            "Polymorphic concrete base TryDeserialize mismatch");

        // 2. Full composite envelope under xsi:type & custom discriminator (nested, multi-level, collections, dicts)
        var canvas = new GatePolyCanvas
        {
            Title = "AOT-1352",
            Primary = new GatePolyFilledCircle { Radius = 7, Fill = "gold" },
            Highlight = new GatePolyFilledCircle { Radius = 2, Fill = "navy" },
            Items = [new GatePolyCircle { Radius = 3 }, null, new GatePolyRect { Width = 5, Height = 6 }],
            ByKey = new Dictionary<string, GatePolyShape?>(StringComparer.Ordinal)
            {
                ["c"] = new GatePolyCircle { Radius = 9 },
                ["nil"] = null,
            },
            Delivery = new GatePolyExpress { Code = "EXP-9", Days = 2 },
        };

        foreach ((string label, GatePolyDefaultContext ctx, GatePolyMetadataContext mCtx) in new[]
        {
            ("xsi", xsiCtx, xsiMetaCtx),
            ("custom", customCtx, customMetaCtx),
        })
        {
            Require(ctx.TrySerialize(typeof(GatePolyCanvas), canvas, out byte[]? utf8) && utf8 is not null,
                $"Polymorphic {label} TrySerialize(byte[]) declined");
            string xml = Encoding.UTF8.GetString(utf8!);
            Require(string.Equals(xml, Serializer.Serialize(canvas, mCtx), StringComparison.Ordinal),
                $"Polymorphic {label} FastWrite vs Metadata mismatch");

            var abw = new ArrayBufferWriter<byte>(256);
            Require(ctx.TrySerialize(typeof(GatePolyCanvas), canvas, abw) && abw.WrittenSpan.SequenceEqual(utf8!),
                $"Polymorphic {label} IBufferWriter mismatch");

            using (var ms = new MemoryStream())
            {
                Require(ctx.TrySerialize(typeof(GatePolyCanvas), canvas, ms) && ms.ToArray().AsSpan().SequenceEqual(utf8!),
                    $"Polymorphic {label} Stream mismatch");
            }

            var cwBuf = new ArrayBufferWriter<byte>(256);
            using (var cw = new GateUtf8CoreXmlWriter(cwBuf))
            {
                Require(ctx.TrySerialize(typeof(GatePolyCanvas), canvas, cw),
                    $"Polymorphic {label} CoreXmlWriter declined");
                cw.Flush();
            }
            GatePolyCanvas? cwBack = Serializer.Deserialize<GatePolyCanvas>(cwBuf.WrittenSpan, ctx);
            Require(cwBack is not null, $"Polymorphic {label} CoreXmlWriter output failed to deserialize");
            AssertGatePolyCanvasEqual(canvas, cwBack!, $"{label}-core-writer");

            Require(ctx.TryDeserialize(typeof(GatePolyCanvas), utf8!, out object? fastObj) && fastObj is GatePolyCanvas,
                $"Polymorphic {label} TryDeserialize(span) declined");
            AssertGatePolyCanvasEqual(canvas, (GatePolyCanvas)fastObj!, $"{label}-fast-read");

            using (CoreXmlReader cr = ctx.Options.CreateReader(new StringReader(xml)))
            {
                cr.MoveToContent();
                Require(ctx.TryDeserialize(typeof(GatePolyCanvas), cr, out object? coreObj) && coreObj is GatePolyCanvas,
                    $"Polymorphic {label} CoreXmlReader declined");
                AssertGatePolyCanvasEqual(canvas, (GatePolyCanvas)coreObj!, $"{label}-core-reader");
            }

            var pipe = new Pipe();
            Require(ctx.TrySerializeAsync(typeof(GatePolyCanvas), canvas, pipe.Writer, CancellationToken.None, out Task? pipeTask) && pipeTask is not null,
                $"Polymorphic {label} PipeWriter declined");
            await pipeTask!;
            await pipe.Writer.CompleteAsync();
            GatePolyCanvas? pipeBack = await Serializer.DeserializeAsync<GatePolyCanvas>(pipe.Reader, ctx);
            await pipe.Reader.CompleteAsync();
            Require(pipeBack is not null, $"Polymorphic {label} async pipe returned null");
            AssertGatePolyCanvasEqual(canvas, pipeBack!, $"{label}-pipe");
        }

        // 3. Cyclic polymorphic AST
        GatePolyExpr ast = new GatePolyAdd
        {
            Left = new GatePolyLit { Value = 10 },
            Right = new GatePolyAdd { Left = new GatePolyLit { Value = 20 }, Right = new GatePolyLit { Value = 12 } },
        };
        Require(xsiCtx.TrySerialize(typeof(GatePolyExpr), ast, out byte[]? astUtf8) && astUtf8 is not null,
            "Cyclic polymorphic AST TrySerialize declined");
        string astXml = Encoding.UTF8.GetString(astUtf8!);
        Require(string.Equals(astXml, Serializer.Serialize(ast, xsiMetaCtx), StringComparison.Ordinal),
            "Cyclic polymorphic AST FastWrite vs Metadata mismatch");
        Require(xsiCtx.TryDeserialize(typeof(GatePolyExpr), astUtf8!, out object? astBackObj) &&
                astBackObj is GatePolyAdd { Left: GatePolyLit { Value: 10 }, Right: GatePolyAdd { Left: GatePolyLit { Value: 20 }, Right: GatePolyLit { Value: 12 } } },
            "Cyclic polymorphic AST TryDeserialize mismatch");

        using (CoreXmlReader astCr = xsiCtx.Options.CreateReader(new StringReader(astXml)))
        {
            astCr.MoveToContent();
            Require(xsiCtx.TryDeserialize(typeof(GatePolyExpr), astCr, out object? astCrObj) &&
                    astCrObj is GatePolyAdd { Right: GatePolyAdd { Right: GatePolyLit { Value: 12 } } },
                "Cyclic polymorphic AST CoreXmlReader mismatch");
        }

        var astPipe = new Pipe();
        Require(xsiCtx.TrySerializeAsync(typeof(GatePolyExpr), ast, astPipe.Writer, CancellationToken.None, out Task? astPipeTask) && astPipeTask is not null,
            "Cyclic polymorphic AST PipeWriter declined");
        await astPipeTask!;
        await astPipe.Writer.CompleteAsync();
        GatePolyExpr? astPipeBack = await Serializer.DeserializeAsync<GatePolyExpr>(astPipe.Reader, xsiCtx);
        await astPipe.Reader.CompleteAsync();
        Require(astPipeBack is GatePolyAdd { Left: GatePolyLit { Value: 10 }, Right: GatePolyAdd { Right: GatePolyLit { Value: 12 } } },
            "Cyclic polymorphic AST async pipe mismatch");

        // 4. DataContract [KnownType] direct UTF-8 fast path (same-ns, cross-ns d2p1, collections, dict, cyclic, PipeWriter)
        var dcCtx = GateDcPolyContext.Default;
        var dcEnvelope = new GateDcPolyEnvelope
        {
            Primary = new GateDcPolyCrossNs { Name = "beta", Tag = "cross-ns" },
            Items = [new GateDcPolySameNs { Name = "alpha", Count = 4 }, null, new GateDcPolyCrossNs { Name = "beta2", Tag = "x" }],
            ByKey = new Dictionary<string, GateDcPolyBase?>(StringComparer.Ordinal)
            {
                ["a"] = new GateDcPolySameNs { Name = "map-a", Count = 8 },
                ["b"] = new GateDcPolyCrossNs { Name = "map-b", Tag = "t" },
            },
            Tree = new GateDcPolyBranch
            {
                Name = "root",
                Left = new GateDcPolySameNs { Name = "L", Count = 1 },
                Right = new GateDcPolyCrossNs { Name = "R", Tag = "rt" },
            },
        };
        Require(dcCtx.TrySerialize(typeof(GateDcPolyEnvelope), dcEnvelope, out byte[]? dcUtf8) && dcUtf8 is not null,
            "DataContract [KnownType] TrySerialize declined");
        string dcXml = Encoding.UTF8.GetString(dcUtf8!);
        Require(dcXml.Contains("d2p1:GateDcPolyCrossNs", StringComparison.Ordinal),
            "DataContract [KnownType] cross-namespace d2p1 prefix missing: " + dcXml);
        Require(dcCtx.TryDeserialize(typeof(GateDcPolyEnvelope), dcUtf8!, out object? dcBackObj) && dcBackObj is GateDcPolyEnvelope dcBack &&
                dcBack.Primary is GateDcPolyCrossNs { Name: "beta", Tag: "cross-ns" } &&
                dcBack.Items is { Count: 3 } && dcBack.Items[0] is GateDcPolySameNs { Count: 4 } && dcBack.Items[1] is null &&
                dcBack.ByKey is { Count: 2 } && dcBack.ByKey["b"] is GateDcPolyCrossNs { Tag: "t" } &&
                dcBack.Tree is GateDcPolyBranch { Left: GateDcPolySameNs { Count: 1 }, Right: GateDcPolyCrossNs { Tag: "rt" } },
            "DataContract [KnownType] TryDeserialize mismatch");

        var dcPipe = new Pipe();
        Require(dcCtx.TrySerializeAsync(typeof(GateDcPolyEnvelope), dcEnvelope, dcPipe.Writer, CancellationToken.None, out Task? dcPipeTask) && dcPipeTask is not null,
            "DataContract [KnownType] PipeWriter declined");
        await dcPipeTask!;
        await dcPipe.Writer.CompleteAsync();
        GateDcPolyEnvelope? dcPipeBack = await Serializer.DeserializeAsync<GateDcPolyEnvelope>(dcPipe.Reader, dcCtx);
        await dcPipe.Reader.CompleteAsync();
        Require(dcPipeBack is not null && dcPipeBack.Primary is GateDcPolyCrossNs { Tag: "cross-ns" } &&
                dcPipeBack.Tree is GateDcPolyBranch { Right: GateDcPolyCrossNs { Tag: "rt" } },
            "DataContract [KnownType] async pipe mismatch");

        // Fail-closed security check under AOT: unregistered subtype & unknown i:type must throw
        bool threwUnreg = false;
        try { _ = Serializer.Serialize<GateDcPolyBase>(new GateDcPolyUnregistered { Name = "sneaky" }, dcCtx); }
        catch (NotSupportedException) { threwUnreg = true; }
        Require(threwUnreg, "DataContract [KnownType] must reject unregistered runtime subtype");

        bool threwUnknown = false;
        try { _ = Serializer.Deserialize<GateDcPolyBase>("<GateDcPolyBase xmlns=\"urn:stx:aot-dc-poly\" xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\" i:type=\"Evil\" />", dcCtx); }
        catch (XmlProcessingException) { threwUnknown = true; }
        Require(threwUnknown, "DataContract [KnownType] must reject unknown i:type");

#if NET11_0_OR_GREATER
        // 5. C# 15 `closed` hierarchy direct UTF-8 fast path under NativeAOT
        var closedCtx = GateClosedDefaultContext.Default;
        var closedMetaCtx = GateClosedMetadataContext.Default;
        GateClosedEvent closedEv = new GateClosedStarted { Source = "aot-11", Port = 8443 };
        Require(closedCtx.TrySerialize(typeof(GateClosedEvent), closedEv, out byte[]? closedUtf8) && closedUtf8 is not null,
            "C# 15 closed hierarchy TrySerialize declined");
        Require(string.Equals(Encoding.UTF8.GetString(closedUtf8!), Serializer.Serialize(closedEv, closedMetaCtx), StringComparison.Ordinal),
            "C# 15 closed hierarchy FastWrite vs Metadata mismatch");
        Require(closedCtx.TryDeserialize(typeof(GateClosedEvent), closedUtf8!, out object? closedBackObj) &&
                closedBackObj is GateClosedStarted { Source: "aot-11", Port: 8443 },
            "C# 15 closed hierarchy TryDeserialize mismatch");
#endif

        Console.WriteLine("  OK polymorphic, cyclic AST, DataContract [KnownType], and C# 15 closed hierarchy AOT fast paths");
    }

    private static void AssertGatePolyCanvasEqual(GatePolyCanvas expected, GatePolyCanvas actual, string stage)
    {
        Require(string.Equals(actual.Title, expected.Title, StringComparison.Ordinal) &&
                actual.Primary is GatePolyFilledCircle { Radius: 7, Fill: "gold" } &&
                actual.Highlight is GatePolyFilledCircle { Radius: 2, Fill: "navy" } &&
                actual.Items is { Count: 3 } &&
                actual.Items[0] is GatePolyCircle { Radius: 3 } &&
                actual.Items[1] is null &&
                actual.Items[2] is GatePolyRect { Width: 5, Height: 6 } &&
                actual.ByKey is { Count: 2 } &&
                actual.ByKey["c"] is GatePolyCircle { Radius: 9 } &&
                actual.ByKey["nil"] is null &&
                actual.Delivery is GatePolyExpress { Code: "EXP-9", Days: 2 },
            $"{stage}: polymorphic canvas mismatch");
    }

    private static async Task VerifyChoicesAndUnionsFastPathAsync()
    {
        var defCtx = GateChoicesUnionsDefaultContext.Default;
        var metaCtx = GateChoicesUnionsMetadataContext.Default;

        // 1. Choice properties ([XmlElement(typeof(...))] + [XmlChoiceIdentifier], single + collection)
        var choiceDoc = new GateChoiceEnvelope
        {
            Id = "AOT-1353",
            Payload = new GateChoiceCard { Last4 = "4242", Limit = 2500.50m },
            Endpoint = "555-0199",
            EndpointKind = GateChoiceKind.Fax,
            Entries = [new GateChoiceCard { Last4 = "1111", Limit = 100m }, 42, "note"],
            ContactValues = ["a@b.test", "555-0100"],
            ContactKinds = [GateContactChoiceKind.ContactEmail, GateContactChoiceKind.ContactPhone],
        };
        await VerifyGateChoiceOrUnionAllSinksAsync(choiceDoc, defCtx, metaCtx, "choice-envelope", static (back, stage) =>
        {
            Require(string.Equals(back.Id, "AOT-1353", StringComparison.Ordinal) &&
                    back.Payload is GateChoiceCard { Last4: "4242", Limit: 2500.50m } &&
                    string.Equals(back.Endpoint, "555-0199", StringComparison.Ordinal) &&
                    back.EndpointKind == GateChoiceKind.Fax &&
                    back.Entries is { Length: 3 } && back.Entries[0] is GateChoiceCard { Last4: "1111" } &&
                    back.Entries[1] is 42 && string.Equals(back.Entries[2] as string, "note", StringComparison.Ordinal) &&
                    back.ContactValues is { Count: 2 } && back.ContactKinds is [GateContactChoiceKind.ContactEmail, GateContactChoiceKind.ContactPhone],
                $"{stage}: choice envelope mismatch");
        });

        // 2. Heterogeneous [XmlArrayItem(typeof(...))] + jagged NestingLevel + [XmlArray(IsNullable=false)]
        var arrDoc = new GateHeteroArrayDoc
        {
            Items = [new GateChoiceCard { Last4 = "9999", Limit = 9m }, 7, "ok", null],
            SkipNulls = ["keep", null, 5],
            NoNil = null,
            Matrix = [[1, "two", null], [3]],
        };
        await VerifyGateChoiceOrUnionAllSinksAsync(arrDoc, defCtx, metaCtx, "hetero-array", static (back, stage) =>
        {
            Require(back.Items is { Length: 4 } && back.Items[0] is GateChoiceCard { Last4: "9999" } &&
                    back.Items[1] is 7 && string.Equals(back.Items[2] as string, "ok", StringComparison.Ordinal) &&
                    back.Items[3] is null &&
                    back.SkipNulls is { Length: 2 } && string.Equals(back.SkipNulls[0] as string, "keep", StringComparison.Ordinal) &&
                    back.SkipNulls[1] is 5 && back.NoNil is null &&
                    back.Matrix is { Length: 2 } && back.Matrix[0] is [1, "two", null] && back.Matrix[1] is [3],
                $"{stage}: hetero array mismatch");
        });

#if NET11_0_OR_GREATER
        // 3. C# 15 [Union] / [XmlUnion] direct UTF-8 fast path + IXmlTypedFastPath<TUnion> / <TUnion?> under NativeAOT!
        Require(defCtx is CoreXml.Internal.IXmlTypedFastPath<GateFastPetUnion> &&
                defCtx is CoreXml.Internal.IXmlTypedFastPath<GateFastPetUnion?> &&
                defCtx is CoreXml.Internal.IXmlTypedFastPath<GateFastDiscPetUnion> &&
                defCtx is CoreXml.Internal.IXmlTypedFastPath<GateFastExprUnion> &&
                defCtx is CoreXml.Internal.IXmlTypedFastPath<GateFastBoxingFreeUnion>,
            "Union AOT context missing IXmlTypedFastPath<TUnion>");

        var uPet = new GateFastPetUnion(new GateCat { Name = "AotUnionCat", Lives = 9 });
        await VerifyGateChoiceOrUnionAllSinksAsync(uPet, defCtx, metaCtx, "union-tagged", static (back, stage) =>
            Require(back.Value is GateCat { Name: "AotUnionCat", Lives: 9 }, $"{stage}: tagged union mismatch"));

        GateFastPetUnion? uNull = null;
        byte[] uNullUtf8 = Serializer.SerializeToUtf8Bytes(uNull, defCtx);
        Require(string.Equals(Encoding.UTF8.GetString(uNullUtf8), Serializer.Serialize(uNull, metaCtx), StringComparison.Ordinal) &&
                Serializer.Deserialize<GateFastPetUnion?>(uNullUtf8.AsSpan(), defCtx) is null,
            "Nullable<TUnionStruct> null AOT fast path mismatch");

        // DiscriminatorAttribute: default stx:type + xsi:type + custom discriminator
        var discVal = new GateFastDiscPetUnion(new GateDog { Breed = "AotShiba" });
        await VerifyGateChoiceOrUnionAllSinksAsync(discVal, defCtx, metaCtx, "union-disc-stx", static (back, stage) =>
            Require(back.Value is GateDog { Breed: "AotShiba" }, $"{stage}: disc stx union mismatch"));

        await VerifyGateChoiceOrUnionAllSinksAsync(discVal, s_unionXsiCtx, s_unionXsiMetaCtx, "union-disc-xsi", static (back, stage) =>
            Require(back.Value is GateDog { Breed: "AotShiba" }, $"{stage}: disc xsi union mismatch"));

        var customDisc = new GateFastCustomDiscUnion(new GateCat { Name = "CustomDisc", Lives = 8 });
        await VerifyGateChoiceOrUnionAllSinksAsync(customDisc, defCtx, metaCtx, "union-disc-custom", static (back, stage) =>
            Require(back.Value is GateCat { Name: "CustomDisc", Lives: 8 }, $"{stage}: custom disc union mismatch"));

        // Cyclic union AST
        var ast = new GateFastExprUnion(new GateFastExprAdd
        {
            Left = new GateFastExprUnion(new GateFastExprLit { Value = 10 }),
            Right = new GateFastExprUnion(new GateFastExprAdd
            {
                Left = new GateFastExprUnion(new GateFastExprLit { Value = 20 }),
                Right = new GateFastExprUnion(new GateFastExprLit { Value = 12 }),
            }),
        });
        await VerifyGateChoiceOrUnionAllSinksAsync(ast, defCtx, metaCtx, "union-cyclic-ast", static (back, stage) =>
            Require(back.Value is GateFastExprAdd { Left.Value: GateFastExprLit { Value: 10 }, Right.Value: GateFastExprAdd { Right.Value: GateFastExprLit { Value: 12 } } },
                $"{stage}: cyclic union AST mismatch"));

        // Boxing-free custom [Union] struct (zero-boxing IBufferWriter + ReadOnlySpan)
        var bf = new GateFastBoxingFreeUnion(777);
        var bfBuf = new ArrayBufferWriter<byte>(128);
        Serializer.Serialize(bfBuf, bf, defCtx);
        Require(string.Equals(Encoding.UTF8.GetString(bfBuf.WrittenSpan), Serializer.Serialize(bf, metaCtx), StringComparison.Ordinal) &&
                Serializer.Deserialize<GateFastBoxingFreeUnion>(bfBuf.WrittenSpan, defCtx).TryGetValue(out int bfNum) && bfNum == 777,
            "Boxing-free [Union] struct AOT fast path mismatch");
#endif

        Console.WriteLine("  OK choices (+ [XmlChoiceIdentifier]), heterogeneous [XmlArrayItem], and C# [Union]/[XmlUnion] AOT fast paths");
    }

    private static async Task VerifyGateChoiceOrUnionAllSinksAsync<T>(
        T value,
        XmlSerializerContext fastCtx,
        XmlSerializerContext metaCtx,
        string label,
        Action<T, string> verify)
    {
        Require(fastCtx.TrySerialize(typeof(T), value, out byte[]? utf8) && utf8 is not null, $"{label}: TrySerialize(byte[]) declined");
        string xml = Encoding.UTF8.GetString(utf8!);
        Require(string.Equals(xml, Serializer.Serialize(value, metaCtx), StringComparison.Ordinal), $"{label}: FastWrite vs Metadata mismatch");

        var abw = new ArrayBufferWriter<byte>(256);
        Require(fastCtx.TrySerialize(typeof(T), value, abw) && abw.WrittenSpan.SequenceEqual(utf8!), $"{label}: IBufferWriter mismatch");

        using (var ms = new MemoryStream())
        {
            Require(fastCtx.TrySerialize(typeof(T), value, ms) && ms.ToArray().AsSpan().SequenceEqual(utf8!), $"{label}: Stream mismatch");
        }

        var cwBuf = new ArrayBufferWriter<byte>(256);
        using (var cw = new GateUtf8CoreXmlWriter(cwBuf))
        {
            Require(fastCtx.TrySerialize(typeof(T), value, cw), $"{label}: CoreXmlWriter declined");
            cw.Flush();
        }
        verify(Serializer.Deserialize<T>(cwBuf.WrittenSpan, fastCtx)!, $"{label}-core-writer");

        Require(fastCtx.TryDeserialize(typeof(T), utf8!, out object? fastObj) && fastObj is T, $"{label}: TryDeserialize(span) declined");
        verify((T)fastObj!, $"{label}-fast-read");

        using (CoreXmlReader cr = fastCtx.Options.CreateReader(new StringReader(xml)))
        {
            cr.MoveToContent();
            Require(fastCtx.TryDeserialize(typeof(T), cr, out object? coreObj) && coreObj is T, $"{label}: CoreXmlReader declined");
            verify((T)coreObj!, $"{label}-core-reader");
        }

        var pipe = new Pipe();
        Require(fastCtx.TrySerializeAsync(typeof(T), value, pipe.Writer, CancellationToken.None, out Task? pipeTask) && pipeTask is not null,
            $"{label}: PipeWriter declined");
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        T? pipeBack = await Serializer.DeserializeAsync<T>(pipe.Reader, fastCtx);
        await pipe.Reader.CompleteAsync();
        Require(pipeBack is not null, $"{label}: async pipe returned null");
        verify(pipeBack!, $"{label}-pipe");
    }

    private static void AssertGateRecOrderEqual(GateRecOrder expected, GateRecOrder actual, string stage)
    {
        Require(string.Equals(actual.Id, expected.Id, StringComparison.Ordinal) &&
                actual.Customer == expected.Customer &&
                actual.Lines.Count == expected.Lines.Count &&
                actual.Lines[0] == expected.Lines[0] &&
                actual.Lines[1] == expected.Lines[1] &&
                actual.BySku is { Count: 2 } &&
                actual.BySku["SKU-A"] == expected.BySku!["SKU-A"] &&
                actual.BySku["SKU-B"] == expected.BySku!["SKU-B"] &&
                string.Equals(actual.Note, expected.Note, StringComparison.Ordinal),
            $"{stage}: nested positional record mismatch");
    }

    private static void AssertGateDictAndModernEqual(GateDictAndModernEnvelope expected, GateDictAndModernEnvelope actual, string stage)
    {
        Require(string.Equals(actual.Id, expected.Id, StringComparison.Ordinal) &&
                actual.IntMap is { Count: 2 } && actual.IntMap["two"] == 2 &&
                actual.FrozenMap is { Count: 1 } && string.Equals(actual.FrozenMap["a"].Code, "A1", StringComparison.Ordinal) && actual.FrozenMap["a"].Quantity == 3 &&
                actual.ImmMap is { Count: 2 } && string.Equals(actual.ImmMap["k"], "val", StringComparison.Ordinal) && actual.ImmMap["nil"] is null &&
                actual.NestedMap is { Count: 1 } && actual.NestedMap["outer"]["inner"] == 9 &&
                actual.FrozenCodes is { Count: 3 } && actual.FrozenCodes.SetEquals(expected.FrozenCodes!) &&
                ReferenceEquals(actual.EmptyFrozenCodes, FrozenSet<int>.Empty) &&
                actual.RoItems is { Count: 1 } && string.Equals(actual.RoItems[0].Code, "R1", StringComparison.Ordinal) &&
                ReferenceEquals(actual.EmptyRoItems, ReadOnlyCollection<GateDictItem>.Empty),
            $"{stage}: dictionary & modern collections mismatch");
    }

    private static void AssertGateModernScalarsEqual(GateModernScalarsAndQName expected, GateModernScalarsAndQName actual, string stage)
    {
        Require(actual.AttrBigInt == expected.AttrBigInt && actual.AttrRune == expected.AttrRune && actual.AttrQName == expected.AttrQName &&
            actual.Big == expected.Big && actual.Symbol == expected.Symbol && Equals(actual.Ip, expected.Ip) &&
            actual.Net == expected.Net && Equals(actual.Ep, expected.Ep) && string.Equals(actual.Tz?.Id, expected.Tz?.Id, StringComparison.Ordinal) &&
            Equals(actual.Ci, CultureInfo.InvariantCulture) && actual.Cx == expected.Cx &&
            actual.Seg.AsSpan().SequenceEqual(expected.Seg.AsSpan()) &&
            actual.QName == expected.QName && actual.EName == expected.EName &&
            actual.BigList is { Count: 2 } && actual.BigList[1] == BigInteger.MinusOne &&
            actual.IpArray is { Length: 3 } && Equals(actual.IpArray[0], IPAddress.Loopback) && actual.IpArray[1] is null,
            $"{stage}: modern scalars & QName value mismatch");
    }

    private static async Task VerifyPolymorphismAndConverterAsync()
    {
        // Polymorphic base/derived round-trip using generated derived XmlTypeInfo + WithDerivedTypes (zero reflection).
        var polyContext = new PolymorphicGateContext();
        GateShipment baseValue = new PriorityGateShipment { Tracking = "TRK-99", PriorityLevel = 1 };
        string polyXml = Serializer.Serialize<GateShipment>(baseValue, polyContext);
        GateShipment? polyCopy = Serializer.Deserialize<GateShipment>(polyXml, polyContext);
        Require(polyCopy is PriorityGateShipment { Tracking: "TRK-99", PriorityLevel: 1 }, "Polymorphic sync round-trip mismatch: " + polyXml);

        var pipe = new Pipe();
        await Serializer.SerializeAsync<GateShipment>(pipe.Writer, baseValue, polyContext);
        await pipe.Writer.CompleteAsync();
        GateShipment? polyAsync = await Serializer.DeserializeAsync<GateShipment>(pipe.Reader, polyContext);
        await pipe.Reader.CompleteAsync();
        Require(polyAsync is PriorityGateShipment { Tracking: "TRK-99", PriorityLevel: 1 }, "Polymorphic async pipe round-trip mismatch");

        // Custom XmlConverter<T> round-trip using context constructor with custom options.
        var converterContext = new ConverterGateContext(s_converterOptions);
        var tagged = new TaggedRecord { Label = new GateTag { Text = "alpha" }, Count = 7 };
        string tagXml = Serializer.Serialize(tagged, converterContext);
        Require(tagXml.Contains("<Label>tag:alpha</Label>", StringComparison.Ordinal), "Custom converter wire mismatch: " + tagXml);
        TaggedRecord? tagCopy = Serializer.Deserialize<TaggedRecord>(tagXml, converterContext);
        Require(tagCopy is not null && string.Equals(tagCopy.Label.Text, "alpha", StringComparison.Ordinal) && tagCopy.Count == 7, "Custom converter readback mismatch");
        Require(s_prefixTagConverter.Writes == 1 && s_prefixTagConverter.Reads == 1, "Custom converter invocation count mismatch");

        Console.WriteLine("  OK polymorphism + custom XmlConverter<T>");
    }

    private static async Task VerifyHttpXmlContextOverloadsAsync()
    {
        GateContext context = GateContext.Default;
        GateOrder sample = CreateSampleOrder();

        // Direct XmlContent.Create + ReadFromXmlAsync
        using (XmlContent direct = XmlContent.Create(sample, context))
        {
            GateOrder? directCopy = await direct.ReadFromXmlAsync<GateOrder>(context);
            AssertOrderEqual(sample, directCopy, "http-direct-content");
        }

        // HttpClient Get/Post/Put/Patch/Delete context overloads over an in-memory echo handler
        using var handler = new EchoXmlHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://aot.local/") };

        using HttpResponseMessage postResp = await client.PostAsXmlAsync("orders", sample, context);
        postResp.EnsureSuccessStatusCode();
        AssertOrderEqual(sample, await postResp.Content.ReadFromXmlAsync<GateOrder>(context), "http-post");

        GateOrder? got = await client.GetFromXmlAsync<GateOrder>("orders/42", context);
        AssertOrderEqual(sample, got, "http-get");

        using HttpResponseMessage putResp = await client.PutAsXmlAsync("orders/42", sample, context);
        putResp.EnsureSuccessStatusCode();
        AssertOrderEqual(sample, await putResp.Content.ReadFromXmlAsync<GateOrder>(context), "http-put");

        using HttpResponseMessage patchResp = await client.PatchAsXmlAsync("orders/42", sample, context);
        patchResp.EnsureSuccessStatusCode();
        AssertOrderEqual(sample, await patchResp.Content.ReadFromXmlAsync<GateOrder>(context), "http-patch");

        GateOrder? deleted = await client.DeleteFromXmlAsync<GateOrder>("orders/42", context);
        AssertOrderEqual(sample, deleted, "http-delete");

        // Context-backed ReadFromXmlAsAsyncEnumerable and GetFromXmlAsAsyncEnumerable (AOT-safe overloads)
        string listXml = "<List>"
            + Serializer.Serialize(sample, new XmlRootOverride("Item", string.Empty), context)
            + "</List>";
        using (var listContent = new ByteArrayContent(Encoding.UTF8.GetBytes(listXml)))
        {
            listContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            int count = 0;
            await foreach (GateOrder? item in listContent.ReadFromXmlAsAsyncEnumerable<GateOrder>(context))
            {
                AssertOrderEqual(sample, item, "http-async-enumerable-content");
                count++;
            }
            Require(count == 1, $"Expected 1 item from ReadFromXmlAsAsyncEnumerable, got {count}");
        }

        using (var listPost = new ByteArrayContent(Encoding.UTF8.GetBytes(listXml)))
        {
            listPost.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            using HttpResponseMessage seed = await client.PostAsync("orders/list", listPost);
            seed.EnsureSuccessStatusCode();
        }
        int clientCount = 0;
        await foreach (GateOrder? item in client.GetFromXmlAsAsyncEnumerable<GateOrder>("orders/list", context))
        {
            AssertOrderEqual(sample, item, "http-async-enumerable-client");
            clientCount++;
        }
        Require(clientCount == 1, $"Expected 1 item from GetFromXmlAsAsyncEnumerable, got {clientCount}");

        // MTOM/XOP context overloads & zero-spill streaming multipart
        using (MtomXmlContent directMtom = MtomXmlContent.Create(sample, context, startInfo: "application/soap+xml"))
        {
            Require(directMtom.IsMtomContent(), "Expected MtomXmlContent.IsMtomContent() == true");
            using XmlMtomDeserializationResult<GateOrder> directResult =
                await directMtom.ReadFromMtomXmlAsync<GateOrder>(context);
            Require(directResult.Package.AttachmentContentIds.Count == 1,
                $"Expected 1 XOP attachment in direct MtomXmlContent, got {directResult.Package.AttachmentContentIds.Count}");
            AssertOrderEqual(sample, directResult.Value, "http-mtom-direct");
        }

        using var mtomHandler = new EchoContentTypeHandler();
        using var mtomClient = new HttpClient(mtomHandler) { BaseAddress = new Uri("https://aot.local/") };

        using (HttpResponseMessage mtomPost = await mtomClient.PostAsMtomXmlAsync("mtom", sample, context, startInfo: "application/soap+xml"))
        {
            mtomPost.EnsureSuccessStatusCode();
            Require(mtomPost.Content.IsMtomContent(), "Expected POST MTOM response IsMtomContent() == true");
            using XmlMtomDeserializationResult<GateOrder> postResult =
                await mtomPost.Content.ReadFromMtomXmlAsync<GateOrder>(context);
            Require(postResult.Package.AttachmentContentIds.Count == 1, "Expected 1 XOP attachment on POST MTOM");
            AssertOrderEqual(sample, postResult.Value, "http-mtom-post");
        }

        using (HttpResponseMessage mtomPut = await mtomClient.PutAsMtomXmlAsync("mtom", sample, context))
        {
            mtomPut.EnsureSuccessStatusCode();
            using XmlMtomDeserializationResult<GateOrder> putResult =
                await mtomPut.Content.ReadFromMtomXmlAsync<GateOrder>(context);
            AssertOrderEqual(sample, putResult.Value, "http-mtom-put");
        }

        using (XmlMtomDeserializationResult<GateOrder> mtomGet = await mtomClient.GetFromMtomXmlAsync<GateOrder>("mtom", context))
        {
            AssertOrderEqual(sample, mtomGet.Value, "http-mtom-get");
        }

        using (XmlMtomPackageReader mtomPkg = await mtomClient.GetMtomPackageAsync("mtom"))
        {
            Require(mtomPkg.AttachmentContentIds.Count == 1, "Expected 1 attachment from GetMtomPackageAsync");
        }

        byte[] rawAttachment = new byte[1024];
        Array.Fill(rawAttachment, (byte)0x5A);
        using (var pkgContent = new MtomPackageContent(async (writer, token) =>
        {
            await using Stream root = await writer.OpenRootXmlStreamAsync(token).ConfigureAwait(false);
            await root.WriteAsync("<Envelope/>"u8.ToArray(), token).ConfigureAwait(false);
            writer.RegisterAttachment(rawAttachment, "application/octet-stream");
        }))
        {
            using HttpResponseMessage pkgResp = await mtomClient.PostAsync("mtom/pkg", pkgContent);
            pkgResp.EnsureSuccessStatusCode();
            await using XmlMultipartReader mpReader = await pkgResp.Content.ReadAsMultipartReaderAsync();
            int partCount = 0;
            while (await mpReader.ReadNextSectionAsync() is { } section)
            {
                partCount++;
                await using Stream body = section.Body;
                using var copy = new MemoryStream();
                await body.CopyToAsync(copy);
                if (partCount == 2)
                {
                    Require(copy.ToArray().AsSpan().SequenceEqual(rawAttachment), "MtomPackageContent multipart attachment mismatch");
                }
            }
            Require(partCount == 2, $"Expected 2 multipart sections from MtomPackageContent, got {partCount}");
        }

        Console.WriteLine("  OK CoreXml.Http context overloads");
    }

    private static async Task VerifyAspNetCoreContextFormattersAsync()
    {
        GateContext context = GateContext.Default;
        GateOrder sample = CreateSampleOrder();

        // Verify DI registration extension (warning-free XmlSerializerContext overload)
        var services = new ServiceCollection();
        var stubBuilder = new StubMvcCoreBuilder(services);
        stubBuilder.AddCoreXmlFormatters(context);
        using ServiceProvider sp = services.BuildServiceProvider();
        MvcOptions mvcOptions = sp.GetRequiredService<IOptions<MvcOptions>>().Value;
        Require(mvcOptions.InputFormatters.OfType<CoreXmlInputFormatter>().Any(), "Missing registered CoreXmlInputFormatter");
        Require(mvcOptions.OutputFormatters.OfType<CoreXmlOutputFormatter>().Any(), "Missing registered CoreXmlOutputFormatter");

        // Exercise OutputFormatter -> PipeWriter and InputFormatter <- PipeReader directly
        var outputFormatter = new CoreXmlOutputFormatter(context);
        var inputFormatter = new CoreXmlInputFormatter(context);

        var pipe = new Pipe();
        var writeHttp = new DefaultHttpContext();
        writeHttp.Response.Body = pipe.Writer.AsStream();
        writeHttp.Features.Set<IHttpResponseBodyFeature>(new PipeResponseBodyFeature(pipe.Writer));

        var writeContext = new OutputFormatterWriteContext(
            writeHttp,
            static (stream, encoding) => new StreamWriter(stream, encoding, leaveOpen: true),
            typeof(GateOrder),
            sample);
        Require(outputFormatter.CanWriteResult(writeContext), "OutputFormatter declined GateOrder");
        await outputFormatter.WriteResponseBodyAsync(writeContext, Encoding.UTF8);
        await pipe.Writer.CompleteAsync();

        var readHttp = new DefaultHttpContext();
        readHttp.Request.ContentType = "application/xml; charset=utf-8";
        readHttp.Request.Body = pipe.Reader.AsStream();
        readHttp.Features.Set<IRequestBodyPipeFeature>(new PipeRequestBodyFeature(pipe.Reader));

        var readContext = new InputFormatterContext(
            readHttp,
            modelName: string.Empty,
            new ModelStateDictionary(),
            new StubModelMetadata(typeof(GateOrder)),
            static (stream, encoding) => new StreamReader(stream, encoding, leaveOpen: true),
            treatEmptyInputAsDefaultValue: false);
        Require(inputFormatter.CanRead(readContext), "InputFormatter declined GateOrder");
        InputFormatterResult result = await inputFormatter.ReadRequestBodyAsync(readContext, Encoding.UTF8);
        await pipe.Reader.CompleteAsync();

        Require(!result.HasError && result.IsModelSet, "InputFormatter failed to bind GateOrder");
        AssertOrderEqual(sample, result.Model as GateOrder, "aspnetcore-formatters");

        string xml = "<?xml version=\"1.0\" encoding=\"utf-16\"?>" + Serializer.Serialize(sample, context);
        using var bigEndian = new MemoryStream([.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(xml)]);
        var bigHttp = new DefaultHttpContext();
        bigHttp.Request.ContentType = "application/xml; charset=utf-16";
        bigHttp.Request.Body = bigEndian;
        var input = new InputFormatterContext(bigHttp, string.Empty, new ModelStateDictionary(),
            new StubModelMetadata(typeof(GateOrder)), static (s, e) => new StreamReader(s, e, leaveOpen: true));
        var decoded = await inputFormatter.ReadRequestBodyAsync(input);
        AssertOrderEqual(sample, decoded.Model as GateOrder, "aspnetcore-formatters-utf16be");
        Require(bigEndian.CanRead, "The MVC formatter closed the request stream");

        foreach (ProblemDetails problem in new ProblemDetails[]
        {
            new ProblemDetails { Title = "a & b", Status = 409 },
            new ValidationProblemDetails(new Dictionary<string, string[]>(StringComparer.Ordinal) { ["id[0]"] = ["a & b"] }) { Status = 400 }
        })
        {
            problem.Extensions["trace"] = "t42";
            var response = new DefaultHttpContext();
            using var bytes = new MemoryStream();
            response.Response.Body = bytes;
            var ctx = new OutputFormatterWriteContext(response, static (_, _) => throw new InvalidOperationException(),
                typeof(ProblemDetails), problem) { ContentType = "application/problem+xml" };
            Require(outputFormatter.CanWriteResult(ctx), "Declined MVC problem");
            Encoding target = problem is ValidationProblemDetails ? Encoding.Unicode : Encoding.UTF8;
            await outputFormatter.WriteResponseBodyAsync(ctx, target);
            byte[] wire = bytes.ToArray();
            int skip = target.Equals(Encoding.Unicode) ? 2 : 0;
            Require(wire.AsSpan().StartsWith(Encoding.Unicode.GetPreamble()) == (skip == 2), "Unexpected MVC problem BOM");
            string text = target.GetString(wire.AsSpan(skip));
            Require(text.StartsWith("<problem xmlns=\"urn:ietf:rfc:7807\">", StringComparison.Ordinal)
                && text.Contains("a &amp; b", StringComparison.Ordinal) && text.Contains("<trace>t42</trace>", StringComparison.Ordinal)
                && (skip == 0 || text.Contains("<field>id[0]</field>", StringComparison.Ordinal)), "Invalid MVC problem output");
        }

        Console.WriteLine("  OK CoreXml.AspNetCore context formatters");
    }

    private static void VerifyDataContractCollectionsAot()
    {
        const string xml =
            "<GateDataContractCollections xmlns=\"urn:stx:aot-dc\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<Tags><a:string>one</a:string><a:string>two</a:string></Tags>" +
            "<Jobs><a:int>5</a:int><a:int>9</a:int></Jobs>" +
            "<Trail><a:string>bottom</a:string><a:string>top</a:string></Trail>" +
            "</GateDataContractCollections>";
        GateDataContractCollections? parsed = Serializer.Deserialize<GateDataContractCollections>(xml, GateDataContractCollectionsContext.Default);
        Require(parsed is not null &&
                parsed.Tags is { Count: 2 } && parsed.Tags.Contains("one") && parsed.Tags.Contains("two") &&
                parsed.Jobs is { Count: 2 } && parsed.Jobs.Peek() == 5 &&
                parsed.Trail is { Count: 2 } && string.Equals(parsed.Trail.Peek(), "top", StringComparison.Ordinal),
            "L-11 AOT DataContract HashSet/Queue/Stack deserialization mismatch");
        Console.WriteLine("  OK DataContract HashSet/Queue/Stack AOT deserialization");
    }

    private static async Task VerifyDataContractFastPathParityAotAsync()
    {
        var ctx = GateDcFastParityContext.Default;
        var sample = new GateDcFastParityRecord
        {
            Id = "DC-AOT-1",
            Flags = GateDcFlags.Read | GateDcFlags.Write | GateDcFlags.Execute,
            ZeroFlags = default,
            UlongFlags = GateDcUlongFlags.Low | GateDcUlongFlags.High,
            Stamp = new DateTimeOffset(2026, 9, 15, 13, 45, 30, TimeSpan.FromMinutes(-300)),
            OptionalStamp = new DateTimeOffset(2026, 9, 16, 8, 0, 0, TimeSpan.FromMinutes(330)),
            Ch = 'Ω',
            HalfVal = (Half)2.5f,
            I128 = ((Int128)(-1) << 80) + 7,
            U128 = ((UInt128)1 << 90) + 9,
            Date = new DateOnly(2026, 12, 25),
            Time = new TimeOnly(14, 30, 15),
            Link = new Uri("https://aot.local/dc?a=1&b=2", UriKind.Absolute),
            Ver = new Version(10, 0, 16),
            Hex = new XmlHexBinary(new byte[] { 0xCA, 0xFE }),
            Mem = new Memory<byte>(new byte[] { 1, 2, 3 }),
            Rom = new ReadOnlyMemory<byte>(new byte[] { 4, 5 }),
            Tags = new HashSet<string>(StringComparer.Ordinal) { "one", "two" },
            Codes = new HashSet<int> { 10, 20 },
            ReadOnlyTags = new HashSet<string>(StringComparer.Ordinal) { "ro" },
            Items = new Collection<string> { "c1", "c2" },
            ImmNums = [7, 8, 9],
            ImmEmpty = ImmutableArray<int>.Empty,
            ImmStamps = [new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)],
            Note = "aot-init",
        };

        Require(ctx.TrySerialize(typeof(GateDcFastParityRecord), sample, out byte[]? utf8) && utf8 is not null,
            "DC parity AOT TrySerialize did not engage fast path");
        string xml = Encoding.UTF8.GetString(utf8!);
        Require(xml.Contains("<Flags>ReadWrite Execute</Flags>", StringComparison.Ordinal), "DC parity AOT flags greedy mismatch");
        Require(xml.Contains("<ZeroFlags />", StringComparison.Ordinal), "DC parity AOT zero flags self-close mismatch");
        Require(xml.Contains("<OffsetMinutes xmlns=\"http://schemas.datacontract.org/2004/07/System\">-300</OffsetMinutes>", StringComparison.Ordinal), "DC parity AOT DateTimeOffset wire mismatch");
        Require(xml.Contains("<ImmEmpty />", StringComparison.Ordinal), "DC parity AOT empty ImmutableArray wire mismatch");

        Require(ctx.TryDeserialize(typeof(GateDcFastParityRecord), utf8!, out object? backObj) && backObj is GateDcFastParityRecord,
            "DC parity AOT TryDeserialize did not engage fast path");
        var back = (GateDcFastParityRecord)backObj!;
        Require(string.Equals(back.Id, sample.Id, StringComparison.Ordinal) &&
                back.Flags == sample.Flags &&
                back.ZeroFlags == default &&
                back.UlongFlags == sample.UlongFlags &&
                back.Stamp == sample.Stamp &&
                back.OptionalStamp == sample.OptionalStamp &&
                back.Ch == sample.Ch &&
                back.HalfVal == sample.HalfVal &&
                back.I128 == sample.I128 &&
                back.U128 == sample.U128 &&
                back.Date == sample.Date &&
                back.Time == sample.Time &&
                back.Link == sample.Link &&
                back.Ver == sample.Ver &&
                back.Hex.Equals(sample.Hex) &&
                back.Mem.Span.SequenceEqual(sample.Mem.Span) &&
                back.Rom.Span.SequenceEqual(sample.Rom.Span) &&
                back.Tags is { Count: 2 } && back.Tags.Contains("one") &&
                back.Codes is { Count: 2 } && back.Codes.Contains(20) &&
                back.ReadOnlyTags is { Count: 1 } && back.ReadOnlyTags.Contains("ro") &&
                back.Items is { Count: 2 } && string.Equals(back.Items[1], "c2", StringComparison.Ordinal) &&
                !back.ImmNums.IsDefault && back.ImmNums.SequenceEqual(sample.ImmNums) &&
                !back.ImmEmpty.IsDefault && back.ImmEmpty.IsEmpty &&
                back.ImmStamps.Length == 1 && back.ImmStamps[0] == sample.ImmStamps[0] &&
                string.Equals(back.Note, "aot-init", StringComparison.Ordinal),
            "DC parity AOT round-trip mismatch");

        // Verify omitted optional init preserves constructor default initializer via UnsafeAccessor ctor
        byte[] partialXml = Encoding.UTF8.GetBytes("<GateDcFastParityRecord xmlns=\"urn:stx:aot-dc-parity\"><Id>DC-AOT-2</Id></GateDcFastParityRecord>");
        Require(ctx.TryDeserialize(typeof(GateDcFastParityRecord), partialXml, out object? partObj) && partObj is GateDcFastParityRecord part &&
                string.Equals(part.Id, "DC-AOT-2", StringComparison.Ordinal) &&
                string.Equals(part.Note, "default-aot-note", StringComparison.Ordinal),
            "DC parity AOT required-init default preservation mismatch");

        // PipeWriter fast path under NativeAOT
        var pipe = new Pipe();
        Require(ctx.TrySerializeAsync(typeof(GateDcFastParityRecord), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask) && pipeTask is not null,
            "DC parity AOT PipeWriter fast path declined");
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        GateDcFastParityRecord? pipeBack = await Serializer.DeserializeAsync<GateDcFastParityRecord>(pipe.Reader, ctx);
        await pipe.Reader.CompleteAsync();
        Require(pipeBack is not null && pipeBack.Stamp == sample.Stamp && pipeBack.Flags == sample.Flags,
            "DC parity AOT PipeReader round-trip mismatch");

#if NET11_0_OR_GREATER
        var n11Sample = new GateDcNet11Numerics
        {
            Bf = (BFloat16)2.5f,
            D32 = Decimal32.Parse("12.34", System.Globalization.CultureInfo.InvariantCulture),
            D64 = Decimal64.PositiveInfinity,
            D128 = Decimal128.Parse("9876543210.0005", System.Globalization.CultureInfo.InvariantCulture),
            D128Imm = [Decimal128.NegativeZero, Decimal128.PositiveInfinity],
        };
        Require(ctx.TrySerialize(typeof(GateDcNet11Numerics), n11Sample, out byte[]? n11Utf8) && n11Utf8 is not null,
            "DC parity AOT NET11 numerics TrySerialize did not engage fast path");
        Require(ctx.TryDeserialize(typeof(GateDcNet11Numerics), n11Utf8!, out object? n11Obj) && n11Obj is GateDcNet11Numerics n11Back &&
                n11Back.Bf == n11Sample.Bf && n11Back.D32 == n11Sample.D32 &&
                Decimal64.IsPositiveInfinity(n11Back.D64) && n11Back.D128 == n11Sample.D128 &&
                n11Back.D128Imm.Length == 2 && Decimal128.IsNegative(n11Back.D128Imm[0]),
            "DC parity AOT NET11 numerics round-trip mismatch");
#endif

        Console.WriteLine("  OK DataContract SourceGen fast-path parity AOT (enums, DateTimeOffset, extended scalars, sets/ImmutableArray, required init)");
    }

    private static void VerifyXPathSchemaAndSchematron()
    {
        // 1. CoreXml.XPath
        const string catalogXml = "<d:catalog xmlns:d=\"urn:stx:cat\"><d:item price=\"3\">pen</d:item><d:item price=\"12\">book</d:item><d:item price=\"25\">lamp</d:item></d:catalog>";
        using XmlDocument doc = XmlDocument.Parse(catalogXml);
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);
        IReadOnlyList<XmlXPathNode> matched = s_xpathFilterExpr.EvaluateNodeSet(xdoc.RootNode);
        Require(matched.Count == 2, $"XPath expected 2 matched items, got {matched.Count}");
        double sum = s_xpathSumExpr.EvaluateNumber(xdoc.RootNode);
        Require(Math.Abs(sum - 40.0) < 0.0001, $"XPath sum mismatch: {sum}");

        // 2. CoreXml.Schema
        Require(s_compiledSchema.Validate(catalogXml).IsValid, "XSD valid document rejected");
        Require(!s_compiledSchema.Validate("<d:catalog xmlns:d=\"urn:stx:cat\"><d:item price=\"not-an-int\">x</d:item></d:catalog>").IsValid, "XSD invalid document accepted");

        // 3. CoreXml.Schematron (XPath 1.0)
        Require(s_compiledSchematron.Validate(doc).IsValid, "Schematron valid document rejected");
        SchematronReport badSch = s_compiledSchematron.Validate("<d:catalog xmlns:d=\"urn:stx:cat\"><d:item price=\"0\">free</d:item></d:catalog>");
        Require(!badSch.IsValid && badSch.Findings.Count == 1 && string.Equals(badSch.Findings[0].AssertionId, "a-positive", StringComparison.Ordinal), "Schematron failed assert mismatch");

        Console.WriteLine("  OK CoreXml.XPath + Schema + Schematron");
    }

    private static void VerifyLinkingAndXPointer()
    {
        const string gmlNs = "http://www.opengis.net/gml/3.2";
        const string linkXml = """
            <features xmlns:xlink="http://www.w3.org/1999/xlink" xmlns:gml="http://www.opengis.net/gml/3.2">
              <feature gml:id="f-1">
                <meta>ok</meta>
                <geom><pt>P1</pt><pt>P2</pt></geom>
              </feature>
              <ref xlink:type="simple" xlink:href="#f-1" xlink:show="embed" xlink:actuate="onLoad"/>
              <graph xlink:type="extended">
                <arc xlink:type="arc" xlink:from="A" xlink:to="B" priority="1"/>
                <arc xlink:type="arc" xlink:from="A" xlink:to="B" priority="2" use="prohibited"/>
                <arc xlink:type="arc" xlink:from="A" xlink:to="C" priority="1"/>
              </graph>
            </features>
            """;

        using XmlDocument doc = XmlDocument.Parse(linkXml);
        var linkOptions = new XmlLinkOptions { CustomIdAttributes = [XmlExpandedName.Get("id", gmlNs)] };
        XLinkGraph graph = XLinkGraph.Parse(doc, linkOptions);
        Require(graph.SimpleLinks.Count == 1 && graph.ExtendedLinks.Count == 1, "Linking graph counts mismatch");
        XLinkTraversalResult traversal = graph.Traverse("A", linkOptions, applyArcOverrides: true);
        Require(traversal.Steps.Count == 1 && string.Equals(traversal.Steps[0].ToLabel, "C", StringComparison.Ordinal), "Linking arc override mismatch");

        XmlFragmentResolver resolver = XmlFragmentResolver.BuildIdIndex(doc, linkOptions);
        Require(string.Equals(resolver.Resolve("#f-1").LocalName, "feature", StringComparison.Ordinal), "Linking gml:id shorthand mismatch");
        Require(string.Equals(resolver.Resolve("element(f-1/2/2)").GetInnerText(), "P2", StringComparison.Ordinal), "Linking XPointer element() mismatch");

        using var policy = new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"]);
        Require(policy.EvaluateUri(new Uri("https://docs.example.com/a.xml")).IsAllowed, "SSRF policy rejected allowed host");
        Require(!policy.EvaluateUri(new Uri("https://169.254.169.254/latest/meta-data/")).IsAllowed, "SSRF policy allowed link-local metadata IP");
        Require(!policy.EvaluateUri(new Uri("https://[::ffff:127.0.0.1]/a.xml")).IsAllowed, "SSRF policy allowed IPv4-mapped loopback IP");

        Console.WriteLine("  OK CoreXml.Linking (XLink + XPointer element() + gml:id + SSRF policy)");
    }

    private static void VerifyCatalogsOfflineSchema()
    {
        const string oasisCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <uri name="http://example.invalid/aot/types.xsd" uri="schemas/types.xsd"/>
              <public publicId="-//STX//AOT Catalog//EN" uri="schemas/types.xsd"/>
            </catalog>
            """;

        const string typesXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:stx:aot:types" elementFormDefault="qualified">
              <xs:simpleType name="NonEmptyToken">
                <xs:restriction base="xs:string">
                  <xs:minLength value="1"/>
                </xs:restriction>
              </xs:simpleType>
            </xs:schema>
            """;

        const string rootXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" xmlns:t="urn:stx:aot:types" targetNamespace="urn:stx:aot:root" elementFormDefault="qualified">
              <xs:import namespace="urn:stx:aot:types" schemaLocation="http://example.invalid/aot/types.xsd"/>
              <xs:element name="doc" type="t:NonEmptyToken"/>
            </xs:schema>
            """;

        XmlCatalog catalog = XmlCatalog.Parse(oasisCatalog);
        Require(catalog.TryResolveUri("http://example.invalid/aot/types.xsd", out string? mapped) && string.Equals(mapped, "schemas/types.xsd", StringComparison.Ordinal),
            "Catalog URI lookup failed");
        Require(catalog.TryResolvePublic("  -//STX//AOT\tCatalog//EN  ", out string? pubMapped) && string.Equals(pubMapped, "schemas/types.xsd", StringComparison.Ordinal),
            "Catalog public ID normalized lookup failed");

        byte[] typesBytes = Encoding.UTF8.GetBytes(typesXsd);
        var resolver = new CatalogSchemaResolver(catalog, key => string.Equals(key, "schemas/types.xsd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)typesBytes : null);
        var schemaSet = new XmlSchemaSet();
        schemaSet.Add("urn:stx:aot:root", rootXsd);
        XmlCompiledSchema compiled = schemaSet.Compile(new XmlSchemaCompilationOptions { Resolver = resolver });
        Require(compiled.Validate("<doc xmlns=\"urn:stx:aot:root\">ok</doc>").IsValid, "Catalog-backed offline XSD rejected valid doc");
        Require(!compiled.Validate("<doc xmlns=\"urn:stx:aot:root\"></doc>").IsValid, "Catalog-backed offline XSD accepted invalid doc");

        Console.WriteLine("  OK CoreXml.Catalogs (offline OASIS lookup + XSD 1.0 compile)");
    }

    private static void VerifySvgSanitizer()
    {
        var sanitizer = new SvgSanitizer();
        const string input = "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"0 0 10 10\"><defs><circle id=\"c\" r=\"2\"/></defs><script>alert(1)</script><use xlink:href=\"#c\" onclick=\"evil()\"/></svg>";
        string clean = sanitizer.Sanitize(input, out SvgSanitizationReport report);
        Require(!clean.Contains("script", StringComparison.OrdinalIgnoreCase) && !clean.Contains("onclick", StringComparison.OrdinalIgnoreCase)
            && clean.Contains("xlink:href=\"#c\"", StringComparison.Ordinal) && report.StrippedElementCount == 1 && report.StrippedAttributeCount == 1,
            "SvgSanitizer AOT round-trip mismatch: " + clean);
        Console.WriteLine("  OK CoreXml.Svg.Sanitizer");
    }

    private static void VerifyTriviaRoundTripAndPatch()
    {
        const string input = "<?xml version='1.0' encoding='utf-8'?>\r\n<!-- keep &amp; --><Project><ItemGroup><PackageReference Include=\"Foo\" Version='1.0.0'/></ItemGroup></Project>\r\n";
        byte[] utf8 = Encoding.UTF8.GetBytes(input);
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(utf8);
        Require(doc.ToUtf8Bytes().AsSpan().SequenceEqual(utf8), "Trivia round-trip byte mismatch");

        XmlTriviaElement pkg = doc.Root.Descendants("PackageReference").First();
        XmlTriviaAttribute version = pkg.GetAttribute("Version")!;
        byte[] patched = new XmlSpanPatcher(doc)
            .ReplaceAttributeValue(version, "2.0.0")
            .ToUtf8Bytes();
        string patchedText = Encoding.UTF8.GetString(patched);
        Require(patchedText.Contains("Version='2.0.0'", StringComparison.Ordinal)
            && patchedText.Contains("<!-- keep &amp; -->", StringComparison.Ordinal),
            "Trivia minimal-diff patch mismatch");

        Console.WriteLine("  OK CoreXml.Trivia (round-trip + minimal-diff patch)");
    }

    private static void VerifyCryptographyRoundTrips()
    {
        Require(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.RsaPssSha384), "Expected RSA-PSS-SHA384 supported");
        Require(XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.EcdsaSha384), "Expected ECDSA-SHA384 supported");
        Require(!XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.Ed25519), "Expected Ed25519 unsupported by default");
        Require(XmlCryptoProviderCapabilities.IsSupported(XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap), "Expected ECDH-ES HKDF-SHA384 AES-256-KW supported");
        Require(!XmlCryptoProviderCapabilities.IsSupported(XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap), "Expected X25519 unsupported by default");

        GateOrder sample = CreateSampleOrder();
        byte[] rawUtf8 = Serializer.SerializeToUtf8Bytes(sample, GateContext.Default);
        byte[] c14n = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(rawUtf8);
        byte[] digest = Utf8Canonicalizer.ComputeDigest(rawUtf8, XmlDigestAlgorithm.Sha384);
        Require(c14n.Length > 0 && digest.Length == 48, "C14N/SHA-384 digest failed");

        DateTimeOffset now = DateTimeOffset.UtcNow;
        using RSA rsa = RSA.Create(3072);
        var certReq = new CertificateRequest("CN=aot-gate.example.invalid", rsa, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        certReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        using X509Certificate2 cert = certReq.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));

        // 1. Strict classical enveloped XMLDSig (RSA-PSS-SHA384 >= 3072) sign -> preflight -> verify -> AOT context deserialize
        XmlTargetSelector target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Order", "urn:stx:aot-gate"));
        XmlSigningCredentials creds = XmlSigningCredentials.FromCertificate(cert);
        var strictSignOpts = new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1 };
        var strictVerifyOpts = new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1 };
        byte[] signed = XmlEnvelopedSignature.SerializeAndSign(sample, target, creds, GateContext.Default, strictSignOpts);

        XmlSecurityPreflightResult preflight = XmlSecurityPreflight.Analyze(
            signed, target, signatureProfile: XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1);
        Require(preflight.TargetLength > 0 && preflight.ReferenceCount == 1
            && preflight.TargetName == new XmlExpandedName("Order", "urn:stx:aot-gate"),
            "XmlSecurityPreflight returned unexpected summary");

        var trustPolicy = new PinnedCertificateTrustPolicy([cert]);
        using (VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(signed, target, trustPolicy, strictVerifyOpts))
        {
            GateOrder? verifiedOrder = verified.Deserialize<GateOrder>(GateContext.Default);
            AssertOrderEqual(sample, verifiedOrder, "crypto-xmldsig");
        }

        // 2. Strict classical XML Encryption 1.1 AES-256-GCM + RSA-OAEP-SHA256 (>= 3072) encrypt -> decrypt -> AOT context deserialize
        XmlEncryptionRecipient recipient = XmlEncryptionRecipient.FromCertificate(cert, keyName: "aot-key");
        var strictEncOpts = new XmlEncryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1 };
        var strictDecOpts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1 };
        byte[] encrypted = XmlEncryption.SerializeAndEncrypt(sample, recipient, GateContext.Default, strictEncOpts);
        var decryptResolver = StaticRsaDecryptionKeyResolver.FromCertificate(cert, keyId: "aot-key");
        XmlTargetSelector encSelector = XmlTargetSelector.ForElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));
        using (DecryptedXmlResult decrypted = XmlEncryption.Decrypt(encrypted, encSelector, decryptResolver, strictDecOpts))
        {
            GateOrder? decryptedOrder = decrypted.DeserializeDecrypted<GateOrder>(GateContext.Default);
            AssertOrderEqual(sample, decryptedOrder, "crypto-xmlenc");
        }

        // 3. Strict classical ECDSA-SHA384 (P-384) enveloped round-trip (IEEE P1363)
        using (ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP384))
        {
            var ecReq = new CertificateRequest("CN=aot-ec.example.invalid", ecdsa, HashAlgorithmName.SHA384);
            ecReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
            using X509Certificate2 ecCert = ecReq.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
            var ecSignOpts = new XmlSigningOptions
            {
                Profile = XmlSignatureProfile.EnvelopedEcdsaSha384ExcC14nV1,
                SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha384,
                DigestAlgorithm = XmlDigestAlgorithm.Sha384,
            };
            byte[] ecSigned = XmlEnvelopedSignature.SerializeAndSign(sample, target, XmlSigningCredentials.FromEcdsa(ecdsa, ecCert), GateContext.Default, ecSignOpts);
            using VerifiedXmlSelection ecVerified = XmlEnvelopedSignature.Verify(
                ecSigned,
                target,
                new PinnedCertificateTrustPolicy([ecCert]),
                new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedEcdsaSha384ExcC14nV1 });
            AssertOrderEqual(sample, ecVerified.Deserialize<GateOrder>(GateContext.Default), "crypto-ecdsa-p384");
        }

        // 4. Strict classical RSA-PSS-SHA384 enveloped round-trip
        var pssSignOpts = new XmlSigningOptions
        {
            Profile = XmlSignatureProfile.EnvelopedRsaPssSha384ExcC14nV1,
            SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha384,
            DigestAlgorithm = XmlDigestAlgorithm.Sha384,
        };
        byte[] pssSigned = XmlEnvelopedSignature.SerializeAndSign(sample, target, creds, GateContext.Default, pssSignOpts);
        using (VerifiedXmlSelection pssVerified = XmlEnvelopedSignature.Verify(
            pssSigned,
            target,
            trustPolicy,
            new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedRsaPssSha384ExcC14nV1 }))
        {
            AssertOrderEqual(sample, pssVerified.Deserialize<GateOrder>(GateContext.Default), "crypto-rsa-pss");
        }

        // 5. HMAC-SHA256 LAU over canonicalized XML + Inclusive C14N 1.0 with comments
        byte[] lauKey = RandomNumberGenerator.GetBytes(32);
        var c14nCommentsOpts = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments };
        byte[] withCommentUtf8 = Encoding.UTF8.GetBytes("<!--header-->" + Encoding.UTF8.GetString(rawUtf8));
        byte[] c14nWithComments = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(withCommentUtf8, c14nCommentsOpts);
        Require(Encoding.UTF8.GetString(c14nWithComments).StartsWith("<!--header-->\n", StringComparison.Ordinal), "InclusiveC14n10WithComments mismatch");
        byte[] mac = XmlHmacLauAuthenticator.ComputeCanonicalMac(withCommentUtf8, lauKey, XmlHmacAlgorithm.HmacSha256, c14nCommentsOpts);
        Require(XmlHmacLauAuthenticator.VerifyCanonicalMac(withCommentUtf8, lauKey, mac, XmlHmacAlgorithm.HmacSha256, c14nCommentsOpts), "HMAC-SHA256 LAU verify failed");

        // 6. Strict classical ECDH-ES (P-384) + HKDF-SHA384 + AES-256-KW + AES-256-GCM round-trip
        using (ECDiffieHellman recEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384))
        {
            var ecdhEncOpts = new XmlEncryptionOptions
            {
                Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfSha384V1,
                ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
                KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap,
            };
            var ecdhDecOpts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfSha384V1 };
            byte[] ecdhEnc = XmlEncryption.SerializeAndEncrypt(
                sample,
                XmlEncryptionRecipient.FromEcdhPublicKey(recEcdh, keyName: "ecdh-aot"),
                GateContext.Default,
                ecdhEncOpts);
            var ecdhResolver = StaticEcdhDecryptionKeyResolver.FromEcdh(recEcdh, keyId: "ecdh-aot");
            using DecryptedXmlResult ecdhDec = XmlEncryption.Decrypt(ecdhEnc, encSelector, ecdhResolver, ecdhDecOpts);
            AssertOrderEqual(sample, ecdhDec.DeserializeDecrypted<GateOrder>(GateContext.Default), "crypto-ecdh-es-hkdf");
        }

        Console.WriteLine("  OK CoreXml.Cryptography (C14N/1.0+Comments + Preflight + RSA/PSS/ECDSA + HMAC-LAU + RSA-OAEP/ECDH-ES)");
    }

    private static void VerifyPackagingZipRoundTrips()
    {
        // 1. OCF stored-first mimetype + streaming XML entry round-trip
        using (var ocfStream = new MemoryStream())
        {
            using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ocfStream, leaveOpen: true))
            {
                writer.WriteStoredFirstEntry("application/epub+zip");
                using XmlZipXmlPartWriter xmlWriter = writer.OpenXmlWriter("META-INF/container.xml");
                xmlWriter.XmlDeclaration();
                xmlWriter.StartElement("container");
                xmlWriter.Attribute("version", "1.0");
                xmlWriter.StartElement("rootfiles");
                xmlWriter.StartElement("rootfile");
                xmlWriter.Attribute("full-path", "content.opf");
                xmlWriter.EndElement();
                xmlWriter.EndElement();
                xmlWriter.EndElement();
                xmlWriter.Complete();
                writer.Finish();
            }

            ocfStream.Position = 0;
            using XmlZipPackageReader reader = XmlZipPackageReader.Open(ocfStream, leaveOpen: true);
            reader.ValidateStoredFirstEntry("application/epub+zip");
            using XmlDocument container = reader.ReadXmlDocument("META-INF/container.xml");
            Require(container.RootElement.LocalNameEquals("container"u8), "OCF container root mismatch");
        }

        // 2. OPC [Content_Types].xml + _rels/.rels + per-part .rels + streaming part write/read
        using (var opcStream = new MemoryStream())
        {
            using (OpcPackageWriter writer = OpcPackageWriter.Create(opcStream, leaveOpen: true))
            {
                writer.AddPackageRelationship("rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument", "xl/workbook.xml");
                writer.AddPartRelationship("xl/workbook.xml", "rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet", "worksheets/sheet1.xml");
                using (XmlZipXmlPartWriter wb = writer.OpenPartXmlWriter("xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"))
                {
                    wb.XmlDeclaration();
                    wb.StartElement("workbook");
                    wb.EndElement();
                    wb.Complete();
                }
                using (XmlZipXmlPartWriter ws = writer.OpenPartXmlWriter("xl/worksheets/sheet1.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))
                {
                    ws.XmlDeclaration();
                    ws.StartElement("worksheet");
                    ws.StartElement("t");
                    ws.Attribute("xml:space", "preserve");
                    ws.Text("  hello  ");
                    ws.EndElement();
                    ws.EndElement();
                    ws.Complete();
                }
                writer.Finish();
            }

            opcStream.Position = 0;
            using OpcPackageReader reader = OpcPackageReader.Open(opcStream, leaveOpen: true);
            Require(reader.PackageRelationships.Count == 1
                && string.Equals(reader.PackageRelationships[0].ResolvedTarget, "xl/workbook.xml", StringComparison.Ordinal),
                "OPC package relationship mismatch");
            Require(reader.GetPartRelationships("xl/workbook.xml").Count == 1, "OPC part relationship mismatch");
            using XmlZipXmlPartReader partReader = reader.OpenPartXmlReader("xl/worksheets/sheet1.xml");
            bool sawText = false;
            while (partReader.Read())
            {
                if (partReader.TokenType == XmlTokenType.Text && string.Equals(partReader.GetString(), "  hello  ", StringComparison.Ordinal))
                    sawText = true;
            }
            Require(sawText, "OPC streaming xml:space=preserve text mismatch");
        }

        Console.WriteLine("  OK CoreXml.Packaging.Zip (OCF mimetype-first + OPC + streaming XML)");
    }

    private static async Task VerifyJsonAndAspNetCoreBridgeAsync()
    {
        // 1. CoreXml.Json schema/context-guided XML <-> JSON round-trip
        var sampleLine = new GateLine { Sku = "SKU-42", Quantity = 3, Price = 19.95m };
        byte[] sampleXml = Serializer.SerializeToUtf8Bytes(sampleLine, GateContext.Default);
        var jsonBuf = new ArrayBufferWriter<byte>();
        s_lineTranscoder.XmlToJson(sampleXml, jsonBuf);
        Require(jsonBuf.WrittenCount > 0 && Encoding.UTF8.GetString(jsonBuf.WrittenSpan).Contains("SKU-42", StringComparison.Ordinal),
            "XmlJsonTranscoder FromContext XmlToJson mismatch");
        var xmlBackBuf = new ArrayBufferWriter<byte>();
        s_lineTranscoder.JsonToXml(jsonBuf.WrittenSpan, xmlBackBuf);
        GateLine? roundTripped = Serializer.Deserialize<GateLine>(xmlBackBuf.WrittenSpan, GateContext.Default);
        Require(roundTripped is { Sku: "SKU-42", Quantity: 3, Price: 19.95m }, "json-from-context round-trip mismatch");

        // 2. CoreXml.Json FHIR R4 directory profile + CoreXml.Json.AspNetCore FhirDirectoryBridge
        byte[] fhirXml = "<Organization xmlns=\"http://hl7.org/fhir\"><id value=\"org-1\"/><active value=\"true\"/><name value=\"Synthetic Clinic\"/></Organization>"u8.ToArray();

        var toJsonPipeIn = new Pipe();
        await toJsonPipeIn.Writer.WriteAsync(fhirXml);
        await toJsonPipeIn.Writer.CompleteAsync();
        var toJsonPipeOut = new Pipe();
        var httpToJson = new DefaultHttpContext();
        httpToJson.Request.ContentType = "application/fhir+xml; charset=utf-8";
        httpToJson.Request.Headers.Accept = "application/fhir+json";
        httpToJson.Request.Body = toJsonPipeIn.Reader.AsStream();
        httpToJson.Request.ContentLength = fhirXml.Length;
        httpToJson.Features.Set<IRequestBodyPipeFeature>(new PipeRequestBodyFeature(toJsonPipeIn.Reader));
        httpToJson.Response.Body = toJsonPipeOut.Writer.AsStream();
        httpToJson.Features.Set<IHttpResponseBodyFeature>(new PipeResponseBodyFeature(toJsonPipeOut.Writer));
        await s_fhirBridge.TranscodeAsync(httpToJson);
        await toJsonPipeOut.Writer.CompleteAsync();
        await toJsonPipeIn.Reader.CompleteAsync();

        byte[] fhirJson;
        using (var ms = new MemoryStream())
        {
            await toJsonPipeOut.Reader.CopyToAsync(ms);
            await toJsonPipeOut.Reader.CompleteAsync();
            fhirJson = ms.ToArray();
        }
        string fhirJsonText = Encoding.UTF8.GetString(fhirJson);
        Require(httpToJson.Response.StatusCode == 200
            && fhirJsonText.Contains("\"resourceType\":\"Organization\"", StringComparison.Ordinal)
            && fhirJsonText.Contains("\"Synthetic Clinic\"", StringComparison.Ordinal),
            "FhirDirectoryBridge XML->JSON mismatch: " + fhirJsonText);

        var toXmlPipeIn = new Pipe();
        await toXmlPipeIn.Writer.WriteAsync(fhirJson);
        await toXmlPipeIn.Writer.CompleteAsync();
        var toXmlPipeOut = new Pipe();
        var httpToXml = new DefaultHttpContext();
        httpToXml.Request.ContentType = "application/fhir+json; charset=utf-8";
        httpToXml.Request.Headers.Accept = "application/fhir+xml";
        httpToXml.Request.Body = toXmlPipeIn.Reader.AsStream();
        httpToXml.Request.ContentLength = fhirJson.Length;
        httpToXml.Features.Set<IRequestBodyPipeFeature>(new PipeRequestBodyFeature(toXmlPipeIn.Reader));
        httpToXml.Response.Body = toXmlPipeOut.Writer.AsStream();
        httpToXml.Features.Set<IHttpResponseBodyFeature>(new PipeResponseBodyFeature(toXmlPipeOut.Writer));
        await s_fhirBridge.TranscodeAsync(httpToXml);
        await toXmlPipeOut.Writer.CompleteAsync();
        await toXmlPipeIn.Reader.CompleteAsync();

        string fhirXmlBack;
        using (var ms = new MemoryStream())
        {
            await toXmlPipeOut.Reader.CopyToAsync(ms);
            await toXmlPipeOut.Reader.CompleteAsync();
            fhirXmlBack = Encoding.UTF8.GetString(ms.ToArray());
        }
        Require(httpToXml.Response.StatusCode == 200
            && fhirXmlBack.Contains("Synthetic Clinic", StringComparison.Ordinal)
            && fhirXmlBack.Contains("http://hl7.org/fhir", StringComparison.Ordinal),
            "FhirDirectoryBridge JSON->XML mismatch: " + fhirXmlBack);

        Console.WriteLine("  OK CoreXml.Json + CoreXml.Json.AspNetCore");
    }

#if NET11_0_OR_GREATER
    private static async Task VerifyCompressionNet11Async()
    {
        GateOrder sample = CreateSampleOrder();

        // 1. ZstandardPipeWriter + ZstandardPipeReader streaming round-trip
        var wire = new Pipe();
        await using (var zstdWriter = new ZstandardPipeWriter(wire.Writer, leaveOpen: true))
        {
            await zstdWriter.SerializeAsync(sample, GateContext.Default);
        }
        await wire.Writer.CompleteAsync();

        using (var zstdReader = new ZstandardPipeReader(wire.Reader, leaveOpen: true, maxDecompressedBytes: 1_048_576))
        {
            GateOrder? restored = await Serializer.DeserializeAsync<GateOrder>(zstdReader, GateContext.Default);
            AssertOrderEqual(sample, restored, "compression-zstd-pipe");
        }
        await wire.Reader.CompleteAsync();

        // 2. ZstdXmlDirectoryBuilder + ZstdXmlDirectoryStore precompressed frames
        using var builder = new ZstdXmlDirectoryBuilder<string>("<Directory>"u8, "</Directory>"u8);
        builder.Add("ord-42", sample, GateContext.Default);
        using ZstdXmlDirectoryStore<string> store = builder.Build(version: 1);
        Require(store.Count == 1 && store.CompressedBytes > 0, "ZstdXmlDirectoryStore empty");

        var outPipe = new Pipe();
        await store.WriteDecompressedAsync(outPipe.Writer);
        await outPipe.Writer.CompleteAsync();
        using var outMs = new MemoryStream();
        await outPipe.Reader.CopyToAsync(outMs);
        await outPipe.Reader.CompleteAsync();
        string dirXml = Encoding.UTF8.GetString(outMs.ToArray());
        Require(dirXml.StartsWith("<Directory>", StringComparison.Ordinal)
            && dirXml.Contains("ORD-42", StringComparison.Ordinal)
            && dirXml.EndsWith("</Directory>", StringComparison.Ordinal),
            "ZstdXmlDirectoryStore decompressed output mismatch");

        Console.WriteLine("  OK CoreXml.Compression (Zstandard Pipe + DirectoryStore)");
    }
#endif

    private static async Task VerifyUnionContractsAsync()
    {
        // Manual AOT union contract on both net10.0 and net11.0 via XmlSerializerContext (zero IL2026/IL3050)
        var manualContext = new ManualGateUnionContext();
        var manualVal = new ManualGateUnion(new GateCat { Name = "AotCat", Lives = 9 });
        string manualXml = Serializer.Serialize(manualVal, manualContext);
        var manualBack = Serializer.Deserialize<ManualGateUnion>(manualXml, manualContext);
        Require(manualBack.Value is GateCat { Name: "AotCat", Lives: 9 }, "Manual AOT union round-trip failed");

        // Open-generic derived type polymorphism under NativeAOT/trimming on both net10.0 and net11.0
        var openGenContext = OpenGenGateContext.Default;
        GateOpenGenBase<int> genPoly = new GateOpenGenDerived<int> { Label = "aot-gen", Payload = 777 };
        string genPolyXml = Serializer.Serialize(genPoly, openGenContext);
        var genPolyBack = Serializer.Deserialize<GateOpenGenBase<int>>(genPolyXml, openGenContext);
        Require(genPolyBack is GateOpenGenDerived<int> { Label: "aot-gen", Payload: 777 }, "AOT open-generic polymorphism round-trip failed");

        // P7E (#135): [UnsafeAccessor] private members/ctor, byref in/out ctor params, and PreserveInitOnlyPropertyDefaults under NativeAOT/trimming
        var p7eContext = P7EGateContext.Default;
        GateP7ESecret? secretBack = Serializer.Deserialize<GateP7ESecret>(
            "<GateP7ESecret><Id>19</Id><Secret>aot-secret</Secret><_count>42</_count></GateP7ESecret>",
            p7eContext);
        Require(secretBack is not null && secretBack.Id == 19 && string.Equals(secretBack.ReadSecret(), "aot-secret", StringComparison.Ordinal) && secretBack.ReadCount() == 42,
            "AOT P7E UnsafeAccessor + byref ctor failed");
        string secretXml = Serializer.Serialize(secretBack!, p7eContext);
        Require(secretXml.Contains("<Secret>aot-secret</Secret>", StringComparison.Ordinal) && secretXml.Contains("<_count>42</_count>", StringComparison.Ordinal),
            "AOT P7E UnsafeAccessor serialize failed");

        GateP7EInitSeed? seedBack = Serializer.Deserialize<GateP7EInitSeed>(
            "<GateP7EInitSeed><Port>9090</Port></GateP7EInitSeed>",
            p7eContext);
        Require(seedBack is not null && string.Equals(seedBack.Host, "aot-host", StringComparison.Ordinal) && seedBack.Port == 9090,
            "AOT P7E PreserveInitOnlyPropertyDefaults failed");

        // P7F (#136): naming policies, type-level ignore, open generic [XmlConverter], IReadOnlySet<T>, and [XmlExtensionData] under NativeAOT/trimming
        var p7fContext = P7FGateContext.Default;
        var p7fVal = new GateP7FModel
        {
            ReleaseVersion = "11.0",
            OptionalNote = null,
            Tags = new HashSet<string>(StringComparer.Ordinal) { "aot", "p7f" },
            Wrapped = new GateP7FBox<int>(55),
            Token = new GateP7FFactoryToken("tok"),
            Overflow = new XElement("Overflow", new XAttribute("x", "1"), new XElement("Extra", "v"))
        };
        string p7fXml = Serializer.Serialize(p7fVal, p7fContext);
        Require(p7fXml.Contains("<release_version>11.0</release_version>", StringComparison.Ordinal) &&
            !p7fXml.Contains("optional_note", StringComparison.Ordinal) &&
            p7fXml.Contains("<wrapped>box:55</wrapped>", StringComparison.Ordinal) &&
            p7fXml.Contains("<token>fac:tok</token>", StringComparison.Ordinal) &&
            p7fXml.Contains("<Extra>v</Extra>", StringComparison.Ordinal),
            "AOT P7F serialize failed");
        GateP7FModel? p7fBack = Serializer.Deserialize<GateP7FModel>(p7fXml, p7fContext);
        Require(p7fBack is not null && string.Equals(p7fBack.ReleaseVersion, "11.0", StringComparison.Ordinal) && p7fBack.Tags is { Count: 2 } &&
            p7fBack.Wrapped is { Value: 55 } && p7fBack.Token is { Text: "tok" } &&
            string.Equals(p7fBack.Overflow?.Attribute("x")?.Value, "1", StringComparison.Ordinal) &&
            string.Equals(p7fBack.Overflow?.Element("Extra")?.Value, "v", StringComparison.Ordinal),
            "AOT P7F deserialize failed");

        // P7G: SerializeAsyncEnumerable (WrappedDocument + FramedDocuments), nested IAsyncEnumerable<T>, and reusable writer Reset/XmlWriterOptions under NativeAOT
        var p7gCtx = P7GGateContext.Default;
        static async IAsyncEnumerable<GateP7GItem> YieldGateP7GItems()
        {
            await Task.Yield();
            yield return new GateP7GItem { Id = 1, Name = "alpha" };
            await Task.Yield();
            yield return new GateP7GItem { Id = 2, Name = "beta" };
        }

        using (var p7gWrappedMs = new MemoryStream())
        {
            await Serializer.SerializeAsyncEnumerable(p7gWrappedMs, YieldGateP7GItems(), p7gCtx);
            string wrappedXml = Encoding.UTF8.GetString(p7gWrappedMs.ToArray());
            Require(string.Equals(wrappedXml, "<List><Item><Id>1</Id><Name>alpha</Name></Item><Item><Id>2</Id><Name>beta</Name></Item></List>", StringComparison.Ordinal),
                $"AOT P7G WrappedDocument mismatch: {wrappedXml}");
        }

        var p7gPipe = new Pipe();
        await Serializer.SerializeAsyncEnumerable(p7gPipe.Writer, YieldGateP7GItems(), p7gCtx, XmlAsyncSequenceMode.FramedDocuments);
        await p7gPipe.Writer.CompleteAsync();
        using (var p7gFramedMs = new MemoryStream())
        {
            await p7gPipe.Reader.CopyToAsync(p7gFramedMs);
            await p7gPipe.Reader.CompleteAsync();
            string framedXml = Encoding.UTF8.GetString(p7gFramedMs.ToArray());
            Require(string.Equals(framedXml, "\u001E<GateP7GItem><Id>1</Id><Name>alpha</Name></GateP7GItem>\u001E<GateP7GItem><Id>2</Id><Name>beta</Name></GateP7GItem>", StringComparison.Ordinal),
                $"AOT P7G FramedDocuments mismatch: {framedXml}");
        }

        using (var p7gNestedMs = new MemoryStream())
        {
            var envelope = new GateP7GEnvelope { BatchId = "b-1", Items = YieldGateP7GItems() };
            await Serializer.SerializeAsync(p7gNestedMs, envelope, p7gCtx);
            string nestedXml = Encoding.UTF8.GetString(p7gNestedMs.ToArray());
            Require(string.Equals(nestedXml, "<GateP7GEnvelope><BatchId>b-1</BatchId><Items><Item><Id>1</Id><Name>alpha</Name></Item><Item><Id>2</Id><Name>beta</Name></Item></Items></GateP7GEnvelope>", StringComparison.Ordinal),
                $"AOT P7G nested IAsyncEnumerable mismatch: {nestedXml}");
        }

        var p7gBuf1 = new ArrayBufferWriter<byte>();
        var p7gBuf2 = new ArrayBufferWriter<byte>();
        using (var reusableWriter = new Utf8XmlWriter(p7gBuf1, new XmlWriterOptions { XmlEdition = Xml10Edition.Fifth }))
        {
            reusableWriter.StartElement("A");
            reusableWriter.Text("one");
            reusableWriter.EndElement();
            reusableWriter.Complete();
            reusableWriter.Reset(p7gBuf2, new XmlWriterOptions { XmlEdition = Xml10Edition.Fourth, MaxDepth = 8 });
            reusableWriter.StartElement("B");
            reusableWriter.Text("two");
            reusableWriter.EndElement();
            reusableWriter.Complete();
        }
        Require(string.Equals(Encoding.UTF8.GetString(p7gBuf1.WrittenSpan), "<A>one</A>", StringComparison.Ordinal) &&
            string.Equals(Encoding.UTF8.GetString(p7gBuf2.WrittenSpan), "<B>two</B>", StringComparison.Ordinal),
            "AOT P7G Utf8XmlWriter.Reset mismatch");

#if NET11_0_OR_GREATER
        var p7fNumCtx = P7FNet11GateContext.Default;
        var numVal = new GateP7FNet11Numeric
        {
            Bf = (BFloat16)2.5f,
            D128 = Decimal128.PositiveInfinity,
            Scores = new Dictionary<BFloat16, int> { [(BFloat16)1.0f] = 10, [BFloat16.NegativeInfinity] = -1 }
        };
        string numXml = Serializer.Serialize(numVal, p7fNumCtx);
        Require(numXml.Contains("<D128>INF</D128>", StringComparison.Ordinal) && numXml.Contains("key=\"-INF\"", StringComparison.Ordinal),
            "AOT P7F net11 numeric serialize failed");
        var numBack = Serializer.Deserialize<GateP7FNet11Numeric>(numXml, p7fNumCtx);
        Require(numBack is not null && Decimal128.IsPositiveInfinity(numBack.D128) && numBack.Scores![BFloat16.NegativeInfinity] == -1,
            "AOT P7F net11 numeric deserialize failed");
        // Source-generated C# 15 unions + boxing-free custom [Union] with reflection disabled under NativeAOT/trimming
        var unionContext = UnionGateContext.Default;

        var env = new GateUnionEnvelope
        {
            Primary = new GateCat { Name = "NativeCat", Lives = 7 },
            Secondary = new GateDog { Breed = "Shiba" },
        };
        string envXml = Serializer.Serialize(env, unionContext);
        var envBack = Serializer.Deserialize<GateUnionEnvelope>(envXml, unionContext);
        Require(envBack is not null, "AOT C# 15 union envelope null");
        Require(envBack!.Primary.Value is GateCat { Name: "NativeCat", Lives: 7 }, "AOT C# 15 Primary union mismatch");
        Require(envBack.Secondary.HasValue && envBack.Secondary.Value.Value is GateDog { Breed: "Shiba" }, "AOT C# 15 Secondary union mismatch");

        // Async PipeWriter / PipeReader C# 15 union round-trip under NativeAOT
        var pipe = new Pipe();
        await Serializer.SerializeAsync(pipe.Writer, env, unionContext);
        await pipe.Writer.CompleteAsync();
        var pipeBack = await Serializer.DeserializeAsync<GateUnionEnvelope>(pipe.Reader, unionContext);
        await pipe.Reader.CompleteAsync();
        Require(pipeBack is not null && pipeBack.Primary.Value is GateCat { Name: "NativeCat" }, "AOT C# 15 async pipe union mismatch");

        // Boxing-free custom [Union] struct without IUnion
        var bf = new BoxingFreeGateUnion(42);
        string bfXml = Serializer.Serialize(bf, unionContext);
        var bfBack = Serializer.Deserialize<BoxingFreeGateUnion>(bfXml, unionContext);
        Require(bfBack.HasValue && bfBack.TryGetValue(out int iv) && iv == 42, "AOT boxing-free union mismatch");

        // C# 15 closed hierarchy polymorphism under NativeAOT/trimming
        var closedContext = ClosedHierarchyGateContext.Default;
        GateClosedShape closedTri = new GateClosedTriangle { Color = "indigo", Sides = 3 };
        string closedXml = Serializer.Serialize(closedTri, closedContext);
        var closedBack = Serializer.Deserialize<GateClosedShape>(closedXml, closedContext);
        Require(closedBack is GateClosedTriangle { Color: "indigo", Sides: 3 }, "AOT C# 15 closed hierarchy round-trip failed");
#else
        await Task.CompletedTask;
#endif
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "FastReadPlan")]
    private static extern ref object? GetFastReadPlanField(XmlTypeInfo info);

    private static void VerifyMetadataAotFastRead()
    {
        // 1. Metadata-mode XmlSerializerContext with scalars, attributes, collections, nested object,
        //    [DefaultValue], and a leaf [XmlConverter] must execute interpreted ReflectionFastRead under NativeAOT.
        var sample = new GateMetadataFastReadModel
        {
            Code = "AOT-1358",
            Revision = 7,
            Title = "NativeAOT FastRead",
            Price = new GateMetadataMoney(42.50m, "USD"),
            Scores = [10, 20, 30],
            Labels = ["alpha", "beta"],
            TagSet = new HashSet<string>(StringComparer.Ordinal) { "fast", "aot" },
            Notes = new Collection<string> { "n1", "n2" },
            ImmCodes = ImmutableArray.Create(5, 6, 7),
            Child = new GateMetadataFastReadChild { Key = "c1", Amount = 99 },
            UnwrappedChildren = [new GateMetadataFastReadChild { Key = "u1", Amount = 11 }],
            DefaultedCount = 123,
        };

        byte[] utf8 = Serializer.SerializeToUtf8Bytes(sample, MetadataFastReadGateContext.Default);
        GateMetadataFastReadModel? restored = Serializer.Deserialize<GateMetadataFastReadModel>(utf8, MetadataFastReadGateContext.Default);
        Require(restored is not null, "Metadata fast-read returned null");
        Require(string.Equals(restored!.Code, "AOT-1358", StringComparison.Ordinal)
            && restored.Revision == 7
            && string.Equals(restored.Title, "NativeAOT FastRead", StringComparison.Ordinal)
            && restored.Price is { Amount: 42.50m, Currency: "USD" }
            && restored.Scores is [10, 20, 30]
            && restored.Labels is ["alpha", "beta"]
            && restored.TagSet is { Count: 2 } && restored.TagSet.Contains("fast") && restored.TagSet.Contains("aot")
            && restored.Notes is { Count: 2 } && string.Equals(restored.Notes[1], "n2", StringComparison.Ordinal)
            && restored.ImmCodes.Length == 3 && restored.ImmCodes[2] == 7
            && restored.Child is { Key: "c1", Amount: 99 }
            && restored.UnwrappedChildren is { Count: 1 } && restored.UnwrappedChildren[0].Amount == 11
            && restored.DefaultedCount == 123,
            "Metadata AOT fast-read round-trip mismatch");

        object? cachedPlan = GetFastReadPlanField(MetadataFastReadGateContext.Default.GateMetadataFastReadModel);
        Require(cachedPlan is not null && cachedPlan.GetType() != typeof(object),
            "Expected ReflectionFastRead.FastReadPlan to be populated for Metadata-mode context under NativeAOT");

        // 2. Root collection of nested Metadata-mode objects under NativeAOT.
        var childList = new List<GateMetadataFastReadChild>
        {
            new() { Key = "r1", Amount = 1 },
            new() { Key = "r2", Amount = 2 },
        };
        byte[] rootListUtf8 = Serializer.SerializeToUtf8Bytes(childList, MetadataFastReadGateContext.Default);
        List<GateMetadataFastReadChild>? rootListBack = Serializer.Deserialize<List<GateMetadataFastReadChild>>(rootListUtf8, MetadataFastReadGateContext.Default);
        Require(rootListBack is { Count: 2 } && string.Equals(rootListBack[0].Key, "r1", StringComparison.Ordinal) && rootListBack[1].Amount == 2,
            "Metadata AOT root collection fast-read mismatch");

        // 3. Single-execution purity on deferred NativeAOT fast-read fallback (side-effecting ctor + setter).
        GateMetadataSideEffectModel.ResetCounters();
        byte[] goodSideEffect = "<GateMetadataSideEffectModel><Name>ok</Name><Value>5</Value></GateMetadataSideEffectModel>"u8.ToArray();
        GateMetadataSideEffectModel? goodSe = Serializer.Deserialize<GateMetadataSideEffectModel>(goodSideEffect, MetadataFastReadGateContext.Default);
        Require(goodSe is { Name: "ok", Value: 5 }
            && GateMetadataSideEffectModel.CtorCalls == 1
            && GateMetadataSideEffectModel.NameSetCalls == 1,
            "Metadata AOT side-effect model valid read mismatch");
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            object? sePlan = GetFastReadPlanField(MetadataFastReadGateContext.Default.GateMetadataSideEffectModel);
            Require(sePlan is not null && sePlan.GetType() != typeof(object),
                "Expected deferred ReflectionFastRead.FastReadPlan for side-effecting Metadata model under NativeAOT");
        }

        GateMetadataSideEffectModel.ResetCounters();
        byte[] badSideEffect = "<GateMetadataSideEffectModel><Name>bad</Name><Value>not-int</Value></GateMetadataSideEffectModel>"u8.ToArray();
        bool threw = false;
        try { _ = Serializer.Deserialize<GateMetadataSideEffectModel>(badSideEffect, MetadataFastReadGateContext.Default); }
        catch (FormatException) { threw = true; }
        Require(threw && GateMetadataSideEffectModel.CtorCalls == 1 && GateMetadataSideEffectModel.NameSetCalls == 1,
            $"Metadata AOT fallback violated single-execution purity: ctor={GateMetadataSideEffectModel.CtorCalls}, set={GateMetadataSideEffectModel.NameSetCalls}");

        // 4. Four option cliffs under NativeAOT Metadata-mode context.
        byte[] ciBytes = "<GateMetadataFastReadModel CODE=\"CI-1\" revision=\"2\"><TITLE>CaseInsensitive</TITLE><SCORES><Scores>7</Scores><Scores>8</Scores></SCORES></GateMetadataFastReadModel>"u8.ToArray();
        GateMetadataFastReadModel? optRestored = Serializer.Deserialize<GateMetadataFastReadModel>(ciBytes, s_metadataOptionsCtx);
        Require(optRestored is not null
            && string.Equals(optRestored!.Code, "CI-1", StringComparison.Ordinal)
            && optRestored.Revision == 2
            && string.Equals(optRestored.Title, "CaseInsensitive", StringComparison.Ordinal)
            && optRestored.Scores is [7, 8]
            && optRestored.DefaultedCount == 77,
            "Metadata AOT 4-options fast-read mismatch");

        Console.WriteLine("  OK Metadata-mode ReflectionFastRead AOT (deferred purity + collections + leaf converter + 4 options)");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class EchoXmlHandler : HttpMessageHandler
    {
        private byte[] _lastPayload = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                _lastPayload = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_lastPayload)
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            return response;
        }
    }

    private sealed class EchoContentTypeHandler : HttpMessageHandler
    {
        private byte[] _lastPayload = [];
        private string? _lastContentType;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                _lastContentType = request.Content.Headers.ContentType?.ToString();
                _lastPayload = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_lastPayload)
            };
            if (_lastContentType is not null)
            {
                response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(_lastContentType);
            }
            return response;
        }
    }

    private sealed class StubMvcCoreBuilder(IServiceCollection services) : IMvcCoreBuilder
    {
        public IServiceCollection Services { get; } = services;
        public ApplicationPartManager PartManager { get; } = new();
    }

    private sealed class StubModelMetadata(Type modelType) : ModelMetadata(ModelMetadataIdentity.ForType(modelType))
    {
        public override IReadOnlyDictionary<object, object> AdditionalValues { get; } = new Dictionary<object, object>();
        public override ModelPropertyCollection Properties { get; } = new([]);
        public override string? BinderModelName => null;
        public override Type? BinderType => null;
        public override BindingSource? BindingSource => null;
        public override bool ConvertEmptyStringToNull => true;
        public override string? DataTypeName => null;
        public override string? Description => null;
        public override string? DisplayFormatString => null;
        public override string? DisplayName => null;
        public override string? EditFormatString => null;
        public override ModelMetadata? ElementMetadata => null;
        public override IEnumerable<KeyValuePair<EnumGroupAndName, string>>? EnumGroupedDisplayNamesAndValues => null;
        public override IReadOnlyDictionary<string, string>? EnumNamesAndValues => null;
        public override bool HasNonDefaultEditFormat => false;
        public override bool HtmlEncode => true;
        public override bool HideSurroundingHtml => false;
        public override bool IsBindingAllowed => true;
        public override bool IsBindingRequired => false;
        public override bool IsEnum => false;
        public override bool IsFlagsEnum => false;
        public override bool IsReadOnly => false;
        public override bool IsRequired => false;
        public override ModelBindingMessageProvider ModelBindingMessageProvider { get; } = new DefaultModelBindingMessageProvider();
        public override int Order => 0;
        public override string? Placeholder => null;
        public override string? NullDisplayText => null;
        public override IPropertyFilterProvider? PropertyFilterProvider => null;
        public override bool ShowForDisplay => true;
        public override bool ShowForEdit => true;
        public override string? SimpleDisplayProperty => null;
        public override string? TemplateHint => null;
        public override bool ValidateChildren => false;
        public override IReadOnlyList<object> ValidatorMetadata { get; } = [];
        public override Func<object, object?>? PropertyGetter => null;
        public override Action<object, object?>? PropertySetter => null;
    }

    private sealed class PipeResponseBodyFeature(PipeWriter writer) : IHttpResponseBodyFeature
    {
        public Stream Stream { get; } = writer.AsStream();
        public PipeWriter Writer => writer;
        public void DisableBuffering() { }
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CompleteAsync() => writer.CompleteAsync().AsTask();
    }

    private sealed class PipeRequestBodyFeature(PipeReader reader) : IRequestBodyPipeFeature
    {
        public PipeReader Reader => reader;
    }

    private sealed class PolymorphicGateContext : XmlSerializerContext
    {
        private readonly XmlTypeInfo<GateShipment> _shipment =
            PolymorphicSourceContext.Default.GateShipment.WithDerivedTypes(
            [
                new KeyValuePair<string, XmlTypeInfo>("priority", PolymorphicSourceContext.Default.PriorityGateShipment),
            ]);

        public override XmlTypeInfo? GetTypeInfo(Type type)
        {
            if (type == typeof(GateShipment)) return _shipment;
            return PolymorphicSourceContext.Default.GetTypeInfo(type);
        }
    }

    private sealed class PrefixTagConverter : XmlConverter<GateTag>
    {
        public int Reads;
        public int Writes;

        public override GateTag Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++;
            string raw = reader.ReadElementContentAsString();
            if (!raw.StartsWith("tag:", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected tag prefix: " + raw);
            return new GateTag { Text = raw["tag:".Length..] };
        }

        public override void Write(CoreXmlWriter writer, GateTag value, XmlSerializerOptions options)
        {
            Writes++;
            writer.WriteString("tag:" + value.Text);
        }
    }
}

public enum GateOrderStatus
{
    Draft = 0,
    Submitted = 1,
    Approved = 2,
    Archived = 3,
}

[Flags]
public enum GateOrderFlags
{
    None = 0,
    Express = 1,
    Insured = 2,
    SignatureRequired = 4,
}

[XmlRoot("Order", Namespace = "urn:stx:aot-gate")]
public sealed class GateOrder
{
    [XmlAttribute("id")]
    public string Id { get; set; } = string.Empty;

    [XmlAttribute("rev")]
    public int Revision { get; set; }

    [XmlElement("Status", Namespace = "urn:stx:aot-gate")]
    public GateOrderStatus Status { get; set; }

    [XmlElement("Flags", Namespace = "urn:stx:aot-gate")]
    public GateOrderFlags Flags { get; set; }

    [XmlElement("Codes", Namespace = "urn:stx:aot-gate")]
    public int[] Codes { get; set; } = [];

    [XmlElement("Tags", Namespace = "urn:stx:aot-gate")]
    public HashSet<string> Tags { get; set; } = new(StringComparer.Ordinal);

    [XmlElement("Lines", Namespace = "urn:stx:aot-gate")]
    public List<GateLine> Lines { get; set; } = [];

    [XmlElement("Entry", Namespace = "urn:stx:aot-gate", IsUnwrapped = true)]
    public List<GateLine> UnwrappedEntries { get; set; } = [];

    [XmlElement("Lookup", Namespace = "urn:stx:aot-gate")]
    public Dictionary<string, GateLine> Lookup { get; set; } = new(StringComparer.Ordinal);

    [XmlElement("Attachment", Namespace = "urn:stx:aot-gate")]
    public byte[] Attachment { get; set; } = [];
}

[XmlRoot("Line", Namespace = "urn:stx:aot-gate")]
public sealed class GateLine
{
    [XmlAttribute("sku")]
    public string Sku { get; set; } = string.Empty;

    [XmlElement("Quantity", Namespace = "urn:stx:aot-gate")]
    public int Quantity { get; set; }

    [XmlElement("Price", Namespace = "urn:stx:aot-gate")]
    public decimal Price { get; set; }
}

[XmlSerializable(typeof(GateOrder))]
[XmlSerializable(typeof(GateLine))]
public partial class GateContext : XmlSerializerContext;

[XmlRoot("Shipment")]
public class GateShipment
{
    public string Tracking { get; set; } = string.Empty;
}

[XmlRoot("PriorityShipment")]
public sealed class PriorityGateShipment : GateShipment
{
    public int PriorityLevel { get; set; }
}

[XmlSerializable(typeof(GateShipment))]
[XmlSerializable(typeof(PriorityGateShipment))]
public partial class PolymorphicSourceContext : XmlSerializerContext;

public sealed class GateTag
{
    public string Text { get; set; } = string.Empty;
}

[XmlRoot("TaggedRecord")]
public sealed class TaggedRecord
{
    public GateTag Label { get; set; } = new GateTag();
    public int Count { get; set; }
}

[XmlSerializable(typeof(TaggedRecord))]
public partial class ConverterGateContext : XmlSerializerContext;

public sealed class GateCat
{
    public string Name { get; set; } = string.Empty;
    public int Lives { get; set; }
}

public sealed class GateDog
{
    public string Breed { get; set; } = string.Empty;
}

public readonly struct ManualGateUnion
{
    public ManualGateUnion(GateCat cat) { CaseType = typeof(GateCat); Value = cat; }
    public ManualGateUnion(GateDog dog) { CaseType = typeof(GateDog); Value = dog; }
    public Type? CaseType { get; }
    public object? Value { get; }
}

internal sealed class ManualGateUnionContext : XmlSerializerContext
{
    private readonly XmlTypeInfo<GateCat> _cat = new(
        "GateCat",
        static () => new GateCat(),
        [
            new XmlPropertyInfo("Name", typeof(string), static o => ((GateCat)o).Name, static (o, v) => ((GateCat)o).Name = (string)v!),
            new XmlPropertyInfo("Lives", typeof(int), static o => ((GateCat)o).Lives, static (o, v) => ((GateCat)o).Lives = (int)v!),
        ]);

    private readonly XmlTypeInfo<GateDog> _dog = new(
        "GateDog",
        static () => new GateDog(),
        [
            new XmlPropertyInfo("Breed", typeof(string), static o => ((GateDog)o).Breed, static (o, v) => ((GateDog)o).Breed = (string)v!),
        ]);

    private readonly XmlTypeInfo<ManualGateUnion> _union = XmlTypeInfo.CreateUnion(
        "ManualGateUnion",
        [
            new XmlUnionCaseInfo(typeof(GateCat), "GateCat"),
            new XmlUnionCaseInfo(typeof(GateDog), "GateDog"),
        ],
        static (t, v) => t == typeof(GateCat) ? new ManualGateUnion((GateCat)v!) : new ManualGateUnion((GateDog)v!),
        static u => (u.CaseType, u.Value));

    public override XmlTypeInfo? GetTypeInfo(Type type)
    {
        if (type == typeof(ManualGateUnion)) return _union;
        if (type == typeof(GateCat)) return _cat;
        if (type == typeof(GateDog)) return _dog;
        return null;
    }
}

#if NET11_0_OR_GREATER
public union GatePet(GateCat, GateDog);

public sealed class GateUnionEnvelope
{
    public GatePet Primary { get; set; }
    public GatePet? Secondary { get; set; }
}

[Union]
public readonly struct BoxingFreeGateUnion
{
    private readonly byte _tag;
    private readonly int _intVal;
    private readonly string? _strVal;

    public BoxingFreeGateUnion(int value) { _tag = 1; _intVal = value; _strVal = null; }
    public BoxingFreeGateUnion(string value) { _tag = 2; _intVal = 0; _strVal = value; }

    public bool HasValue => _tag != 0;

    public object? Value => _tag switch { 1 => _intVal, 2 => _strVal, _ => null };

    public bool TryGetValue(out int value)
    {
        if (_tag == 1) { value = _intVal; return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out string value)
    {
        if (_tag == 2) { value = _strVal!; return true; }
        value = default!;
        return false;
    }
}

[XmlSerializable(typeof(GateUnionEnvelope))]
[XmlSerializable(typeof(BoxingFreeGateUnion))]
public partial class UnionGateContext : XmlSerializerContext;

public closed class GateClosedShape
{
    public string Color { get; set; } = string.Empty;
}

public sealed class GateClosedCircle : GateClosedShape
{
    public double Radius { get; set; }
}

public closed class GateClosedPolygon : GateClosedShape
{
    public int Sides { get; set; }
}

public sealed class GateClosedTriangle : GateClosedPolygon;

[XmlSourceGenerationOptions(InferClosedTypePolymorphism = true)]
[XmlSerializable(typeof(GateClosedShape))]
public partial class ClosedHierarchyGateContext : XmlSerializerContext;
#endif

[XmlDerivedType(typeof(GateOpenGenDerived<>), "derived")]
public abstract class GateOpenGenBase<T>
{
    public string Label { get; set; } = string.Empty;
}

public sealed class GateOpenGenDerived<T> : GateOpenGenBase<T>
{
    public T? Payload { get; set; }
}

[XmlSerializable(typeof(GateOpenGenBase<int>), TypeInfoPropertyName = "GateOpenGenInt")]
public partial class OpenGenGateContext : XmlSerializerContext;

public sealed class GateP7ESecret
{
    [XmlConstructor]
    private GateP7ESecret(in int id, out int token)
    {
        Id = id;
        token = id * 2;
    }

    public int Id { get; }

    [XmlIncludeMember]
    private string Secret { get; set; } = string.Empty;

    [XmlIncludeMember]
    private int _count = -1;

    public string ReadSecret() => Secret;
    public int ReadCount() => _count;
}

public sealed class GateP7EInitSeed
{
    public string Host { get; init; } = "aot-host";
    public int Port { get; init; } = 8080;
}

[XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
[XmlSerializable(typeof(GateP7ESecret))]
[XmlSerializable(typeof(GateP7EInitSeed))]
public partial class P7EGateContext : XmlSerializerContext;

public sealed class GateP7FBoxConverter<T> : XmlConverter<GateP7FBox<T>>
{
    public override GateP7FBox<T> Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string text = reader.ReadElementContentAsString();
        object parsed = typeof(T) == typeof(int) ? int.Parse(text[4..], System.Globalization.CultureInfo.InvariantCulture) : text[4..];
        return new GateP7FBox<T>((T)parsed);
    }

    public override void Write(CoreXmlWriter writer, GateP7FBox<T> value, XmlSerializerOptions options) =>
        writer.WriteString("box:" + value.Value);
}

[XmlConverter(typeof(GateP7FBoxConverter<>))]
public sealed class GateP7FBox<T>(T value)
{
    public T Value { get; } = value;
}

public sealed class GateP7FTokenConverter : XmlConverter<GateP7FFactoryToken>
{
    public override GateP7FFactoryToken Read(CoreXmlReader reader, XmlSerializerOptions options)
        => new(reader.ReadElementContentAsString().Replace("fac:", "", StringComparison.Ordinal));
    public override void Write(CoreXmlWriter writer, GateP7FFactoryToken value, XmlSerializerOptions options)
        => writer.WriteString("fac:" + value.Text);
}

public sealed class GateP7FTokenFactory : XmlConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(GateP7FFactoryToken);
    public override XmlConverter CreateConverter(Type typeToConvert, XmlSerializerOptions options) => new GateP7FTokenConverter();
}

[XmlConverter(typeof(GateP7FTokenFactory))]
public sealed class GateP7FFactoryToken(string text)
{
    public string Text { get; } = text;
}

[XmlNamingPolicy(XmlKnownNamingPolicy.SnakeCaseLower)]
[XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
public sealed class GateP7FModel
{
    public string ReleaseVersion { get; set; } = string.Empty;
    public string? OptionalNote { get; set; }
    public IReadOnlySet<string>? Tags { get; set; }
    public GateP7FBox<int>? Wrapped { get; set; }
    public GateP7FFactoryToken? Token { get; set; }
    [XmlExtensionData]
    public XElement? Overflow { get; set; }
}

[XmlSerializable(typeof(GateP7FModel))]
public partial class P7FGateContext : XmlSerializerContext;

public sealed class GateP7GItem
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class GateP7GEnvelope
{
    public string BatchId { get; set; } = string.Empty;
    public IAsyncEnumerable<GateP7GItem>? Items { get; set; }
}

[XmlSerializable(typeof(GateP7GItem))]
[XmlSerializable(typeof(GateP7GEnvelope))]
public partial class P7GGateContext : XmlSerializerContext;

[DataContract(Namespace = "urn:stx:aot-dc")]
public sealed class GateDataContractCollections
{
    [DataMember(Order = 0)]
    public HashSet<string>? Tags { get; set; }

    [DataMember(Order = 1)]
    public Queue<int>? Jobs { get; set; }

    [DataMember(Order = 2)]
    public Stack<string>? Trail { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(GateDataContractCollections))]
public partial class GateDataContractCollectionsContext : XmlSerializerContext;

#if NET11_0_OR_GREATER
public sealed class GateP7FNet11Numeric
{
    public BFloat16 Bf { get; set; }
    public Decimal128 D128 { get; set; }
    public Dictionary<BFloat16, int>? Scores { get; set; }
}

[XmlSerializable(typeof(GateP7FNet11Numeric))]
public partial class P7FNet11GateContext : XmlSerializerContext;

public sealed class GateNet11FastNumerics
{
    [XmlAttribute("bf")] public BFloat16 AttrBf { get; set; }
    public BFloat16 Bf { get; set; }
    public Decimal32 D32 { get; set; }
    public Decimal64 D64 { get; set; }
    public Decimal128 D128 { get; set; }
    public Decimal128? NullableD128 { get; set; }
    public BFloat16[]? Bfs { get; set; }
}

[XmlSerializable(typeof(GateNet11FastNumerics))]
public partial class Net11FastNumericsGateContext : XmlSerializerContext;
#endif

public sealed class GateExtendedScalars
{
    [XmlAttribute("ch")] public char AttrChar { get; set; }
    [XmlAttribute("u")] public Uri? AttrUri { get; set; }
    [XmlAttribute("v")] public Version? AttrVer { get; set; }
    public char C { get; set; }
    public Half H { get; set; }
    public Int128 I128 { get; set; }
    public UInt128 U128 { get; set; }
    public DateOnly D { get; set; }
    public TimeOnly T { get; set; }
    public Uri? U { get; set; }
    public Uri? EmptyU { get; set; }
    public Version? V { get; set; }
    public XmlHexBinary Hex { get; set; }
    public XmlHexBinary EmptyHex { get; set; }
    public Memory<byte> Mem { get; set; }
    public ReadOnlyMemory<byte> Rom { get; set; }
    public Half? NullableHalf { get; set; }
    public Half[]? Halfs { get; set; }
    public Uri?[]? Uris { get; set; }
}

[XmlSerializable(typeof(GateExtendedScalars))]
public partial class ExtendedScalarsGateContext : XmlSerializerContext;

[XmlRoot("GateModernScalars", Namespace = "urn:aot-modern")]
public sealed class GateModernScalarsAndQName
{
    [XmlAttribute("bi")] public BigInteger AttrBigInt { get; set; }
    [XmlAttribute("rn")] public Rune AttrRune { get; set; }
    [XmlAttribute("qn")] public System.Xml.XmlQualifiedName? AttrQName { get; set; }
    public BigInteger Big { get; set; }
    public Rune Symbol { get; set; }
    public IPAddress? Ip { get; set; }
    public IPNetwork Net { get; set; }
    public IPEndPoint? Ep { get; set; }
    public TimeZoneInfo? Tz { get; set; }
    public CultureInfo? Ci { get; set; }
    public Complex Cx { get; set; }
    public ArraySegment<byte> Seg { get; set; }
    public System.Xml.XmlQualifiedName? QName { get; set; }
    public XmlExpandedName? EName { get; set; }
    public List<BigInteger>? BigList { get; set; }
    public IPAddress?[]? IpArray { get; set; }
}

[XmlSerializable(typeof(GateModernScalarsAndQName))]
public partial class ModernScalarsGateContext : XmlSerializerContext;

[Flags]
[DataContract(Namespace = "urn:stx:aot-dc-parity")]
public enum GateDcFlags
{
    [EnumMember] Read = 1,
    [EnumMember] Write = 2,
    [EnumMember] ReadWrite = 3,
    [EnumMember] Execute = 4,
}

[Flags]
[DataContract(Namespace = "urn:stx:aot-dc-parity")]
public enum GateDcUlongFlags : ulong
{
    [EnumMember] Low = 1UL,
    [EnumMember] High = 1UL << 63,
}

[DataContract(Namespace = "urn:stx:aot-dc-parity")]
public sealed record GateDcFastParityRecord
{
    [DataMember(Order = 0, IsRequired = true)] public required string Id { get; init; }
    [DataMember(Order = 1)] public GateDcFlags Flags { get; init; }
    [DataMember(Order = 2)] public GateDcFlags ZeroFlags { get; init; }
    [DataMember(Order = 3)] public GateDcUlongFlags UlongFlags { get; init; }
    [DataMember(Order = 4)] public DateTimeOffset Stamp { get; init; }
    [DataMember(Order = 5)] public DateTimeOffset? OptionalStamp { get; init; }
    [DataMember(Order = 6)] public char Ch { get; init; }
    [DataMember(Order = 7)] public Half HalfVal { get; init; }
    [DataMember(Order = 8)] public Int128 I128 { get; init; }
    [DataMember(Order = 9)] public UInt128 U128 { get; init; }
    [DataMember(Order = 10)] public DateOnly Date { get; init; }
    [DataMember(Order = 11)] public TimeOnly Time { get; init; }
    [DataMember(Order = 12)] public Uri? Link { get; init; }
    [DataMember(Order = 13)] public Version? Ver { get; init; }
    [DataMember(Order = 14)] public XmlHexBinary Hex { get; init; }
    [DataMember(Order = 15)] public Memory<byte> Mem { get; init; }
    [DataMember(Order = 16)] public ReadOnlyMemory<byte> Rom { get; init; }
    [DataMember(Order = 17)] public HashSet<string>? Tags { get; init; }
    [DataMember(Order = 18)] public ISet<int>? Codes { get; init; }
    [DataMember(Order = 19)] public IReadOnlySet<string>? ReadOnlyTags { get; init; }
    [DataMember(Order = 20)] public Collection<string>? Items { get; init; }
    [DataMember(Order = 21)] public ImmutableArray<int> ImmNums { get; init; } = ImmutableArray<int>.Empty;
    [DataMember(Order = 22)] public ImmutableArray<int> ImmEmpty { get; init; } = ImmutableArray<int>.Empty;
    [DataMember(Order = 23)] public ImmutableArray<DateTimeOffset> ImmStamps { get; init; } = ImmutableArray<DateTimeOffset>.Empty;
    [DataMember(Order = 24)] public string Note { get; init; } = "default-aot-note";
}

#if NET11_0_OR_GREATER
[DataContract(Namespace = "urn:stx:aot-dc-parity")]
public sealed class GateDcNet11Numerics
{
    [DataMember(Order = 0)] public BFloat16 Bf { get; set; }
    [DataMember(Order = 1)] public Decimal32 D32 { get; set; }
    [DataMember(Order = 2)] public Decimal64 D64 { get; set; }
    [DataMember(Order = 3)] public Decimal128 D128 { get; set; }
    [DataMember(Order = 4)] public ImmutableArray<Decimal128> D128Imm { get; set; } = ImmutableArray<Decimal128>.Empty;
}
#endif

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(GateDcFastParityRecord))]
#if NET11_0_OR_GREATER
[XmlSerializable(typeof(GateDcNet11Numerics))]
#endif
public partial class GateDcFastParityContext : XmlSerializerContext;

public sealed record GateMetadataMoney(decimal Amount, string Currency);

public sealed class GateMetadataMoneyConverter : XmlConverter<GateMetadataMoney>
{
    public override void Write(CoreXmlWriter writer, GateMetadataMoney value, XmlSerializerOptions options)
    {
        writer.WriteAttributeString("cur", value.Currency);
        writer.WriteString(value.Amount.ToString(CultureInfo.InvariantCulture));
    }

    public override GateMetadataMoney Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string cur = reader.GetAttribute("cur") ?? "USD";
        decimal amount = decimal.Parse(reader.ReadElementContentAsString(), CultureInfo.InvariantCulture);
        return new GateMetadataMoney(amount, cur);
    }
}

public sealed class GateMetadataFastReadChild
{
    [XmlAttribute("key")] public string Key { get; set; } = string.Empty;
    public int Amount { get; set; }
}

public sealed class GateMetadataFastReadModel
{
    [XmlAttribute("code")] public string Code { get; set; } = string.Empty;
    [XmlAttribute("revision")] public int Revision { get; set; }
    public string Title { get; set; } = string.Empty;

    [XmlConverter(typeof(GateMetadataMoneyConverter))]
    public GateMetadataMoney? Price { get; set; }

    public int[]? Scores { get; set; }
    public List<string>? Labels { get; set; }
    public HashSet<string>? TagSet { get; set; }
    public Collection<string>? Notes { get; set; }
    public ImmutableArray<int> ImmCodes { get; set; } = ImmutableArray<int>.Empty;
    public GateMetadataFastReadChild? Child { get; set; }

    [XmlElement("FlatChild", IsUnwrapped = true)]
    public List<GateMetadataFastReadChild>? UnwrappedChildren { get; set; }

    [DefaultValue(77)]
    public int DefaultedCount { get; set; } = 1;
}

public sealed class GateMetadataSideEffectModel
{
    public static int CtorCalls;
    public static int NameSetCalls;
    public static void ResetCounters() { CtorCalls = 0; NameSetCalls = 0; }

    public GateMetadataSideEffectModel() => CtorCalls++;

    private string _name = string.Empty;
    public string Name
    {
        get => _name;
        set { NameSetCalls++; _name = value; }
    }

    public int Value { get; set; }
}

#pragma warning disable CXML2051 // Intentionally exercises Metadata-mode interpreted ReflectionFastRead under NativeAOT
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(GateMetadataFastReadModel))]
[XmlSerializable(typeof(GateMetadataFastReadChild))]
[XmlSerializable(typeof(GateMetadataSideEffectModel))]
public partial class MetadataFastReadGateContext : XmlSerializerContext;
#pragma warning restore CXML2051

public sealed class GateDictItem
{
    [XmlAttribute("code")] public string Code { get; set; } = string.Empty;
    public int Quantity { get; set; }
}

public sealed class GateDictAndModernEnvelope
{
    [XmlAttribute("id")] public string Id { get; set; } = string.Empty;
    public Dictionary<string, int>? IntMap { get; set; }
    public FrozenDictionary<string, GateDictItem>? FrozenMap { get; set; }
    public ImmutableDictionary<string, string?>? ImmMap { get; set; }
    public Dictionary<string, Dictionary<string, int>>? NestedMap { get; set; }
    public FrozenSet<int>? FrozenCodes { get; set; }
    public FrozenSet<int>? EmptyFrozenCodes { get; set; }
    public ReadOnlyCollection<GateDictItem>? RoItems { get; set; }
    public ReadOnlyCollection<GateDictItem>? EmptyRoItems { get; set; }
}

[DataContract(Namespace = "urn:stx:aot-dc-1356")]
public sealed class GateDcDictAndModernRecord
{
    [DataMember(Order = 1)] public Dictionary<string, int>? Scores { get; set; }
    [DataMember(Order = 2)] public FrozenDictionary<string, string?>? FrozenMap { get; set; }
    [DataMember(Order = 3)] public ImmutableDictionary<string, int>? ImmMap { get; set; }
    [DataMember(Order = 4)] public FrozenSet<int>? Codes { get; set; }
    [DataMember(Order = 5)] public ReadOnlyCollection<string>? Tags { get; set; }
}

[XmlSerializable(typeof(GateDictAndModernEnvelope))]
[XmlSerializable(typeof(FrozenDictionary<string, GateDictItem>))]
[XmlSerializable(typeof(FrozenSet<int>))]
[XmlSerializable(typeof(ReadOnlyCollection<GateDictItem>))]
public partial class GateDictAndModernDefaultContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly verifies AOT rooting under GenerationMode.Metadata for FrozenSet/FrozenDictionary/ReadOnlyCollection.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(GateDictAndModernEnvelope))]
[XmlSerializable(typeof(FrozenDictionary<string, GateDictItem>))]
[XmlSerializable(typeof(FrozenSet<int>))]
[XmlSerializable(typeof(ReadOnlyCollection<GateDictItem>))]
public partial class GateDictAndModernMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(GateDcDictAndModernRecord))]
public partial class GateDcDictAndModernContext : XmlSerializerContext;

public sealed record GateRecAddress(string Street, string City, string Zip = "00000");

public sealed record GateRecCustomer(
    [property: XmlAttribute("id")] string Id,
    string Name,
    GateRecAddress Billing,
    GateRecAddress? Shipping = null);

public sealed record GateRecOrderLine(
    [property: XmlAttribute("sku")] string Sku,
    int Quantity,
    decimal UnitPrice);

public sealed record GateRecOrder(
    [property: XmlAttribute("id")] string Id,
    GateRecCustomer Customer,
    List<GateRecOrderLine> Lines,
    Dictionary<string, GateRecOrderLine>? BySku = null,
    string Note = "default-note");

public sealed record GateRecTreeNode(
    string Name,
    GateRecTreeNode? Child = null,
    List<GateRecTreeNode>? Children = null);

[XmlSerializable(typeof(GateRecOrder))]
[XmlSerializable(typeof(GateRecTreeNode))]
public partial class GateNestedCtorDefaultContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly verifies Metadata-mode AOT rooting for nested & cyclic positional records.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(GateRecOrder))]
[XmlSerializable(typeof(GateRecTreeNode))]
public partial class GateNestedCtorMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

[global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Auto)]
public struct GateStructPoint : IEquatable<GateStructPoint>
{
    public int X { get; set; }
    public long Y { get; set; }
    public bool Active { get; set; }

    public bool Equals(GateStructPoint other) => X == other.X && Y == other.Y && Active == other.Active;
    public override bool Equals(object? obj) => obj is GateStructPoint other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y, Active);
}

[global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly record struct GateStructMoney(decimal Amount, string Currency);

public sealed class GateStructEnvelope
{
    public GateStructPoint Direct { get; set; }
    public GateStructPoint? Optional { get; set; }
    public GateStructMoney Money { get; set; }
    public List<GateStructPoint?>? Points { get; set; }
    public Dictionary<string, GateStructPoint?>? Map { get; set; }
    public KeyValuePair<string, int> Pair { get; set; }
    public (int, string, bool) Triple { get; set; }
}

[DataContract(Name = "GateDcPointStruct", Namespace = "urn:stx:aot-dc-struct")]
[global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Auto)]
public struct GateDcPointStruct : IEquatable<GateDcPointStruct>
{
    [DataMember(Order = 0)] public int X { get; set; }
    [DataMember(Order = 1)] public long Y { get; set; }

    public bool Equals(GateDcPointStruct other) => X == other.X && Y == other.Y;
    public override bool Equals(object? obj) => obj is GateDcPointStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y);
}

[DataContract(Name = "GateDcRecordStruct", Namespace = "urn:stx:aot-dc-struct")]
[global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly record struct GateDcRecordStruct(
    [property: DataMember(Order = 0)] int Id,
    [property: DataMember(Order = 1)] string Name);

[DataContract(Name = "GateDcExplicitCtorStruct", Namespace = "urn:stx:aot-dc-struct")]
[global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Auto)]
public struct GateDcExplicitCtorStruct
{
    [DataMember(Order = 0)] public int X { get; set; } = 99;
    [DataMember(Order = 1)] public string? Label { get; set; }
    public GateDcExplicitCtorStruct() { }
}

[XmlSerializable(typeof(GateStructPoint))]
[XmlSerializable(typeof(GateStructPoint?))]
[XmlSerializable(typeof(GateStructMoney))]
[XmlSerializable(typeof(GateStructEnvelope))]
[XmlSerializable(typeof(KeyValuePair<string, int>))]
[XmlSerializable(typeof((int, string, bool)))]
[XmlSerializable(typeof((int, int, int, int, int, int, int, int, string)))]
[XmlSerializable(typeof(Tuple<int, string>))]
public partial class GateStructDefaultContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly verifies Metadata-mode AOT rooting for structs, Nullable<TStruct>, KeyValuePair, ValueTuple, and Tuple.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(GateStructPoint))]
[XmlSerializable(typeof(GateStructMoney))]
[XmlSerializable(typeof(GateStructEnvelope))]
[XmlSerializable(typeof(KeyValuePair<string, int>))]
[XmlSerializable(typeof((int, string, bool)))]
[XmlSerializable(typeof((int, int, int, int, int, int, int, int, string)))]
[XmlSerializable(typeof(Tuple<int, string>))]
public partial class GateStructMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(GateDcPointStruct))]
[XmlSerializable(typeof(GateDcRecordStruct))]
[XmlSerializable(typeof(GateDcExplicitCtorStruct))]
public partial class GateDcStructContext : XmlSerializerContext;

[XmlDerivedType(typeof(GatePolyCircle), "circle")]
[XmlDerivedType(typeof(GatePolyRect), "rect")]
public abstract class GatePolyShape;

[XmlDerivedType(typeof(GatePolyFilledCircle), "filled")]
public class GatePolyCircle : GatePolyShape
{
    public int Radius { get; set; }
}

public sealed class GatePolyFilledCircle : GatePolyCircle
{
    public string Fill { get; set; } = string.Empty;
}

public sealed class GatePolyRect : GatePolyShape
{
    public int Width { get; set; }
    public int Height { get; set; }
}

[XmlDerivedType(typeof(GatePolyExpress), "express")]
public class GatePolyParcelBase
{
    public string Code { get; set; } = string.Empty;
}

public sealed class GatePolyExpress : GatePolyParcelBase
{
    public int Days { get; set; }
}

public sealed class GatePolyCanvas
{
    public string Title { get; set; } = string.Empty;
    public GatePolyShape? Primary { get; set; }
    public GatePolyCircle? Highlight { get; set; }
    public List<GatePolyShape?>? Items { get; set; }
    public Dictionary<string, GatePolyShape?>? ByKey { get; set; }
    public GatePolyParcelBase? Delivery { get; set; }
}

[XmlDerivedType(typeof(GatePolyLit), "lit")]
[XmlDerivedType(typeof(GatePolyAdd), "add")]
public abstract class GatePolyExpr;

public sealed class GatePolyLit : GatePolyExpr
{
    public int Value { get; set; }
}

public sealed class GatePolyAdd : GatePolyExpr
{
    public GatePolyExpr? Left { get; set; }
    public GatePolyExpr? Right { get; set; }
}

[XmlSerializable(typeof(GatePolyShape))]
[XmlSerializable(typeof(GatePolyParcelBase))]
[XmlSerializable(typeof(GatePolyCanvas))]
[XmlSerializable(typeof(GatePolyExpr))]
public partial class GatePolyDefaultContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly verifies Metadata-mode parity under NativeAOT for polymorphic hierarchies.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(GatePolyShape))]
[XmlSerializable(typeof(GatePolyParcelBase))]
[XmlSerializable(typeof(GatePolyCanvas))]
[XmlSerializable(typeof(GatePolyExpr))]
public partial class GatePolyMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

[DataContract(Namespace = "urn:stx:aot-dc-poly")]
[KnownType(typeof(GateDcPolySameNs))]
[KnownType(typeof(GateDcPolyCrossNs))]
[KnownType(typeof(GateDcPolyBranch))]
public abstract class GateDcPolyBase
{
    [DataMember(Order = 0)] public string Name { get; set; } = string.Empty;
}

[DataContract(Namespace = "urn:stx:aot-dc-poly")]
public sealed class GateDcPolySameNs : GateDcPolyBase
{
    [DataMember(Order = 1)] public int Count { get; set; }
}

[DataContract(Namespace = "urn:stx:aot-dc-poly-beta")]
public sealed class GateDcPolyCrossNs : GateDcPolyBase
{
    [DataMember(Order = 1)] public string Tag { get; set; } = string.Empty;
}

[DataContract(Namespace = "urn:stx:aot-dc-poly")]
public sealed class GateDcPolyBranch : GateDcPolyBase
{
    [DataMember(Order = 1)] public GateDcPolyBase? Left { get; set; }
    [DataMember(Order = 2)] public GateDcPolyBase? Right { get; set; }
}

[DataContract(Namespace = "urn:stx:aot-dc-poly")]
public sealed class GateDcPolyUnregistered : GateDcPolyBase;

[DataContract(Namespace = "urn:stx:aot-dc-poly")]
public sealed class GateDcPolyEnvelope
{
    [DataMember(Order = 0)] public GateDcPolyBase? Primary { get; set; }
    [DataMember(Order = 1)] public List<GateDcPolyBase?>? Items { get; set; }
    [DataMember(Order = 2)] public Dictionary<string, GateDcPolyBase?>? ByKey { get; set; }
    [DataMember(Order = 3)] public GateDcPolyBase? Tree { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(GateDcPolyBase))]
[XmlSerializable(typeof(GateDcPolyEnvelope))]
public partial class GateDcPolyContext : XmlSerializerContext;

#if NET11_0_OR_GREATER
[XmlPolymorphic(InferClosedTypePolymorphism = true)]
public closed class GateClosedEvent
{
    public string Source { get; set; } = string.Empty;
}

public sealed class GateClosedStarted : GateClosedEvent
{
    public int Port { get; set; }
}

public sealed class GateClosedStopped : GateClosedEvent
{
    public string Reason { get; set; } = string.Empty;
}

[XmlSerializable(typeof(GateClosedEvent))]
public partial class GateClosedDefaultContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly verifies Metadata-mode parity under NativeAOT for C# 15 closed hierarchies.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(GateClosedEvent))]
public partial class GateClosedMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051
#endif

public enum GateChoiceKind
{
    Phone,
    Email,
    [XmlEnum("fax-num")]
    Fax,
}

public enum GateContactChoiceKind
{
    ContactPhone,
    ContactEmail,
    [XmlEnum("contact-fax")]
    ContactFax,
}

public sealed class GateChoiceCard
{
    [XmlAttribute("last4")]
    public string Last4 { get; set; } = string.Empty;
    public decimal Limit { get; set; }
}

public sealed class GateChoiceEnvelope
{
    public string Id { get; set; } = string.Empty;

    [XmlElement("Card", typeof(GateChoiceCard))]
    [XmlElement("Num", typeof(int))]
    public object? Payload { get; set; }

    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlElement("fax-num", typeof(string))]
    [XmlChoiceIdentifier(nameof(EndpointKind))]
    public string? Endpoint { get; set; }

    public GateChoiceKind EndpointKind { get; set; }

    [XmlElement("CardItem", typeof(GateChoiceCard))]
    [XmlElement("NumItem", typeof(int))]
    [XmlElement("TextItem", typeof(string))]
    public object?[]? Entries { get; set; }

    [XmlElement("ContactPhone", typeof(string))]
    [XmlElement("ContactEmail", typeof(string))]
    [XmlElement("contact-fax", typeof(string))]
    [XmlChoiceIdentifier(nameof(ContactKinds))]
    public List<string>? ContactValues { get; set; }

    public List<GateContactChoiceKind>? ContactKinds { get; set; }
}

public sealed class GateHeteroArrayDoc
{
    [XmlArray("Items")]
    [XmlArrayItem("Card", typeof(GateChoiceCard))]
    [XmlArrayItem("Num", typeof(int))]
    [XmlArrayItem("Text", typeof(string), IsNullable = true)]
    public object?[]? Items { get; set; }

    [XmlArray("SkipNulls")]
    [XmlArrayItem("Text", typeof(string), IsNullable = false)]
    [XmlArrayItem("Num", typeof(int), IsNullable = false)]
    public object?[]? SkipNulls { get; set; }

    [XmlArray("NoNil", IsNullable = false)]
    [XmlArrayItem("V", typeof(int))]
    public int[]? NoNil { get; set; }

    [XmlArray("Matrix")]
    [XmlArrayItem("Row", NestingLevel = 0)]
    [XmlArrayItem("N", typeof(int), NestingLevel = 1, IsNullable = false)]
    [XmlArrayItem("S", typeof(string), NestingLevel = 1, IsNullable = true)]
    public object?[][]? Matrix { get; set; }
}

#if NET11_0_OR_GREATER
public union GateFastPetUnion(GateCat, GateDog, int);

[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute)]
public union GateFastDiscPetUnion(GateCat, GateDog, int);

[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "kind", DiscriminatorNamespace = "urn:stx:aot-union-disc")]
public union GateFastCustomDiscUnion(GateCat, GateDog);

public sealed class GateFastExprLit { public int Value { get; set; } }
public sealed class GateFastExprAdd { public GateFastExprUnion Left { get; set; } public GateFastExprUnion Right { get; set; } }
public union GateFastExprUnion(GateFastExprLit, GateFastExprAdd);

[Union]
[global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly struct GateFastBoxingFreeUnion
{
    private readonly byte _tag;
    private readonly int _i;
    private readonly string? _s;

    public GateFastBoxingFreeUnion(int value) { _tag = 1; _i = value; _s = null; }
    public GateFastBoxingFreeUnion(string value) { _tag = 2; _i = 0; _s = value; }

    public bool HasValue => _tag != 0;
    public object? Value => _tag switch { 1 => _i, 2 => _s, _ => null };
    public bool TryGetValue(out int value) { if (_tag == 1) { value = _i; return true; } value = default; return false; }
    public bool TryGetValue(out string value) { if (_tag == 2) { value = _s!; return true; } value = default!; return false; }
}
#endif

[XmlSerializable(typeof(GateChoiceEnvelope))]
[XmlSerializable(typeof(GateHeteroArrayDoc))]
#if NET11_0_OR_GREATER
[XmlSerializable(typeof(GateFastPetUnion))]
[XmlSerializable(typeof(GateFastPetUnion?))]
[XmlSerializable(typeof(GateFastDiscPetUnion))]
[XmlSerializable(typeof(GateFastCustomDiscUnion))]
[XmlSerializable(typeof(GateFastExprUnion))]
[XmlSerializable(typeof(GateFastBoxingFreeUnion))]
#endif
public partial class GateChoicesUnionsDefaultContext : XmlSerializerContext;

#pragma warning disable CXML2051 // Explicitly verifies Metadata-mode parity under NativeAOT for choices, heterogeneous arrays, and C# 15 unions.
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(GateChoiceEnvelope))]
[XmlSerializable(typeof(GateHeteroArrayDoc))]
#if NET11_0_OR_GREATER
[XmlSerializable(typeof(GateFastPetUnion))]
[XmlSerializable(typeof(GateFastDiscPetUnion))]
[XmlSerializable(typeof(GateFastCustomDiscUnion))]
[XmlSerializable(typeof(GateFastExprUnion))]
[XmlSerializable(typeof(GateFastBoxingFreeUnion))]
#endif
public partial class GateChoicesUnionsMetadataContext : XmlSerializerContext;
#pragma warning restore CXML2051

internal sealed class GateUtf8CoreXmlWriter(IBufferWriter<byte> sink) : CoreXmlWriter
{
    private const string XmlnsUri = "http://www.w3.org/2000/xmlns/";
    private const string XmlUri = "http://www.w3.org/XML/1998/namespace";

    private readonly Utf8XmlWriter _writer = new(sink, maxDepth: 64, maxNameLength: 1024, maxAttributes: 256, maxDocumentBytes: 1_000_000, namespaceMode: true);
    private readonly List<List<(string Prefix, string Ns)>> _scopes = [];
    private readonly StringBuilder _attrValue = new();
    private CoreXmlWriteState _state = CoreXmlWriteState.Start;
    private bool _inAttr;
    private string? _attrPrefix;
    private string? _attrLocal;
    private string? _attrNs;

    public override CoreXmlWriteState WriteState => _state;

    public override void WriteStartDocument() => _writer.XmlDeclaration(includeEncoding: false, standalone: null);
    public override void WriteStartDocument(bool standalone) => _writer.XmlDeclaration(includeEncoding: false, standalone: standalone);
    public override void WriteEndDocument() => _writer.Complete();
    public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) => throw new NotSupportedException();

    public override void WriteStartElement(string? prefix, string localName, string? ns)
    {
        _scopes.Add([]);
        string qname = string.IsNullOrEmpty(prefix) ? localName : prefix + ":" + localName;
        _writer.StartElement(qname);
        if (!string.IsNullOrEmpty(ns))
        {
            string pfx = prefix ?? string.Empty;
            if (!string.Equals(LookupNamespace(pfx), ns, StringComparison.Ordinal))
            {
                _scopes[^1].Add((pfx, ns));
                _writer.Attribute(pfx.Length == 0 ? "xmlns" : "xmlns:" + pfx, ns);
            }
        }
        else if (string.IsNullOrEmpty(prefix) && !string.IsNullOrEmpty(LookupNamespace(string.Empty)))
        {
            _scopes[^1].Add((string.Empty, string.Empty));
            _writer.Attribute("xmlns", string.Empty);
        }
        _state = CoreXmlWriteState.Element;
    }

    public override void WriteEndElement()
    {
        _writer.EndElement();
        _scopes.RemoveAt(_scopes.Count - 1);
        _state = _scopes.Count == 0 ? CoreXmlWriteState.Prolog : CoreXmlWriteState.Content;
    }

    public override void WriteFullEndElement()
    {
        _writer.FullEndElement();
        _scopes.RemoveAt(_scopes.Count - 1);
        _state = _scopes.Count == 0 ? CoreXmlWriteState.Prolog : CoreXmlWriteState.Content;
    }

    public override void WriteStartAttribute(string? prefix, string localName, string? ns)
    {
        _attrPrefix = prefix;
        _attrLocal = localName;
        _attrNs = ns;
        _attrValue.Clear();
        _inAttr = true;
        _state = CoreXmlWriteState.Attribute;
    }

    public override void WriteEndAttribute()
    {
        string value = _attrValue.ToString();
        _inAttr = false;
        _state = CoreXmlWriteState.Element;
        if (string.Equals(_attrNs, XmlnsUri, StringComparison.Ordinal))
        {
            if (string.Equals(_attrPrefix, "xmlns", StringComparison.Ordinal))
            {
                _scopes[^1].Add((_attrLocal!, value));
                _writer.Attribute("xmlns:" + _attrLocal, value);
            }
            else
            {
                _scopes[^1].Add((string.Empty, value));
                _writer.Attribute("xmlns", value);
            }
        }
        else if (!string.IsNullOrEmpty(_attrNs))
        {
            string pfx = !string.IsNullOrEmpty(_attrPrefix) ? _attrPrefix : (LookupPrefix(_attrNs) ?? "p1");
            if (!string.Equals(LookupNamespace(pfx), _attrNs, StringComparison.Ordinal))
            {
                _scopes[^1].Add((pfx, _attrNs));
                _writer.Attribute("xmlns:" + pfx, _attrNs);
            }
            _writer.Attribute(pfx + ":" + _attrLocal, value);
        }
        else
        {
            _writer.Attribute(_attrLocal!, value);
        }
    }

    public override void WriteCData(string? text) { _writer.CData(text ?? string.Empty); _state = CoreXmlWriteState.Content; }
    public override void WriteComment(string? text) { _writer.Comment(text ?? string.Empty); _state = CoreXmlWriteState.Content; }
    public override void WriteProcessingInstruction(string name, string? text) { _writer.ProcessingInstruction(name, text ?? string.Empty); _state = CoreXmlWriteState.Content; }
    public override void WriteEntityRef(string name) => throw new NotSupportedException();
    public override void WriteCharEntity(char ch) => WriteString(ch.ToString());
    public override void WriteWhitespace(string? ws) => WriteString(ws);

    public override void WriteString(string? text)
    {
        if (text is null) return;
        if (_inAttr)
        {
            _attrValue.Append(text);
        }
        else
        {
            _writer.Text(text);
            _state = CoreXmlWriteState.Content;
        }
    }

    public override void WriteSurrogateCharEntity(char lowChar, char highChar) => WriteString(new string([highChar, lowChar]));
    public override void WriteChars(char[] buffer, int index, int count) => WriteString(new string(buffer, index, count));
    public override void WriteRaw(char[] buffer, int index, int count) => _writer.WriteRawUtf8(Encoding.UTF8.GetBytes(buffer, index, count));
    public override void WriteRaw(string data) => _writer.WriteRawUtf8(Encoding.UTF8.GetBytes(data));

    public override void WriteBase64(byte[] buffer, int index, int count)
    {
        _writer.Base64Value(buffer.AsSpan(index, count));
        _state = CoreXmlWriteState.Content;
    }

    public override void WriteBinHex(byte[] buffer, int index, int count)
    {
        _writer.BinHex(buffer.AsSpan(index, count));
        _state = CoreXmlWriteState.Content;
    }

    public override void WriteNmToken(string name) => WriteString(name);
    public override void WriteName(string name) => WriteString(name);

    public override void WriteQualifiedName(string localName, string? ns)
    {
        if (string.IsNullOrEmpty(ns))
        {
            WriteString(localName);
            return;
        }
        string? pfx = LookupPrefix(ns);
        if (string.IsNullOrEmpty(pfx))
            throw new InvalidOperationException($"Namespace '{ns}' is not bound in scope.");
        WriteString(pfx + ":" + localName);
    }

    public override void Flush() => _writer.Flush();

    public override string? LookupPrefix(string ns)
    {
        if (string.Equals(ns, XmlUri, StringComparison.Ordinal)) return "xml";
        if (string.Equals(ns, XmlnsUri, StringComparison.Ordinal)) return "xmlns";
        for (int i = _scopes.Count - 1; i >= 0; i--)
        {
            var frame = _scopes[i];
            for (int j = frame.Count - 1; j >= 0; j--)
            {
                if (string.Equals(frame[j].Ns, ns, StringComparison.Ordinal) &&
                    string.Equals(LookupNamespace(frame[j].Prefix), ns, StringComparison.Ordinal))
                {
                    return frame[j].Prefix;
                }
            }
        }
        return null;
    }

    private string? LookupNamespace(string prefix)
    {
        if (string.Equals(prefix, "xml", StringComparison.Ordinal)) return XmlUri;
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal)) return XmlnsUri;
        for (int i = _scopes.Count - 1; i >= 0; i--)
        {
            var frame = _scopes[i];
            for (int j = frame.Count - 1; j >= 0; j--)
            {
                if (string.Equals(frame[j].Prefix, prefix, StringComparison.Ordinal))
                    return frame[j].Ns;
            }
        }
        return null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _writer.Dispose();
            _state = CoreXmlWriteState.Closed;
        }
        base.Dispose(disposing);
    }
}
