using System.Collections;
using System.Globalization;
using System.Text;
using CoreXml;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class OwnedGenericValueReaderTests
{
    private static readonly Xml10Edition[] Editions = [Xml10Edition.Fourth, Xml10Edition.Fifth];
    private static readonly string[] Routes = ["content", "element", "named"];

    public static IEnumerable<object[]> Scalars()
    {
        yield return [typeof(string), " ordinary é &amp; text ", " ordinary é & text "];
        yield return [typeof(object), " ordinary é &amp; text ", " ordinary é & text "];
        yield return [typeof(bool), "true", true];
        yield return [typeof(bool), "false", false];
        yield return [typeof(bool), "1", true];
        yield return [typeof(bool), "0", false];
        yield return [typeof(byte), "+255", byte.MaxValue];
        yield return [typeof(sbyte), "-128", sbyte.MinValue];
        yield return [typeof(short), "-32768", short.MinValue];
        yield return [typeof(ushort), "+65535", ushort.MaxValue];
        yield return [typeof(int), " -2147483648 ", int.MinValue];
        yield return [typeof(int), "+2147483647", int.MaxValue];
        yield return [typeof(uint), "+4294967295", uint.MaxValue];
        yield return [typeof(long), "-9223372036854775808", long.MinValue];
        yield return [typeof(long), "+9223372036854775807", long.MaxValue];
        yield return [typeof(ulong), "+18446744073709551615", ulong.MaxValue];
        yield return [typeof(ulong), "+42.9", 42UL];
        yield return [typeof(ulong), "0.9", 0UL];
        yield return [typeof(float), "-0", -0.0f];
        yield return [typeof(float), "1.25E2", 125f];
        yield return [typeof(float), "INF", float.PositiveInfinity];
        yield return [typeof(float), "-INF", float.NegativeInfinity];
        yield return [typeof(float), "NaN", float.NaN];
        yield return [typeof(double), "-0", -0.0d];
        yield return [typeof(double), "1.25E2", 125d];
        yield return [typeof(double), "INF", double.PositiveInfinity];
        yield return [typeof(double), "-INF", double.NegativeInfinity];
        yield return [typeof(double), "NaN", double.NaN];
        yield return [typeof(decimal), "-1234.50", -1234.50m];
        yield return [typeof(DateTime), "2024-02-29T12:34:56.1234567Z", new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Utc).AddTicks(1234567)];
        yield return [typeof(DateTime), "2024-02-29T12:34:56", new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Unspecified)];
        yield return [typeof(DateTime), "2024-02-29T12:34:56-07:00", new DateTimeOffset(2024, 2, 29, 12, 34, 56, TimeSpan.FromHours(-7)).LocalDateTime];
        yield return [typeof(DateTime), "2024-02-29", new DateTime(2024, 2, 29)];
        yield return [typeof(DateTime), "2024-02", new DateTime(2024, 2, 1)];
        yield return [typeof(DateTime), "2024", new DateTime(2024, 1, 1)];
        yield return [typeof(DateTime), "--02-29", new DateTime(1904, 2, 29)];
        yield return [typeof(DateTimeOffset), "2024-02-29T12:34:56.1234567+05:30", new DateTimeOffset(2024, 2, 29, 12, 34, 56, TimeSpan.FromMinutes(330)).AddTicks(1234567)];
        yield return [typeof(DateTimeOffset), "2024-02-29T12:34:56", new DateTimeOffset(2024, 2, 29, 12, 34, 56, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2024, 2, 29, 12, 34, 56)))];
        yield return [typeof(DateTimeOffset), "2024-02-29Z", new DateTimeOffset(2024, 2, 29, 0, 0, 0, TimeSpan.Zero)];
        yield return [typeof(DateTimeOffset), "2024-02Z", new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero)];
        yield return [typeof(DateTimeOffset), "2024Z", new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)];
        yield return [typeof(DateTimeOffset), "--02-29Z", new DateTimeOffset(1904, 2, 29, 0, 0, 0, TimeSpan.Zero)];
        yield return [typeof(TimeSpan), "P1Y2M3DT4H5M6.1234567S", TimeSpan.FromDays(428) + new TimeSpan(0, 4, 5, 6).Add(TimeSpan.FromTicks(1234567))];
        yield return [typeof(TimeSpan), "-PT1.5S", TimeSpan.FromTicks(-15000000)];
        yield return [typeof(TimeSpan), "PT0S", TimeSpan.Zero];
        yield return [typeof(Uri), "  https://example.invalid/a%20b  ", new Uri("https://example.invalid/a%20b")];
        yield return [typeof(Uri), "folder/item", new Uri("folder/item", UriKind.Relative)];
        yield return [typeof(byte[]), " \t&#xD;\n ", Array.Empty<byte>()];
        yield return [typeof(byte[]), " AQID BA== ", new byte[] { 1, 2, 3, 4 }];
        yield return [typeof(byte[]), "\tZ m&#xD;9\nv ", new byte[] { 102, 111, 111 }];
    }

    public static IEnumerable<object[]> Lists()
    {
        yield return [typeof(string[]), " é\talpha\r\nbeta ", new[] { "é", "alpha", "beta" }];
        yield return [typeof(string[]), "one\u00a0two three", new[] { "one\u00a0two", "three" }];
        yield return [typeof(object[]), "one two", new object[] { "one", "two" }];
        yield return [typeof(bool[]), "true 0 1 false", new[] { true, false, true, false }];
        yield return [typeof(sbyte[]), "-128 +127", new sbyte[] { -128, 127 }];
        yield return [typeof(short[]), "-32768 +32767", new short[] { -32768, 32767 }];
        yield return [typeof(ushort[]), "0 +65535", new ushort[] { 0, 65535 }];
        yield return [typeof(int[]), "-2147483648 +2147483647", new[] { int.MinValue, int.MaxValue }];
        yield return [typeof(uint[]), "0 +4294967295", new[] { 0U, uint.MaxValue }];
        yield return [typeof(long[]), "-9223372036854775808 +9223372036854775807", new[] { long.MinValue, long.MaxValue }];
        yield return [typeof(ulong[]), "+18446744073709551615 42.9", new[] { ulong.MaxValue, 42UL }];
        yield return [typeof(float[]), "-0 INF -INF NaN 1.25E2", new[] { -0.0f, float.PositiveInfinity, float.NegativeInfinity, float.NaN, 125f }];
        yield return [typeof(double[]), "-0 INF -INF NaN 1.25E2", new[] { -0.0d, double.PositiveInfinity, double.NegativeInfinity, double.NaN, 125d }];
        yield return [typeof(decimal[]), "-1.50 +2.75", new[] { -1.50m, 2.75m }];
        yield return [typeof(DateTime[]), "2024-02-29 2024-02-29T12:34:56Z", new[] { new DateTime(2024, 2, 29), new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Utc) }];
        yield return [typeof(DateTimeOffset[]), "2024-02-29Z 2024-02-29T12:34:56+05:30", new[] { new DateTimeOffset(2024, 2, 29, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2024, 2, 29, 12, 34, 56, TimeSpan.FromMinutes(330)) }];
        yield return [typeof(TimeSpan[]), "P1Y PT1.5S", new[] { TimeSpan.FromDays(365), TimeSpan.FromTicks(15000000) }];
        yield return [typeof(Uri[]), "folder/item https://example.invalid/", new[] { new Uri("folder/item", UriKind.Relative), new Uri("https://example.invalid/") }];
        yield return [typeof(byte[][]), "AQI= AwQ=", new byte[][] { [1, 2], [3, 4] }];
        yield return [typeof(byte[][]), " \tAQ==&#xD;\n  AgM=\tBAUG  ", new byte[][] { [1], [2, 3], [4, 5, 6] }];
        yield return [typeof(byte[][]), " \t\n ", Array.Empty<byte[]>()];
        yield return [typeof(IEnumerable), "one two", new object[] { "one", "two" }];
        yield return [typeof(ICollection), "one two", new object[] { "one", "two" }];
        yield return [typeof(IList), "one two", new object[] { "one", "two" }];
        // Pinned XmlListConverter chooses the mapped item type, not the requested array rank.
        yield return [typeof(byte[,]), "0 +255", new byte[] { 0, 255 }];
        yield return [typeof(int[,]), "1 2", new[] { 1, 2 }];
        yield return [typeof(string[,]), "one two", new[] { "one", "two" }];
    }

    [Test]
    public void String_lists_return_independent_vectors_without_narrowing_object_arrays()
    {
        static string[] ReadStrings(string text) =>
            ReaderContentConversion.ChangeType(text, typeof(string[])).ShouldBeOfType<string[]>();

        ReadStrings(" \t\r\n").ShouldNotBeSameAs(ReadStrings(""));
        var words = ReadStrings("one two");
        words[0] = "changed";
        ReadStrings("one two")[0].ShouldBe("one");
        var objects = ReaderContentConversion.ChangeType("one two", typeof(object[])).ShouldBeOfType<object[]>();
        objects[0] = 42;
        objects[0].ShouldBe(42);
    }
    [TestCase("Zh==")]
    [TestCase("Zm9=")]
    public void Base64_list_items_follow_runtime_pad_bit_rules(string token)
    {
        using var input = new StringReader($"<value>AQ== {token}</value>");
        using var reader = new XmlSerializerOptions().CreateReader(input);
        reader.Read().ShouldBeTrue();
        if (Environment.Version.Major >= 11)
        {
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.ReadElementContentAs(typeof(byte[][]), null!));
            error.InnerException.ShouldBeOfType<FormatException>();
        }
        else
        {
            var values = (byte[][])reader.ReadElementContentAs(typeof(byte[][]), null!);
            values[1].ShouldBe(Convert.FromBase64String(token));
        }
    }
    [TestCaseSource(nameof(Scalars))]
    [TestCaseSource(nameof(Lists))]
    public void Generic_values_have_literal_types_values_and_native_oracles(Type type, string lexical, object expected)
    {
        WithCulture(() =>
        {
            foreach (var edition in Editions)
            foreach (bool bytes in new[] { false, true })
            foreach (string route in Routes)
            {
                string xml = Document(lexical);
                using var text = new StringReader(xml);
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                using var actual = Open(text, stream, bytes, edition);
                using var native = XmlReader.Create(new StringReader(xml));
                Position(actual, route); Position(native, route);
                // Preserve the row's independent sequence literal and test identity. The
                // nongeneric interface targets expose a concrete List<string>, not object[].
                object expectedValue = type == typeof(IEnumerable) || type == typeof(ICollection) || type == typeof(IList)
                    ? ((object[])expected).Cast<string>().ToList() : expected;
                EqualValue(expectedValue, Read(native, type, route));
                EqualValue(expectedValue, Read(actual, type, route));
                EqualCursor(xml, native, actual);
                actual.LocalName.ShouldBe(string.Equals(route, "content", StringComparison.Ordinal) ? "value" : "after");
                if (string.Equals(route, "content", StringComparison.Ordinal)) { actual.ReadEndElement(); native.ReadEndElement(); }
                EqualCursor(xml, native, actual);
                stream.CanRead.ShouldBeTrue();
            }
        });
    }
    [TestCase("12:34:56","time")]
    [TestCase("--02--","month")]
    [TestCase("---15","day")]
    public void Omitted_calendar_fields_use_the_current_local_date_not_a_fixture_epoch(string lexical, string form)
    {
        // Both independent literal possibilities are retained if a run straddles midnight/year end.
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string route in Routes)
        foreach (Type type in new[] { typeof(DateTime), typeof(DateTimeOffset) })
        {
            string xml = Document(lexical);
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            DateTime before = DateTime.Now;
            object nativeValue = Read(native, type, route), actualValue = Read(actual, type, route);
            DateTime after = DateTime.Now;
            foreach (object value in new[] { nativeValue, actualValue })
            {
                DateTime Literal(DateTime now) => form switch
                {
                    "time" => now.Date.AddHours(12).AddMinutes(34).AddSeconds(56),
                    "month" => new DateTime(now.Year, 2, 1),
                    _ => new DateTime(now.Year, 1, 15)
                };
                object Expected(DateTime now) => type == typeof(DateTime) ? (object)Literal(now) : new DateTimeOffset(Literal(now));
                value.GetType().ShouldBe(Expected(before).GetType());
                (Equals(Expected(before), value) || Equals(Expected(after), value)).ShouldBeTrue();
                if (value is DateTime date) date.Kind.ShouldBe(DateTimeKind.Unspecified);
                if (value is DateTimeOffset offset)
                    offset.Offset.ShouldBe(TimeZoneInfo.Local.GetUtcOffset(offset.DateTime));
            }
            EqualCursor(xml, native, actual);
        }
    }

    public static IEnumerable<object[]> BadLexicals()
    {
        foreach (Type type in new[] { typeof(bool), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan) })
            yield return [type, "ordinary"];
        yield return [typeof(TimeSpan), " ordinary "];
        yield return [typeof(TimeSpan), "PT1S2147483648S"];
        yield return [typeof(TimeSpan[]), "PT1S ordinary"];
        yield return [typeof(TimeSpan[]), "PT1S PT1S2147483648S"];
        yield return [typeof(byte[]), "ordinary!"];
        yield return [typeof(byte[]), " \u00A0AQI=\t"];
        yield return [typeof(Uri), " "];
        yield return [typeof(int), "1.5"];
        yield return [typeof(uint), "1.5"];
        yield return [typeof(byte), "1.5"];
        yield return [typeof(bool[]), "true ordinary"];
        yield return [typeof(int[]), "1 ordinary"];
        yield return [typeof(byte[][]), "AQI= ordinary!"];
        yield return [typeof(byte[][]), "AQI=\u00A0AwQ="];
        yield return [typeof(byte[][]), "Z m9v"];
        yield return [typeof(Uri[]), "folder/item ##"];
    }

    public static IEnumerable<object[]> Unsupported()
    {
        foreach (Type type in new[] { typeof(char), typeof(Guid), typeof(DateOnly), typeof(TimeOnly), typeof(Half), typeof(Int128), typeof(UInt128), typeof(Version), typeof(Memory<byte>), typeof(ReadOnlyMemory<byte>), typeof(System.Numerics.BigInteger), typeof(int?), typeof(DayOfWeek), typeof(List<int>), typeof(char[]), typeof(int[][]) })
            yield return [type];
    }
    [TestCaseSource(nameof(BadLexicals))]
    public void Nonempty_Format_is_owned_after_collection_without_finishing(Type type, string lexical) =>
        ConversionFailure(type, lexical, typeof(FormatException));
    [TestCaseSource(nameof(Unsupported))]
    public void Unsupported_serializer_types_are_owned_InvalidCast_after_collection(Type type) =>
        ConversionFailure(type, "42", typeof(InvalidCastException));

    private static void ConversionFailure(Type type, string lexical, Type cause)
    {
        WithCulture(() =>
        {
            foreach (var edition in Editions)
            foreach (bool bytes in new[] { false, true })
            foreach (string route in Routes)
            {
                string xml = Document(lexical);
                using var text = new StringReader(xml);
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                using var actual = Open(text, stream, bytes, edition);
                using var native = XmlReader.Create(new StringReader(xml));
                Position(actual, route); Position(native, route);
                var expected = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Read(native, type, route));
                var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(actual, type, route));
                expected.InnerException!.GetType().ShouldBe(cause);
                error.InnerException!.GetType().ShouldBe(cause);
                if (cause == typeof(InvalidCastException))
                {
                    error.InnerException.Message.ShouldBe(expected.InnerException.Message);
                    error.InnerException.Message.ShouldBe($"Xml type 'List of xdt:untypedAtomic' does not support a conversion from Clr type 'String' to Clr type '{type.Name}'.");
                }
                else
                {
                    error.InnerException.Message.ShouldNotBeEmpty();
                    if (lexical.Trim().Length > 0)
                        error.InnerException.Message.ShouldNotContain(lexical.Trim(),Shouldly.Case.Sensitive);
                }
                Diagnostic(xml, native, expected, error, $"Content cannot be converted to the type {type}.");
                error.SourceUri.ShouldBeNull();
                EqualCursor(xml, native, actual);
                actual.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
                actual.LocalName.ShouldBe("value");
                actual.ReadEndElement(); native.ReadEndElement();
                EqualCursor(xml, native, actual);
                actual.LocalName.ShouldBe("after");
            }
        });
    }

    public static IEnumerable<object[]> Overflows()
    {
        yield return [typeof(byte), "256"];
        yield return [typeof(byte), "-1"];
        yield return [typeof(byte), "2147483648"];
        yield return [typeof(sbyte), "128"];
        yield return [typeof(sbyte), "-129"];
        yield return [typeof(sbyte), "-2147483649"];
        yield return [typeof(short), "32768"];
        yield return [typeof(short), "-32769"];
        yield return [typeof(short), "2147483648"];
        yield return [typeof(ushort), "65536"];
        yield return [typeof(ushort), "-1"];
        yield return [typeof(ushort), "2147483648"];
        yield return [typeof(int), "2147483648"];
        yield return [typeof(uint), "4294967296"];
        yield return [typeof(uint), "-1"];
        yield return [typeof(uint), "9223372036854775808"];
        yield return [typeof(long), "9223372036854775808"];
        yield return [typeof(ulong), "18446744073709551616"];
        yield return [typeof(ulong), "-0.1"];
        yield return [typeof(ulong), "18446744073709551615.1"];
        yield return [typeof(ulong), "79228162514264337593543950336"];
        yield return [typeof(decimal), "79228162514264337593543950336"];
        yield return [typeof(TimeSpan), " P2147483648D "];
        yield return [typeof(TimeSpan), "P2147483647D"];
        yield return [typeof(TimeSpan[]), "PT1S P2147483648D"];
        yield return [typeof(TimeSpan[]), "PT1S P2147483647D"];
        yield return [typeof(ushort[]), "1 65536"];
        yield return [typeof(ulong[]), "1 -0.1"];
    }
    [TestCaseSource(nameof(Overflows))]
    public void Wider_signed_parse_and_narrowing_overflows_remain_raw_at_the_end_cursor(Type type, string lexical)
    {
        WithCulture(() =>
        {
            foreach (var edition in Editions)
            foreach (bool bytes in new[] { false, true })
            foreach (string route in Routes)
            {
                string xml = Document(lexical);
                using var text = new StringReader(xml);
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                using var actual = Open(text, stream, bytes, edition);
                using var native = XmlReader.Create(new StringReader(xml));
                Position(actual, route); Position(native, route);
                var expected = ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => Read(native, type, route));
                var error = ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => Read(actual, type, route));
                error.Message.ShouldNotBeEmpty();
                error.Message.ShouldNotContain(lexical.Trim(),Shouldly.Case.Sensitive);
                error.InnerException.ShouldBeNull();
                EqualCursor(xml, native, actual);
                actual.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
                actual.LocalName.ShouldBe("value");
                actual.ReadEndElement(); native.ReadEndElement();
                EqualCursor(xml, native, actual);
            }
        });
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Empty_elements_advance_before_raw_conversion_or_empty_value(bool explicitClose)
    {
        WithCulture(() =>
        {
            foreach (var edition in Editions)
            foreach (bool bytes in new[] { false, true })
            foreach (string route in new[] { "element", "named" })
            foreach (Type? type in Scalars().Concat(Lists()).Select(r => (Type?)r[0]).Distinct()
                .Concat(Unsupported().Select(r => (Type?)r[0])).Append(null))
            {
                string xml = explicitClose ? "<r>\n<value xmlns='urn:values'></value><after/></r>" : "<r>\n<value xmlns='urn:values'/><after/></r>";
                using var text = new StringReader(xml);
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                using var actual = Open(text, stream, bytes, edition);
                using var native = XmlReader.Create(new StringReader(xml));
                Position(actual, route); Position(native, route);
                object? nativeValue = null, actualValue = null;
                var expected = TestRecord.Exception(() => nativeValue = Read(native, type!, route));
                var error = TestRecord.Exception(() => actualValue = Read(actual, type!, route));
                if (type == typeof(string) || type == typeof(object))
                {
                    expected.ShouldBeNull(); error.ShouldBeNull();
                    EqualValue(string.Empty, nativeValue!); EqualValue(string.Empty, actualValue!);
                }
                else if (type == typeof(Uri))
                {
                    expected.ShouldBeNull(); error.ShouldBeNull();
                    EqualValue(new Uri("", UriKind.Relative), nativeValue!); EqualValue(new Uri("", UriKind.Relative), actualValue!);
                }
                else if (type is not null && (type.IsArray && !Unsupported().Any(r => (Type)r[0] == type)
                    || type == typeof(IEnumerable) || type == typeof(ICollection) || type == typeof(IList)))
                {
                    expected.ShouldBeNull(); error.ShouldBeNull();
                    object empty = type == typeof(IEnumerable) || type == typeof(ICollection) || type == typeof(IList)
                        ? new List<string>() : Array.CreateInstance(type.GetElementType()!, 0);
                    EqualValue(empty, nativeValue!); EqualValue(empty, actualValue!);
                }
                else
                {
                    expected.ShouldNotBeNull(); error.ShouldNotBeNull();
                    error.GetType().ShouldBe(type is null ? typeof(ArgumentNullException) : Unsupported().Any(r => (Type)r[0] == type) ? typeof(InvalidCastException) : typeof(FormatException));
                    error.GetType().ShouldBe(expected.GetType());
                    if (error is ArgumentNullException or InvalidCastException)
                        error.Message.ShouldBe(expected.Message);
                    else
                        error.Message.ShouldNotBeEmpty();
                    error.InnerException.ShouldBeNull();
                }
                EqualCursor(xml, native, actual);
                actual.NodeType.ShouldBe(CoreXmlNodeType.Element);
                actual.LocalName.ShouldBe("after");
            }
        });
    }

    [Test]
    public void Null_target_is_checked_after_nonempty_content_collection()
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string route in Routes)
        {
            string xml = Document("ordinary");
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            var expected = ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Read(native, null!, route));
            var error = ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Read(actual, null!, route));
            error.ParamName.ShouldBe("destinationType"); error.Message.ShouldBe(expected.Message);
            EqualCursor(xml, native, actual);
            actual.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            actual.ReadEndElement(); native.ReadEndElement(); EqualCursor(xml, native, actual);
        }
    }

    [Test]
    public void Generic_attribute_and_empty_end_content_keep_their_cursor_and_wrapper()
    {
        WithCulture(() =>
        {
            foreach (var edition in Editions)
            foreach (bool bytes in new[] { false, true })
            foreach (bool attribute in new[] { false, true })
            foreach (bool empty in new[] { false, true })
            {
                string xml = empty ? "<r><value xmlns='urn:values' a=''></value><after/></r>"
                    : "<r><value xmlns='urn:values' a='17'>17</value><after/></r>";
                using var text = new StringReader(xml);
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                using var actual = Open(text, stream, bytes, edition);
                using var native = XmlReader.Create(new StringReader(xml));
                Position(actual, "element"); Position(native, "element");
                if (attribute) { actual.MoveToAttribute("a").ShouldBeTrue(); native.MoveToAttribute("a").ShouldBeTrue(); }
                else { actual.Read().ShouldBeTrue(); native.Read().ShouldBeTrue(); }
                if (empty)
                {
                    var expected = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Read(native, typeof(int), "content"));
                    var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(actual, typeof(int), "content"));
                    expected.InnerException.ShouldBeOfType<FormatException>(); error.InnerException.ShouldBeOfType<FormatException>();
                    Diagnostic(xml, native, expected, error, "Content cannot be converted to the type System.Int32.");
                }
                else
                {
                    EqualValue(17, Read(native, typeof(int), "content")); EqualValue(17, Read(actual, typeof(int), "content"));
                }
                EqualCursor(xml, native, actual);
                actual.NodeType.ShouldBe(attribute ? CoreXmlNodeType.Attribute : CoreXmlNodeType.EndElement);
            }
        });
    }

    [Test]
    public void Subtree_generic_nonempty_dispatch_reaches_the_owned_parent_not_a_native_converter()
    {
        // dotnet/runtime b82454cad0aaaae3db2cf18fbf2cccc36e201ccc XmlSubtreeReader.cs
        // SHA256 15e8035f7112f125773bb3b30d6c0f78713b669a232b2f6f2fdab76019806f7a:
        // ReadContentAs delegates to reader.ReadContentAs; its catch marks the subtree Error.
        // Inherited XmlReader.ReadElementContentAs (530-547) calls that virtual method for
        // nonempty content; merely being a framework subtree does not select native conversion.
        WithCulture(() =>
        {
            foreach (var edition in Editions)
            foreach (bool bytes in new[] { false, true })
            foreach (string route in Routes)
            foreach (Type type in new[] { typeof(int), typeof(Guid) })
            {
                string xml = Document("ordinary");
                using var text = new StringReader(xml);
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                using var actual = Open(text, stream, bytes, edition);
                using var native = XmlReader.Create(new StringReader(xml));
                Position(actual, "element"); Position(native, "element");
                using var subtree = actual.ReadSubtree(); using var nativeSubtree = native.ReadSubtree();
                subtree.Read().ShouldBeTrue(); nativeSubtree.Read().ShouldBeTrue();
                if (string.Equals(route, "content", StringComparison.Ordinal)) { subtree.Read().ShouldBeTrue(); nativeSubtree.Read().ShouldBeTrue(); }
                var expected = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Read(nativeSubtree, type, route));
                var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(subtree, type, route));
                error.InnerException!.GetType().ShouldBe(type == typeof(int) ? typeof(FormatException) : typeof(InvalidCastException));
                error.InnerException.GetType().ShouldBe(expected.InnerException!.GetType());
                Diagnostic(xml, native, expected, error, $"Content cannot be converted to the type {type}.");
                EqualCursor(xml, native, actual);
                nativeSubtree.ReadState.ShouldBe(ReadState.Error); subtree.ReadState.ShouldBe(CoreXmlReadState.Error);
                actual.ReadState.ShouldBe(CoreXmlReadState.Interactive);
                actual.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            }
        });
    }

    [Test]
    public void Legal_mixed_text_collection_concatenates_before_generic_conversion()
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string route in Routes)
        {
            string xml = Document("4<!--ordinary--><?join data?><![CDATA[2]]> 7");
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            EqualValue(new[] { 42, 7 }, Read(native, typeof(int[]), route));
            EqualValue(new[] { 42, 7 }, Read(actual, typeof(int[]), route));
            EqualCursor(xml, native, actual);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Subtree_empty_elements_keep_the_base_raw_conversion_after_advancing(bool explicitClose)
    {
        // Unlike the nonempty branch above, XmlReader.cs 538-539 converts empty text
        // without calling the virtual ReadContentAs override on the subtree or parent.
        WithCulture(() =>
        {
            foreach (var edition in Editions)
            foreach (bool bytes in new[] { false, true })
            foreach (string route in new[] { "element", "named" })
            {
                string xml = explicitClose ? "<r>\n<value xmlns='urn:values'></value><after/></r>" : "<r>\n<value xmlns='urn:values'/><after/></r>";
                using var text = new StringReader(xml);
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                using var actual = Open(text, stream, bytes, edition);
                using var native = XmlReader.Create(new StringReader(xml));
                Position(actual, "element"); Position(native, "element");
                using var subtree = actual.ReadSubtree(); using var nativeSubtree = native.ReadSubtree();
                subtree.Read().ShouldBeTrue(); nativeSubtree.Read().ShouldBeTrue();
                var expected = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Read(nativeSubtree, typeof(int), route));
                var error = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Read(subtree, typeof(int), route));
                error.Message.ShouldNotBeEmpty(); error.InnerException.ShouldBeNull();
                nativeSubtree.ReadState.ShouldBe(ReadState.EndOfFile); subtree.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
                nativeSubtree.EOF.ShouldBeTrue(); subtree.EOF.ShouldBeTrue();
                EqualCursor(xml, native, actual);
                actual.NodeType.ShouldBe(explicitClose ? CoreXmlNodeType.EndElement : CoreXmlNodeType.Element);
                actual.LocalName.ShouldBe("value");
                actual.ReadState.ShouldBe(CoreXmlReadState.Interactive);
            }
        });
    }

    private static string Document(string lexical) => $"<r>\n<value xmlns='urn:values'>{lexical}</value><after/></r>";

    private static CoreXmlReader Open(TextReader text, Stream stream, bool bytes, Xml10Edition edition) =>
        bytes ? new XmlSerializerOptions { XmlEdition = edition }.CreateReader(stream)
            : new XmlSerializerOptions { XmlEdition = edition }.CreateReader(text);

    private static void Position(XmlReader reader, string route)
    {
        reader.ReadToFollowing("value", "urn:values").ShouldBeTrue();
        if (string.Equals(route, "content", StringComparison.Ordinal)) reader.Read().ShouldBeTrue();
    }

    private static object Read(XmlReader reader, Type type, string route) => route switch
    {
        "content" => reader.ReadContentAs(type, null),
        "element" => reader.ReadElementContentAs(type, null!),
        "named" => reader.ReadElementContentAs(type, null!, "value", "urn:values"),
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    private static void Position(CoreXmlReader reader, string route)
    {
        reader.ReadToFollowing("value", "urn:values").ShouldBeTrue();
        if (string.Equals(route, "content", StringComparison.Ordinal)) reader.Read().ShouldBeTrue();
    }

    private static object Read(CoreXmlReader reader, Type type, string route) => route switch
    {
        "content" => reader.ReadContentAs(type, null),
        "element" => reader.ReadElementContentAs(type, null!),
        "named" => reader.ReadElementContentAs(type, null!, "value", "urn:values"),
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    private static void EqualValue(object expected, object actual)
    {
        actual.GetType().ShouldBe(expected.GetType());
        if (expected is Array values)
        {
            var array = actual.ShouldBeAssignableTo<Array>();
            array.Rank.ShouldBe(1); array.Length.ShouldBe(values.Length);
            for (int i = 0; i < values.Length; i++) EqualValue(values.GetValue(i)!, array.GetValue(i)!);
            return;
        }
        if (expected is List<string> list)
        {
            NUnit.Framework.Assert.That(actual.ShouldBeOfType<List<string>>(), Is.EqualTo(list).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            return;
        }
        actual.ShouldBe(expected);
        if (expected is float f) BitConverter.SingleToInt32Bits((float)actual).ShouldBe(BitConverter.SingleToInt32Bits(f));
        if (expected is double d) BitConverter.DoubleToInt64Bits((double)actual).ShouldBe(BitConverter.DoubleToInt64Bits(d));
        if (expected is DateTime date) ((DateTime)actual).Kind.ShouldBe(date.Kind);
        if (expected is DateTimeOffset offset) ((DateTimeOffset)actual).Offset.ShouldBe(offset.Offset);
        if (expected is Uri uri)
        {
            ((Uri)actual).IsAbsoluteUri.ShouldBe(uri.IsAbsoluteUri);
            ((Uri)actual).OriginalString.ShouldBe(uri.OriginalString);
        }
    }

    private static (int Line, int Position) OwnedLocation(string xml, XmlReader native)
    {
        // Independent lexical anchors, as in OwnedDirectTypedReaderTests: never equate
        // candidate markup-start with native element/end-element name-start coordinates.
        var (token, offset) = native.NodeType switch
        {
            XmlNodeType.Element => ("<" + native.Name, 1),
            XmlNodeType.EndElement => ("</" + native.Name, 2),
            XmlNodeType.Attribute => (native.Name + "=", 0),
            XmlNodeType.Text => (native.Value, 0),
            _ => throw new InvalidOperationException("No lexical location oracle for " + native.NodeType)
        };
        int index = xml.IndexOf(token, StringComparison.Ordinal);
        (index >= 0).ShouldBeTrue(); xml.LastIndexOf(token, StringComparison.Ordinal).ShouldBe(index);
        int line = 1 + xml[..index].Count(c => c == '\n');
        int position = index - xml.LastIndexOf('\n', index);
        var location = native.ShouldBeAssignableTo<IXmlLineInfo>();
        location.HasLineInfo().ShouldBeTrue();
        location.LineNumber.ShouldBe(line); location.LinePosition.ShouldBe(position + offset);
        return (line, position);
    }

    private static void EqualCursor(string xml, XmlReader native, CoreXmlReader actual)
    {
        actual.NodeType.ToString().ShouldBe(native.NodeType.ToString()); actual.Name.ShouldBe(native.Name);
        actual.NamespaceURI.ShouldBe(native.NamespaceURI); actual.Depth.ShouldBe(native.Depth);
        actual.Value.ShouldBe(native.Value); actual.ReadState.ToString().ShouldBe(native.ReadState.ToString());
        actual.EOF.ShouldBe(native.EOF); actual.IsEmptyElement.ShouldBe(native.IsEmptyElement);
        var (line, position) = OwnedLocation(xml, native);
        actual.LineNumber.ShouldBe(line); actual.LinePosition.ShouldBe(position);
    }

    private static void Diagnostic(string xml, XmlReader native, XmlException expected, XmlProcessingException actual, string prefix)
    {
        var (line, position) = OwnedLocation(xml, native);
        var location = (IXmlLineInfo)native;
        expected.Message.ShouldBe(prefix + FormattableString.Invariant($" Line {location.LineNumber}, position {location.LinePosition}."));
        actual.Message.ShouldBe(prefix + FormattableString.Invariant($" Line {line}, position {position}."));
        expected.LineNumber.ShouldBe(location.LineNumber); expected.LinePosition.ShouldBe(location.LinePosition);
        actual.LineNumber.ShouldBe(line); actual.LinePosition.ShouldBe(position);
    }

    private static void WithCulture(Action action)
    {
        var culture = CultureInfo.CurrentCulture; var uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            action();
        }
        finally { CultureInfo.CurrentCulture = culture; CultureInfo.CurrentUICulture = uiCulture; }
    }
}
