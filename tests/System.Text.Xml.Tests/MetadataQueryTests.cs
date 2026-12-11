using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class MetadataQueryTests
{
    private static XmlTypeInfo Info(Type type, string root = "query") => new(type, root, () => Activator.CreateInstance(type)!, []);
    private static Probe Resolver(Func<Type, XmlTypeInfo?> get) => new(get);
    private sealed class Probe(Func<Type, XmlTypeInfo?> get) : IXmlTypeInfoResolver
    {
        public int Calls;
        public XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Calls); return get(type); }
    }
    public sealed class Model { public int Value { get; set; } }
    private static XmlTypeInfo ValueInfo(string root = "query", Action? created = null) => new(typeof(Model), root,
        () => { created?.Invoke(); return new Model { Value = -1 }; },
        [new("Value", typeof(int), o => ((Model)o).Value, (o, v) => ((Model)o).Value = (int)v!)]);
    private sealed class Other { }
    private sealed class Converter : XmlConverter<Model>
    {
        public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { reader.ReadElementContentAsString(); return new(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) => writer.WriteString("opaque");
    }

    [Fact]
    public void Public_shape_and_trimming_annotations_match_explicit_metadata_routes()
    {
        var method = typeof(XmlSerializerOptions).GetMethod(nameof(XmlSerializerOptions.GetTypeInfo), [typeof(Type)])!;
        Assert.True(method.IsPublic); Assert.False(method.IsStatic); Assert.Equal(typeof(XmlTypeInfo), method.ReturnType);
        var parameter = Assert.Single(method.GetParameters()); Assert.Equal("type", parameter.Name); Assert.Equal(typeof(Type), parameter.ParameterType);
        Assert.False(parameter.IsOptional); Assert.False(parameter.HasDefaultValue);
        var nullability = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.NotNull, nullability.Create(parameter).ReadState);
        Assert.Equal(NullabilityState.NotNull, nullability.Create(method.ReturnParameter).ReadState);
        Assert.Empty(method.GetGenericArguments());
        var explicitRoute = typeof(Serializer).GetMethods().Single(m => string.Equals(m.Name, nameof(Serializer.Serialize), StringComparison.Ordinal) && m.GetParameters() is var p && p.Length == 3 && p[2].ParameterType == typeof(XmlTypeInfo));
        foreach (var attribute in new[] { typeof(System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute), typeof(System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute) })
            Assert.Equal(explicitRoute.GetCustomAttribute(attribute)!.GetType().GetProperty("Message")!.GetValue(explicitRoute.GetCustomAttribute(attribute)),
                method.GetCustomAttribute(attribute)!.GetType().GetProperty("Message")!.GetValue(method.GetCustomAttribute(attribute)));
    }

    [Fact]
    public void Null_type_throws_before_freeze_and_has_type_parameter_name()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => throw new Exception("must not query")) };
        Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => options.GetTypeInfo(null!)).ParamName);
        Assert.False(options.IsReadOnly); options.WriteIndented = true;
    }

    [Theory]
    [InlineData("void")] [InlineData("open")] [InlineData("parameter")] [InlineData("byref")] [InlineData("pointer")] [InlineData("byreflike")]
    public void Invalid_roots_are_rejected_before_freeze_or_resolver(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), _ => typeof(Span<int>) };
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => { calls++; return null; }) };
        Assert.Equal($"'{type}' cannot be used as an XML metadata root.", Assert.Throws<NotSupportedException>(() => options.GetTypeInfo(type)).Message);
        Assert.False(options.IsReadOnly); Assert.Equal(0, calls); options.WriteIndented = true;
    }

    [Theory]
    [InlineData("void")] [InlineData("open")] [InlineData("parameter")] [InlineData("byref")] [InlineData("pointer")] [InlineData("byreflike")]
    public void Invalid_roots_leave_already_frozen_options_and_cache_untouched(string kind)
    {
        var good = Info(typeof(Model)); int calls = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => { calls++; return good; }) };
        Assert.Same(good, options.GetTypeInfo(typeof(Model))); Assert.Equal(1, calls);
        Type invalid = kind switch { "void" => typeof(void), "open" => typeof(List<>), "parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), _ => typeof(Span<int>) };
        Assert.Throws<NotSupportedException>(() => options.GetTypeInfo(invalid)); Assert.True(options.IsReadOnly); Assert.Equal(1, calls);
        Assert.Same(good, options.GetTypeInfo(typeof(Model))); Assert.Equal(1, calls);
    }

    [Fact]
    public void First_valid_query_freezes_before_resolver_and_caches_exact_identity()
    {
        XmlSerializerOptions? options = null; bool frozenDuringCallback = false; var info = Info(typeof(Model));
        var resolver = Resolver(_ => { frozenDuringCallback = options!.IsReadOnly; return info; });
        options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Assert.Same(info, options.GetTypeInfo(typeof(Model))); Assert.True(frozenDuringCallback);
        Assert.Same(info, options.GetTypeInfo(typeof(Model))); Assert.Equal(1, resolver.Calls);
    }

    [Fact]
    public void Query_first_success_is_shared_with_serializer_lookup()
    {
        int created = 0; var info = ValueInfo(created: () => created++); var resolver = Resolver(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Assert.Same(info, options.GetTypeInfo(typeof(Model))); Assert.Equal(0, created);
        const string wire = "<query><Value>11</Value></query>";
        Assert.Equal(wire, Serializer.Serialize(new Model { Value = 11 }, options)); Assert.Equal(1, resolver.Calls);
        Assert.Equal(11, Serializer.Deserialize<Model>(wire, options)!.Value); Assert.Equal(1, created);
    }

    [Fact]
    public void Serializer_first_success_is_shared_with_public_query()
    {
        var info = ValueInfo(); var resolver = Resolver(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Assert.Equal("<query><Value>17</Value></query>", Serializer.Serialize(new Model { Value = 17 }, options));
        Assert.Same(info, options.GetTypeInfo(typeof(Model))); Assert.Equal(1, resolver.Calls);
    }

    [Fact]
    public void Missing_resolver_result_is_cached_and_public_query_does_not_reflect_fallback()
    {
        var resolver = Resolver(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var first = Xunit.Record.Exception(() => options.GetTypeInfo(typeof(Model)));
        Assert.IsType<NotSupportedException>(first); Assert.Same(first, Xunit.Record.Exception(() => Serializer.Serialize(new Model(), options)));
        Assert.Equal(1, resolver.Calls);
    }

    [Fact]
    public void Wrong_type_metadata_failure_is_cached_and_shared_with_serializer()
    {
        var wrong = Info(typeof(Other)); var resolver = Resolver(_ => wrong); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var first = Assert.Throws<InvalidOperationException>(() => options.GetTypeInfo(typeof(Model)));
        Assert.Same(first, Xunit.Record.Exception(() => Serializer.Serialize(new Model(), options))); Assert.Equal(1, resolver.Calls);
    }

    [Theory]
    [InlineData("typed")] [InlineData("io")]
    public void Resolver_exceptions_are_cached_exactly_without_coercion_and_shared(string kind)
    {
        Exception expected = string.Equals(kind, "io", StringComparison.Ordinal) ? new IOException("resolver io") : new NotSupportedException("user resolver");
        var resolver = Resolver(_ => throw expected); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var first = Xunit.Record.Exception(() => options.GetTypeInfo(typeof(Model)));
        Assert.Same(expected, first); Assert.Same(first, Xunit.Record.Exception(() => Serializer.Serialize(new Model(), options))); Assert.Equal(1, resolver.Calls);
    }

    [Theory]
    [InlineData("miss")] [InlineData("wrong")] [InlineData("io")]
    public void Cached_failure_does_not_repair_source_and_copy_retries_with_fresh_cache(string kind)
    {
        bool repaired = false; var originalError = new IOException("source error"); var resolver = Resolver(_ =>
            !repaired ? kind switch { "miss" => null, "wrong" => Info(typeof(Other)), _ => throw originalError } : Info(typeof(Model)));
        var source = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var error = Xunit.Record.Exception(() => source.GetTypeInfo(typeof(Model))); Assert.NotNull(error);
        repaired = true; Assert.Same(error, Xunit.Record.Exception(() => source.GetTypeInfo(typeof(Model))));
        var copy = new XmlSerializerOptions(source); Assert.Same(typeof(Model), copy.GetTypeInfo(typeof(Model)).Type);
        Assert.Equal(2, resolver.Calls); Assert.True(source.IsReadOnly); Assert.True(copy.IsReadOnly);
    }

    [Fact]
    public void Explicit_miss_remains_authoritative()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => null) };
        Assert.Throws<NotSupportedException>(() => options.GetTypeInfo(typeof(Model)));
    }

    [Fact]
    public void Context_public_entry_returns_actual_owned_metadata_and_keeps_original_options()
    {
        var context = new OwnedOptionsContext(); var original = context.Options;
        Assert.Same(context.GetTypeInfo(typeof(ContextOptionsModel)), original.GetTypeInfo(typeof(ContextOptionsModel))); Assert.Same(original, context.Options);
        Assert.Same(context, original.TypeInfoResolver);
    }

    [Fact]
    public void Independent_options_reuse_context_definition_without_rebinding_context()
    {
        var context = new OwnedOptionsContext(); var original = context.Options; var external = new XmlSerializerOptions { TypeInfoResolver = context };
        Assert.Same(context.GetTypeInfo(typeof(ContextOptionsModel)), external.GetTypeInfo(typeof(ContextOptionsModel))); Assert.Same(context, external.TypeInfoResolver);
        Assert.Same(original, context.Options); Assert.NotSame(external, context.Options);
    }

    [Fact]
    public void Independent_options_can_override_context_metadata_through_ordered_combination()
    {
        var context = new OwnedOptionsContext(); var original = context.Options.GetTypeInfo(typeof(ContextOptionsModel));
        var replacement = new XmlTypeInfo(typeof(ContextOptionsModel), "alternative", () => new ContextOptionsModel(),
            [new("v", typeof(int), o => ((ContextOptionsModel)o).Value, (o, v) => ((ContextOptionsModel)o).Value = (int)v!)]);
        var resolver = XmlTypeInfoResolver.Combine(new Probe(t => t == typeof(ContextOptionsModel) ? replacement : null), context);
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Assert.Same(replacement, options.GetTypeInfo(typeof(ContextOptionsModel)));
        const string wire = "<alternative><v>11</v></alternative>";
        Assert.Equal(wire, Serializer.Serialize(new ContextOptionsModel { Value = 11 }, options));
        Assert.Equal(11, Serializer.Deserialize<ContextOptionsModel>(wire, options)!.Value);
        Assert.Same(original, context.Options.GetTypeInfo(typeof(ContextOptionsModel)));
    }

    [Fact]
    public void Lookup_does_not_dispatch_metadata_delegates()
    {
        int factory = 0, get = 0, set = 0, predicate = 0, lifecycle = 0, conversion = 0;
        var info = new XmlTypeInfo(typeof(Model), "effects", () => { factory++; return new Model(); },
            [new XmlPropertyInfo("Value", typeof(int), _ => { get++; return 1; }, (_, _) => set++, XmlMemberKind.Element, "", false, 0, (_, _) => { predicate++; return true; })], "",
            _ => lifecycle++, _ => lifecycle++, _ => lifecycle++, _ => lifecycle++);
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => info) }; options.Converters.Add(new EffectConverter(() => conversion++));
        Assert.Same(info, options.GetTypeInfo(typeof(Model)));
        Assert.Equal((0, 0, 0, 0, 0, 0), (factory, get, set, predicate, lifecycle, conversion));
    }

    private sealed class EffectConverter(Action call) : XmlConverter<Model>
    {
        public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { call(); return new Model(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) { call(); writer.WriteString("opaque"); }
    }

    [Fact]
    public void Public_query_invokes_selected_modifier_but_not_model_delegates()
    {
        int modifiers = 0, factories = 0; var original = new XmlTypeInfo(typeof(Model), "query", () => { factories++; return new Model(); }, []);
        var resolver = Resolver(_ => original).WithAddedModifier(info => { modifiers++; return info; });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var selected = options.GetTypeInfo(typeof(Model));
        Assert.Same(original, selected); Assert.Equal(1, modifiers); Assert.Equal(0, factories);
        Assert.Same(selected, options.GetTypeInfo(typeof(Model))); Assert.Equal(1, modifiers);
    }

    [Fact]
    public void Opaque_converter_does_not_make_query_converter_approval()
    {
        var info = new XmlTypeInfo(typeof(Model), "query", () => new Model(), [], "", _ => { }, null, null, null);
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => info) }; options.Converters.Add(new Converter());
        Assert.Same(info, options.GetTypeInfo(typeof(Model)));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new Model(), options, info));
        Assert.Equal("<Model>opaque</Model>", Serializer.Serialize(new Model(), options));
        Assert.Equal("<Model>opaque</Model>", Serializer.Serialize(new Model(), new XmlSerializerOptions { Converters = { new Converter() } }));
    }

    [Fact]
    public void Reflection_default_profile_is_unchanged_while_query_respects_explicit_miss()
    {
        var reflected = new XmlSerializerOptions(); Assert.Single(reflected.GetTypeInfo(typeof(Model)).Properties);
        var explicitMiss = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => null) };
        Assert.Throws<NotSupportedException>(() => explicitMiss.GetTypeInfo(typeof(Model)));
        Assert.Throws<NotSupportedException>(() => new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => null) }.GetTypeInfo(typeof(int)));
        var scalar = new XmlSerializerOptions(); Assert.Throws<NotSupportedException>(() => scalar.GetTypeInfo(typeof(int)));
        Assert.Equal("<Int32>11</Int32>", Serializer.Serialize(11, scalar));
        Assert.Contains("<Value>4</Value>", Serializer.Serialize(new Model { Value = 4 }, new XmlSerializerOptions()));
        Assert.Equal("<Int32>5</Int32>", Serializer.Serialize(5, new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => null) }));
    }

    [Fact]
    public void Operation_local_root_and_self_recursion_do_not_populate_options_cache()
    {
        int calls = 0, factories = 0;
        var property = new XmlPropertyInfo("Next", typeof(Loop), o => ((Loop)o).Next, (o, v) => ((Loop)o).Next = (Loop?)v);
        var explicitInfo = new XmlTypeInfo(typeof(Loop), "local", () => { factories++; return new Loop(); }, [property]);
        var selected = new XmlTypeInfo(typeof(Loop), "selected", () => new Loop(), []);
        var options = new XmlSerializerOptions { TypeInfoResolver = Resolver(_ => { calls++; return selected; }) };
        var xml = Serializer.Serialize(new Loop { Next = new Loop() }, options, explicitInfo);
        Assert.Contains("<local>", xml); Assert.Equal(0, calls); Assert.Equal(0, factories);
        Assert.Same(selected, options.GetTypeInfo(typeof(Loop))); Assert.Equal(1, calls);
        var copy = Assert.IsType<Loop>(Serializer.Deserialize("<local><Next/></local>", options, explicitInfo));
        Assert.NotNull(copy.Next); Assert.Equal(1, calls); Assert.Equal(2, factories);
        Assert.Same(selected, options.GetTypeInfo(typeof(Loop))); Assert.Equal(1, calls);
    }
    private sealed class Loop { public Loop? Next { get; set; } }

    [Fact]
    public void Explicit_options_last_routes_and_streams_preserve_values_and_borrowed_inputs()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = new OwnedOptionsContext() };
        var info = Assert.IsType<XmlTypeInfo<ContextOptionsModel>>(options.GetTypeInfo(typeof(ContextOptionsModel)));
        var value = new ContextOptionsModel { Value = 17, Label = "eleven" }; var bytes = Serializer.SerializeToUtf8Bytes(value, options, info);
        var read = Serializer.Deserialize(bytes.AsSpan(), options, info)!; Assert.Equal(17, read.Value); Assert.Equal("eleven", read.Label);
        using var input = new MemoryStream(bytes); Assert.Equal(17, Serializer.Deserialize(input, options, info)!.Value); Assert.True(input.CanRead);
        using var output = new MemoryStream(); Serializer.Serialize(output, value, options, info); Assert.True(output.CanWrite);
        Assert.Equal(17, Serializer.Deserialize<ContextOptionsModel>(output.ToArray().AsSpan(), options)!.Value);
    }

    [Theory]
    [InlineData("dtd")] [InlineData("internal")] [InlineData("external")]
    [InlineData("depth")] [InlineData("document")] [InlineData("entity")]
    public void Query_freezing_preserves_reader_security_settings_and_owned_reason(string policy)
    {
        foreach (bool stream in new[] { false, true })
        {
            var options = new XmlSerializerOptions { AllowDtd = policy is "internal" or "external" or "entity" };
            if (string.Equals(policy, "depth", StringComparison.Ordinal)) options.MaxDepth = 1;
            if (string.Equals(policy, "document", StringComparison.Ordinal)) options.MaxCharactersInDocument = 16;
            if (string.Equals(policy, "entity", StringComparison.Ordinal)) options.MaxCharactersFromEntities = 1;
            options.GetTypeInfo(typeof(Model));
            string xml = policy switch { "external" => "<!DOCTYPE r SYSTEM 'urn:stx:blocked'><r/>", "depth" => "<r><c/></r>",
                "document" => "<r>0123456789012345678901234567890123456789</r>", _ => "<!DOCTYPE r [<!ENTITY x 'ok'>]><r>&x;</r>" };
            if (string.Equals(policy, "internal", StringComparison.Ordinal)) Assert.Equal("ok", Read(options, xml, stream));
            else
            {
                string reason = policy switch { "dtd" => "DTD", "depth" => "XML element nesting limit exceeded.", "document" => "XML document character limit exceeded.",
                    "entity" => "XML expanded entity character limit exceeded.", _ => "External XML entities and DTDs are not permitted." };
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
        using var text = new StringReader(xml); using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
        try { using var reader = stream ? options.CreateReader(input) : options.CreateReader(text); var result = new System.Text.StringBuilder();
            while (reader.Read()) if (reader.NodeType == CoreXmlNodeType.Text) result.Append(reader.Value); return result.ToString(); }
        finally { Assert.True(input.CanRead); _ = text.Peek(); }
    }

    [Fact]
    public void Null_type_on_frozen_options_does_not_query_or_change_cached_success()
    {
        var info = ValueInfo(); var probe = Resolver(_ => info); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        Assert.Same(info, options.GetTypeInfo(typeof(Model)));
        Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => options.GetTypeInfo(null!)).ParamName);
        Assert.Same(info, options.GetTypeInfo(typeof(Model))); Assert.Equal(1, probe.Calls); Assert.True(options.IsReadOnly);
    }

    [Theory]
    [InlineData("miss")] [InlineData("wrong")] [InlineData("typed")] [InlineData("io")]
    public void Serializer_first_failure_is_shared_with_public_query_without_retry(string kind)
    {
        Exception failure = string.Equals(kind, "io", StringComparison.Ordinal) ? new IOException("io") : new NotSupportedException("user");
        var probe = Resolver(_ => kind switch { "miss" => null, "wrong" => Info(typeof(Other)), _ => throw failure });
        var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        var first = Xunit.Record.Exception(() => Serializer.Serialize(new Model { Value = 17 }, options)); Assert.NotNull(first);
        if (kind is "typed" or "io") Assert.Same(failure, first);
        Assert.Same(first, Xunit.Record.Exception(() => options.GetTypeInfo(typeof(Model)))); Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public void Two_contexts_with_different_definitions_keep_per_options_selection_and_real_assignments()
    {
        var a = new DefinitionContext(ValueInfo("first")); var b = new DefinitionContext(ValueInfo("second"));
        var first = a.Options.GetTypeInfo(typeof(Model)); var second = b.Options.GetTypeInfo(typeof(Model)); Assert.NotSame(first, second);
        Assert.Equal("<first><Value>11</Value></first>", Serializer.Serialize(new Model { Value = 11 }, a.Options));
        Assert.Equal(17, Serializer.Deserialize<Model>("<second><Value>17</Value></second>", b.Options)!.Value);
        var external = new XmlSerializerOptions { TypeInfoResolver = a }; Assert.Same(first, external.GetTypeInfo(typeof(Model)));
        Assert.Same(a, a.Options.TypeInfoResolver); Assert.Same(b, b.Options.TypeInfoResolver); Assert.NotSame(external, a.Options);
    }
    private sealed class DefinitionContext(XmlTypeInfo info) : XmlSerializerContext
    { public override XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null; }

    [Fact]
    public void Frozen_options_parallel_queries_publish_one_successful_resolution()
    {
        int calls = 0; var info = Info(typeof(Model)); var resolver = Resolver(_ => { Interlocked.Increment(ref calls); return info; });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; options.MakeReadOnly();
        Parallel.For(0, 64, _ => Assert.Same(info, options.GetTypeInfo(typeof(Model)))); Assert.Equal(1, calls);
    }

    [Fact]
    public void Frozen_options_parallel_queries_publish_one_cached_fault()
    {
        int calls = 0; var error = new IOException("one fault"); var resolver = Resolver(_ => { Interlocked.Increment(ref calls); throw error; });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; options.MakeReadOnly();
        Parallel.For(0, 64, _ => Assert.Same(error, Xunit.Record.Exception(() => options.GetTypeInfo(typeof(Model))))); Assert.Equal(1, calls);
    }

    [Fact]
    public void Query_freeze_does_not_dispatch_converter_but_ordinary_converter_path_still_bypasses_metadata()
    {
        int calls = 0; var options = new XmlSerializerOptions(); options.Converters.Add(new EffectConverter(() => calls++));
        options.GetTypeInfo(typeof(Model)); Assert.Equal(0, calls);
        Assert.Equal("<Model>opaque</Model>", Serializer.Serialize(new Model(), options)); Assert.Equal(1, calls);
    }
}
