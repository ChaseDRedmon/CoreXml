using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using SX = CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Issue #404: the generated read path decoded value regions with lenient Encoding.UTF8.GetString, whose
// replacement fallback silently accepted malformed UTF-8 (\uFFFD-substituted values) where the reflection
// reader throws "Invalid or truncated XML byte sequence.". These facts pin fail-closed strict decoding for
// every probed shape (oracle rows V1-V4, X1-X2, N1-N3, R2-R4 from /var/tmp/stx-covwrite-probe02 runs 13-17)
// plus the acceptance boundary: valid multi-byte content still decodes exactly as reflection does.

public class U8TextAttr
{
    [SX.XmlText] public string T { get; set; } = "";
    [SX.XmlAttribute("A")] public string A { get; set; } = "d";
}

public class U8TextOuter { public U8TextAttr? TA { get; set; } }

[SX.XmlSerializable(typeof(U8TextAttr)), SX.XmlSerializable(typeof(U8TextOuter))]
public partial class U8Context : XmlSerializerContext;

public class FastPathInvalidUtf8Tests
{
    private static U8Context Ctx() => new(new XmlSerializerOptions());

    private static byte[] Bytes(string prefix, byte[] middle, string suffix) =>
        Encoding.UTF8.GetBytes(prefix).Concat(middle).Concat(Encoding.UTF8.GetBytes(suffix)).ToArray();

    private const string InvalidMsg = "Invalid or truncated XML byte sequence";

    // Reflection throws for every one of these; the fast path must decline so the public consumer's
    // fallback surfaces the identical exception (XmlSerializer.cs Deserialize-with-context route).
    [Test]
    public void InvalidContinuationByteInText_Declines()
    {
        var wire = Bytes("<U8TextOuter><TA A=\"ok\">", new byte[] { 0xC3, 0x28 }, "</TA></U8TextOuter>"); // V1
        Ctx().TryDeserialize(typeof(U8TextOuter), wire, out _).ShouldBeFalse();
        var ex = TestRecord.Exception(() => S.Deserialize(wire, typeof(U8TextOuter), new XmlSerializerOptions()));
        ex.ShouldNotBeNull();
        ex!.Message.ShouldContain(InvalidMsg,Shouldly.Case.Sensitive);
    }

    [Test]
    public void SurrogateEncodedSequenceInText_Declines()
    {
        var wire = Bytes("<U8TextOuter><TA A=\"ok\">", new byte[] { 0xED, 0xA0, 0x80 }, "</TA></U8TextOuter>"); // V2 (CESU-8 surrogate)
        Ctx().TryDeserialize(typeof(U8TextOuter), wire, out _).ShouldBeFalse();
    }

    [Test]
    public void TruncatedSequenceAtTagBoundary_Declines()
    {
        var wire = Bytes("<U8TextOuter><TA A=\"ok\">", new byte[] { 0xC3 }, "</TA></U8TextOuter>"); // V3
        Ctx().TryDeserialize(typeof(U8TextOuter), wire, out _).ShouldBeFalse();
    }

    [Test]
    public void InvalidBytesInAttributeValue_Declines()
    {
        var wire = Bytes("<U8TextOuter><TA A=\"", new byte[] { 0xC3, 0x28 }, "\">hello</TA></U8TextOuter>"); // V4
        Ctx().TryDeserialize(typeof(U8TextOuter), wire, out _).ShouldBeFalse();
        var ex = TestRecord.Exception(() => S.Deserialize(wire, typeof(U8TextOuter), new XmlSerializerOptions()));
        ex.ShouldNotBeNull();
        ex!.Message.ShouldContain(InvalidMsg,Shouldly.Case.Sensitive);
    }

    [Test]
    public void EntityTextWithInvalidBytes_Declines()
    {
        var wire = Bytes("<U8TextOuter><TA A=\"x\">&amp;", new byte[] { 0xC3, 0x28 }, "</TA></U8TextOuter>"); // X1 (Unescape segment path)
        Ctx().TryDeserialize(typeof(U8TextOuter), wire, out _).ShouldBeFalse();
    }

    [Test]
    public void CdataWithInvalidBytes_Declines()
    {
        var wire = Bytes("<U8TextOuter><TA><![CDATA[", new byte[] { 0xC3, 0x28 }, "]]></TA></U8TextOuter>"); // X2
        Ctx().TryDeserialize(typeof(U8TextOuter), wire, out _).ShouldBeFalse();
    }

    [Test]
    public void MalformedNamespaceDeclarationsAndNames_Decline()
    {
        // N1: bad bytes in a prefixed namespace URI - the fast path used to decode replacement characters and accept.
        var n1 = Bytes("<U8TextOuter xmlns:p=\"", new byte[] { 0xC3, 0x28 }, "urn:x\"><TA A=\"x\"></TA></U8TextOuter>");
        Ctx().TryDeserialize(typeof(U8TextOuter), n1, out _).ShouldBeFalse();

        // N2/N3: default-namespace garbage and invalid bytes in the root name already declined; pinned so a
        // future strictness change cannot silently flip them into acceptance.
        var n2 = Bytes("<U8TextOuter xmlns=\"", new byte[] { 0xC3, 0x28 }, "urn:x\"><TA A=\"x\"></TA></U8TextOuter>");
        Ctx().TryDeserialize(typeof(U8TextOuter), n2, out _).ShouldBeFalse();

        var n3 = Encoding.UTF8.GetBytes("<U8Te").Concat(new byte[] { 0xD6 }).Concat(Encoding.UTF8.GetBytes("xtOuter><TA A=\"x\"></TA></U8TextOuter>")).ToArray();
        Ctx().TryDeserialize(typeof(U8TextOuter), n3, out _).ShouldBeFalse();
    }

