using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Ordinary literal oracles from the pinned XmlConvert.cs:745-950 and Strings.resx;
// never derive expected values by serializing or calling framework XmlConvert.
public sealed class IndependentPrimitiveParsingTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Fact]
    public async Task Fixed_width_extrema_parse_across_sync_and_async_routes_under_unusual_culture()
    {
        await UnderUnusualCulture(async () =>
        {
            await CheckScalar((sbyte)-128, "SByte", "-128");
            await CheckScalar((sbyte)127, "SByte", "127");
            await CheckScalar((byte)0, "Byte", "0");
            await CheckScalar((byte)255, "Byte", "255");
            await CheckScalar((short)-32768, "Int16", "-32768");
            await CheckScalar((short)32767, "Int16", "32767");
            await CheckScalar((ushort)0, "UInt16", "0");
            await CheckScalar((ushort)65535, "UInt16", "65535");
            await CheckScalar(-2147483648, "Int32", "-2147483648");
            await CheckScalar(2147483647, "Int32", "2147483647");
            await CheckScalar(0U, "UInt32", "0");
            await CheckScalar(4294967295U, "UInt32", "4294967295");
            await CheckScalar(-9223372036854775808L, "Int64", "-9223372036854775808");
            await CheckScalar(9223372036854775807L, "Int64", "9223372036854775807");
            await CheckScalar(0UL, "UInt64", "0");
            await CheckScalar(18446744073709551615UL, "UInt64", "18446744073709551615");
        });
    }

    [Fact]
    public async Task Signed_integers_accept_leading_plus_and_surrounding_whitespace()
    {
        await UnderUnusualCulture(async () =>
        {
            await CheckScalar((sbyte)127, "SByte", " \t+127\r\n");
            await CheckScalar((short)32767, "Int16", " \t+32767\r\n");
            await CheckScalar(2147483647, "Int32", " \t+2147483647\r\n");
            await CheckScalar(9223372036854775807L, "Int64", " \t+9223372036854775807\r\n");
        });
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("1", true)]
    [InlineData("false", false)]
    [InlineData("0", false)]
    [InlineData(" \t\r\ntrue \t\r\n", true)]
    [InlineData(" \t\r\n1 \t\r\n", true)]
    [InlineData(" \t\r\nfalse \t\r\n", false)]
    [InlineData(" \t\r\n0 \t\r\n", false)]
    public Task Boolean_accepts_exact_four_values_with_XML_S(string literal, bool expected) =>
        UnderUnusualCulture(() => CheckScalar(expected, "Boolean", literal));

    [Theory]
    [InlineData("")]
    [InlineData("True")]
    [InlineData("FALSE")]
    [InlineData("yes")]
    [InlineData("2")]
    [InlineData("+1")]
    [InlineData("t rue")]
    [InlineData("\u00a0true\u00a0")]
    public async Task Boolean_invalid_ordinary_spellings_preserve_FormatException_and_message(string literal)
    {
        string xml = "<Boolean>" + literal + "</Boolean>";
        string message = "The string '" + literal + "' is not a valid Boolean value.";
        Assert.Equal(message, Assert.Throws<FormatException>(() => Serializer.Deserialize<bool>(xml)).Message);
        Assert.Equal(message, Assert.Throws<FormatException>(() => Serializer.Deserialize<IndependentScalarMembers<bool>>(
            "<scalar a='" + literal + "'><value>true</value></scalar>")).Message);
        Assert.Equal(message, Assert.Throws<FormatException>(() => Serializer.Deserialize<IndependentScalarText<bool>>(
            "<text>" + literal + "</text>")).Message);
        using var scalar = Input(xml);
        Assert.Equal(message, (await Assert.ThrowsAsync<FormatException>(() => Serializer.DeserializeAsync<bool>(scalar).AsTask())).Message);
        using var list = Input("<List><Item>" + literal + "</Item></List>");
        await using var items = Serializer.DeserializeAsyncEnumerable<bool>(list).GetAsyncEnumerator();
        Assert.Equal(message, (await Assert.ThrowsAsync<FormatException>(() => items.MoveNextAsync().AsTask())).Message);
    }

    [Theory]
    [InlineData(typeof(sbyte), "SByte", "-129", "128")]
    [InlineData(typeof(byte), "Byte", "256", "999")]
    [InlineData(typeof(short), "Int16", "-32769", "32768")]
    [InlineData(typeof(ushort), "UInt16", "65536", "99999")]
    [InlineData(typeof(int), "Int32", "-2147483649", "2147483648")]
    [InlineData(typeof(uint), "UInt32", "4294967296", "9999999999")]
    [InlineData(typeof(long), "Int64", "-9223372036854775809", "9223372036854775808")]
    [InlineData(typeof(ulong), "UInt64", "18446744073709551616", "99999999999999999999")]
    public void Fixed_width_range_errors_remain_OverflowException(Type type, string root, string first, string second)
    {
        foreach (string literal in new[] { first, second })
            Assert.Throws<OverflowException>(() => Serializer.Deserialize("<" + root + ">" + literal + "</" + root + ">", type));
    }

    [Theory]
    [InlineData(typeof(sbyte), "SByte")]
    [InlineData(typeof(byte), "Byte")]
    [InlineData(typeof(short), "Int16")]
    [InlineData(typeof(ushort), "UInt16")]
    [InlineData(typeof(int), "Int32")]
    [InlineData(typeof(uint), "UInt32")]
    [InlineData(typeof(long), "Int64")]
    [InlineData(typeof(ulong), "UInt64")]
    public void Fixed_width_invalid_ordinary_spellings_remain_FormatException(Type type, string root)
    {
        foreach (string literal in new[] { "", "one", "1.0", "1,000", "1 2" })
            Assert.Throws<FormatException>(() => Serializer.Deserialize("<" + root + ">" + literal + "</" + root + ">", type));
    }

    [Fact]
    public async Task Unsigned_integers_accept_whitespace_but_reject_either_sign_even_for_zero()
    {
        await CheckScalar((byte)255, "Byte", " \t255\r\n");
        await CheckScalar((ushort)65535, "UInt16", " \t65535\r\n");
        await CheckScalar(4294967295U, "UInt32", " \t4294967295\r\n");
        await CheckScalar(18446744073709551615UL, "UInt64", " \t18446744073709551615\r\n");
        foreach (var (type, root) in new[] { (typeof(byte), "Byte"), (typeof(ushort), "UInt16"), (typeof(uint), "UInt32"), (typeof(ulong), "UInt64") })
            foreach (string literal in new[] { "+0", "-0", "+1", "-1" })
                Assert.Throws<FormatException>(() => Serializer.Deserialize("<" + root + ">" + literal + "</" + root + ">", type));
    }

    [Fact]
    public async Task Representative_async_integer_errors_preserve_exception_types()
    {
        using var invalid = Input("<Int32>one</Int32>");
        await Assert.ThrowsAsync<FormatException>(() => Serializer.DeserializeAsync<int>(invalid).AsTask());
        using var overflow = Input("<Int32>2147483648</Int32>");
        await Assert.ThrowsAsync<OverflowException>(() => Serializer.DeserializeAsync<int>(overflow).AsTask());
        using var signedUnsigned = Input("<List><Item>+0</Item></List>");
        await using var items = Serializer.DeserializeAsyncEnumerable<uint>(signedUnsigned).GetAsyncEnumerator();
        await Assert.ThrowsAsync<FormatException>(() => items.MoveNextAsync().AsTask());
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("1", true)]
    [InlineData("false", false)]
    [InlineData("0", false)]
    [InlineData(" \t\r\ntrue \t\r\n", true)]
    [InlineData(" \t\r\nfalse \t\r\n", false)]
    [InlineData(" \t\r\n1 \t\r\n", true)]
    [InlineData(" \t\r\n0 \t\r\n", false)]
    public async Task Xsi_nil_values_use_the_same_Boolean_contract_on_scalar_member_and_list_hosts(string literal, bool isNil)
    {
        string attribute = " xmlns:xsi='" + Xsi + "' xsi:nil='" + literal + "'";
        string content = isNil ? "" : "42";
        string xml = "<Int32" + attribute + ">" + content + "</Int32>";
        int? expected = isNil ? null : 42;
        if (isNil)
        {
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<int>(xml));
            using var nonNullable = Input(xml);
            await Assert.ThrowsAsync<XmlProcessingException>(() => Serializer.DeserializeAsync<int>(nonNullable).AsTask());
        }
        Assert.Equal(expected, Serializer.Deserialize<int?>(xml));
        using var scalar = Input(xml);
        Assert.Equal(expected, await Serializer.DeserializeAsync<int?>(scalar));
        var member = Serializer.Deserialize<Record>("<record xmlns='urn:root'><Optional xmlns=''" + attribute + ">" + content + "</Optional></record>")!;
        Assert.Equal(expected, member.Optional);
        string listXml = "<List><Item" + attribute + ">" + content + "</Item></List>";
        Assert.Equal(new int?[] { expected }, Serializer.Deserialize<List<int?>>(listXml));
        using var list = Input(listXml);
        await using var items = Serializer.DeserializeAsyncEnumerable<int?>(list).GetAsyncEnumerator();
        Assert.True(await items.MoveNextAsync());
        Assert.Equal(expected, items.Current);
        Assert.False(await items.MoveNextAsync());

        // route-43's container check is distinct from the Item value-host check.
        using var container = Input("<List" + attribute + "><Item>42</Item></List>");
        await using var containerItems = Serializer.DeserializeAsyncEnumerable<int>(container).GetAsyncEnumerator();
        if (isNil)
            await Assert.ThrowsAsync<XmlProcessingException>(() => containerItems.MoveNextAsync().AsTask());
        else
        {
            Assert.True(await containerItems.MoveNextAsync());
            Assert.Equal(42, containerItems.Current);
            Assert.False(await containerItems.MoveNextAsync());
        }
    }

    [Theory]
    [InlineData("True")]
    [InlineData("yes")]
    [InlineData("2")]
    public async Task Xsi_nil_invalid_ordinary_spellings_preserve_Boolean_error_on_sync_and_async_hosts(string literal)
    {
        string attribute = " xmlns:xsi='" + Xsi + "' xsi:nil='" + literal + "'";
        string message = "The string '" + literal + "' is not a valid Boolean value.";
        string xml = "<Int32" + attribute + ">42</Int32>";
        Assert.Equal(message, Assert.Throws<FormatException>(() => Serializer.Deserialize<int?>(xml)).Message);
        Assert.Equal(message, Assert.Throws<FormatException>(() => Serializer.Deserialize<Record>(
            "<record xmlns='urn:root'><Optional xmlns=''" + attribute + ">42</Optional></record>")).Message);
        Assert.Equal(message, Assert.Throws<FormatException>(() => Serializer.Deserialize<List<int?>>(
            "<List><Item" + attribute + ">42</Item></List>")).Message);
        using var scalar = Input(xml);
        Assert.Equal(message, (await Assert.ThrowsAsync<FormatException>(() => Serializer.DeserializeAsync<int?>(scalar).AsTask())).Message);
        foreach (string listXml in new[] { "<List" + attribute + "><Item>42</Item></List>", "<List><Item" + attribute + ">42</Item></List>" })
        {
            using var list = Input(listXml);
            await using var items = Serializer.DeserializeAsyncEnumerable<int?>(list).GetAsyncEnumerator();
            Assert.Equal(message, (await Assert.ThrowsAsync<FormatException>(() => items.MoveNextAsync().AsTask())).Message);
        }
    }

    [Fact]
    public async Task Existing_generated_contexts_read_literal_integer_and_Boolean_members()
    {
        await UnderUnusualCulture(() =>
        {
            const string xml = "<formatted><Number>+2147483647</Number><Flag>1</Flag><Label>plain</Label></formatted>";
            foreach (var context in new System.Text.Xml.Serialization.XmlSerializerContext[]
                { IndependentFormattingDefaultContext.Default, IndependentFormattingMetadataContext.Default })
            {
                var value = Serializer.Deserialize<IndependentFormattingModel>(xml, context)!;
                Assert.Equal(2147483647, value.Number);
                Assert.True(value.Flag);
                Assert.Equal("plain", value.Label);
            }
            return Task.CompletedTask;
        });
    }

    private static async Task CheckScalar<T>(T expected, string root, string literal) where T : struct
    {
        string xml = "<" + root + ">" + literal + "</" + root + ">";
        Assert.Equal(expected, Serializer.Deserialize<T>(xml));
        Assert.Equal((object)expected, Serializer.Deserialize(xml, typeof(T)));
        Assert.Equal((T?)expected, Serializer.Deserialize<T?>(xml));
        Assert.Equal(expected, Serializer.Deserialize<T>(Encoding.UTF8.GetBytes(xml)));
        using var sync = Input(xml);
        Assert.Equal(expected, Serializer.Deserialize<T>(sync));
        Assert.True(sync.CanRead);
        var members = Serializer.Deserialize<IndependentScalarMembers<T>>("<scalar a='" + literal + "'><value>" + literal + "</value></scalar>")!;
        Assert.Equal(expected, members.Attribute);
        Assert.Equal(expected, members.Element);
        Assert.Equal(expected, Serializer.Deserialize<IndependentScalarText<T>>("<text>" + literal + "</text>")!.Value);
        // List<byte> is intentional: byte[] is the Base64 scalar contract.
        string listXml = "<List><Item>" + literal + "</Item></List>";
        Assert.Equal(new[] { expected }, Serializer.Deserialize<List<T>>(listXml));
        using var scalar = Input(xml);
        Assert.Equal(expected, await Serializer.DeserializeAsync<T>(scalar));
        Assert.True(scalar.CanRead);
        using var list = Input(listXml);
        await using var items = Serializer.DeserializeAsyncEnumerable<T>(list).GetAsyncEnumerator();
        Assert.True(await items.MoveNextAsync());
        Assert.Equal(expected, items.Current);
        Assert.False(await items.MoveNextAsync());
        Assert.True(list.CanRead);
    }

    private static MemoryStream Input(string xml) => new(Encoding.UTF8.GetBytes(xml));

    private static async Task UnderUnusualCulture(Func<Task> check)
    {
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "negative";
        culture.NumberFormat.PositiveSign = "positive";
        culture.NumberFormat.NumberGroupSeparator = "_";
        try
        {
            CultureInfo.CurrentCulture = culture;
            await check();
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}
