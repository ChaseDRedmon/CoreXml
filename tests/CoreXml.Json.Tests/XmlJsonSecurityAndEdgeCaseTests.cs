using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using CoreXml;
using CoreXml.Json;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Json.Tests;

public sealed class XmlJsonSecurityAndEdgeCaseTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Test]
    public void Schema_all_wire_kind_scalars_round_trip_min_max_and_nullable()
    {
        var map = XmlJsonTranscoder.FromContext<AllScalarsModel>(SecurityJsonContext.Default);

        const string MaxXml = """
            <AllScalars xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <SByteVal>127</SByteVal>
              <ByteVal>+255</ByteVal>
              <ShortVal>+32767</ShortVal>
              <UShortVal>+65535</UShortVal>
              <IntVal>2147483647</IntVal>
              <UIntVal>+4294967295</UIntVal>
              <LongVal>9223372036854775807</LongVal>
              <ULongVal>+18446744073709551615</ULongVal>
              <FloatVal>3.5</FloatVal>
              <DoubleVal>-1.25</DoubleVal>
              <DecimalVal>99.95</DecimalVal>
              <BoolVal>1</BoolVal>
              <CharVal>Z</CharVal>
              <DateTimeVal>2026-04-01T12:30:00Z</DateTimeVal>
              <DateTimeOffsetVal>2026-04-01T12:30:00+02:00</DateTimeOffsetVal>
              <DateOnlyVal>2026-04-01</DateOnlyVal>
              <TimeOnlyVal>12:30:45</TimeOnlyVal>
              <TimeSpanVal>PT1H30M</TimeSpanVal>
              <GuidVal>11111111-2222-3333-4444-555555555555</GuidVal>
              <EnumVal>Active</EnumVal>
              <BinaryVal>AQID</BinaryVal>
              <NullInt xsi:nil="true"/>
              <NullBool xsi:nil="true"/>
            </AllScalars>
            """;

        string json = Wire.ToJson(map, MaxXml);
        using (var doc = JsonDocument.Parse(json))
        {
            JsonElement root = doc.RootElement.GetProperty("AllScalars");
            root.GetProperty("SByteVal").GetSByte().ShouldBe((sbyte)127);
            root.GetProperty("ByteVal").GetByte().ShouldBe((byte)255);
            root.GetProperty("ShortVal").GetInt16().ShouldBe((short)32767);
            root.GetProperty("UShortVal").GetUInt16().ShouldBe((ushort)65535);
            root.GetProperty("IntVal").GetInt32().ShouldBe(int.MaxValue);
            root.GetProperty("UIntVal").GetUInt32().ShouldBe(uint.MaxValue);
            root.GetProperty("LongVal").GetInt64().ShouldBe(long.MaxValue);
            root.GetProperty("ULongVal").GetUInt64().ShouldBe(ulong.MaxValue);
            root.GetProperty("FloatVal").GetSingle().ShouldBe(3.5f);
            root.GetProperty("DoubleVal").GetDouble().ShouldBe(-1.25d);
            root.GetProperty("DecimalVal").GetDecimal().ShouldBe(99.95m);
            root.GetProperty("BoolVal").GetBoolean().ShouldBeTrue();
            root.GetProperty("CharVal").GetString().ShouldBe("Z");
            root.GetProperty("DateTimeVal").GetString().ShouldBe("2026-04-01T12:30:00Z");
            root.GetProperty("DateTimeOffsetVal").GetString().ShouldBe("2026-04-01T12:30:00+02:00");
            root.GetProperty("DateOnlyVal").GetString().ShouldBe("2026-04-01");
            root.GetProperty("TimeOnlyVal").GetString().ShouldBe("12:30:45");
            root.GetProperty("TimeSpanVal").GetString().ShouldBe("PT1H30M");
            root.GetProperty("GuidVal").GetString().ShouldBe("11111111-2222-3333-4444-555555555555");
            root.GetProperty("EnumVal").GetString().ShouldBe("Active");
            root.GetProperty("BinaryVal").GetBytesFromBase64().ShouldBe(new byte[] { 1, 2, 3 });
            root.GetProperty("NullInt").ValueKind.ShouldBe(JsonValueKind.Null);
            root.GetProperty("NullBool").ValueKind.ShouldBe(JsonValueKind.Null);
        }

        string emittedXml = Wire.ToXml(map, json);
        XElement x = XElement.Parse(emittedXml);
        x.Element("NullInt")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value.ShouldBe("true");
        x.Element("NullBool")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value.ShouldBe("true");
        Wire.ToJson(map, emittedXml).ShouldBe(json);

        // Min bounds + non-null Nullable<T> + xsi:nil="false" + XML boolean spellings ("0", "false", "1", "true").
        const string MinXml = """
            <AllScalars xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <SByteVal>-128</SByteVal>
              <ByteVal>0</ByteVal>
              <ShortVal>-32768</ShortVal>
              <UShortVal>0</UShortVal>
              <IntVal xsi:nil="false">-2147483648</IntVal>
              <UIntVal>0</UIntVal>
              <LongVal>-9223372036854775808</LongVal>
              <ULongVal>0</ULongVal>
              <BoolVal>0</BoolVal>
              <NullInt xsi:nil="false">-42</NullInt>
              <NullBool xsi:nil="0">false</NullBool>
            </AllScalars>
            """;

        string minJson = Wire.ToJson(map, MinXml);
        using (var doc = JsonDocument.Parse(minJson))
        {
            JsonElement root = doc.RootElement.GetProperty("AllScalars");
            root.GetProperty("SByteVal").GetSByte().ShouldBe(sbyte.MinValue);
            root.GetProperty("ByteVal").GetByte().ShouldBe((byte)0);
            root.GetProperty("ShortVal").GetInt16().ShouldBe(short.MinValue);
            root.GetProperty("UShortVal").GetUInt16().ShouldBe((ushort)0);
            root.GetProperty("IntVal").GetInt32().ShouldBe(int.MinValue);
            root.GetProperty("UIntVal").GetUInt32().ShouldBe(0u);
            root.GetProperty("LongVal").GetInt64().ShouldBe(long.MinValue);
            root.GetProperty("ULongVal").GetUInt64().ShouldBe(0UL);
            root.GetProperty("BoolVal").GetBoolean().ShouldBeFalse();
            root.GetProperty("NullInt").GetInt32().ShouldBe(-42);
            root.GetProperty("NullBool").GetBoolean().ShouldBeFalse();
        }
        Wire.ToJson(map, Wire.ToXml(map, minJson)).ShouldBe(minJson);

        // Verify all four valid XML boolean spellings.
        Wire.ToJson(map, "<AllScalars><BoolVal>0</BoolVal></AllScalars>").ShouldBe("""{"AllScalars":{"BoolVal":false}}""");
        Wire.ToJson(map, "<AllScalars><BoolVal>false</BoolVal></AllScalars>").ShouldBe("""{"AllScalars":{"BoolVal":false}}""");
        Wire.ToJson(map, "<AllScalars><BoolVal>1</BoolVal></AllScalars>").ShouldBe("""{"AllScalars":{"BoolVal":true}}""");
        Wire.ToJson(map, "<AllScalars><BoolVal>true</BoolVal></AllScalars>").ShouldBe("""{"AllScalars":{"BoolVal":true}}""");
    }
    [TestCase("<SByteVal>128</SByteVal>")]
    [TestCase("<SByteVal>-129</SByteVal>")]
    [TestCase("<ByteVal>256</ByteVal>")]
    [TestCase("<ByteVal>-1</ByteVal>")]
    [TestCase("<ShortVal>32768</ShortVal>")]
    [TestCase("<ShortVal>-32769</ShortVal>")]
    [TestCase("<UShortVal>65536</UShortVal>")]
    [TestCase("<UShortVal>-1</UShortVal>")]
    [TestCase("<IntVal>2147483648</IntVal>")]
    [TestCase("<IntVal>-2147483649</IntVal>")]
    [TestCase("<UIntVal>4294967296</UIntVal>")]
    [TestCase("<UIntVal>-1</UIntVal>")]
    [TestCase("<LongVal>9223372036854775808</LongVal>")]
    [TestCase("<LongVal>-9223372036854775809</LongVal>")]
    [TestCase("<ULongVal>18446744073709551616</ULongVal>")]
    [TestCase("<ULongVal>-1</ULongVal>")]
    [TestCase("<FloatVal>NaN</FloatVal>")]
    [TestCase("<FloatVal>Infinity</FloatVal>")]
    [TestCase("<FloatVal>-Infinity</FloatVal>")]
    [TestCase("<FloatVal>1e39</FloatVal>")]
    [TestCase("<DoubleVal>1e309</DoubleVal>")]
    [TestCase("<BoolVal>yes</BoolVal>")]
    [TestCase("<BoolVal>2</BoolVal>")]
    [TestCase("<BinaryVal>AQID=</BinaryVal>")]
    [TestCase("<BinaryVal>AQI</BinaryVal>")]
    [TestCase("<BinaryVal>AQ=A</BinaryVal>")]
    [TestCase("<BinaryVal>A!==</BinaryVal>")]
    [TestCase("<NullInt xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='invalid'/>")]
    [TestCase("<IntVal xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>")]
    public void Schema_xml_rejects_scalar_overflow_non_finite_and_invalid_base64(string element)
    {
        var map = XmlJsonTranscoder.FromContext<AllScalarsModel>(SecurityJsonContext.Default);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(map, "<AllScalars>" + element + "</AllScalars>"));
    }
    [TestCase("""{"SByteVal":128}""")]
    [TestCase("""{"SByteVal":-129}""")]
    [TestCase("""{"ByteVal":256}""")]
    [TestCase("""{"ByteVal":-1}""")]
    [TestCase("""{"ShortVal":32768}""")]
    [TestCase("""{"ShortVal":-32769}""")]
    [TestCase("""{"UShortVal":65536}""")]
    [TestCase("""{"UShortVal":-1}""")]
    [TestCase("""{"UIntVal":4294967296}""")]
    [TestCase("""{"UIntVal":-1}""")]
    [TestCase("""{"ULongVal":18446744073709551616}""")]
    [TestCase("""{"ULongVal":-1}""")]
    [TestCase("""{"FloatVal":1e39}""")]
    [TestCase("""{"FloatVal":"NaN"}""")]
    [TestCase("""{"DoubleVal":1e309}""")]
    [TestCase("""{"CharVal":65}""")]
    [TestCase("""{"DateTimeVal":123}""")]
    [TestCase("""{"GuidVal":true}""")]
    [TestCase("""{"EnumVal":1}""")]
    [TestCase("""{"BinaryVal":"AQID="}""")]
    [TestCase("""{"BinaryVal":"AQI"}""")]
    [TestCase("""{"BinaryVal":"A!=="}""")]
    [TestCase("""{"IntVal":null}""")]
    [TestCase("""{"BoolVal":null}""")]
    public void Schema_json_rejects_scalar_overflow_type_mismatch_and_invalid_base64(string body)
    {
        var map = XmlJsonTranscoder.FromContext<AllScalarsModel>(SecurityJsonContext.Default);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(map, "{\"AllScalars\":" + body + "}"));
    }

    [Test]
    public void Convention_mode_handles_nulls_scalars_and_rejects_invalid_attribute_text_and_nested_arrays()
    {
        var map = new XmlJsonTranscoder();

        // JSON null -> xsi:nil="true".
        string nilXml = Wire.ToXml(map, """{"r":{"a":null}}""");
        XElement nilRoot = XElement.Parse(nilXml);
        XElement nilChild = nilRoot.Element("a")!;
        nilChild.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value.ShouldBe("true");

        // JSON numbers & booleans as elements and attributes.
        string scalarXml = Wire.ToXml(map, """{"r":{"@n":42,"@t":true,"@f":false,"num":-3.5,"ok":true,"no":false}}""");
        XElement scalarRoot = XElement.Parse(scalarXml);
        scalarRoot.Attribute("n")!.Value.ShouldBe("42");
        scalarRoot.Attribute("t")!.Value.ShouldBe("true");
        scalarRoot.Attribute("f")!.Value.ShouldBe("false");
        scalarRoot.Element("num")!.Value.ShouldBe("-3.5");
        scalarRoot.Element("ok")!.Value.ShouldBe("true");
        scalarRoot.Element("no")!.Value.ShouldBe("false");

        // Reject null/object/array attribute values, #text with null/object, and nested arrays.
        string[] invalidJson =
        [
            """{"r":{"@a":null}}""",
            """{"r":{"@a":{}}}""",
            """{"r":{"@a":[]}}""",
            """{"r":{"#text":null}}""",
            """{"r":{"#text":{}}}""",
            """{"r":{"a":[[1]]}}""",
        ];
        foreach (string bad in invalidJson)
            ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(map, bad));
    }
    [TestCase("")]
    [TestCase("   \r\n\t  ")]
    [TestCase("<a/><b/>")]
    [TestCase("<r>")]
    [TestCase("<r><a")]
    [TestCase("<r a=\"unclosed")]
    [TestCase("<r><a></r>")]
    public async Task Malformed_xml_fails_in_both_sync_and_one_byte_pipe_modes(string badXml)
    {
        var map = new XmlJsonTranscoder();
        byte[] bytes = Encoding.UTF8.GetBytes(badXml);

        Exception? syncErr = TestRecord.Exception(() => map.XmlToJson(bytes, new ArrayBufferWriter<byte>()));
        (syncErr is InvalidDataException or FormatException or XmlProcessingException).ShouldBeTrue(syncErr?.ToString());

        Exception? asyncErr = await TestRecord.ExceptionAsync(() => TranscodeChunkedAsync(map, bytes, fromXml: true));
        (asyncErr is InvalidDataException or FormatException or XmlProcessingException).ShouldBeTrue(asyncErr?.ToString());
    }
    [TestCase("")]
    [TestCase("   \r\n\t  ")]
    [TestCase("[]")]
    [TestCase("\"x\"")]
    [TestCase("1")]
    [TestCase("null")]
    [TestCase("true")]
    [TestCase("""{"r":"1"}{}""")]
    [TestCase("""{"r":"1"} 123""")]
    [TestCase("""{"r": """)]
    [TestCase("""{"r":{"a":"1"}""")]
    [TestCase("""{"r":"unclosed""")]
    public async Task Malformed_json_fails_in_both_sync_and_one_byte_pipe_modes(string badJson)
    {
        var map = new XmlJsonTranscoder();
        byte[] bytes = Encoding.UTF8.GetBytes(badJson);

        Exception? syncErr = TestRecord.Exception(() => map.JsonToXml(bytes, new ArrayBufferWriter<byte>()));
        (syncErr is InvalidDataException or JsonException).ShouldBeTrue(syncErr?.ToString());

        Exception? asyncErr = await TestRecord.ExceptionAsync(() => TranscodeChunkedAsync(map, bytes, fromXml: false));
        (asyncErr is InvalidDataException or JsonException).ShouldBeTrue(asyncErr?.ToString());
    }

    [Test]
    public void Exact_max_depth_succeeds_and_max_depth_plus_one_fails_in_both_directions()
    {
        const int Limit = 64;
        var map = new XmlJsonTranscoder(new() { MaxDepth = Limit });

        string okXml = BuildNestedXml(Limit);
        string okJson = Wire.ToJson(map, okXml);
        Wire.ToXml(map, okJson).ShouldBe(okXml);

        string deepXml = BuildNestedXml(Limit + 1);
        string deepJson = BuildNestedJson(Limit + 1);

        Exception? xmlErr = TestRecord.Exception(() => Wire.ToJson(map, deepXml));
        (xmlErr is XmlProcessingException or InvalidDataException).ShouldBeTrue(xmlErr?.ToString());

        Exception? jsonErr = TestRecord.Exception(() => Wire.ToXml(map, deepJson));
        (jsonErr is InvalidOperationException or InvalidDataException).ShouldBeTrue(jsonErr?.ToString());
    }

    [Test]
    public void Exact_max_attributes_succeeds_and_max_attributes_plus_one_fails_in_both_directions()
    {
        const int Limit = 16;
        var map = new XmlJsonTranscoder(new() { MaxAttributes = Limit });

        string okXml = BuildAttributedXml(Limit);
        string okJson = Wire.ToJson(map, okXml);
        Wire.ToXml(map, okJson).ShouldBe(okXml);

        string tooManyXml = BuildAttributedXml(Limit + 1);
        string tooManyJson = BuildAttributedJson(Limit + 1);

        Exception? xmlErr = TestRecord.Exception(() => Wire.ToJson(map, tooManyXml));
        (xmlErr is XmlProcessingException or InvalidDataException).ShouldBeTrue(xmlErr?.ToString());

        Exception? jsonErr = TestRecord.Exception(() => Wire.ToXml(map, tooManyJson));
        (jsonErr is InvalidOperationException or InvalidDataException).ShouldBeTrue(jsonErr?.ToString());
    }

    [Test]
    public void Wide_distinct_names_attribute_buffers_and_max_xml_name_length_enforce_quotas()
    {
        // 1. > 256 distinct XML tag names (exceeds the 256-entry name interning cache).
        var wideMap = new XmlJsonTranscoder();
        var sb = new StringBuilder("<r>");
        for (int i = 0; i < 300; i++)
            sb.AppendFormat(CultureInfo.InvariantCulture, "<k{0}>{0}</k{0}>", i);
        sb.Append("</r>");
        string wideXml = sb.ToString();
        string wideJson = Wire.ToJson(wideMap, wideXml);
        Wire.ToXml(wideMap, wideJson).ShouldBe(wideXml);

        // 2. Distinct sibling keys hitting MaxBufferedBytes in both directions.
        // Keys "aaaa" (4) + "bbbb" (4) = 8 bytes succeeds; adding "c" (1) = 9 bytes fails.
        var keyMap = new XmlJsonTranscoder(new() { MaxBufferedBytes = 8 });
        Wire.ToJson(keyMap, "<r><aaaa>1</aaaa><bbbb>2</bbbb></r>").ShouldBe("""{"r":{"aaaa":"1","bbbb":"2"}}""");
        Wire.ToXml(keyMap, """{"r":{"aaaa":"1","bbbb":"2"}}""").ShouldBe("<r><aaaa>1</aaaa><bbbb>2</bbbb></r>");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(keyMap, "<r><aaaa>1</aaaa><bbbb>2</bbbb><c>3</c></r>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(keyMap, """{"r":{"aaaa":"1","bbbb":"2","c":"3"}}"""));

        // 3. Accumulated attribute values exceeding MaxBufferedBytes in both directions.
        // Values "1234" (4) + "5678" (4) = 8 bytes succeeds; "1234" + "56789" = 9 bytes fails.
        var attrMap = new XmlJsonTranscoder(new() { MaxBufferedBytes = 8 });
        Wire.ToJson(attrMap, "<r a='1234' b='5678'/>").ShouldBe("""{"r":{"@a":"1234","@b":"5678"}}""");
        Wire.ToXml(attrMap, """{"r":{"@a":"1234","@b":"5678"}}""").ShouldBe("<r a=\"1234\" b=\"5678\"/>");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(attrMap, "<r a='1234' b='56789'/>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(attrMap, """{"r":{"@a":"1234","@b":"56789"}}"""));

        // 4. XML name length boundary at 4,096 vs 4,097 bytes.
        var nameMap = new XmlJsonTranscoder();
        string okName = new('a', 4096);
        string tooLongName = new('a', 4097);
        string okNameXml = $"<{okName}/>";
        string okNameJson = $"{{\"{okName}\":\"\"}}";
        Wire.ToJson(nameMap, okNameXml).ShouldBe(okNameJson);
        Wire.ToXml(nameMap, okNameJson).ShouldBe(okNameXml);

        Exception? xmlLongNameErr = TestRecord.Exception(() => Wire.ToJson(nameMap, $"<{tooLongName}/>"));
        (xmlLongNameErr is XmlProcessingException or InvalidDataException or FormatException).ShouldBeTrue(xmlLongNameErr?.ToString());

        Exception? jsonLongNameErr = TestRecord.Exception(() => Wire.ToXml(nameMap, $"{{\"{tooLongName}\":\"\"}}"));
        (jsonLongNameErr is ArgumentException or InvalidOperationException or InvalidDataException).ShouldBeTrue(jsonLongNameErr?.ToString());
    }

    [Test]
    public void L09_ConventionJsonToXml_NormalizesWriterErrorsToInvalidDataException()
    {
        var map = new XmlJsonTranscoder(new() { MaxDocumentBytes = 32, MaxDepth = 3 });

        InvalidDataException ctrlEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() =>
            Wire.ToXml(map, "{\"r\":\"a\\u0001b\"}"));
        ctrlEx.Message.ShouldNotContain("(Parameter",Case.Sensitive);

        InvalidDataException badNameEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() =>
            Wire.ToXml(map, "{\"123invalid\":\"x\"}"));
        badNameEx.Message.ShouldNotContain("(Parameter",Case.Sensitive);

        InvalidDataException quotaEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() =>
            Wire.ToXml(map, "{\"r\":\"&&&&&&&&&&\"}"));
        quotaEx.Message.ShouldNotContain("(Parameter",Case.Sensitive);
    }

    [Test]
    public void Options_and_fhir_factory_validate_ranges_and_reserved_settings()
    {
        // AttributePrefix invalid values.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { AttributePrefix = "" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlJsonTranscoder(new() { AttributePrefix = null! }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { AttributePrefix = "a" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { AttributePrefix = "_" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { AttributePrefix = ":" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { AttributePrefix = "\u00E9" }));

        // TextKey invalid values.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { TextKey = "" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlJsonTranscoder(new() { TextKey = null! }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { TextKey = "a" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { TextKey = "_" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { TextKey = ":" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { TextKey = "\u00E9" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { AttributePrefix = "@", TextKey = "@text" }));

        // Numeric range limits.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxDepth = 0 }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxDepth = -1 }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxDepth = 4097 }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxAttributes = -1 }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxAttributes = 65536 }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxTokenBytes = 0 }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxTokenBytes = (128 * 1024 * 1024) + 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxBufferedBytes = 0 }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxBufferedBytes = (128 * 1024 * 1024) + 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxDocumentBytes = 0 }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxDocumentBytes = -1 }));

        // Inclusive valid boundaries construct without throwing.
        _ = new XmlJsonTranscoder(new() { MaxDepth = 1, MaxAttributes = 0, MaxTokenBytes = 1, MaxBufferedBytes = 1, MaxDocumentBytes = 1 });
        _ = new XmlJsonTranscoder(new() { MaxDepth = 4096, MaxAttributes = 65535 });

        // ForFhirR4Directory rejects custom AttributePrefix, TextKey, PropertyNamingPolicy, and MaxDepth > 128.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlJsonTranscoder.ForFhirR4Directory(new() { AttributePrefix = "$" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlJsonTranscoder.ForFhirR4Directory(new() { TextKey = "!t" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlJsonTranscoder.ForFhirR4Directory(new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlJsonTranscoder.ForFhirR4Directory(new() { MaxDepth = 129 }));
        _ = XmlJsonTranscoder.ForFhirR4Directory(new() { MaxDepth = 128 });
    }

    [Test]
    public void Schema_compilation_supports_recursive_types_over_64_members_collection_interfaces_and_detects_collisions()
    {
        // 1. Self-referencing / recursive type round-trip and depth limit.
        var treeMap = XmlJsonTranscoder.FromContext<RecursiveNode>(SecurityJsonContext.Default, new() { MaxDepth = 4 });
        const string TreeXml = "<Node><Name>root</Name><Child><Name>c1</Name></Child></Node>";
        string treeJson = Wire.ToJson(treeMap, TreeXml);
        treeJson.ShouldBe("""{"Node":{"Name":"root","Child":{"Name":"c1"}}}""");
        Wire.ToXml(treeMap, treeJson).ShouldBe(TreeXml);
        Should.Throw<Exception>(() => Wire.ToJson(treeMap,
            "<Node><Child><Child><Child><Name>tooDeep</Name></Child></Child></Child></Node>"));

        // 2. Type with > 64 members (70 members -> SeenMembers._extra array) with required & duplicate checks at index >= 64.
        const int MemberCount = 70;
        var properties = new XmlPropertyInfo[MemberCount];
        for (int i = 0; i < MemberCount; i++)
        {
            properties[i] = new XmlPropertyInfo(
                $"M{i}",
                typeof(int),
                _ => throw new InvalidOperationException(),
                (_, _) => throw new InvalidOperationException(),
                isRequired: i == 69);
        }
        var wideTypeInfo = new XmlTypeInfo<Forbidden>("Wide", null, properties);
        var wideMap = XmlJsonTranscoder.FromMetadata(wideTypeInfo);

        const string ValidWideXml = "<Wide><M0>1</M0><M64>64</M64><M69>69</M69></Wide>";
        const string ValidWideJson = """{"Wide":{"M0":1,"M64":64,"M69":69}}""";
        Wire.ToJson(wideMap, ValidWideXml).ShouldBe(ValidWideJson);
        Wire.ToXml(wideMap, ValidWideJson).ShouldBe(ValidWideXml);

        // Duplicate at index >= 64 fails in both directions.
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(wideMap, "<Wide><M64>1</M64><M64>2</M64><M69>69</M69></Wide>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(wideMap, """{"Wide":{"M64":1,"M64":2,"M69":69}}"""));

        // Missing required member at index 69 fails in both directions.
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(wideMap, "<Wide><M0>1</M0><M64>64</M64></Wide>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(wideMap, """{"Wide":{"M0":1,"M64":64}}"""));

        // 3. HashSet<T> and IReadOnlyList<T> in schema mode.
        var collectionsMap = XmlJsonTranscoder.FromOptions<CollectionVarietyModel>(new XmlSerializerOptions());
        const string CollectionsXml = "<Collections><Unique><Item>a</Item><Item>b</Item></Unique><ReadOnly><Item>10</Item><Item>20</Item></ReadOnly></Collections>";
        const string CollectionsJson = """{"Collections":{"Unique":["a","b"],"ReadOnly":[10,20]}}""";
        Wire.ToJson(collectionsMap, CollectionsXml).ShouldBe(CollectionsJson);
        Wire.ToXml(collectionsMap, CollectionsJson).ShouldBe(CollectionsXml);

        // 4. Naming policy collisions and empty names fail during schema compilation.
        Assert.Throws<InvalidOperationException>(() =>
            XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default, new() { PropertyNamingPolicy = new ConstantNamingPolicy("same") }));
        Assert.Throws<InvalidOperationException>(() =>
            XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default, new() { PropertyNamingPolicy = new ConstantNamingPolicy("") }));
    }

    [Test]
    public async Task Streaming_json_to_xml_backpressure_cancellation_pipe_signals_and_error_stream_ownership()
    {
        var map = new XmlJsonTranscoder();
        using var timeout = new CancellationTokenSource(Timeout);

        // 1. JsonToXmlAsync backpressure + cancellation over live pipes.
        {
            var input = new Pipe();
            var output = new Pipe(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1, useSynchronizationContext: false));
            using var cancelSource = new CancellationTokenSource();
            Task pump = map.JsonToXmlAsync(input.Reader, output.Writer, cancelSource.Token);

            await input.Writer.WriteAsync("""{"r":{"a":"hello","b":"""u8.ToArray(), timeout.Token);
            ReadResult partial = await output.Reader.ReadAsync(timeout.Token);
            Encoding.UTF8.GetString(partial.Buffer.ToArray()).ShouldContain("<r><a>hello</a>",Case.Sensitive);
            pump.IsCompleted.ShouldBeFalse();

            cancelSource.Cancel();
            await Should.ThrowAsync<OperationCanceledException>(() => pump.WaitAsync(timeout.Token));

            output.Reader.AdvanceTo(partial.Buffer.End);
            await input.Writer.CompleteAsync();
            await input.Reader.CompleteAsync();
            await output.Writer.CompleteAsync();
            await output.Reader.CompleteAsync();
        }

        // 2. FlushResult.IsCompleted mid-stream throws IOException; FlushResult.IsCanceled throws OperationCanceledException.
        foreach (bool fromXml in new[] { true, false })
        {
            byte[] payload = fromXml
                ? "<r><a>one</a><b>two</b></r>"u8.ToArray()
                : """{"r":{"a":"one","b":"two"}}"""u8.ToArray();

            var pipeCompleted = new Pipe();
            var completedWriter = new FixedResultPipeWriter(new FlushResult(isCanceled: false, isCompleted: true));
            Task taskCompleted = fromXml
                ? map.XmlToJsonAsync(pipeCompleted.Reader, completedWriter, timeout.Token)
                : map.JsonToXmlAsync(pipeCompleted.Reader, completedWriter, timeout.Token);
            await pipeCompleted.Writer.WriteAsync(payload.AsMemory(0, payload.Length / 2), timeout.Token);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => taskCompleted.WaitAsync(timeout.Token));
            await pipeCompleted.Writer.CompleteAsync();
            await pipeCompleted.Reader.CompleteAsync();

            var pipeCanceled = new Pipe();
            var canceledWriter = new FixedResultPipeWriter(new FlushResult(isCanceled: true, isCompleted: false));
            Task taskCanceled = fromXml
                ? map.XmlToJsonAsync(pipeCanceled.Reader, canceledWriter, timeout.Token)
                : map.JsonToXmlAsync(pipeCanceled.Reader, canceledWriter, timeout.Token);
            await pipeCanceled.Writer.WriteAsync(payload, timeout.Token);
            await pipeCanceled.Writer.CompleteAsync();
            await Should.ThrowAsync<OperationCanceledException>(() => taskCanceled.WaitAsync(timeout.Token));
            await pipeCanceled.Reader.CompleteAsync();
        }

        // 3. ReadResult.IsCanceled throws OperationCanceledException in both directions.
        foreach (bool fromXml in new[] { true, false })
        {
            var reader = new CanceledPipeReader();
            var writer = new Pipe().Writer;
            Task task = fromXml
                ? map.XmlToJsonAsync(reader, writer, timeout.Token)
                : map.JsonToXmlAsync(reader, writer, timeout.Token);
            await Should.ThrowAsync<OperationCanceledException>(() => task.WaitAsync(timeout.Token));
            await writer.CompleteAsync();
        }

        // 4. Stream overloads leave both input and output streams open after an error.
        await using (var badXmlIn = new MemoryStream("<r><unclosed>"u8.ToArray()))
        await using (var jsonOut = new MemoryStream())
        {
            await Should.ThrowAsync<Exception>(() => map.XmlToJsonAsync(badXmlIn, jsonOut, timeout.Token));
            badXmlIn.CanRead.ShouldBeTrue();
            jsonOut.CanWrite.ShouldBeTrue();
        }

        await using (var badJsonIn = new MemoryStream("""{"r":{"@a":null}}"""u8.ToArray()))
        await using (var xmlOut = new MemoryStream())
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => map.JsonToXmlAsync(badJsonIn, xmlOut, timeout.Token));
            badJsonIn.CanRead.ShouldBeTrue();
            xmlOut.CanWrite.ShouldBeTrue();
        }
    }

    private static async Task<byte[]> TranscodeChunkedAsync(XmlJsonTranscoder map, byte[] bytes, bool fromXml)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var pipeOptions = new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1, useSynchronizationContext: false);
        var input = new Pipe(pipeOptions);
        var output = new Pipe(pipeOptions);
        await using var destination = new MemoryStream();
        Task drain = output.Reader.CopyToAsync(destination, timeout.Token);
        Task pump = fromXml
            ? map.XmlToJsonAsync(input.Reader, output.Writer, timeout.Token)
            : map.JsonToXmlAsync(input.Reader, output.Writer, timeout.Token);

        Task producer = Task.Run(async () =>
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                await input.Writer.WriteAsync(bytes.AsMemory(i, 1), timeout.Token);
                await Task.Yield();
            }
            await input.Writer.CompleteAsync();
        }, timeout.Token);

        try
        {
            await pump.WaitAsync(timeout.Token);
        }
        finally
        {
            await input.Reader.CompleteAsync();
            await output.Writer.CompleteAsync();
            await Task.WhenAll(drain, producer).WaitAsync(timeout.Token);
            await output.Reader.CompleteAsync();
        }
        return destination.ToArray();
    }

    private static string BuildNestedXml(int depth)
    {
        var sb = new StringBuilder(depth * 7);
        for (int i = 0; i < depth - 1; i++) sb.Append("<e>");
        sb.Append("<e/>");
        for (int i = 0; i < depth - 1; i++) sb.Append("</e>");
        return sb.ToString();
    }

    private static string BuildNestedJson(int depth)
    {
        var sb = new StringBuilder(depth * 6);
        for (int i = 0; i < depth; i++) sb.Append("{\"e\":");
        sb.Append("\"\"");
        for (int i = 0; i < depth; i++) sb.Append('}');
        return sb.ToString();
    }

    private static string BuildAttributedXml(int count)
    {
        var sb = new StringBuilder("<r");
        for (int i = 0; i < count; i++)
            sb.AppendFormat(CultureInfo.InvariantCulture, " a{0}=\"{0}\"", i);
        sb.Append("/>");
        return sb.ToString();
    }

    private static string BuildAttributedJson(int count)
    {
        var sb = new StringBuilder("{\"r\":{");
        for (int i = 0; i < count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.AppendFormat(CultureInfo.InvariantCulture, "\"@a{0}\":\"{0}\"", i);
        }
        sb.Append("}}");
        return sb.ToString();
    }

    private sealed class ConstantNamingPolicy(string value) : JsonNamingPolicy
    {
        public override string ConvertName(string name) => value;
    }

    private sealed class FixedResultPipeWriter(FlushResult result) : PipeWriter
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        public override void Advance(int bytes) => _buffer.Advance(bytes);
        public override void CancelPendingFlush() { }
        public override void Complete(Exception? exception = null) { }
        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(result);
        public override Memory<byte> GetMemory(int sizeHint = 0) => _buffer.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => _buffer.GetSpan(sizeHint);
    }

    private sealed class CanceledPipeReader : PipeReader
    {
        public override void AdvanceTo(SequencePosition consumed) { }
        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined) { }
        public override void CancelPendingRead() { }
        public override void Complete(Exception? exception = null) { }
        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ReadResult(ReadOnlySequence<byte>.Empty, isCanceled: true, isCompleted: false));
        public override bool TryRead(out ReadResult result)
        {
            result = default;
            return false;
        }
    }

    [Test]
    public void H12_DeepSingletonTower_WithJsonExpandingLeaf_HasBoundedMemoryAndExecution()
    {
        var map = new XmlJsonTranscoder(new() { MaxDepth = 4096 });
        string leafPlus = new('+', 170_000);

        // 1. 64-deep singleton tower with 170 KB '+' (~1.02 MB JSON-escaped <= MaxBufferedBytes 1 MiB,
        //    63 replays ~= 64 MB < default MaxDocumentBytes * 2 = 128 MiB): completes cleanly with bounded allocations.
        byte[] tower64 = BuildSingletonTowerUtf8(64, leafPlus);
        var sink = new CountingBufferWriter();

        // Warmup small call
        map.XmlToJson("<a><b>+</b></a>"u8, sink);
        sink.Reset();

        long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        map.XmlToJson(tower64, sink);
        sw.Stop();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;

        (sink.WrittenBytes > 1_000_000).ShouldBeTrue($"Expected > 1 MB JSON output, got {sink.WrittenBytes}");
        (sw.Elapsed < TimeSpan.FromSeconds(2)).ShouldBeTrue($"64-deep tower took {sw.Elapsed}");
        // Pooled ByteStore buffers > 4 KB are returned on Reset(), keeping GC heap allocations small.
        (allocated < 16L * 1024 * 1024).ShouldBeTrue($"Expected bounded GC allocations (< 16 MiB), got {allocated:N0} bytes.");

        // 2. 512-deep singleton tower under MaxDepth = 4096 with 170 KB '+' (~520 MB cumulative replay > 128 MiB):
        //    deterministically stops cleanly with InvalidDataException without OOM or multi-GB pool retention.
        byte[] tower512 = BuildSingletonTowerUtf8(512, leafPlus);
        sink.Reset();
        beforeBytes = GC.GetAllocatedBytesForCurrentThread();
        sw.Restart();
        InvalidDataException ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => map.XmlToJson(tower512, sink));
        sw.Stop();
        allocated = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;

        ex.Message.ShouldContain("Cumulative convention replay",Case.Sensitive);
        (sw.Elapsed < TimeSpan.FromSeconds(2)).ShouldBeTrue($"512-deep tower rejection took {sw.Elapsed}");
        (allocated < 16L * 1024 * 1024).ShouldBeTrue($"Expected bounded GC allocations (< 16 MiB), got {allocated:N0} bytes.");
    }

    [Test]
    public void H12_RepeatedSiblingTowers_CumulativeReplayBomb_ThrowsInvalidDataExceptionFast()
    {
        var map = new XmlJsonTranscoder(new() { MaxDepth = 4096 });
        string leafPlus = new('+', 170_000);
        byte[] singleTower = BuildSingletonTowerUtf8(64, leafPlus);

        // 63 repeated 64-deep sibling towers (~10.7 MB XML): ~4 GiB pre-fix replay amplification.
        var xmlBuilder = new ArrayBufferWriter<byte>(singleTower.Length * 63 + 16);
        xmlBuilder.Write("<root>"u8);
        for (int i = 0; i < 63; i++)
            xmlBuilder.Write(singleTower);
        xmlBuilder.Write("</root>"u8);

        var sink = new CountingBufferWriter();
        var sw = Stopwatch.StartNew();
        InvalidDataException ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => map.XmlToJson(xmlBuilder.WrittenSpan, sink));
        sw.Stop();

        ex.Message.ShouldContain("Cumulative convention replay",Case.Sensitive);
        (sw.Elapsed < TimeSpan.FromSeconds(2)).ShouldBeTrue($"63-tower replay bomb rejection took {sw.Elapsed}");
    }

    [Test]
    public void H12_AggregateActiveBufferingCeiling_EnforcedAcrossNestedLevels()
    {
        // Aggregate ceiling = ((long)MaxBufferedBytes + MaxTokenBytes) * 2 = (4096 + 4096) * 2 = 16,384 bytes.
        // At each level, <p/><p> switches the writer out of _first staging directly to Output, and a 3,500-byte
        // sibling <n.../> keeps 3,500 bytes in that level's active _nameBytes (< MaxBufferedBytes = 4096).
        // 4 open levels = ~14,020 active bytes (<= 16,384) succeeds; 5 open levels = ~17,525 (> 16,384) fails.
        var map = new XmlJsonTranscoder(new()
        {
            MaxDepth = 64,
            MaxBufferedBytes = 4096,
            MaxTokenBytes = 4096,
        });

        string bigName = new('n', 3500);
        string BuildDirectChain(int depth)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < depth; i++)
                sb.Append("<p/><p><").Append(bigName).Append("/>");
            sb.Append("<leaf>ok</leaf>");
            for (int i = 0; i < depth; i++)
                sb.Append("</p>");
            return "<r>" + sb + "</r>";
        }

        string okJson = Wire.ToJson(map, BuildDirectChain(4));
        okJson.ShouldContain("\"leaf\":\"ok\"",Case.Sensitive);

        InvalidDataException ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(map, BuildDirectChain(5)));
        ex.Message.ShouldContain("Aggregate convention buffering",Case.Sensitive);
    }

    [Test]
    public void H12_LegitimateDeepAndWideConventionXml_StillTranscodesAccurately()
    {
        var map = new XmlJsonTranscoder(new() { MaxDepth = 128 });

        // 1. 64-deep nested singleton object with attributes + moderate text + sibling array
        var sb = new StringBuilder();
        sb.Append("<Root id=\"0\">");
        for (int i = 1; i <= 62; i++)
            sb.AppendFormat(CultureInfo.InvariantCulture, "<L{0} depth=\"{0}\">", i);
        sb.Append("<Items><Item>one</Item><Item>two</Item></Items>");
        for (int i = 62; i >= 1; i--)
            sb.AppendFormat(CultureInfo.InvariantCulture, "</L{0}>", i);
        sb.Append("</Root>");

        string deepJson = Wire.ToJson(map, sb.ToString());
        using (var doc = JsonDocument.Parse(deepJson, new JsonDocumentOptions { MaxDepth = 128 }))
        {
            JsonElement cur = doc.RootElement.GetProperty("Root");
            cur.GetProperty("@id").GetString().ShouldBe("0");
            for (int i = 1; i <= 62; i++)
            {
                cur = cur.GetProperty(string.Create(CultureInfo.InvariantCulture, $"L{i}"));
                cur.GetProperty("@depth").GetString().ShouldBe(i.ToString(CultureInfo.InvariantCulture));
            }
            JsonElement items = cur.GetProperty("Items").GetProperty("Item");
            items.ValueKind.ShouldBe(JsonValueKind.Array);
            items[0].GetString().ShouldBe("one");
            items[1].GetString().ShouldBe("two");
        }

        // 2. Wide convention document with single-child replay, arrays, and mixed content
        const string WideXml = "<Catalog store=\"main\"><Book id=\"1\"><Title>A</Title></Book><Note>hi<Em>!</Em>end</Note></Catalog>";
        string wideJson = Wire.ToJson(map, WideXml);
        wideJson.ShouldBe("""{"Catalog":{"@store":"main","Book":{"@id":"1","Title":"A"},"Note":{"#text":["hi",{"Em":"!"},"end"]}}}""");
        Wire.ToXml(map, wideJson).ShouldBe(WideXml);
    }

    private static byte[] BuildSingletonTowerUtf8(int depth, string leafText)
    {
        var sb = new StringBuilder(depth * 9 + leafText.Length + 16);
        for (int i = 0; i < depth; i++)
            sb.Append("<a>");
        sb.Append(leafText);
        for (int i = 0; i < depth; i++)
            sb.Append("</a>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private sealed class CountingBufferWriter : IBufferWriter<byte>
    {
        private byte[] _scratch = new byte[64 * 1024];
        public long WrittenBytes { get; private set; }
        public void Reset() => WrittenBytes = 0;
        public void Advance(int count) => WrittenBytes += count;
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            if (sizeHint > _scratch.Length)
                _scratch = new byte[sizeHint];
            return _scratch;
        }
        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
    }
}

public enum SampleStatus
{
    Inactive,
    Active,
}

[XmlRoot("AllScalars")]
public sealed class AllScalarsModel
{
    public sbyte SByteVal { get; set; }
    public byte ByteVal { get; set; }
    public short ShortVal { get; set; }
    public ushort UShortVal { get; set; }
    public int IntVal { get; set; }
    public uint UIntVal { get; set; }
    public long LongVal { get; set; }
    public ulong ULongVal { get; set; }
    public float FloatVal { get; set; }
    public double DoubleVal { get; set; }
    public decimal DecimalVal { get; set; }
    public bool BoolVal { get; set; }
    public char CharVal { get; set; }
    public DateTime DateTimeVal { get; set; }
    public DateTimeOffset DateTimeOffsetVal { get; set; }
    public DateOnly DateOnlyVal { get; set; }
    public TimeOnly TimeOnlyVal { get; set; }
    public TimeSpan TimeSpanVal { get; set; }
    public Guid GuidVal { get; set; }
    public SampleStatus EnumVal { get; set; }
    public byte[]? BinaryVal { get; set; }
    public int? NullInt { get; set; }
    public bool? NullBool { get; set; }
}

[XmlRoot("Node")]
public sealed class RecursiveNode
{
    public string? Name { get; set; }
    public RecursiveNode? Child { get; set; }
}

[XmlRoot("Collections")]
public sealed class CollectionVarietyModel
{
    public HashSet<string> Unique { get; set; } = new(StringComparer.Ordinal);
    public IReadOnlyList<int> ReadOnly { get; set; } = [];
}

[XmlSerializable(typeof(AllScalarsModel))]
[XmlSerializable(typeof(RecursiveNode))]
public sealed partial class SecurityJsonContext : XmlSerializerContext;
