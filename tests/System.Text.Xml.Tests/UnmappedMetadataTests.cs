using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class UnmappedMetadataTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string KindError = "Unmapped-member handling requires a non-scalar, non-enumerable class contract.";
    private const string ConverterError = "Unmapped-member handling cannot be combined with an opaque converter.";

    [Fact]
    public void Exact_additive_constructors_are_required_and_the_nullable_override_is_immutable()
    {
        var common = new[] { typeof(string), typeof(Func<Model>), typeof(IEnumerable<XmlPropertyInfo>), typeof(string) };
        var untyped = new[] { typeof(Type), typeof(string), typeof(Func<object>), typeof(IEnumerable<XmlPropertyInfo>), typeof(string) };
        var actions = Enumerable.Repeat(typeof(Action<object>), 4).ToArray();
        Check(typeof(XmlTypeInfo<Model>), common); Check(typeof(XmlTypeInfo), untyped);
        void Check(Type type, Type[] original)
        {
            var publicCtors = type.GetConstructors(); Assert.Equal(type.IsGenericType ? 6 : 5, publicCtors.Length);
            var handlerSignature = original.Append(type.IsGenericType ? typeof(Action<Utf8XmlWriter, Model>) : typeof(Action<Utf8XmlWriter, object>)).ToArray();
            var handlerCtor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, handlerSignature, null);
            Assert.NotNull(handlerCtor);
            Assert.Equal(type.IsGenericType, handlerCtor.IsPublic);
            Assert.Equal(!type.IsGenericType, handlerCtor.IsFamilyAndAssembly);
            Assert.All(handlerCtor.GetParameters(), p => Assert.False(p.IsOptional));
            Assert.Equal(NullabilityState.Nullable, new NullabilityInfoContext().Create(handlerCtor.GetParameters()[type.IsGenericType ? 1 : 2]).ReadState);
            // Remove only the exact additive handler signature; retain the five legacy signature oracles below.
            var ctors = publicCtors.Where(c => !c.Equals(handlerCtor)).OrderBy(c => c.GetParameters().Length).ToArray(); Assert.Equal(5, ctors.Length);
            Assert.Equal(original, ctors[0].GetParameters().Select(p => p.ParameterType));
            Assert.Equal(original.Concat(actions), ctors[1].GetParameters().Select(p => p.ParameterType));
            Assert.Equal(original.Concat(actions).Append(typeof(XmlUnmappedMemberHandling?)), ctors[2].GetParameters().Select(p => p.ParameterType));
            var creator = type.IsGenericType ? typeof(Func<object[], Model>) : typeof(Func<object[], object>);
            Assert.Equal(original.Concat(actions).Append(typeof(XmlUnmappedMemberHandling?)).Concat(new[] { creator, typeof(IEnumerable<XmlPropertyInfo>), typeof(IEnumerable<object>) }), ctors[3].GetParameters().Select(p => p.ParameterType));
            Assert.Equal(ctors[3].GetParameters().Select(p => p.ParameterType).Append(typeof(IEnumerable<XmlPropertyInfo>)), ctors[4].GetParameters().Select(p => p.ParameterType));
            Assert.All(ctors.Skip(1).SelectMany(c => c.GetParameters()), p => Assert.False(p.IsOptional));
            Assert.Equal("unmappedMemberHandling", ctors[2].GetParameters()[^1].Name);
            Assert.True(ctors[0].GetParameters()[^1].IsOptional); Assert.Equal("", ctors[0].GetParameters()[^1].DefaultValue);
        }
        var property = typeof(XmlTypeInfo).GetProperty(nameof(XmlTypeInfo.UnmappedMemberHandling))!;
        Assert.Equal(typeof(XmlUnmappedMemberHandling?), property.PropertyType); Assert.False(property.CanWrite);
        Assert.Equal(NullabilityState.Nullable, new NullabilityInfoContext().Create(property).ReadState);
        Action<object> a = _ => { }, b = _ => { }, c = _ => { }, d = _ => { };
        XmlPropertyInfo[] members = [new("V", typeof(int), o => ((Model)o).V, (o, v) => ((Model)o).V = (int)v!)];
        foreach (var info in new XmlTypeInfo[] {
            new(typeof(Model), "r", () => new Model(), members, "", a, b, c, d, XmlUnmappedMemberHandling.Skip),
            new XmlTypeInfo<Model>("r", () => new Model(), members, "", a, b, c, d, XmlUnmappedMemberHandling.Disallow) })
        {
            Assert.Same(a, info.OnSerializing); Assert.Same(b, info.OnSerialized); Assert.Same(c, info.OnDeserializing); Assert.Same(d, info.OnDeserialized);
            Assert.Same(members[0], Assert.Single(info.Properties));
        }
        foreach (var info in new XmlTypeInfo[] { new(typeof(Model), "r", null, []), new(typeof(Model), "r", null, [], "", a, b, c, d), new XmlTypeInfo<Model>("r", null, []), new XmlTypeInfo<Model>("r", null, [], "", a, b, c, d) }) Assert.Null(info.UnmappedMemberHandling);
    }

    [Theory]
    [InlineData(-1)] [InlineData(2)] [InlineData(int.MaxValue)]
    public void Enum_validation_follows_existing_argument_and_callback_validation(int invalid)
    {
        var value = (XmlUnmappedMemberHandling)invalid;
        Assert.Equal("unmappedMemberHandling", Assert.Throws<ArgumentOutOfRangeException>(() => Info(value)).ParamName);
        Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => new XmlTypeInfo(null!, "r", null, [], "", null, null, null, null, value)).ParamName);
        Assert.Equal("properties", Assert.Throws<ArgumentNullException>(() => new XmlTypeInfo(typeof(Model), "r", null, null!, "", null, null, null, null, value)).ParamName);
        Assert.Throws<ArgumentException>(() => new XmlTypeInfo(typeof(Model), "r", null, [null!], "", null, null, null, null, value));
        Assert.Equal("Lifecycle callbacks require a non-scalar, non-enumerable class contract.", Assert.Throws<NotSupportedException>(() => new XmlTypeInfo(typeof(int), "r", null, [], "", _ => { }, null, null, null, value)).Message);
    }

    [Theory]
    [InlineData(typeof(int))] [InlineData(typeof(string))] [InlineData(typeof(Uri))] [InlineData(typeof(List<int>))]
    [InlineData(typeof(Dictionary<string, int>))] [InlineData(typeof(int[]))] [InlineData(typeof(Span<int>))]
    [InlineData(typeof(IEnumerable<int>))] [InlineData(typeof(void))] [InlineData(typeof(ValueTuple<int>))]
    public void Nonnull_override_rejects_unadmitted_kinds_but_null_preserves_legacy(Type type)
    {
        foreach (var handling in new[] { XmlUnmappedMemberHandling.Skip, XmlUnmappedMemberHandling.Disallow })
            Assert.Equal(KindError, Assert.Throws<NotSupportedException>(() => new XmlTypeInfo(type, "r", null, [], "", null, null, null, null, handling)).Message);
        Assert.Equal(type, new XmlTypeInfo(type, "r", null, [], "", null, null, null, null, null).Type);
    }

    [Theory]
    [InlineData(0, false)] [InlineData(1, false)] [InlineData(2, false)]
    [InlineData(0, true)] [InlineData(1, true)] [InlineData(2, true)]
    public void Six_read_routes_use_override_or_actual_options_for_attributes_and_elements(int route, bool typed)
    {
        foreach (var global in new[] { XmlUnmappedMemberHandling.Skip, XmlUnmappedMemberHandling.Disallow })
        foreach (var policy in new XmlUnmappedMemberHandling?[] { null, XmlUnmappedMemberHandling.Skip, XmlUnmappedMemberHandling.Disallow })
        foreach (var xml in new[] { "<r a='11' noise='x'><V>17</V></r>", "<r a='11'><V>17</V><Noise><ignored>not an int</ignored></Noise></r>" })
        {
            int factories = 0; var info = Info(policy, () => { factories++; return new Model(); });
            var options = new XmlSerializerOptions { UnmappedMemberHandling = global };
            if ((policy ?? global) == XmlUnmappedMemberHandling.Disallow) Assert.Contains("Unmapped XML member", Assert.Throws<XmlProcessingException>(() => Read(xml, options, info, route, typed)).Message);
            else { var result = Assert.IsType<Model>(Read(xml, options, info, route, typed)); Assert.Equal(11, result.A); Assert.Equal(17, result.V); Assert.Equal(2, result.Assignments); }
            Assert.Equal(1, factories); Assert.True(options.IsReadOnly); Assert.Equal(global, options.UnmappedMemberHandling);
        }
    }

    [Theory]
    [InlineData(XmlUnmappedMemberHandling.Skip)] [InlineData(XmlUnmappedMemberHandling.Disallow)]
    public void Nil_uses_global_host_policy_even_for_metadata_known_attribute_without_binding(XmlUnmappedMemberHandling global)
    {
        int factories = 0, callbacks = 0, queries = 0;
        var info = Info(global == XmlUnmappedMemberHandling.Skip ? XmlUnmappedMemberHandling.Disallow : XmlUnmappedMemberHandling.Skip,
            () => { factories++; return new Model(); }, _ => callbacks++, _ => callbacks++, _ => callbacks++, _ => callbacks++);
        var options = new XmlSerializerOptions { UnmappedMemberHandling = global, TypeInfoResolver = new Resolver(_ => { queries++; throw new Exception("no nil metadata query"); }) };
        string nil = $"<r xmlns:xsi='{Xsi}' xsi:nil='true' a='11'/>";
        for (int route = 0; route < 3; route++) foreach (bool typed in new[] { false, true })
        {
            if (global == XmlUnmappedMemberHandling.Disallow) Assert.Contains("{}a", Assert.Throws<XmlProcessingException>(() => Read(nil, options, info, route, typed)).Message);
            else Assert.Null(Read(nil, options, info, route, typed));
            Assert.Null(Read($"<r xmlns:xsi='{Xsi}' xsi:nil='true'/>", options, info, route, typed));
        }
        Assert.Equal(0, factories); Assert.Equal(0, callbacks); Assert.Equal(0, queries);
    }

    [Fact]
    public void Other_contract_owns_its_policy_and_unresolved_nested_nil_does_not_force_metadata()
    {
        int queries = 0;
        XmlSerializerOptions Options(XmlUnmappedMemberHandling global, XmlUnmappedMemberHandling? childPolicy) => new() {
            UnmappedMemberHandling = global, TypeInfoResolver = new Resolver(t => { queries++; Assert.Equal(typeof(Other), t); return OtherInfo(childPolicy); }) };
        const string xml = "<r><Foreign><V>31</V><Noise/></Foreign></r>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, Options(XmlUnmappedMemberHandling.Disallow, null), Info(XmlUnmappedMemberHandling.Skip)));
        var copy = S.Deserialize(xml, Options(XmlUnmappedMemberHandling.Disallow, XmlUnmappedMemberHandling.Skip), Info(XmlUnmappedMemberHandling.Disallow));
        Assert.Equal(31, copy!.Foreign!.V); Assert.Equal(2, queries);
        int nilQueries = 0; var nilOptions = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { nilQueries++; throw new Exception("unreached child"); }) };
        var nil = S.Deserialize($"<r><Foreign xmlns:xsi='{Xsi}' xsi:nil='true' noise='x'/></r>", nilOptions, Info(XmlUnmappedMemberHandling.Disallow));
        Assert.Null(nil!.Foreign); Assert.Equal(0, nilQueries);
    }

    [Fact]
    public void Explicit_exact_type_policy_follows_self_foreign_list_and_dictionary_without_cache_insertion()
    {
        int queries = 0, factories = 0, before = 0, after = 0;
        var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, TypeInfoResolver = new Resolver(t => { queries++; return t == typeof(Other) ? OtherInfo(null) : null; }) };
        var info = Info(XmlUnmappedMemberHandling.Skip, () => { factories++; return new Model(); }, onDeserializing: _ => before++, onDeserialized: _ => after++);
        const string xml = "<r a='11' noise='x'><V>17</V><Self><V>18</V><Noise/></Self><Items><Item noise='x'><V>19</V></Item></Items><Map><Entry key='k'><Value><V>20</V><Noise/></Value></Entry></Map><Foreign><Back><V>21</V><Noise/></Back></Foreign></r>";
        var result = S.Deserialize(xml, options, info)!;
        Assert.Equal(11, result.A); Assert.Equal(17, result.V); Assert.Equal(18, result.Self!.V); Assert.Equal(19, Assert.Single(result.Items!).V);
        Assert.Equal(20, result.Map!["k"].V); Assert.Equal(21, result.Foreign!.Back!.V); Assert.Equal(5, factories); Assert.Equal(5, before); Assert.Equal(5, after); Assert.Equal(1, queries);
        Assert.Throws<NotSupportedException>(() => S.Deserialize<Model>("<r/>", options)); Assert.Equal(2, queries);
        Assert.Throws<NotSupportedException>(() => S.Deserialize<Model>("<r/>", options)); Assert.Equal(2, queries);
    }

    [Theory]
    [InlineData("<r><Items noise='x'/></r>", true)]
    [InlineData("<r><Items><Extra/></Items></r>", true)]
    [InlineData("<r><Map><Entry key='k' noise='x'><Value><V>17</V></Value></Entry></Map></r>", true)]
    [InlineData("<r><Map><Entry xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' key='k' xsi:nil='false'><Value/></Entry></Map></r>", false)]
    [InlineData("<r><Map><Entry xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' key='k' xsi:nil='true'><Value/></Entry></Map></r>", false)]
    public void Parent_skip_does_not_relax_collection_or_entry_hosts(string xml, bool relaxedGlobalAllows)
    {
        var info = Info(XmlUnmappedMemberHandling.Skip);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info));
        if (relaxedGlobalAllows) {
            var result = S.Deserialize(xml, new XmlSerializerOptions(), info)!;
            if (result.Map is not null) Assert.Equal(17, result.Map["k"].V);
            else Assert.Empty(result.Items!);
        }
        else Assert.Contains("xsi:nil", Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions(), info)).Message);
        var scalar = new XmlTypeInfo<int>("i", null, []);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<i noise='x'>17</i>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, scalar));
        Assert.Equal(17, S.Deserialize("<i noise='x'>17</i>", new XmlSerializerOptions(), scalar));
    }

    [Theory]
    [InlineData("depth")] [InlineData("document")] [InlineData("entity")] [InlineData("dtd")]
    public void Skipped_subtrees_keep_native_security_limits_with_same_byte_positive_controls(string policy)
    {
        string xml = policy switch {
            "depth" => "<r><Noise><x><y/></x></Noise><V>17</V></r>",
            "document" => "<r><Noise>" + new string('x', 200) + "</Noise><V>17</V></r>",
            _ => "<!DOCTYPE r [<!ENTITY e 'abcdefghij'>]><r><Noise>&e;</Noise><V>17</V></r>" };
        var strict = new XmlSerializerOptions { AllowDtd = !string.Equals(policy, "dtd", StringComparison.Ordinal), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        if (string.Equals(policy, "depth", StringComparison.Ordinal)) strict.MaxDepth = 2;
        if (string.Equals(policy, "document", StringComparison.Ordinal)) strict.MaxCharactersInDocument = 32;
        if (string.Equals(policy, "entity", StringComparison.Ordinal)) strict.MaxCharactersFromEntities = 1;
        var info = Info(XmlUnmappedMemberHandling.Skip);
        Assert.Throws<XmlProcessingException>(() => Read(xml, strict, info, 1, false));
        var copy = Read(xml, new XmlSerializerOptions { AllowDtd = true, MaxDepth = 8, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128 }, info, 1, false)!;
        Assert.Equal(17, copy.V);
    }

    [Theory]
    [InlineData("<r><Noise><p:x/></Noise></r>")]
    [InlineData("<r><Noise a='1' a='2'/></r>")]
    [InlineData("<!DOCTYPE r [<!ENTITY e SYSTEM 'file:///not-permitted'>]><r><Noise>&e;</Noise></r>")]
    public void Skip_cannot_legalize_namespace_duplicate_attribute_or_external_entity_failures(string xml)
    {
        Assert.Throws<XmlProcessingException>(() => Read(xml, new XmlSerializerOptions { AllowDtd = true }, Info(XmlUnmappedMemberHandling.Skip), 2, true));
    }

    [Fact]
    public void Required_duplicates_text_names_and_callback_effects_retain_their_rules()
    {
        var trace = new List<string>();
        var info = Info(XmlUnmappedMemberHandling.Skip, () => { trace.Add("factory"); return new Model(); },
            _ => trace.Add("before-write"), _ => trace.Add("after-write"), _ => trace.Add("before-read"), _ => trace.Add("after-read"), required: true);
        Assert.Contains("<V>17</V>", S.Serialize(new Model { V = 17 }, new XmlSerializerOptions(), info));
        Assert.Equal(new[] { "before-write", "after-write" }, trace, StringComparer.Ordinal); trace.Clear();
        var copy = S.Deserialize("<r a='11' xmlns:q='urn:q'><V>17</V><v>not an int</v><q:V>not an int</q:V><Noise/></r>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info)!;
        Assert.Equal(11, copy.A); Assert.Equal(17, copy.V); Assert.Equal(2, copy.Assignments); Assert.Equal(new[] { "factory", "before-read", "after-read" }, trace, StringComparer.Ordinal);
        foreach (var xml in new[] { "<r><Noise/></r>", "<r><V>17</V><V>18</V></r>", "<r>unexpected text<V>17</V></r>" }) {
            trace.Clear(); Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions(), info)); Assert.Equal(new[] { "factory", "before-read" }, trace, StringComparer.Ordinal);
        }
        var failure = new IOException("hook");
        var throwing = Info(XmlUnmappedMemberHandling.Skip, onDeserializing: _ => throw failure, onDeserialized: _ => throw new Exception("no finally hook"));
        Assert.Same(failure, Assert.Throws<IOException>(() => S.Deserialize("<r><Noise/></r>", new XmlSerializerOptions(), throwing)));
    }

    [Theory]
    [InlineData(0, false)] [InlineData(1, false)] [InlineData(2, false)]
    [InlineData(0, true)] [InlineData(1, true)] [InlineData(2, true)]
    public void Explicit_override_and_actual_converter_reject_before_payload_even_null_nil_and_writes(int route, bool typed)
    {
        int factories = 0, hooks = 0; var converter = new Converter();
        var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        foreach (var policy in new[] { XmlUnmappedMemberHandling.Skip, XmlUnmappedMemberHandling.Disallow })
        foreach (bool callbacks in new[] { false, true }) {
            var info = Info(policy, () => { factories++; return new Model(); }, onSerializing: callbacks ? _ => hooks++ : null);
            string expected = callbacks ? "Lifecycle callbacks cannot be combined with an opaque converter." : ConverterError;
            foreach (bool nil in new[] { false, true }) {
                string xml = nil ? $"<r xmlns:xsi='{Xsi}' xsi:nil='true'/>" : "<r/>";
                Assert.Equal(expected, Assert.Throws<NotSupportedException>(() => Read(xml, options, info, route, typed)).Message);
                Assert.Equal(expected, Assert.Throws<NotSupportedException>(() => Write(nil ? null : new Model(), options, info, route, typed)).Message);
            }
        }
        Assert.Equal(0, factories); Assert.Equal(0, hooks); Assert.Equal(0, converter.Reads); Assert.Equal(0, converter.Writes);
    }

    [Fact]
    public void Converter_first_default_path_does_not_resolve_unselected_override_and_legacy_explicit_still_works()
    {
        int queries = 0; var converter = new Converter();
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { queries++; return Info(XmlUnmappedMemberHandling.Disallow); }) };
        options.Converters.Add(converter);
        Assert.Contains("converted=\"yes\"", S.Serialize(new Model(), options));
        Assert.Equal(22, S.Deserialize<Model>("<Model unknown='converter-owned'/>", options)!.V);
        var legacy = new XmlTypeInfo<Model>("r", () => throw new Exception("opaque factory"), []);
        Assert.Contains("converted=\"yes\"", S.Serialize(new Model(), options, legacy));
        Assert.Equal(22, S.Deserialize("<r/>", options, legacy)!.V); Assert.Equal(0, queries); Assert.Equal(2, converter.Reads); Assert.Equal(2, converter.Writes);
    }

    [Fact]
    public void Nonpublic_and_abstract_manual_factories_remain_admitted()
    {
        var privateInfo = Info(XmlUnmappedMemberHandling.Skip);
        Assert.Equal(17, S.Deserialize("<r><V>17</V><Noise/></r>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, privateInfo)!.V);
        int factories = 0;
        var info = new XmlTypeInfo<Abstract>("a", () => { factories++; return new Concrete(); }, [new("V", typeof(int), o => ((Abstract)o).V, (o, v) => ((Abstract)o).V = (int)v!)], "", null, null, null, null, XmlUnmappedMemberHandling.Skip);
        Assert.Equal(31, Assert.IsType<Concrete>(S.Deserialize("<a><Noise/><V>31</V></a>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info)).V); Assert.Equal(1, factories);
    }

    [Fact]
    public void Immutable_replacements_are_cached_per_actual_options_not_per_type_or_operation()
    {
        int sources = 0, leftCalls = 0, rightCalls = 0;
        var source = new XmlTypeInfo<Model>("r", () => new Model(), Members());
        var resolver = new Resolver(t => { Assert.Equal(typeof(Model), t); Interlocked.Increment(ref sources); return source; });
        XmlTypeInfo Replace(XmlUnmappedMemberHandling policy) => new(typeof(Model), "r", source.CreateObject, source.Properties, "", null, null, null, null, policy);
        var left = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, TypeInfoResolver = resolver.WithAddedModifier(_ => { Interlocked.Increment(ref leftCalls); return Replace(XmlUnmappedMemberHandling.Skip); }) };
        var right = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(_ => { Interlocked.Increment(ref rightCalls); return Replace(XmlUnmappedMemberHandling.Disallow); }) };
        Parallel.For(0, 16, _ => {
            Assert.Equal(17, S.Deserialize<Model>("<r><Noise/><V>17</V></r>", left)!.V);
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>("<r><Noise/><V>17</V></r>", right));
        });
        Assert.Equal(2, sources); Assert.Equal(1, leftCalls); Assert.Equal(1, rightCalls); Assert.Null(source.UnmappedMemberHandling);
    }

    private static XmlTypeInfo<Model> Info(XmlUnmappedMemberHandling? policy, Func<Model>? factory = null,
        Action<object>? onSerializing = null, Action<object>? onSerialized = null, Action<object>? onDeserializing = null, Action<object>? onDeserialized = null, bool required = false) =>
        new("r", factory ?? (() => new Model()), Members(required), "", onSerializing, onSerialized, onDeserializing, onDeserialized, policy);
    private static XmlPropertyInfo[] Members(bool required = false) => [
        new("a", typeof(int), o => ((Model)o).A, (o, v) => { ((Model)o).A = (int)v!; ((Model)o).Assignments++; }, XmlMemberKind.Attribute),
        new("V", typeof(int), o => ((Model)o).V, (o, v) => { ((Model)o).V = (int)v!; ((Model)o).Assignments++; }, XmlMemberKind.Element, "", required),
        new("Self", typeof(Model), o => ((Model)o).Self, (o, v) => ((Model)o).Self = (Model?)v),
        new("Items", typeof(List<Model>), o => ((Model)o).Items, (o, v) => ((Model)o).Items = (List<Model>?)v),
        new("Map", typeof(Dictionary<string, Model>), o => ((Model)o).Map, (o, v) => ((Model)o).Map = (Dictionary<string, Model>?)v),
        new("Foreign", typeof(Other), o => ((Model)o).Foreign, (o, v) => ((Model)o).Foreign = (Other?)v) ];
    private static XmlTypeInfo<Other> OtherInfo(XmlUnmappedMemberHandling? policy) => new("other", () => new Other(), [
        new("V", typeof(int), o => ((Other)o).V, (o, v) => ((Other)o).V = (int)v!),
        new("Back", typeof(Model), o => ((Other)o).Back, (o, v) => ((Other)o).Back = (Model?)v) ], "", null, null, null, null, policy);
    private static Model? Read(string xml, XmlSerializerOptions options, XmlTypeInfo<Model> info, int route, bool typed)
    {
        if (route == 0) return typed ? S.Deserialize(xml, options, info) : (Model?)S.Deserialize(xml, options, (XmlTypeInfo)info);
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        if (route == 2) return typed ? S.Deserialize(bytes.AsSpan(), options, info) : (Model?)S.Deserialize(bytes.AsSpan(), options, (XmlTypeInfo)info);
        using var stream = new MemoryStream(bytes);
        try { return typed ? S.Deserialize(stream, options, info) : (Model?)S.Deserialize(stream, options, (XmlTypeInfo)info); }
        finally { Assert.True(stream.CanRead); }
    }
    private static string Write(Model? value, XmlSerializerOptions options, XmlTypeInfo<Model> info, int route, bool typed)
    {
        if (route == 0) return typed ? S.Serialize<Model>(value!, options, info) : S.Serialize((object?)value, options, (XmlTypeInfo)info);
        if (route == 1) return Encoding.UTF8.GetString(typed ? S.SerializeToUtf8Bytes<Model>(value!, options, info) : S.SerializeToUtf8Bytes((object?)value, options, (XmlTypeInfo)info));
        using var stream = new MemoryStream();
        try { if (typed) S.Serialize<Model>(stream, value!, options, info); else S.Serialize(stream, (object?)value, options, (XmlTypeInfo)info); return Encoding.UTF8.GetString(stream.ToArray()); }
        finally { Assert.True(stream.CanWrite); }
    }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class Converter : XmlConverter<Model>
    {
        public int Reads, Writes;
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) { Writes++; writer.WriteAttributeString("converted", "yes"); }
        public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.Skip(); return new Model { V = 22 }; }
    }
    private sealed class Model { public int A, V, Assignments; public Model? Self; public List<Model>? Items; public Dictionary<string, Model>? Map; public Other? Foreign; }
    private sealed class Other { public int V; public Model? Back; }
    private abstract class Abstract { public int V; }
    private sealed class Concrete : Abstract;
}
