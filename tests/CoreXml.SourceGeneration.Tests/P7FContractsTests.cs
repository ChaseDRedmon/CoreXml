using System.Globalization;
using System.IO.Pipelines;
using System.Reflection;
using System.Runtime.Loader;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests.P7FModels
{
    public sealed class CustomPrefixNamingPolicyAttribute : XmlNamingPolicyAttribute
    {
        public CustomPrefixNamingPolicyAttribute(string prefix)
            : base(new PrefixPolicy(prefix))
        {
        }

        private sealed class PrefixPolicy(string prefix) : XmlNamingPolicy
        {
            public override string ConvertName(string name) => prefix + name;
        }
    }

    [XmlNamingPolicy(XmlKnownNamingPolicy.SnakeCaseLower)]
    public sealed class NamingPrecedenceModel
    {
        public string ReleaseVersion { get; set; } = string.Empty;

        [XmlNamingPolicy(XmlKnownNamingPolicy.CamelCase)]
        public string EventName { get; set; } = string.Empty;

        [XmlNamingPolicy(XmlKnownNamingPolicy.PascalCase)]
        public string camel_input { get; set; } = string.Empty;

        [XmlElement("ExplicitName", Namespace = "urn:explicit")]
        [XmlNamingPolicy(XmlKnownNamingPolicy.KebabCaseLower)]
        public string IgnoredPolicyProp { get; set; } = string.Empty;

        [XmlAttribute("explicitAttr")]
        public int ExplicitAttr { get; set; }

        [XmlIncludeMember]
        private string _secretField = "init";

        public string ReadSecretField() => _secretField;
        public void WriteSecretField(string value) => _secretField = value;
    }

    public sealed class OptionsNamingModel
    {
        public string FirstName { get; set; } = string.Empty;
        public int TotalCount { get; set; }
    }

    public sealed class CustomPolicyReflectionModel
    {
        [CustomPrefixNamingPolicy("x_")]
        public string Label { get; set; } = string.Empty;
    }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public sealed class TypeLevelIgnoreNullModel
    {
        public int Id { get; set; }
        public string? OptionalNote { get; set; }

        [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
        public string? AlwaysWriteEvenNull { get; set; }

        [XmlIgnore]
        public string? AlwaysExcluded { get; set; } = "excluded";

        [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
        public int DefaultOmittedCount { get; set; }
    }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public sealed class TypeLevelIgnoreDefaultModel
    {
        public int Count { get; set; }
        public string? Name { get; set; }

        [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
        public int AlwaysWrittenCount { get; set; }
    }

    [XmlIgnore]
    public sealed class InvalidTypeAlwaysIgnoreModel
    {
        public int Id { get; set; }
    }

    public sealed class OptionBoxConverter<T> : XmlConverter<OptionBox<T>>
    {
        public override OptionBox<T> Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            string raw = reader.ReadElementContentAsString();
            if (raw.StartsWith("some:", StringComparison.Ordinal))
            {
                string payload = raw[5..];
                object parsed = typeof(T) == typeof(string) ? payload : typeof(T) == typeof(int) ? int.Parse(payload, System.Globalization.CultureInfo.InvariantCulture) : throw new NotSupportedException();
                return new OptionBox<T>((T)parsed, hasValue: true);
            }
            return new OptionBox<T>(default!, hasValue: false);
        }

        public override void Write(CoreXmlWriter writer, OptionBox<T> value, XmlSerializerOptions options)
        {
            writer.WriteString(value.HasValue ? "some:" + value.Value : "none");
        }
    }

    [XmlConverter(typeof(OptionBoxConverter<>))]
    public sealed class OptionBox<T>(T value, bool hasValue)
    {
        public T Value { get; } = value;
        public bool HasValue { get; } = hasValue;
    }

    public sealed class PairConverter<TKey, TVal> : XmlConverter<GenericPair<TKey, TVal>>
    {
        public override GenericPair<TKey, TVal> Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            string raw = reader.ReadElementContentAsString();
            int sep = raw.IndexOf('=', StringComparison.Ordinal);
            string left = raw[..sep];
            string right = raw[(sep + 1)..];
            TKey k = (TKey)(object)(typeof(TKey) == typeof(string) ? left : int.Parse(left, System.Globalization.CultureInfo.InvariantCulture));
            TVal v = (TVal)(object)(typeof(TVal) == typeof(int) ? int.Parse(right, System.Globalization.CultureInfo.InvariantCulture) : right);
            return new GenericPair<TKey, TVal>(k, v);
        }

        public override void Write(CoreXmlWriter writer, GenericPair<TKey, TVal> value, XmlSerializerOptions options) =>
            writer.WriteString($"{value.Key}={value.Val}");
    }

    public sealed class GenericPair<TKey, TVal>(TKey key, TVal val)
    {
        public TKey Key { get; } = key;
        public TVal Val { get; } = val;
    }

    [XmlConverter(typeof(ConverterFamily<>.NumberConverter<>))]
    public readonly record struct TaggedNumber<TBase, TItem>(int Value);

    public static class Numbers<T>
    {
        public interface ITag { }
        public readonly record struct Entry(int Value);
    }

    public static class ConverterFamily<TBase> where TBase : class
    {
        public interface ITag { }
        public interface ITag<T> { }

        public sealed class NumberConverter<TItem> : XmlConverter<TaggedNumber<TBase, TItem>>
            where TItem : TBase, ITag, ITag<TItem>, Numbers<TItem>.ITag
        {
            public override TaggedNumber<TBase, TItem> Read(CoreXmlReader reader, XmlSerializerOptions options) =>
                new(reader.ReadElementContentAsInt());

            public override void Write(CoreXmlWriter writer, TaggedNumber<TBase, TItem> value, XmlSerializerOptions options) =>
                writer.WriteValue(value.Value);
        }

        public sealed class NumberConverter : XmlConverter<Numbers<TBase>.Entry>
        {
            public override Numbers<TBase>.Entry Read(CoreXmlReader reader, XmlSerializerOptions options) =>
                new(reader.ReadElementContentAsInt());

            public override void Write(CoreXmlWriter writer, Numbers<TBase>.Entry value, XmlSerializerOptions options) =>
                writer.WriteValue(value.Value);
        }
    }

    public sealed class NumberTag : ConverterFamily<object>.ITag, ConverterFamily<object>.ITag<NumberTag>, Numbers<NumberTag>.ITag { }

    public sealed class NestedConverterHost
    {
        [XmlConverter(typeof(ConverterFamily<>.NumberConverter))]
        public Numbers<string>.Entry? Number { get; set; }
    }

    public sealed class OverrideOptionIntConverter : XmlConverter<OptionBox<int>>
    {
        public override OptionBox<int> Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            string raw = reader.ReadElementContentAsString();
            return new OptionBox<int>(int.Parse(raw[9..], System.Globalization.CultureInfo.InvariantCulture), hasValue: true);
        }

        public override void Write(CoreXmlWriter writer, OptionBox<int> value, XmlSerializerOptions options) =>
            writer.WriteString("override:" + value.Value);
    }

    public sealed class MemberOptionIntConverter : XmlConverter<OptionBox<int>>
    {
        public override OptionBox<int> Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            string raw = reader.ReadElementContentAsString();
            return new OptionBox<int>(int.Parse(raw[7..], System.Globalization.CultureInfo.InvariantCulture), hasValue: true);
        }

        public override void Write(CoreXmlWriter writer, OptionBox<int> value, XmlSerializerOptions options) =>
            writer.WriteString("member:" + value.Value);
    }

    public sealed class ConverterHostModel
    {
        public OptionBox<int>? TypeAttrBox { get; set; }

        [XmlConverter(typeof(MemberOptionIntConverter))]
        public OptionBox<int>? MemberAttrBox { get; set; }

        [XmlConverter(typeof(PairConverter<,>))]
        public GenericPair<string, int>? OpenGenericMemberPair { get; set; }
    }

    public sealed class ReadOnlySetModel
    {
        public IReadOnlySet<string>? Tags { get; set; }
        public IReadOnlySet<int>? Codes { get; set; }
    }

    public sealed class ReadOnlyDictExtensionModel
    {
        public int Id { get; set; }

        [XmlExtensionData]
        public IReadOnlyDictionary<string, object?>? Extra { get; set; }
    }

    public sealed class PreSeededReadOnlyDictExtensionModel
    {
        public int Id { get; set; }

        [XmlExtensionData]
        public IReadOnlyDictionary<string, string?> Extra { get; set; } = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["KeepMe"] = "seed-keep",
            ["ReplaceMe"] = "seed-old"
        };
    }

    public sealed class XElementDomExtensionModel
    {
        [XmlAttribute("id")]
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        [XmlExtensionData]
        public XElement? Overflow { get; set; }
    }

    public sealed class XElementListExtensionModel
    {
        public int Id { get; set; }

        [XmlExtensionData]
        public IReadOnlyList<XElement>? ExtraElements { get; set; }
    }

    public sealed class XNameDictExtensionModel
    {
        public int Id { get; set; }

        [XmlExtensionData]
        public IReadOnlyDictionary<XName, XElement>? ExtraByName { get; set; }
    }

    [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
    public sealed class ExtensionConflictDisallowModel
    {
        public int Id { get; set; }

        [XmlExtensionData]
        public IReadOnlyDictionary<string, object?>? Extra { get; set; }
    }

    [XmlConverter(typeof(ConvertedStatusConverter))]
    public enum ConvertedStatus { Draft, Active }

    public sealed class ConvertedStatusConverter : XmlConverter<ConvertedStatus>
    {
        public override ConvertedStatus Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            string s = reader.ReadElementContentAsString();
            return string.Equals(s, "ACTIVE", StringComparison.Ordinal) ? ConvertedStatus.Active : ConvertedStatus.Draft;
        }

        public override void Write(CoreXmlWriter writer, ConvertedStatus value, XmlSerializerOptions options)
            => writer.WriteString(value == ConvertedStatus.Active ? "ACTIVE" : "DRAFT");
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    [XmlConverter(typeof(ConvertedPointConverter))]
    public readonly struct ConvertedPoint(int x, int y)
    {
        public int X { get; } = x;
        public int Y { get; } = y;
    }

    public sealed class ConvertedPointConverter : XmlConverter<ConvertedPoint>
    {
        public override ConvertedPoint Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            string[] parts = reader.ReadElementContentAsString().Split(',');
            return new ConvertedPoint(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
        }

        public override void Write(CoreXmlWriter writer, ConvertedPoint value, XmlSerializerOptions options)
            => writer.WriteString(string.Create(CultureInfo.InvariantCulture, $"{value.X},{value.Y}"));
    }

    [XmlConverter(typeof(ConvertedMoneyConverter))]
    public sealed record ConvertedMoney(decimal Amount);

    public sealed class ConvertedMoneyConverter : XmlConverter<ConvertedMoney>
    {
        public override ConvertedMoney? Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            string s = reader.ReadElementContentAsString();
            return new ConvertedMoney(decimal.Parse(s.TrimStart('$'), CultureInfo.InvariantCulture));
        }

        public override void Write(CoreXmlWriter writer, ConvertedMoney value, XmlSerializerOptions options)
            => writer.WriteString(string.Create(CultureInfo.InvariantCulture, $"${value.Amount}"));
    }

    public sealed class NestedConvertedMembersHost
    {
        public ConvertedStatus? Status { get; set; }
        public ConvertedPoint? Point { get; set; }
        public List<ConvertedStatus>? History { get; set; }
        public ConvertedMoney? Price { get; set; }
    }

    [XmlDerivedType(typeof(DerivedNamedModel), "derived")]
    public abstract class BaseNamedModel
    {
        public string BaseLabel { get; set; } = string.Empty;
    }

    public sealed class DerivedNamedModel : BaseNamedModel
    {
        public string DerivedLabel { get; set; } = string.Empty;
    }

    public sealed class CustomResolverNestedChild
    {
        public int Value { get; set; }
    }

    public sealed class CustomResolverNestedParent
    {
        public CustomResolverNestedChild? Child { get; set; }
    }

    public sealed class CustomResolverChildConverter : XmlConverter<CustomResolverNestedChild>
    {
        public override CustomResolverNestedChild Read(CoreXmlReader reader, XmlSerializerOptions options)
            => new() { Value = int.Parse(reader.ReadElementContentAsString().Replace("custom:", "", StringComparison.Ordinal), CultureInfo.InvariantCulture) };

        public override void Write(CoreXmlWriter writer, CustomResolverNestedChild value, XmlSerializerOptions options)
            => writer.WriteString(string.Create(CultureInfo.InvariantCulture, $"custom:{value.Value}"));
    }

    public sealed class CustomIntListConverter : XmlConverter<List<int>>
    {
        public override List<int> Read(CoreXmlReader reader, XmlSerializerOptions options)
            => reader.ReadElementContentAsString().Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToList();

        public override void Write(CoreXmlWriter writer, List<int> value, XmlSerializerOptions options)
            => writer.WriteString(string.Join(",", value));
    }

    [XmlSourceGenerationOptions(PropertyNamingPolicy = XmlKnownNamingPolicy.KebabCaseLower)]
    [XmlSerializable(typeof(OptionsNamingModel))]
    [XmlSerializable(typeof(NamingPrecedenceModel))]
    [XmlSerializable(typeof(BaseNamedModel))]
    public partial class P7FNamingContext : XmlSerializerContext;

    [XmlSerializable(typeof(TypeLevelIgnoreNullModel))]
    [XmlSerializable(typeof(TypeLevelIgnoreDefaultModel))]
    [XmlSerializable(typeof(OptionBox<int>), TypeInfoPropertyName = "OptionBoxInt")]
    [XmlSerializable(typeof(ConverterHostModel))]
    [XmlSerializable(typeof(TaggedNumber<object, NumberTag>), TypeInfoPropertyName = "TaggedNumber")]
    [XmlSerializable(typeof(NestedConverterHost))]
    [XmlSerializable(typeof(NestedConvertedMembersHost))]
    [XmlSerializable(typeof(ReadOnlySetModel))]
    [XmlSerializable(typeof(ReadOnlyDictExtensionModel))]
    [XmlSerializable(typeof(PreSeededReadOnlyDictExtensionModel))]
    [XmlSerializable(typeof(XElementDomExtensionModel))]
    [XmlSerializable(typeof(XElementListExtensionModel))]
    [XmlSerializable(typeof(XNameDictExtensionModel))]
    public partial class P7FContractsContext : XmlSerializerContext;
}

