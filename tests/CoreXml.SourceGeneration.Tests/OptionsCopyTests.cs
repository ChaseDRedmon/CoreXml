using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class OptionsCopyTests
{
    [Test]
    public void Public_copy_constructor_is_additive_required_nonnullable_and_rejects_null()
    {
        typeof(XmlSerializerOptions).GetConstructors().Select(c => c.GetParameters().Length).Order().ShouldBe(new[] { 0, 1 });
        var constructor = typeof(XmlSerializerOptions).GetConstructor([typeof(XmlSerializerOptions)])!;
        var parameter = constructor.GetParameters().ShouldHaveSingleItem();
        constructor.IsPublic.ShouldBeTrue(); constructor.IsStatic.ShouldBeFalse();
        parameter.Name.ShouldBe("options"); parameter.ParameterType.ShouldBe(typeof(XmlSerializerOptions));
        parameter.IsOptional.ShouldBeFalse(); parameter.HasDefaultValue.ShouldBeFalse();
        new NullabilityInfoContext().Create(parameter).ReadState.ShouldBe(NullabilityState.NotNull);
        constructor.GetCustomAttributes().Any(a => a.GetType().FullName is
            "System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute" or "System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute").ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlSerializerOptions(null!)).ParamName.ShouldBe("options");
    }
    [TestCase(false)] [TestCase(true)]
    public void Copy_transfers_every_setting_without_freezing_or_executing_collaborators(bool freezeSource)
    {
        var source = Configured(); if (freezeSource) source.MakeReadOnly();
        var copy = new XmlSerializerOptions(source);
        copy.ShouldNotBeSameAs(source); copy.Converters.ShouldNotBeSameAs(source.Converters);
        copy.WriteIndented.ShouldBe(source.WriteIndented); copy.IgnoreNullValues.ShouldBe(source.IgnoreNullValues);
        copy.XmlEdition.ShouldBe(source.XmlEdition); copy.XmlVersion.ShouldBe(source.XmlVersion); copy.AllowDtd.ShouldBe(source.AllowDtd); copy.MaxDepth.ShouldBe(source.MaxDepth);
        copy.MaxCharactersInDocument.ShouldBe(source.MaxCharactersInDocument);
        copy.MaxCharactersFromEntities.ShouldBe(source.MaxCharactersFromEntities);
        copy.UnmappedMemberHandling.ShouldBe(source.UnmappedMemberHandling); copy.TypeInfoResolver.ShouldBeSameAs(source.TypeInfoResolver);
        copy.IsReadOnly.ShouldBeFalse(); source.IsReadOnly.ShouldBe(freezeSource);
        _resolverCalls.ShouldBe(0); _converterCalls.ShouldBe(0);
        copy.Converters[0].ShouldBeSameAs(source.Converters[0]); copy.Converters[1].ShouldBeSameAs(source.Converters[1]);
    }

    [Test]
    public void Public_default_and_plain_defaults_produce_fresh_mutable_copies()
    {
        var defaults = XmlSerializerOptions.Default;
        var copy = new XmlSerializerOptions(defaults); var plain = new XmlSerializerOptions(new XmlSerializerOptions());
        copy.IsReadOnly.ShouldBeFalse(); plain.IsReadOnly.ShouldBeFalse(); defaults.IsReadOnly.ShouldBeTrue();
        copy.XmlEdition.ShouldBe(Xml10Edition.Fifth); plain.XmlEdition.ShouldBe(Xml10Edition.Fifth); copy.XmlVersion.ShouldBe(XmlVersion.Xml10); plain.XmlVersion.ShouldBe(XmlVersion.Xml10); copy.WriteIndented.ShouldBeFalse(); copy.IgnoreNullValues.ShouldBeFalse(); copy.AllowDtd.ShouldBeFalse();
        copy.MaxDepth.ShouldBe(64); copy.MaxCharactersInDocument.ShouldBe(16 * 1024 * 1024);
        copy.MaxCharactersFromEntities.ShouldBe(1024 * 1024); copy.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Skip);
        copy.TypeInfoResolver.ShouldBeNull(); copy.Converters.ShouldBeEmpty(); copy.Converters.ShouldNotBeSameAs(defaults.Converters);
        copy.MaxDepth = 2; copy.Converters.Add(new CountingConverter());
        defaults.MaxDepth.ShouldBe(64); defaults.Converters.ShouldBeEmpty(); plain.MaxDepth.ShouldBe(64);
    }
    [TestCase("WriteIndented")] [TestCase("IgnoreNullValues")] [TestCase("AllowDtd")] [TestCase("MaxDepth")]
    [TestCase("MaxCharactersInDocument")] [TestCase("MaxCharactersFromEntities")] [TestCase("UnmappedMemberHandling")]
    [TestCase("TypeInfoResolver")]
    public void Changing_each_copied_setting_does_not_change_source(string setting)
    {
        var source = Configured(); var copy = new XmlSerializerOptions(source); var resolver = source.TypeInfoResolver;
        switch (setting)
        {
            case "WriteIndented": copy.WriteIndented = false; source.WriteIndented.ShouldBeTrue(); break;
            case "IgnoreNullValues": copy.IgnoreNullValues = false; source.IgnoreNullValues.ShouldBeTrue(); break;
            case "AllowDtd": copy.AllowDtd = false; source.AllowDtd.ShouldBeTrue(); break;
            case "MaxDepth": copy.MaxDepth++; source.MaxDepth.ShouldBe(7); break;
            case "MaxCharactersInDocument": copy.MaxCharactersInDocument++; source.MaxCharactersInDocument.ShouldBe(4096); break;
            case "MaxCharactersFromEntities": copy.MaxCharactersFromEntities++; source.MaxCharactersFromEntities.ShouldBe(128); break;
            case "UnmappedMemberHandling": copy.UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip; source.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Disallow); break;
            default: copy.TypeInfoResolver = null; source.TypeInfoResolver.ShouldBeSameAs(resolver); break;
        }
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => copy.MaxDepth = 0);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => copy.MaxCharactersInDocument = 0);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => copy.MaxCharactersFromEntities = 0);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => copy.UnmappedMemberHandling = (XmlUnmappedMemberHandling)2);
    }
    [TestCase(false)] [TestCase(true)]
    public void Every_converter_list_mutation_is_independent_in_both_directions(bool mutateSource)
    {
        var item = new CountingConverter();
        Action<IList<XmlConverter>>[] mutations = [v => v.Add(new CountingConverter()), v => v.Insert(0, new CountingConverter()),
            v => v[0] = new CountingConverter(), v => v.Remove(item).ShouldBeTrue(), v => v.RemoveAt(0), v => v.Clear()];
        foreach (var mutate in mutations)
        {
            var source = new XmlSerializerOptions(); source.Converters.Add(item); source.Converters.Add(item);
            var copy = new XmlSerializerOptions(source);
            var changed = mutateSource ? source : copy; var other = mutateSource ? copy : source;
            var held = other.Converters; mutate(changed.Converters);
            other.Converters.ShouldBeSameAs(held); held.Count.ShouldBe(2);
            held[0].ShouldBeSameAs(item); held[1].ShouldBeSameAs(item); held.ShouldNotBeSameAs(changed.Converters);
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Freeze_and_held_converter_guards_belong_only_to_their_owner(bool freezeSource)
    {
        var source = new XmlSerializerOptions(); var converter = new CountingConverter(); source.Converters.Add(converter);
        var copy = new XmlSerializerOptions(source); var frozen = freezeSource ? source : copy; var mutable = freezeSource ? copy : source;
        var held = frozen.Converters; frozen.MakeReadOnly();
        mutable.MaxDepth = 2; mutable.Converters.Add(new CountingConverter()); mutable.IsReadOnly.ShouldBeFalse();
        frozen.MaxDepth.ShouldBe(64); frozen.Converters.ShouldHaveSingleItem();
        Action[] attempts = [() => frozen.WriteIndented = true, () => frozen.IgnoreNullValues = true,
            () => frozen.XmlEdition = Xml10Edition.Fourth, () => frozen.AllowDtd = true, () => frozen.MaxDepth = 2, () => frozen.MaxCharactersInDocument = 2,
            () => frozen.MaxCharactersFromEntities = 2, () => frozen.UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
            () => frozen.TypeInfoResolver = null, () => held.Add(converter), () => held.Insert(0, converter),
            () => held[0] = converter, () => held.Remove(converter), () => held.RemoveAt(0), () => held.Clear()];
        attempts.ShouldAllMatch(attempt => ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(attempt));
        // Preserve the existing Collection<T> quirks; this task does not change the collection API.
        held.IsReadOnly.ShouldBeFalse(); held.Remove(new CountingConverter()).ShouldBeFalse();
    }

    [Test]
    public void Context_owned_source_retains_its_original_binding_until_copy_is_explicitly_cleared()
    {
        var context = new OwnedOptionsContext(); var source = context.Options; var copy = new XmlSerializerOptions(source);
        source.IsReadOnly.ShouldBeTrue(); copy.IsReadOnly.ShouldBeFalse(); copy.TypeInfoResolver.ShouldBeSameAs(context);
        context.Options.ShouldBeSameAs(source); context.Options.ShouldNotBeSameAs(copy);
        copy.TypeInfoResolver!.GetTypeInfo(typeof(ContextOptionsModel)).ShouldBeSameAs(Entry(context));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new OwnedOptionsContext(copy));
        copy.IsReadOnly.ShouldBeFalse(); copy.TypeInfoResolver.ShouldBeSameAs(context);
        copy.TypeInfoResolver = null; var rebound = new OwnedOptionsContext(copy);
        rebound.Options.ShouldBeSameAs(copy); copy.TypeInfoResolver.ShouldBeSameAs(rebound); copy.IsReadOnly.ShouldBeTrue();
        context.Options.ShouldBeSameAs(source); source.TypeInfoResolver.ShouldBeSameAs(context);
        Entry(rebound).ShouldBeSameAs(Entry(context));
    }
    [TestCase("success")] [TestCase("miss")] [TestCase("wrong")] [TestCase("exception")]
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
        if (string.Equals(state, "success", StringComparison.Ordinal)) Serializer.Serialize(value, source).ShouldBe("<original><Value>11</Value><Label>seventeen</Label></original>");
        else
        {
            sourceFailure = TestRecord.Exception(() => Serializer.Serialize(value, source)); sourceFailure.ShouldNotBeNull();
            sourceFailure!.GetType().ShouldBe(string.Equals(state, "miss", StringComparison.Ordinal) ? typeof(NotSupportedException) : string.Equals(state, "wrong", StringComparison.Ordinal) ? typeof(InvalidOperationException) : typeof(IOException));
            if (string.Equals(state, "exception", StringComparison.Ordinal)) sourceFailure.ShouldBeSameAs(failure);
        }
        calls.ShouldBe(1); repaired = true;
        var copy = new XmlSerializerOptions(source);
        calls.ShouldBe(1); factories.ShouldBe(0); copy.IsReadOnly.ShouldBeFalse(); copy.TypeInfoResolver.ShouldBeSameAs(resolver);
        const string wire = "<repaired><Value>11</Value><Label>seventeen</Label></repaired>";
        Serializer.Serialize(value, copy).ShouldBe(wire); calls.ShouldBe(2);
        var read = Serializer.Deserialize<ContextOptionsModel>(wire, copy)!;
        read.Value.ShouldBe(11); read.Label.ShouldBe("seventeen"); factories.ShouldBe(1); calls.ShouldBe(2);
        if (string.Equals(state, "success", StringComparison.Ordinal)) Serializer.Serialize(value, source).ShouldContain("<original>",Shouldly.Case.Sensitive);
        else TestRecord.Exception(() => Serializer.Serialize(value, source)).ShouldBeSameAs(sourceFailure);
        calls.ShouldBe(2);
    }

    [Test]
    public void Collection_shape_inspection_is_cached_independently_for_each_copy()
    {
        var type = new ShapeProbe(); var source = new XmlSerializerOptions(); var value = new List<int> { 11, 17 };
        const string wire = "<List><Item>11</Item><Item>17</Item></List>";
        Serializer.Serialize(value, type, source).ShouldBe(wire); type.Inspections.ShouldBe(1);
        var copy = new XmlSerializerOptions(source); type.Inspections.ShouldBe(1);
        Serializer.Serialize(value, type, copy).ShouldBe(wire); type.Inspections.ShouldBe(2);
        Serializer.Serialize(value, type, source).ShouldBe(wire); type.Inspections.ShouldBe(2);
    }

    [Test]
    public void Immutable_composition_registration_and_modifier_branches_do_not_change_copied_resolver()
    {
        var original = Info("wire"); var middle = Info("middle"); var final = Info("final"); var trace = new List<int>(); int queries = 0;
        IXmlTypeInfoResolver?[] registrations = [null, new CountingResolver(_ => { queries++; return original; })];
        var resolver = XmlTypeInfoResolver.Combine(registrations)
            .WithAddedModifier(info => { info.ShouldBeSameAs(original); trace.Add(1); return middle; })
            .WithAddedModifier(info => { info.ShouldBeSameAs(middle); trace.Add(2); return final; });
        var copy = new XmlSerializerOptions(new XmlSerializerOptions { TypeInfoResolver = resolver });
        registrations[1] = new CountingResolver(_ => throw new IOException("changed input"));
        _ = resolver.WithAddedModifier(_ => throw new IOException("unselected branch"));
        copy.TypeInfoResolver.ShouldBeSameAs(resolver); queries.ShouldBe(0); trace.ShouldBeEmpty();
        var value = new ContextOptionsModel { Value = 11, Label = "seventeen" };
        Serializer.Serialize(value, copy).ShouldContain("<final>",Shouldly.Case.Sensitive); Serializer.Serialize(value, copy).ShouldContain("<final>",Shouldly.Case.Sensitive);
        queries.ShouldBe(1); trace.ShouldBe([1, 2]); original.RootName.Name.ShouldBe("wire");
    }

    [Test]
    public void Explicit_resolver_miss_stays_a_miss_in_copy_without_reflection_fallback()
    {
        int calls = 0; var source = new XmlSerializerOptions { TypeInfoResolver = new CountingResolver(_ => { calls++; return null; }) };
        var copy = new XmlSerializerOptions(source);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), copy));
        calls.ShouldBe(1); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), source));
        calls.ShouldBe(2);
    }

    [Test]
    public void All_eight_legacy_options_routes_use_real_nondefault_copy_settings_and_leave_streams_open()
    {
        var source = new XmlSerializerOptions { IgnoreNullValues = true, WriteIndented = true }; source.Converters.Add(new OffsetConverter());
        var copy = new XmlSerializerOptions(source); copy.TypeInfoResolver = new OwnedOptionsContext();
        var value = new ContextOptionsModel { Value = 7 }; string xml = Serializer.Serialize(value, copy);
        xml.ShouldContain("<Value>107</Value>",Shouldly.Case.Sensitive); xml.ShouldContain('\n'); xml.ShouldNotContain("nil=",Shouldly.Case.Sensitive);
        Serializer.Serialize(value, typeof(ContextOptionsModel), copy).ShouldBe(xml);
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, copy); Encoding.UTF8.GetString(bytes).ShouldBe(xml);
        using var output = new MemoryStream(); Serializer.Serialize(output, value, copy); output.CanWrite.ShouldBeTrue(); output.ToArray().ShouldBe(bytes);
        Serializer.Deserialize<ContextOptionsModel>(xml, copy)!.Value.ShouldBe(7);
        Serializer.Deserialize(xml, typeof(ContextOptionsModel), copy).ShouldBeOfType<ContextOptionsModel>().Value.ShouldBe(7);
        using var input = new MemoryStream(bytes); Serializer.Deserialize<ContextOptionsModel>(input, copy)!.Value.ShouldBe(7); input.CanRead.ShouldBeTrue();
        Serializer.Deserialize<ContextOptionsModel>(bytes.AsSpan(), copy)!.Value.ShouldBe(7);
        copy.Converters[0].ShouldBeSameAs(source.Converters[0]); copy.Converters.ShouldNotBeSameAs(source.Converters);
        source.IsReadOnly.ShouldBeFalse();
    }
    [TestCase(false)] [TestCase(true)]
    public void Typed_and_untyped_metadata_routes_use_actual_copy_options_not_context_options(bool untyped)
    {
        var context = new OwnedOptionsContext(); var copy = new XmlSerializerOptions(context.Options) { IgnoreNullValues = true };
        copy.Converters.Add(new OffsetConverter()); var info = Entry(context); var value = new ContextOptionsModel { Value = 17 };
        string wire = untyped ? Serializer.Serialize((object)value, copy, (XmlTypeInfo)info) : Serializer.Serialize(value, copy, info);
        wire.ShouldContain("<Value>117</Value>",Shouldly.Case.Sensitive); wire.ShouldNotContain("nil=",Shouldly.Case.Sensitive);
        var bytes = untyped ? Serializer.SerializeToUtf8Bytes((object)value, copy, (XmlTypeInfo)info) : Serializer.SerializeToUtf8Bytes(value, copy, info);
        Encoding.UTF8.GetString(bytes).ShouldBe(wire);
        using var output = new MemoryStream();
        if (untyped) Serializer.Serialize(output, (object)value, copy, (XmlTypeInfo)info); else Serializer.Serialize(output, value, copy, info);
        output.ToArray().ShouldBe(bytes); output.CanWrite.ShouldBeTrue();
        var read = untyped ? (ContextOptionsModel?)Serializer.Deserialize(wire, copy, (XmlTypeInfo)info) : Serializer.Deserialize(wire, copy, info);
        read!.Value.ShouldBe(17);
        var spanRead = untyped ? (ContextOptionsModel?)Serializer.Deserialize(bytes.AsSpan(), copy, (XmlTypeInfo)info) : Serializer.Deserialize(bytes.AsSpan(), copy, info);
        spanRead!.Value.ShouldBe(17);
        using var input = new MemoryStream(bytes);
        var streamRead = untyped ? (ContextOptionsModel?)Serializer.Deserialize(input, copy, (XmlTypeInfo)info) : Serializer.Deserialize(input, copy, info);
        streamRead!.Value.ShouldBe(17); input.CanRead.ShouldBeTrue();
        context.Options.IgnoreNullValues.ShouldBeFalse(); context.Options.Converters.ShouldBeEmpty();
    }
    [TestCase("dtd","<!DOCTYPE r [<!ENTITY e 'v'>]><r>&e;</r>","DTD")]
    [TestCase("depth","<r><c/></r>","XML depth exceeds the limit of 1")]
    [TestCase("document","<r>0123456789012345678901234567890123456789</r>","MaxCharactersInDocument")]
    [TestCase("entity","<!DOCTYPE r [<!ENTITY e '12345'>]><r>&e;</r>","MaxCharactersFromEntities")]
    [TestCase("external","<!DOCTYPE r [<!ENTITY e SYSTEM 'urn:copy:blocked'>]><r>&e;</r>","External XML entities and DTDs are not permitted.")]
    [TestCase("external-subset","<!DOCTYPE r SYSTEM 'urn:copy:blocked'><r/>","External XML entities and DTDs are not permitted.")]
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
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAll(copy, xml, stream)); error.ToString().ShouldContain(ownedReason,Shouldly.Case.Sensitive);
            ParserErrorCode? code = policy switch { "depth" => ParserErrorCode.ElementNestingLimit, "document" => ParserErrorCode.DocumentLimit, "entity" => ParserErrorCode.EntityLimit, _ => null };
            if (code is { } quota)
            {
                var failure = error.InnerException.ShouldBeOfType<ParserFailure>();
                failure.Code.ShouldBe(quota); failure.RawMessage.ShouldBe(ownedReason);
            }
            source.IsReadOnly.ShouldBeFalse();
            switch (policy)
            {
                case "dtd": source.AllowDtd = true; ReadAll(new XmlSerializerOptions(source), xml, stream).ShouldBe("v"); break;
                case "depth": source.MaxDepth = 4; ReadAll(new XmlSerializerOptions(source), xml, stream).ShouldBe(""); break;
                case "document": source.MaxCharactersInDocument = 1024; ReadAll(new XmlSerializerOptions(source), xml, stream).ShouldBe("0123456789012345678901234567890123456789"); break;
                case "entity": source.MaxCharactersFromEntities = 128; ReadAll(new XmlSerializerOptions(source), xml, stream).ShouldBe("12345"); break;
                default: ReadAll(new XmlSerializerOptions(source), "<!DOCTYPE r [<!ENTITY e 'v'>]><r>&e;</r>", stream).ShouldBe("v"); break;
            }
        }
    }

    [Test]
    public void Copied_native_reader_decodes_utf16_and_leaves_borrowed_inputs_open_on_failure()
    {
        var copy = new XmlSerializerOptions(new XmlSerializerOptions());
        byte[] bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<r>é🙂</r>")).ToArray();
        using var stream = new MemoryStream(bytes); ReadAll(copy, stream).ShouldBe("é🙂"); stream.CanRead.ShouldBeTrue();
        using var failed = new MemoryStream(Encoding.UTF8.GetBytes("<r>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAll(copy, failed)); failed.CanRead.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAll(copy, "<r>"));
    }

    [Test]
    public void Parallel_copies_of_frozen_source_roundtrip_with_independent_settings_and_owned_lists()
    {
        var source = new XmlSerializerOptions { TypeInfoResolver = new OwnedOptionsContext() };
        source.Converters.Add(new OffsetConverter()); source.MakeReadOnly(); var copies = new XmlSerializerOptions[16];
        Parallel.For(0, copies.Length, i =>
        {
            var copy = new XmlSerializerOptions(source); copy.IsReadOnly.ShouldBeFalse(); copy.MaxDepth = i + 2;
            var value = new ContextOptionsModel { Value = i + 11 };
            Serializer.Deserialize<ContextOptionsModel>(Serializer.Serialize(value, copy), copy)!.Value.ShouldBe(i + 11); copies[i] = copy;
        });
        for (int i = 0; i < copies.Length; i++)
        {
            copies[i].MaxDepth.ShouldBe(i + 2); copies[i].Converters.ShouldNotBeSameAs(source.Converters);
            for (int j = 0; j < i; j++) copies[i].Converters.ShouldNotBeSameAs(copies[j].Converters);
        }
        source.IsReadOnly.ShouldBeTrue(); source.MaxDepth.ShouldBe(64);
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
        finally { input.CanRead.ShouldBeTrue(); _ = text.Peek(); }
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
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Interlocked.Increment(ref _converterCalls); writer.WriteValue(value); }
    }
    private sealed class OffsetConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }
}
