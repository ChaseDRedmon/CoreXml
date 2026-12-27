using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class MetadataTryQueryTests
{
    public sealed class Model { public int Value { get; set; } }
    private sealed class Other { }
    private static XmlTypeInfo Info(string root = "query", Type? type = null) => new(type ?? typeof(Model), root,
        () => new Model(), [new("Value", typeof(int), o => ((Model)o).Value, (o, v) => ((Model)o).Value = (int)v!)]);
    private sealed class Probe(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver
    {
        public int Calls;
        public XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Calls); return resolve(type); }
    }
    private static Exception Error(Action action) { var error = TestRecord.Exception(action); error.ShouldNotBeNull(); return error; }
    private static IEnumerable<string> Order(string first) => new[] { first }.Concat(new[] { "try", "get", "serializer" }.Where(e => !string.Equals(e, first, StringComparison.Ordinal)));
    private static void Invoke(string entry, XmlSerializerOptions options)
    {
        if (string.Equals(entry, "try", StringComparison.Ordinal)) options.TryGetTypeInfo(typeof(Model), out _);
        else if (string.Equals(entry, "get", StringComparison.Ordinal)) options.GetTypeInfo(typeof(Model));
        else Serializer.Serialize(new Model { Value = 17 }, options);
    }

    [Test]
    public void Public_shape_and_conditional_nullability_preserve_required_parameters_and_annotations()
    {
        var method = typeof(XmlSerializerOptions).GetMethod(nameof(XmlSerializerOptions.TryGetTypeInfo), [typeof(Type), typeof(XmlTypeInfo).MakeByRefType()])!;
        method.IsPublic.ShouldBeTrue(); method.IsStatic.ShouldBeFalse(); method.ReturnType.ShouldBe(typeof(bool)); method.GetGenericArguments().ShouldBeEmpty();
        var p = method.GetParameters(); p.Length.ShouldBe(2);
        p[0].Name.ShouldBe("type"); p[0].ParameterType.ShouldBe(typeof(Type));
        p[1].Name.ShouldBe("typeInfo"); p[1].ParameterType.ShouldBe(typeof(XmlTypeInfo).MakeByRefType());
        foreach (var parameter in p) { parameter.IsOptional.ShouldBeFalse(); parameter.HasDefaultValue.ShouldBeFalse(); }
        p[1].IsOut.ShouldBeTrue(); p[1].IsIn.ShouldBeFalse();
        var nullable = new NullabilityInfoContext(); nullable.Create(p[0]).ReadState.ShouldBe(NullabilityState.NotNull);
        nullable.Create(p[1]).WriteState.ShouldBe(NullabilityState.Nullable);
        p[1].GetCustomAttribute<NotNullWhenAttribute>()!.ReturnValue.ShouldBeTrue();
        var get = typeof(XmlSerializerOptions).GetMethod(nameof(XmlSerializerOptions.GetTypeInfo), [typeof(Type)])!;
        foreach (var attribute in new[] { typeof(RequiresUnreferencedCodeAttribute), typeof(RequiresDynamicCodeAttribute) })
            method.GetCustomAttribute(attribute)!.GetType().GetProperty("Message")!.GetValue(method.GetCustomAttribute(attribute)).ShouldBe(get.GetCustomAttribute(attribute)!.GetType().GetProperty("Message")!.GetValue(get.GetCustomAttribute(attribute)));
    }

    [Test]
    public void Null_type_leaves_mutable_and_seeded_frozen_options_untouched()
    {
        foreach (bool frozen in new[] { false, true })
        {
            var info = Info(); var probe = new Probe(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
            if (frozen) options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info);
            int calls = probe.Calls;
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => options.TryGetTypeInfo(null!, out _)).ParamName.ShouldBe("type");
            options.IsReadOnly.ShouldBe(frozen); probe.Calls.ShouldBe(calls);
            if (!frozen) options.WriteIndented = true;
            else { options.TryGetTypeInfo(typeof(Model), out var same).ShouldBeTrue(); same.ShouldBeSameAs(info); probe.Calls.ShouldBe(calls); }
        }
    }
    [TestCase("void")] [TestCase("open")] [TestCase("parameter")]
    [TestCase("byref")] [TestCase("pointer")] [TestCase("byreflike")]
    public void Invalid_roots_do_not_freeze_query_or_change_existing_cache(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), _ => typeof(Span<int>) };
        foreach (bool frozen in new[] { false, true })
        {
            var info = Info(); var probe = new Probe(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
            if (frozen) options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info);
            int calls = probe.Calls;
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => options.TryGetTypeInfo(type, out _)).Message.ShouldBe($"'{type}' cannot be used as an XML metadata root.");
            options.IsReadOnly.ShouldBe(frozen); probe.Calls.ShouldBe(calls);
            if (!frozen) options.WriteIndented = true;
            else { options.TryGetTypeInfo(typeof(Model), out var same).ShouldBeTrue(); same.ShouldBeSameAs(info); probe.Calls.ShouldBe(calls); }
        }
    }
    [TestCase("try")] [TestCase("get")] [TestCase("serializer")]
    public void Every_first_entry_shares_success_or_absence_without_fallback(string first)
    {
        foreach (bool miss in new[] { false, true })
        {
            var info = Info(); var probe = new Probe(_ => miss ? null : info); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
            Exception? missing = null;
            foreach (var entry in Order(first))
            {
                if (string.Equals(entry, "try", StringComparison.Ordinal))
                {
                    XmlTypeInfo? value = info;
                    options.TryGetTypeInfo(typeof(Model), out value).ShouldBe(!miss);
                    if (miss) value.ShouldBeNull(); else value.ShouldBeSameAs(info);
                }
                else if (miss)
                {
                    var error = Error(() => Invoke(entry, options)); missing ??= error; error.ShouldBeSameAs(missing);
                    error.ShouldBeOfType<NotSupportedException>(); error.Message.ShouldBe($"No XML contract was supplied for '{typeof(Model)}'.");
                }
                else if (string.Equals(entry, "get", StringComparison.Ordinal)) options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info);
                else Serializer.Serialize(new Model { Value = 11 }, options).ShouldBe("<query><Value>11</Value></query>");
            }
            options.IsReadOnly.ShouldBeTrue(); probe.Calls.ShouldBe(1);
            if (miss) { Error(() => options.GetTypeInfo(typeof(Model))).ShouldBeSameAs(missing); options.TryGetTypeInfo(typeof(Model), out var absent).ShouldBeFalse(); absent.ShouldBeNull(); }
            else Serializer.Deserialize<Model>("<query><Value>17</Value></query>", options)!.Value.ShouldBe(17);
            probe.Calls.ShouldBe(1);
        }
    }
    [TestCase("try")] [TestCase("get")] [TestCase("serializer")]
    public void Every_first_entry_shares_real_faults_and_never_turns_them_into_absence(string first)
    {
        foreach (var kind in new[] { "user", "io", "wrong", "modifier", "null-modifier" })
        {
            Exception sentinel = string.Equals(kind, "io", StringComparison.Ordinal) ? new IOException("resolver io") : new NotSupportedException("user resolver");
            var probe = new Probe(_ => kind switch { "wrong" => Info(type: typeof(Other)), "modifier" or "null-modifier" => Info(), _ => throw sentinel });
            IXmlTypeInfoResolver resolver = probe; int modifiers = 0;
            if (string.Equals(kind, "modifier", StringComparison.Ordinal)) resolver = resolver.WithAddedModifier(_ => { modifiers++; throw sentinel; });
            if (string.Equals(kind, "null-modifier", StringComparison.Ordinal)) resolver = resolver.WithAddedModifier(_ => { modifiers++; return null!; });
            var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; Exception? firstError = null;
            foreach (var entry in Order(first))
            {
                var error = Error(() => Invoke(entry, options)); firstError ??= error; error.ShouldBeSameAs(firstError);
                if (kind is "user" or "io" or "modifier") error.ShouldBeSameAs(sentinel); else error.ShouldBeOfType<InvalidOperationException>();
            }
            options.IsReadOnly.ShouldBeTrue(); probe.Calls.ShouldBe(1); modifiers.ShouldBe(kind is "modifier" or "null-modifier" ? 1 : 0);
        }
    }

    [Test]
    public void Default_reflection_errors_still_throw_while_scalar_serialization_bypasses_metadata()
    {
        foreach (bool getFirst in new[] { false, true })
        {
            var options = new XmlSerializerOptions();
            var error = getFirst ? Error(() => options.GetTypeInfo(typeof(int))) : Error(() => options.TryGetTypeInfo(typeof(int), out _));
            error.ShouldBeOfType<NotSupportedException>(); error.Message.ShouldContain("not a supported concrete object contract",Shouldly.Case.Sensitive);
            Error(() => options.TryGetTypeInfo(typeof(int), out _)).ShouldBeSameAs(error); Error(() => options.GetTypeInfo(typeof(int))).ShouldBeSameAs(error);
            Serializer.Serialize(17, options).ShouldBe("<Int32>17</Int32>");
        }
        var reflected = new XmlSerializerOptions();
        if (!reflected.TryGetTypeInfo(typeof(Model), out var info)) throw new Exception("Reflection must find Model.");
        info.Type.ShouldBe(typeof(Model)); info.Properties.ShouldHaveSingleItem();
    }

    [Test]
    public void Formatting_a_missing_type_can_fault_and_that_error_is_not_reported_as_false()
    {
        var awkward = new ThrowingType(); var probe = new Probe(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        var error = Error(() => options.TryGetTypeInfo(awkward, out _)); error.ShouldBeOfType<FormatException>();
        Error(() => options.TryGetTypeInfo(awkward, out _)).ShouldBeSameAs(error); Error(() => options.GetTypeInfo(awkward)).ShouldBeSameAs(error);
        probe.Calls.ShouldBe(1); awkward.Formats.ShouldBe(1); options.IsReadOnly.ShouldBeTrue();
    }
    private sealed class ThrowingType() : TypeDelegator(typeof(Model))
    { public int Formats; public override string ToString() { Formats++; throw new FormatException("type display failed"); } }
    [TestCase("success")] [TestCase("miss")] [TestCase("fault")] [TestCase("wrong")]
    public void Copy_keeps_collaborator_but_not_the_sources_success_absence_or_fault_cache(string state)
    {
        bool repaired = false; var failure = new IOException("sentinel"); var original = Info("original"); var changed = Info("changed");
        var probe = new Probe(_ => repaired ? changed : state switch { "success" => original, "miss" => null, "fault" => throw failure, _ => Info(type: typeof(Other)) });
        var source = new XmlSerializerOptions { TypeInfoResolver = probe }; Exception? sourceError = null;
        if (state is "fault" or "wrong") sourceError = Error(() => source.TryGetTypeInfo(typeof(Model), out _));
        else { source.TryGetTypeInfo(typeof(Model), out var old).ShouldBe(string.Equals(state, "success", StringComparison.Ordinal)); if (string.Equals(state, "success", StringComparison.Ordinal)) old.ShouldBeSameAs(original); else old.ShouldBeNull(); }
        repaired = true; var copy = new XmlSerializerOptions(source); copy.IsReadOnly.ShouldBeFalse(); copy.TypeInfoResolver.ShouldBeSameAs(probe); probe.Calls.ShouldBe(1);
        copy.TryGetTypeInfo(typeof(Model), out var fresh).ShouldBeTrue(); fresh.ShouldBeSameAs(changed); probe.Calls.ShouldBe(2);
        if (state is "fault" or "wrong") Error(() => source.TryGetTypeInfo(typeof(Model), out _)).ShouldBeSameAs(sourceError);
        else { source.TryGetTypeInfo(typeof(Model), out var old).ShouldBe(string.Equals(state, "success", StringComparison.Ordinal)); if (string.Equals(state, "success", StringComparison.Ordinal)) old.ShouldBeSameAs(original); else old.ShouldBeNull(); }
        probe.Calls.ShouldBe(2);
    }

    [Test]
    public void Success_miss_and_error_all_freeze_before_selected_resolution()
    {
        foreach (var state in new[] { "success", "miss", "fault" })
        {
            XmlSerializerOptions? options = null; var error = new IOException("resolver");
            var probe = new Probe(_ => { options!.IsReadOnly.ShouldBeTrue(); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.MaxDepth = 3);
                return state switch { "success" => Info(), "miss" => null, _ => throw error }; });
            options = new XmlSerializerOptions { TypeInfoResolver = probe };
            if (string.Equals(state, "fault", StringComparison.Ordinal)) Error(() => options.TryGetTypeInfo(typeof(Model), out _)).ShouldBeSameAs(error);
            else options.TryGetTypeInfo(typeof(Model), out _).ShouldBe(string.Equals(state, "success", StringComparison.Ordinal));
            options.IsReadOnly.ShouldBeTrue(); probe.Calls.ShouldBe(1);
        }
    }

    [Test]
    public void Query_does_not_dispatch_model_delegates_or_approve_an_opaque_converter()
    {
        int factories = 0, gets = 0, sets = 0, predicates = 0, conversions = 0; var trace = new List<string>();
        Func<object> factory = () => { factories++; return new Model { Value = -1 }; };
        var member = new XmlPropertyInfo("Value", typeof(int), o => { gets++; return ((Model)o).Value; }, (o, v) => { sets++; ((Model)o).Value = (int)v!; },
            XmlMemberKind.Element, "", false, 0, (_, _) => { predicates++; return true; });
        var info = new XmlTypeInfo(typeof(Model), "effects", factory, [member], "", o => trace.Add("W:" + ((Model)o).Value), o => trace.Add("w:" + ((Model)o).Value),
            o => trace.Add("R:" + ((Model)o).Value), o => trace.Add("r:" + ((Model)o).Value));
        var probe = new Probe(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = probe, Converters = { new EffectConverter(() => conversions++) } };
        options.TryGetTypeInfo(typeof(Model), out var found).ShouldBeTrue(); found.ShouldBeSameAs(info); info.CreateObject.ShouldBeSameAs(factory);
        ((factories, gets, sets, predicates, conversions)).ShouldBe((0, 0, 0, 0, 0)); trace.ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new Model(), options, info));
        Serializer.Serialize(new Model(), options).ShouldBe("<Model>opaque</Model>"); conversions.ShouldBe(1); trace.ShouldBeEmpty();
        var ordinary = new XmlSerializerOptions { TypeInfoResolver = probe };
        Serializer.Serialize(new Model { Value = 11 }, ordinary).ShouldBe("<effects><Value>11</Value></effects>");
        Serializer.Deserialize<Model>("<effects><Value>17</Value></effects>", ordinary)!.Value.ShouldBe(17);
        ((factories, gets, sets, predicates)).ShouldBe((1, 1, 1, 1)); NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "W:11", "w:11", "R:-1", "r:17" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    private sealed class EffectConverter(Action invoke) : XmlConverter<Model>
    {
        public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { invoke(); reader.ReadElementContentAsString(); return new(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) { invoke(); writer.WriteString("opaque"); }
    }

    [Test]
    public void Combined_resolver_and_modifiers_keep_first_winner_and_skip_normal_misses()
    {
        var first = Info("first"); var second = new Probe(_ => Info("second")); int modifiers = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(new Probe(_ => null), new Probe(_ => first), second)
            .WithAddedModifier(i => { modifiers++; return i; }) };
        options.TryGetTypeInfo(typeof(Model), out var selected).ShouldBeTrue(); selected.ShouldBeSameAs(first); second.Calls.ShouldBe(0); modifiers.ShouldBe(1);
        var miss = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(new Probe(_ => null), new Probe(_ => null))
            .WithAddedModifier(i => { modifiers++; return i; }) };
        miss.TryGetTypeInfo(typeof(Model), out var absent).ShouldBeFalse(); absent.ShouldBeNull(); modifiers.ShouldBe(1);
    }

    [Test]
    public void Context_resolver_keeps_original_options_and_generated_definition_identity()
    {
        var context = new OwnedOptionsContext(); var owner = context.Options; var selected = context.GetTypeInfo(typeof(ContextOptionsModel));
        var external = new XmlSerializerOptions { TypeInfoResolver = context };
        external.TryGetTypeInfo(typeof(ContextOptionsModel), out var info).ShouldBeTrue(); info.ShouldBeSameAs(selected);
        external.ShouldNotBeSameAs(owner); context.Options.ShouldBeSameAs(owner); owner.TypeInfoResolver.ShouldBeSameAs(context); external.TypeInfoResolver.ShouldBeSameAs(context);
        owner.TryGetTypeInfo(typeof(ContextOptionsModel), out var original).ShouldBeTrue(); original.ShouldBeSameAs(selected);
        var value = new ContextOptionsModel { Value = 17, Label = "eleven" }; var wire = Serializer.Serialize(value, external);
        var read = Serializer.Deserialize<ContextOptionsModel>(wire, external)!; read.Value.ShouldBe(17); read.Label.ShouldBe("eleven");
    }

    [Test]
    public void Explicit_root_and_self_recursion_bypass_and_do_not_repair_cached_absence()
    {
        int factories = 0; var local = new XmlTypeInfo(typeof(Loop), "local", () => { factories++; return new Loop(); },
            [new("Next", typeof(Loop), o => ((Loop)o).Next, (o, v) => ((Loop)o).Next = (Loop?)v)]);
        var probe = new Probe(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        Serializer.Serialize(new Loop { Next = new Loop() }, options, local).ShouldContain("<local>",Shouldly.Case.Sensitive); probe.Calls.ShouldBe(0);
        options.TryGetTypeInfo(typeof(Loop), out var absent).ShouldBeFalse(); absent.ShouldBeNull(); probe.Calls.ShouldBe(1);
        var read = Serializer.Deserialize("<local><Next/></local>", options, local).ShouldBeOfType<Loop>(); read.Next.ShouldNotBeNull(); factories.ShouldBe(2);
        options.TryGetTypeInfo(typeof(Loop), out absent).ShouldBeFalse(); absent.ShouldBeNull(); probe.Calls.ShouldBe(1);
        Error(() => options.GetTypeInfo(typeof(Loop))).ShouldBeOfType<NotSupportedException>();
    }
    private sealed class Loop { public Loop? Next { get; set; } }
    [TestCase("dtd")] [TestCase("internal")] [TestCase("depth")] [TestCase("document")] [TestCase("entity")] [TestCase("external")]
    public void Try_miss_freezing_preserves_security_reasons_positive_controls_and_borrowed_inputs(string policy)
    {
        foreach (bool stream in new[] { false, true })
        {
            var options = new XmlSerializerOptions { AllowDtd = policy is "internal" or "entity" or "external", TypeInfoResolver = new Probe(_ => null) };
            if (string.Equals(policy, "depth", StringComparison.Ordinal)) options.MaxDepth = 1;
            if (string.Equals(policy, "document", StringComparison.Ordinal)) options.MaxCharactersInDocument = 16;
            if (string.Equals(policy, "entity", StringComparison.Ordinal)) options.MaxCharactersFromEntities = 1;
            options.TryGetTypeInfo(typeof(Model), out var absent).ShouldBeFalse(); absent.ShouldBeNull();
            string xml = policy switch { "depth" => "<r><c/></r>", "document" => "<r>012345678901234567890123456789</r>",
                "external" => "<!DOCTYPE r SYSTEM 'urn:blocked'><r/>", "entity" => "<!DOCTYPE r [<!ENTITY x 'long'>]><r>&x;</r>", _ => "<!DOCTYPE r [<!ENTITY x 'ok'>]><r>&x;</r>" };
            if (string.Equals(policy, "internal", StringComparison.Ordinal)) Read(options, xml, stream).ShouldBe("ok");
            else
            {
                string reason = policy switch { "depth" => "XML element nesting limit exceeded.", "document" => "XML document character limit exceeded.", "entity" => "XML expanded entity character limit exceeded.",
                    "external" => "External XML entities and DTDs are not permitted.", _ => "DTD" };
                var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(options, xml, stream));
                error.ToString().ShouldContain(reason,Shouldly.Case.Sensitive);
                if (policy is "depth" or "document" or "entity")
                {
                    var cause = error.InnerException.ShouldBeOfType<CoreXml.Internal.Reader.ParserFailure>();
                    cause.RawMessage.ShouldBe(reason);
                    cause.Code.ShouldBe(policy switch
                    {
                        "depth" => CoreXml.Internal.Reader.ParserErrorCode.ElementNestingLimit,
                        "document" => CoreXml.Internal.Reader.ParserErrorCode.DocumentLimit,
                        _ => CoreXml.Internal.Reader.ParserErrorCode.EntityLimit
                    });
                }
                var relaxed = new XmlSerializerOptions(options) { AllowDtd = true, MaxDepth = 64, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128 };
                Read(relaxed, "<!DOCTYPE r [<!ENTITY x 'ok'>]><r>&x;</r>", stream).ShouldBe("ok");
            }
        }
    }
    private static string Read(XmlSerializerOptions options, string xml, bool stream)
    {
        using var text = new StringReader(xml); using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        try { using var reader = stream ? options.CreateReader(input) : options.CreateReader(text); var value = new StringBuilder();
            while (reader.Read()) if (reader.NodeType == CoreXmlNodeType.Text) value.Append(reader.Value); return value.ToString(); }
        finally { input.CanRead.ShouldBeTrue(); _ = text.Peek(); }
    }

    [Test]
    public void Frozen_mixed_parallel_entries_share_success_absence_and_original_user_faults()
    {
        foreach (var state in new[] { "success", "miss", "io", "user" })
        {
            var info = Info(); Exception error = string.Equals(state, "io", StringComparison.Ordinal) ? new IOException("shared io") : new NotSupportedException("shared user");
            var probe = new Probe(_ => state switch { "success" => info, "miss" => null, _ => throw error });
            var options = new XmlSerializerOptions { TypeInfoResolver = probe }; options.MakeReadOnly(); var missing = new System.Collections.Concurrent.ConcurrentBag<Exception>();
            Parallel.For(0, 64, i =>
            {
                var entry = i % 3 == 0 ? "try" : i % 3 == 1 ? "get" : "serializer";
                if (state is "io" or "user") Error(() => Invoke(entry, options)).ShouldBeSameAs(error);
                else if (string.Equals(state, "miss", StringComparison.Ordinal))
                {
                    if (string.Equals(entry, "try", StringComparison.Ordinal)) { options.TryGetTypeInfo(typeof(Model), out var absent).ShouldBeFalse(); absent.ShouldBeNull(); }
                    else missing.Add(Error(() => Invoke(entry, options)));
                }
                else if (string.Equals(entry, "try", StringComparison.Ordinal)) { options.TryGetTypeInfo(typeof(Model), out var found).ShouldBeTrue(); found.ShouldBeSameAs(info); }
                else if (string.Equals(entry, "get", StringComparison.Ordinal)) options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info);
                else Serializer.Serialize(new Model { Value = 17 }, options).ShouldBe("<query><Value>17</Value></query>");
            });
            probe.Calls.ShouldBe(1);
            if (string.Equals(state, "miss", StringComparison.Ordinal)) { missing.ShouldNotBeEmpty(); var first = missing.First(); first.ShouldBeOfType<NotSupportedException>(); missing.ShouldAllMatch(e => e.ShouldBeSameAs(first)); }
        }
    }
}