namespace CoreXml.Tests
{
    using CoreXml.Tests.P7FModels;

    public sealed partial class P7FContractsTests
    {
        [Test]
        public void PascalCase_NamingPolicy_And_TypeMember_Precedence_Reflection_And_SourceGen()
        {
            XmlNamingPolicy.PascalCase.ShouldBeSameAs(XmlNamingPolicy.PascalCase);
            XmlNamingPolicy.PascalCase.ConvertName("pascalCase").ShouldBe("PascalCase");
            XmlNamingPolicy.PascalCase.ConvertName("XMLHttpRequest").ShouldBe("XmlHttpRequest");
            XmlNamingPolicy.PascalCase.ConvertName("hello world").ShouldBe("HelloWorld");
            XmlNamingPolicy.PascalCase.ConvertName("foo_bar").ShouldBe("Foo_Bar");
            XmlNamingPolicy.PascalCase.ConvertName("a1b").ShouldBe("A1b");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlNamingPolicy.PascalCase.ConvertName(null!));
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlNamingPolicyAttribute(XmlKnownNamingPolicy.Unspecified));

            var reflOpts = new XmlSerializerOptions { PropertyNamingPolicy = XmlNamingPolicy.KebabCaseLower };
            var optModel = new OptionsNamingModel { FirstName = "Ada", TotalCount = 9 };
            string reflOptXml = XmlSerializer.Serialize(optModel, reflOpts);
            string genOptXml = XmlSerializer.Serialize(optModel, P7FNamingContext.Default);
            genOptXml.ShouldBe(reflOptXml);
            genOptXml.ShouldContain("<first-name>Ada</first-name>",Shouldly.Case.Sensitive);
            genOptXml.ShouldContain("<total-count>9</total-count>",Shouldly.Case.Sensitive);
            var genOptBack = XmlSerializer.Deserialize<OptionsNamingModel>(genOptXml, P7FNamingContext.Default)!;
            genOptBack.FirstName.ShouldBe("Ada");
            genOptBack.TotalCount.ShouldBe(9);

