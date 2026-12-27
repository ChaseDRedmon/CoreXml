using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Med3FastXmlAndBase64Tests
{
    [TestCase(1)]
    [TestCase(16)]
    [TestCase(17)]
    [TestCase(64)]
    [TestCase(200)]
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
        reader.TryResolveElementTag(rootRaw, out ReadOnlySpan<byte> rootLocal, out string? rootNs).ShouldBeTrue();
        rootLocal.SequenceEqual("Root"u8).ShouldBeTrue();
        rootNs.ShouldBe("urn:ns:0");
        reader.StructuralError.ShouldBeFalse();

        reader.NextTag(out ReadOnlySpan<byte> innerRaw).ShouldBeTrue();
        reader.TryResolveElementTag(innerRaw, out ReadOnlySpan<byte> innerLocal, out string? innerNs).ShouldBeTrue();
        innerLocal.SequenceEqual("Inner"u8).ShouldBeTrue();
        innerNs.ShouldBe("urn:default:inner");

        reader.NextTag(out ReadOnlySpan<byte> shadowedRaw).ShouldBeTrue();
        reader.TryResolveElementTag(shadowedRaw, out ReadOnlySpan<byte> shadowedLocal, out string? shadowedNs).ShouldBeTrue();
        shadowedLocal.SequenceEqual("Shadowed"u8).ShouldBeTrue();
        shadowedNs.ShouldBe("urn:ns:shadow0");

        reader.NextTag(out ReadOnlySpan<byte> onlyHereRaw).ShouldBeTrue();
        reader.TryResolveElementTag(onlyHereRaw, out ReadOnlySpan<byte> onlyHereLocal, out string? onlyHereNs).ShouldBeTrue();
        onlyHereLocal.SequenceEqual("OnlyHere"u8).ShouldBeTrue();
        onlyHereNs.ShouldBe("urn:ns:inner");

        reader.NextTag(out ReadOnlySpan<byte> defChildRaw).ShouldBeTrue();
        reader.TryResolveElementTag(defChildRaw, out ReadOnlySpan<byte> defChildLocal, out string? defChildNs).ShouldBeTrue();
        defChildLocal.SequenceEqual("DefaultChild"u8).ShouldBeTrue();
        defChildNs.ShouldBe("urn:default:inner");

        reader.NextTag(out ReadOnlySpan<byte> attrHostRaw).ShouldBeTrue();
        reader.TryResolveElementTag(attrHostRaw, out ReadOnlySpan<byte> attrHostLocal, out string? attrHostNs).ShouldBeTrue();
        attrHostLocal.SequenceEqual("AttrHost"u8).ShouldBeTrue();
        attrHostNs.ShouldBe("urn:default:inner");
        reader.StructuralError.ShouldBeFalse();

        // Closing </Inner>
        reader.NextTag(out ReadOnlySpan<byte> closeInner).ShouldBeFalse();
        closeInner.SequenceEqual("Inner"u8).ShouldBeTrue();

        // Outer p0 restored!
        reader.NextTag(out ReadOnlySpan<byte> restoredRaw).ShouldBeTrue();
        reader.TryResolveElementTag(restoredRaw, out ReadOnlySpan<byte> restoredLocal, out string? restoredNs).ShouldBeTrue();
        restoredLocal.SequenceEqual("Restored"u8).ShouldBeTrue();
        restoredNs.ShouldBe("urn:ns:0");

        // Last outer prefix still resolves!
        reader.NextTag(out ReadOnlySpan<byte> lastRaw).ShouldBeTrue();
        reader.TryResolveElementTag(lastRaw, out ReadOnlySpan<byte> lastLocal, out string? lastNs).ShouldBeTrue();
        lastLocal.SequenceEqual("LastPrefix"u8).ShouldBeTrue();
        lastNs.ShouldBe($"urn:ns:{prefixCount - 1}");

        // Default namespace restored!
        reader.NextTag(out ReadOnlySpan<byte> defRestoredRaw).ShouldBeTrue();
        reader.TryResolveElementTag(defRestoredRaw, out ReadOnlySpan<byte> defRestoredLocal, out string? defRestoredNs).ShouldBeTrue();
        defRestoredLocal.SequenceEqual("DefaultRestored"u8).ShouldBeTrue();
        defRestoredNs.ShouldBe("urn:default:outer");

        // Closing </p0:Root>
        reader.NextTag(out ReadOnlySpan<byte> closeRoot).ShouldBeFalse();
        closeRoot.SequenceEqual("p0:Root"u8).ShouldBeTrue();
        reader.AtDocumentEnd().ShouldBeTrue();
        reader.StructuralError.ShouldBeFalse();
    }

    [Test]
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
            reader.NextTag(out _).ShouldBeTrue();

        for (int k = 0; k < lookups; k++)
        {
            reader.NextTag(out ReadOnlySpan<byte> raw).ShouldBeTrue();
            reader.TryResolveElementTag(raw, out ReadOnlySpan<byte> local, out string? uri).ShouldBeTrue();
            local.SequenceEqual("e"u8).ShouldBeTrue();
            int expected = k % (levels * perLevel);
            uri.ShouldBe($"urn:b:{expected}");
        }

        for (int lvl = levels - 1; lvl >= 0; lvl--)
            reader.NextTag(out _).ShouldBeFalse();

        reader.AtDocumentEnd().ShouldBeTrue();
        reader.StructuralError.ShouldBeFalse();
        sw.Stop();
        (sw.Elapsed < TimeSpan.FromSeconds(10)).ShouldBeTrue($"FastXmlReader 2,400-binding lookup loop took {sw.Elapsed}.");
    }

    [Test]
    public void Issue1315_FastXmlReader_PoppedInnerPrefix_NoLongerResolves()
    {
        var sb = new StringBuilder("<Root");
        for (int i = 0; i < 20; i++)
            sb.Append(CultureInfo.InvariantCulture, $" xmlns:p{i}=\"urn:p:{i}\"");
        sb.Append("><Child xmlns:temp=\"urn:temp\"><temp:ok/></Child><temp:stale/></Root>");

        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        var reader = new FastXmlReader(utf8, maxDepth: 64);
        _ = reader.SkipRootOpenTag();
        reader.NextTag(out _).ShouldBeTrue(); // <Child>
        reader.NextTag(out ReadOnlySpan<byte> okRaw).ShouldBeTrue(); // <temp:ok/>
        reader.TryResolveElementTag(okRaw, out _, out string? okUri).ShouldBeTrue();
        okUri.ShouldBe("urn:temp");
        reader.NextTag(out _).ShouldBeFalse(); // </Child>

        reader.NextTag(out ReadOnlySpan<byte> staleRaw).ShouldBeTrue(); // <temp:stale/>
        reader.TryResolveElementTag(staleRaw, out _, out _).ShouldBeFalse();
    }
    [TestCase("AA==",new byte[] { 0x00 })]
    [TestCase("AQ==",new byte[] { 0x01 })]
    [TestCase("Ag==",new byte[] { 0x02 })]
    [TestCase("Aw==",new byte[] { 0x03 })]
    [TestCase("AAA=",new byte[] { 0x00, 0x00 })]
    [TestCase("AAE=",new byte[] { 0x00, 0x01 })]
    [TestCase("AAI=",new byte[] { 0x00, 0x02 })]
    [TestCase("AA8=",new byte[] { 0x00, 0x0F })]
    [TestCase(" A Q = \r\n = ",new byte[] { 0x01 })]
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

        writer.WrittenSpan.ToArray().ShouldBe(expected);
    }
    [TestCase("AB==")]
    [TestCase("AC==")]
    [TestCase("AP==")]
    [TestCase("AR==")]
    [TestCase("Ah==")]
    [TestCase("Ax==")]
    [TestCase("A/==")]
    [TestCase("AAB=")]
    [TestCase("AAC=")]
    [TestCase("AAD=")]
    [TestCase("AAF=")]
    [TestCase("AA9=")]
    [TestCase("AA+=")]
    [TestCase("AA/=")]
    [TestCase("AAAAAB==")]
    [TestCase("AAAAAAB=")]
    [TestCase(" A B = \n = ")]
    [TestCase(" A A B \t = ")]
    public async Task Issue1315_Utf8XmlBase64Decoder_RejectsNonCanonicalPaddingBits(string nonCanonicalB64)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(nonCanonicalB64);

        // 1. Sync IBufferWriter path (1-byte chunks)
        using (var dec = new Utf8XmlBase64Decoder())
        {
            var writer = new ArrayBufferWriter<byte>();
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            {
                for (int i = 0; i < utf8.Length; i++)
                    dec.Decode(utf8.AsSpan(i, 1), writer);
                dec.Complete();
            });
        }

        // 2. Sync callback path (whole span)
        using (var dec = new Utf8XmlBase64Decoder())
        {
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            {
                dec.Decode(utf8, _ => { });
                dec.Complete();
            });
        }

        // 3. Async path
        using (var dec = new Utf8XmlBase64Decoder())
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(async () =>
            {
                await dec.DecodeAsync(utf8, _ => ValueTask.CompletedTask);
                dec.Complete();
            });
        }
    }
}
