using System.Diagnostics;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Dom;
using CoreXml.Internal;
using CoreXml.Mtom;
using CoreXml.Serialization;
using StxSerializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[XmlRoot("P30CoreDeepNode")]
public sealed class P30CoreDeepNode
{
    [XmlElement("P30CoreDeepNode")]
    public P30CoreDeepNode? Child { get; set; }

    [XmlElement("Value")]
    public string? Value { get; set; }

    [XmlAttribute("tag")]
    public string? Tag { get; set; }
}

[XmlRoot("P30H03Container")]
public sealed class P30H03Container
{
    [XmlAttribute("a")]
    public string? A { get; set; }

    [XmlElement("NullableItem")]
    public string? NullableItem { get; set; }

    [XmlElement("PresentItem")]
    public string? PresentItem { get; set; }
}

[XmlRoot("P30MtomItems")]
public sealed class P30MtomItems
{
    [XmlElement("Item", IsUnwrapped = true)]
    public List<byte[]> Items { get; set; } = [];
}

[XmlSerializable(typeof(P30CoreDeepNode))]
[XmlSerializable(typeof(P30H03Container))]
[XmlSerializable(typeof(P30MtomItems))]
public partial class P30CoreSecurityContext : XmlSerializerContext;

public sealed class P30CoreSecurityTests
{
    private static byte[] BuildDeepNamespaceAndAttributeXml(int depth, int xmlnsPerLevel, int leafPrefixedAttrs)
    {
        int xmlnsLevels = depth - 1;
        var sb = new StringBuilder(xmlnsLevels * xmlnsPerLevel * 20 + leafPrefixedAttrs * 24 + 256);
        for (int d = 0; d < depth; d++)
        {
            sb.Append("<P30CoreDeepNode");
            if (d < xmlnsLevels)
            {
                for (int i = 0; i < xmlnsPerLevel; i++)
                    sb.Append(" xmlns:p").Append(d).Append('_').Append(i).Append("=\"urn:d").Append(d).Append(':').Append(i).Append('"');
                sb.Append('>');
            }
            else
            {
                sb.Append(" tag=\"leaf-attr\"");
                for (int i = 0; i < leafPrefixedAttrs - 1; i++)
                {
                    int srcDepth = (i * 17) % xmlnsLevels;
                    int srcIdx = (i * 13) % xmlnsPerLevel;
                    sb.Append(" p").Append(srcDepth).Append('_').Append(srcIdx).Append(":a").Append(i).Append("=\"v").Append(i).Append('"');
                }
                sb.Append("><Value>deep-ok</Value>");
            }
        }

        for (int d = depth - 1; d >= 0; d--)
            sb.Append("</P30CoreDeepNode>");

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    // =========================================================================
    // H-02 (#905): Async streaming attribute & prefix validation DoS
    // =========================================================================

    [Test]
    public async Task H02_DeserializeAsync_DeepWideXmlnsAndPrefixedAttrs_StreamAndPipe_CompletesQuickly()
    {
        // 63 ancestor elements x 256 xmlns bindings + depth-64 leaf with 256 attributes (including 255 prefixed attrs across all depths).
        byte[] xmlBytes = BuildDeepNamespaceAndAttributeXml(depth: 64, xmlnsPerLevel: 256, leafPrefixedAttrs: 256);
        var options = new XmlSerializerOptions { MaxDepth = 128 };

        // Warm up plan generation once before timing.
        await using (var warm = new MemoryStream("<P30CoreDeepNode><Value>w</Value></P30CoreDeepNode>"u8.ToArray()))
        {
            _ = await StxSerializer.DeserializeAsync<P30CoreDeepNode>(warm, options);
        }

        var swStream = Stopwatch.StartNew();
        await using (var ms = new MemoryStream(xmlBytes, writable: false))
        {
            P30CoreDeepNode? root = await StxSerializer.DeserializeAsync<P30CoreDeepNode>(ms, options);
            swStream.Stop();
            root.ShouldNotBeNull();
            (swStream.ElapsedMilliseconds < 2_500).ShouldBeTrue($"Stream DeserializeAsync took {swStream.ElapsedMilliseconds} ms");
            P30CoreDeepNode cur = root!;
            for (int d = 0; d < 63; d++)
            {
                cur.Child.ShouldNotBeNull();
                cur = cur.Child!;
            }
            cur.Tag.ShouldBe("leaf-attr");
            cur.Value.ShouldBe("deep-ok");
        }

        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        await pipe.Writer.WriteAsync(xmlBytes);
        await pipe.Writer.CompleteAsync();
        var swPipe = Stopwatch.StartNew();
        P30CoreDeepNode? pipeRoot = await StxSerializer.DeserializeAsync<P30CoreDeepNode>(pipe.Reader, options);
        swPipe.Stop();
        pipeRoot.ShouldNotBeNull();
        (swPipe.ElapsedMilliseconds < 2_500).ShouldBeTrue($"PipeReader DeserializeAsync took {swPipe.ElapsedMilliseconds} ms");
        P30CoreDeepNode pipeCur = pipeRoot!;
        for (int d = 0; d < 63; d++)
            pipeCur = pipeCur.Child!;
        pipeCur.Tag.ShouldBe("leaf-attr");
        pipeCur.Value.ShouldBe("deep-ok");
    }

    [Test]
    public async Task H02_DeserializeAsync_LongPrefixesExceeding256Bytes_AndDuplicateExpandedAttribute_WorkAccurately()
    {
        // Exercise ArrayPool<char>.Shared fallback in PushPrefixBinding/Resolve* (>256 UTF-8 byte prefixes up to 1024 bytes).
        string longPrefix = "pfx_" + new string('a', 1000);
        string longXml =
            $"<P30CoreDeepNode xmlns:{longPrefix}=\"urn:long-ns\" {longPrefix}:ignored=\"1\">" +
            $"<Value {longPrefix}:ok=\"yes\">long-prefix-ok</Value>" +
            "</P30CoreDeepNode>";
        byte[] longBytes = Encoding.UTF8.GetBytes(longXml);

        await using (var ms = new MemoryStream(longBytes, writable: false))
        {
            P30CoreDeepNode? res = await StxSerializer.DeserializeAsync<P30CoreDeepNode>(ms);
            res.ShouldNotBeNull();
            res!.Value.ShouldBe("long-prefix-ok");
        }

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(longBytes);
        await pipe.Writer.CompleteAsync();
        P30CoreDeepNode? pipeRes = await StxSerializer.DeserializeAsync<P30CoreDeepNode>(pipe.Reader);
        (pipeRes?.Value).ShouldBe("long-prefix-ok");

        // Duplicate expanded attribute across distinct prefixes bound to the same URI must still fail.
        byte[] dupXml = "<P30CoreDeepNode xmlns:a=\"urn:same\" xmlns:b=\"urn:same\" a:Dup=\"1\" b:Dup=\"2\"><Value>x</Value></P30CoreDeepNode>"u8.ToArray();
        await using var dupMs = new MemoryStream(dupXml, writable: false);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await StxSerializer.DeserializeAsync<P30CoreDeepNode>(dupMs));
    }

