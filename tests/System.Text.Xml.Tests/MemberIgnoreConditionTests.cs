using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class MemberIgnoreConditionTests
{
    private const string Nil = "<n><v xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></n>";
    private static XmlPropertyInfo Member(Type type, XmlIgnoreCondition? condition, bool required = false,
        XmlMemberKind kind = XmlMemberKind.Element, bool nullable = true, Func<object, object?, bool>? predicate = null,
        Func<object, object?>? get = null) => new("v", type, get ?? (o => ((LocalConditionBox)o).Value),
            (o, v) => ((LocalConditionBox)o).Value = v, kind, "", required, 0, predicate, nullable, nullable, condition);
    private static XmlTypeInfo<LocalConditionBox> Info(XmlPropertyInfo p) => new("n", () => new(), [p]);
    private static XmlSerializerOptions Options(XmlIgnoreCondition global = XmlIgnoreCondition.Never, bool legacy = false) =>
        new() { DefaultIgnoreCondition = global, IgnoreNullValues = legacy };

    [Fact]
    public void Additive_immutable_API_validation_and_typed_plan_creation_have_no_user_probes()
    {
        Assert.Equal(XmlIgnoreCondition.Always, new XmlIgnoreAttribute().Condition);
        Assert.Equal(new[] { 7, 8, 9, 11, 12, 13 }, typeof(XmlPropertyInfo).GetConstructors().Select(c => c.GetParameters().Length).Order());
        var ctor = Assert.Single(typeof(XmlPropertyInfo).GetConstructors(), c => c.GetParameters().Length == 12);
        Assert.All(ctor.GetParameters(), p => Assert.False(p.IsOptional));
        Assert.Equal("ignoreCondition", ctor.GetParameters()[11].Name); Assert.Equal(typeof(XmlIgnoreCondition?), ctor.GetParameters()[11].ParameterType);
        var property = typeof(XmlPropertyInfo).GetProperty(nameof(XmlPropertyInfo.IgnoreCondition))!; Assert.False(property.CanWrite);
        var factories = typeof(XmlPropertyInfo).GetMethods().Where(m => string.Equals(m.Name, "Create", StringComparison.Ordinal)).OrderBy(m => m.GetParameters().Length).ToArray();
        Assert.Equal(new[] { 8, 9 }, factories.Select(m => m.GetParameters().Length)); Assert.All(factories[1].GetParameters(), p => Assert.False(p.IsOptional));
        var generic = Assert.Single(factories[1].GetGenericArguments());
        Assert.True(generic.GenericParameterAttributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint));
        Assert.Equal(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, generic.GetCustomAttribute<DynamicallyAccessedMembersAttribute>()!.MemberTypes);
        Assert.Null(new XmlPropertyInfo("v", typeof(int), _ => 1, null).IgnoreCondition);
        Assert.Null(XmlPropertyInfo.Create<int>("v", _ => 1, null).IgnoreCondition);
        int probes = 0;
        foreach (var condition in new XmlIgnoreCondition?[] { null, XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingDefault, XmlIgnoreCondition.WhenWritingNull, XmlIgnoreCondition.WhenWriting, XmlIgnoreCondition.WhenReading })
        { var p = Member(typeof(string), condition, get: _ => { probes++; throw new Exception(); }); Assert.Equal(condition, p.IgnoreCondition); }
        foreach (int bad in new[] { -1, 1, 99, int.MinValue, int.MaxValue })
            Assert.Equal("ignoreCondition", Assert.Throws<ArgumentOutOfRangeException>(() => Member(typeof(string), (XmlIgnoreCondition)bad)).ParamName);
        foreach (bool required in new[] { false, true })
        {
            Assert.Equal("ignoreCondition", Assert.Throws<ArgumentException>(() => Member(typeof(int), XmlIgnoreCondition.WhenWritingNull, required, nullable: false)).ParamName);
            Assert.NotNull(Member(typeof(int?), XmlIgnoreCondition.WhenWritingNull, required));
        }
        foreach (var condition in new[] { XmlIgnoreCondition.WhenWritingDefault, XmlIgnoreCondition.WhenWritingNull })
            Assert.Throws<NotSupportedException>(() => Member(typeof(string), condition, kind: XmlMemberKind.Text));
        Assert.NotNull(Member(typeof(string), XmlIgnoreCondition.Never, kind: XmlMemberKind.Text));
        Assert.Throws<XmlProcessingException>(() => new XmlPropertyInfo("bad name", typeof(string), _ => null, null, XmlMemberKind.Element, "", false, 0, null, true, true, (XmlIgnoreCondition)99));
        var plan = XmlPropertyInfo.Create<LocalConditionOdd>("v", _ => { probes++; throw new Exception(); }, null,
            XmlMemberKind.Element, "", false, 0, null, XmlIgnoreCondition.WhenWritingDefault);
        Assert.Equal(XmlIgnoreCondition.WhenWritingDefault, plan.IgnoreCondition);
        Assert.Equal("ignoreCondition", Assert.Throws<ArgumentException>(() => XmlPropertyInfo.Create<int>("v", _ => 0, null,
            XmlMemberKind.Element, "", false, 0, null, XmlIgnoreCondition.WhenWritingNull)).ParamName);
        Assert.Equal(0, probes);
    }

    [Fact]
    public void Local_policy_preempts_global_and_legacy_but_not_predicates_required_or_XML_representation()
    {
        foreach (var global in new[] { XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingDefault, XmlIgnoreCondition.WhenWritingNull })
        foreach (var local in new XmlIgnoreCondition?[] { null, XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingDefault, XmlIgnoreCondition.WhenWritingNull })
        {
            var p = Member(typeof(string), local); var info = Info(p); var value = new LocalConditionBox();
            bool omitted = (local ?? global) != XmlIgnoreCondition.Never;
            Assert.Equal(omitted ? "<n />" : Nil, S.Serialize(value, Options(global), info));
            foreach (bool legacy in new[] { false, true })
                Assert.Equal((local ?? XmlIgnoreCondition.Never) != XmlIgnoreCondition.Never || local is null && legacy ? "<n />" : Nil,
                    S.Serialize(value, Options(legacy: legacy), info));
            Assert.Null(S.Deserialize(Nil, Options(global), info)!.Value);
            Assert.Equal("x", S.Deserialize("<n><v>x</v></n>", Options(global), info)!.Value);
        }
        int gets = 0, predicates = 0;
        var required = Member(typeof(int), XmlIgnoreCondition.WhenWritingDefault, required: true, nullable: false,
            predicate: (_, _) => { predicates++; return true; }, get: _ => { gets++; return 0; });
        Assert.Equal("<n><v>0</v></n>", S.Serialize(new LocalConditionBox(), Options(XmlIgnoreCondition.WhenWritingDefault), Info(required)));
        Assert.Equal(1, gets); Assert.Equal(1, predicates);
        var blocked = Member(typeof(int), XmlIgnoreCondition.Never, required: true, nullable: false, predicate: (_, _) => false);
        Assert.Throws<XmlProcessingException>(() => S.Serialize(new LocalConditionBox { Value = 7 }, Options(), Info(blocked)));
        var force = Member(typeof(string), XmlIgnoreCondition.WhenWritingNull, predicate: (_, _) => true);
        Assert.Equal("<n />", S.Serialize(new LocalConditionBox(), Options(), Info(force)));
        Assert.Equal("<n />", S.Serialize(new LocalConditionBox(), Options(), Info(Member(typeof(string), XmlIgnoreCondition.Never, kind: XmlMemberKind.Attribute))));
        Assert.Throws<XmlProcessingException>(() => S.Serialize(new LocalConditionBox(), Options(), Info(Member(typeof(string), XmlIgnoreCondition.Never, kind: XmlMemberKind.Text))));
    }

    [Fact]
    public void Non_omitted_nullability_and_exact_owned_getter_predicate_faults_keep_their_phases()
    {
        foreach (bool legacy in new[] { false, true })
        {
            var options = Options(legacy: legacy); options.RespectNullableAnnotations = true;
            Assert.Throws<XmlProcessingException>(() => S.Serialize(new LocalConditionBox(), options, Info(Member(typeof(string), XmlIgnoreCondition.Never, nullable: false))));
            Assert.Equal("<n />", S.Serialize(new LocalConditionBox(), options, Info(Member(typeof(string), XmlIgnoreCondition.WhenWritingNull, nullable: false))));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize(Nil, options, Info(Member(typeof(string), XmlIgnoreCondition.WhenWritingNull, nullable: false))));
        }
        var fault = new ApplicationException("owned local predicate"); int gets = 0, predicates = 0;
        var p = Member(typeof(string), XmlIgnoreCondition.WhenWritingNull, get: _ => { gets++; return null; }, predicate: (_, _) => { predicates++; throw fault; });
        Assert.Same(fault, Assert.Throws<ApplicationException>(() => S.Serialize(new LocalConditionBox(), Options(), Info(p))));
        Assert.Equal(1, gets); Assert.Equal(1, predicates); gets = predicates = 0;
        p = Member(typeof(string), XmlIgnoreCondition.WhenWritingNull, get: _ => { gets++; throw fault; }, predicate: (_, _) => { predicates++; return false; });
        Assert.Same(fault, Assert.Throws<ApplicationException>(() => S.Serialize(new LocalConditionBox(), Options(), Info(p))));
        Assert.Equal(1, gets); Assert.Equal(0, predicates);
    }

    [Fact]
    public void Local_default_comparison_uses_existing_typed_or_actual_first_converter_authority_without_item_omission()
    {
        foreach (bool typed in new[] { false, true })
        foreach (var local in new[] { XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingDefault })
        foreach (int n in new[] { 0, 7, 9 })
        {
            var p = typed ? XmlPropertyInfo.Create<LocalConditionOdd>("v", o => (LocalConditionOdd)((LocalConditionBox)o).Value!, null,
                XmlMemberKind.Element, "", false, 0, null, local) : Member(typeof(LocalConditionOdd), local, nullable: false);
            var options = Options(local == XmlIgnoreCondition.Never ? XmlIgnoreCondition.WhenWritingDefault : XmlIgnoreCondition.Never);
            options.Converters.Add(new LocalConditionOddConverter(100)); options.Converters.Add(new LocalConditionOddConverter(200));
            LocalConditionOdd value = default; value.N = n; LocalConditionEffects.Reset();
            Assert.Equal(local == XmlIgnoreCondition.WhenWritingDefault && n == 7 ? "<n />" : "<n><v>" + (n + 100) + "</v></n>",
                S.Serialize(new LocalConditionBox { Value = value }, options, Info(p)));
            Assert.Equal(local == XmlIgnoreCondition.WhenWritingDefault ? 1 : 0, LocalConditionEffects.Equalities);
            Assert.Equal(local == XmlIgnoreCondition.WhenWritingDefault && n == 7 ? 0 : 1, LocalConditionEffects.Writes);
            Assert.Equal(0, LocalConditionEffects.Constructors);
        }
        foreach (bool typed in new[] { false, true })
        {
            var p = typed ? XmlPropertyInfo.Create<LocalConditionOdd>("v", x => (LocalConditionOdd)((LocalConditionBox)x).Value!, null, XmlMemberKind.Element, "", false, 0, null, XmlIgnoreCondition.WhenWritingDefault) : Member(typeof(LocalConditionOdd), XmlIgnoreCondition.WhenWritingDefault, nullable: false);
            var fault = new ApplicationException("owned local equality"); var options = Options(); options.Converters.Add(new LocalConditionOddConverter(0)); LocalConditionEffects.Reset(); LocalConditionEffects.Fault = fault;
            try { Assert.Same(fault, Assert.Throws<ApplicationException>(() => S.Serialize(new LocalConditionBox { Value = default(LocalConditionOdd) }, options, Info(p)))); Assert.Equal(1, LocalConditionEffects.Equalities); Assert.Equal(0, LocalConditionEffects.Writes); }
            finally { LocalConditionEffects.Reset(); }
        }
        var bad = Member(typeof(LocalConditionOdd), XmlIgnoreCondition.WhenWritingDefault, nullable: false); var o = Options(); o.Converters.Add(new LocalConditionOddConverter(0));
        LocalConditionEffects.Reset(); Assert.Throws<ArgumentException>(() => S.Serialize(new LocalConditionBox { Value = "wrong" }, o, Info(bad))); Assert.Equal(0, LocalConditionEffects.Equalities);
        Assert.Equal("<n><v><Item>0</Item><Item>7</Item><Item>9</Item></v></n>", S.Serialize(new LocalConditionBox { Value = new List<int> { 0, 7, 9 } }, Options(), Info(Member(typeof(List<int>), XmlIgnoreCondition.WhenWritingDefault))));
    }

    [Fact]
    public void Reflection_and_both_generated_modes_keep_local_metadata_ordinary_reads_and_Always_exclusion()
    {
        foreach (int route in new[] { 0, 1, 2 })
        foreach (var global in new[] { XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingDefault, XmlIgnoreCondition.WhenWritingNull })
        {
            var options = Options(global); var context = route == 1 ? (XmlSerializerContext)new LocalConditionDefaultContext(options) : new LocalConditionMetadataContext(options);
            var info = route == 0 ? ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(LocalPolicyPacket))! : context.GetTypeInfo(typeof(LocalPolicyPacket))!;
            Assert.Equal(5, info.Properties.Count); Assert.All(info.Properties, p => Assert.NotNull(p.IgnoreCondition)); Assert.All(info.Properties, p => Assert.Null(p.ShouldSerialize));
            var xml = S.Serialize(new LocalPolicyPacket(), options, info);
            Assert.Equal("<n><Never xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><Required>0</Required><Items><Item>0</Item><Item>7</Item><Item>9</Item></Items></n>", xml);
            var read = (LocalPolicyPacket)S.Deserialize("<n><Default>0</Default><Null xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/><Required>0</Required></n>", options, info)!;
            Assert.Equal(0, read.Default); Assert.Null(read.Null);
            Assert.Throws<XmlProcessingException>(() => S.Deserialize("<n/>", options, info));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize("<n><Required>0</Required><Required>1</Required></n>", options, info));
            var copy = new XmlSerializerOptions(options); copy.Converters.Clear(); Assert.Equal(xml, S.Serialize(new LocalPolicyPacket(), copy, info));
        }
        Assert.Equal(XmlIgnoreCondition.Never, Assert.Single(ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(LocalInheritedCondition))!.Properties).IgnoreCondition);
        Assert.Throws<InvalidOperationException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(LocalInvalidCondition)));
        Assert.Throws<ArgumentException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(LocalInvalidNullCondition)));
        Assert.Throws<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(LocalInvalidTextCondition)));
        Assert.Throws<InvalidOperationException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(LocalAlwaysRequired)));
    }

    [Fact]
    public void Conditional_constructor_members_keep_occurrence_and_initializer_association()
    {
        foreach (int route in new[] { 0, 1, 2 })
        {
            var options = Options(); options.RespectRequiredConstructorParameters = true;
            var context = route == 1 ? (XmlSerializerContext)new LocalConditionDefaultContext(options) : new LocalConditionMetadataContext(options);
            var info = route == 0 ? ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(LocalConditionConstructor))! : context.GetTypeInfo(typeof(LocalConditionConstructor))!;
            LocalConditionEffects.Calls = 0;
            Assert.Throws<XmlProcessingException>(() => S.Deserialize("<n/>", options, info)); Assert.Equal(0, LocalConditionEffects.Calls);
            var result = (LocalConditionConstructor)S.Deserialize("<n><Value>0</Value></n>", options, info)!; Assert.Equal(1, LocalConditionEffects.Calls); Assert.Equal(0, result.Value);
            Assert.Equal("<n />", S.Serialize(result, options, info));
        }
    }

    [Fact]
    public void Local_member_policy_preserves_borrowed_UTF8_streams_security_and_independent_parallel_values()
    {
        var context = new LocalConditionDefaultContext(); var info = context.LocalPolicyPacket; var options = context.Options;
        var expected = S.Serialize(new LocalPolicyPacket(), options, info); using var stream = new MemoryStream();
        S.Serialize(stream, new LocalPolicyPacket(), options, info); Assert.True(stream.CanWrite); Assert.Equal(expected, Encoding.UTF8.GetString(stream.ToArray()));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("<n><Required>0</Required></n>")); Assert.NotNull(S.Deserialize(input, options, info)); Assert.True(input.CanRead);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<!DOCTYPE n [<!ENTITY x 'x'>]><n><Required>0</Required></n>", options, info));
        var shallow = new XmlSerializerOptions(options) { MaxDepth = 1 }; Assert.Throws<XmlProcessingException>(() => S.Deserialize("<n><Required>0</Required></n>", shallow, info));
        var tiny = new XmlSerializerOptions(options) { MaxCharactersInDocument = 3 }; Assert.Throws<XmlProcessingException>(() => S.Deserialize("<n/>", tiny, info));
        var results = new System.Collections.Concurrent.ConcurrentBag<string>(); Parallel.For(0, 16, _ => results.Add(S.Serialize(new LocalPolicyPacket(), options, info)));
        Assert.Equal(16, results.Count); Assert.All(results, x => Assert.Equal(expected, x));
    }
}

