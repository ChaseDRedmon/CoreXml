using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using Xunit;

namespace CoreXml.Tests;

public sealed class Med3FastXmlAndBase64Tests
{
    // -----------------------------------------------------------------------
    // Issue #1315: FastXmlReader prefix hash index (promotion, LIFO pop, scale)
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(64)]
    [InlineData(200)]
    public void Issue1315_FastXmlReader_PrefixResolution_ShadowingAndScopePop_AcrossLinearAndBucketedThresholds(int prefixCount)
    {
        var sb = new StringBuilder();
        sb.Append("<p0:Root xmlns=\"urn:default:outer\"");
        for (int i = 0; i < prefixCount; i++)
        {
            sb.Append(" xmlns:p").Append(i.ToString(CultureInfo.InvariantCulture))
              .Append("=\"urn:ns:").Append(i.ToString(CultureInfo.InvariantCulture)).Append('"');
        }
        sb.Append('>');

        // Child rebinds p0 and default namespace, declares an inner-only prefix, and resolves both.
        sb.Append("<Inner xmlns=\"urn:default:inner\" xmlns:p0=\"urn:ns:shadow0\" xmlns:innerOnly=\"urn:ns:inner\">");
        sb.Append("<p0:Shadowed/>");
        sb.Append("<innerOnly:OnlyHere/>");
        sb.Append("<DefaultChild/>");
        sb.Append("<AttrHost p0:ok=\"1\"/>");
        sb.Append("</Inner>");

        // After Inner closes, p0 and default namespace must restore to outer scope, and innerOnly must be gone.
        sb.Append("<p0:Restored/>");
        sb.Append("<p").Append((prefixCount - 1).ToString(CultureInfo.InvariantCulture)).Append(":LastPrefix/>");
        sb.Append("<DefaultRestored/>");
        sb.Append("</p0:Root>");

        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        var reader = new FastXmlReader(utf8, maxDepth: 64);
        ReadOnlySpan<byte> rootRaw = reader.SkipRootOpenTag();
        Assert.True(reader.TryResolveElementTag(rootRaw, out ReadOnlySpan<byte> rootLocal, out string? rootNs));
        Assert.True(rootLocal.SequenceEqual("Root"u8));
        Assert.Equal("urn:ns:0", rootNs);
        Assert.False(reader.StructuralError);

        Assert.True(reader.NextTag(out ReadOnlySpan<byte> innerRaw));
        Assert.True(reader.TryResolveElementTag(innerRaw, out ReadOnlySpan<byte> innerLocal, out string? innerNs));
        Assert.True(innerLocal.SequenceEqual("Inner"u8));
        Assert.Equal("urn:default:inner", innerNs);

        Assert.True(reader.NextTag(out ReadOnlySpan<byte> shadowedRaw));
        Assert.True(reader.TryResolveElementTag(shadowedRaw, out ReadOnlySpan<byte> shadowedLocal, out string? shadowedNs));
        Assert.True(shadowedLocal.SequenceEqual("Shadowed"u8));
        Assert.Equal("urn:ns:shadow0", shadowedNs);

        Assert.True(reader.NextTag(out ReadOnlySpan<byte> onlyHereRaw));
        Assert.True(reader.TryResolveElementTag(onlyHereRaw, out ReadOnlySpan<byte> onlyHereLocal, out string? onlyHereNs));
        Assert.True(onlyHereLocal.SequenceEqual("OnlyHere"u8));
        Assert.Equal("urn:ns:inner", onlyHereNs);

        Assert.True(reader.NextTag(out ReadOnlySpan<byte> defChildRaw));
        Assert.True(reader.TryResolveElementTag(defChildRaw, out ReadOnlySpan<byte> defChildLocal, out string? defChildNs));
        Assert.True(defChildLocal.SequenceEqual("DefaultChild"u8));
        Assert.Equal("urn:default:inner", defChildNs);

        Assert.True(reader.NextTag(out ReadOnlySpan<byte> attrHostRaw));
        Assert.True(reader.TryResolveElementTag(attrHostRaw, out ReadOnlySpan<byte> attrHostLocal, out string? attrHostNs));
        Assert.True(attrHostLocal.SequenceEqual("AttrHost"u8));
        Assert.Equal("urn:default:inner", attrHostNs);
        Assert.False(reader.StructuralError);

        // Closing </Inner>
        Assert.False(reader.NextTag(out ReadOnlySpan<byte> closeInner));
        Assert.True(closeInner.SequenceEqual("Inner"u8));

        // Outer p0 restored!
        Assert.True(reader.NextTag(out ReadOnlySpan<byte> restoredRaw));
        Assert.True(reader.TryResolveElementTag(restoredRaw, out ReadOnlySpan<byte> restoredLocal, out string? restoredNs));
        Assert.True(restoredLocal.SequenceEqual("Restored"u8));
        Assert.Equal("urn:ns:0", restoredNs);

        // Last outer prefix still resolves!
        Assert.True(reader.NextTag(out ReadOnlySpan<byte> lastRaw));
        Assert.True(reader.TryResolveElementTag(lastRaw, out ReadOnlySpan<byte> lastLocal, out string? lastNs));
        Assert.True(lastLocal.SequenceEqual("LastPrefix"u8));
        Assert.Equal($"urn:ns:{prefixCount - 1}", lastNs);

        // Default namespace restored!
        Assert.True(reader.NextTag(out ReadOnlySpan<byte> defRestoredRaw));
        Assert.True(reader.TryResolveElementTag(defRestoredRaw, out ReadOnlySpan<byte> defRestoredLocal, out string? defRestoredNs));
        Assert.True(defRestoredLocal.SequenceEqual("DefaultRestored"u8));
        Assert.Equal("urn:default:outer", defRestoredNs);

        // Closing </p0:Root>
        Assert.False(reader.NextTag(out ReadOnlySpan<byte> closeRoot));
        Assert.True(closeRoot.SequenceEqual("p0:Root"u8));
        Assert.True(reader.AtDocumentEnd());
        Assert.False(reader.StructuralError);
    }

    [Fact]
    public void Issue1315_FastXmlReader_LargeNestedPrefixBindings_ResolveQuicklyWithoutLinearScan()
    {
        const int levels = 12;
        const int perLevel = 200; // 2,400 simultaneously active prefixed bindings
        const int lookups = 2_000;

        var sb = new StringBuilder(levels * perLevel * 32 + lookups * 20);
        for (int lvl = 0; lvl < levels; lvl++)
        {
            sb.Append("<L").Append(lvl.ToString(CultureInfo.InvariantCulture))
              .Append(" xmlns=\"urn:def:").Append(lvl.ToString(CultureInfo.InvariantCulture)).Append('"');
            for (int j = 0; j < perLevel; j++)
            {
                int id = lvl * perLevel + j;
                sb.Append(" xmlns:p").Append(id.ToString(CultureInfo.InvariantCulture))
                  .Append("=\"urn:b:").Append(id.ToString(CultureInfo.InvariantCulture)).Append('"');
            }
            sb.Append('>');
        }

        for (int k = 0; k < lookups; k++)
        {
            int target = k % (levels * perLevel);
            sb.Append("<p").Append(target.ToString(CultureInfo.InvariantCulture)).Append(":e/>");
        }

        for (int lvl = levels - 1; lvl >= 0; lvl--)
        {
            sb.Append("</L").Append(lvl.ToString(CultureInfo.InvariantCulture)).Append('>');
        }

        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        var sw = Stopwatch.StartNew();
        var reader = new FastXmlReader(utf8, maxDepth: 64);
        _ = reader.SkipRootOpenTag();
        for (int lvl = 1; lvl < levels; lvl++)
            Assert.True(reader.NextTag(out _));

        for (int k = 0; k < lookups; k++)
        {
            Assert.True(reader.NextTag(out ReadOnlySpan<byte> raw));
            Assert.True(reader.TryResolveElementTag(raw, out ReadOnlySpan<byte> local, out string? uri));
            Assert.True(local.SequenceEqual("e"u8));
            int expected = k % (levels * perLevel);
            Assert.Equal($"urn:b:{expected}", uri);
        }

        for (int lvl = levels - 1; lvl >= 0; lvl--)
            Assert.False(reader.NextTag(out _));

        Assert.True(reader.AtDocumentEnd());
        Assert.False(reader.StructuralError);
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"FastXmlReader 2,400-binding lookup loop took {sw.Elapsed}.");
    }

    [Fact]
    public void Issue1315_FastXmlReader_PoppedInnerPrefix_NoLongerResolves()
    {
        var sb = new StringBuilder("<Root");
        for (int i = 0; i < 20; i++)
            sb.Append(CultureInfo.InvariantCulture, $" xmlns:p{i}=\"urn:p:{i}\"");
        sb.Append("><Child xmlns:temp=\"urn:temp\"><temp:ok/></Child><temp:stale/></Root>");

        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        var reader = new FastXmlReader(utf8, maxDepth: 64);
        _ = reader.SkipRootOpenTag();
        Assert.True(reader.NextTag(out _)); // <Child>
        Assert.True(reader.NextTag(out ReadOnlySpan<byte> okRaw)); // <temp:ok/>
        Assert.True(reader.TryResolveElementTag(okRaw, out _, out string? okUri));
        Assert.Equal("urn:temp", okUri);
        Assert.False(reader.NextTag(out _)); // </Child>

        Assert.True(reader.NextTag(out ReadOnlySpan<byte> staleRaw)); // <temp:stale/>
        Assert.False(reader.TryResolveElementTag(staleRaw, out _, out _));
    }

    // -----------------------------------------------------------------------
    // Issue #1315: Canonical trailing Base64 padding bits in Utf8XmlBase64Decoder
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("AA==", new byte[] { 0x00 })]
    [InlineData("AQ==", new byte[] { 0x01 })]
    [InlineData("Ag==", new byte[] { 0x02 })]
    [InlineData("Aw==", new byte[] { 0x03 })]
    [InlineData("AAA=", new byte[] { 0x00, 0x00 })]
    [InlineData("AAE=", new byte[] { 0x00, 0x01 })]
    [InlineData("AAI=", new byte[] { 0x00, 0x02 })]
    [InlineData("AA8=", new byte[] { 0x00, 0x0F })]
    [InlineData(" A Q = \r\n = ", new byte[] { 0x01 })]
    public void Issue1315_Utf8XmlBase64Decoder_AcceptsCanonicalPaddingBits(string canonicalB64, byte[] expected)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(canonicalB64);
        var writer = new ArrayBufferWriter<byte>();
        using (var decoder = new Utf8XmlBase64Decoder())
        {
            // Feed 1 byte at a time to exercise quartet buffering across boundaries.
            for (int i = 0; i < utf8.Length; i++)
                decoder.Decode(utf8.AsSpan(i, 1), writer);
            decoder.Complete(requireNonEmpty: true);
        }

        Assert.Equal(expected, writer.WrittenSpan.ToArray());
    }

    [Theory]
    [InlineData("AB==")]
    [InlineData("AC==")]
    [InlineData("AP==")]
    [InlineData("AR==")]
    [InlineData("Ah==")]
    [InlineData("Ax==")]
    [InlineData("A/==")]
    [InlineData("AAB=")]
    [InlineData("AAC=")]
    [InlineData("AAD=")]
    [InlineData("AAF=")]
    [InlineData("AA9=")]
    [InlineData("AA+=")]
    [InlineData("AA/=")]
    [InlineData("AAAAAB==")]
    [InlineData("AAAAAAB=")]
    [InlineData(" A B = \n = ")]
    [InlineData(" A A B \t = ")]
    public async Task Issue1315_Utf8XmlBase64Decoder_RejectsNonCanonicalPaddingBits(string nonCanonicalB64)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(nonCanonicalB64);

        // 1. Sync IBufferWriter path (1-byte chunks)
        using (var dec = new Utf8XmlBase64Decoder())
        {
            var writer = new ArrayBufferWriter<byte>();
            Assert.Throws<FormatException>(() =>
            {
                for (int i = 0; i < utf8.Length; i++)
                    dec.Decode(utf8.AsSpan(i, 1), writer);
                dec.Complete();
            });
        }

        // 2. Sync callback path (whole span)
        using (var dec = new Utf8XmlBase64Decoder())
        {
            Assert.Throws<FormatException>(() =>
            {
                dec.Decode(utf8, _ => { });
                dec.Complete();
            });
        }

        // 3. Async path
        using (var dec = new Utf8XmlBase64Decoder())
        {
            await Assert.ThrowsAsync<FormatException>(async () =>
            {
                await dec.DecodeAsync(utf8, _ => ValueTask.CompletedTask);
                dec.Complete();
            });
        }
    }
}
