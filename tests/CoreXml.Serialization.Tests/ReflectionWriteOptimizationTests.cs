using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ReflectionWriteOptimizationTests
{
    public sealed class AllScalarsModel
    {
        public bool BoolTrue { get; set; } = true;
        public bool BoolFalse { get; set; }
        public byte ByteVal { get; set; } = 255;
        public sbyte SByteVal { get; set; } = -128;
        public short ShortVal { get; set; } = -32768;
        public ushort UShortVal { get; set; } = 65535;
        public int IntVal { get; set; } = int.MinValue;
        public uint UIntVal { get; set; } = uint.MaxValue;
        public long LongVal { get; set; } = long.MinValue;
        public ulong ULongVal { get; set; } = ulong.MaxValue;
        public Int128 Int128Val { get; set; } = Int128.MinValue;
        public UInt128 UInt128Val { get; set; } = UInt128.MaxValue;
        public float FloatVal { get; set; } = -0f;
        public float FloatInf { get; set; } = float.PositiveInfinity;
        public float FloatNegInf { get; set; } = float.NegativeInfinity;
        public float FloatNaN { get; set; } = float.NaN;
        public double DoubleVal { get; set; } = -0d;
        public double DoubleInf { get; set; } = double.PositiveInfinity;
        public double DoubleNegInf { get; set; } = double.NegativeInfinity;
        public double DoubleNaN { get; set; } = double.NaN;
        public decimal DecimalVal { get; set; } = -79228162514264337593543950335m;
        public Half HalfVal { get; set; } = (Half)1.5f;
        public Half HalfNegZero { get; set; } = (Half)(-0f);
        public Half HalfInf { get; set; } = Half.PositiveInfinity;
        public Half HalfNegInf { get; set; } = Half.NegativeInfinity;
        public Half HalfNaN { get; set; } = Half.NaN;
        public char CharVal { get; set; } = 'Ω';
        public DateTime UtcDt { get; set; } = new(2025, 1, 15, 10, 30, 45, 123, DateTimeKind.Utc);
        public DateTime LocalDt { get; set; } = new(2025, 1, 15, 10, 30, 0, DateTimeKind.Local);
        public DateTime UnspecDt { get; set; } = new(2025, 1, 15, 10, 30, 0, DateTimeKind.Unspecified);
        public DateTimeOffset DtoVal { get; set; } = new(2025, 1, 15, 10, 30, 0, TimeSpan.FromHours(-5));
        public DateTimeOffset DtoUtc { get; set; } = new(2025, 1, 15, 10, 30, 0, TimeSpan.Zero);
        public DateTimeOffset DtoPos { get; set; } = new(2025, 1, 15, 10, 30, 0, TimeSpan.FromMinutes(330));
        public TimeSpan TsPos { get; set; } = new(2, 3, 4, 5, 670);
        public TimeSpan TsDaysOnly { get; set; } = TimeSpan.FromDays(3);
        public TimeSpan TsNegFracOnly { get; set; } = TimeSpan.FromTicks(-1);
        public TimeSpan TsNeg { get; set; } = TimeSpan.MinValue;
        public TimeSpan TsZero { get; set; } = TimeSpan.Zero;
        public Guid GuidVal { get; set; } = Guid.Parse("12345678-9abc-def0-1234-56789abcdef0");
        public DateOnly DateOnlyVal { get; set; } = new(2025, 12, 31);
        public TimeOnly TimeOnlyVal { get; set; } = new(23, 59, 58, 123);
        public string EmptyStr { get; set; } = "";
        public string PlainStr { get; set; } = "hello world";
        public string EscapedStr { get; set; } = "Ω😀 & <xml>\r\n";
    }

    [Test]
    public void All_scalar_types_match_custom_writer_fallback_and_roundtrip()
    {
        var model = new AllScalarsModel();
        string utf16Xml = S.Serialize(model);
        byte[] utf8Bytes = S.SerializeToUtf8Bytes(model);
        using var stream = new MemoryStream();
        S.Serialize(stream, model);

        Encoding.UTF8.GetString(utf8Bytes).ShouldBe(utf16Xml);
        stream.ToArray().ShouldBe(utf8Bytes);

        // Compare against a custom CoreXmlWriter subclass (forces Scalar.Format string path)
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        var sw = new StringWriter();
        using (var inner = options.CreateCandidateWriter(sw))
        using (var wrapper = new ForwardingWriter(inner))
            S.Serialize(wrapper, model, options);
        sw.ToString().ShouldBe(utf16Xml);

        var copy = S.Deserialize<AllScalarsModel>(utf8Bytes)!;
        copy.BoolTrue.ShouldBe(model.BoolTrue);
        copy.BoolFalse.ShouldBe(model.BoolFalse);
        copy.IntVal.ShouldBe(model.IntVal);
        copy.LongVal.ShouldBe(model.LongVal);
        copy.Int128Val.ShouldBe(model.Int128Val);
        copy.UInt128Val.ShouldBe(model.UInt128Val);
        (float.IsNegative(copy.FloatVal) && copy.FloatVal == 0f).ShouldBeTrue();
        float.IsPositiveInfinity(copy.FloatInf).ShouldBeTrue();
        float.IsNegativeInfinity(copy.FloatNegInf).ShouldBeTrue();
        float.IsNaN(copy.FloatNaN).ShouldBeTrue();
        (double.IsNegative(copy.DoubleVal) && copy.DoubleVal == 0d).ShouldBeTrue();
        double.IsPositiveInfinity(copy.DoubleInf).ShouldBeTrue();
        double.IsNegativeInfinity(copy.DoubleNegInf).ShouldBeTrue();
        double.IsNaN(copy.DoubleNaN).ShouldBeTrue();
        copy.DecimalVal.ShouldBe(model.DecimalVal);
        copy.HalfVal.ShouldBe(model.HalfVal);
        (Half.IsNegative(copy.HalfNegZero) && copy.HalfNegZero == (Half)0f).ShouldBeTrue();
        Half.IsPositiveInfinity(copy.HalfInf).ShouldBeTrue();
        Half.IsNegativeInfinity(copy.HalfNegInf).ShouldBeTrue();
        Half.IsNaN(copy.HalfNaN).ShouldBeTrue();
        copy.CharVal.ShouldBe(model.CharVal);
        copy.UtcDt.ShouldBe(model.UtcDt);
        copy.LocalDt.ShouldBe(model.LocalDt);
        copy.UnspecDt.ShouldBe(model.UnspecDt);
        copy.DtoVal.ShouldBe(model.DtoVal);
        copy.DtoUtc.ShouldBe(model.DtoUtc);
        copy.DtoPos.ShouldBe(model.DtoPos);
        copy.TsPos.ShouldBe(model.TsPos);
        copy.TsDaysOnly.ShouldBe(model.TsDaysOnly);
        copy.TsNegFracOnly.ShouldBe(model.TsNegFracOnly);
        copy.TsNeg.ShouldBe(model.TsNeg);
        copy.TsZero.ShouldBe(model.TsZero);
        copy.GuidVal.ShouldBe(model.GuidVal);
        copy.DateOnlyVal.ShouldBe(model.DateOnlyVal);
        copy.TimeOnlyVal.ShouldBe(model.TimeOnlyVal);
        copy.EmptyStr.ShouldBe(model.EmptyStr);
        copy.PlainStr.ShouldBe(model.PlainStr);
        copy.EscapedStr.ShouldBe(model.EscapedStr);
    }

    [Test]
    public void Lazy_namespace_and_context_materialization_preserves_prefix_numbering_and_scope_restore()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        using var ms = new MemoryStream();
        using (var w = options.CreateCandidateWriter(ms))
        {
            w.XmlLang.ShouldBe(string.Empty);
            w.XmlSpace.ShouldBe(CoreXmlSpace.None);
            w.LookupPrefix("").ShouldBe(string.Empty);
            w.LookupPrefix("http://www.w3.org/XML/1998/namespace").ShouldBe("xml");
            w.LookupPrefix("urn:late").ShouldBeNull();

            // Two namespace-free levels before activating namespaces and xml:space/xml:lang
            w.WriteStartElement("root");
            w.WriteStartElement("mid");
            w.WriteStartElement("child");
            w.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
            w.WriteAttributeString("xml", "lang", "http://www.w3.org/XML/1998/namespace", "en-US");
            w.WriteAttributeString("a", "urn:late", "v");
            w.XmlSpace.ShouldBe(CoreXmlSpace.Preserve);
            w.XmlLang.ShouldBe("en-US");
            w.LookupPrefix("urn:late").ShouldBe("p3"); // 3 depth levels of ("","") -> p3
            w.WriteString("hello");
            w.WriteEndElement();

            // Restored after popping child
            w.XmlSpace.ShouldBe(CoreXmlSpace.None);
            w.XmlLang.ShouldBe(string.Empty);
            w.LookupPrefix("urn:late").ShouldBeNull();
            w.WriteEndElement();
            w.WriteEndElement();
        }
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe("<root><mid><child xml:space=\"preserve\" xml:lang=\"en-US\" p3:a=\"v\" xmlns:p3=\"urn:late\">hello</child></mid></root>");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Dictionary_fast_paths_preserve_indented_policy_null_and_depth_contracts(bool indented)
    {
        var opts = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n", DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var intDict = new Dictionary<string, int>(StringComparer.Ordinal) { ["FirstKey"] = -42, ["SecondKey"] = 99 };
        var strDict = new Dictionary<string, string?>(StringComparer.Ordinal) { ["FirstKey"] = "a&b", ["SecondKey"] = "", ["ThirdKey"] = null };

        string intXml = S.Serialize(intDict, opts);
        string strXml = S.Serialize(strDict, opts);
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(intDict, opts)).ShouldBe(intXml);
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(strDict, opts)).ShouldBe(strXml);

        var rtInt = S.Deserialize<Dictionary<string, int>>(intXml)!;
        rtInt["firstKey"].ShouldBe(-42);
        rtInt["secondKey"].ShouldBe(99);

        var rtStr = S.Deserialize<Dictionary<string, string?>>(strXml)!;
        rtStr["firstKey"].ShouldBe("a&b");
        rtStr["secondKey"].ShouldBe("");
        rtStr["thirdKey"].ShouldBeNull();

        var shallow = new XmlSerializerOptions { MaxDepth = 2 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(intDict, shallow));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(strDict, shallow));
    }

    [Test]
    public void BorrowedSink_handles_large_payloads_across_4KB_threshold_for_stream_and_string()
    {
        var payload = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (int i = 0; i < 200; i++)
            payload[$"key-{i:D4}"] = $"value-{i:D4}-Ω😀-&<>-\r\n";

        byte[] utf8 = S.SerializeToUtf8Bytes(payload);
        (utf8.Length > 10000).ShouldBeTrue();

        using var ms = new MemoryStream();
        S.Serialize(ms, payload);
        ms.ToArray().ShouldBe(utf8);

        string text = S.Serialize(payload);
        text.ShouldBe(Encoding.UTF8.GetString(utf8));
    }

    private sealed class ForwardingWriter(CoreXmlWriter inner) : CoreXmlWriter
    {
        public override CoreXmlWriteState WriteState => inner.WriteState;
        public override string? XmlLang => inner.XmlLang;
        public override CoreXmlSpace XmlSpace => inner.XmlSpace;
        public override CoreXmlWriterSettings? Settings => inner.Settings;
        public override void WriteStartDocument() => inner.WriteStartDocument();
        public override void WriteStartDocument(bool standalone) => inner.WriteStartDocument(standalone);
        public override void WriteEndDocument() => inner.WriteEndDocument();
        public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) => inner.WriteDocType(name, pubid, sysid, subset);
        public override void WriteStartElement(string? prefix, string localName, string? ns) => inner.WriteStartElement(prefix, localName, ns);
        public override void WriteEndElement() => inner.WriteEndElement();
        public override void WriteFullEndElement() => inner.WriteFullEndElement();
        public override void WriteStartAttribute(string? prefix, string localName, string? ns) => inner.WriteStartAttribute(prefix, localName, ns);
        public override void WriteEndAttribute() => inner.WriteEndAttribute();
        public override void WriteString(string? text) => inner.WriteString(text);
        public override void WriteWhitespace(string? ws) => inner.WriteWhitespace(ws);
        public override void WriteCData(string? text) => inner.WriteCData(text);
        public override void WriteComment(string? text) => inner.WriteComment(text);
        public override void WriteProcessingInstruction(string name, string? text) => inner.WriteProcessingInstruction(name, text);
        public override void WriteEntityRef(string name) => inner.WriteEntityRef(name);
        public override void WriteCharEntity(char ch) => inner.WriteCharEntity(ch);
        public override void WriteSurrogateCharEntity(char lowChar, char highChar) => inner.WriteSurrogateCharEntity(lowChar, highChar);
        public override void WriteChars(char[] buffer, int index, int count) => inner.WriteChars(buffer, index, count);
        public override void WriteRaw(char[] buffer, int index, int count) => inner.WriteRaw(buffer, index, count);
        public override void WriteRaw(string data) => inner.WriteRaw(data);
        public override void WriteBase64(byte[] buffer, int index, int count) => inner.WriteBase64(buffer, index, count);
        public override void WriteBinHex(byte[] buffer, int index, int count) => inner.WriteBinHex(buffer, index, count);
        public override void WriteName(string name) => inner.WriteName(name);
        public override void WriteNmToken(string name) => inner.WriteNmToken(name);
        public override void WriteQualifiedName(string localName, string? ns) => inner.WriteQualifiedName(localName, ns);
        public override string? LookupPrefix(string ns) => inner.LookupPrefix(ns);
        public override void Flush() => inner.Flush();
        public override void Close() => inner.Close();
    }
}