public sealed class LocalConditionBox { public object? Value; }
public static class LocalConditionEffects { public static int Equalities, Writes, Constructors, Calls; public static Exception? Fault; public static void Reset() { Equalities = Writes = Constructors = Calls = 0; Fault = null; } }
public struct LocalConditionOdd : IEquatable<LocalConditionOdd>
{
    public int N; public LocalConditionOdd() { LocalConditionEffects.Constructors++; N = 42; }
    public bool Equals(LocalConditionOdd other) { LocalConditionEffects.Equalities++; if (LocalConditionEffects.Fault is {} fault) throw fault; return N == 0 && other.N == 7; }
}
public sealed class LocalConditionOddConverter(int offset) : XmlConverter<LocalConditionOdd>
{
    public override LocalConditionOdd Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { LocalConditionOdd v = default; v.N = reader.ReadElementContentAsInt() + offset; return v; }
    public override void Write(global::System.Text.Xml.CoreXmlWriter writer, LocalConditionOdd value, XmlSerializerOptions options) { LocalConditionEffects.Writes++; writer.WriteString((value.N + offset).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
}
[XmlRoot("n")] public class LocalPolicyPacket
{
    [XmlIgnore(Condition = XmlIgnoreCondition.Never)] public string? Never { get; set; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)] public int Default { get; set; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public string? Null { get; set; } = "seed";
    [XmlRequired, XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)] public int Required { get; set; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)] public List<int> Items { get; set; } = [0, 7, 9];
    [XmlIgnore] public object Always => throw new Exception("must stay excluded");
    public LocalPolicyPacket() { Null = null; }
}
[XmlRoot("n")] public class LocalConditionConstructor
{
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)] public int Value { get; }
    public LocalConditionConstructor(int value) { LocalConditionEffects.Calls++; Value = value; }
}
public class LocalIgnoreBase { [XmlIgnore] public virtual string? Value { get; set; } }
public class LocalInheritedCondition : LocalIgnoreBase { [XmlIgnore(Condition = XmlIgnoreCondition.Never)] public override string? Value { get; set; } }
public class LocalInvalidCondition { [XmlIgnore(Condition = (XmlIgnoreCondition)99)] public string? Value { get; set; } }
public class LocalInvalidNullCondition { [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public int Value { get; set; } }
public class LocalInvalidTextCondition { [XmlText, XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)] public string? Value { get; set; } }
public class LocalAlwaysRequired { [XmlRequired, XmlIgnore] public string? Value { get; set; } }
[XmlSerializable(typeof(LocalPolicyPacket))][XmlSerializable(typeof(LocalConditionConstructor))] public partial class LocalConditionDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)][XmlSerializable(typeof(LocalPolicyPacket))][XmlSerializable(typeof(LocalConditionConstructor))] public partial class LocalConditionMetadataContext : XmlSerializerContext;
