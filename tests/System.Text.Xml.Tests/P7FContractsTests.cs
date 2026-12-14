using System.Globalization;
using System.IO.Pipelines;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace System.Text.Xml.Tests.P7FModels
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

namespace System.Text.Xml.Tests
{
    using System.Text.Xml.Tests.P7FModels;

    public sealed partial class P7FContractsTests
    {
        [Fact]
        public void PascalCase_NamingPolicy_And_TypeMember_Precedence_Reflection_And_SourceGen()
        {
            Assert.Same(XmlNamingPolicy.PascalCase, XmlNamingPolicy.PascalCase);
            Assert.Equal("PascalCase", XmlNamingPolicy.PascalCase.ConvertName("pascalCase"));
            Assert.Equal("XmlHttpRequest", XmlNamingPolicy.PascalCase.ConvertName("XMLHttpRequest"));
            Assert.Equal("HelloWorld", XmlNamingPolicy.PascalCase.ConvertName("hello world"));
            Assert.Equal("Foo_Bar", XmlNamingPolicy.PascalCase.ConvertName("foo_bar"));
            Assert.Equal("A1b", XmlNamingPolicy.PascalCase.ConvertName("a1b"));
            Assert.Throws<ArgumentNullException>(() => XmlNamingPolicy.PascalCase.ConvertName(null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => new XmlNamingPolicyAttribute(XmlKnownNamingPolicy.Unspecified));

            var reflOpts = new XmlSerializerOptions { PropertyNamingPolicy = XmlNamingPolicy.KebabCaseLower };
            var optModel = new OptionsNamingModel { FirstName = "Ada", TotalCount = 9 };
            string reflOptXml = XmlSerializer.Serialize(optModel, reflOpts);
            string genOptXml = XmlSerializer.Serialize(optModel, P7FNamingContext.Default);
            Assert.Equal(reflOptXml, genOptXml);
            Assert.Contains("<first-name>Ada</first-name>", genOptXml);
            Assert.Contains("<total-count>9</total-count>", genOptXml);
            var genOptBack = XmlSerializer.Deserialize<OptionsNamingModel>(genOptXml, P7FNamingContext.Default)!;
            Assert.Equal("Ada", genOptBack.FirstName);
            Assert.Equal(9, genOptBack.TotalCount);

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
            Assert.Equal(reflPrecXml, genPrecXml);
            Assert.Contains("explicitAttr=\"42\"", genPrecXml);
            Assert.Contains("<release_version>11.0</release_version>", genPrecXml);
            Assert.Contains("<eventName>launch</eventName>", genPrecXml);
            Assert.Contains("<Camel_Input>val</Camel_Input>", genPrecXml);
            Assert.Contains("<ExplicitName xmlns=\"urn:explicit\">exp</ExplicitName>", genPrecXml);
            Assert.Contains("<_secret_field>hidden</_secret_field>", genPrecXml);

            var precBack = XmlSerializer.Deserialize<NamingPrecedenceModel>(genPrecXml, P7FNamingContext.Default)!;
            Assert.Equal("11.0", precBack.ReleaseVersion);
            Assert.Equal("launch", precBack.EventName);
            Assert.Equal("val", precBack.camel_input);
            Assert.Equal("exp", precBack.IgnoredPolicyProp);
            Assert.Equal(42, precBack.ExplicitAttr);
            Assert.Equal("hidden", precBack.ReadSecretField());

            // Reflection supports custom XmlNamingPolicyAttribute subclasses
            var custom = new CustomPolicyReflectionModel { Label = "hi" };
            string customXml = XmlSerializer.Serialize(custom);
            Assert.Contains("<x_Label>hi</x_Label>", customXml);
            Assert.Equal("hi", XmlSerializer.Deserialize<CustomPolicyReflectionModel>(customXml)!.Label);
        }

        [Fact]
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
            Assert.Equal(reflXml, genXml);
            Assert.Contains("<Id>0</Id>", genXml);
            Assert.DoesNotContain("OptionalNote", genXml);
            Assert.Contains("<AlwaysWriteEvenNull", genXml);
            Assert.DoesNotContain("AlwaysExcluded", genXml);
            Assert.DoesNotContain("DefaultOmittedCount", genXml);

            var mDef = new TypeLevelIgnoreDefaultModel { Count = 0, Name = null, AlwaysWrittenCount = 0 };
            string reflDefXml = XmlSerializer.Serialize(mDef);
            string genDefXml = XmlSerializer.Serialize(mDef, P7FContractsContext.Default);
            Assert.Equal(reflDefXml, genDefXml);
            Assert.DoesNotContain("<Count>", genDefXml);
            Assert.DoesNotContain("<Name", genDefXml);
            Assert.Contains("<AlwaysWrittenCount>0</AlwaysWrittenCount>", genDefXml);

            // Type-level [XmlIgnore(Condition = Always)] is invalid
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(new InvalidTypeAlwaysIgnoreModel()));
        }