    [Test]
    public void MalformedAttributeNames_Decline()
    {
        // Oracle R2/R3 (probe run 17): invalid UTF-8 bytes in a plain attribute name replaced-decoded and the token
        // was ignored - acceptance where reflection throws "Invalid or truncated XML byte sequence."
        var r2 = Bytes("<U8TextOuter><TA A=\"x\" ", new byte[] { 0xC3, 0x28 }, "z=\"1\"></TA></U8TextOuter>");
        Ctx().TryDeserialize(typeof(U8TextOuter), r2, out _).ShouldBeFalse();
        var ex = TestRecord.Exception(() => S.Deserialize(r2, typeof(U8TextOuter), new XmlSerializerOptions()));
        ex.ShouldNotBeNull();
        ex!.Message.ShouldContain(InvalidMsg,Shouldly.Case.Sensitive);

        var r3 = Bytes("<U8TextOuter><TA A=\"x\" ", new byte[] { 0xFF }, "z=\"1\"></TA></U8TextOuter>");
        Ctx().TryDeserialize(typeof(U8TextOuter), r3, out _).ShouldBeFalse();
    }

    [Test]
    public void GarbageDeclarationPrefixAndEntityBody_Decline()
    {
        // Oracle R4 + review P3: malformed bytes in a declaration prefix (PushXsiPrefixes strict path) and in an
        // entity-reference body (Unescape char-reference branch), each followed by valid content to pin continuation.
        var r4 = Bytes("<U8TextOuter xmlns:", new byte[] { 0xC3, 0x28 }, "=\"urn:x\"><TA A=\"x\"></TA></U8TextOuter>");
        Ctx().TryDeserialize(typeof(U8TextOuter), r4, out _).ShouldBeFalse();

        var body = Bytes("<U8TextOuter><TA>A&#", new byte[] { 0xC3, 0x28 }, ";B&#65;C</TA></U8TextOuter>");
        Ctx().TryDeserialize(typeof(U8TextOuter), body, out _).ShouldBeFalse();

        var truncated = Bytes("<U8TextOuter><TA>A", new byte[] { 0xC3 }, " B</TA></U8TextOuter>");
        Ctx().TryDeserialize(typeof(U8TextOuter), truncated, out _).ShouldBeFalse();
    }

    [Test]
    public void EndToEnd_PublicContextRoute_ThrowsReflectionError()
    {
        // The fast path declines; the context-backed public consumer falls back to reflection, whose
        // exception reaches the caller unchanged.
        var wire = Bytes("<U8TextOuter><TA A=\"ok\">", new byte[] { 0xC3, 0x28 }, "</TA></U8TextOuter>");
        var ex = TestRecord.Exception(() => S.Deserialize(wire, typeof(U8TextOuter), Ctx()));
        ex.ShouldNotBeNull();
        ex!.Message.ShouldContain(InvalidMsg,Shouldly.Case.Sensitive);
    }

    [Test]
    public void ValidMultiByteContent_StaysExact()
    {
        // N4: strict decoding must not regress valid non-ASCII content - text and attribute values decode
        // byte-exact, identical to reflection.
        var wire = Encoding.UTF8.GetBytes("<U8TextOuter><TA A=\"ok\">caf\u00E9 \uD83D\uDE00</TA></U8TextOuter>");
        Ctx().TryDeserialize(typeof(U8TextOuter), wire, out var value).ShouldBeTrue();
        var doc = value.ShouldBeOfType<U8TextOuter>();
        doc.TA.ShouldNotBeNull();
        doc.TA!.T.ShouldBe("caf\u00E9 \uD83D\uDE00");
        doc.TA.A.ShouldBe("ok");

        var attrWire = Encoding.UTF8.GetBytes("<U8TextOuter><TA A=\"caf\u00E9\">x</TA></U8TextOuter>");
        Ctx().TryDeserialize(typeof(U8TextOuter), attrWire, out var attrValue).ShouldBeTrue();
        var attrDoc = attrValue.ShouldBeOfType<U8TextOuter>();
        attrDoc.TA!.A.ShouldBe("caf\u00E9");

        // Reflection parity on the same bytes.
        var refl = S.Deserialize(wire, typeof(U8TextOuter), new XmlSerializerOptions()).ShouldBeOfType<U8TextOuter>();
        doc.TA.T.ShouldBe(refl.TA!.T);

        // Attribute-side emoji with reflection parity (review note).
        var emojiAttrWire = Encoding.UTF8.GetBytes("<U8TextOuter><TA A=\"\uD83D\uDE00\">x</TA></U8TextOuter>");
        Ctx().TryDeserialize(typeof(U8TextOuter), emojiAttrWire, out var emojiValue).ShouldBeTrue();
        var emojiDoc = emojiValue.ShouldBeOfType<U8TextOuter>();
        emojiDoc.TA!.A.ShouldBe("\uD83D\uDE00");
        var emojiRefl = S.Deserialize(emojiAttrWire, typeof(U8TextOuter), new XmlSerializerOptions()).ShouldBeOfType<U8TextOuter>();
        emojiDoc.TA.A.ShouldBe(emojiRefl.TA!.A);
    }
}