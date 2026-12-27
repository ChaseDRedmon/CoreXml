using System.Diagnostics.CodeAnalysis;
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

public sealed class DirectionalIgnoreTests
{
    private const string Nil = "<r><v xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></r>";
    private static XmlPropertyInfo Member(Type type, XmlIgnoreCondition condition, XmlMemberKind kind = XmlMemberKind.Element,
        bool required = false, bool nullable = true, Func<object, object?>? get = null,
        Action<object, object?>? set = null, Func<object, object?, bool>? predicate = null) =>
        new("v", type, get ?? (o => ((DirectionalBox)o).Value), set ?? ((o, v) => ((DirectionalBox)o).Value = v),
            kind, "", required, 0, predicate, nullable, nullable, condition);
    private static XmlTypeInfo<DirectionalBox> Info(XmlPropertyInfo member) => new("r", () => new(), [member]);

    [Test]
    public void Local_directional_definitions_and_typed_factories_validate_without_invoking_user_code()
    {
        int probes = 0;
        foreach (var condition in new[] { XmlIgnoreCondition.WhenWriting, XmlIgnoreCondition.WhenReading })
        {
            var member = Member(typeof(string), condition, get: _ => { probes++; throw new Exception(); });
            member.IgnoreCondition.ShouldBe(condition);
            var typed = XmlPropertyInfo.Create<int>("v", _ => { probes++; throw new Exception(); }, null,
                XmlMemberKind.Element, "", false, 0, (_, _) => { probes++; throw new Exception(); }, condition);
            typed.IgnoreCondition.ShouldBe(condition);
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Member(typeof(string), condition, XmlMemberKind.Text));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlPropertyInfo.Create<int>("v", _ => 0, null,
                XmlMemberKind.Text, "", false, 0, null, condition));
        }
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Member(typeof(int), XmlIgnoreCondition.WhenReading, required: true, nullable: false));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlPropertyInfo.Create<int>("v", _ => 0, null,
            XmlMemberKind.Element, "", true, 0, null, XmlIgnoreCondition.WhenReading));
        probes.ShouldBe(0);
    }

    [Test]
    public void WhenWriting_gets_then_predicates_once_and_skips_all_downstream_effects_but_not_owned_faults()
    {
        foreach (var kind in new[] { XmlMemberKind.Element, XmlMemberKind.Attribute })
        foreach (bool include in new[] { false, true })
        {
            int gets = 0, predicates = 0;
            var options = new XmlSerializerOptions { RespectNullableAnnotations = true, DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
            var converter = new ObservedConverter(typeof(string)); options.Converters.Add(converter);
            var member = Member(typeof(string), XmlIgnoreCondition.WhenWriting, kind, nullable: false,
                get: _ => { gets++; return null; }, predicate: (_, v) => { predicates++; v.ShouldBeNull(); return include; });
            S.Serialize(new DirectionalBox(), options, Info(member)).ShouldBe("<r />");
            gets.ShouldBe(1); predicates.ShouldBe(1);
            converter.Writes.ShouldBe(0); converter.Comparisons.ShouldBe(0); converter.Reads.ShouldBe(0);
            converter.TypeProbes.ShouldBe(1); // Only the root dispatch probe, no ignored-member probe.
        }
        var childResolver = new CountingResolver();
        S.Serialize(new DirectionalBox(), new XmlSerializerOptions { TypeInfoResolver = childResolver },
            Info(Member(typeof(DirectionalChild), XmlIgnoreCondition.WhenWriting, get: _ => new DirectionalChild()))).ShouldBe("<r />");
        childResolver.Calls.ShouldBe(0);
        var oddConverter = new ObservedConverter(typeof(DirectionalOdd)); var oddOptions = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        oddOptions.Converters.Add(oddConverter);
        S.Serialize(new DirectionalBox { Value = default(DirectionalOdd) }, oddOptions,
            Info(Member(typeof(DirectionalOdd), XmlIgnoreCondition.WhenWriting, nullable: false))).ShouldBe("<r />");
        oddConverter.Comparisons.ShouldBe(0); oddConverter.Writes.ShouldBe(0); oddConverter.TypeProbes.ShouldBe(1);
        DirectionalOdd.Equalities = 0;
        var typed = XmlPropertyInfo.Create<DirectionalOdd>("v", _ => default, null, XmlMemberKind.Element, "", false, 0, null, XmlIgnoreCondition.WhenWriting);
        S.Serialize(new DirectionalBox(), new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }, Info(typed)).ShouldBe("<r />");
        DirectionalOdd.Equalities.ShouldBe(0);
        var fault = new ApplicationException("owned directional phase"); int predicatesAfterGet = 0;
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Serialize(new DirectionalBox(), new XmlSerializerOptions(),
            Info(Member(typeof(string), XmlIgnoreCondition.WhenWriting, get: _ => throw fault,
                predicate: (_, _) => { predicatesAfterGet++; return false; })))).ShouldBeSameAs(fault);
        predicatesAfterGet.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Serialize(new DirectionalBox(), new XmlSerializerOptions(),
            Info(Member(typeof(string), XmlIgnoreCondition.WhenWriting, predicate: (_, _) => throw fault)))).ShouldBeSameAs(fault);
        var trace = new List<string>();
        var lifecycle = new XmlTypeInfo<DirectionalBox>("r", () => new(), [Member(typeof(string), XmlIgnoreCondition.WhenWriting,
            get: _ => { trace.Add("get"); return "captured"; }, predicate: (_, v) => { v.ShouldBe("captured"); trace.Add("predicate"); return true; })], "",
            _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        S.Serialize(new DirectionalBox(), new XmlSerializerOptions(), lifecycle).ShouldBe("<r />");
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before", "get", "predicate", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var reading = new ObservedConverter(typeof(string)); var readOptions = new XmlSerializerOptions(); readOptions.Converters.Add(reading);
        ShouldlyTestExtensions.ShouldThrowExact<Exception>(() => S.Deserialize("<r><v>x</v></r>", readOptions,
            Info(Member(typeof(string), XmlIgnoreCondition.WhenWriting)))).Message.ShouldBe("ignored converter read");
        reading.Reads.ShouldBe(1);
    }

    [Test]
    public void Required_output_bypasses_WhenWriting_omission_not_predicate_NRT_or_XML_representation()
    {
        foreach (var kind in new[] { XmlMemberKind.Element, XmlMemberKind.Attribute })
        {
            var member = Member(typeof(int), XmlIgnoreCondition.WhenWriting, kind, required: true, nullable: false, get: _ => 0);
            S.Serialize(new DirectionalBox(), new XmlSerializerOptions(), Info(member)).ShouldBe(kind == XmlMemberKind.Element ? "<r><v>0</v></r>" : "<r v=\"0\" />");
            var blocked = Member(typeof(string), XmlIgnoreCondition.WhenWriting, kind, required: true, nullable: false, predicate: (_, _) => false);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new DirectionalBox(), new XmlSerializerOptions { RespectNullableAnnotations = true }, Info(blocked))).Message.ShouldBe("Required member 'v' cannot be suppressed by ShouldSerialize.");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new DirectionalBox(), new XmlSerializerOptions { RespectNullableAnnotations = true },
                Info(Member(typeof(string), XmlIgnoreCondition.WhenWriting, kind, required: true, nullable: false))));
        }
        S.Serialize(new DirectionalBox(), new XmlSerializerOptions { IgnoreNullValues = true },
            Info(Member(typeof(string), XmlIgnoreCondition.WhenWriting, required: true))).ShouldBe(Nil);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new DirectionalBox(), new XmlSerializerOptions(),
            Info(Member(typeof(string), XmlIgnoreCondition.WhenWriting, XmlMemberKind.Attribute, required: true))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r/>", new XmlSerializerOptions(),
            Info(Member(typeof(int), XmlIgnoreCondition.WhenWriting, required: true, nullable: false))));
        S.Deserialize("<r><v>9</v></r>", new XmlSerializerOptions(),
            Info(Member(typeof(int), XmlIgnoreCondition.WhenWriting, nullable: false)))!.Value.ShouldBe(9);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize("<r><v>not-an-int</v></r>", new XmlSerializerOptions(),
            Info(Member(typeof(int), XmlIgnoreCondition.WhenWriting, nullable: false))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(Nil, new XmlSerializerOptions { RespectNullableAnnotations = true },
            Info(Member(typeof(string), XmlIgnoreCondition.WhenWriting, nullable: false))));
    }

    [Test]
    public void WhenReading_writes_like_explicit_Never_under_actual_global_and_legacy_options()
    {
        foreach (var global in new[] { XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingDefault, XmlIgnoreCondition.WhenWritingNull })
        foreach (bool legacy in new[] { false, true })
        {
            if (legacy && global != XmlIgnoreCondition.Never) continue;
            var options = new XmlSerializerOptions { DefaultIgnoreCondition = global, IgnoreNullValues = legacy };
            S.Serialize(new DirectionalBox(), options, Info(Member(typeof(string), XmlIgnoreCondition.WhenReading))).ShouldBe(Nil);
            S.Serialize(new DirectionalBox { Value = 0 }, options,
                Info(Member(typeof(int), XmlIgnoreCondition.WhenReading, nullable: false))).ShouldBe("<r><v>0</v></r>");
            S.Serialize(new DirectionalBox(), options, Info(Member(typeof(string), XmlIgnoreCondition.WhenReading, XmlMemberKind.Attribute))).ShouldBe("<r />");
            S.Serialize(new DirectionalBox { Value = "x" }, options,
                Info(Member(typeof(string), XmlIgnoreCondition.WhenReading, predicate: (_, _) => false))).ShouldBe("<r />");
            var nrt = new XmlSerializerOptions(options) { RespectNullableAnnotations = true };
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new DirectionalBox(), nrt, Info(Member(typeof(string), XmlIgnoreCondition.WhenReading, nullable: false))));
        }
    }

    [Test]
    public void WhenReading_consumes_known_elements_and_attributes_before_conversion_creation_set_and_NRT()
    {
        foreach (var kind in new[] { XmlMemberKind.Element, XmlMemberKind.Attribute })
        {
            int sets = 0, gets = 0; var trace = new List<string>();
            var member = Member(typeof(int), XmlIgnoreCondition.WhenReading, kind, nullable: false,
                get: _ => { gets++; throw new Exception("read getter"); }, set: (_, _) => { sets++; throw new Exception("ignored setter"); });
            var keep = new XmlPropertyInfo("k", typeof(int), o => ((DirectionalBox)o).Keep, (o, v) => { trace.Add("set"); ((DirectionalBox)o).Keep = (int)v!; });
            var info = new XmlTypeInfo<DirectionalBox>("r", () => { trace.Add("create"); return new() { Value = 37 }; }, [member, keep], "",
                null, null, _ => trace.Add("before"), _ => trace.Add("after"));
            string input = kind == XmlMemberKind.Element
                ? "<r><v unknown='allowed'><nested>not-an-int</nested></v><k>8</k></r>"
                : "<r v='not-an-int'><k>8</k></r>";
            var read = S.Deserialize(input, new XmlSerializerOptions { RespectNullableAnnotations = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info)!;
            read.Value.ShouldBe(37); read.Keep.ShouldBe(8); gets.ShouldBe(0); sets.ShouldBe(0);
            NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "create", "before", "set", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        int childSets = 0;
        var converter = new ObservedConverter(typeof(DirectionalChild)); var resolver = new CountingResolver();
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver, RespectNullableAnnotations = true }; options.Converters.Add(converter);
        var child = Info(Member(typeof(DirectionalChild), XmlIgnoreCondition.WhenReading, nullable: false, set: (_, _) => childSets++));
        S.Deserialize("<r><v xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='not-a-boolean'><bad/></v></r>", options, child)!.Value.ShouldBeNull();
        converter.Reads.ShouldBe(0); converter.Writes.ShouldBe(0); resolver.Calls.ShouldBe(0); childSets.ShouldBe(0);
        // With no converter either, suppression must still precede child resolution/creation/callbacks.
        S.Deserialize("<r><v><bad/></v></r>", new XmlSerializerOptions { TypeInfoResolver = resolver }, child)!.Value.ShouldBeNull();
        resolver.Calls.ShouldBe(0); converter.TypeProbes.ShouldBe(1);
        var getterOnly = new XmlPropertyInfo("v", typeof(string), _ => "seed", null, XmlMemberKind.Element, "", false, 0, null, false, false, XmlIgnoreCondition.WhenReading);
        S.Deserialize(Nil, new XmlSerializerOptions { RespectNullableAnnotations = true }, Info(getterOnly)).ShouldNotBeNull();
    }

    [Test]
    public void Ignored_members_remain_known_but_duplicate_alias_unknown_and_lexical_security_failures_survive()
    {
        var info = Info(Member(typeof(int), XmlIgnoreCondition.WhenReading, nullable: false));
        var strict = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, PropertyNameCaseInsensitive = true };
        S.Deserialize("<r><V><unknown/></V></r><!--tail--><?done ok?>", strict, info).ShouldNotBeNull();
        string[] invalid = [
            "<r><v/><v/></r>", "<r><v/><V/></r>", "<r><v/><unknown/></r>", "<r unknown='1'><v/></r>",
            "<r><v xmlns='urn:other'/></r>", "<r v='1'/>", "<r><v><broken></v></r>", "<r><v><p:unbound/></v></r>",
            "<r><v>\u0001</v></r>", "<r><v a='1' a='2'/></r>", "<r><v>", "<r><v/></r><r/>", "<r><v/></r>tail",
            "<!DOCTYPE r [<!ENTITY x 'x'>]><r><v>&x;</v></r>",
            "<!DOCTYPE r [<!ENTITY x SYSTEM 'file:///must-not-be-opened'>]><r><v>&x;</v></r>"
        ];
        foreach (string input in invalid) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, strict, info));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r><v><a><b/></a></v></r>", new XmlSerializerOptions { MaxDepth = 2 }, info));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r><v>long ignored payload</v></r>", new XmlSerializerOptions { MaxCharactersInDocument = 12 }, info));
        // Entity policy is not relaxed by a high expansion allowance: DTD remains prohibited.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<!DOCTYPE r [<!ENTITY x 'expanded'>]><r><v>&x;</v></r>",
            new XmlSerializerOptions { MaxCharactersFromEntities = 100 }, info));
        const string entities = "<!DOCTYPE r [<!ENTITY x 'expanded'>]><r><v>&x;&x;</v></r>";
        S.Deserialize(entities, new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 100 }, info).ShouldNotBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(entities, new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 5 }, info));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<!DOCTYPE r [<!ENTITY x SYSTEM 'file:///must-not-be-opened'>]><r><v>&x;</v></r>",
            new XmlSerializerOptions { AllowDtd = true }, info));
        using var good = new MemoryStream(Encoding.UTF8.GetBytes("<r><v><a/></v></r>"));
        S.Deserialize(good, strict, info).ShouldNotBeNull(); good.CanRead.ShouldBeTrue();
        using var bad = new MemoryStream(Encoding.UTF8.GetBytes("<r><v/></r><r/>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bad, strict, info)); bad.CanRead.ShouldBeTrue();
        using var utf8 = new MemoryStream([.. Encoding.UTF8.GetBytes("<r><v>"), 0xff, .. Encoding.UTF8.GetBytes("</v></r>")]);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(utf8, strict, info)); utf8.CanRead.ShouldBeTrue();
        var attribute = Info(Member(typeof(int), XmlIgnoreCondition.WhenReading, XmlMemberKind.Attribute, nullable: false));
        S.Deserialize("<r v='not-an-int'/>", strict, attribute).ShouldNotBeNull();
        foreach (string input in new[] { "<r v='1' V='2'/>", "<r v='1' v='2'/>", "<r v='1' unknown='2'/>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, strict, attribute));
    }

    [Test]
    public void Creator_plans_reject_exact_ignored_slots_but_unassociated_setters_never_enter_the_gathered_assignment_order()
    {
        int calls = 0, sets = 0; var trace = new List<string>();
        var argument = new XmlPropertyInfo("id", typeof(int), o => ((DirectionalCreator)o).Id, null);
        var ignored = new XmlPropertyInfo("skip", typeof(int), o => ((DirectionalCreator)o).Skip, (_, _) => { sets++; throw new Exception("gathered ignored setter"); },
            XmlMemberKind.Element, "", false, 0, null, false, false, XmlIgnoreCondition.WhenReading);
        foreach (bool typed in new[] { false, true })
        {
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => _=typed
                ? new XmlTypeInfo<DirectionalCreator>("r", null, [ignored], "", null, null, null, null, null,
                    _ => { calls++; return new(0); }, [ignored], [0])
                : new XmlTypeInfo(typeof(DirectionalCreator), "r", null, [ignored], "", null, null, null, null, null,
                    _ => { calls++; return new DirectionalCreator(0); }, [ignored], [0]));
        }
        calls.ShouldBe(0);
        var keep = new XmlPropertyInfo("keep", typeof(int), o => ((DirectionalCreator)o).Keep, (o, v) => { trace.Add("set"); ((DirectionalCreator)o).Keep = (int)v!; });
        var info = new XmlTypeInfo<DirectionalCreator>("r", null, [argument, ignored, keep], "", null, null,
            _ => trace.Add("before"), _ => trace.Add("after"), null,
            a => { calls++; trace.Add("creator"); a.ShouldBe(new object?[] { 9 }); return new((int)a[0]!); }, [argument], [7], [argument]);
        var options = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
        var result = S.Deserialize("<r><skip>not-an-int</skip><keep>8</keep><id>9</id></r>", options, info)!;
        result.Id.ShouldBe(9); result.Skip.ShouldBe(37); result.Keep.ShouldBe(8); sets.ShouldBe(0); calls.ShouldBe(1);
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "creator", "before", "set", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r><skip/></r>", options, info)); calls.ShouldBe(1);
    }

    [Test]
    public void Reflection_rejects_required_Text_real_optional_and_init_associations_without_creating_models()
    {
        foreach (Type type in new[] { typeof(DirectionalRequired), typeof(DirectionalTextWrite), typeof(DirectionalTextRead),
            typeof(DirectionalArgumentRead), typeof(DirectionalOptionalRead), typeof(DirectionalInitRead), typeof(DirectionalRequiredSetRead) })
        {
            var failure = TestRecord.Exception(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type));
            failure.ShouldNotBeNull();
            (failure is NotSupportedException or InvalidOperationException).ShouldBeTrue(failure.ToString());
        }
        foreach (var info in new[] { ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(DirectionalArgumentWrite))!,
            new DirectionalDefault().GetTypeInfo(typeof(DirectionalArgumentWrite))!, new DirectionalMetadata().GetTypeInfo(typeof(DirectionalArgumentWrite))! })
        {
            info.ConstructorParameters.ShouldHaveSingleItem(); info.RequiredConstructorParameters.ShouldHaveSingleItem();
            var options = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<DirectionalArgumentWrite/>", options, info));
            var value = S.Deserialize("<DirectionalArgumentWrite><Id>9</Id></DirectionalArgumentWrite>", options, info).ShouldBeOfType<DirectionalArgumentWrite>();
            value.Id.ShouldBe(9); S.Serialize(value, options, info).ShouldBe("<DirectionalArgumentWrite />");
        }
        foreach (var info in new[] { ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(DirectionalSetsOrdinary))!,
            new DirectionalDefault().GetTypeInfo(typeof(DirectionalSetsOrdinary))!, new DirectionalMetadata().GetTypeInfo(typeof(DirectionalSetsOrdinary))! })
        {
            info.ConstructorParameters.ShouldHaveSingleItem().Name.ShouldBe("Id");
            var value = S.Deserialize("<DirectionalSetsOrdinary><Value>ignored</Value></DirectionalSetsOrdinary>", new XmlSerializerOptions(), info).ShouldBeOfType<DirectionalSetsOrdinary>();
            value.Id.ShouldBe(7); value.Value.ShouldBe("seed"); value.Sets.ShouldBe(0);
        }
    }

    [Test]
    public void Reflection_generated_and_manual_replacement_definitions_share_every_public_route_and_actual_options()
    {
        const string output = "<r><Skip>seed</Skip><Keep>8</Keep></r>";
        const string input = "<r><Drop>9</Drop><Skip><anything/></Skip><Keep>11</Keep></r>";
        foreach (int producer in new[] { 0, 1, 2, 3 })
        {
            var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
            XmlSerializerContext context = producer == 1 ? new DirectionalDefault(options) : new DirectionalMetadata(options);
            XmlTypeInfo definition = producer == 0 ? ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(DirectionalPacket))! : context.GetTypeInfo(typeof(DirectionalPacket))!;
            if (producer is 0 or 3)
            {
                var typed = new XmlTypeInfo<DirectionalPacket>("r", () => new(), definition.Properties);
                // This context is a resolver wrapper, not a new API or a CLR-attribute rediscovery path.
                options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
                definition = typed; context = new DefinitionContext(options, definition);
            }
            SafeIndentedWritingTests.AssertRoutes(new DirectionalPacket(), options, definition, context, output);
            AssertReadRoutes(input, options, definition, context, (DirectionalPacket p) => { p.Drop.ShouldBe(9); p.Skip.ShouldBe("seed"); p.Keep.ShouldBe(11); });
        }
        var original = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(DirectionalPacket))!;
        var replacement = new XmlTypeInfo<DirectionalPacket>("r", () => new(), [
            new XmlPropertyInfo("Drop", typeof(int), o => ((DirectionalPacket)o).Drop, (o,v) => ((DirectionalPacket)o).Drop = (int)v!),
            new XmlPropertyInfo("Skip", typeof(string), o => ((DirectionalPacket)o).Skip, (o,v) => ((DirectionalPacket)o).Skip = (string?)v,
                XmlMemberKind.Element, "", false, 0, null, true, true, XmlIgnoreCondition.WhenWriting)]);
        var actual = new XmlSerializerOptions { TypeInfoResolver = new Definitions(original), DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        actual.GetTypeInfo(typeof(DirectionalPacket)).ShouldBeSameAs(original);
        S.Serialize(new DirectionalPacket(), actual, replacement).ShouldBe("<r><Drop>7</Drop></r>");
        S.Serialize(new DirectionalPacket(), actual, (XmlTypeInfo)replacement).ShouldBe("<r><Drop>7</Drop></r>");
        S.Deserialize("<r><Skip>changed</Skip></r>", actual, replacement)!.Skip.ShouldBe("changed");
        actual.GetTypeInfo(typeof(DirectionalPacket)).ShouldBeSameAs(original);
        int modifications = 0;
        var modified = new XmlSerializerOptions { TypeInfoResolver = new Definitions(original).WithAddedModifier(_ => { modifications++; return replacement; }) };
        S.Serialize(new DirectionalPacket(), modified).ShouldBe("<r><Drop>7</Drop></r>");
        S.Deserialize<DirectionalPacket>("<r><Skip>changed</Skip></r>", modified)!.Skip.ShouldBe("changed");
        modifications.ShouldBe(1);
    }

    [Test]
    public void Directional_members_preserve_layout_opaque_converter_Text_nil_and_collection_value_boundaries()
    {
        foreach (bool indented in new[] { false, true })
        {
            int writes = 0; var options = new XmlSerializerOptions { WriteIndented = indented };
            options.Converters.Add(new FragmentConverter(() => writes++));
            var definition = new XmlTypeInfo<DirectionalBox>("r", () => new(), [
                new XmlPropertyInfo("space", typeof(string), _ => "preserve", null, XmlMemberKind.Attribute, "http://www.w3.org/XML/1998/namespace"),
                Member(typeof(int), XmlIgnoreCondition.WhenWriting, nullable: false, get: _ => 7),
                new XmlPropertyInfo("opaque", typeof(DirectionalChild), _ => new DirectionalChild(), null, XmlMemberKind.Element, "", false, 0, null, true, true, XmlIgnoreCondition.WhenReading),
                new XmlPropertyInfo("nil", typeof(string), _ => null, null, XmlMemberKind.Element, "", false, 0, null, true, true, XmlIgnoreCondition.WhenReading)]);
            S.Serialize(new DirectionalBox(), options, definition).ShouldBe("<r xml:space=\"preserve\"><opaque><e />tail</opaque><nil xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></r>");
            writes.ShouldBe(1);
            var text = new XmlTypeInfo<DirectionalBox>("r", () => new(), [new XmlPropertyInfo("text", typeof(string), _ => "head < tail", null, XmlMemberKind.Text)]);
            S.Serialize(new DirectionalBox(), options, text).ShouldBe("<r>head &lt; tail</r>");
            var collection = Info(Member(typeof(List<int>), XmlIgnoreCondition.WhenReading, get: _ => new List<int> { 0, 1 }));
            string n = Environment.NewLine;
            S.Serialize(new DirectionalBox(), options, collection).ShouldBe(indented ? "<r>" + n + "  <v>" + n + "    <Item>0</Item>" + n + "    <Item>1</Item>" + n + "  </v>" + n + "</r>" : "<r><v><Item>0</Item><Item>1</Item></v></r>");
            // Root converter dispatch is opaque even if the unused property is WhenWriting.
            var opaqueRoot = new XmlTypeInfo<DirectionalChild>("DirectionalChild", null, [
                new XmlPropertyInfo("unused", typeof(int), _ => throw new Exception("opaque root getter"), null,
                    XmlMemberKind.Element, "", false, 0, null, false, false, XmlIgnoreCondition.WhenWriting)]);
            S.Serialize(new DirectionalChild(), options, opaqueRoot).ShouldBe("<DirectionalChild><e />tail</DirectionalChild>");
            writes.ShouldBe(2);
        }
    }

    // Six API families x four input transports; shared by the actual source/PE generator fixture.
    internal static void AssertReadRoutes<T>(string xml, XmlSerializerOptions options, XmlTypeInfo definition,
        XmlSerializerContext context, Action<T> check)
    {
        var typed = definition as XmlTypeInfo<T> ?? new XmlTypeInfo<T>(definition.RootName.Name, () => (T)definition.CreateObject!(), definition.Properties, definition.RootName.Namespace);
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int family = 0; family < 6; family++)
        {
            object? text = family switch {
                0 => S.Deserialize<T>(xml, options), 1 => S.Deserialize(xml, typeof(T), options),
                2 => S.Deserialize(xml, options, typed), 3 => S.Deserialize(xml, options, definition),
                4 => S.Deserialize<T>(xml, context), _ => S.Deserialize(xml, typeof(T), context) };
            object? chars = family switch {
                0 => S.Deserialize<T>(xml.AsSpan(), options), 1 => S.Deserialize(xml.AsSpan(), typeof(T), options),
                2 => S.Deserialize(xml.AsSpan(), options, typed), 3 => S.Deserialize(xml.AsSpan(), options, definition),
                4 => S.Deserialize<T>(xml.AsSpan(), context), _ => S.Deserialize(xml.AsSpan(), typeof(T), context) };
            object? utf8 = family switch {
                0 => S.Deserialize<T>(bytes.AsSpan(), options), 1 => S.Deserialize(bytes.AsSpan(), typeof(T), options),
                2 => S.Deserialize(bytes.AsSpan(), options, typed), 3 => S.Deserialize(bytes.AsSpan(), options, definition),
                4 => S.Deserialize<T>(bytes.AsSpan(), context), _ => S.Deserialize(bytes.AsSpan(), typeof(T), context) };
            using var source = new MemoryStream(bytes);
            object? stream = family switch {
                0 => S.Deserialize<T>(source, options), 1 => S.Deserialize(source, typeof(T), options),
                2 => S.Deserialize(source, options, typed), 3 => S.Deserialize(source, options, definition),
                4 => S.Deserialize<T>(source, context), _ => S.Deserialize(source, typeof(T), context) };
            source.CanRead.ShouldBeTrue();
            foreach (object? value in new[] { text, chars, utf8, stream }) check(value.ShouldBeOfType<T>());
        }
    }

    private sealed class DefinitionContext(XmlSerializerOptions options, XmlTypeInfo definition) : XmlSerializerContext(options)
    { public override XmlTypeInfo? GetTypeInfo(Type type) => type == definition.Type ? definition : null; }
    private sealed class Definitions(params XmlTypeInfo[] definitions) : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => definitions.SingleOrDefault(d => d.Type == type); }
    private sealed class CountingResolver : IXmlTypeInfoResolver
    { public int Calls; public XmlTypeInfo? GetTypeInfo(Type type) { Calls++; throw new Exception("ignored child resolver"); } }
    private sealed class FragmentConverter(Action wrote) : XmlConverter<DirectionalChild>
    {
        public override DirectionalChild Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::CoreXml.CoreXmlWriter writer, DirectionalChild value, XmlSerializerOptions options)
        { wrote(); writer.Settings!.Indent.ShouldBeFalse(); writer.WriteStartElement("e"); writer.WriteEndElement(); writer.WriteString("tail"); }
    }
    private sealed class ObservedConverter(Type type) : XmlConverter
    {
        public int Reads, Writes, Comparisons, TypeProbes;
        public override Type Type { get { TypeProbes++; return type; } }
        internal override bool IsDefaultValue(object value) { Comparisons++; throw new Exception("ignored equality"); }
        internal override object? ReadCore(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw new Exception("ignored converter read"); }
        internal override void WriteCore(global::CoreXml.CoreXmlWriter writer, object value, XmlSerializerOptions options) { Writes++; throw new Exception("ignored converter write"); }
    }
}

