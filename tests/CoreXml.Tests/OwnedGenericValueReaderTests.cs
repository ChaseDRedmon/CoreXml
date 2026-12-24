using System.Collections;
using System.Globalization;
using System.Text;
using CoreXml;
using System.Xml;
using Xunit;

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

    [Fact]
    public void String_lists_return_independent_vectors_without_narrowing_object_arrays()
    {
        static string[] ReadStrings(string text) =>
            Assert.IsType<string[]>(ReaderContentConversion.ChangeType(text, typeof(string[])));

        Assert.NotSame(ReadStrings(""), ReadStrings(" \t\r\n"));
        var words = ReadStrings("one two");
        words[0] = "changed";
        Assert.Equal("one", ReadStrings("one two")[0]);
        var objects = Assert.IsType<object[]>(ReaderContentConversion.ChangeType("one two", typeof(object[])));
        objects[0] = 42;
        Assert.Equal(42, objects[0]);
    }

    [Theory]
    [InlineData("Zh==")]
    [InlineData("Zm9=")]
    public void Base64_list_items_follow_runtime_pad_bit_rules(string token)
    {
        using var input = new StringReader($"<value>AQ== {token}</value>");
        using var reader = new XmlSerializerOptions().CreateReader(input);
        Assert.True(reader.Read());
        if (Environment.Version.Major >= 11)
        {
            var error = Assert.Throws<XmlProcessingException>(() => reader.ReadElementContentAs(typeof(byte[][]), null!));
            Assert.IsType<FormatException>(error.InnerException);
        }
        else
        {
            var values = (byte[][])reader.ReadElementContentAs(typeof(byte[][]), null!);
            Assert.Equal(Convert.FromBase64String(token), values[1]);
        }
    }

    [Theory]
    [MemberData(nameof(Scalars))]
    [MemberData(nameof(Lists))]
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
                Assert.Equal(string.Equals(route, "content", StringComparison.Ordinal) ? "value" : "after", actual.LocalName);
                if (string.Equals(route, "content", StringComparison.Ordinal)) { actual.ReadEndElement(); native.ReadEndElement(); }
                EqualCursor(xml, native, actual);
                Assert.True(stream.CanRead);
            }
        });
    }

    [Theory]
    [InlineData("12:34:56", "time")]
    [InlineData("--02--", "month")]
    [InlineData("---15", "day")]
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
                Assert.Equal(Expected(before).GetType(), value.GetType());
                Assert.True(Equals(Expected(before), value) || Equals(Expected(after), value));
                if (value is DateTime date) Assert.Equal(DateTimeKind.Unspecified, date.Kind);
                if (value is DateTimeOffset offset)
                    Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(offset.DateTime), offset.Offset);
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

    [Theory]
    [MemberData(nameof(BadLexicals))]
    public void Nonempty_Format_is_owned_after_collection_without_finishing(Type type, string lexical) =>
        ConversionFailure(type, lexical, typeof(FormatException));

    [Theory]
    [MemberData(nameof(Unsupported))]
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
                var expected = Assert.Throws<XmlException>(() => Read(native, type, route));
                var error = Assert.Throws<XmlProcessingException>(() => Read(actual, type, route));
                Assert.Equal(cause, expected.InnerException!.GetType());
                Assert.Equal(cause, error.InnerException!.GetType());
                if (cause == typeof(InvalidCastException))
                {
                    Assert.Equal(expected.InnerException.Message, error.InnerException.Message);
                    Assert.Equal($"Xml type 'List of xdt:untypedAtomic' does not support a conversion from Clr type 'String' to Clr type '{type.Name}'.", error.InnerException.Message);
                }
                else
                {
                    Assert.NotEmpty(error.InnerException.Message);
                    if (lexical.Trim().Length > 0)
                        Assert.DoesNotContain(lexical.Trim(), error.InnerException.Message, StringComparison.Ordinal);
                }
                Diagnostic(xml, native, expected, error, $"Content cannot be converted to the type {type}.");
                Assert.Null(error.SourceUri);
                EqualCursor(xml, native, actual);
                Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType);
                Assert.Equal("value", actual.LocalName);
                actual.ReadEndElement(); native.ReadEndElement();
                EqualCursor(xml, native, actual);
                Assert.Equal("after", actual.LocalName);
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

    [Theory]
    [MemberData(nameof(Overflows))]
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
                var expected = Assert.Throws<OverflowException>(() => Read(native, type, route));
                var error = Assert.Throws<OverflowException>(() => Read(actual, type, route));
                Assert.NotEmpty(error.Message);
                Assert.DoesNotContain(lexical.Trim(), error.Message, StringComparison.Ordinal);
                Assert.Null(error.InnerException);
                EqualCursor(xml, native, actual);
                Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType);
                Assert.Equal("value", actual.LocalName);
                actual.ReadEndElement(); native.ReadEndElement();
                EqualCursor(xml, native, actual);
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
                var expected = Xunit.Record.Exception(() => nativeValue = Read(native, type!, route));
                var error = Xunit.Record.Exception(() => actualValue = Read(actual, type!, route));
                if (type == typeof(string) || type == typeof(object))
                {
                    Assert.Null(expected); Assert.Null(error);
                    EqualValue(string.Empty, nativeValue!); EqualValue(string.Empty, actualValue!);
                }
                else if (type == typeof(Uri))
                {
                    Assert.Null(expected); Assert.Null(error);
                    EqualValue(new Uri("", UriKind.Relative), nativeValue!); EqualValue(new Uri("", UriKind.Relative), actualValue!);
                }
                else if (type is not null && (type.IsArray && !Unsupported().Any(r => (Type)r[0] == type)
                    || type == typeof(IEnumerable) || type == typeof(ICollection) || type == typeof(IList)))
                {
                    Assert.Null(expected); Assert.Null(error);
                    object empty = type == typeof(IEnumerable) || type == typeof(ICollection) || type == typeof(IList)
                        ? new List<string>() : Array.CreateInstance(type.GetElementType()!, 0);
                    EqualValue(empty, nativeValue!); EqualValue(empty, actualValue!);
                }
                else
                {
                    Assert.NotNull(expected); Assert.NotNull(error);
                    Assert.Equal(type is null ? typeof(ArgumentNullException) : Unsupported().Any(r => (Type)r[0] == type) ? typeof(InvalidCastException) : typeof(FormatException), error.GetType());
                    Assert.Equal(expected.GetType(), error.GetType());
                    if (error is ArgumentNullException or InvalidCastException)
                        Assert.Equal(expected.Message, error.Message);
                    else
                        Assert.NotEmpty(error.Message);
                    Assert.Null(error.InnerException);
                }
                EqualCursor(xml, native, actual);
                Assert.Equal(CoreXmlNodeType.Element, actual.NodeType);
                Assert.Equal("after", actual.LocalName);
            }
        });
    }

    [Fact]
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
            var expected = Assert.Throws<ArgumentNullException>(() => Read(native, null!, route));
            var error = Assert.Throws<ArgumentNullException>(() => Read(actual, null!, route));
            Assert.Equal("destinationType", error.ParamName); Assert.Equal(expected.Message, error.Message);
            EqualCursor(xml, native, actual);
            Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType);
            actual.ReadEndElement(); native.ReadEndElement(); EqualCursor(xml, native, actual);
        }
    }

    [Fact]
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
                if (attribute) { Assert.True(actual.MoveToAttribute("a")); Assert.True(native.MoveToAttribute("a")); }
                else { Assert.True(actual.Read()); Assert.True(native.Read()); }
                if (empty)
                {
                    var expected = Assert.Throws<XmlException>(() => Read(native, typeof(int), "content"));
                    var error = Assert.Throws<XmlProcessingException>(() => Read(actual, typeof(int), "content"));
                    Assert.IsType<FormatException>(expected.InnerException); Assert.IsType<FormatException>(error.InnerException);
                    Diagnostic(xml, native, expected, error, "Content cannot be converted to the type System.Int32.");
                }
                else
                {
                    EqualValue(17, Read(native, typeof(int), "content")); EqualValue(17, Read(actual, typeof(int), "content"));
                }
                EqualCursor(xml, native, actual);
                Assert.Equal(attribute ? CoreXmlNodeType.Attribute : CoreXmlNodeType.EndElement, actual.NodeType);
            }
        });
    }

    [Fact]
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
                Assert.True(subtree.Read()); Assert.True(nativeSubtree.Read());
                if (string.Equals(route, "content", StringComparison.Ordinal)) { Assert.True(subtree.Read()); Assert.True(nativeSubtree.Read()); }
                var expected = Assert.Throws<XmlException>(() => Read(nativeSubtree, type, route));
                var error = Assert.Throws<XmlProcessingException>(() => Read(subtree, type, route));
                Assert.Equal(type == typeof(int) ? typeof(FormatException) : typeof(InvalidCastException), error.InnerException!.GetType());
                Assert.Equal(expected.InnerException!.GetType(), error.InnerException.GetType());
                Diagnostic(xml, native, expected, error, $"Content cannot be converted to the type {type}.");
                EqualCursor(xml, native, actual);
                Assert.Equal(ReadState.Error, nativeSubtree.ReadState); Assert.Equal(CoreXmlReadState.Error, subtree.ReadState);
                Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
                Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType);
            }
        });
    }

    [Fact]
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
                Assert.True(subtree.Read()); Assert.True(nativeSubtree.Read());
                var expected = Assert.Throws<FormatException>(() => Read(nativeSubtree, typeof(int), route));
                var error = Assert.Throws<FormatException>(() => Read(subtree, typeof(int), route));
                Assert.NotEmpty(error.Message); Assert.Null(error.InnerException);
                Assert.Equal(ReadState.EndOfFile, nativeSubtree.ReadState); Assert.Equal(CoreXmlReadState.EndOfFile, subtree.ReadState);
                Assert.True(nativeSubtree.EOF); Assert.True(subtree.EOF);
                EqualCursor(xml, native, actual);
                Assert.Equal(explicitClose ? CoreXmlNodeType.EndElement : CoreXmlNodeType.Element, actual.NodeType);
                Assert.Equal("value", actual.LocalName);
                Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
            }
        });
    }

    private static string Document(string lexical) => $"<r>\n<value xmlns='urn:values'>{lexical}</value><after/></r>";

    private static CoreXmlReader Open(TextReader text, Stream stream, bool bytes, Xml10Edition edition) =>
        bytes ? new XmlSerializerOptions { XmlEdition = edition }.CreateReader(stream)
            : new XmlSerializerOptions { XmlEdition = edition }.CreateReader(text);

    private static void Position(XmlReader reader, string route)
    {
        Assert.True(reader.ReadToFollowing("value", "urn:values"));
        if (string.Equals(route, "content", StringComparison.Ordinal)) Assert.True(reader.Read());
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
        Assert.True(reader.ReadToFollowing("value", "urn:values"));
        if (string.Equals(route, "content", StringComparison.Ordinal)) Assert.True(reader.Read());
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
        Assert.Equal(expected.GetType(), actual.GetType());
        if (expected is Array values)
        {
            var array = Assert.IsAssignableFrom<Array>(actual);
            Assert.Equal(1, array.Rank); Assert.Equal(values.Length, array.Length);
            for (int i = 0; i < values.Length; i++) EqualValue(values.GetValue(i)!, array.GetValue(i)!);
            return;
        }
        if (expected is List<string> list)
        {
            Assert.Equal<string>(list, Assert.IsType<List<string>>(actual), StringComparer.Ordinal);
            return;
        }
        Assert.Equal(expected, actual);
        if (expected is float f) Assert.Equal(BitConverter.SingleToInt32Bits(f), BitConverter.SingleToInt32Bits((float)actual));
        if (expected is double d) Assert.Equal(BitConverter.DoubleToInt64Bits(d), BitConverter.DoubleToInt64Bits((double)actual));
        if (expected is DateTime date) Assert.Equal(date.Kind, ((DateTime)actual).Kind);
        if (expected is DateTimeOffset offset) Assert.Equal(offset.Offset, ((DateTimeOffset)actual).Offset);
        if (expected is Uri uri)
        {
            Assert.Equal(uri.IsAbsoluteUri, ((Uri)actual).IsAbsoluteUri);
            Assert.Equal(uri.OriginalString, ((Uri)actual).OriginalString);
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
        Assert.True(index >= 0); Assert.Equal(index, xml.LastIndexOf(token, StringComparison.Ordinal));
        int line = 1 + xml[..index].Count(c => c == '\n');
        int position = index - xml.LastIndexOf('\n', index);
        var location = Assert.IsAssignableFrom<IXmlLineInfo>(native);
        Assert.True(location.HasLineInfo());
        Assert.Equal(line, location.LineNumber); Assert.Equal(position + offset, location.LinePosition);
        return (line, position);
    }

    private static void EqualCursor(string xml, XmlReader native, CoreXmlReader actual)
    {
        Assert.Equal(native.NodeType.ToString(), actual.NodeType.ToString()); Assert.Equal(native.Name, actual.Name);
        Assert.Equal(native.NamespaceURI, actual.NamespaceURI); Assert.Equal(native.Depth, actual.Depth);
        Assert.Equal(native.Value, actual.Value); Assert.Equal(native.ReadState.ToString(), actual.ReadState.ToString());
        Assert.Equal(native.EOF, actual.EOF); Assert.Equal(native.IsEmptyElement, actual.IsEmptyElement);
        var (line, position) = OwnedLocation(xml, native);
        Assert.Equal(line, actual.LineNumber); Assert.Equal(position, actual.LinePosition);
    }

    private static void Diagnostic(string xml, XmlReader native, XmlException expected, XmlProcessingException actual, string prefix)
    {
        var (line, position) = OwnedLocation(xml, native);
        var location = (IXmlLineInfo)native;
        Assert.Equal(prefix + FormattableString.Invariant($" Line {location.LineNumber}, position {location.LinePosition}."), expected.Message);
        Assert.Equal(prefix + FormattableString.Invariant($" Line {line}, position {position}."), actual.Message);
        Assert.Equal(location.LineNumber, expected.LineNumber); Assert.Equal(location.LinePosition, expected.LinePosition);
        Assert.Equal(line, actual.LineNumber); Assert.Equal(position, actual.LinePosition);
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
