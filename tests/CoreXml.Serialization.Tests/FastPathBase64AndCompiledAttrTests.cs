using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using System.Xml.Linq;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(12_345)] // % 3 == 0
    [TestCase(12_346)] // % 3 == 1 (trailing "==")
    [TestCase(12_347)] // % 3 == 2 (trailing "=")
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
        Encoding.UTF8.GetString(reflBytes).ShouldBe(reflXml);

        // SourceGen Default & Metadata
        string sgXml = StxSerializer.Serialize(sample, defaultCtx);
        string metaXml = StxSerializer.Serialize(sample, metaCtx);
        sgXml.ShouldBe(reflXml);
        metaXml.ShouldBe(reflXml);

        // Native BCL equivalence
        var bcl = new BclSerializer(typeof(FastBase64Bundle));
        using var bclSw = new StringWriter();
        bcl.Serialize(bclSw, sample);
        var bclDoc = XDocument.Parse(bclSw.ToString());
        foreach (var attr in bclDoc.Root!.Attributes().Where(a => a.IsNamespaceDeclaration &&
            (string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal) ||
             string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema", StringComparison.Ordinal))).ToArray())
            attr.Remove();
        XNode.DeepEquals(bclDoc.Root, XDocument.Parse(reflXml).Root).ShouldBeTrue($"XML mismatch:\n{reflXml}");

        // Chunked PipeWriter streaming (exercises WriteLargeBase64ElementAsync)
        var pipe = new Pipe();
        await StxSerializer.SerializeAsync(pipe.Writer, sample, options);
        await pipe.Writer.CompleteAsync();
        using var pipeOut = new MemoryStream();
        await pipe.Reader.CopyToAsync(pipeOut);
        Encoding.UTF8.GetString(pipeOut.ToArray()).ShouldBe(reflXml);

        // Direct fast-path verification (Reflection & SourceGen)
        CoreXml.Internal.ReflectionFastWrite.TrySerializeToBytes(sample, typeof(FastBase64Bundle), options, null, out byte[]? fastWriteBytes).ShouldBeTrue();
        fastWriteBytes.ShouldBe(reflBytes);
        CoreXml.Internal.ReflectionFastRead.TryDeserializeSpan(reflBytes, typeof(FastBase64Bundle), new XmlSerializerOptions(), null, out object? fastReadObj).ShouldBeTrue();
        AssertBundleEqual(sample, fastReadObj.ShouldBeOfType<FastBase64Bundle>());

        defaultCtx.TrySerialize(typeof(FastBase64Bundle), sample, out byte[]? sgFastBytes).ShouldBeTrue();
        sgFastBytes.ShouldBe(reflBytes);
        defaultCtx.TryDeserialize(typeof(FastBase64Bundle), reflBytes, out object? sgFastObj).ShouldBeTrue();
        AssertBundleEqual(sample, sgFastObj.ShouldBeOfType<FastBase64Bundle>());

        // Repeated deserialization across string/span/stream
        for (int i = 0; i < 4; i++)
            AssertBundleEqual(sample, StxSerializer.Deserialize<FastBase64Bundle>(reflBytes.AsSpan()));
        AssertBundleEqual(sample, StxSerializer.Deserialize<FastBase64Bundle>(reflXml));
        AssertBundleEqual(sample, StxSerializer.Deserialize<FastBase64Bundle>(sgXml, defaultCtx));
        AssertBundleEqual(sample, StxSerializer.Deserialize<FastBase64Bundle>(metaXml, metaCtx));
    }

    [Test]
    public void Base64_fast_read_handles_mime_line_wrapping_empty_nil_cdata_and_invalid_fallback()
    {
        byte[] expected = Encoding.UTF8.GetBytes("Synthetic C-CDA ClinicalDocument payload for MIME Base64 wrapping verification 0123456789!");
        string b64 = Convert.ToBase64String(expected);
        string wrappedB64 = "\n  " + b64[..36] + "\r\n  " + b64[36..72] + "\n\t" + b64[72..] + "  \n";

        string wrappedXml = $"<DocumentBundle id=\"wrap\" xmlns=\"urn:stx:test:doc\"><Document>{wrappedB64}</Document><Thumbnail /></DocumentBundle>";
        byte[] wrappedUtf8 = Encoding.UTF8.GetBytes(wrappedXml);

        CoreXml.Internal.ReflectionFastRead.TryDeserializeSpan(wrappedUtf8, typeof(FastBase64Bundle), new XmlSerializerOptions(), null, out object? reflObj).ShouldBeTrue();
        var refl = reflObj.ShouldBeOfType<FastBase64Bundle>();
        refl.Document.ShouldBe(expected);
        refl.Thumbnail.ShouldNotBeNull();
        refl.Thumbnail.ShouldBeEmpty();

        (FastBase64DefaultContext.Default.TryDeserialize(typeof(FastBase64Bundle), wrappedUtf8, out object? sgObj)).ShouldBeTrue();
        var sg = sgObj.ShouldBeOfType<FastBase64Bundle>();
        sg.Document.ShouldBe(expected);
        sg.Thumbnail.ShouldNotBeNull();
        sg.Thumbnail.ShouldBeEmpty();

        // CDATA + whitespace-only empty + xsi:nil
        string cdataXml = $"<DocumentBundle id=\"cd\" xmlns=\"urn:stx:test:doc\"><Document><![CDATA[{b64}]]></Document><Thumbnail>   </Thumbnail></DocumentBundle>";
        var fromCdataRefl = StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(cdataXml).AsSpan());
        var fromCdataSg = StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(cdataXml).AsSpan(), FastBase64DefaultContext.Default);
        fromCdataRefl!.Document.ShouldBe(expected);
        (fromCdataRefl.Thumbnail!).ShouldBeEmpty();
        fromCdataSg!.Document.ShouldBe(expected);
        (fromCdataSg.Thumbnail!).ShouldBeEmpty();

        string nilXml = "<DocumentBundle id=\"nil\" xmlns=\"urn:stx:test:doc\"><Document xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></DocumentBundle>";
        StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(nilXml).AsSpan())!.Document.ShouldBeNull();
        StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(nilXml).AsSpan(), FastBase64DefaultContext.Default)!.Document.ShouldBeNull();

        // Invalid Base64 & malformed padding edge cases cleanly decline fast path and surface FormatException
        foreach (string bad in new[] { "!!!NOT-BASE64!!!", "==", "====", "A===", "AQ==AQ==" })
        {
            string invalidXml = $"<DocumentBundle id=\"bad\" xmlns=\"urn:stx:test:doc\"><Document>{bad}</Document></DocumentBundle>";
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(invalidXml).AsSpan()));
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => StxSerializer.Deserialize<FastBase64Bundle>(Encoding.UTF8.GetBytes(invalidXml).AsSpan(), FastBase64DefaultContext.Default));
        }

        // DefaultIgnoreCondition = Never emits xsi:nil for null byte[], and WhenWritingDefault omits null byte[]
        var nullDoc = new FastBase64Bundle { Id = "nil-write", Document = null, Thumbnail = null };
        string neverXml = StxSerializer.Serialize(nullDoc, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.Never });
        string neverSgXml = StxSerializer.Serialize(nullDoc, FastBase64DefaultContext.Default);
        neverSgXml.ShouldBe(neverXml);
        neverXml.ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);

        var defaultIgnoreOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        string omitXml = StxSerializer.Serialize(nullDoc, defaultIgnoreOpts);
        omitXml.ShouldNotContain("<Document ",Shouldly.Case.Sensitive);
        omitXml.ShouldNotContain("<Document>",Shouldly.Case.Sensitive);
        omitXml.ShouldNotContain("<Thumbnail",Shouldly.Case.Sensitive);

        // Reflection fast path supports [XmlAttribute] byte[] and List<byte[]>
        var extra = new FastBase64AttrAndListModel
        {
            Hash = [0xDE, 0xAD, 0xBE, 0xEF],
            Chunks = [[1, 2], [], null, [3, 4, 5]],
        };
        CoreXml.Internal.ReflectionFastWrite.TrySerializeToBytes(extra, typeof(FastBase64AttrAndListModel), new XmlSerializerOptions(), null, out byte[]? extraBytes).ShouldBeTrue();
        extraBytes.ShouldNotBeNull();
        CoreXml.Internal.ReflectionFastRead.TryDeserializeSpan(extraBytes, typeof(FastBase64AttrAndListModel), new XmlSerializerOptions(), null, out object? extraObj).ShouldBeTrue();
        var parsedExtra = extraObj.ShouldBeOfType<FastBase64AttrAndListModel>();
        parsedExtra.Hash.ShouldBe(extra.Hash);
        parsedExtra.Chunks.Count.ShouldBe(4);
        parsedExtra.Chunks[0].ShouldBe(new byte[] { 1, 2 });
        (parsedExtra.Chunks[1]!).ShouldBeEmpty();
        parsedExtra.Chunks[2].ShouldBeNull();
        parsedExtra.Chunks[3].ShouldBe(new byte[] { 3, 4, 5 });
    }

    [Test]
    public void Compiled_attr_child_preserves_polymorphism_rejection()
    {
        var valid = CreateSample(payloadBytes: 32);
        var options = new XmlSerializerOptions();
        for (int i = 0; i < 4; i++)
            _ = StxSerializer.Serialize(valid, options);

        var derived = CreateSample(payloadBytes: 32);
        derived.Status = new DerivedAttrOnlyCode { Value = "active", Extra = "nope" };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => StxSerializer.Serialize(derived, options));

        var derivedInArray = CreateSample(payloadBytes: 32);
        derivedInArray.Markers = [new DerivedAttrOnlyCode { Value = "m1", Extra = "nope" }];
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => StxSerializer.Serialize(derivedInArray, options));
    }

    private static void AssertBundleEqual(FastBase64Bundle expected, FastBase64Bundle? actual)
    {
        actual.ShouldNotBeNull();
        actual.Id.ShouldBe(expected.Id);
        actual.MimeType.ShouldBe(expected.MimeType);
        actual.Document.ShouldBe(expected.Document);
        actual.Thumbnail.ShouldBe(expected.Thumbnail);
        actual.Status!.Value.ShouldBe(expected.Status!.Value);
        NUnit.Framework.Assert.That(actual.Tags, Is.EqualTo(expected.Tags).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        actual.Extensions!.Count.ShouldBe(expected.Extensions!.Count);
        actual.Extensions[0].Url.ShouldBe(expected.Extensions[0].Url);
        actual.Extensions[0].ValueString!.Value.ShouldBe(expected.Extensions[0].ValueString!.Value);
        actual.Extensions[1].Url.ShouldBe(expected.Extensions[1].Url);
        actual.Extensions[1].ValueString.ShouldBeNull();
        NUnit.Framework.Assert.That(actual.Markers!.Select(m => m.Value).ToArray(), Is.EqualTo(expected.Markers!.Select(m => m.Value).ToArray()).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
}
