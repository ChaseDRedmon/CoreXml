using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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
    private static Exception Error(Action action) { var error = Xunit.Record.Exception(action); Assert.NotNull(error); return error; }
    private static IEnumerable<string> Order(string first) => new[] { first }.Concat(new[] { "try", "get", "serializer" }.Where(e => !string.Equals(e, first, StringComparison.Ordinal)));
    private static void Invoke(string entry, XmlSerializerOptions options)
    {
        if (string.Equals(entry, "try", StringComparison.Ordinal)) options.TryGetTypeInfo(typeof(Model), out _);
        else if (string.Equals(entry, "get", StringComparison.Ordinal)) options.GetTypeInfo(typeof(Model));
        else Serializer.Serialize(new Model { Value = 17 }, options);
    }

    [Fact]
    public void Public_shape_and_conditional_nullability_preserve_required_parameters_and_annotations()
    {
        var method = typeof(XmlSerializerOptions).GetMethod(nameof(XmlSerializerOptions.TryGetTypeInfo), [typeof(Type), typeof(XmlTypeInfo).MakeByRefType()])!;
        Assert.True(method.IsPublic); Assert.False(method.IsStatic); Assert.Equal(typeof(bool), method.ReturnType); Assert.Empty(method.GetGenericArguments());
        var p = method.GetParameters(); Assert.Equal(2, p.Length);
        Assert.Equal("type", p[0].Name); Assert.Equal(typeof(Type), p[0].ParameterType);
        Assert.Equal("typeInfo", p[1].Name); Assert.Equal(typeof(XmlTypeInfo).MakeByRefType(), p[1].ParameterType);
        foreach (var parameter in p) { Assert.False(parameter.IsOptional); Assert.False(parameter.HasDefaultValue); }
        Assert.True(p[1].IsOut); Assert.False(p[1].IsIn);
        var nullable = new NullabilityInfoContext(); Assert.Equal(NullabilityState.NotNull, nullable.Create(p[0]).ReadState);
        Assert.Equal(NullabilityState.Nullable, nullable.Create(p[1]).WriteState);
        Assert.True(p[1].GetCustomAttribute<NotNullWhenAttribute>()!.ReturnValue);
        var get = typeof(XmlSerializerOptions).GetMethod(nameof(XmlSerializerOptions.GetTypeInfo), [typeof(Type)])!;
        foreach (var attribute in new[] { typeof(RequiresUnreferencedCodeAttribute), typeof(RequiresDynamicCodeAttribute) })
            Assert.Equal(get.GetCustomAttribute(attribute)!.GetType().GetProperty("Message")!.GetValue(get.GetCustomAttribute(attribute)),
                method.GetCustomAttribute(attribute)!.GetType().GetProperty("Message")!.GetValue(method.GetCustomAttribute(attribute)));
    }

    [Fact]
    public void Null_type_leaves_mutable_and_seeded_frozen_options_untouched()
    {
        foreach (bool frozen in new[] { false, true })
        {
            var info = Info(); var probe = new Probe(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
            if (frozen) Assert.Same(info, options.GetTypeInfo(typeof(Model)));
            int calls = probe.Calls;
            Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => options.TryGetTypeInfo(null!, out _)).ParamName);
            Assert.Equal(frozen, options.IsReadOnly); Assert.Equal(calls, probe.Calls);
            if (!frozen) options.WriteIndented = true;
            else { Assert.True(options.TryGetTypeInfo(typeof(Model), out var same)); Assert.Same(info, same); Assert.Equal(calls, probe.Calls); }
        }
    }

    [Theory]
    [InlineData("void")] [InlineData("open")] [InlineData("parameter")]
    [InlineData("byref")] [InlineData("pointer")] [InlineData("byreflike")]
    public void Invalid_roots_do_not_freeze_query_or_change_existing_cache(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), _ => typeof(Span<int>) };
        foreach (bool frozen in new[] { false, true })
        {
            var info = Info(); var probe = new Probe(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
            if (frozen) Assert.Same(info, options.GetTypeInfo(typeof(Model)));
            int calls = probe.Calls;
            Assert.Equal($"'{type}' cannot be used as an XML metadata root.", Assert.Throws<NotSupportedException>(() => options.TryGetTypeInfo(type, out _)).Message);
            Assert.Equal(frozen, options.IsReadOnly); Assert.Equal(calls, probe.Calls);
            if (!frozen) options.WriteIndented = true;
            else { Assert.True(options.TryGetTypeInfo(typeof(Model), out var same)); Assert.Same(info, same); Assert.Equal(calls, probe.Calls); }
        }
    }

    [Theory]
    [InlineData("try")] [InlineData("get")] [InlineData("serializer")]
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
                    Assert.Equal(!miss, options.TryGetTypeInfo(typeof(Model), out value));
                    if (miss) Assert.Null(value); else Assert.Same(info, value);
                }
                else if (miss)
                {
                    var error = Error(() => Invoke(entry, options)); missing ??= error; Assert.Same(missing, error);
                    Assert.IsType<NotSupportedException>(error); Assert.Equal($"No XML contract was supplied for '{typeof(Model)}'.", error.Message);
                }
                else if (string.Equals(entry, "get", StringComparison.Ordinal)) Assert.Same(info, options.GetTypeInfo(typeof(Model)));
                else Assert.Equal("<query><Value>11</Value></query>", Serializer.Serialize(new Model { Value = 11 }, options));
            }
            Assert.True(options.IsReadOnly); Assert.Equal(1, probe.Calls);
            if (miss) { Assert.Same(missing, Error(() => options.GetTypeInfo(typeof(Model)))); Assert.False(options.TryGetTypeInfo(typeof(Model), out var absent)); Assert.Null(absent); }
            else Assert.Equal(17, Serializer.Deserialize<Model>("<query><Value>17</Value></query>", options)!.Value);
            Assert.Equal(1, probe.Calls);
        }
    }

    [Theory]
    [InlineData("try")] [InlineData("get")] [InlineData("serializer")]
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
                var error = Error(() => Invoke(entry, options)); firstError ??= error; Assert.Same(firstError, error);
                if (kind is "user" or "io" or "modifier") Assert.Same(sentinel, error); else Assert.IsType<InvalidOperationException>(error);
            }
            Assert.True(options.IsReadOnly); Assert.Equal(1, probe.Calls); Assert.Equal(kind is "modifier" or "null-modifier" ? 1 : 0, modifiers);
        }
    }

    [Fact]
    public void Default_reflection_errors_still_throw_while_scalar_serialization_bypasses_metadata()
    {
        foreach (bool getFirst in new[] { false, true })
        {
            var options = new XmlSerializerOptions();
            var error = getFirst ? Error(() => options.GetTypeInfo(typeof(int))) : Error(() => options.TryGetTypeInfo(typeof(int), out _));
            Assert.IsType<NotSupportedException>(error); Assert.Contains("not a supported concrete object contract", error.Message);
            Assert.Same(error, Error(() => options.TryGetTypeInfo(typeof(int), out _))); Assert.Same(error, Error(() => options.GetTypeInfo(typeof(int))));
            Assert.Equal("<Int32>17</Int32>", Serializer.Serialize(17, options));
        }
        var reflected = new XmlSerializerOptions();
        if (!reflected.TryGetTypeInfo(typeof(Model), out var info)) throw new Exception("Reflection must find Model.");
        Assert.Equal(typeof(Model), info.Type); Assert.Single(info.Properties);
    }

    [Fact]
    public void Formatting_a_missing_type_can_fault_and_that_error_is_not_reported_as_false()
    {
        var awkward = new ThrowingType(); var probe = new Probe(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        var error = Error(() => options.TryGetTypeInfo(awkward, out _)); Assert.IsType<FormatException>(error);
        Assert.Same(error, Error(() => options.TryGetTypeInfo(awkward, out _))); Assert.Same(error, Error(() => options.GetTypeInfo(awkward)));
        Assert.Equal(1, probe.Calls); Assert.Equal(1, awkward.Formats); Assert.True(options.IsReadOnly);
    }
    private sealed class ThrowingType() : TypeDelegator(typeof(Model))
    { public int Formats; public override string ToString() { Formats++; throw new FormatException("type display failed"); } }

    [Theory]
    [InlineData("success")] [InlineData("miss")] [InlineData("fault")] [InlineData("wrong")]
    public void Copy_keeps_collaborator_but_not_the_sources_success_absence_or_fault_cache(string state)
    {
        bool repaired = false; var failure = new IOException("sentinel"); var original = Info("original"); var changed = Info("changed");
        var probe = new Probe(_ => repaired ? changed : state switch { "success" => original, "miss" => null, "fault" => throw failure, _ => Info(type: typeof(Other)) });
        var source = new XmlSerializerOptions { TypeInfoResolver = probe }; Exception? sourceError = null;
        if (state is "fault" or "wrong") sourceError = Error(() => source.TryGetTypeInfo(typeof(Model), out _));
        else { Assert.Equal(string.Equals(state, "success", StringComparison.Ordinal), source.TryGetTypeInfo(typeof(Model), out var old)); if (string.Equals(state, "success", StringComparison.Ordinal)) Assert.Same(original, old); else Assert.Null(old); }
        repaired = true; var copy = new XmlSerializerOptions(source); Assert.False(copy.IsReadOnly); Assert.Same(probe, copy.TypeInfoResolver); Assert.Equal(1, probe.Calls);
        Assert.True(copy.TryGetTypeInfo(typeof(Model), out var fresh)); Assert.Same(changed, fresh); Assert.Equal(2, probe.Calls);
        if (state is "fault" or "wrong") Assert.Same(sourceError, Error(() => source.TryGetTypeInfo(typeof(Model), out _)));
        else { Assert.Equal(string.Equals(state, "success", StringComparison.Ordinal), source.TryGetTypeInfo(typeof(Model), out var old)); if (string.Equals(state, "success", StringComparison.Ordinal)) Assert.Same(original, old); else Assert.Null(old); }
        Assert.Equal(2, probe.Calls);
    }

    [Fact]
    public void Success_miss_and_error_all_freeze_before_selected_resolution()
    {
        foreach (var state in new[] { "success", "miss", "fault" })
        {
            XmlSerializerOptions? options = null; var error = new IOException("resolver");
            var probe = new Probe(_ => { Assert.True(options!.IsReadOnly); Assert.Throws<InvalidOperationException>(() => options.MaxDepth = 3);
                return state switch { "success" => Info(), "miss" => null, _ => throw error }; });
            options = new XmlSerializerOptions { TypeInfoResolver = probe };
            if (string.Equals(state, "fault", StringComparison.Ordinal)) Assert.Same(error, Error(() => options.TryGetTypeInfo(typeof(Model), out _)));
            else Assert.Equal(string.Equals(state, "success", StringComparison.Ordinal), options.TryGetTypeInfo(typeof(Model), out _));
            Assert.True(options.IsReadOnly); Assert.Equal(1, probe.Calls);
        }
    }

    [Fact]
    public void Query_does_not_dispatch_model_delegates_or_approve_an_opaque_converter()
    {
        int factories = 0, gets = 0, sets = 0, predicates = 0, conversions = 0; var trace = new List<string>();
        Func<object> factory = () => { factories++; return new Model { Value = -1 }; };
        var member = new XmlPropertyInfo("Value", typeof(int), o => { gets++; return ((Model)o).Value; }, (o, v) => { sets++; ((Model)o).Value = (int)v!; },
            XmlMemberKind.Element, "", false, 0, (_, _) => { predicates++; return true; });
        var info = new XmlTypeInfo(typeof(Model), "effects", factory, [member], "", o => trace.Add("W:" + ((Model)o).Value), o => trace.Add("w:" + ((Model)o).Value),
            o => trace.Add("R:" + ((Model)o).Value), o => trace.Add("r:" + ((Model)o).Value));
        var probe = new Probe(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = probe, Converters = { new EffectConverter(() => conversions++) } };
        Assert.True(options.TryGetTypeInfo(typeof(Model), out var found)); Assert.Same(info, found); Assert.Same(factory, info.CreateObject);
        Assert.Equal((0, 0, 0, 0, 0), (factories, gets, sets, predicates, conversions)); Assert.Empty(trace);
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new Model(), options, info));
        Assert.Equal("<Model>opaque</Model>", Serializer.Serialize(new Model(), options)); Assert.Equal(1, conversions); Assert.Empty(trace);
        var ordinary = new XmlSerializerOptions { TypeInfoResolver = probe };
        Assert.Equal("<effects><Value>11</Value></effects>", Serializer.Serialize(new Model { Value = 11 }, ordinary));
        Assert.Equal(17, Serializer.Deserialize<Model>("<effects><Value>17</Value></effects>", ordinary)!.Value);
        Assert.Equal((1, 1, 1, 1), (factories, gets, sets, predicates)); Assert.Equal(new[] { "W:11", "w:11", "R:-1", "r:17" }, trace, StringComparer.Ordinal);
    }
    private sealed class EffectConverter(Action invoke) : XmlConverter<Model>
    {
        public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { invoke(); reader.ReadElementContentAsString(); return new(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) { invoke(); writer.WriteString("opaque"); }
    }

    [Fact]
    public void Combined_resolver_and_modifiers_keep_first_winner_and_skip_normal_misses()
    {
        var first = Info("first"); var second = new Probe(_ => Info("second")); int modifiers = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(new Probe(_ => null), new Probe(_ => first), second)
            .WithAddedModifier(i => { modifiers++; return i; }) };
        Assert.True(options.TryGetTypeInfo(typeof(Model), out var selected)); Assert.Same(first, selected); Assert.Equal(0, second.Calls); Assert.Equal(1, modifiers);
        var miss = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(new Probe(_ => null), new Probe(_ => null))
            .WithAddedModifier(i => { modifiers++; return i; }) };
        Assert.False(miss.TryGetTypeInfo(typeof(Model), out var absent)); Assert.Null(absent); Assert.Equal(1, modifiers);
    }

    [Fact]
    public void Context_resolver_keeps_original_options_and_generated_definition_identity()
    {
        var context = new OwnedOptionsContext(); var owner = context.Options; var selected = context.GetTypeInfo(typeof(ContextOptionsModel));
        var external = new XmlSerializerOptions { TypeInfoResolver = context };
        Assert.True(external.TryGetTypeInfo(typeof(ContextOptionsModel), out var info)); Assert.Same(selected, info);
        Assert.NotSame(owner, external); Assert.Same(owner, context.Options); Assert.Same(context, owner.TypeInfoResolver); Assert.Same(context, external.TypeInfoResolver);
        Assert.True(owner.TryGetTypeInfo(typeof(ContextOptionsModel), out var original)); Assert.Same(selected, original);
        var value = new ContextOptionsModel { Value = 17, Label = "eleven" }; var wire = Serializer.Serialize(value, external);
        var read = Serializer.Deserialize<ContextOptionsModel>(wire, external)!; Assert.Equal(17, read.Value); Assert.Equal("eleven", read.Label);
    }

    [Fact]
    public void Explicit_root_and_self_recursion_bypass_and_do_not_repair_cached_absence()
    {
        int factories = 0; var local = new XmlTypeInfo(typeof(Loop), "local", () => { factories++; return new Loop(); },
            [new("Next", typeof(Loop), o => ((Loop)o).Next, (o, v) => ((Loop)o).Next = (Loop?)v)]);
        var probe = new Probe(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        Assert.Contains("<local>", Serializer.Serialize(new Loop { Next = new Loop() }, options, local)); Assert.Equal(0, probe.Calls);
        Assert.False(options.TryGetTypeInfo(typeof(Loop), out var absent)); Assert.Null(absent); Assert.Equal(1, probe.Calls);
        var read = Assert.IsType<Loop>(Serializer.Deserialize("<local><Next/></local>", options, local)); Assert.NotNull(read.Next); Assert.Equal(2, factories);
        Assert.False(options.TryGetTypeInfo(typeof(Loop), out absent)); Assert.Null(absent); Assert.Equal(1, probe.Calls);
        Assert.IsType<NotSupportedException>(Error(() => options.GetTypeInfo(typeof(Loop))));
    }
    private sealed class Loop { public Loop? Next { get; set; } }

    [Theory]
    [InlineData("dtd")] [InlineData("internal")] [InlineData("depth")] [InlineData("document")] [InlineData("entity")] [InlineData("external")]
    public void Try_miss_freezing_preserves_security_reasons_positive_controls_and_borrowed_inputs(string policy)
    {
        foreach (bool stream in new[] { false, true })
        {
            var options = new XmlSerializerOptions { AllowDtd = policy is "internal" or "entity" or "external", TypeInfoResolver = new Probe(_ => null) };
            if (string.Equals(policy, "depth", StringComparison.Ordinal)) options.MaxDepth = 1;
            if (string.Equals(policy, "document", StringComparison.Ordinal)) options.MaxCharactersInDocument = 16;
            if (string.Equals(policy, "entity", StringComparison.Ordinal)) options.MaxCharactersFromEntities = 1;
            Assert.False(options.TryGetTypeInfo(typeof(Model), out var absent)); Assert.Null(absent);
            string xml = policy switch { "depth" => "<r><c/></r>", "document" => "<r>012345678901234567890123456789</r>",
                "external" => "<!DOCTYPE r SYSTEM 'urn:blocked'><r/>", "entity" => "<!DOCTYPE r [<!ENTITY x 'long'>]><r>&x;</r>", _ => "<!DOCTYPE r [<!ENTITY x 'ok'>]><r>&x;</r>" };
            if (string.Equals(policy, "internal", StringComparison.Ordinal)) Assert.Equal("ok", Read(options, xml, stream));
            else
            {
                string reason = policy switch { "depth" => "XML element nesting limit exceeded.", "document" => "XML document character limit exceeded.", "entity" => "XML expanded entity character limit exceeded.",
                    "external" => "External XML entities and DTDs are not permitted.", _ => "DTD" };
                var error = Assert.Throws<XmlProcessingException>(() => Read(options, xml, stream));
                Assert.Contains(reason, error.ToString());
                if (policy is "depth" or "document" or "entity")
                {
                    var cause = Assert.IsType<System.Text.Xml.Internal.Reader.ParserFailure>(error.InnerException);
                    Assert.Equal(reason, cause.RawMessage);
                    Assert.Equal(policy switch
                    {
                        "depth" => System.Text.Xml.Internal.Reader.ParserErrorCode.ElementNestingLimit,
                        "document" => System.Text.Xml.Internal.Reader.ParserErrorCode.DocumentLimit,
                        _ => System.Text.Xml.Internal.Reader.ParserErrorCode.EntityLimit
                    }, cause.Code);
                }
                var relaxed = new XmlSerializerOptions(options) { AllowDtd = true, MaxDepth = 64, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128 };
                Assert.Equal("ok", Read(relaxed, "<!DOCTYPE r [<!ENTITY x 'ok'>]><r>&x;</r>", stream));
            }
        }
    }
    private static string Read(XmlSerializerOptions options, string xml, bool stream)
    {
        using var text = new StringReader(xml); using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        try { using var reader = stream ? options.CreateReader(input) : options.CreateReader(text); var value = new StringBuilder();
            while (reader.Read()) if (reader.NodeType == CoreXmlNodeType.Text) value.Append(reader.Value); return value.ToString(); }
        finally { Assert.True(input.CanRead); _ = text.Peek(); }
    }

    [Fact]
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
                if (state is "io" or "user") Assert.Same(error, Error(() => Invoke(entry, options)));
                else if (string.Equals(state, "miss", StringComparison.Ordinal))
                {
                    if (string.Equals(entry, "try", StringComparison.Ordinal)) { Assert.False(options.TryGetTypeInfo(typeof(Model), out var absent)); Assert.Null(absent); }
                    else missing.Add(Error(() => Invoke(entry, options)));
                }
                else if (string.Equals(entry, "try", StringComparison.Ordinal)) { Assert.True(options.TryGetTypeInfo(typeof(Model), out var found)); Assert.Same(info, found); }
                else if (string.Equals(entry, "get", StringComparison.Ordinal)) Assert.Same(info, options.GetTypeInfo(typeof(Model)));
                else Assert.Equal("<query><Value>17</Value></query>", Serializer.Serialize(new Model { Value = 17 }, options));
            });
            Assert.Equal(1, probe.Calls);
            if (string.Equals(state, "miss", StringComparison.Ordinal)) { Assert.NotEmpty(missing); var first = missing.First(); Assert.IsType<NotSupportedException>(first); Assert.All(missing, e => Assert.Same(first, e)); }
        }
    }
}
