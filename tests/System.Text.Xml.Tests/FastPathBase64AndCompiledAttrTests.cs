using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using Xunit;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

[BclXmlRoot("DocumentBundle", Namespace = "urn:stx:test:doc")]
[XmlRoot("DocumentBundle", Namespace = "urn:stx:test:doc")]
public sealed class FastBase64Bundle
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string Id { get; set; } = "";

    [BclXmlElement("MimeType", Namespace = "urn:stx:test:doc")]
    [XmlElement("MimeType", Namespace = "urn:stx:test:doc")]
    public string MimeType { get; set; } = "text/xml";

    [BclXmlElement("Document", Namespace = "urn:stx:test:doc")]
    [XmlElement("Document", Namespace = "urn:stx:test:doc")]
    public byte[]? Document { get; set; }

    [BclXmlElement("Thumbnail", Namespace = "urn:stx:test:doc")]
    [XmlElement("Thumbnail", Namespace = "urn:stx:test:doc")]
    public byte[]? Thumbnail { get; set; }

    [BclXmlElement("Status", Namespace = "urn:stx:test:doc")]
    [XmlElement("Status", Namespace = "urn:stx:test:doc")]
    public FastAttrOnlyCode? Status { get; set; }

    [BclXmlElement("Tag", Namespace = "urn:stx:test:doc")]
    [XmlElement("Tag", Namespace = "urn:stx:test:doc", IsUnwrapped = true)]
    public List<string>? Tags { get; set; }

    [BclXmlElement("Extension", Namespace = "urn:stx:test:doc")]
    [XmlElement("Extension", Namespace = "urn:stx:test:doc", IsUnwrapped = true)]
    public List<FastAttrExtension>? Extensions { get; set; }

    [BclXmlElement("Marker", Namespace = "urn:stx:test:doc")]
    [XmlElement("Marker", Namespace = "urn:stx:test:doc", IsUnwrapped = true)]
    public FastAttrOnlyCode[]? Markers { get; set; }
}

public class FastAttrOnlyCode
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";
}

public sealed class DerivedAttrOnlyCode : FastAttrOnlyCode
{
    [XmlAttribute("extra")]
    public string Extra { get; set; } = "";
}

public sealed class FastAttrExtension
{
    [BclXmlAttribute("url")]
    [XmlAttribute("url")]
    public string Url { get; set; } = "";

    [BclXmlElement("ValueString", Namespace = "urn:stx:test:doc")]
    [XmlElement("ValueString", Namespace = "urn:stx:test:doc")]
    public FastAttrOnlyCode? ValueString { get; set; }
}

[XmlRoot("Base64Extra")]
public sealed class FastBase64AttrAndListModel
{
    [XmlAttribute("hash")]
    public byte[]? Hash { get; set; }

    [XmlElement("Chunks")]
    public List<byte[]?> Chunks { get; set; } = [];
}

[XmlSerializable(typeof(FastBase64Bundle))]
[XmlSerializable(typeof(FastAttrOnlyCode))]
[XmlSerializable(typeof(FastAttrExtension))]
public sealed partial class FastBase64DefaultContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(FastBase64Bundle))]
[XmlSerializable(typeof(FastAttrOnlyCode))]
[XmlSerializable(typeof(FastAttrExtension))]
public sealed partial class FastBase64MetadataContext : XmlSerializerContext;

public sealed class FastPathBase64AndCompiledAttrTests
{
    private static FastBase64Bundle CreateSample(int payloadBytes)
    {
        byte[] payload = new byte[payloadBytes];
        for (int i = 0; i < payload.Length; i++)
            payload[i] = (byte)((i * 31 + 7) & 0xFF);

        return new FastBase64Bundle
        {
            Id = "doc-001",
            MimeType = "application/xml",
            Document = payload,
            Thumbnail = [],
            Status = new FastAttrOnlyCode { Value = "active" },
            Tags = ["tefca", "iti-39"],
            Extensions =
            [
                new FastAttrExtension
                {
                    Url = "https://sequoiaproject.org/fhir/StructureDefinition/org-status",
                    ValueString = new FastAttrOnlyCode { Value = "approved" },
                },
                new FastAttrExtension
                {
                    Url = "https://sequoiaproject.org/fhir/StructureDefinition/empty-ext",
                    ValueString = null,
                },
            ],
            Markers =
            [
                new FastAttrOnlyCode { Value = "m1" },
                new FastAttrOnlyCode { Value = "m2" },
            ],
        };
    }