            var prec = new NamingPrecedenceModel
            {
                ReleaseVersion = "11.0",
                EventName = "launch",
                camel_input = "val",
                IgnoredPolicyProp = "exp",
                ExplicitAttr = 42
            };
            prec.WriteSecretField("hidden");
            string reflPrecXml = XmlSerializer.Serialize(prec, reflOpts);
            string genPrecXml = XmlSerializer.Serialize(prec, P7FNamingContext.Default);
            genPrecXml.ShouldBe(reflPrecXml);
            genPrecXml.ShouldContain("explicitAttr=\"42\"",Shouldly.Case.Sensitive);
            genPrecXml.ShouldContain("<release_version>11.0</release_version>",Shouldly.Case.Sensitive);
            genPrecXml.ShouldContain("<eventName>launch</eventName>",Shouldly.Case.Sensitive);
            genPrecXml.ShouldContain("<Camel_Input>val</Camel_Input>",Shouldly.Case.Sensitive);
            genPrecXml.ShouldContain("<ExplicitName xmlns=\"urn:explicit\">exp</ExplicitName>",Shouldly.Case.Sensitive);
            genPrecXml.ShouldContain("<_secret_field>hidden</_secret_field>",Shouldly.Case.Sensitive);

            var precBack = XmlSerializer.Deserialize<NamingPrecedenceModel>(genPrecXml, P7FNamingContext.Default)!;
            precBack.ReleaseVersion.ShouldBe("11.0");
            precBack.EventName.ShouldBe("launch");
            precBack.camel_input.ShouldBe("val");
            precBack.IgnoredPolicyProp.ShouldBe("exp");
            precBack.ExplicitAttr.ShouldBe(42);
            precBack.ReadSecretField().ShouldBe("hidden");

