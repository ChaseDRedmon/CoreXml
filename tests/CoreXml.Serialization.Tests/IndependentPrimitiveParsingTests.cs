using System.Globalization;
using System.Text;
using CoreXml;
using System.Xml;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Ordinary literal oracles from the pinned XmlConvert.cs:745-950 and Strings.resx;
// never derive expected values by serializing or calling framework XmlConvert.
public sealed class IndependentPrimitiveParsingTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Test]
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

    [Test]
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
    [TestCase("true",true)]
    [TestCase("1",true)]
    [TestCase("false",false)]
    [TestCase("0",false)]
    [TestCase(" \t\r\ntrue \t\r\n",true)]
    [TestCase(" \t\r\n1 \t\r\n",true)]
    [TestCase(" \t\r\nfalse \t\r\n",false)]
    [TestCase(" \t\r\n0 \t\r\n",false)]
    public Task Boolean_accepts_exact_four_values_with_XML_S(string literal, bool expected) =>
        UnderUnusualCulture(() => CheckScalar(expected, "Boolean", literal));
    [TestCase("")]
    [TestCase("True")]
    [TestCase("FALSE")]
    [TestCase("yes")]
    [TestCase("2")]
    [TestCase("+1")]
    [TestCase("t rue")]
    [TestCase("\u00a0true\u00a0")]
    public async Task Boolean_invalid_ordinary_spellings_preserve_FormatException_and_message(string literal)
    {
        string xml = "<Boolean>" + literal + "</Boolean>";
        const string message = "The XML value is not a valid Boolean.";
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<bool>(xml)).Message.ShouldBe(message);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<IndependentScalarMembers<bool>>(
            "<scalar a='" + literal + "'><value>true</value></scalar>")).Message.ShouldBe(message);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<IndependentScalarText<bool>>(
            "<text>" + literal + "</text>")).Message.ShouldBe(message);
        using var scalar = Input(xml);
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => Serializer.DeserializeAsync<bool>(scalar).AsTask())).Message.ShouldBe(message);
        using var list = Input("<List><Item>" + literal + "</Item></List>");
        await using var items = Serializer.DeserializeAsyncEnumerable<bool>(list).GetAsyncEnumerator();
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => items.MoveNextAsync().AsTask())).Message.ShouldBe(message);
    }
    [TestCase(typeof(sbyte),"SByte","-129","128")]
    [TestCase(typeof(byte),"Byte","256","999")]
    [TestCase(typeof(short),"Int16","-32769","32768")]
    [TestCase(typeof(ushort),"UInt16","65536","99999")]
    [TestCase(typeof(int),"Int32","-2147483649","2147483648")]
    [TestCase(typeof(uint),"UInt32","4294967296","9999999999")]
    [TestCase(typeof(long),"Int64","-9223372036854775809","9223372036854775808")]
    [TestCase(typeof(ulong),"UInt64","18446744073709551616","99999999999999999999")]
    public void Fixed_width_range_errors_remain_OverflowException(Type type, string root, string first, string second)
    {
        foreach (string literal in new[] { first, second })
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => Serializer.Deserialize("<" + root + ">" + literal + "</" + root + ">", type));
    }
    [TestCase(typeof(sbyte),"SByte")]
    [TestCase(typeof(byte),"Byte")]
    [TestCase(typeof(short),"Int16")]
    [TestCase(typeof(ushort),"UInt16")]
    [TestCase(typeof(int),"Int32")]
    [TestCase(typeof(uint),"UInt32")]
    [TestCase(typeof(long),"Int64")]
    [TestCase(typeof(ulong),"UInt64")]
    public void Fixed_width_invalid_ordinary_spellings_remain_FormatException(Type type, string root)
    {
        foreach (string literal in new[] { "", "one", "1.0", "1,000", "1 2" })
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize("<" + root + ">" + literal + "</" + root + ">", type));
    }

    [Test]
    public async Task Unsigned_integers_accept_whitespace_but_reject_either_sign_even_for_zero()
    {
        await CheckScalar((byte)255, "Byte", " \t255\r\n");
        await CheckScalar((ushort)65535, "UInt16", " \t65535\r\n");
        await CheckScalar(4294967295U, "UInt32", " \t4294967295\r\n");
        await CheckScalar(18446744073709551615UL, "UInt64", " \t18446744073709551615\r\n");
        foreach (var (type, root) in new[] { (typeof(byte), "Byte"), (typeof(ushort), "UInt16"), (typeof(uint), "UInt32"), (typeof(ulong), "UInt64") })
            foreach (string literal in new[] { "+0", "-0", "+1", "-1" })
                ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize("<" + root + ">" + literal + "</" + root + ">", type));
    }

    [Test]
    public async Task Representative_async_integer_errors_preserve_exception_types()
    {
        using var invalid = Input("<Int32>one</Int32>");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => Serializer.DeserializeAsync<int>(invalid).AsTask());
        using var overflow = Input("<Int32>2147483648</Int32>");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<OverflowException>(() => Serializer.DeserializeAsync<int>(overflow).AsTask());
        using var signedUnsigned = Input("<List><Item>+0</Item></List>");
        await using var items = Serializer.DeserializeAsyncEnumerable<uint>(signedUnsigned).GetAsyncEnumerator();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => items.MoveNextAsync().AsTask());
    }
    [TestCase("true",true)]
    [TestCase("1",true)]
    [TestCase("false",false)]
    [TestCase("0",false)]
    [TestCase(" \t\r\ntrue \t\r\n",true)]
    [TestCase(" \t\r\nfalse \t\r\n",false)]
    [TestCase(" \t\r\n1 \t\r\n",true)]
    [TestCase(" \t\r\n0 \t\r\n",false)]
    public async Task Xsi_nil_values_use_the_same_Boolean_contract_on_scalar_member_and_list_hosts(string literal, bool isNil)
    {
        string attribute = " xmlns:xsi='" + Xsi + "' xsi:nil='" + literal + "'";
        string content = isNil ? "" : "42";
        string xml = "<Int32" + attribute + ">" + content + "</Int32>";
        int? expected = isNil ? null : 42;
        if (isNil)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<int>(xml));
            using var nonNullable = Input(xml);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Serializer.DeserializeAsync<int>(nonNullable).AsTask());
        }
        Serializer.Deserialize<int?>(xml).ShouldBe(expected);
        using var scalar = Input(xml);
        (await Serializer.DeserializeAsync<int?>(scalar)).ShouldBe(expected);
        var member = Serializer.Deserialize<Record>("<record xmlns='urn:root'><Optional xmlns=''" + attribute + ">" + content + "</Optional></record>")!;
        member.Optional.ShouldBe(expected);
        string listXml = "<List><Item" + attribute + ">" + content + "</Item></List>";
        Serializer.Deserialize<List<int?>>(listXml).ShouldBe(new int?[] { expected });
        using var list = Input(listXml);
        await using var items = Serializer.DeserializeAsyncEnumerable<int?>(list).GetAsyncEnumerator();
        (await items.MoveNextAsync()).ShouldBeTrue();
        items.Current.ShouldBe(expected);
        (await items.MoveNextAsync()).ShouldBeFalse();

        // route-43's container check is distinct from the Item value-host check.
        using var container = Input("<List" + attribute + "><Item>42</Item></List>");
        await using var containerItems = Serializer.DeserializeAsyncEnumerable<int>(container).GetAsyncEnumerator();
        if (isNil)
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => containerItems.MoveNextAsync().AsTask());
        else
        {
            (await containerItems.MoveNextAsync()).ShouldBeTrue();
            containerItems.Current.ShouldBe(42);
            (await containerItems.MoveNextAsync()).ShouldBeFalse();
        }
    }
    [TestCase("True")]
    [TestCase("yes")]
    [TestCase("2")]
    public async Task Xsi_nil_invalid_ordinary_spellings_preserve_Boolean_error_on_sync_and_async_hosts(string literal)
    {
        string attribute = " xmlns:xsi='" + Xsi + "' xsi:nil='" + literal + "'";
        const string message = "The XML value is not a valid Boolean.";
        string xml = "<Int32" + attribute + ">42</Int32>";
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<int?>(xml)).Message.ShouldBe(message);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<Record>(
            "<record xmlns='urn:root'><Optional xmlns=''" + attribute + ">42</Optional></record>")).Message.ShouldBe(message);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<List<int?>>(
            "<List><Item" + attribute + ">42</Item></List>")).Message.ShouldBe(message);
        using var scalar = Input(xml);
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => Serializer.DeserializeAsync<int?>(scalar).AsTask())).Message.ShouldBe(message);
        foreach (string listXml in new[] { "<List" + attribute + "><Item>42</Item></List>", "<List><Item" + attribute + ">42</Item></List>" })
        {
            using var list = Input(listXml);
            await using var items = Serializer.DeserializeAsyncEnumerable<int?>(list).GetAsyncEnumerator();
            (await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => items.MoveNextAsync().AsTask())).Message.ShouldBe(message);
        }
    }

    [Test]
    public async Task Existing_generated_contexts_read_literal_integer_and_Boolean_members()
    {
        await UnderUnusualCulture(() =>
        {
            const string xml = "<formatted><Number>+2147483647</Number><Flag>1</Flag><Label>plain</Label></formatted>";
            foreach (var context in new CoreXml.Serialization.XmlSerializerContext[]
                { IndependentFormattingDefaultContext.Default, IndependentFormattingMetadataContext.Default })
            {
                var value = Serializer.Deserialize<IndependentFormattingModel>(xml, context)!;
                value.Number.ShouldBe(2147483647);
                value.Flag.ShouldBeTrue();
                value.Label.ShouldBe("plain");
            }
            return Task.CompletedTask;
        });
    }

    private static async Task CheckScalar<T>(T expected, string root, string literal) where T : struct
    {
        string xml = "<" + root + ">" + literal + "</" + root + ">";
        Serializer.Deserialize<T>(xml).ShouldBe(expected);
        Serializer.Deserialize(xml, typeof(T)).ShouldBe((object)expected);
        Serializer.Deserialize<T?>(xml).ShouldBe((T?)expected);
        Serializer.Deserialize<T>(Encoding.UTF8.GetBytes(xml)).ShouldBe(expected);
        using var sync = Input(xml);
        Serializer.Deserialize<T>(sync).ShouldBe(expected);
        sync.CanRead.ShouldBeTrue();
        var members = Serializer.Deserialize<IndependentScalarMembers<T>>("<scalar a='" + literal + "'><value>" + literal + "</value></scalar>")!;
        members.Attribute.ShouldBe(expected);
        members.Element.ShouldBe(expected);
        Serializer.Deserialize<IndependentScalarText<T>>("<text>" + literal + "</text>")!.Value.ShouldBe(expected);
        // List<byte> is intentional: byte[] is the Base64 scalar contract.
        string listXml = "<List><Item>" + literal + "</Item></List>";
        Serializer.Deserialize<List<T>>(listXml).ShouldBe(new[] { expected });
        using var scalar = Input(xml);
        (await Serializer.DeserializeAsync<T>(scalar)).ShouldBe(expected);
        scalar.CanRead.ShouldBeTrue();
        using var list = Input(listXml);
        await using var items = Serializer.DeserializeAsyncEnumerable<T>(list).GetAsyncEnumerator();
        (await items.MoveNextAsync()).ShouldBeTrue();
        items.Current.ShouldBe(expected);
        (await items.MoveNextAsync()).ShouldBeFalse();
        list.CanRead.ShouldBeTrue();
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
