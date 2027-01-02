using System.Text;
using CoreXml.Mtom;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class Issue1579MemoryAndScalarTests
{
    private sealed class SingleResourceResolver(string expectedSystemId, byte[] content) : IXmlExternalResourceResolver
    {
        public XmlExternalResource? Resolve(XmlExternalResourceRequest request) =>
            string.Equals(request.SystemId, expectedSystemId, StringComparison.Ordinal)
                ? XmlExternalResource.FromBytes(content, request.SystemId)
                : null;

        public ValueTask<XmlExternalResource?> ResolveAsync(XmlExternalResourceRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Resolve(request));
    }

    private sealed class CustomAliasEncodingProvider : EncodingProvider
    {
        public override Encoding? GetEncoding(int codepage) => null;

        public override Encoding? GetEncoding(string name) =>
            string.Equals(name, "x-corexml-custom-latin1", StringComparison.OrdinalIgnoreCase)
                ? Encoding.Latin1
                : null;
    }

    [Test]
    public void XmlMtomPackageReader_ReadMemory_ParityWithStream_CopiesOwnedDataAndNeverMutatesCallerBuffer()
    {
        const string boundary = "mtom-1579-boundary";
        byte[] binPayload = [0x00, 0x01, 0x02, 0xFE, 0xFF, 0x42, 0x99];
        byte[] b64Payload = Encoding.UTF8.GetBytes("Base64-encoded-MTOM-attachment-payload-1579!");
        byte[] textPayload = Encoding.ASCII.GetBytes("plain-7bit-part");

        using var wire = new MemoryStream();
        wire.Write(Encoding.ASCII.GetBytes("This is a MIME preamble\r\n"));
        wire.Write(Encoding.ASCII.GetBytes(
            $"--{boundary}\r\n" +
            "Content-ID: <root@example.invalid>\r\n" +
            "Content-Transfer-Encoding: 8bit\r\n" +
            "Content-Type: application/xop+xml; charset=utf-8; type=\"application/soap+xml\"\r\n\r\n" +
            "<root><a/><b/><c/></root>\r\n" +
            $"--{boundary}\r\n" +
            "Content-ID: <bin@example.invalid>\r\n" +
            "Content-Transfer-Encoding: binary\r\n" +
            "Content-Type: application/octet-stream\r\n\r\n"));
        wire.Write(binPayload);
        wire.Write(Encoding.ASCII.GetBytes(
            $"\r\n--{boundary}\r\n" +
            "Content-ID: <b64@example.invalid>\r\n" +
            "Content-Transfer-Encoding: base64\r\n" +
            "Content-Type: application/octet-stream\r\n\r\n" +
            Convert.ToBase64String(b64Payload) + "\r\n" +
            $"--{boundary}\r\n" +
            "Content-ID: <txt@example.invalid>\r\n" +
            "Content-Transfer-Encoding: 7bit\r\n" +
            "Content-Type: text/plain\r\n\r\n"));
        wire.Write(textPayload);
        wire.Write(Encoding.ASCII.GetBytes($"\r\n--{boundary}--\r\n"));

        byte[] wireBytes = wire.ToArray();
        byte[] callerCopy = wireBytes.ToArray();
        byte[] callerCopyOriginal = wireBytes.ToArray();
        string ct = $"multipart/related; type=\"application/xop+xml\"; start=\"<root@example.invalid>\"; boundary=\"{boundary}\"; start-info=\"application/soap+xml\"";

        using var streamInput = new MemoryStream(wireBytes, writable: false);
        using XmlMtomPackageReader fromStream = XmlMtomPackageReader.Read(streamInput, ct);
        using XmlMtomPackageReader fromMemory = XmlMtomPackageReader.Read(callerCopy.AsMemory(), ct);

        // Dispose must NOT have zeroed or mutated caller's ReadOnlyMemory<byte> yet, nor during Read.
        callerCopy.ShouldBe(callerCopyOriginal);

        // Poison caller buffer immediately after Read() — package MUST have copied owned storage.
        Array.Fill(callerCopy, (byte)0xCC);

        fromMemory.Boundary.ShouldBe(fromStream.Boundary);
        fromMemory.StartContentId.ShouldBe(fromStream.StartContentId);
        fromMemory.StartInfo.ShouldBe(fromStream.StartInfo);
        fromMemory.RootXmlBytes.Span.SequenceEqual(fromStream.RootXmlBytes.Span).ShouldBeTrue();
        fromMemory.AttachmentContentIds.Count.ShouldBe(3);

        AssertAttachmentMatches(fromMemory, fromStream, "bin@example.invalid", binPayload);
        AssertAttachmentMatches(fromMemory, fromStream, "b64@example.invalid", b64Payload);
        AssertAttachmentMatches(fromMemory, fromStream, "txt@example.invalid", textPayload);

        // Verify disposing reader never mutates a separate non-poisoned buffer either.
        byte[] verifyUntouched = wireBytes.ToArray();
        using (XmlMtomPackageReader reader2 = XmlMtomPackageReader.Read(verifyUntouched.AsMemory(), ct))
        {
            reader2.RootXmlBytes.Length.ShouldBeGreaterThan(0);
        }
        verifyUntouched.ShouldBe(wireBytes);
    }

    [Test]
    public void XmlMtomPackageReader_ReadMemory_SpillToDiskAndErrorParity()
    {
        string stagingDir = Path.Combine(Path.GetTempPath(), "stx-1579-mtom-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        try
        {
            const string boundary = "mtom-1579-spill";
            byte[] largeAttachment = new byte[4096];
            for (int i = 0; i < largeAttachment.Length; i++)
                largeAttachment[i] = (byte)(i & 0xFF);

            using var wire = new MemoryStream();
            wire.Write(Encoding.ASCII.GetBytes(
                $"--{boundary}\r\nContent-ID: <root@t>\r\nContent-Type: application/xop+xml;charset=utf-8\r\n\r\n<root/>\r\n" +
                $"--{boundary}\r\nContent-ID: <big@t>\r\nContent-Transfer-Encoding: binary\r\nContent-Type: application/octet-stream\r\n\r\n"));
            wire.Write(largeAttachment);
            wire.Write(Encoding.ASCII.GetBytes($"\r\n--{boundary}--\r\n"));

            byte[] wireBytes = wire.ToArray();
            string ct = $"multipart/related; type=\"application/xop+xml\"; start=\"<root@t>\"; boundary=\"{boundary}\"";
            var limits = new XmlXopLimits { StagingDirectory = stagingDir, MaxInMemoryPartBytes = 256 };

            using (XmlMtomPackageReader pkg = XmlMtomPackageReader.Read(wireBytes.AsMemory(), ct, limits))
            {
                Directory.GetFiles(stagingDir).ShouldNotBeEmpty();
                pkg.Resolver.TryOpenAttachment("big@t", out Stream? attStream).ShouldBeTrue();
                using (attStream!)
                {
                    using var copy = new MemoryStream();
                    attStream.CopyTo(copy);
                    copy.ToArray().ShouldBe(largeAttachment);
                }
            }

            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // Duplicate Content-ID rejected
            byte[] dupWire = Encoding.ASCII.GetBytes(
                $"--{boundary}\r\nContent-ID: <root@t>\r\nContent-Type: application/xop+xml\r\n\r\n<root/>\r\n" +
                $"--{boundary}\r\nContent-ID: <a@t>\r\n\r\n1\r\n" +
                $"--{boundary}\r\nContent-ID: <a@t>\r\n\r\n2\r\n--{boundary}--\r\n");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlMtomPackageReader.Read(dupWire.AsMemory(), ct));

            // Empty / truncated input rejected
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlMtomPackageReader.Read(ReadOnlyMemory<byte>.Empty, ct));
            byte[] truncated = Encoding.ASCII.GetBytes($"--{boundary}\r\nContent-ID: <root@t>\r\n\r\n<root/>");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlMtomPackageReader.Read(truncated.AsMemory(), ct));
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
        }
    }

    [Test]
    public async Task XmlMultipartReader_MemoryConstructor_SyncAndAsyncAndNeverMutatesCallerBuffer()
    {
        const string boundary = "mp-1579-b";
        byte[] payload = Encoding.ASCII.GetBytes(
            $"--{boundary}\r\nContent-ID: <p1>\r\n\r\nfirst-body\r\n" +
            $"--{boundary}\r\nContent-ID: <p2>\r\n\r\nsecond-body\r\n" +
            $"--{boundary}--\r\n");
        byte[] original = payload.ToArray();

        // Sync with draining first section unread
        using (var reader = new XmlMultipartReader(payload.AsMemory(), boundary))
        {
            XmlMultipartSection? s1 = reader.ReadNextSection();
            s1.ShouldNotBeNull();
            s1!.ContentId.ShouldBe("<p1>");

            XmlMultipartSection? s2 = reader.ReadNextSection();
            s2.ShouldNotBeNull();
            s2!.ContentId.ShouldBe("<p2>");
            using var sr = new StreamReader(s2.Body, Encoding.ASCII);
            sr.ReadToEnd().ShouldBe("second-body");

            reader.ReadNextSection().ShouldBeNull();
        }
        payload.ShouldBe(original);

        // Async path
        await using (var reader = new XmlMultipartReader(payload.AsMemory(), boundary))
        {
            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            s1.ShouldNotBeNull();
            byte[] buf = new byte[64];
            int n = await s1!.Body.ReadAsync(buf);
            Encoding.ASCII.GetString(buf, 0, n).ShouldBe("first-body");

            XmlMultipartSection? s2 = await reader.ReadNextSectionAsync();
            s2.ShouldNotBeNull();
            (await reader.ReadNextSectionAsync()).ShouldBeNull();
        }
        payload.ShouldBe(original);

        Should.Throw<ArgumentException>(() => new XmlMultipartReader(payload.AsMemory(), ""));
    }

    [Test]
    public async Task XmlSerializerOptions_CreateReader_ReadOnlyMemory_EncodingsXml11DtdAndShortInputs()
    {
        // 1. UTF-8 (with & without BOM), UTF-16LE/BE (with & without BOM)
        const string sampleXml = "<root attr=\"v\">héllo 🏥</root>";
        byte[][] encodings =
        [
            Encoding.UTF8.GetBytes(sampleXml),
            [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sampleXml)],
            [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(sampleXml)],
            [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(sampleXml)],
            Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16le\"?>" + sampleXml),
            Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16be\"?>" + sampleXml),
        ];

        var defaultOpts = new XmlSerializerOptions();
        foreach (byte[] bytes in encodings)
        {
            byte[] original = bytes.ToArray();
            using CoreXmlReader memReader = defaultOpts.CreateReader(bytes.AsMemory());
            ReadElementText(memReader).ShouldBe(("root", "v", "héllo 🏥"));
            bytes.ShouldBe(original);

            // Async ReadAsync parity
            using CoreXmlReader asyncReader = defaultOpts.CreateReader(bytes.AsMemory());
            bool foundElem = false;
            while (await asyncReader.ReadAsync())
            {
                if (asyncReader.NodeType == CoreXmlNodeType.Element && string.Equals(asyncReader.LocalName, "root", StringComparison.Ordinal))
                    foundElem = true;
            }
            foundElem.ShouldBeTrue();
        }

        // 2. UTF-32LE/BE with AllowAdditionalEncodings
        var utf32Opts = new XmlSerializerOptions { AllowAdditionalEncodings = true };
        byte[] utf32Le = [.. Encoding.UTF32.GetPreamble(), .. Encoding.UTF32.GetBytes("<?xml version=\"1.0\" encoding=\"utf-32\"?>" + sampleXml)];
        using (CoreXmlReader r32 = utf32Opts.CreateReader(utf32Le.AsMemory()))
            ReadElementText(r32).ShouldBe(("root", "v", "héllo 🏥"));

        // 3. ISO-8859-1 / Windows-1252 with AllowLatin1AndWindows1252
        var latinOpts = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
        byte[] latinBytes = Encoding.Latin1.GetBytes("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><root attr=\"v\">Café</root>");
        using (CoreXmlReader rLat = latinOpts.CreateReader(latinBytes.AsMemory()))
            ReadElementText(rLat).ShouldBe(("root", "v", "Café"));

        // 4. Custom EncodingProvider
        var customEncOpts = new XmlSerializerOptions
        {
            AllowAdditionalEncodings = true,
            EncodingProvider = new CustomAliasEncodingProvider(),
        };
        byte[] customBytes = Encoding.Latin1.GetBytes("<?xml version=\"1.0\" encoding=\"x-corexml-custom-latin1\"?><root attr=\"v\">Über</root>");
        using (CoreXmlReader rCustom = customEncOpts.CreateReader(customBytes.AsMemory()))
            ReadElementText(rCustom).ShouldBe(("root", "v", "Über"));

        // 5. XML 1.1
        var xml11Opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        byte[] xml11Bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><root attr=\"v\">ok</root>");
        using (CoreXmlReader r11 = xml11Opts.CreateReader(xml11Bytes.AsMemory()))
            ReadElementText(r11).ShouldBe(("root", "v", "ok"));

        // 6. AllowDtd = true: internal subset, defaulted attributes, entity expansion, ExternalDtdResolver, DtdMetadata, ValidateInternalDtd, CreateEventReader
        byte[] dtdXml = Encoding.UTF8.GetBytes(
            "<!DOCTYPE doc SYSTEM \"urn:test:doc.dtd\" [\n" +
            "  <!ENTITY greeting \"hi\">\n" +
            "  <!ATTLIST doc mode CDATA \"auto\">\n" +
            "]><doc>&greeting;</doc>");
        var dtdOpts = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = new SingleResourceResolver(
                "urn:test:doc.dtd",
                "<!NOTATION png SYSTEM \"image/png\"><!ENTITY logo SYSTEM \"logo.png\" NDATA png>"u8.ToArray()),
        };

        using (CoreXmlReader rDtd = dtdOpts.CreateReader(dtdXml.AsMemory()))
        {
            while (rDtd.Read() && rDtd.NodeType != CoreXmlNodeType.Element) { }
            rDtd.LocalName.ShouldBe("doc");
            rDtd.MoveToAttribute("mode").ShouldBeTrue();
            rDtd.Value.ShouldBe("auto");
            rDtd.IsDefault.ShouldBeTrue();
            rDtd.MoveToElement().ShouldBeTrue();
            rDtd.Read().ShouldBeTrue();
            rDtd.Value.ShouldBe("hi");
            rDtd.DtdMetadata.ShouldNotBeNull();
            rDtd.DtdMetadata!.UnparsedEntities.ContainsKey("logo").ShouldBeTrue();
        }

        // ValidateInternalDtd parity between Stream and ReadOnlyMemory<byte>
        byte[] validInternalDtd = "<!DOCTYPE r [<!ELEMENT r EMPTY>]><r/>"u8.ToArray();
        var internalDtdOpts = new XmlSerializerOptions { AllowDtd = true };
        using var dtdMs = new MemoryStream(validInternalDtd, writable: false);
        XmlDtdValidationResult streamValid = internalDtdOpts.ValidateInternalDtd(dtdMs);
        XmlDtdValidationResult memValid = internalDtdOpts.ValidateInternalDtd(validInternalDtd.AsMemory());
        memValid.Validity.ShouldBe(streamValid.Validity);
        memValid.Validity.ShouldBe(XmlDtdValidity.Valid);

        // CreateEventReader(ReadOnlyMemory<byte>)
        using (CoreXmlReader evReader = internalDtdOpts.CreateEventReader(validInternalDtd.AsMemory()))
        {
            bool sawElem = false;
            while (evReader.Read())
            {
                if (evReader.NodeType == CoreXmlNodeType.Element && string.Equals(evReader.LocalName, "r", StringComparison.Ordinal))
                    sawElem = true;
            }
            sawElem.ShouldBeTrue();
        }

        // 7. Empty, 1-3 byte inputs, truncated UTF-8/UTF-16, and PrimeDecodedInput eager failure (UTF-32 signature under strict UTF-8/UTF-16)
        byte[][] shortAndInvalid =
        [
            [],
            [0x3C],
            [0x3C, 0x61],
            [0x3C, 0x61, 0x3E],
            [0x3C, 0x61, 0x3E, 0xC3], // truncated 2-byte UTF-8
            [0xFF, 0xFE, 0x3C],       // truncated UTF-16LE
        ];
        foreach (byte[] bad in shortAndInvalid)
        {
            byte[] snap = bad.ToArray();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            {
                using CoreXmlReader r = defaultOpts.CreateReader(bad.AsMemory());
                while (r.Read()) { }
            });
            // Never mutates caller memory even on fault.
            bad.ShouldBe(snap);
        }

        // PrimeDecodedInput eager failure on disallowed UTF-32 BOM under default strict UTF-8/UTF-16 profile
        byte[] utf32BomOnly = [0x00, 0x00, 0xFE, 0xFF, 0x00, 0x00, 0x00, 0x3C];
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => defaultOpts.CreateReader(utf32BomOnly.AsMemory()));
    }

    [Test]
    public void XmlScalar_TryParseInt32AndUInt32_CharAndUtf8Spans()
    {
        // Int32 valid
        XmlScalar.TryParseInt32("0", out int i).ShouldBeTrue(); i.ShouldBe(0);
        XmlScalar.TryParseInt32("+42", out i).ShouldBeTrue(); i.ShouldBe(42);
        XmlScalar.TryParseInt32("-2147483648", out i).ShouldBeTrue(); i.ShouldBe(int.MinValue);
        XmlScalar.TryParseInt32("2147483647", out i).ShouldBeTrue(); i.ShouldBe(int.MaxValue);

        XmlScalar.TryParseInt32("0"u8, out i).ShouldBeTrue(); i.ShouldBe(0);
        XmlScalar.TryParseInt32("+42"u8, out i).ShouldBeTrue(); i.ShouldBe(42);
        XmlScalar.TryParseInt32("-2147483648"u8, out i).ShouldBeTrue(); i.ShouldBe(int.MinValue);
        XmlScalar.TryParseInt32("2147483647"u8, out i).ShouldBeTrue(); i.ShouldBe(int.MaxValue);

        // Int32 invalid
        string[] invalidInt32 = ["", " ", " 1", "1 ", "+", "-", "2147483648", "-2147483649", "1.0", "1a", "1\0"];
        foreach (string s in invalidInt32)
        {
            XmlScalar.TryParseInt32(s.AsSpan(), out _).ShouldBeFalse();
            XmlScalar.TryParseInt32(Encoding.UTF8.GetBytes(s), out _).ShouldBeFalse();
        }

        // UInt32 valid
        XmlScalar.TryParseUInt32("0", out uint u).ShouldBeTrue(); u.ShouldBe(0u);
        XmlScalar.TryParseUInt32("+0", out u).ShouldBeTrue(); u.ShouldBe(0u);
        XmlScalar.TryParseUInt32("+99", out u).ShouldBeTrue(); u.ShouldBe(99u);
        XmlScalar.TryParseUInt32("4294967295", out u).ShouldBeTrue(); u.ShouldBe(uint.MaxValue);

        XmlScalar.TryParseUInt32("0"u8, out u).ShouldBeTrue(); u.ShouldBe(0u);
        XmlScalar.TryParseUInt32("+0"u8, out u).ShouldBeTrue(); u.ShouldBe(0u);
        XmlScalar.TryParseUInt32("+99"u8, out u).ShouldBeTrue(); u.ShouldBe(99u);
        XmlScalar.TryParseUInt32("4294967295"u8, out u).ShouldBeTrue(); u.ShouldBe(uint.MaxValue);

        // UInt32 invalid
        string[] invalidUInt32 = ["", " ", " 1", "1 ", "+", "+ 1", "+-1", "-0", "-1", "4294967296", "1.0", "1a", "1\0"];
        foreach (string s in invalidUInt32)
        {
            XmlScalar.TryParseUInt32(s.AsSpan(), out _).ShouldBeFalse();
            XmlScalar.TryParseUInt32(Encoding.UTF8.GetBytes(s), out _).ShouldBeFalse();
        }
    }

    [Test]
    public void XmlSerializerOptions_IsValidRootType_MatchesAllGuards()
    {
        XmlSerializerOptions.IsValidRootType(null).ShouldBeFalse();
        XmlSerializerOptions.IsValidRootType(typeof(void)).ShouldBeFalse();
        XmlSerializerOptions.IsValidRootType(typeof(int).MakeByRefType()).ShouldBeFalse();
        XmlSerializerOptions.IsValidRootType(typeof(int).MakePointerType()).ShouldBeFalse();
        XmlSerializerOptions.IsValidRootType(typeof(ReadOnlySpan<byte>)).ShouldBeFalse();
        XmlSerializerOptions.IsValidRootType(typeof(List<>)).ShouldBeFalse();

        XmlSerializerOptions.IsValidRootType(typeof(int)).ShouldBeTrue();
        XmlSerializerOptions.IsValidRootType(typeof(string)).ShouldBeTrue();
        XmlSerializerOptions.IsValidRootType(typeof(List<int>)).ShouldBeTrue();
    }

    private static (string LocalName, string? Attr, string Text) ReadElementText(CoreXmlReader reader)
    {
        string localName = "";
        string? attr = null;
        string text = "";
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                localName = reader.LocalName;
                attr = reader.GetAttribute("attr");
            }
            else if (reader.NodeType == CoreXmlNodeType.Text)
            {
                text += reader.Value;
            }
        }
        return (localName, attr, text);
    }

    private static void AssertAttachmentMatches(XmlMtomPackageReader memPkg, XmlMtomPackageReader streamPkg, string cid, byte[] expected)
    {
        memPkg.Resolver.TryReadAttachmentBytes(cid, out ReadOnlyMemory<byte> memBytes).ShouldBeTrue();
        streamPkg.Resolver.TryReadAttachmentBytes(cid, out ReadOnlyMemory<byte> streamBytes).ShouldBeTrue();
        memBytes.Span.SequenceEqual(expected).ShouldBeTrue();
        memBytes.Span.SequenceEqual(streamBytes.Span).ShouldBeTrue();
    }
}