            // Reflection supports custom XmlNamingPolicyAttribute subclasses
            var custom = new CustomPolicyReflectionModel { Label = "hi" };
            string customXml = XmlSerializer.Serialize(custom);
            customXml.ShouldContain("<x_Label>hi</x_Label>",Shouldly.Case.Sensitive);
            XmlSerializer.Deserialize<CustomPolicyReflectionModel>(customXml)!.Label.ShouldBe("hi");
        }

        [Test]
        public void TypeLevel_XmlIgnore_And_Member_Overrides_Reflection_And_SourceGen()
        {
            var m = new TypeLevelIgnoreNullModel
            {
                Id = 0,
                OptionalNote = null,
                AlwaysWriteEvenNull = null,
                AlwaysExcluded = "secret",
                DefaultOmittedCount = 0
            };
            string reflXml = XmlSerializer.Serialize(m);
            string genXml = XmlSerializer.Serialize(m, P7FContractsContext.Default);
            genXml.ShouldBe(reflXml);
            genXml.ShouldContain("<Id>0</Id>",Shouldly.Case.Sensitive);
            genXml.ShouldNotContain("OptionalNote",Shouldly.Case.Sensitive);
            genXml.ShouldContain("<AlwaysWriteEvenNull",Shouldly.Case.Sensitive);
            genXml.ShouldNotContain("AlwaysExcluded",Shouldly.Case.Sensitive);
            genXml.ShouldNotContain("DefaultOmittedCount",Shouldly.Case.Sensitive);

            var mDef = new TypeLevelIgnoreDefaultModel { Count = 0, Name = null, AlwaysWrittenCount = 0 };
            string reflDefXml = XmlSerializer.Serialize(mDef);
            string genDefXml = XmlSerializer.Serialize(mDef, P7FContractsContext.Default);
            genDefXml.ShouldBe(reflDefXml);
            genDefXml.ShouldNotContain("<Count>",Shouldly.Case.Sensitive);
            genDefXml.ShouldNotContain("<Name",Shouldly.Case.Sensitive);
            genDefXml.ShouldContain("<AlwaysWrittenCount>0</AlwaysWrittenCount>",Shouldly.Case.Sensitive);

            // Type-level [XmlIgnore(Condition = Always)] is invalid
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(new InvalidTypeAlwaysIgnoreModel()));
        }

        [Test]
        public void OpenGeneric_XmlConverterAttribute_And_Precedence_Reflection_And_SourceGen()
        {
            // Direct root closed generic with open generic [XmlConverter(typeof(OptionBoxConverter<>))]
            var box = new OptionBox<int>(42, hasValue: true);
            string reflBox = XmlSerializer.Serialize(box);
            string genBox = XmlSerializer.Serialize(box, P7FContractsContext.Default);
            genBox.ShouldBe(reflBox);
            genBox.ShouldBe("<OptionBox>some:42</OptionBox>");
            var genBoxBack = XmlSerializer.Deserialize<OptionBox<int>>(genBox, P7FContractsContext.Default)!;
            genBoxBack.HasValue.ShouldBeTrue();
            genBoxBack.Value.ShouldBe(42);

            // Host with type-level open generic converter, member-level override, and multi-arity open generic member converter
            var host = new ConverterHostModel
            {
                TypeAttrBox = new OptionBox<int>(7, true),
                MemberAttrBox = new OptionBox<int>(8, true),
                OpenGenericMemberPair = new GenericPair<string, int>("score", 100)
            };
            string reflHost = XmlSerializer.Serialize(host);
            string genHost = XmlSerializer.Serialize(host, P7FContractsContext.Default);
            genHost.ShouldBe(reflHost);
            genHost.ShouldContain("<TypeAttrBox>some:7</TypeAttrBox>",Shouldly.Case.Sensitive);
            genHost.ShouldContain("<MemberAttrBox>member:8</MemberAttrBox>",Shouldly.Case.Sensitive);
            genHost.ShouldContain("<OpenGenericMemberPair>score=100</OpenGenericMemberPair>",Shouldly.Case.Sensitive);
            var hostBack = XmlSerializer.Deserialize<ConverterHostModel>(genHost, P7FContractsContext.Default)!;
            hostBack.TypeAttrBox!.Value.ShouldBe(7);
            hostBack.MemberAttrBox!.Value.ShouldBe(8);
            hostBack.OpenGenericMemberPair!.Key.ShouldBe("score");
            hostBack.OpenGenericMemberPair!.Val.ShouldBe(100);

            // Precedence: Member [XmlConverter] > Options.Converters > Type [XmlConverter]
            var overrideOpts = new XmlSerializerOptions();
            overrideOpts.Converters.Add(new OverrideOptionIntConverter());
            string precXml = XmlSerializer.Serialize(host, overrideOpts);
            precXml.ShouldContain("<TypeAttrBox>override:7</TypeAttrBox>",Shouldly.Case.Sensitive);
            precXml.ShouldContain("<MemberAttrBox>member:8</MemberAttrBox>",Shouldly.Case.Sensitive);
            var precBack = XmlSerializer.Deserialize<ConverterHostModel>(precXml, overrideOpts)!;
            precBack.TypeAttrBox!.Value.ShouldBe(7);
            precBack.MemberAttrBox!.Value.ShouldBe(8);
        }

        [Test]
        public void OpenGeneric_Converters_Close_Containing_Types_Outer_First()
        {
            var context = P7FContractsContext.Default;
            var tagged = new TaggedNumber<object, NumberTag>(17);
            const string rootXml = "<TaggedNumber>17</TaggedNumber>";
            context.TaggedNumber.Converter.ShouldBeOfType<ConverterFamily<object>.NumberConverter<NumberTag>>();
            XmlSerializer.Serialize(tagged).ShouldBe(rootXml);
            XmlSerializer.Serialize(tagged, context).ShouldBe(rootXml);
            XmlSerializer.Deserialize<TaggedNumber<object, NumberTag>>(rootXml).ShouldBe(tagged);
            XmlSerializer.Deserialize<TaggedNumber<object, NumberTag>>(rootXml, context).ShouldBe(tagged);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(new TaggedNumber<int, int>(1)));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(new TaggedNumber<string, int>(1)));

            var host = new NestedConverterHost { Number = new Numbers<string>.Entry(23) };
            const string memberXml = "<NestedConverterHost><Number>23</Number></NestedConverterHost>";
            context.NestedConverterHost.Properties.ShouldHaveSingleItem().Converter.ShouldBeOfType<ConverterFamily<string>.NumberConverter>();
            XmlSerializer.Serialize(host).ShouldBe(memberXml);
            XmlSerializer.Serialize(host, context).ShouldBe(memberXml);
            XmlSerializer.Deserialize<NestedConverterHost>(memberXml)!.Number.ShouldBe(host.Number);
            XmlSerializer.Deserialize<NestedConverterHost>(memberXml, context)!.Number.ShouldBe(host.Number);
        }

        [Test]
        public async Task IReadOnlySet_Reflection_SourceGen_And_AsyncPipe_RoundTrip()
        {
            var model = new ReadOnlySetModel
            {
                Tags = new HashSet<string>(StringComparer.Ordinal) { "xml", "net11" },
                Codes = new HashSet<int> { 10, 20 }
            };
            string reflXml = XmlSerializer.Serialize(model);
            string genXml = XmlSerializer.Serialize(model, P7FContractsContext.Default);
            genXml.ShouldBe(reflXml);

            var reflBack = XmlSerializer.Deserialize<ReadOnlySetModel>(reflXml)!;
            var genBack = XmlSerializer.Deserialize<ReadOnlySetModel>(genXml, P7FContractsContext.Default)!;
            reflBack.Tags.ShouldBeOfType<HashSet<string>>();
            genBack.Tags.ShouldBeOfType<HashSet<string>>();
            genBack.Tags!.SetEquals(["xml", "net11"]).ShouldBeTrue();
            genBack.Codes!.SetEquals([10, 20]).ShouldBeTrue();

            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, model, P7FContractsContext.Default);
            await pipe.Writer.CompleteAsync();
            var pipeBack = await XmlSerializer.DeserializeAsync<ReadOnlySetModel>(pipe.Reader, P7FContractsContext.Default);
            await pipe.Reader.CompleteAsync();
            pipeBack.ShouldNotBeNull();
            (pipeBack!.Tags!.SetEquals(["xml", "net11"])).ShouldBeTrue();
            (pipeBack.Codes!.SetEquals([10, 20])).ShouldBeTrue();
        }

        [Test]
        public async Task ExtensionData_ReadOnlyDictionary_And_XmlDom_Preserves_Namespaces_Collisions_And_UnknownContent()
        {
            // 1. IReadOnlyDictionary<string, object?> with namespaced & nested unknown content
            const string dictXml = "<ReadOnlyDictExtensionModel><Id>5</Id><ExtraText>hello</ExtraText><ns:ExtraChild xmlns:ns=\"urn:ext\" attr=\"v\"><Inner>1</Inner></ns:ExtraChild></ReadOnlyDictExtensionModel>";
            var reflDict = XmlSerializer.Deserialize<ReadOnlyDictExtensionModel>(dictXml)!;
            var genDict = XmlSerializer.Deserialize<ReadOnlyDictExtensionModel>(dictXml, P7FContractsContext.Default)!;
            reflDict.Id.ShouldBe(5);
            genDict.Id.ShouldBe(5);
            genDict.Extra!["ExtraText"].ShouldBe("hello");
            var nestedEl = genDict.Extra["{urn:ext}ExtraChild"].ShouldBeOfType<XElement>();
            nestedEl.Attribute("attr")!.Value.ShouldBe("v");
            nestedEl.Element("Inner")!.Value.ShouldBe("1");

            string dictWritten = XmlSerializer.Serialize(genDict, P7FContractsContext.Default);
            dictWritten.ShouldBe(XmlSerializer.Serialize(reflDict));
            var dictReRead = XmlSerializer.Deserialize<ReadOnlyDictExtensionModel>(dictWritten, P7FContractsContext.Default)!;
            dictReRead.Extra!["ExtraText"].ShouldBe("hello");
            dictReRead.Extra["{urn:ext}ExtraChild"].ShouldBeOfType<XElement>().Element("Inner")!.Value.ShouldBe("1");

            // 2. Pre-populated IReadOnlyDictionary copies existing entries and replaces matching incoming keys
            const string seededXml = "<PreSeededReadOnlyDictExtensionModel><Id>3</Id><ReplaceMe>from-xml</ReplaceMe><Added>new-val</Added></PreSeededReadOnlyDictExtensionModel>";
            var seeded = XmlSerializer.Deserialize<PreSeededReadOnlyDictExtensionModel>(seededXml, P7FContractsContext.Default)!;
            seeded.Extra["KeepMe"].ShouldBe("seed-keep");
            seeded.Extra["ReplaceMe"].ShouldBe("from-xml");
            seeded.Extra["Added"].ShouldBe("new-val");

            // 3. XElement DOM container: preserves unknown attributes, namespaces, AND duplicate sibling element collisions!
            const string domXml = "<XElementDomExtensionModel id=\"9\" custom=\"a1\" p:nsAttr=\"a2\" xmlns:p=\"urn:p\"><Name>Alice</Name><Dup>first</Dup><Dup>second</Dup><p:Custom><Child>ok</Child></p:Custom></XElementDomExtensionModel>";
            var domRefl = XmlSerializer.Deserialize<XElementDomExtensionModel>(domXml)!;
            var domGen = XmlSerializer.Deserialize<XElementDomExtensionModel>(domXml, P7FContractsContext.Default)!;
            domGen.Id.ShouldBe(9);
            domGen.Name.ShouldBe("Alice");
            domGen.Overflow.ShouldNotBeNull();
            domGen.Overflow!.Attribute("custom")!.Value.ShouldBe("a1");
            domGen.Overflow.Attribute(XNamespace.Get("urn:p") + "nsAttr")!.Value.ShouldBe("a2");
            var dups = domGen.Overflow.Elements("Dup").Select(e => e.Value).ToArray();
            dups.ShouldBe(["first", "second"]);
            domGen.Overflow.Element(XNamespace.Get("urn:p") + "Custom")!.Element("Child")!.Value.ShouldBe("ok");

            string domOut = XmlSerializer.Serialize(domGen, P7FContractsContext.Default);
            domOut.ShouldBe(XmlSerializer.Serialize(domRefl));
            var domPipe = new Pipe();
            await XmlSerializer.SerializeAsync(domPipe.Writer, domGen, P7FContractsContext.Default);
            await domPipe.Writer.CompleteAsync();
            var domPipeBack = await XmlSerializer.DeserializeAsync<XElementDomExtensionModel>(domPipe.Reader, P7FContractsContext.Default);
            await domPipe.Reader.CompleteAsync();
            domPipeBack!.Overflow!.Elements("Dup").Select(e => e.Value).ToArray().ShouldBe(["first", "second"]);

            // 4. IReadOnlyList<XElement> preserves duplicate siblings & namespaces
            const string listXml = "<XElementListExtensionModel><Id>1</Id><Tag xmlns=\"urn:t\">x</Tag><Tag xmlns=\"urn:t\">y</Tag></XElementListExtensionModel>";
            var listGen = XmlSerializer.Deserialize<XElementListExtensionModel>(listXml, P7FContractsContext.Default)!;
            listGen.ExtraElements!.Count.ShouldBe(2);
            listGen.ExtraElements[0].Name.NamespaceName.ShouldBe("urn:t");
            listGen.ExtraElements.Select(e => e.Value).ToArray().ShouldBe(["x", "y"]);

            // 5. IReadOnlyDictionary<XName, XElement> preserves namespaces via XName keys
            const string xnameXml = "<XNameDictExtensionModel><Id>2</Id><Item xmlns=\"urn:one\">1</Item><Item xmlns=\"urn:two\">2</Item></XNameDictExtensionModel>";
            var xnameGen = XmlSerializer.Deserialize<XNameDictExtensionModel>(xnameXml, P7FContractsContext.Default)!;
            xnameGen.ExtraByName![XNamespace.Get("urn:one") + "Item"].Value.ShouldBe("1");
            xnameGen.ExtraByName[XNamespace.Get("urn:two") + "Item"].Value.ShouldBe("2");

            // 6. Collision against declared property on write throws InvalidOperationException
            var collidingAttr = new XElementDomExtensionModel
            {
                Id = 1,
                Name = "N",
                Overflow = new XElement("Overflow", new XAttribute("id", "99"))
            };
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(collidingAttr, P7FContractsContext.Default));

            var collidingElem = new ReadOnlyDictExtensionModel
            {
                Id = 1,
                Extra = new Dictionary<string, object?>(StringComparer.Ordinal) { ["Id"] = "99" }
            };
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(collidingElem, P7FContractsContext.Default));

            // 7. Combining [XmlExtensionData] with UnmappedMemberHandling.Disallow throws InvalidOperationException
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Deserialize<ExtensionConflictDisallowModel>("<ExtensionConflictDisallowModel><Id>1</Id></ExtensionConflictDisallowModel>"));
            var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Deserialize<ReadOnlyDictExtensionModel>("<ReadOnlyDictExtensionModel><Id>1</Id></ReadOnlyDictExtensionModel>", disallowOpts));
        }

        [Test]
        public void SourceGen_P7F_CompileTime_Diagnostics_And_ImportedPe_Verification()
        {
            var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
            var baseRefs = CoreXml.TestSupport.RoslynTestReferences.Full.ToList();
            var generator = new CoreXml.SourceGeneration.XmlSerializerGenerator();

            // Negative compile-time cases preserve healthy sibling context
            string[] badSources =
            [
                // Type-level [XmlIgnore(Condition = Always)]
                """
                using CoreXml.Serialization;
                [XmlIgnore]
                public sealed class BadModel { public int Id { get; set; } }
                [XmlSerializable(typeof(BadModel))]
                public partial class BadCtx : XmlSerializerContext;
                public sealed class GoodModel { public int Id { get; set; } }
                [XmlSerializable(typeof(GoodModel))]
                public partial class GoodCtx : XmlSerializerContext;
                """,
                // Open generic converter arity mismatch
                """
                using CoreXml;
                using CoreXml.Serialization;
                public sealed class BadConv<T1, T2> : XmlConverter<Box<T1>>
                {
                    public override Box<T1>? Read(CoreXmlReader r, XmlSerializerOptions o) => null;
                    public override void Write(CoreXmlWriter w, Box<T1> v, XmlSerializerOptions o) { }
                }
                [XmlConverter(typeof(BadConv<,>))]
                public sealed class Box<T> { public T? V { get; set; } }
                [XmlSerializable(typeof(Box<int>))]
                public partial class BadCtx : XmlSerializerContext;
                public sealed class GoodModel { public int Id { get; set; } }
                [XmlSerializable(typeof(GoodModel))]
                public partial class GoodCtx : XmlSerializerContext;
                """,
                // Multiple [XmlExtensionData] members
                """
                using System.Collections.Generic;
                using CoreXml.Serialization;
                public sealed class BadModel
                {
                    [XmlExtensionData] public IReadOnlyDictionary<string, object?>? A { get; set; }
                    [XmlExtensionData] public IReadOnlyDictionary<string, object?>? B { get; set; }
                }
                [XmlSerializable(typeof(BadModel))]
                public partial class BadCtx : XmlSerializerContext;
                public sealed class GoodModel { public int Id { get; set; } }
                [XmlSerializable(typeof(GoodModel))]
                public partial class GoodCtx : XmlSerializerContext;
                """,
                // A wildcard list is a single, distinct bucket; reject duplicate slots.
                """
                using System.Collections.Generic;
                using CoreXml.Nodes;
                using CoreXml.Serialization;
                public sealed class BadModel
                {
                    [XmlAnyElement] public List<XmlElementNode>? A { get; set; }
                    [XmlAnyElement] public List<XmlElementNode>? B { get; set; }
                }
                [XmlSerializable(typeof(BadModel))]
                public partial class BadCtx : XmlSerializerContext;
                public sealed class GoodModel { public int Id { get; set; } }
                [XmlSerializable(typeof(GoodModel))]
                public partial class GoodCtx : XmlSerializerContext;
                """,
                // A registered derived type cannot introduce a wildcard.
                """
                using System.Collections.Generic;
                using CoreXml.Nodes;
                using CoreXml.Serialization;
                [XmlDerivedType(typeof(Child), "child")]
                public class BadModel { public int Id { get; set; } }
                public sealed class Child : BadModel
                {
                    [XmlAnyAttribute] public List<XmlAttributeNode>? Attributes { get; set; }
                }
                [XmlSerializable(typeof(BadModel))]
                public partial class BadCtx : XmlSerializerContext;
                public sealed class GoodModel { public int Id { get; set; } }
                [XmlSerializable(typeof(GoodModel))]
                public partial class GoodCtx : XmlSerializerContext;
                """,
                // [XmlExtensionData] + [XmlUnmappedMemberHandling(Disallow)]
                """
                using System.Collections.Generic;
                using CoreXml;
                using CoreXml.Serialization;
                [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
                public sealed class BadModel
                {
                    public int Id { get; set; }
                    [XmlExtensionData] public IReadOnlyDictionary<string, object?>? Extra { get; set; }
                }
                [XmlSerializable(typeof(BadModel))]
                public partial class BadCtx : XmlSerializerContext;
                public sealed class GoodModel { public int Id { get; set; } }
                [XmlSerializable(typeof(GoodModel))]
                public partial class GoodCtx : XmlSerializerContext;
                """,
            ];

            foreach (string bad in badSources)
                AssertBadContext(bad);

            AssertBadContext("""
                using CoreXml;
                using CoreXml.Serialization;
                public static class Wrapper<T> { public interface ITag { } }
                public static class Outer<TBase> where TBase : class
                {
                    public interface ITag<T> { }
                    public sealed class Converter<TItem> : XmlConverter<Pair<TBase, TItem>>
                        where TItem : TBase, ITag<TItem>, Wrapper<TItem>.ITag
                    {
                        public override Pair<TBase, TItem>? Read(CoreXmlReader r, XmlSerializerOptions o) => null;
                        public override void Write(CoreXmlWriter w, Pair<TBase, TItem> v, XmlSerializerOptions o) { }
                    }
                }
                public sealed class WrongBase : Outer<string>.ITag<WrongBase>, Wrapper<WrongBase>.ITag { }
                public sealed class WrongParent : Outer<string>.ITag<WrongParent>, Wrapper<WrongParent>.ITag { }
                public sealed class WrongWrapper : Outer<object>.ITag<WrongWrapper>, Wrapper<int>.ITag { }
                [XmlConverter(typeof(Outer<>.Converter<>))]
                public sealed class Pair<T, U> { }
                [XmlConverter(typeof(Outer<>.Converter<>))]
                public sealed class Single<T> { }
                [XmlSerializable(typeof(Single<string>))]
                [XmlSerializable(typeof(Pair<int, int>))]
                [XmlSerializable(typeof(Pair<string, WrongBase>))]
                [XmlSerializable(typeof(Pair<object, WrongParent>))]
                [XmlSerializable(typeof(Pair<object, WrongWrapper>))]
                public partial class BadCtx : XmlSerializerContext;
                public sealed class GoodModel { public int Id { get; set; } }
                [XmlSerializable(typeof(GoodModel))]
                public partial class GoodCtx : XmlSerializerContext;
                """, "arity does not match", "'class' constraint on 'TBase'", "constraint 'string' on 'TItem'",
                "constraint 'Outer<object>.ITag<WrongParent>'", "constraint 'Wrapper<WrongWrapper>.ITag'");

            void AssertBadContext(string bad, params string[] expectedReasons)
            {
                var comp = CSharpCompilation.Create("P7FNegCheck", [CSharpSyntaxTree.ParseText(bad, parseOptions)], baseRefs,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
                GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);
                driver = driver.RunGeneratorsAndUpdateCompilation(comp, out _, out var diags);
                diags.Any(d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal)).ShouldBeTrue();
                foreach (string reason in expectedReasons)
                    diags.Any(d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal) &&
                        d.GetMessage(CultureInfo.InvariantCulture).Contains(reason, StringComparison.Ordinal)).ShouldBeTrue();
                var run = driver.GetRunResult();
                var generated = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
                generated.ShouldContain("partial class GoodCtx",Shouldly.Case.Sensitive);
                generated.ShouldNotContain("partial class BadCtx",Shouldly.Case.Sensitive);
            }

            // Imported PE metadata test across assembly boundary
            const string importedSource = """
                using System.Collections.Generic;
                using CoreXml;
                using CoreXml.Serialization;
                using System.Xml.Linq;

                namespace ImportedP7F;

                public static class Values<TKey>
                {
                    public readonly record struct Item<TValue>(int Number);
                }

                public sealed class ItemConverter<TKey, TValue> : XmlConverter<Values<TKey>.Item<TValue>>
                    where TKey : class where TValue : struct
                {
                    public override Values<TKey>.Item<TValue> Read(CoreXmlReader reader, XmlSerializerOptions options) =>
                        new(reader.ReadElementContentAsInt());
                    public override void Write(CoreXmlWriter writer, Values<TKey>.Item<TValue> value, XmlSerializerOptions options) =>
                        writer.WriteValue(value.Number);
                }

                public sealed class ImportedNumbers
                {
                    [XmlConverter(typeof(ItemConverter<,>))]
                    public Values<string>.Item<int>? Item { get; set; }
                }

                [XmlNamingPolicy(XmlKnownNamingPolicy.SnakeCaseLower)]
                [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
                public sealed class ImportedContract
                {
                    public string? DisplayName { get; set; }
                    public IReadOnlySet<string>? Labels { get; set; }
                    [XmlExtensionData]
                    public XElement? Overflow { get; set; }
                }
                """;
            const string consumerSource = """
                using System;
                using System.Collections.Generic;
                using System.Linq;
                using CoreXml;
                using CoreXml.Serialization;
                using ImportedP7F;

                namespace ConsumerP7F;

                [XmlSerializable(typeof(ImportedContract))]
                [XmlSerializable(typeof(ImportedNumbers))]
                public partial class ImportedP7FContext : XmlSerializerContext;

                public static class Runner
                {
                    public static string Run()
                    {
                        var ctx = ImportedP7FContext.Default;
                        const string xml = "<ImportedContract extra=\"1\"><display_name>Ada</display_name><labels><Item>a</Item></labels><Unknown>u</Unknown></ImportedContract>";
                        var obj = XmlSerializer.Deserialize<ImportedContract>(xml, ctx)!;
                        if (obj.DisplayName != "Ada" || obj.Labels is null || !obj.Labels.Contains("a") || obj.Overflow?.Element("Unknown")?.Value != "u")
                            throw new InvalidOperationException("Imported P7F round-trip failed");
                        var numbers = new ImportedNumbers { Item = new Values<string>.Item<int>(42) };
                        const string numbersXml = "<ImportedNumbers><Item>42</Item></ImportedNumbers>";
                        if (ctx.ImportedNumbers.Properties.Single().Converter is not ItemConverter<string, int> ||
                            XmlSerializer.Serialize(numbers, ctx) != numbersXml || XmlSerializer.Serialize(numbers) != numbersXml ||
                            XmlSerializer.Deserialize<ImportedNumbers>(numbersXml, ctx)!.Item != numbers.Item ||
                            XmlSerializer.Deserialize<ImportedNumbers>(numbersXml)!.Item != numbers.Item)
                            throw new InvalidOperationException("Imported nested target converter round-trip failed");
                        return "ok";
                    }
                }
                """;

            var importedComp = CSharpCompilation.Create("ImportedP7FAsm", [CSharpSyntaxTree.ParseText(importedSource, parseOptions)], baseRefs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            using var importedStream = new MemoryStream();
            var importedEmit = importedComp.Emit(importedStream);
            importedEmit.Success.ShouldBeTrue(string.Join("\n", importedEmit.Diagnostics));
            byte[] importedBytes = importedStream.ToArray();

            var consumerComp = CSharpCompilation.Create("ConsumerP7FAsm", [CSharpSyntaxTree.ParseText(consumerSource, parseOptions)],
                baseRefs.Concat([MetadataReference.CreateFromImage(importedBytes)]),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            GeneratorDriver peDriver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);
            peDriver.RunGeneratorsAndUpdateCompilation(consumerComp, out Compilation updatedComp, out var peDiags);
            peDiags.ShouldBeEmpty();
            using var consumerStream = new MemoryStream();
            var consumerEmit = updatedComp.Emit(consumerStream);
            consumerEmit.Success.ShouldBeTrue(string.Join("\n", consumerEmit.Diagnostics));

            var alc = new AssemblyLoadContext("P7FImportedPe", isCollectible: true);
            try
            {
                alc.LoadFromStream(new MemoryStream(importedBytes));
                Assembly asm = alc.LoadFromStream(new MemoryStream(consumerStream.ToArray()));
                asm.GetType("ConsumerP7F.Runner", throwOnError: true)!.GetMethod("Run")!.Invoke(null, null).ShouldBe("ok");
            }
            finally
            {
                alc.Unload();
            }
        }

        [Test]
        public async Task Review_Regressions_AsyncConverters_NestedTypeConverters_PolymorphicNaming_And_CustomResolver()
        {
            // 1. Async read rejects member-level [XmlConverter] and explicit root XmlTypeInfo.WithConverter
            using var memberConvStream = new MemoryStream(Encoding.UTF8.GetBytes("<ConverterHostModel><MemberAttrBox>member:5</MemberAttrBox></ConverterHostModel>"));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () =>
                await XmlSerializer.DeserializeAsync<ConverterHostModel>(memberConvStream, P7FContractsContext.Default));

            var explicitListInfo = new XmlTypeInfo<List<int>>("Nums", () => [], []).WithConverter(new CustomIntListConverter());
            using var listPipe = new MemoryStream();
            await XmlSerializer.SerializeAsync(listPipe, new List<int> { 1, 2, 3 }, new XmlSerializerOptions(), explicitListInfo);
            Encoding.UTF8.GetString(listPipe.ToArray()).ShouldBe("<Nums>1,2,3</Nums>");
            listPipe.Position = 0;
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () =>
                await XmlSerializer.DeserializeAsync(listPipe, new XmlSerializerOptions(), explicitListInfo));

            // 2. Source-gen nested enum?, struct?, List<enum>, and parameterized record with type-level [XmlConverter]
            var nestedHost = new NestedConvertedMembersHost
            {
                Status = ConvertedStatus.Active,
                Point = new ConvertedPoint(3, 4),
                History = [ConvertedStatus.Draft, ConvertedStatus.Active],
                Price = new ConvertedMoney(19.95m)
            };
            string reflNested = XmlSerializer.Serialize(nestedHost);
            string genNested = XmlSerializer.Serialize(nestedHost, P7FContractsContext.Default);
            genNested.ShouldBe(reflNested);
            genNested.ShouldContain("<Status>ACTIVE</Status>",Shouldly.Case.Sensitive);
            genNested.ShouldContain("<Point>3,4</Point>",Shouldly.Case.Sensitive);
            genNested.ShouldContain("<Item>DRAFT</Item><Item>ACTIVE</Item>",Shouldly.Case.Sensitive);
            genNested.ShouldContain("<Price>$19.95</Price>",Shouldly.Case.Sensitive);
            var genNestedBack = XmlSerializer.Deserialize<NestedConvertedMembersHost>(genNested, P7FContractsContext.Default)!;
            genNestedBack.Status.ShouldBe(ConvertedStatus.Active);
            genNestedBack.Point!.Value.X.ShouldBe(3);
            genNestedBack.Point.Value.Y.ShouldBe(4);
            genNestedBack.History.ShouldBe([ConvertedStatus.Draft, ConvertedStatus.Active]);
            genNestedBack.Price!.Amount.ShouldBe(19.95m);

            // 3. Polymorphic derived type inherits PropertyNamingPolicy in reflection & source gen
            BaseNamedModel derived = new DerivedNamedModel { BaseLabel = "b", DerivedLabel = "d" };
            var kebabOpts = new XmlSerializerOptions { PropertyNamingPolicy = XmlNamingPolicy.KebabCaseLower };
            string reflPoly = XmlSerializer.Serialize(derived, kebabOpts);
            string genPoly = XmlSerializer.Serialize(derived, P7FNamingContext.Default);
            genPoly.ShouldBe(reflPoly);
            genPoly.ShouldContain("<base-label>b</base-label>",Shouldly.Case.Sensitive);
            genPoly.ShouldContain("<derived-label>d</derived-label>",Shouldly.Case.Sensitive);

            // 4. Custom IXmlTypeInfoResolver returning XmlTypeInfo.WithConverter works on the VERY FIRST call
            var customOpts = new XmlSerializerOptions { TypeInfoResolver = new CustomNestedConverterResolver() };
            var parent = new CustomResolverNestedParent { Child = new CustomResolverNestedChild { Value = 77 } };
            string firstCall = XmlSerializer.Serialize(parent, customOpts);
            string secondCall = XmlSerializer.Serialize(parent, customOpts);
            firstCall.ShouldBe("<CustomResolverNestedParent><Child>custom:77</Child></CustomResolverNestedParent>");
            secondCall.ShouldBe(firstCall);

            // 5. XmlConverterAttribute(null!) throws ArgumentNullException
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlConverterAttribute(null!));
        }

        private sealed class CustomNestedConverterResolver : IXmlTypeInfoResolver
        {
            public XmlTypeInfo? GetTypeInfo(Type type)
            {
                if (type == typeof(CustomResolverNestedParent))
                {
                    return new XmlTypeInfo<CustomResolverNestedParent>(
                        nameof(CustomResolverNestedParent),
                        () => new CustomResolverNestedParent(),
                        [new XmlPropertyInfo("Child", typeof(CustomResolverNestedChild), static o => ((CustomResolverNestedParent)o).Child, static (o, v) => ((CustomResolverNestedParent)o).Child = (CustomResolverNestedChild?)v)]);
                }
                if (type == typeof(CustomResolverNestedChild))
                {
                    return new XmlTypeInfo<CustomResolverNestedChild>(
                        nameof(CustomResolverNestedChild),
                        null,
                        []).WithConverter(new CustomResolverChildConverter());
                }
                return null;
            }
        }
    }
}
