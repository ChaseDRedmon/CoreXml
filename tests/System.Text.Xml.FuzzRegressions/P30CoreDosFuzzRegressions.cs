using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.FuzzRegressions;

[XmlRoot("Leaf")]
public sealed class P30FuzzLeaf
{
    [XmlElement("Text")]
    public string? Text { get; set; }

    [XmlElement("NullableValue")]
    public string? NullableValue { get; set; }
}

[XmlRoot("H03Root")]
public sealed class P30FuzzH03Root
{
    [XmlAttribute("a")]
    public string? A { get; set; }

    [XmlElement("Child")]
    public string? Child { get; set; }
}

public sealed class P30CoreDosFuzzRegressions
{
    [Fact]
    public async Task H02_AsyncStreaming_DeepWideXmlnsAndPrefixedAttributes_BoundedTime_StreamAndPipe()
    {
        var options = new XmlSerializerOptions { MaxDepth = 128 };
        await using (var warm = new MemoryStream("<P30FuzzDeepNode><Value>w</Value></P30FuzzDeepNode>"u8.ToArray()))
        {
            _ = await StxSerializer.DeserializeAsync<P30FuzzDeepNode>(warm, options);
        }

        // 63 ancestor elements x 256 xmlns declarations (16,128 active bindings) + depth-64 leaf with 256 prefixed attributes.
        byte[] typedPayload = BuildRecursiveDeepXml(depth: 64, xmlnsPerLevel: 256, leafPrefixedAttrs: 256);

        var swStream = Stopwatch.StartNew();
        await using (var ms = new MemoryStream(typedPayload, writable: false))
        {
            P30FuzzDeepNode? node = await StxSerializer.DeserializeAsync<P30FuzzDeepNode>(ms, options);
            swStream.Stop();
            Assert.NotNull(node);
            Assert.True(swStream.ElapsedMilliseconds < 2_500, $"Stream DeserializeAsync took {swStream.ElapsedMilliseconds} ms");
            P30FuzzDeepNode cur = node!;
            for (int d = 0; d < 63; d++)
            {
                Assert.NotNull(cur.Child);
                cur = cur.Child!;
            }
            Assert.Equal("leaf-ok", cur.Value);
        }

        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        await pipe.Writer.WriteAsync(typedPayload);
        await pipe.Writer.CompleteAsync();
        var swPipe = Stopwatch.StartNew();
        P30FuzzDeepNode? pipeNode = await StxSerializer.DeserializeAsync<P30FuzzDeepNode>(pipe.Reader, options);
        swPipe.Stop();
        Assert.NotNull(pipeNode);
        Assert.True(swPipe.ElapsedMilliseconds < 2_500, $"PipeReader DeserializeAsync took {swPipe.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task H02_AsyncStreaming_DuplicateExpandedAttrAndBindingCap_FailClosed()
    {
        byte[] dupXml = "<P30FuzzLeaf xmlns:a=\"urn:same\" xmlns:b=\"urn:same\" a:Dup=\"1\" b:Dup=\"2\"><Text>x</Text></P30FuzzLeaf>"u8.ToArray();
        await using (var ms = new MemoryStream(dupXml, writable: false))
        {
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
                await StxSerializer.DeserializeAsync<P30FuzzLeaf>(ms));
        }

        // > 65,536 active namespace bindings (260 levels x 256 xmlns = 66,560)
        var sb = new StringBuilder(260 * 256 * 18);
        for (int d = 0; d < 260; d++)
        {
            sb.Append("<P30FuzzDeepNode");
            for (int i = 0; i < 256; i++)
                sb.Append(" xmlns:p").Append(d).Append('_').Append(i).Append("=\"u").Append(i).Append('"');
            sb.Append('>');
        }
        for (int d = 0; d < 260; d++)
            sb.Append("</P30FuzzDeepNode>");

        byte[] overCapXml = Encoding.UTF8.GetBytes(sb.ToString());
        await using var overMs = new MemoryStream(overCapXml, writable: false);
        XmlProcessingException ex = await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            await StxSerializer.DeserializeAsync<P30FuzzDeepNode>(overMs, new XmlSerializerOptions { MaxDepth = 300 }));
        Assert.Equal(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded, ex.FailureKind);
    }