        [Fact]
        public void OpenGeneric_XmlConverterAttribute_And_Precedence_Reflection_And_SourceGen()
        {
            // Direct root closed generic with open generic [XmlConverter(typeof(OptionBoxConverter<>))]
            var box = new OptionBox<int>(42, hasValue: true);
            string reflBox = XmlSerializer.Serialize(box);
            string genBox = XmlSerializer.Serialize(box, P7FContractsContext.Default);
            Assert.Equal(reflBox, genBox);
            Assert.Equal("<OptionBox>some:42</OptionBox>", genBox);
            var genBoxBack = XmlSerializer.Deserialize<OptionBox<int>>(genBox, P7FContractsContext.Default)!;
            Assert.True(genBoxBack.HasValue);
            Assert.Equal(42, genBoxBack.Value);

            // Host with type-level open generic converter, member-level override, and multi-arity open generic member converter
            var host = new ConverterHostModel
            {
                TypeAttrBox = new OptionBox<int>(7, true),
                MemberAttrBox = new OptionBox<int>(8, true),
                OpenGenericMemberPair = new GenericPair<string, int>("score", 100)
            };
            string reflHost = XmlSerializer.Serialize(host);
            string genHost = XmlSerializer.Serialize(host, P7FContractsContext.Default);
            Assert.Equal(reflHost, genHost);
            Assert.Contains("<TypeAttrBox>some:7</TypeAttrBox>", genHost);
            Assert.Contains("<MemberAttrBox>member:8</MemberAttrBox>", genHost);
            Assert.Contains("<OpenGenericMemberPair>score=100</OpenGenericMemberPair>", genHost);
            var hostBack = XmlSerializer.Deserialize<ConverterHostModel>(genHost, P7FContractsContext.Default)!;
            Assert.Equal(7, hostBack.TypeAttrBox!.Value);
            Assert.Equal(8, hostBack.MemberAttrBox!.Value);
            Assert.Equal("score", hostBack.OpenGenericMemberPair!.Key);
            Assert.Equal(100, hostBack.OpenGenericMemberPair!.Val);

            // Precedence: Member [XmlConverter] > Options.Converters > Type [XmlConverter]
            var overrideOpts = new XmlSerializerOptions();
            overrideOpts.Converters.Add(new OverrideOptionIntConverter());
            string precXml = XmlSerializer.Serialize(host, overrideOpts);
            Assert.Contains("<TypeAttrBox>override:7</TypeAttrBox>", precXml);
            Assert.Contains("<MemberAttrBox>member:8</MemberAttrBox>", precXml);
            var precBack = XmlSerializer.Deserialize<ConverterHostModel>(precXml, overrideOpts)!;
            Assert.Equal(7, precBack.TypeAttrBox!.Value);
            Assert.Equal(8, precBack.MemberAttrBox!.Value);
        }

