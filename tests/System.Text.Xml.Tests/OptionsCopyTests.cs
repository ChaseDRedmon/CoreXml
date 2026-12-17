using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class OptionsCopyTests
{
    [Fact]
    public void Public_copy_constructor_is_additive_required_nonnullable_and_rejects_null()
    {
        Assert.Equal(new[] { 0, 1 }, typeof(XmlSerializerOptions).GetConstructors().Select(c => c.GetParameters().Length).Order());
        var constructor = typeof(XmlSerializerOptions).GetConstructor([typeof(XmlSerializerOptions)])!;
        var parameter = Assert.Single(constructor.GetParameters());
        Assert.True(constructor.IsPublic); Assert.False(constructor.IsStatic);
        Assert.Equal("options", parameter.Name); Assert.Equal(typeof(XmlSerializerOptions), parameter.ParameterType);
        Assert.False(parameter.IsOptional); Assert.False(parameter.HasDefaultValue);
        Assert.Equal(NullabilityState.NotNull, new NullabilityInfoContext().Create(parameter).ReadState);
        Assert.DoesNotContain(constructor.GetCustomAttributes(), a => a.GetType().FullName is
            "System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute" or "System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute");
        Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => new XmlSerializerOptions(null!)).ParamName);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Copy_transfers_every_setting_without_freezing_or_executing_collaborators(bool freezeSource)
    {
        var source = Configured(); if (freezeSource) source.MakeReadOnly();
        var copy = new XmlSerializerOptions(source);
        Assert.NotSame(source, copy); Assert.NotSame(source.Converters, copy.Converters);
        Assert.Equal(source.WriteIndented, copy.WriteIndented); Assert.Equal(source.IgnoreNullValues, copy.IgnoreNullValues);
        Assert.Equal(source.XmlEdition, copy.XmlEdition); Assert.Equal(source.XmlVersion, copy.XmlVersion); Assert.Equal(source.AllowDtd, copy.AllowDtd); Assert.Equal(source.MaxDepth, copy.MaxDepth);
        Assert.Equal(source.MaxCharactersInDocument, copy.MaxCharactersInDocument);
        Assert.Equal(source.MaxCharactersFromEntities, copy.MaxCharactersFromEntities);
        Assert.Equal(source.UnmappedMemberHandling, copy.UnmappedMemberHandling); Assert.Same(source.TypeInfoResolver, copy.TypeInfoResolver);
        Assert.False(copy.IsReadOnly); Assert.Equal(freezeSource, source.IsReadOnly);
        Assert.Equal(0, _resolverCalls); Assert.Equal(0, _converterCalls);
        Assert.Same(source.Converters[0], copy.Converters[0]); Assert.Same(source.Converters[1], copy.Converters[1]);
    }

    [Fact]
    public void Public_default_and_plain_defaults_produce_fresh_mutable_copies()
    {
        var defaults = XmlSerializerOptions.Default;
        var copy = new XmlSerializerOptions(defaults); var plain = new XmlSerializerOptions(new XmlSerializerOptions());
        Assert.False(copy.IsReadOnly); Assert.False(plain.IsReadOnly); Assert.True(defaults.IsReadOnly);
        Assert.Equal(Xml10Edition.Fifth, copy.XmlEdition); Assert.Equal(Xml10Edition.Fifth, plain.XmlEdition); Assert.Equal(XmlVersion.Xml10, copy.XmlVersion); Assert.Equal(XmlVersion.Xml10, plain.XmlVersion); Assert.False(copy.WriteIndented); Assert.False(copy.IgnoreNullValues); Assert.False(copy.AllowDtd);
        Assert.Equal(64, copy.MaxDepth); Assert.Equal(16 * 1024 * 1024, copy.MaxCharactersInDocument);
        Assert.Equal(1024 * 1024, copy.MaxCharactersFromEntities); Assert.Equal(XmlUnmappedMemberHandling.Skip, copy.UnmappedMemberHandling);
        Assert.Null(copy.TypeInfoResolver); Assert.Empty(copy.Converters); Assert.NotSame(defaults.Converters, copy.Converters);
        copy.MaxDepth = 2; copy.Converters.Add(new CountingConverter());
        Assert.Equal(64, defaults.MaxDepth); Assert.Empty(defaults.Converters); Assert.Equal(64, plain.MaxDepth);
    }

    [Theory]
    [InlineData("WriteIndented")] [InlineData("IgnoreNullValues")] [InlineData("AllowDtd")] [InlineData("MaxDepth")]
    [InlineData("MaxCharactersInDocument")] [InlineData("MaxCharactersFromEntities")] [InlineData("UnmappedMemberHandling")]
    [InlineData("TypeInfoResolver")]
    public void Changing_each_copied_setting_does_not_change_source(string setting)
    {
        var source = Configured(); var copy = new XmlSerializerOptions(source); var resolver = source.TypeInfoResolver;
        switch (setting)
        {
            case "WriteIndented": copy.WriteIndented = false; Assert.True(source.WriteIndented); break;
            case "IgnoreNullValues": copy.IgnoreNullValues = false; Assert.True(source.IgnoreNullValues); break;
            case "AllowDtd": copy.AllowDtd = false; Assert.True(source.AllowDtd); break;
            case "MaxDepth": copy.MaxDepth++; Assert.Equal(7, source.MaxDepth); break;
            case "MaxCharactersInDocument": copy.MaxCharactersInDocument++; Assert.Equal(4096, source.MaxCharactersInDocument); break;
            case "MaxCharactersFromEntities": copy.MaxCharactersFromEntities++; Assert.Equal(128, source.MaxCharactersFromEntities); break;
            case "UnmappedMemberHandling": copy.UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip; Assert.Equal(XmlUnmappedMemberHandling.Disallow, source.UnmappedMemberHandling); break;
            default: copy.TypeInfoResolver = null; Assert.Same(resolver, source.TypeInfoResolver); break;
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => copy.MaxDepth = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => copy.MaxCharactersInDocument = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => copy.MaxCharactersFromEntities = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => copy.UnmappedMemberHandling = (XmlUnmappedMemberHandling)2);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Every_converter_list_mutation_is_independent_in_both_directions(bool mutateSource)
    {
        var item = new CountingConverter();
        Action<IList<XmlConverter>>[] mutations = [v => v.Add(new CountingConverter()), v => v.Insert(0, new CountingConverter()),
            v => v[0] = new CountingConverter(), v => Assert.True(v.Remove(item)), v => v.RemoveAt(0), v => v.Clear()];
        foreach (var mutate in mutations)
        {
            var source = new XmlSerializerOptions(); source.Converters.Add(item); source.Converters.Add(item);
            var copy = new XmlSerializerOptions(source);
            var changed = mutateSource ? source : copy; var other = mutateSource ? copy : source;
            var held = other.Converters; mutate(changed.Converters);
            Assert.Same(held, other.Converters); Assert.Equal(2, held.Count);
            Assert.Same(item, held[0]); Assert.Same(item, held[1]); Assert.NotSame(changed.Converters, held);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Freeze_and_held_converter_guards_belong_only_to_their_owner(bool freezeSource)
    {
        var source = new XmlSerializerOptions(); var converter = new CountingConverter(); source.Converters.Add(converter);
        var copy = new XmlSerializerOptions(source); var frozen = freezeSource ? source : copy; var mutable = freezeSource ? copy : source;
        var held = frozen.Converters; frozen.MakeReadOnly();
        mutable.MaxDepth = 2; mutable.Converters.Add(new CountingConverter()); Assert.False(mutable.IsReadOnly);
        Assert.Equal(64, frozen.MaxDepth); Assert.Single(frozen.Converters);
        Action[] attempts = [() => frozen.WriteIndented = true, () => frozen.IgnoreNullValues = true,
            () => frozen.XmlEdition = Xml10Edition.Fourth, () => frozen.AllowDtd = true, () => frozen.MaxDepth = 2, () => frozen.MaxCharactersInDocument = 2,
            () => frozen.MaxCharactersFromEntities = 2, () => frozen.UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
            () => frozen.TypeInfoResolver = null, () => held.Add(converter), () => held.Insert(0, converter),
            () => held[0] = converter, () => held.Remove(converter), () => held.RemoveAt(0), () => held.Clear()];
        Assert.All(attempts, attempt => Assert.Throws<InvalidOperationException>(attempt));
        // Preserve the existing Collection<T> quirks; this task does not change the collection API.
        Assert.False(held.IsReadOnly); Assert.False(held.Remove(new CountingConverter()));
    }

    [Fact]
    public void Context_owned_source_retains_its_original_binding_until_copy_is_explicitly_cleared()
    {
        var context = new OwnedOptionsContext(); var source = context.Options; var copy = new XmlSerializerOptions(source);
        Assert.True(source.IsReadOnly); Assert.False(copy.IsReadOnly); Assert.Same(context, copy.TypeInfoResolver);
        Assert.Same(source, context.Options); Assert.NotSame(copy, context.Options);
        Assert.Same(Entry(context), copy.TypeInfoResolver!.GetTypeInfo(typeof(ContextOptionsModel)));
        Assert.Throws<InvalidOperationException>(() => new OwnedOptionsContext(copy));
        Assert.False(copy.IsReadOnly); Assert.Same(context, copy.TypeInfoResolver);
        copy.TypeInfoResolver = null; var rebound = new OwnedOptionsContext(copy);
        Assert.Same(copy, rebound.Options); Assert.Same(rebound, copy.TypeInfoResolver); Assert.True(copy.IsReadOnly);
        Assert.Same(source, context.Options); Assert.Same(context, source.TypeInfoResolver);
        Assert.Same(Entry(context), Entry(rebound));
    }

    [Theory]
    [InlineData("success")] [InlineData("miss")] [InlineData("wrong")] [InlineData("exception")]
    public void Fresh_copy_cache_retries_changed_collaborator_without_repairing_the_source_cache(string state)
    {
        int factories = 0, calls = 0;
        var original = Info("original", () => { factories++; return new ContextOptionsModel(); });
        var repairedInfo = Info("repaired", () => { factories++; return new ContextOptionsModel(); });
        bool repaired = false; var failure = new IOException("resolver sentinel");
        var resolver = new CountingResolver(_ =>
        {
            calls++;
            if (repaired) return repairedInfo;
            if (string.Equals(state, "exception", StringComparison.Ordinal)) throw failure;
            return state switch { "success" => original, "wrong" => new XmlTypeInfo(typeof(int), "wrong", null, []), _ => null };
        });
        var source = new XmlSerializerOptions { TypeInfoResolver = resolver }; var value = new ContextOptionsModel { Value = 11, Label = "seventeen" };
        Exception? sourceFailure = null;
        if (string.Equals(state, "success", StringComparison.Ordinal)) Assert.Equal("<original><Value>11</Value><Label>seventeen</Label></original>", Serializer.Serialize(value, source));
        else
        {
            sourceFailure = Xunit.Record.Exception(() => Serializer.Serialize(value, source)); Assert.NotNull(sourceFailure);
            Assert.Equal(string.Equals(state, "miss", StringComparison.Ordinal) ? typeof(NotSupportedException) : string.Equals(state, "wrong", StringComparison.Ordinal) ? typeof(InvalidOperationException) : typeof(IOException), sourceFailure!.GetType());
            if (string.Equals(state, "exception", StringComparison.Ordinal)) Assert.Same(failure, sourceFailure);
        }
        Assert.Equal(1, calls); repaired = true;
        var copy = new XmlSerializerOptions(source);
        Assert.Equal(1, calls); Assert.Equal(0, factories); Assert.False(copy.IsReadOnly); Assert.Same(resolver, copy.TypeInfoResolver);
        const string wire = "<repaired><Value>11</Value><Label>seventeen</Label></repaired>";
        Assert.Equal(wire, Serializer.Serialize(value, copy)); Assert.Equal(2, calls);
        var read = Serializer.Deserialize<ContextOptionsModel>(wire, copy)!;
        Assert.Equal(11, read.Value); Assert.Equal("seventeen", read.Label); Assert.Equal(1, factories); Assert.Equal(2, calls);
        if (string.Equals(state, "success", StringComparison.Ordinal)) Assert.Contains("<original>", Serializer.Serialize(value, source));
        else Assert.Same(sourceFailure, Xunit.Record.Exception(() => Serializer.Serialize(value, source)));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Collection_shape_inspection_is_cached_independently_for_each_copy()
    {
        var type = new ShapeProbe(); var source = new XmlSerializerOptions(); var value = new List<int> { 11, 17 };
        const string wire = "<List><Item>11</Item><Item>17</Item></List>";
        Assert.Equal(wire, Serializer.Serialize(value, type, source)); Assert.Equal(1, type.Inspections);
        var copy = new XmlSerializerOptions(source); Assert.Equal(1, type.Inspections);
        Assert.Equal(wire, Serializer.Serialize(value, type, copy)); Assert.Equal(2, type.Inspections);
        Assert.Equal(wire, Serializer.Serialize(value, type, source)); Assert.Equal(2, type.Inspections);
    }

    [Fact]
    public void Immutable_composition_registration_and_modifier_branches_do_not_change_copied_resolver()
    {
        var original = Info("wire"); var middle = Info("middle"); var final = Info("final"); var trace = new List<int>(); int queries = 0;
        IXmlTypeInfoResolver?[] registrations = [null, new CountingResolver(_ => { queries++; return original; })];
        var resolver = XmlTypeInfoResolver.Combine(registrations)
            .WithAddedModifier(info => { Assert.Same(original, info); trace.Add(1); return middle; })
            .WithAddedModifier(info => { Assert.Same(middle, info); trace.Add(2); return final; });
        var copy = new XmlSerializerOptions(new XmlSerializerOptions { TypeInfoResolver = resolver });
        registrations[1] = new CountingResolver(_ => throw new IOException("changed input"));
        _ = resolver.WithAddedModifier(_ => throw new IOException("unselected branch"));
        Assert.Same(resolver, copy.TypeInfoResolver); Assert.Equal(0, queries); Assert.Empty(trace);
        var value = new ContextOptionsModel { Value = 11, Label = "seventeen" };
        Assert.Contains("<final>", Serializer.Serialize(value, copy)); Assert.Contains("<final>", Serializer.Serialize(value, copy));
        Assert.Equal(1, queries); Assert.Equal([1, 2], trace); Assert.Equal("wire", original.RootName.Name);
    }

    [Fact]
    public void Explicit_resolver_miss_stays_a_miss_in_copy_without_reflection_fallback()
    {
        int calls = 0; var source = new XmlSerializerOptions { TypeInfoResolver = new CountingResolver(_ => { calls++; return null; }) };
        var copy = new XmlSerializerOptions(source);
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), copy));
        Assert.Equal(1, calls); Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), source));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void All_eight_legacy_options_routes_use_real_nondefault_copy_settings_and_leave_streams_open()
    {
        var source = new XmlSerializerOptions { IgnoreNullValues = true, WriteIndented = true }; source.Converters.Add(new OffsetConverter());
        var copy = new XmlSerializerOptions(source); copy.TypeInfoResolver = new OwnedOptionsContext();
        var value = new ContextOptionsModel { Value = 7 }; string xml = Serializer.Serialize(value, copy);
        Assert.Contains("<Value>107</Value>", xml); Assert.Contains('\n', xml); Assert.DoesNotContain("nil=", xml);
        Assert.Equal(xml, Serializer.Serialize(value, typeof(ContextOptionsModel), copy));
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, copy); Assert.Equal(xml, Encoding.UTF8.GetString(bytes));
        using var output = new MemoryStream(); Serializer.Serialize(output, value, copy); Assert.True(output.CanWrite); Assert.Equal(bytes, output.ToArray());
        Assert.Equal(7, Serializer.Deserialize<ContextOptionsModel>(xml, copy)!.Value);
        Assert.Equal(7, Assert.IsType<ContextOptionsModel>(Serializer.Deserialize(xml, typeof(ContextOptionsModel), copy)).Value);
        using var input = new MemoryStream(bytes); Assert.Equal(7, Serializer.Deserialize<ContextOptionsModel>(input, copy)!.Value); Assert.True(input.CanRead);
        Assert.Equal(7, Serializer.Deserialize<ContextOptionsModel>(bytes.AsSpan(), copy)!.Value);
        Assert.Same(source.Converters[0], copy.Converters[0]); Assert.NotSame(source.Converters, copy.Converters);
        Assert.False(source.IsReadOnly);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Typed_and_untyped_metadata_routes_use_actual_copy_options_not_context_options(bool untyped)
    {
        var context = new OwnedOptionsContext(); var copy = new XmlSerializerOptions(context.Options) { IgnoreNullValues = true };
        copy.Converters.Add(new OffsetConverter()); var info = Entry(context); var value = new ContextOptionsModel { Value = 17 };
        string wire = untyped ? Serializer.Serialize((object)value, copy, (XmlTypeInfo)info) : Serializer.Serialize(value, copy, info);
        Assert.Contains("<Value>117</Value>", wire); Assert.DoesNotContain("nil=", wire);
        var bytes = untyped ? Serializer.SerializeToUtf8Bytes((object)value, copy, (XmlTypeInfo)info) : Serializer.SerializeToUtf8Bytes(value, copy, info);
        Assert.Equal(wire, Encoding.UTF8.GetString(bytes));
        using var output = new MemoryStream();
        if (untyped) Serializer.Serialize(output, (object)value, copy, (XmlTypeInfo)info); else Serializer.Serialize(output, value, copy, info);
        Assert.Equal(bytes, output.ToArray()); Assert.True(output.CanWrite);
        var read = untyped ? (ContextOptionsModel?)Serializer.Deserialize(wire, copy, (XmlTypeInfo)info) : Serializer.Deserialize(wire, copy, info);
        Assert.Equal(17, read!.Value);
        var spanRead = untyped ? (ContextOptionsModel?)Serializer.Deserialize(bytes.AsSpan(), copy, (XmlTypeInfo)info) : Serializer.Deserialize(bytes.AsSpan(), copy, info);
        Assert.Equal(17, spanRead!.Value);
        using var input = new MemoryStream(bytes);
        var streamRead = untyped ? (ContextOptionsModel?)Serializer.Deserialize(input, copy, (XmlTypeInfo)info) : Serializer.Deserialize(input, copy, info);
        Assert.Equal(17, streamRead!.Value); Assert.True(input.CanRead);
        Assert.False(context.Options.IgnoreNullValues); Assert.Empty(context.Options.Converters);
    }

    [Theory]
    [InlineData("dtd", "<!DOCTYPE r [<!ENTITY e 'v'>]><r>&e;</r>", "DTD")]
    [InlineData("depth", "<r><c/></r>", "XML depth exceeds the limit of 1")]
    [InlineData("document", "<r>0123456789012345678901234567890123456789</r>", "MaxCharactersInDocument")]
    [InlineData("entity", "<!DOCTYPE r [<!ENTITY e '12345'>]><r>&e;</r>", "MaxCharactersFromEntities")]
    [InlineData("external", "<!DOCTYPE r [<!ENTITY e SYSTEM 'urn:copy:blocked'>]><r>&e;</r>", "External XML entities and DTDs are not permitted.")]
    [InlineData("external-subset", "<!DOCTYPE r SYSTEM 'urn:copy:blocked'><r/>", "External XML entities and DTDs are not permitted.")]
    public void Copied_readers_preserve_security_reasons_and_relaxed_controls(string policy, string xml, string reason)
    {
        // The legacy reason argument is retained unchanged for InlineData identity.
        string ownedReason = policy switch
        {
            "depth" => "XML element nesting limit exceeded.",
            "document" => "XML document character limit exceeded.",
            "entity" => "XML expanded entity character limit exceeded.",
            _ => reason
        };
        foreach (bool stream in new[] { false, true })
        {
            var source = new XmlSerializerOptions();
            if (policy is "entity" or "external" or "external-subset") source.AllowDtd = true;
            if (string.Equals(policy, "depth", StringComparison.Ordinal)) source.MaxDepth = 1;
            if (string.Equals(policy, "document", StringComparison.Ordinal)) source.MaxCharactersInDocument = 16;
            if (string.Equals(policy, "entity", StringComparison.Ordinal)) source.MaxCharactersFromEntities = 4;
            var copy = new XmlSerializerOptions(source);
            var error = Assert.Throws<XmlProcessingException>(() => ReadAll(copy, xml, stream)); Assert.Contains(ownedReason, error.ToString());
            ParserErrorCode? code = policy switch { "depth" => ParserErrorCode.ElementNestingLimit, "document" => ParserErrorCode.DocumentLimit, "entity" => ParserErrorCode.EntityLimit, _ => null };
            if (code is { } quota)
            {
                var failure = Assert.IsType<ParserFailure>(error.InnerException);
                Assert.Equal(quota, failure.Code); Assert.Equal(ownedReason, failure.RawMessage);
            }
            Assert.False(source.IsReadOnly);
            switch (policy)
            {
                case "dtd": source.AllowDtd = true; Assert.Equal("v", ReadAll(new XmlSerializerOptions(source), xml, stream)); break;
                case "depth": source.MaxDepth = 4; Assert.Equal("", ReadAll(new XmlSerializerOptions(source), xml, stream)); break;
                case "document": source.MaxCharactersInDocument = 1024; Assert.Equal("0123456789012345678901234567890123456789", ReadAll(new XmlSerializerOptions(source), xml, stream)); break;
                case "entity": source.MaxCharactersFromEntities = 128; Assert.Equal("12345", ReadAll(new XmlSerializerOptions(source), xml, stream)); break;
                default: Assert.Equal("v", ReadAll(new XmlSerializerOptions(source), "<!DOCTYPE r [<!ENTITY e 'v'>]><r>&e;</r>", stream)); break;
            }
        }
    }

    [Fact]
    public void Copied_native_reader_decodes_utf16_and_leaves_borrowed_inputs_open_on_failure()
    {
        var copy = new XmlSerializerOptions(new XmlSerializerOptions());
        byte[] bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<r>é🙂</r>")).ToArray();
        using var stream = new MemoryStream(bytes); Assert.Equal("é🙂", ReadAll(copy, stream)); Assert.True(stream.CanRead);
        using var failed = new MemoryStream(Encoding.UTF8.GetBytes("<r>"));
        Assert.Throws<XmlProcessingException>(() => ReadAll(copy, failed)); Assert.True(failed.CanRead);
        Assert.Throws<XmlProcessingException>(() => ReadAll(copy, "<r>"));
    }

    [Fact]
    public void Parallel_copies_of_frozen_source_roundtrip_with_independent_settings_and_owned_lists()
    {
        var source = new XmlSerializerOptions { TypeInfoResolver = new OwnedOptionsContext() };
        source.Converters.Add(new OffsetConverter()); source.MakeReadOnly(); var copies = new XmlSerializerOptions[16];
        Parallel.For(0, copies.Length, i =>
        {
            var copy = new XmlSerializerOptions(source); Assert.False(copy.IsReadOnly); copy.MaxDepth = i + 2;
            var value = new ContextOptionsModel { Value = i + 11 };
            Assert.Equal(i + 11, Serializer.Deserialize<ContextOptionsModel>(Serializer.Serialize(value, copy), copy)!.Value); copies[i] = copy;
        });
        for (int i = 0; i < copies.Length; i++)
        {
            Assert.Equal(i + 2, copies[i].MaxDepth); Assert.NotSame(source.Converters, copies[i].Converters);
            for (int j = 0; j < i; j++) Assert.NotSame(copies[j].Converters, copies[i].Converters);
        }
        Assert.True(source.IsReadOnly); Assert.Equal(64, source.MaxDepth);
    }

    private static int _resolverCalls, _converterCalls;
    private static XmlSerializerOptions Configured()
    {
        _resolverCalls = _converterCalls = 0;
        var options = new XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true, AllowDtd = true, MaxDepth = 7,
            MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        options.TypeInfoResolver = new CountingResolver(_ => { _resolverCalls++; return null; });
        options.Converters.Add(new CountingConverter()); options.Converters.Add(new CountingConverter());
        return options;
    }
    private static XmlTypeInfo<ContextOptionsModel> Entry(OwnedOptionsContext context) =>
        (XmlTypeInfo<ContextOptionsModel>)context.GetTypeInfo(typeof(ContextOptionsModel))!;
    private static XmlTypeInfo Info(string name, Func<object>? factory = null) => new(typeof(ContextOptionsModel), name, factory ?? (() => new ContextOptionsModel()),
        [new("Value", typeof(int), o => ((ContextOptionsModel)o).Value, (o, v) => ((ContextOptionsModel)o).Value = (int)v!),
         new("Label", typeof(string), o => ((ContextOptionsModel)o).Label, (o, v) => ((ContextOptionsModel)o).Label = (string?)v)]);
    private static string ReadAll(XmlSerializerOptions options, string xml, bool stream = false)
    {
        using var text = new StringReader(xml); using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        try { return Read(stream ? options.CreateReader(input) : options.CreateReader(text)); }
        finally { Assert.True(input.CanRead); _ = text.Peek(); }
    }
    private static string ReadAll(XmlSerializerOptions options, Stream stream) => Read(options.CreateReader(stream));
    private static string Read(CoreXmlReader reader)
    {
        using (reader) { var value = new StringBuilder(); while (reader.Read()) if (reader.NodeType == CoreXmlNodeType.Text) value.Append(reader.Value); return value.ToString(); }
    }
    private sealed class CountingResolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class ShapeProbe() : TypeDelegator(typeof(List<int>))
    {
        public int Inspections { get; private set; }
        public override Type[] GetInterfaces() { Inspections++; return base.GetInterfaces(); }
    }
    private sealed class CountingConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Interlocked.Increment(ref _converterCalls); return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Interlocked.Increment(ref _converterCalls); writer.WriteValue(value); }
    }
    private sealed class OffsetConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }
}