    [Test]
    public async Task H02_DeserializeAsync_Exceeding65536ActiveNamespaceBindings_ThrowsMaxNamespaceDeclarationsExceeded()
    {
        // 33 nested elements x 2,048 xmlns = 67,584 active bindings > 65,536 cap.
        // Shallow depth (33 < default MaxDepth 64) exercises multi-level cumulative namespace tracking
        // without risking OS thread stack overflow on smaller Windows/macOS worker thread stacks.
        var sb = new StringBuilder(33 * 2048 * 20);
        for (int d = 0; d < 33; d++)
        {
            sb.Append("<P30CoreDeepNode");
            for (int i = 0; i < 2048; i++)
                sb.Append(" xmlns:p").Append(d).Append('_').Append(i).Append("=\"u").Append(i).Append('"');
            sb.Append('>');
        }
        for (int d = 0; d < 33; d++)
            sb.Append("</P30CoreDeepNode>");

        byte[] payload = Encoding.UTF8.GetBytes(sb.ToString());
        var deepOptions = new XmlSerializerOptions { MaxDepth = 64 };

        // Sync span path (FastXmlReader -> Utf8CoreXmlReader fallback) must enforce the same 65,536 active binding cap.
        XmlProcessingException syncEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            StxSerializer.Deserialize<P30CoreDeepNode>(payload.AsSpan(), deepOptions));
        syncEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);

        await using var ms = new MemoryStream(payload, writable: false);
        XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await StxSerializer.DeserializeAsync<P30CoreDeepNode>(ms, deepOptions));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
    }

    // =========================================================================
    // H-03 (#906): FastXmlReader.IsNilElement O(N^2) CPU DoS
    // =========================================================================

    [Test]
    public void H03_FiftyThousandXmlnsAndNil_ReflectionAndSourceGen_CompletesLinearlyWithExactSemantics()
    {
        // 1. Single start tag with a="1" + 50,000 xmlns:pN="u" declarations.
        var sb1 = new StringBuilder(50_000 * 18 + 96);
        sb1.Append("<P30H03Container a=\"1\"");
        for (int i = 0; i < 50_000; i++)
            sb1.Append(" xmlns:p").Append(i).Append("=\"u\"");
        sb1.Append("><PresentItem>ok</PresentItem></P30H03Container>");
        byte[] bytes1 = Encoding.UTF8.GetBytes(sb1.ToString());

        var swRefl1 = Stopwatch.StartNew();
        P30H03Container? refl1 = StxSerializer.Deserialize<P30H03Container>(bytes1);
        swRefl1.Stop();
        (refl1?.A).ShouldBe("1");
        (refl1?.PresentItem).ShouldBe("ok");
        (swRefl1.ElapsedMilliseconds < 2_500).ShouldBeTrue($"Reflection 50k xmlns took {swRefl1.ElapsedMilliseconds} ms");

        var swGen1 = Stopwatch.StartNew();
        P30H03Container? gen1 = StxSerializer.Deserialize<P30H03Container>(bytes1, P30CoreSecurityContext.Default);
        swGen1.Stop();
        (gen1?.A).ShouldBe("1");
        (gen1?.PresentItem).ShouldBe("ok");
        (swGen1.ElapsedMilliseconds < 2_500).ShouldBeTrue($"SourceGen 50k xmlns took {swGen1.ElapsedMilliseconds} ms");

        // 2. Single start tag (<NullableItem .../>) with 50,000 xmlns:xN="http://www.w3.org/2001/XMLSchema-instance" + x49999:nil="true"
        var sb2 = new StringBuilder(50_000 * 60 + 128);
        sb2.Append("<P30H03Container><NullableItem");
        for (int i = 0; i < 50_000; i++)
            sb2.Append(" xmlns:x").Append(i).Append("=\"http://www.w3.org/2001/XMLSchema-instance\"");
        sb2.Append(" x49999:nil=\"true\"/><PresentItem>kept</PresentItem></P30H03Container>");
        byte[] bytes2 = Encoding.UTF8.GetBytes(sb2.ToString());

        var swRefl2 = Stopwatch.StartNew();
        P30H03Container? refl2 = StxSerializer.Deserialize<P30H03Container>(bytes2);
        swRefl2.Stop();
        refl2!.NullableItem.ShouldBeNull();
        refl2.PresentItem.ShouldBe("kept");
        (swRefl2.ElapsedMilliseconds < 2_500).ShouldBeTrue($"Reflection 50k xsi:nil took {swRefl2.ElapsedMilliseconds} ms");

        var swGen2 = Stopwatch.StartNew();
        P30H03Container? gen2 = StxSerializer.Deserialize<P30H03Container>(bytes2, P30CoreSecurityContext.Default);
        swGen2.Stop();
        gen2!.NullableItem.ShouldBeNull();
        gen2.PresentItem.ShouldBe("kept");
        (swGen2.ElapsedMilliseconds < 2_500).ShouldBeTrue($"SourceGen 50k xsi:nil took {swGen2.ElapsedMilliseconds} ms");

        // 3. Shadowed xsi prefix on child element (xmlns:x49999="urn:not-xsi" shadows ancestor xmlns:x49999="...XMLSchema-instance").
        byte[] shadowedBytes = Encoding.UTF8.GetBytes(
            "<P30H03Container xmlns:x49999=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<NullableItem xmlns:x49999=\"urn:not-xsi\" x49999:nil=\"true\">not-nil</NullableItem>" +
            "</P30H03Container>");
        (StxSerializer.Deserialize<P30H03Container>(shadowedBytes)?.NullableItem).ShouldBe("not-nil");
        (StxSerializer.Deserialize<P30H03Container>(shadowedBytes, P30CoreSecurityContext.Default)?.NullableItem).ShouldBe("not-nil");
    }

    [Test]
    public void H03_FastXmlReader_Direct_EnforcesTagCapAndLinearIsNilElement()
    {
        // Single tag > 256 xmlns declarations triggers MaxAttributesPerTag fallback (StructuralError == true) immediately.
        var sbOver = new StringBuilder(50_000 * 18 + 64);
        sbOver.Append("<Root");
        for (int i = 0; i < 50_000; i++)
            sbOver.Append(" xmlns:p").Append(i).Append("=\"u\"");
        sbOver.Append("/>");
        byte[] overBytes = Encoding.UTF8.GetBytes(sbOver.ToString());

        var swCap = Stopwatch.StartNew();
        var readerOver = new FastXmlReader(overBytes);
        _ = readerOver.SkipRootOpenTag();
        swCap.Stop();
        readerOver.StructuralError.ShouldBeTrue();
        readerOver.IsNilElement().ShouldBeFalse();
        (swCap.ElapsedMilliseconds < 5_000).ShouldBeTrue($"FastXmlReader cap check took {swCap.ElapsedMilliseconds} ms");

        // Nested within per-tag 256 cap (80 levels x 250 xmlns = 20,000 active bindings) stays on fast path and checks IsNilElement linearly.
        var sbNested = new StringBuilder(80 * 250 * 22 + 256);
        for (int d = 0; d < 80; d++)
        {
            sbNested.Append("<N").Append(d);
            for (int i = 0; i < 250; i++)
            {
                string ns = (d == 79 && i == 249) ? "http://www.w3.org/2001/XMLSchema-instance" : "urn:dummy";
                sbNested.Append(" xmlns:q").Append(d).Append('_').Append(i).Append("=\"").Append(ns).Append('"');
            }
            sbNested.Append('>');
        }
        sbNested.Append("<Target q79_249:nil=\"true\"/>");
        sbNested.Append("<Shadowed xmlns:q79_249=\"urn:shadow\" q79_249:nil=\"true\"/>");
        for (int d = 79; d >= 0; d--)
            sbNested.Append("</N").Append(d).Append('>');

        byte[] nestedBytes = Encoding.UTF8.GetBytes(sbNested.ToString());
        var swFast = Stopwatch.StartNew();
        var fastReader = new FastXmlReader(nestedBytes);
        _ = fastReader.SkipRootOpenTag();
        bool sawTargetNil = false;
        bool sawShadowedNil = true;
        while (fastReader.NextTag(out ReadOnlySpan<byte> tagName))
        {
            if (tagName.SequenceEqual("Target"u8))
                sawTargetNil = fastReader.IsNilElement();
            else if (tagName.SequenceEqual("Shadowed"u8))
                sawShadowedNil = fastReader.IsNilElement();
        }
        swFast.Stop();

        fastReader.StructuralError.ShouldBeFalse();
        sawTargetNil.ShouldBeTrue();
        sawShadowedNil.ShouldBeFalse();
        (swFast.ElapsedMilliseconds < 1_000).ShouldBeTrue($"FastXmlReader nested IsNilElement took {swFast.ElapsedMilliseconds} ms");
    }

    // =========================================================================
    // H-04 (#907): Dom.XmlDocument O(U^2) interning & O(N x B) prefix lookup
    // =========================================================================

    [Test]
    public void H04_DomXmlDocument_100kUniqueDefaultNamespaces_CompletesLinearlyWithAccurateSampling()
    {
        const int count = 100_000;
        var sb = new StringBuilder(count * 24 + 32);
        sb.Append("<root>");
        for (int i = 0; i < count; i++)
            sb.Append("<a xmlns=\"urn:u").Append(i).Append("\"/>");
        sb.Append("</root>");
        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());

        var sw = Stopwatch.StartNew();
        using XmlDocument doc = XmlDocument.Parse(bytes, maxDocumentBytes: bytes.Length + 1024);
        sw.Stop();
        (sw.ElapsedMilliseconds < 2_500).ShouldBeTrue($"Dom 100k unique xmlns took {sw.ElapsedMilliseconds} ms");

        int idx = 0;
        foreach (XmlElementView el in doc.RootElement.EnumerateElements())
        {
            if (idx == 0)
                el.NamespaceUri.ShouldBe("urn:u0");
            else if (idx == 50_000)
                el.NamespaceUri.ShouldBe("urn:u50000");
            else if (idx == count - 1)
                el.NamespaceUri.ShouldBe($"urn:u{count - 1}");
            idx++;
        }
        idx.ShouldBe(count);
    }

    [Test]
    public void H04_DomXmlDocument_DeepWidePrefixTree_XmlLang_LongPrefix_AndXml11Unbind_ResolveAccurately()
    {
        // 63 deep x 256 xmlns + prefixed children, xml:lang, and >256-byte prefix.
        string longPrefix = "dom_" + new string('p', 320);
        var sb = new StringBuilder(63 * 256 * 20 + 2048);
        for (int d = 0; d < 63; d++)
        {
            sb.Append("<n").Append(d);
            int limit = d == 0 ? 255 : 256;
            for (int i = 0; i < limit; i++)
                sb.Append(" xmlns:p").Append(d).Append('_').Append(i).Append("=\"urn:d").Append(d).Append(':').Append(i).Append('"');
            if (d == 0)
                sb.Append(" xmlns:").Append(longPrefix).Append("=\"urn:long-dom\"");
            sb.Append('>');
        }
        sb.Append("<p0_7:c xml:lang=\"en\"/>");
        sb.Append('<').Append(longPrefix).Append(":leaf/>");
        sb.Append("<p62_255:tail/>");
        for (int d = 62; d >= 0; d--)
            sb.Append("</n").Append(d).Append('>');
        byte[] deepBytes = Encoding.UTF8.GetBytes(sb.ToString());

        var sw = Stopwatch.StartNew();
        using (XmlDocument doc = XmlDocument.Parse(deepBytes, new Utf8XmlReaderOptions { MaxDepth = 128 }, maxDocumentBytes: deepBytes.Length + 1024))
        {
            sw.Stop();
            (sw.ElapsedMilliseconds < 2_500).ShouldBeTrue($"Dom 64x256 prefix tree took {sw.ElapsedMilliseconds} ms");

            XmlElementView cur = doc.RootElement;
            for (int d = 1; d < 63; d++)
                cur = cur.EnumerateElements().Single();

            XmlElementView[] leaves = cur.EnumerateElements().ToArray();
            leaves.Length.ShouldBe(3);
            leaves[0].NamespaceUri.ShouldBe("urn:d0:7");
            leaves[0].GetAttribute("lang", "http://www.w3.org/XML/1998/namespace").ShouldBe("en");
            leaves[1].NamespaceUri.ShouldBe("urn:long-dom");
            leaves[2].NamespaceUri.ShouldBe("urn:d62:255");
        }

        // XML 1.1 prefix unbinding (xmlns:u="") restores prior scope after end element.
        const string xml11 =
            "<?xml version=\"1.1\"?>" +
            "<r xmlns:u=\"urn:outer\">" +
            "<u:in><inner xmlns:u=\"\"><plain/></inner><u:after/></u:in>" +
            "</r>";
        using (XmlDocument doc11 = XmlDocument.Parse(Encoding.UTF8.GetBytes(xml11), new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 }))
        {
            XmlElementView uIn = doc11.RootElement.EnumerateElements().Single();
            uIn.NamespaceUri.ShouldBe("urn:outer");
            XmlElementView[] kids = uIn.EnumerateElements().ToArray();
            kids[0].NamespaceUri.ShouldBe(string.Empty);
            kids[1].NamespaceUri.ShouldBe("urn:outer");
        }

        // Unbound prefix after XML 1.1 unbind throws FormatException.
        const string xml11Unbound =
            "<?xml version=\"1.1\"?>" +
            "<r xmlns:u=\"urn:outer\"><inner xmlns:u=\"\"><u:broken/></inner></r>";
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlDocument.Parse(Encoding.UTF8.GetBytes(xml11Unbound), new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 }));
    }

    [Test]
    public void H04_DomXmlDocument_Exceeding65536ActiveBindings_ThrowsMaxNamespaceDeclarationsExceeded()
    {
        var sb = new StringBuilder(260 * 256 * 18);
        for (int d = 0; d < 260; d++)
        {
            sb.Append("<n");
            for (int i = 0; i < 256; i++)
                sb.Append(" xmlns:p").Append(d).Append('_').Append(i).Append("=\"u").Append(i).Append('"');
            sb.Append('>');
        }
        for (int d = 0; d < 260; d++)
            sb.Append("</n>");

        byte[] overBytes = Encoding.UTF8.GetBytes(sb.ToString());
        XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlDocument.Parse(overBytes, new Utf8XmlReaderOptions { MaxDepth = 300 }, maxDocumentBytes: overBytes.Length + 1024));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
    }

    // =========================================================================
    // H-05 (#908): MTOM <xop:Include> reference-reuse amplification OOM DoS
    // =========================================================================

    private static (byte[] PackageBytes, string ContentType) BuildRawMtomPackage(
        string attachmentCid,
        byte[] attachmentBytes,
        int includeCount)
    {
        const string boundary = "p30-mtom-boundary";
        const string rootCid = "root@p30.invalid";

        var xmlSb = new StringBuilder(includeCount * 64 + 128);
        xmlSb.Append("<P30MtomItems>");
        for (int i = 0; i < includeCount; i++)
            xmlSb.Append("<Item><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:").Append(attachmentCid).Append("\"/></Item>");
        xmlSb.Append("</P30MtomItems>");

        using var ms = new MemoryStream();
        byte[] header1 = Encoding.ASCII.GetBytes(
            $"--{boundary}\r\n" +
            $"Content-ID: <{rootCid}>\r\n" +
            "Content-Type: application/xop+xml; charset=utf-8; type=\"application/xml\"\r\n" +
            "Content-Transfer-Encoding: binary\r\n\r\n");
        ms.Write(header1);
        ms.Write(Encoding.UTF8.GetBytes(xmlSb.ToString()));

        byte[] header2 = Encoding.ASCII.GetBytes(
            $"\r\n--{boundary}\r\n" +
            $"Content-ID: <{attachmentCid}>\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            "Content-Transfer-Encoding: binary\r\n\r\n");
        ms.Write(header2);
        ms.Write(attachmentBytes);
        ms.Write(Encoding.ASCII.GetBytes($"\r\n--{boundary}--\r\n"));

        string contentType = $"multipart/related; type=\"application/xop+xml\"; start=\"<{rootCid}>\"; boundary=\"{boundary}\"";
        return (ms.ToArray(), contentType);
    }

    [Test]
    public void H05_MtomReuseAmplification_BoundedByMaxTotalAttachmentBytesAndMaxTotalResolvedBytes()
    {
        byte[] chunk64K = new byte[64 * 1024];
        for (int i = 0; i < chunk64K.Length; i++)
            chunk64K[i] = unchecked((byte)(i & 0xFF));

        // 1. 64 KiB attachment referenced 1,000 times (~64 MiB amplification) with MaxTotalAttachmentBytes = 1 MiB -> MaxSizeExceeded!
        (byte[] pkg1000, string ct1000) = BuildRawMtomPackage("att64k@p30.invalid", chunk64K, includeCount: 1_000);
        var limits1M = new XmlXopLimits { MaxTotalAttachmentBytes = 1024 * 1024 };

        using (var ms = new MemoryStream(pkg1000, writable: false))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlMtomSerializer.Deserialize<P30MtomItems>(ms, ct1000, limits: limits1M));
            (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded).ShouldBeTrue(                $"Expected MaxSizeExceeded, got {ex.FailureKind}: {ex.Message}");
        }

        // 2. Explicit MaxTotalResolvedBytes override works in both directions:
        //    10 references to 64 KiB = 640 KiB total resolved bytes.
        (byte[] pkg10, string ct10) = BuildRawMtomPackage("att64k@p30.invalid", chunk64K, includeCount: 10);

        //    2a. Lower MaxTotalResolvedBytes (512 KiB < 1 MiB MaxTotalAttachmentBytes) -> rejected!
        var lowerResolvedLimits = new XmlXopLimits
        {
            MaxTotalAttachmentBytes = 1024 * 1024,
            MaxTotalResolvedBytes = 512 * 1024,
        };
        using (var msLow = new MemoryStream(pkg10, writable: false))
        {
            XmlProcessingException lowEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlMtomSerializer.Deserialize<P30MtomItems>(msLow, ct10, limits: lowerResolvedLimits));
            lowEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        //    2b. Higher MaxTotalResolvedBytes (2 MiB > 1 MiB MaxTotalAttachmentBytes) -> allowed!
        var higherResolvedLimits = new XmlXopLimits
        {
            MaxTotalAttachmentBytes = 1024 * 1024,
            MaxTotalResolvedBytes = 2 * 1024 * 1024,
        };
        using (var msHigh = new MemoryStream(pkg10, writable: false))
        using (XmlMtomDeserializationResult<P30MtomItems> okHigh =
            XmlMtomSerializer.Deserialize<P30MtomItems>(msHigh, ct10, limits: higherResolvedLimits))
        {
            okHigh.Value!.Items.Count.ShouldBe(10);
            okHigh.Value.Items[0].ShouldBe(chunk64K);
            okHigh.Value.Items[9].ShouldBe(chunk64K);
        }

        // 3. Normal 1-reference MTOM package succeeds with default limits.
        (byte[] pkg1, string ct1) = BuildRawMtomPackage("att64k@p30.invalid", chunk64K, includeCount: 1);
        using (var ms1 = new MemoryStream(pkg1, writable: false))
        using (XmlMtomDeserializationResult<P30MtomItems> ok1 =
            XmlMtomSerializer.Deserialize<P30MtomItems>(ms1, ct1))
        {
            ok1.Value!.Items.ShouldHaveSingleItem();
            ok1.Value.Items[0].ShouldBe(chunk64K);
        }
    }

    [Test]
    public void H05_MtomZeroByteAttachmentReferenceCountCap_RejectsAbove65536()
    {
        // 65,537 references to a 0-byte attachment must hit the reference-count cap (MaxSizeExceeded).
        // Test both XmlInMemoryXopResolver directly and full multipart MTOM deserialization.
        var limits = new XmlXopLimits { MaxParts = 10 }; // maxReferences = Max(65_536, 10 * 64) = 65_536
        var resolver = new XmlInMemoryXopResolver(limits);
        resolver.AddAttachment("zero@p30.invalid", ReadOnlyMemory<byte>.Empty);

        for (int i = 0; i < 65_536; i++)
            resolver.TryReadAttachmentBytes("zero@p30.invalid", out _).ShouldBeTrue();

        XmlProcessingException resolverEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            resolver.TryReadAttachmentBytes("zero@p30.invalid", out _));
        resolverEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        (byte[] pkgZeroFlood, string ctZeroFlood) = BuildRawMtomPackage("zero@p30.invalid", [], includeCount: 65_537);
        using var ms = new MemoryStream(pkgZeroFlood, writable: false);
        XmlProcessingException mtomEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlMtomSerializer.Deserialize<P30MtomItems>(ms, ctZeroFlood, limits: limits));
        mtomEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
    }
}
