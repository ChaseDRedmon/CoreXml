using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class IndependentScalarFormattingTests
{
    [Test]
    public void Fixed_width_integer_extrema_use_literal_XML_across_scalar_routes_under_unusual_culture()
    {
        UnderUnusualCulture(() =>
        {
            CheckScalar(sbyte.MinValue, "SByte", "-128");
            CheckScalar(sbyte.MaxValue, "SByte", "127");
            CheckScalar(byte.MinValue, "Byte", "0");
            CheckScalar(byte.MaxValue, "Byte", "255");
            CheckScalar(short.MinValue, "Int16", "-32768");
            CheckScalar(short.MaxValue, "Int16", "32767");
            CheckScalar(ushort.MinValue, "UInt16", "0");
            CheckScalar(ushort.MaxValue, "UInt16", "65535");
            CheckScalar(int.MinValue, "Int32", "-2147483648");
            CheckScalar(int.MaxValue, "Int32", "2147483647");
            CheckScalar(uint.MinValue, "UInt32", "0");
            CheckScalar(uint.MaxValue, "UInt32", "4294967295");
            CheckScalar(long.MinValue, "Int64", "-9223372036854775808");
            CheckScalar(long.MaxValue, "Int64", "9223372036854775807");
            CheckScalar(ulong.MinValue, "UInt64", "0");
            CheckScalar(ulong.MaxValue, "UInt64", "18446744073709551615");
        });
    }

    [Test]
    public void Boolean_values_use_lowercase_literal_XML_across_scalar_routes_under_unusual_culture()
    {
        UnderUnusualCulture(() =>
        {
            CheckScalar(false, "Boolean", "false");
            CheckScalar(true, "Boolean", "true");
        });
    }

    private static void CheckScalar<T>(T value, string root, string literal) where T : struct
    {
        CheckOutputs(value, "<" + root + ">" + literal + "</" + root + ">");
        CheckOutputs<T?>(value, "<" + root + ">" + literal + "</" + root + ">");
        CheckOutputs(new IndependentScalarMembers<T> { Attribute = value, Element = value },
            "<scalar a=\"" + literal + "\"><value>" + literal + "</value></scalar>");
        CheckOutputs(new IndependentScalarText<T> { Value = value }, "<text>" + literal + "</text>");
        // byte[] is the existing Base64 scalar contract, not an integer collection.
        if (typeof(T) == typeof(byte))
            CheckOutputs(new List<T> { value }, "<List><Item>" + literal + "</Item></List>");
        else
            CheckOutputs(new[] { value }, "<Array><Item>" + literal + "</Item></Array>");
        CheckOutputs(new Dictionary<string, T>(StringComparer.Ordinal) { ["k"] = value },
            "<Dictionary><Entry key=\"k\"><Value>" + literal + "</Value></Entry></Dictionary>");
    }

    private static void CheckOutputs<T>(T value, string expected, XmlSerializerOptions? options = null)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(expected);
        Serializer.Serialize(value, options).ShouldBe(expected);
        Serializer.Serialize(value, typeof(T), options).ShouldBe(expected);
        Serializer.SerializeToUtf8Bytes(value, options).ShouldBe(bytes);
        Serializer.SerializeToUtf8Bytes(value, typeof(T), options).ShouldBe(bytes);
        using var genericStream = new MemoryStream();
        Serializer.Serialize(genericStream, value, options);
        genericStream.CanWrite.ShouldBeTrue();
        genericStream.ToArray().ShouldBe(bytes);
        using var runtimeStream = new MemoryStream();
        Serializer.Serialize(runtimeStream, value, typeof(T), options);
        runtimeStream.CanWrite.ShouldBeTrue();
        runtimeStream.ToArray().ShouldBe(bytes);
    }
    [TestCase(int.MinValue,false,"<formatted><Number>-2147483648</Number><Flag>false</Flag><Label>plain</Label></formatted>")]
    [TestCase(int.MaxValue,true,"<formatted><Number>2147483647</Number><Flag>true</Flag><Label>plain</Label></formatted>")]
    public void Generated_Default_direct_UTF8_and_Metadata_match_ordinary_literal_XML(int number, bool flag, string expected)
    {
        UnderUnusualCulture(() =>
        {
            var value = new IndependentFormattingModel { Number = number, Flag = flag, Label = "plain" };
            var direct = IndependentFormattingDefaultContext.Default;
            var metadata = IndependentFormattingMetadataContext.Default;
            direct.IndependentFormattingModel.SerializeHandler.ShouldNotBeNull();
            metadata.IndependentFormattingModel.SerializeHandler.ShouldBeNull();
            CheckOutputs(value, expected);
            foreach (var context in new XmlSerializerContext[] { direct, metadata })
            {
                CheckOutputs(value, expected, context.Options);
                var info = (CoreXml.Serialization.Metadata.XmlTypeInfo<IndependentFormattingModel>)context.GetTypeInfo(typeof(IndependentFormattingModel))!;
                Serializer.Serialize(value, context.Options, info).ShouldBe(expected);
                Serializer.SerializeToUtf8Bytes(value, context.Options, info).ShouldBe(Encoding.UTF8.GetBytes(expected));
                using var stream = new MemoryStream();
                Serializer.Serialize(stream, value, context.Options, info);
                stream.ToArray().ShouldBe(Encoding.UTF8.GetBytes(expected));
                CoreXml.Serialization.Metadata.XmlTypeInfo untyped = info;
                Serializer.Serialize((object)value, context.Options, untyped).ShouldBe(expected);
                Serializer.SerializeToUtf8Bytes((object)value, context.Options, untyped).ShouldBe(Encoding.UTF8.GetBytes(expected));
                using var untypedStream = new MemoryStream();
                Serializer.Serialize(untypedStream, (object)value, context.Options, untyped);
                untypedStream.ToArray().ShouldBe(Encoding.UTF8.GetBytes(expected));
            }
        });
    }

    private static void UnderUnusualCulture(Action check)
    {
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "negative";
        try
        {
            CultureInfo.CurrentCulture = culture;
            check();
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}

[XmlRoot("scalar")]
public sealed class IndependentScalarMembers<T> where T : struct
{
    [XmlAttribute("a")] public T Attribute { get; set; }
    [XmlElement("value")] public T Element { get; set; }
}

[XmlRoot("text")]
public sealed class IndependentScalarText<T> where T : struct
{
    [XmlText] public T Value { get; set; }
}

[XmlRoot("formatted")]
public sealed class IndependentFormattingModel
{
    public int Number { get; set; }
    public bool Flag { get; set; }
    public string Label { get; set; } = "";
}

[XmlSerializable(typeof(IndependentFormattingModel))]
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Default)]
public partial class IndependentFormattingDefaultContext : XmlSerializerContext;

[XmlSerializable(typeof(IndependentFormattingModel))]
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class IndependentFormattingMetadataContext : XmlSerializerContext;