    [Fact]
    public void H03_FiftyThousandXmlnsAndXsiNil_BoundedLinearTimeAndExactSemantics()
    {
        var sbAttrs = new StringBuilder(50_000 * 18 + 64);
        sbAttrs.Append("<H03Root a=\"1\"");
        for (int i = 0; i < 50_000; i++)
            sbAttrs.Append(" xmlns:p").Append(i).Append("=\"u\"");
        sbAttrs.Append("><Child>ok</Child></H03Root>");
        byte[] manyXmlns = Encoding.UTF8.GetBytes(sbAttrs.ToString());

        var sw1 = Stopwatch.StartNew();
        P30FuzzH03Root? res1 = StxSerializer.Deserialize<P30FuzzH03Root>(manyXmlns);
        sw1.Stop();
        Assert.NotNull(res1);
        Assert.Equal("1", res1!.A);
        Assert.Equal("ok", res1.Child);
        Assert.True(sw1.ElapsedMilliseconds < 2_500, $"50k xmlns deserialize took {sw1.ElapsedMilliseconds} ms");

        // 50,000 xmlns:xN="http://www.w3.org/2001/XMLSchema-instance" + x49999:nil="true"
        var sbNil = new StringBuilder(50_000 * 60 + 128);
        sbNil.Append("<Leaf");
        for (int i = 0; i < 50_000; i++)
            sbNil.Append(" xmlns:x").Append(i).Append("=\"http://www.w3.org/2001/XMLSchema-instance\"");
        sbNil.Append("><NullableValue x49999:nil=\"true\"/></Leaf>");
        byte[] nilBytes = Encoding.UTF8.GetBytes(sbNil.ToString());

        var sw2 = Stopwatch.StartNew();
        P30FuzzLeaf? res2 = StxSerializer.Deserialize<P30FuzzLeaf>(nilBytes);
        sw2.Stop();
        Assert.NotNull(res2);
        Assert.Null(res2!.NullableValue);
        Assert.True(sw2.ElapsedMilliseconds < 2_500, $"50k xsi:nil deserialize took {sw2.ElapsedMilliseconds} ms");
    }

    private static byte[] BuildRecursiveDeepXml(int depth, int xmlnsPerLevel, int leafPrefixedAttrs)
    {
        int xmlnsLevels = depth - 1;
        var sb = new StringBuilder(xmlnsLevels * xmlnsPerLevel * 20 + leafPrefixedAttrs * 24 + 256);
        for (int d = 0; d < depth; d++)
        {
            sb.Append("<P30FuzzDeepNode");
            if (d < xmlnsLevels)
            {
                for (int i = 0; i < xmlnsPerLevel; i++)
                    sb.Append(" xmlns:p").Append(d).Append('_').Append(i).Append("=\"urn:d").Append(d).Append(':').Append(i).Append('"');
                sb.Append('>');
            }
            else
            {
                for (int i = 0; i < leafPrefixedAttrs; i++)
                {
                    int srcDepth = (i * 17) % xmlnsLevels;
                    int srcIdx = (i * 13) % xmlnsPerLevel;
                    sb.Append(" p").Append(srcDepth).Append('_').Append(srcIdx).Append(":attr").Append(i).Append("=\"v").Append(i).Append('"');
                }
                sb.Append("><Value>leaf-ok</Value>");
            }
        }

        for (int d = depth - 1; d >= 0; d--)
            sb.Append("</P30FuzzDeepNode>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}

public sealed class P30FuzzDeepNode
{
    [XmlElement("P30FuzzDeepNode")]
    public P30FuzzDeepNode? Child { get; set; }

    [XmlElement("Value")]
    public string? Value { get; set; }
}