public sealed class DirectionalBox { public object? Value; public int Keep; }
public sealed class DirectionalChild;
public struct DirectionalOdd : IEquatable<DirectionalOdd>
{ public static int Equalities; public bool Equals(DirectionalOdd other) { Equalities++; throw new Exception("ignored typed equality"); } }
public sealed class DirectionalCreator(int id) { public int Id { get; } = id; public int Skip { get; set; } = 37; public int Keep { get; set; } }
[XmlRoot("r")]
public sealed class DirectionalPacket
{
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)] public int Drop { get; set; } = 7;
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public string? Skip { get; set; } = "seed";
    public int Keep { get; set; } = 8;
}
public sealed class DirectionalRequired { [XmlRequired, XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public int Value { get; set; } }
public sealed class DirectionalTextWrite { [XmlText, XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)] public string? Value { get; set; } }
public sealed class DirectionalTextRead { [XmlText, XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public string? Value { get; set; } }
public sealed class DirectionalArgumentRead(int id) { [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public int Id { get; } = id; }
public sealed class DirectionalOptionalRead(int id = 7) { [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public int Id { get; } = id; }
public sealed class DirectionalInitRead(int id) { public int Id { get; } = id; [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public int Value { get; init; } }
public sealed class DirectionalRequiredSetRead(int id) { public int Id { get; } = id; [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public required string? Value { get; set; } }
public sealed class DirectionalArgumentWrite(int id) { [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)] public int Id { get; } = id; }
public sealed class DirectionalSetsOrdinary
{
    [SetsRequiredMembers] public DirectionalSetsOrdinary(int id = 7) { Id = id; value = "seed"; }
    public int Id { get; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public required string? Value { get => value; set { Sets++; this.value = value; } }
    private string? value;
    [XmlIgnore] public int Sets { get; private set; }
}
[XmlSerializable(typeof(DirectionalPacket)), XmlSerializable(typeof(DirectionalArgumentWrite)), XmlSerializable(typeof(DirectionalSetsOrdinary))]
public partial class DirectionalDefault : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(DirectionalPacket)), XmlSerializable(typeof(DirectionalArgumentWrite)), XmlSerializable(typeof(DirectionalSetsOrdinary))]
public partial class DirectionalMetadata : XmlSerializerContext;
