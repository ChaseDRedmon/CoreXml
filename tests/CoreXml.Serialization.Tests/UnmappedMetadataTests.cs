using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class UnmappedMetadataTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string KindError = "Unmapped-member handling requires a non-scalar, non-enumerable class contract.";
    private const string ConverterError = "Unmapped-member handling cannot be combined with an opaque converter.";

    [Test]
    public void Exact_additive_constructors_are_required_and_the_nullable_override_is_immutable()
    {
        var common = new[] { typeof(string), typeof(Func<Model>), typeof(IEnumerable<XmlPropertyInfo>), typeof(string) };
        var untyped = new[] { typeof(Type), typeof(string), typeof(Func<object>), typeof(IEnumerable<XmlPropertyInfo>), typeof(string) };
        var actions = Enumerable.Repeat(typeof(Action<object>), 4).ToArray();
        Check(typeof(XmlTypeInfo<Model>), common); Check(typeof(XmlTypeInfo), untyped);
        void Check(Type type, Type[] original)
        {
            var publicCtors = type.GetConstructors(); publicCtors.Length.ShouldBe(type.IsGenericType ? 6 : 5);
            var handlerSignature = original.Append(type.IsGenericType ? typeof(Action<Utf8XmlWriter, Model>) : typeof(Action<Utf8XmlWriter, object>)).ToArray();
            var handlerCtor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, handlerSignature, null);
            handlerCtor.ShouldNotBeNull();
            handlerCtor.IsPublic.ShouldBe(type.IsGenericType);
            handlerCtor.IsFamilyAndAssembly.ShouldBe(!type.IsGenericType);
            handlerCtor.GetParameters().ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
            new NullabilityInfoContext().Create(handlerCtor.GetParameters()[type.IsGenericType ? 1 : 2]).ReadState.ShouldBe(NullabilityState.Nullable);
            // Remove only the exact additive handler signature; retain the five legacy signature oracles below.
            var ctors = publicCtors.Where(c => !c.Equals(handlerCtor)).OrderBy(c => c.GetParameters().Length).ToArray(); ctors.Length.ShouldBe(5);
            ctors[0].GetParameters().Select(p => p.ParameterType).ShouldBe(original);
            ctors[1].GetParameters().Select(p => p.ParameterType).ShouldBe(original.Concat(actions));
            ctors[2].GetParameters().Select(p => p.ParameterType).ShouldBe(original.Concat(actions).Append(typeof(XmlUnmappedMemberHandling?)));
            var creator = type.IsGenericType ? typeof(Func<object[], Model>) : typeof(Func<object[], object>);
            ctors[3].GetParameters().Select(p => p.ParameterType).ShouldBe(original.Concat(actions).Append(typeof(XmlUnmappedMemberHandling?)).Concat(new[] { creator, typeof(IEnumerable<XmlPropertyInfo>), typeof(IEnumerable<object>) }));
            ctors[4].GetParameters().Select(p => p.ParameterType).ShouldBe(ctors[3].GetParameters().Select(p => p.ParameterType).Append(typeof(IEnumerable<XmlPropertyInfo>)));
            ctors.Skip(1).SelectMany(c => c.GetParameters()).ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
            ctors[2].GetParameters()[^1].Name.ShouldBe("unmappedMemberHandling");
            ctors[0].GetParameters()[^1].IsOptional.ShouldBeTrue(); ctors[0].GetParameters()[^1].DefaultValue.ShouldBe("");
        }
        var property = typeof(XmlTypeInfo).GetProperty(nameof(XmlTypeInfo.UnmappedMemberHandling))!;
        property.PropertyType.ShouldBe(typeof(XmlUnmappedMemberHandling?)); property.CanWrite.ShouldBeFalse();
        new NullabilityInfoContext().Create(property).ReadState.ShouldBe(NullabilityState.Nullable);
        Action<object> a = _ => { }, b = _ => { }, c = _ => { }, d = _ => { };
        XmlPropertyInfo[] members = [new("V", typeof(int), o => ((Model)o).V, (o, v) => ((Model)o).V = (int)v!)];
        foreach (var info in new XmlTypeInfo[] {
            new(typeof(Model), "r", () => new Model(), members, "", a, b, c, d, XmlUnmappedMemberHandling.Skip),
            new XmlTypeInfo<Model>("r", () => new Model(), members, "", a, b, c, d, XmlUnmappedMemberHandling.Disallow) })
        {
            info.OnSerializing.ShouldBeSameAs(a); info.OnSerialized.ShouldBeSameAs(b); info.OnDeserializing.ShouldBeSameAs(c); info.OnDeserialized.ShouldBeSameAs(d);
            info.Properties.ShouldHaveSingleItem().ShouldBeSameAs(members[0]);
        }
        foreach (var info in new XmlTypeInfo[] { new(typeof(Model), "r", null, []), new(typeof(Model), "r", null, [], "", a, b, c, d), new XmlTypeInfo<Model>("r", null, []), new XmlTypeInfo<Model>("r", null, [], "", a, b, c, d) }) info.UnmappedMemberHandling.ShouldBeNull();
    }
    [TestCase(-1)] [TestCase(2)] [TestCase(int.MaxValue)]
    public void Enum_validation_follows_existing_argument_and_callback_validation(int invalid)
    {
        var value = (XmlUnmappedMemberHandling)invalid;
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => Info(value)).ParamName.ShouldBe("unmappedMemberHandling");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlTypeInfo(null!, "r", null, [], "", null, null, null, null, value)).ParamName.ShouldBe("type");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlTypeInfo(typeof(Model), "r", null, null!, "", null, null, null, null, value)).ParamName.ShouldBe("properties");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlTypeInfo(typeof(Model), "r", null, [null!], "", null, null, null, null, value));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo(typeof(int), "r", null, [], "", _ => { }, null, null, null, value)).Message.ShouldBe("Lifecycle callbacks require a non-scalar, non-enumerable class contract.");
    }
    [TestCase(typeof(int))] [TestCase(typeof(string))] [TestCase(typeof(Uri))] [TestCase(typeof(List<int>))]
    [TestCase(typeof(Dictionary<string, int>))] [TestCase(typeof(int[]))] [TestCase(typeof(Span<int>))]
    [TestCase(typeof(IEnumerable<int>))] [TestCase(typeof(void))] [TestCase(typeof(ValueTuple<int>))]
    public void Nonnull_override_rejects_unadmitted_kinds_but_null_preserves_legacy(Type type)
    {
        foreach (var handling in new[] { XmlUnmappedMemberHandling.Skip, XmlUnmappedMemberHandling.Disallow })
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo(type, "r", null, [], "", null, null, null, null, handling)).Message.ShouldBe(KindError);
        new XmlTypeInfo(type, "r", null, [], "", null, null, null, null, null).Type.ShouldBe(type);
    }
    [TestCase(0,false)] [TestCase(1,false)] [TestCase(2,false)]
    [TestCase(0,true)] [TestCase(1,true)] [TestCase(2,true)]
    public void Six_read_routes_use_override_or_actual_options_for_attributes_and_elements(int route, bool typed)
    {
        foreach (var global in new[] { XmlUnmappedMemberHandling.Skip, XmlUnmappedMemberHandling.Disallow })
        foreach (var policy in new XmlUnmappedMemberHandling?[] { null, XmlUnmappedMemberHandling.Skip, XmlUnmappedMemberHandling.Disallow })
        foreach (var xml in new[] { "<r a='11' noise='x'><V>17</V></r>", "<r a='11'><V>17</V><Noise><ignored>not an int</ignored></Noise></r>" })
        {
            int factories = 0; var info = Info(policy, () => { factories++; return new Model(); });
            var options = new XmlSerializerOptions { UnmappedMemberHandling = global };
            if ((policy ?? global) == XmlUnmappedMemberHandling.Disallow) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(xml, options, info, route, typed)).Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
            else { var result = Read(xml, options, info, route, typed).ShouldBeOfType<Model>(); result.A.ShouldBe(11); result.V.ShouldBe(17); result.Assignments.ShouldBe(2); }
            factories.ShouldBe(1); options.IsReadOnly.ShouldBeTrue(); options.UnmappedMemberHandling.ShouldBe(global);
        }
    }
    [TestCase(XmlUnmappedMemberHandling.Skip)] [TestCase(XmlUnmappedMemberHandling.Disallow)]
    public void Nil_uses_global_host_policy_even_for_metadata_known_attribute_without_binding(XmlUnmappedMemberHandling global)
    {
        int factories = 0, callbacks = 0, queries = 0;
        var info = Info(global == XmlUnmappedMemberHandling.Skip ? XmlUnmappedMemberHandling.Disallow : XmlUnmappedMemberHandling.Skip,
            () => { factories++; return new Model(); }, _ => callbacks++, _ => callbacks++, _ => callbacks++, _ => callbacks++);
        var options = new XmlSerializerOptions { UnmappedMemberHandling = global, TypeInfoResolver = new Resolver(_ => { queries++; throw new Exception("no nil metadata query"); }) };
        string nil = $"<r xmlns:xsi='{Xsi}' xsi:nil='true' a='11'/>";
        for (int route = 0; route < 3; route++) foreach (bool typed in new[] { false, true })
        {
            if (global == XmlUnmappedMemberHandling.Disallow) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(nil, options, info, route, typed)).Message.ShouldContain("{}a",Shouldly.Case.Sensitive);
            else Read(nil, options, info, route, typed).ShouldBeNull();
            Read($"<r xmlns:xsi='{Xsi}' xsi:nil='true'/>", options, info, route, typed).ShouldBeNull();
        }
        factories.ShouldBe(0); callbacks.ShouldBe(0); queries.ShouldBe(0);
    }

    [Test]
    public void Other_contract_owns_its_policy_and_unresolved_nested_nil_does_not_force_metadata()
    {
        int queries = 0;
        XmlSerializerOptions Options(XmlUnmappedMemberHandling global, XmlUnmappedMemberHandling? childPolicy) => new() {
            UnmappedMemberHandling = global, TypeInfoResolver = new Resolver(t => { queries++; t.ShouldBe(typeof(Other)); return OtherInfo(childPolicy); }) };
        const string xml = "<r><Foreign><V>31</V><Noise/></Foreign></r>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, Options(XmlUnmappedMemberHandling.Disallow, null), Info(XmlUnmappedMemberHandling.Skip)));
        var copy = S.Deserialize(xml, Options(XmlUnmappedMemberHandling.Disallow, XmlUnmappedMemberHandling.Skip), Info(XmlUnmappedMemberHandling.Disallow));
        copy!.Foreign!.V.ShouldBe(31); queries.ShouldBe(2);
        int nilQueries = 0; var nilOptions = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { nilQueries++; throw new Exception("unreached child"); }) };
        var nil = S.Deserialize($"<r><Foreign xmlns:xsi='{Xsi}' xsi:nil='true' noise='x'/></r>", nilOptions, Info(XmlUnmappedMemberHandling.Disallow));
        nil!.Foreign.ShouldBeNull(); nilQueries.ShouldBe(0);
    }

    [Test]
    public void Explicit_exact_type_policy_follows_self_foreign_list_and_dictionary_without_cache_insertion()
    {
        int queries = 0, factories = 0, before = 0, after = 0;
        var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, TypeInfoResolver = new Resolver(t => { queries++; return t == typeof(Other) ? OtherInfo(null) : null; }) };
        var info = Info(XmlUnmappedMemberHandling.Skip, () => { factories++; return new Model(); }, onDeserializing: _ => before++, onDeserialized: _ => after++);
        const string xml = "<r a='11' noise='x'><V>17</V><Self><V>18</V><Noise/></Self><Items><Item noise='x'><V>19</V></Item></Items><Map><Entry key='k'><Value><V>20</V><Noise/></Value></Entry></Map><Foreign><Back><V>21</V><Noise/></Back></Foreign></r>";
        var result = S.Deserialize(xml, options, info)!;
        result.A.ShouldBe(11); result.V.ShouldBe(17); result.Self!.V.ShouldBe(18); (result.Items!).ShouldHaveSingleItem().V.ShouldBe(19);
        result.Map!["k"].V.ShouldBe(20); result.Foreign!.Back!.V.ShouldBe(21); factories.ShouldBe(5); before.ShouldBe(5); after.ShouldBe(5); queries.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<Model>("<r/>", options)); queries.ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<Model>("<r/>", options)); queries.ShouldBe(2);
    }
    [TestCase("<r><Items noise='x'/></r>",true)]
    [TestCase("<r><Items><Extra/></Items></r>",true)]
    [TestCase("<r><Map><Entry key='k' noise='x'><Value><V>17</V></Value></Entry></Map></r>",true)]
    [TestCase("<r><Map><Entry xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' key='k' xsi:nil='false'><Value/></Entry></Map></r>",false)]
    [TestCase("<r><Map><Entry xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' key='k' xsi:nil='true'><Value/></Entry></Map></r>",false)]
    public void Parent_skip_does_not_relax_collection_or_entry_hosts(string xml, bool relaxedGlobalAllows)
    {
        var info = Info(XmlUnmappedMemberHandling.Skip);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info));
        if (relaxedGlobalAllows) {
            var result = S.Deserialize(xml, new XmlSerializerOptions(), info)!;
            if (result.Map is not null) result.Map["k"].V.ShouldBe(17);
            else (result.Items!).ShouldBeEmpty();
        }
        else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions(), info)).Message.ShouldContain("xsi:nil",Shouldly.Case.Sensitive);
        var scalar = new XmlTypeInfo<int>("i", null, []);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<i noise='x'>17</i>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, scalar));
        S.Deserialize("<i noise='x'>17</i>", new XmlSerializerOptions(), scalar).ShouldBe(17);
    }
    [TestCase("depth")] [TestCase("document")] [TestCase("entity")] [TestCase("dtd")]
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
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(xml, strict, info, 1, false));
        var copy = Read(xml, new XmlSerializerOptions { AllowDtd = true, MaxDepth = 8, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128 }, info, 1, false)!;
        copy.V.ShouldBe(17);
    }
    [TestCase("<r><Noise><p:x/></Noise></r>")]
    [TestCase("<r><Noise a='1' a='2'/></r>")]
    [TestCase("<!DOCTYPE r [<!ENTITY e SYSTEM 'file:///not-permitted'>]><r><Noise>&e;</Noise></r>")]
    public void Skip_cannot_legalize_namespace_duplicate_attribute_or_external_entity_failures(string xml)
    {
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(xml, new XmlSerializerOptions { AllowDtd = true }, Info(XmlUnmappedMemberHandling.Skip), 2, true));
    }

    [Test]
    public void Required_duplicates_text_names_and_callback_effects_retain_their_rules()
    {
        var trace = new List<string>();
        var info = Info(XmlUnmappedMemberHandling.Skip, () => { trace.Add("factory"); return new Model(); },
            _ => trace.Add("before-write"), _ => trace.Add("after-write"), _ => trace.Add("before-read"), _ => trace.Add("after-read"), required: true);
        S.Serialize(new Model { V = 17 }, new XmlSerializerOptions(), info).ShouldContain("<V>17</V>",Shouldly.Case.Sensitive);
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before-write", "after-write" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); trace.Clear();
        var copy = S.Deserialize("<r a='11' xmlns:q='urn:q'><V>17</V><v>not an int</v><q:V>not an int</q:V><Noise/></r>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info)!;
        copy.A.ShouldBe(11); copy.V.ShouldBe(17); copy.Assignments.ShouldBe(2); NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "factory", "before-read", "after-read" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        foreach (var xml in new[] { "<r><Noise/></r>", "<r><V>17</V><V>18</V></r>", "<r>unexpected text<V>17</V></r>" }) {
            trace.Clear(); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions(), info)); NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "factory", "before-read" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        var failure = new IOException("hook");
        var throwing = Info(XmlUnmappedMemberHandling.Skip, onDeserializing: _ => throw failure, onDeserialized: _ => throw new Exception("no finally hook"));
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Deserialize("<r><Noise/></r>", new XmlSerializerOptions(), throwing)).ShouldBeSameAs(failure);
    }
    [TestCase(0,false)] [TestCase(1,false)] [TestCase(2,false)]
    [TestCase(0,true)] [TestCase(1,true)] [TestCase(2,true)]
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
                ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Read(xml, options, info, route, typed)).Message.ShouldBe(expected);
                ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Write(nil ? null : new Model(), options, info, route, typed)).Message.ShouldBe(expected);
            }
        }
        factories.ShouldBe(0); hooks.ShouldBe(0); converter.Reads.ShouldBe(0); converter.Writes.ShouldBe(0);
    }

    [Test]
    public void Converter_first_default_path_does_not_resolve_unselected_override_and_legacy_explicit_still_works()
    {
        int queries = 0; var converter = new Converter();
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { queries++; return Info(XmlUnmappedMemberHandling.Disallow); }) };
        options.Converters.Add(converter);
        S.Serialize(new Model(), options).ShouldContain("converted=\"yes\"",Shouldly.Case.Sensitive);
        S.Deserialize<Model>("<Model unknown='converter-owned'/>", options)!.V.ShouldBe(22);
        var legacy = new XmlTypeInfo<Model>("r", () => throw new Exception("opaque factory"), []);
        S.Serialize(new Model(), options, legacy).ShouldContain("converted=\"yes\"",Shouldly.Case.Sensitive);
        S.Deserialize("<r/>", options, legacy)!.V.ShouldBe(22); queries.ShouldBe(0); converter.Reads.ShouldBe(2); converter.Writes.ShouldBe(2);
    }

    [Test]
    public void Nonpublic_and_abstract_manual_factories_remain_admitted()
    {
        var privateInfo = Info(XmlUnmappedMemberHandling.Skip);
        S.Deserialize("<r><V>17</V><Noise/></r>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, privateInfo)!.V.ShouldBe(17);
        int factories = 0;
        var info = new XmlTypeInfo<Abstract>("a", () => { factories++; return new Concrete(); }, [new("V", typeof(int), o => ((Abstract)o).V, (o, v) => ((Abstract)o).V = (int)v!)], "", null, null, null, null, XmlUnmappedMemberHandling.Skip);
        S.Deserialize("<a><Noise/><V>31</V></a>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info).ShouldBeOfType<Concrete>().V.ShouldBe(31); factories.ShouldBe(1);
    }

    [Test]
    public void Immutable_replacements_are_cached_per_actual_options_not_per_type_or_operation()
    {
        int sources = 0, leftCalls = 0, rightCalls = 0;
        var source = new XmlTypeInfo<Model>("r", () => new Model(), Members());
        var resolver = new Resolver(t => { t.ShouldBe(typeof(Model)); Interlocked.Increment(ref sources); return source; });
        XmlTypeInfo Replace(XmlUnmappedMemberHandling policy) => new(typeof(Model), "r", source.CreateObject, source.Properties, "", null, null, null, null, policy);
        var left = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, TypeInfoResolver = resolver.WithAddedModifier(_ => { Interlocked.Increment(ref leftCalls); return Replace(XmlUnmappedMemberHandling.Skip); }) };
        var right = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(_ => { Interlocked.Increment(ref rightCalls); return Replace(XmlUnmappedMemberHandling.Disallow); }) };
        Parallel.For(0, 16, _ => {
            S.Deserialize<Model>("<r><Noise/><V>17</V></r>", left)!.V.ShouldBe(17);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>("<r><Noise/><V>17</V></r>", right));
        });
        sources.ShouldBe(2); leftCalls.ShouldBe(1); rightCalls.ShouldBe(1); source.UnmappedMemberHandling.ShouldBeNull();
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
        finally { stream.CanRead.ShouldBeTrue(); }
    }
    private static string Write(Model? value, XmlSerializerOptions options, XmlTypeInfo<Model> info, int route, bool typed)
    {
        if (route == 0) return typed ? S.Serialize<Model>(value!, options, info) : S.Serialize((object?)value, options, (XmlTypeInfo)info);
        if (route == 1) return Encoding.UTF8.GetString(typed ? S.SerializeToUtf8Bytes<Model>(value!, options, info) : S.SerializeToUtf8Bytes((object?)value, options, (XmlTypeInfo)info));
        using var stream = new MemoryStream();
        try { if (typed) S.Serialize<Model>(stream, value!, options, info); else S.Serialize(stream, (object?)value, options, (XmlTypeInfo)info); return Encoding.UTF8.GetString(stream.ToArray()); }
        finally { stream.CanWrite.ShouldBeTrue(); }
    }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class Converter : XmlConverter<Model>
    {
        public int Reads, Writes;
        public override void Write(global::CoreXml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) { Writes++; writer.WriteAttributeString("converted", "yes"); }
        public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.Skip(); return new Model { V = 22 }; }
    }
    private sealed class Model { public int A, V, Assignments; public Model? Self; public List<Model>? Items; public Dictionary<string, Model>? Map; public Other? Foreign; }
    private sealed class Other { public int V; public Model? Back; }
    private abstract class Abstract { public int V; }
    private sealed class Concrete : Abstract;
}
