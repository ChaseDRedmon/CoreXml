using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Media.Broadcast;
using System.Text.Xml.Media.Dash;
using System.Text.Xml.Media.Imf;
using System.Text.Xml.Media.TimedText;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private static void VerifyS4_7MediaBroadcast()
    {
        // 1. System.Text.Xml.Media.TimedText
        TtmlTimecode tc = TtmlTimecode.Parse("00:01:00:02", TtmlTimecodeContext.Ntsc2997Drop);
        Require(tc.ToExactFrameNumber(TtmlTimecodeContext.Ntsc2997Drop) == 1800, "S4.7 TTML dropNTSC frame mismatch");
        byte[] ttmlUtf8 = """
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:ttp="http://www.w3.org/ns/ttml#parameter"
                xmlns:tts="http://www.w3.org/ns/ttml#styling"
                xml:lang="en"
                ttp:timeBase="media">
              <head><styling><style xml:id="s1" tts:color="white"/></styling></head>
              <body><div><p style="s1" begin="0s" end="2s" xml:space="preserve">  AOT  </p></div></body>
            </tt>
            """u8.ToArray();
        TtmlDocument ttml = TtmlDocument.Parse(ttmlUtf8);
        Require(ttml.Cues.Count == 1 && string.Equals(ttml.Cues[0].Text, "  AOT  ", StringComparison.Ordinal)
            && ImscProfileValidator.Validate(ttml, ImscProfile.Imsc11Text).IsValid
            && EbuTtdValidator.Validate(ttml).IsValid,
            "S4.7 TTML/IMSC/EBU-TT-D check failed");

        byte[] tinyPng = [0x89, 0x50, 0x4E, 0x47];
        string smpteXml = $"<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:smpte=\"http://www.smpte-ra.org/schemas/2052-1/2010/smpte-tt\" xmlns:ttp=\"http://www.w3.org/ns/ttml#parameter\" xml:lang=\"en\" ttp:timeBase=\"media\"><head><metadata><smpte:image xml:id=\"i1\" imagetype=\"PNG\" encoding=\"Base64\">{Convert.ToBase64String(tinyPng)}</smpte:image></metadata></head><body><div><p smpte:backgroundImage=\"#i1\" begin=\"0s\" end=\"1s\"/></div></body></tt>";
        SmpteTtDocument smpteDoc = SmpteTtReader.Read(smpteXml);
        Require(smpteDoc.Images.Count == 1 && smpteDoc.Images[0].DecodedBytes.Span.SequenceEqual(tinyPng), "S4.7 SMPTE-TT image check failed");

        // 2. System.Text.Xml.Media.Dash
        DashDuration exactNs = DashDuration.Parse("PT1.000000001S");
        Require(exactNs.TryToExactNanoseconds(out Int128 nanos) && nanos == 1_000_000_001, "S4.7 DashDuration precision mismatch");
        byte[] mpdUtf8 = """
            <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="dynamic" minBufferTime="PT1.5S">
              <Period id="p1"><AdaptationSet id="a1"><SegmentTemplate timescale="100" startNumber="1"><SegmentTimeline><S t="0" d="100" r="1"/></SegmentTimeline></SegmentTemplate></AdaptationSet></Period>
            </MPD>
            """u8.ToArray();
        DashMpd mpd = DashMpdReader.Read(mpdUtf8);
        IReadOnlyList<DashExpandedSegment> segs = SegmentTimelineExpander.Expand(mpd.Periods[0].AdaptationSets[0].SegmentTemplate!);
        Require(segs.Count == 2 && DashMpdWriter.WriteToUtf8Bytes(mpd).Length > 0, "S4.7 DASH MPD round-trip failed");
        var denyPolicy = DashXLinkPolicy.DenyAll;
        Require(!denyPolicy.TryResolve(new System.Text.Xml.Linking.XmlLinkRequest(new Uri("https://example.invalid/p.xml"), "https://example.invalid/p.xml"), out _),
            "S4.7 DashXLinkPolicy must deny by default");

        // 3. System.Text.Xml.Media.Imf
        using (var ms = new MemoryStream(new byte[64 * 1024]))
        {
            ImfDigestResult digest = ImfIntegrityVerifier.ComputeAssetDigest(ms, ImfHashAlgorithm.Sha256);
            Require(digest.BytesHashed == 64 * 1024 && digest.Digest.Length == 32, "S4.7 IMF fixity hash check failed");
        }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using (RSA rsa = RSA.Create(3072))
        {
            var req = new CertificateRequest("CN=stx-imf-aot.example.invalid", rsa, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
            using X509Certificate2 cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
            var imfTrust = new SmpteSt4302TrustPolicy([cert]);
            byte[] pklUtf8 = "<PackingList xmlns=\"http://www.smpte-ra.org/schemas/2067-2/2020/PKL\"><Id>urn:uuid:11111111-1111-1111-1111-111111111111</Id><Issuer>AOT</Issuer><Creator>AOT</Creator><AssetList/></PackingList>"u8.ToArray();
            byte[] signedPkl = XmlEnvelopedSignature.Sign(
                pklUtf8,
                XmlTargetSelector.ForWholeDocument(new XmlExpandedName("PackingList", "http://www.smpte-ra.org/schemas/2067-2/2020/PKL")),
                XmlSigningCredentials.FromCertificate(cert),
                new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1 });
            using ImfVerifiedDocument<ImfPackingList> verified = SmpteSt4302TrustPolicy.VerifySignedPackingList(
                signedPkl,
                imfTrust,
                new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1 });
            Require(verified.Document.HasXmlSignature, "S4.7 IMF signed PKL verification failed");
        }

        // 4. System.Text.Xml.Media.Broadcast
        var ebuDoc = new EbuCoreDocument { Language = "en", CoreMetadata = new EbuCoreMetadata { Titles = [new EbuCoreText("AOT Title", "en")] } };
        Require(string.Equals(EbuCoreCodec.Read(EbuCoreCodec.WriteToUtf8Bytes(ebuDoc)).CoreMetadata.Titles[0].Value, "AOT Title", StringComparison.Ordinal),
            "S4.7 EBUCore AOT round-trip failed");
        var bxfMsg = new BxfMessage { Id = "b1", Schedule = new BxfSchedule { Events = [new BxfScheduledEvent("e1", "Primary", "Show")] } };
        Require(string.Equals(BxfCodec.Read(BxfCodec.WriteToUtf8Bytes(bxfMsg)).Schedule!.Events[0].Title, "Show", StringComparison.Ordinal),
            "S4.7 BXF AOT round-trip failed");
        var scte = new Scte224Media { Id = "m1", MediaPoints = [new Scte224MediaPoint { Id = "mp1", ApplyPolicies = ["p1"] }] };
        Require(string.Equals(Scte224Codec.Read(Scte224Codec.WriteToUtf8Bytes(scte)).MediaPoints[0].Id, "mp1", StringComparison.Ordinal),
            "S4.7 SCTE 224 AOT round-trip failed");

        Console.WriteLine("  OK S4.7 Media & Broadcast (TimedText + Dash + Imf + Broadcast)");
    }
}