    [Theory]
    [InlineData(12_345)] // % 3 == 0
    [InlineData(12_346)] // % 3 == 1 (trailing "==")
    [InlineData(12_347)] // % 3 == 2 (trailing "=")
    public async Task Base64_and_compiled_attr_children_match_BCL_across_all_tiers_and_warm_JIT(int payloadBytes)
    {
        var sample = CreateSample(payloadBytes); // > 3072 to trigger chunked Base64 streaming
        var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        var defaultCtx = new FastBase64DefaultContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull });
        var metaCtx = new FastBase64MetadataContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull });

        // Warm Reflection fast-write/fast-read 5x so JIT DynamicMethod compilation activates
        string reflXml = "";
        for (int i = 0; i < 5; i++)
            reflXml = StxSerializer.Serialize(sample, options);

        byte[] reflBytes = StxSerializer.SerializeToUtf8Bytes(sample, options);
        Assert.Equal(reflXml, Encoding.UTF8.GetString(reflBytes));

        // SourceGen Default & Metadata
        string sgXml = StxSerializer.Serialize(sample, defaultCtx);
        string metaXml = StxSerializer.Serialize(sample, metaCtx);
        Assert.Equal(reflXml, sgXml);
        Assert.Equal(reflXml, metaXml);

        // Native BCL equivalence
        var bcl = new BclSerializer(typeof(FastBase64Bundle));
        using var bclSw = new StringWriter();
        bcl.Serialize(bclSw, sample);
        var bclDoc = XDocument.Parse(bclSw.ToString());
        foreach (var attr in bclDoc.Root!.Attributes().Where(a => a.IsNamespaceDeclaration &&
            (string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal) ||
             string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema", StringComparison.Ordinal))).ToArray())
            attr.Remove();
        Assert.True(XNode.DeepEquals(bclDoc.Root, XDocument.Parse(reflXml).Root), $"XML mismatch:\n{reflXml}");

        // Chunked PipeWriter streaming (exercises WriteLargeBase64ElementAsync)
        var pipe = new Pipe();
        await StxSerializer.SerializeAsync(pipe.Writer, sample, options);
        await pipe.Writer.CompleteAsync();
        using var pipeOut = new MemoryStream();
        await pipe.Reader.CopyToAsync(pipeOut);
        Assert.Equal(reflXml, Encoding.UTF8.GetString(pipeOut.ToArray()));

        // Direct fast-path verification (Reflection & SourceGen)
        Assert.True(System.Text.Xml.Internal.ReflectionFastWrite.TrySerializeToBytes(sample, typeof(FastBase64Bundle), options, null, out byte[]? fastWriteBytes));
        Assert.Equal(reflBytes, fastWriteBytes);
        Assert.True(System.Text.Xml.Internal.ReflectionFastRead.TryDeserializeSpan(reflBytes, typeof(FastBase64Bundle), new XmlSerializerOptions(), null, out object? fastReadObj));
        AssertBundleEqual(sample, Assert.IsType<FastBase64Bundle>(fastReadObj));

        Assert.True(defaultCtx.TrySerialize(typeof(FastBase64Bundle), sample, out byte[]? sgFastBytes));
        Assert.Equal(reflBytes, sgFastBytes);
        Assert.True(defaultCtx.TryDeserialize(typeof(FastBase64Bundle), reflBytes, out object? sgFastObj));
        AssertBundleEqual(sample, Assert.IsType<FastBase64Bundle>(sgFastObj));

        // Repeated deserialization across string/span/stream
        for (int i = 0; i < 4; i++)
            AssertBundleEqual(sample, StxSerializer.Deserialize<FastBase64Bundle>(reflBytes.AsSpan()));
        AssertBundleEqual(sample, StxSerializer.Deserialize<FastBase64Bundle>(reflXml));
        AssertBundleEqual(sample, StxSerializer.Deserialize<FastBase64Bundle>(sgXml, defaultCtx));
        AssertBundleEqual(sample, StxSerializer.Deserialize<FastBase64Bundle>(metaXml, metaCtx));
    }

    [Fact]
    public void Base64_fast_read_handles_mime_line_wrapping_empty_nil_cdata_and_invalid_fallback()
    {
        byte[] expected = Encoding.UTF8.GetBytes("Synthetic C-CDA ClinicalDocument payload for MIME Base64 wrapping verification 0123456789!");
        string b64 = Convert.ToBase64String(expected);
        string wrappedB64 = "\n  " + b64[..36] + "\r\n  " + b64[36..72] + "\n\t" + b64[72..] + "  \n";

        string wrappedXml = $"<DocumentBundle id=\"wrap\" xmlns=\"urn:stx:test:doc\"><Document>{wrappedB64}</Document><Thumbnail /></DocumentBundle>";
        byte[] wrappedUtf8 = Encoding.UTF8.GetBytes(wrappedXml);

        Assert.True(System.Text.Xml.Internal.ReflectionFastRead.TryDeserializeSpan(wrappedUtf8, typeof(FastBase64Bundle), new XmlSerializerOptions(), null, out object? reflObj));
        var refl = Assert.IsType<FastBase64Bundle>(reflObj);
        Assert.Equal(expected, refl.Document);
        Assert.NotNull(refl.Thumbnail);
        Assert.Empty(refl.Thumbnail);

        Assert.True(FastBase64DefaultContext.Default.TryDeserialize(typeof(FastBase64Bundle), wrappedUtf8, out object? sgObj));
        var sg = Assert.IsType<FastBase64Bundle>(sgObj);
        Assert.Equal(expected, sg.Document);
        Assert.NotNull(sg.Thumbnail);
        Assert.Empty(sg.Thumbnail);

        // CDATA + whitespace-only empty + xsi:nil
        string cdataXml = $"<DocumentBundle id=\"cd\" xmlns=\"urn:stx:test:doc\"><Document><![CDATA[{b64}]]></Document><Thumbnail>   </Thumbnail></DocumentBundle>";
        var fromCdataRefl = StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(cdataXml).AsSpan());
        var fromCdataSg = StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(cdataXml).AsSpan(), FastBase64DefaultContext.Default);
        Assert.Equal(expected, fromCdataRefl!.Document);
        Assert.Empty(fromCdataRefl.Thumbnail!);
        Assert.Equal(expected, fromCdataSg!.Document);
        Assert.Empty(fromCdataSg.Thumbnail!);

        string nilXml = "<DocumentBundle id=\"nil\" xmlns=\"urn:stx:test:doc\"><Document xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></DocumentBundle>";
        Assert.Null(StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(nilXml).AsSpan())!.Document);
        Assert.Null(StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(nilXml).AsSpan(), FastBase64DefaultContext.Default)!.Document);

        // Invalid Base64 & malformed padding edge cases cleanly decline fast path and surface FormatException
        foreach (string bad in new[] { "!!!NOT-BASE64!!!", "==", "====", "A===", "AQ==AQ==" })
        {
            string invalidXml = $"<DocumentBundle id=\"bad\" xmlns=\"urn:stx:test:doc\"><Document>{bad}</Document></DocumentBundle>";
            Assert.Throws<FormatException>(() => StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(invalidXml).AsSpan()));
            Assert.Throws<FormatException>(() => StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(invalidXml).AsSpan(), FastBase64DefaultContext.Default));
        }

        // DefaultIgnoreCondition = Never emits xsi:nil for null byte[], and WhenWritingDefault omits null byte[]
        var nullDoc = new FastBase64Bundle { Id = "nil-write", Document = null, Thumbnail = null };
        string neverXml = StxSerializer.Serialize(nullDoc, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.Never });
        string neverSgXml = StxSerializer.Serialize(nullDoc, FastBase64DefaultContext.Default);
        Assert.Equal(neverXml, neverSgXml);
        Assert.Contains("xsi:nil=\"true\"", neverXml, StringComparison.Ordinal);

        var defaultIgnoreOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        string omitXml = StxSerializer.Serialize(nullDoc, defaultIgnoreOpts);
        Assert.DoesNotContain("<Document ", omitXml, StringComparison.Ordinal);
        Assert.DoesNotContain("<Document>", omitXml, StringComparison.Ordinal);
        Assert.DoesNotContain("<Thumbnail", omitXml, StringComparison.Ordinal);

        // Reflection fast path supports [XmlAttribute] byte[] and List<byte[]>
        var extra = new FastBase64AttrAndListModel
        {
            Hash = [0xDE, 0xAD, 0xBE, 0xEF],
            Chunks = [[1, 2], [], null, [3, 4, 5]],
        };
        Assert.True(System.Text.Xml.Internal.ReflectionFastWrite.TrySerializeToBytes(extra, typeof(FastBase64AttrAndListModel), new XmlSerializerOptions(), null, out byte[]? extraBytes));
        Assert.NotNull(extraBytes);
        Assert.True(System.Text.Xml.Internal.ReflectionFastRead.TryDeserializeSpan(extraBytes, typeof(FastBase64AttrAndListModel), new XmlSerializerOptions(), null, out object? extraObj));
        var parsedExtra = Assert.IsType<FastBase64AttrAndListModel>(extraObj);
        Assert.Equal(extra.Hash, parsedExtra.Hash);
        Assert.Equal(4, parsedExtra.Chunks.Count);
        Assert.Equal(new byte[] { 1, 2 }, parsedExtra.Chunks[0]);
        Assert.Empty(parsedExtra.Chunks[1]!);
        Assert.Null(parsedExtra.Chunks[2]);
        Assert.Equal(new byte[] { 3, 4, 5 }, parsedExtra.Chunks[3]);
    }

    [Fact]
    public void Compiled_attr_child_preserves_polymorphism_rejection()
    {
        var valid = CreateSample(payloadBytes: 32);
        var options = new XmlSerializerOptions();
        for (int i = 0; i < 4; i++)
            _ = StxSerializer.Serialize(valid, options);

        var derived = CreateSample(payloadBytes: 32);
        derived.Status = new DerivedAttrOnlyCode { Value = "active", Extra = "nope" };
        Assert.Throws<NotSupportedException>(() => StxSerializer.Serialize(derived, options));

        var derivedInArray = CreateSample(payloadBytes: 32);
        derivedInArray.Markers = [new DerivedAttrOnlyCode { Value = "m1", Extra = "nope" }];
        Assert.Throws<NotSupportedException>(() => StxSerializer.Serialize(derivedInArray, options));
    }

    private static void AssertBundleEqual(FastBase64Bundle expected, FastBase64Bundle? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.MimeType, actual.MimeType);
        Assert.Equal(expected.Document, actual.Document);
        Assert.Equal(expected.Thumbnail, actual.Thumbnail);
        Assert.Equal(expected.Status!.Value, actual.Status!.Value);
        Assert.Equal(expected.Tags, actual.Tags, StringComparer.Ordinal);
        Assert.Equal(expected.Extensions!.Count, actual.Extensions!.Count);
        Assert.Equal(expected.Extensions[0].Url, actual.Extensions[0].Url);
        Assert.Equal(expected.Extensions[0].ValueString!.Value, actual.Extensions[0].ValueString!.Value);
        Assert.Equal(expected.Extensions[1].Url, actual.Extensions[1].Url);
        Assert.Null(actual.Extensions[1].ValueString);
        Assert.Equal(expected.Markers!.Select(m => m.Value).ToArray(), actual.Markers!.Select(m => m.Value).ToArray(), StringComparer.Ordinal);
    }
}
