using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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

    [Fact]
    public void All_scalar_types_match_custom_writer_fallback_and_roundtrip()
    {
        var model = new AllScalarsModel();
        string utf16Xml = S.Serialize(model);
        byte[] utf8Bytes = S.SerializeToUtf8Bytes(model);
        using var stream = new MemoryStream();
        S.Serialize(stream, model);

        Assert.Equal(utf16Xml, Encoding.UTF8.GetString(utf8Bytes));
        Assert.Equal(utf8Bytes, stream.ToArray());

        // Compare against a custom CoreXmlWriter subclass (forces Scalar.Format string path)
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        var sw = new StringWriter();
        using (var inner = options.CreateCandidateWriter(sw))
        using (var wrapper = new ForwardingWriter(inner))
            S.Serialize(wrapper, model, options);
        Assert.Equal(utf16Xml, sw.ToString());

        var copy = S.Deserialize<AllScalarsModel>(utf8Bytes)!;
        Assert.Equal(model.BoolTrue, copy.BoolTrue);
        Assert.Equal(model.BoolFalse, copy.BoolFalse);
        Assert.Equal(model.IntVal, copy.IntVal);
        Assert.Equal(model.LongVal, copy.LongVal);
        Assert.Equal(model.Int128Val, copy.Int128Val);
        Assert.Equal(model.UInt128Val, copy.UInt128Val);
        Assert.True(float.IsNegative(copy.FloatVal) && copy.FloatVal == 0f);
        Assert.True(float.IsPositiveInfinity(copy.FloatInf));
        Assert.True(float.IsNegativeInfinity(copy.FloatNegInf));
        Assert.True(float.IsNaN(copy.FloatNaN));
        Assert.True(double.IsNegative(copy.DoubleVal) && copy.DoubleVal == 0d);
        Assert.True(double.IsPositiveInfinity(copy.DoubleInf));
        Assert.True(double.IsNegativeInfinity(copy.DoubleNegInf));
        Assert.True(double.IsNaN(copy.DoubleNaN));
        Assert.Equal(model.DecimalVal, copy.DecimalVal);
        Assert.Equal(model.HalfVal, copy.HalfVal);
        Assert.True(Half.IsNegative(copy.HalfNegZero) && copy.HalfNegZero == (Half)0f);
        Assert.True(Half.IsPositiveInfinity(copy.HalfInf));
        Assert.True(Half.IsNegativeInfinity(copy.HalfNegInf));
        Assert.True(Half.IsNaN(copy.HalfNaN));
        Assert.Equal(model.CharVal, copy.CharVal);
        Assert.Equal(model.UtcDt, copy.UtcDt);
        Assert.Equal(model.LocalDt, copy.LocalDt);
        Assert.Equal(model.UnspecDt, copy.UnspecDt);
        Assert.Equal(model.DtoVal, copy.DtoVal);
        Assert.Equal(model.DtoUtc, copy.DtoUtc);
        Assert.Equal(model.DtoPos, copy.DtoPos);
        Assert.Equal(model.TsPos, copy.TsPos);
        Assert.Equal(model.TsDaysOnly, copy.TsDaysOnly);
        Assert.Equal(model.TsNegFracOnly, copy.TsNegFracOnly);
        Assert.Equal(model.TsNeg, copy.TsNeg);
        Assert.Equal(model.TsZero, copy.TsZero);
        Assert.Equal(model.GuidVal, copy.GuidVal);
        Assert.Equal(model.DateOnlyVal, copy.DateOnlyVal);
        Assert.Equal(model.TimeOnlyVal, copy.TimeOnlyVal);
        Assert.Equal(model.EmptyStr, copy.EmptyStr);
        Assert.Equal(model.PlainStr, copy.PlainStr);
        Assert.Equal(model.EscapedStr, copy.EscapedStr);
    }

    [Fact]
    public void Lazy_namespace_and_context_materialization_preserves_prefix_numbering_and_scope_restore()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        using var ms = new MemoryStream();
        using (var w = options.CreateCandidateWriter(ms))
        {
            Assert.Equal(string.Empty, w.XmlLang);
            Assert.Equal(CoreXmlSpace.None, w.XmlSpace);
            Assert.Equal(string.Empty, w.LookupPrefix(""));
            Assert.Equal("xml", w.LookupPrefix("http://www.w3.org/XML/1998/namespace"));
            Assert.Null(w.LookupPrefix("urn:late"));

            // Two namespace-free levels before activating namespaces and xml:space/xml:lang
            w.WriteStartElement("root");
            w.WriteStartElement("mid");
            w.WriteStartElement("child");
            w.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
            w.WriteAttributeString("xml", "lang", "http://www.w3.org/XML/1998/namespace", "en-US");
            w.WriteAttributeString("a", "urn:late", "v");
            Assert.Equal(CoreXmlSpace.Preserve, w.XmlSpace);
            Assert.Equal("en-US", w.XmlLang);
            Assert.Equal("p3", w.LookupPrefix("urn:late")); // 3 depth levels of ("","") -> p3
            w.WriteString("hello");
            w.WriteEndElement();

            // Restored after popping child
            Assert.Equal(CoreXmlSpace.None, w.XmlSpace);
            Assert.Equal(string.Empty, w.XmlLang);
            Assert.Null(w.LookupPrefix("urn:late"));
            w.WriteEndElement();
            w.WriteEndElement();
        }
        Assert.Equal("<root><mid><child xml:space=\"preserve\" xml:lang=\"en-US\" p3:a=\"v\" xmlns:p3=\"urn:late\">hello</child></mid></root>",
            Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dictionary_fast_paths_preserve_indented_policy_null_and_depth_contracts(bool indented)
    {
        var opts = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n", DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var intDict = new Dictionary<string, int>(StringComparer.Ordinal) { ["FirstKey"] = -42, ["SecondKey"] = 99 };
        var strDict = new Dictionary<string, string?>(StringComparer.Ordinal) { ["FirstKey"] = "a&b", ["SecondKey"] = "", ["ThirdKey"] = null };

        string intXml = S.Serialize(intDict, opts);
        string strXml = S.Serialize(strDict, opts);
        Assert.Equal(intXml, Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(intDict, opts)));
        Assert.Equal(strXml, Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(strDict, opts)));

        var rtInt = S.Deserialize<Dictionary<string, int>>(intXml)!;
        Assert.Equal(-42, rtInt["firstKey"]);
        Assert.Equal(99, rtInt["secondKey"]);

        var rtStr = S.Deserialize<Dictionary<string, string?>>(strXml)!;
        Assert.Equal("a&b", rtStr["firstKey"]);
        Assert.Equal("", rtStr["secondKey"]);
        Assert.Null(rtStr["thirdKey"]);

        var shallow = new XmlSerializerOptions { MaxDepth = 2 };
        Assert.Throws<XmlProcessingException>(() => S.Serialize(intDict, shallow));
        Assert.Throws<XmlProcessingException>(() => S.Serialize(strDict, shallow));
    }

    [Fact]
    public void BorrowedSink_handles_large_payloads_across_4KB_threshold_for_stream_and_string()
    {
        var payload = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (int i = 0; i < 200; i++)
            payload[$"key-{i:D4}"] = $"value-{i:D4}-Ω😀-&<>-\r\n";

        byte[] utf8 = S.SerializeToUtf8Bytes(payload);
        Assert.True(utf8.Length > 10000);

        using var ms = new MemoryStream();
        S.Serialize(ms, payload);
        Assert.Equal(utf8, ms.ToArray());

        string text = S.Serialize(payload);
        Assert.Equal(Encoding.UTF8.GetString(utf8), text);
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