        [Fact]
        public void OpenGeneric_Converters_Close_Containing_Types_Outer_First()
        {
            var context = P7FContractsContext.Default;
            var tagged = new TaggedNumber<object, NumberTag>(17);
            const string rootXml = "<TaggedNumber>17</TaggedNumber>";
            Assert.IsType<ConverterFamily<object>.NumberConverter<NumberTag>>(context.TaggedNumber.Converter);
            Assert.Equal(rootXml, XmlSerializer.Serialize(tagged));
            Assert.Equal(rootXml, XmlSerializer.Serialize(tagged, context));
            Assert.Equal(tagged, XmlSerializer.Deserialize<TaggedNumber<object, NumberTag>>(rootXml));
            Assert.Equal(tagged, XmlSerializer.Deserialize<TaggedNumber<object, NumberTag>>(rootXml, context));
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(new TaggedNumber<int, int>(1)));
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(new TaggedNumber<string, int>(1)));

            var host = new NestedConverterHost { Number = new Numbers<string>.Entry(23) };
            const string memberXml = "<NestedConverterHost><Number>23</Number></NestedConverterHost>";
            Assert.IsType<ConverterFamily<string>.NumberConverter>(Assert.Single(context.NestedConverterHost.Properties).Converter);
            Assert.Equal(memberXml, XmlSerializer.Serialize(host));
            Assert.Equal(memberXml, XmlSerializer.Serialize(host, context));
            Assert.Equal(host.Number, XmlSerializer.Deserialize<NestedConverterHost>(memberXml)!.Number);
            Assert.Equal(host.Number, XmlSerializer.Deserialize<NestedConverterHost>(memberXml, context)!.Number);
        }

        [Fact]
        public async Task IReadOnlySet_Reflection_SourceGen_And_AsyncPipe_RoundTrip()
        {
            var model = new ReadOnlySetModel
            {
                Tags = new HashSet<string>(StringComparer.Ordinal) { "xml", "net11" },
                Codes = new HashSet<int> { 10, 20 }
            };
            string reflXml = XmlSerializer.Serialize(model);
            string genXml = XmlSerializer.Serialize(model, P7FContractsContext.Default);
            Assert.Equal(reflXml, genXml);

            var reflBack = XmlSerializer.Deserialize<ReadOnlySetModel>(reflXml)!;
            var genBack = XmlSerializer.Deserialize<ReadOnlySetModel>(genXml, P7FContractsContext.Default)!;
            Assert.IsType<HashSet<string>>(reflBack.Tags);
            Assert.IsType<HashSet<string>>(genBack.Tags);
            Assert.True(genBack.Tags!.SetEquals(["xml", "net11"]));
            Assert.True(genBack.Codes!.SetEquals([10, 20]));

            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, model, P7FContractsContext.Default);
            await pipe.Writer.CompleteAsync();
            var pipeBack = await XmlSerializer.DeserializeAsync<ReadOnlySetModel>(pipe.Reader, P7FContractsContext.Default);
            await pipe.Reader.CompleteAsync();
            Assert.NotNull(pipeBack);
            Assert.True(pipeBack!.Tags!.SetEquals(["xml", "net11"]));
            Assert.True(pipeBack.Codes!.SetEquals([10, 20]));
        }

        [Fact]
        public async Task ExtensionData_ReadOnlyDictionary_And_XmlDom_Preserves_Namespaces_Collisions_And_UnknownContent()
        {
            // 1. IReadOnlyDictionary<string, object?> with namespaced & nested unknown content
            const string dictXml = "<ReadOnlyDictExtensionModel><Id>5</Id><ExtraText>hello</ExtraText><ns:ExtraChild xmlns:ns=\"urn:ext\" attr=\"v\"><Inner>1</Inner></ns:ExtraChild></ReadOnlyDictExtensionModel>";
            var reflDict = XmlSerializer.Deserialize<ReadOnlyDictExtensionModel>(dictXml)!;
            var genDict = XmlSerializer.Deserialize<ReadOnlyDictExtensionModel>(dictXml, P7FContractsContext.Default)!;
            Assert.Equal(5, reflDict.Id);
            Assert.Equal(5, genDict.Id);
            Assert.Equal("hello", genDict.Extra!["ExtraText"]);
            var nestedEl = Assert.IsType<XElement>(genDict.Extra["{urn:ext}ExtraChild"]);
            Assert.Equal("v", nestedEl.Attribute("attr")!.Value);
            Assert.Equal("1", nestedEl.Element("Inner")!.Value);

            string dictWritten = XmlSerializer.Serialize(genDict, P7FContractsContext.Default);
            Assert.Equal(XmlSerializer.Serialize(reflDict), dictWritten);
            var dictReRead = XmlSerializer.Deserialize<ReadOnlyDictExtensionModel>(dictWritten, P7FContractsContext.Default)!;
            Assert.Equal("hello", dictReRead.Extra!["ExtraText"]);
            Assert.Equal("1", Assert.IsType<XElement>(dictReRead.Extra["{urn:ext}ExtraChild"]).Element("Inner")!.Value);

            // 2. Pre-populated IReadOnlyDictionary copies existing entries and replaces matching incoming keys
            const string seededXml = "<PreSeededReadOnlyDictExtensionModel><Id>3</Id><ReplaceMe>from-xml</ReplaceMe><Added>new-val</Added></PreSeededReadOnlyDictExtensionModel>";
            var seeded = XmlSerializer.Deserialize<PreSeededReadOnlyDictExtensionModel>(seededXml, P7FContractsContext.Default)!;
            Assert.Equal("seed-keep", seeded.Extra["KeepMe"]);
            Assert.Equal("from-xml", seeded.Extra["ReplaceMe"]);
            Assert.Equal("new-val", seeded.Extra["Added"]);

            // 3. XElement DOM container: preserves unknown attributes, namespaces, AND duplicate sibling element collisions!
            const string domXml = "<XElementDomExtensionModel id=\"9\" custom=\"a1\" p:nsAttr=\"a2\" xmlns:p=\"urn:p\"><Name>Alice</Name><Dup>first</Dup><Dup>second</Dup><p:Custom><Child>ok</Child></p:Custom></XElementDomExtensionModel>";
            var domRefl = XmlSerializer.Deserialize<XElementDomExtensionModel>(domXml)!;
            var domGen = XmlSerializer.Deserialize<XElementDomExtensionModel>(domXml, P7FContractsContext.Default)!;
            Assert.Equal(9, domGen.Id);
            Assert.Equal("Alice", domGen.Name);
            Assert.NotNull(domGen.Overflow);
            Assert.Equal("a1", domGen.Overflow!.Attribute("custom")!.Value);
            Assert.Equal("a2", domGen.Overflow.Attribute(XNamespace.Get("urn:p") + "nsAttr")!.Value);
            var dups = domGen.Overflow.Elements("Dup").Select(e => e.Value).ToArray();
            Assert.Equal(["first", "second"], dups);
            Assert.Equal("ok", domGen.Overflow.Element(XNamespace.Get("urn:p") + "Custom")!.Element("Child")!.Value);

            string domOut = XmlSerializer.Serialize(domGen, P7FContractsContext.Default);
            Assert.Equal(XmlSerializer.Serialize(domRefl), domOut);
            var domPipe = new Pipe();
            await XmlSerializer.SerializeAsync(domPipe.Writer, domGen, P7FContractsContext.Default);
            await domPipe.Writer.CompleteAsync();
            var domPipeBack = await XmlSerializer.DeserializeAsync<XElementDomExtensionModel>(domPipe.Reader, P7FContractsContext.Default);
            await domPipe.Reader.CompleteAsync();
            Assert.Equal(["first", "second"], domPipeBack!.Overflow!.Elements("Dup").Select(e => e.Value).ToArray());

            // 4. IReadOnlyList<XElement> preserves duplicate siblings & namespaces
            const string listXml = "<XElementListExtensionModel><Id>1</Id><Tag xmlns=\"urn:t\">x</Tag><Tag xmlns=\"urn:t\">y</Tag></XElementListExtensionModel>";
            var listGen = XmlSerializer.Deserialize<XElementListExtensionModel>(listXml, P7FContractsContext.Default)!;
            Assert.Equal(2, listGen.ExtraElements!.Count);
            Assert.Equal("urn:t", listGen.ExtraElements[0].Name.NamespaceName);
            Assert.Equal(["x", "y"], listGen.ExtraElements.Select(e => e.Value).ToArray());

            // 5. IReadOnlyDictionary<XName, XElement> preserves namespaces via XName keys
            const string xnameXml = "<XNameDictExtensionModel><Id>2</Id><Item xmlns=\"urn:one\">1</Item><Item xmlns=\"urn:two\">2</Item></XNameDictExtensionModel>";
            var xnameGen = XmlSerializer.Deserialize<XNameDictExtensionModel>(xnameXml, P7FContractsContext.Default)!;
            Assert.Equal("1", xnameGen.ExtraByName![XNamespace.Get("urn:one") + "Item"].Value);
            Assert.Equal("2", xnameGen.ExtraByName[XNamespace.Get("urn:two") + "Item"].Value);

            // 6. Collision against declared property on write throws InvalidOperationException
            var collidingAttr = new XElementDomExtensionModel
            {
                Id = 1,
                Name = "N",
                Overflow = new XElement("Overflow", new XAttribute("id", "99"))
            };
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(collidingAttr, P7FContractsContext.Default));

            var collidingElem = new ReadOnlyDictExtensionModel
            {
                Id = 1,
                Extra = new Dictionary<string, object?>(StringComparer.Ordinal) { ["Id"] = "99" }
            };
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(collidingElem, P7FContractsContext.Default));

            // 7. Combining [XmlExtensionData] with UnmappedMemberHandling.Disallow throws InvalidOperationException
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<ExtensionConflictDisallowModel>("<ExtensionConflictDisallowModel><Id>1</Id></ExtensionConflictDisallowModel>"));
            var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<ReadOnlyDictExtensionModel>("<ReadOnlyDictExtensionModel><Id>1</Id></ReadOnlyDictExtensionModel>", disallowOpts));
        }

        [Fact]
        public void SourceGen_P7F_CompileTime_Diagnostics_And_ImportedPe_Verification()
        {
            var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
            var baseRefs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Select(p => MetadataReference.CreateFromFile(p))
                .Cast<MetadataReference>()
                .ToList();
            var generator = new System.Text.Xml.SourceGeneration.XmlSerializerGenerator();

            // Negative compile-time cases preserve healthy sibling context
            string[] badSources =
            [
                // Type-level [XmlIgnore(Condition = Always)]
                """
                using System.Text.Xml.Serialization;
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
                using System.Text.Xml;
                using System.Text.Xml.Serialization;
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
                using System.Text.Xml.Serialization;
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
                using System.Text.Xml.Nodes;
                using System.Text.Xml.Serialization;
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
                using System.Text.Xml.Nodes;
                using System.Text.Xml.Serialization;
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
                using System.Text.Xml;
                using System.Text.Xml.Serialization;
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
                using System.Text.Xml;
                using System.Text.Xml.Serialization;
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
                Assert.Contains(diags, d => string.Equals(d.Id, "STXG002", StringComparison.Ordinal));
                foreach (string reason in expectedReasons)
                    Assert.Contains(diags, d => string.Equals(d.Id, "STXG002", StringComparison.Ordinal) &&
                        d.GetMessage(CultureInfo.InvariantCulture).Contains(reason, StringComparison.Ordinal));
                var run = driver.GetRunResult();
                var generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
                Assert.Contains("partial class GoodCtx", generated);
                Assert.DoesNotContain("partial class BadCtx", generated);
            }

            // Imported PE metadata test across assembly boundary
            const string importedSource = """
                using System.Collections.Generic;
                using System.Text.Xml;
                using System.Text.Xml.Serialization;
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
                using System.Text.Xml;
                using System.Text.Xml.Serialization;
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
            Assert.True(importedEmit.Success, string.Join("\n", importedEmit.Diagnostics));
            byte[] importedBytes = importedStream.ToArray();

            var consumerComp = CSharpCompilation.Create("ConsumerP7FAsm", [CSharpSyntaxTree.ParseText(consumerSource, parseOptions)],
                baseRefs.Concat([MetadataReference.CreateFromImage(importedBytes)]),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            GeneratorDriver peDriver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);
            peDriver.RunGeneratorsAndUpdateCompilation(consumerComp, out Compilation updatedComp, out var peDiags);
            Assert.Empty(peDiags);
            using var consumerStream = new MemoryStream();
            var consumerEmit = updatedComp.Emit(consumerStream);
            Assert.True(consumerEmit.Success, string.Join("\n", consumerEmit.Diagnostics));

            var alc = new AssemblyLoadContext("P7FImportedPe", isCollectible: true);
            try
            {
                alc.LoadFromStream(new MemoryStream(importedBytes));
                Assembly asm = alc.LoadFromStream(new MemoryStream(consumerStream.ToArray()));
                Assert.Equal("ok", asm.GetType("ConsumerP7F.Runner", throwOnError: true)!.GetMethod("Run")!.Invoke(null, null));
            }
            finally
            {
                alc.Unload();
            }
        }

        [Fact]
        public async Task Review_Regressions_AsyncConverters_NestedTypeConverters_PolymorphicNaming_And_CustomResolver()
        {
            // 1. Async read rejects member-level [XmlConverter] and explicit root XmlTypeInfo.WithConverter
            using var memberConvStream = new MemoryStream(Encoding.UTF8.GetBytes("<ConverterHostModel><MemberAttrBox>member:5</MemberAttrBox></ConverterHostModel>"));
            await Assert.ThrowsAsync<NotSupportedException>(async () =>
                await XmlSerializer.DeserializeAsync<ConverterHostModel>(memberConvStream, P7FContractsContext.Default));

            var explicitListInfo = new XmlTypeInfo<List<int>>("Nums", () => [], []).WithConverter(new CustomIntListConverter());
            using var listPipe = new MemoryStream();
            await XmlSerializer.SerializeAsync(listPipe, new List<int> { 1, 2, 3 }, new XmlSerializerOptions(), explicitListInfo);
            Assert.Equal("<Nums>1,2,3</Nums>", Encoding.UTF8.GetString(listPipe.ToArray()));
            listPipe.Position = 0;
            await Assert.ThrowsAsync<NotSupportedException>(async () =>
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
            Assert.Equal(reflNested, genNested);
            Assert.Contains("<Status>ACTIVE</Status>", genNested);
            Assert.Contains("<Point>3,4</Point>", genNested);
            Assert.Contains("<Item>DRAFT</Item><Item>ACTIVE</Item>", genNested);
            Assert.Contains("<Price>$19.95</Price>", genNested);
            var genNestedBack = XmlSerializer.Deserialize<NestedConvertedMembersHost>(genNested, P7FContractsContext.Default)!;
            Assert.Equal(ConvertedStatus.Active, genNestedBack.Status);
            Assert.Equal(3, genNestedBack.Point!.Value.X);
            Assert.Equal(4, genNestedBack.Point.Value.Y);
            Assert.Equal([ConvertedStatus.Draft, ConvertedStatus.Active], genNestedBack.History);
            Assert.Equal(19.95m, genNestedBack.Price!.Amount);

            // 3. Polymorphic derived type inherits PropertyNamingPolicy in reflection & source gen
            BaseNamedModel derived = new DerivedNamedModel { BaseLabel = "b", DerivedLabel = "d" };
            var kebabOpts = new XmlSerializerOptions { PropertyNamingPolicy = XmlNamingPolicy.KebabCaseLower };
            string reflPoly = XmlSerializer.Serialize(derived, kebabOpts);
            string genPoly = XmlSerializer.Serialize(derived, P7FNamingContext.Default);
            Assert.Equal(reflPoly, genPoly);
            Assert.Contains("<base-label>b</base-label>", genPoly);
            Assert.Contains("<derived-label>d</derived-label>", genPoly);

            // 4. Custom IXmlTypeInfoResolver returning XmlTypeInfo.WithConverter works on the VERY FIRST call
            var customOpts = new XmlSerializerOptions { TypeInfoResolver = new CustomNestedConverterResolver() };
            var parent = new CustomResolverNestedParent { Child = new CustomResolverNestedChild { Value = 77 } };
            string firstCall = XmlSerializer.Serialize(parent, customOpts);
            string secondCall = XmlSerializer.Serialize(parent, customOpts);
            Assert.Equal("<CustomResolverNestedParent><Child>custom:77</Child></CustomResolverNestedParent>", firstCall);
            Assert.Equal(firstCall, secondCall);

            // 5. XmlConverterAttribute(null!) throws ArgumentNullException
            Assert.Throws<ArgumentNullException>(() => new XmlConverterAttribute(null!));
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
