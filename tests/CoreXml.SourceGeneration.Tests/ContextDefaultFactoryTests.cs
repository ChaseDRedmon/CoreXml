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

public sealed class ContextDefaultFactoryTests
{
    [Test]
    public void Optional_factory_is_nullable_protected_virtual_and_not_a_prototype_property()
    {
        var method = typeof(XmlSerializerContext).GetMethod("CreateGeneratedOptions", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!;
        method.IsFamily.ShouldBeTrue(); method.IsVirtual.ShouldBeTrue(); method.IsAbstract.ShouldBeFalse(); method.GetParameters().ShouldBeEmpty();
        method.ReturnType.ShouldBe(typeof(XmlSerializerOptions));
        new NullabilityInfoContext().Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
        typeof(XmlSerializerContext).GetProperty("GeneratedSerializerOptions", BindingFlags.Instance | BindingFlags.NonPublic).ShouldBeNull();
    }
    [TestCase(false)] [TestCase(true)]
    public void Zero_and_null_construction_defer_null_factory_and_preserve_general_defaults(bool explicitNull)
    {
        var context = explicitNull ? new FactoryContext(null, () => null) : new FactoryContext(() => null);
        context.Calls.ShouldBe(0); context.Queries.ShouldBe(0);
        var options = context.Options;
        context.Calls.ShouldBe(1); context.Queries.ShouldBe(0); context.Options.ShouldBeSameAs(options);
        options.TypeInfoResolver.ShouldBeSameAs(context); options.IsReadOnly.ShouldBeTrue();
        options.XmlEdition.ShouldBe(Xml10Edition.Fifth); options.WriteIndented.ShouldBeFalse(); options.IgnoreNullValues.ShouldBeFalse(); options.AllowDtd.ShouldBeFalse();
        options.MaxDepth.ShouldBe(64); options.MaxCharactersInDocument.ShouldBe(16 * 1024 * 1024);
        options.MaxCharactersFromEntities.ShouldBe(1024 * 1024); options.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Skip); options.Converters.ShouldBeEmpty();
        new FactoryContext(() => null).Options.ShouldNotBeSameAs(options);
    }

    [Test]
    public void Returned_options_are_adopted_by_identity_with_settings_and_collaborators_then_frozen()
    {
        var converter = new OffsetConverter();
        var returned = new XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true, XmlEdition = Xml10Edition.Fourth, AllowDtd = true, MaxDepth = 5,
            MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        returned.Converters.Add(converter); var context = new FactoryContext(() => returned);
        returned.IsReadOnly.ShouldBeFalse(); returned.TypeInfoResolver.ShouldBeNull(); context.Calls.ShouldBe(0);
        context.Options.ShouldBeSameAs(returned); returned.IsReadOnly.ShouldBeTrue(); returned.TypeInfoResolver.ShouldBeSameAs(context); context.Calls.ShouldBe(1);
        returned.XmlEdition.ShouldBe(Xml10Edition.Fourth); returned.WriteIndented.ShouldBeTrue(); returned.IgnoreNullValues.ShouldBeTrue(); returned.AllowDtd.ShouldBeTrue(); returned.MaxDepth.ShouldBe(5);
        returned.MaxCharactersInDocument.ShouldBe(4096); returned.MaxCharactersFromEntities.ShouldBe(128);
        returned.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Disallow); returned.Converters.ShouldHaveSingleItem().ShouldBeSameAs(converter);
        Action[] mutations = [() => returned.WriteIndented = false, () => returned.IgnoreNullValues = false, () => returned.AllowDtd = false,
            () => returned.XmlEdition = Xml10Edition.Fifth, () => returned.MaxDepth = 6, () => returned.MaxCharactersInDocument = 5000, () => returned.MaxCharactersFromEntities = 200,
            () => returned.UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip, () => returned.TypeInfoResolver = null,
            () => returned.Converters.Add(converter), () => returned.Converters.Insert(0, converter), () => returned.Converters[0] = converter,
            () => returned.Converters.RemoveAt(0), () => returned.Converters.Remove(converter), () => returned.Converters.Clear()];
        mutations.ShouldAllMatch(action => ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(action));
    }

    [Test]
    public void Nonnull_supplied_options_bind_eagerly_and_never_call_or_merge_factory()
    {
        var supplied = new XmlSerializerOptions { MaxDepth = 3 };
        var context = new FactoryContext(supplied, () => throw new Exception("must bypass"));
        supplied.IsReadOnly.ShouldBeTrue(); supplied.TypeInfoResolver.ShouldBeSameAs(context); context.Calls.ShouldBe(0);
        context.Options.ShouldBeSameAs(supplied); context.Options.MaxDepth.ShouldBe(3); context.Options.WriteIndented.ShouldBeFalse();
        context.Calls.ShouldBe(0); context.Queries.ShouldBe(0);
    }
    [TestCase(true,false)] [TestCase(false,true)] [TestCase(true,true)]
    public void Invalid_factory_result_is_unchanged_and_failure_is_cached(bool frozen, bool resolved)
    {
        var resolver = new CountingResolver(); var returned = new XmlSerializerOptions { WriteIndented = true, TypeInfoResolver = resolved ? resolver : null };
        if (frozen) returned.MakeReadOnly(); var context = new FactoryContext(() => returned);
        var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = context.Options; });
        error.Message.ShouldBe("Context options must be mutable and must not already specify a type-info resolver.");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = context.Options; }).ShouldBeSameAs(error); context.Calls.ShouldBe(1);
        returned.IsReadOnly.ShouldBe(frozen); returned.TypeInfoResolver.ShouldBeSameAs(resolved ? resolver : null); returned.WriteIndented.ShouldBeTrue(); resolver.Queries.ShouldBe(0);
        int calls = 0;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new FactoryContext(returned, () => { calls++; return null; })); calls.ShouldBe(0);
    }

    [Test]
    public void Shared_default_and_sequential_reuse_reject_without_rebinding_or_retry()
    {
        var shared = XmlSerializerOptions.Default; var resolver = shared.TypeInfoResolver;
        var invalid = new FactoryContext(() => shared);
        var firstError = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = invalid.Options; });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = invalid.Options; }).ShouldBeSameAs(firstError); shared.TypeInfoResolver.ShouldBeSameAs(resolver); shared.IsReadOnly.ShouldBeTrue();
        var returned = new XmlSerializerOptions(); var first = new FactoryContext(() => returned); first.Options.ShouldBeSameAs(returned);
        var second = new FactoryContext(() => returned); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = second.Options; });
        returned.TypeInfoResolver.ShouldBeSameAs(first); first.Options.ShouldBeSameAs(returned); second.Calls.ShouldBe(1);
    }

    [Test]
    public void Escaping_factory_exception_is_cached_across_all_eight_routes_before_metadata_or_IO()
    {
        var sentinel = new InvalidOperationException("factory sentinel"); var context = new FactoryContext(() => throw sentinel);
        var value = new ContextOptionsModel { Value = 7 }; const string xml = "<wire><Value>7</Value></wire>"; byte[] bytes = Encoding.UTF8.GetBytes(xml);
        using var output = new MemoryStream(); using var input = new MemoryStream(bytes);
        Action[] routes = [() => Serializer.Serialize(value, context), () => Serializer.Serialize(value, typeof(ContextOptionsModel), context),
            () => Serializer.SerializeToUtf8Bytes(value, context), () => Serializer.Serialize(output, value, context),
            () => Serializer.Deserialize<ContextOptionsModel>(xml, context), () => Serializer.Deserialize(xml, typeof(ContextOptionsModel), context),
            () => Serializer.Deserialize<ContextOptionsModel>(input, context), () => Serializer.Deserialize<ContextOptionsModel>(bytes.AsSpan(), context)];
        routes.ShouldAllMatch(route => ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(route).ShouldBeSameAs(sentinel));
        context.Calls.ShouldBe(1); context.Queries.ShouldBe(0); output.Length.ShouldBe(0); input.Position.ShouldBe(0);
        output.CanWrite.ShouldBeTrue(); input.CanRead.ShouldBeTrue();
    }
    [TestCase(false)] [TestCase(true)]
    public void Standard_lazy_recursion_distinguishes_escaping_and_caught_nested_failure(bool catchNested)
    {
        FactoryContext context = null!; InvalidOperationException? nested = null;
        context = new FactoryContext(() => {
            if (!catchNested) return context.Options;
            nested = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = context.Options; });
            return new XmlSerializerOptions();
        });
        if (catchNested) { var options = context.Options; nested.ShouldNotBeNull(); context.Options.ShouldBeSameAs(options); options.IsReadOnly.ShouldBeTrue(); }
        else { var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = context.Options; }); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = context.Options; }).ShouldBeSameAs(error); }
        context.Calls.ShouldBe(1);
    }

    [Test]
    public void Gated_cold_first_access_runs_one_factory_and_publishes_one_identity()
    {
        const int count = 8; var values = new XmlSerializerOptions?[count]; var errors = new Exception?[count];
        using var ready = new CountdownEvent(count); using var attempting = new CountdownEvent(count);
        using var start = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); using var entered = new ManualResetEventSlim();
        var context = new FactoryContext(() => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("factory gate"); return new XmlSerializerOptions(); });
        var threads = Enumerable.Range(0, count).Select(i => new Thread(() => {
            errors[i] = TestRecord.Exception(() => { ready.Signal(); if (!start.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("start gate"); attempting.Signal(); values[i] = context.Options; });
        }) { IsBackground = true }).ToArray();
        int started = 0; var failures = new List<Exception>(count + 1);
        try {
            foreach (var thread in threads) { thread.Start(); started++; }
            ready.Wait(TimeSpan.FromSeconds(10)).ShouldBeTrue(); start.Set(); entered.Wait(TimeSpan.FromSeconds(10)).ShouldBeTrue(); attempting.Wait(TimeSpan.FromSeconds(10)).ShouldBeTrue();
        }
        catch (Exception error) { failures.Add(error); }
        finally {
            start.Set(); release.Set();
            for (int i = 0; i < started; i++) if (!threads[i].Join(TimeSpan.FromSeconds(10))) failures.Add(new TimeoutException($"worker {i} join"));
        }
        if (failures.Count != 0) throw new AggregateException(failures);
        errors.ShouldAllMatch(x => x.ShouldBeNull()); context.Calls.ShouldBe(1);
        values.ShouldAllMatch(value => { value.ShouldBeSameAs(values[0]); value!.IsReadOnly.ShouldBeTrue(); value.TypeInfoResolver.ShouldBeSameAs(context); });
    }

    [Test]
    public void Metadata_and_external_options_do_not_trigger_or_adopt_factory_defaults()
    {
        var returned = new XmlSerializerOptions { IgnoreNullValues = true }; returned.Converters.Add(new OffsetConverter());
        var context = new FactoryContext(() => returned); var other = new FactoryContext(() => new XmlSerializerOptions());
        other.GetTypeInfo(typeof(ContextOptionsModel)).ShouldBeSameAs(context.GetTypeInfo(typeof(ContextOptionsModel))); context.Calls.ShouldBe(0);
        var external = new XmlSerializerOptions { TypeInfoResolver = context }; var value = new ContextOptionsModel { Value = 7 };
        string plain = Serializer.Serialize(value, external); plain.ShouldContain("<Value>7</Value>",Shouldly.Case.Sensitive); plain.ShouldContain("nil=",Shouldly.Case.Sensitive); context.Calls.ShouldBe(0);
        string converted = Serializer.Serialize(value, context); converted.ShouldContain("<Value>107</Value>",Shouldly.Case.Sensitive); converted.ShouldNotContain("nil=",Shouldly.Case.Sensitive);
        Serializer.Deserialize<ContextOptionsModel>(converted, context)!.Value.ShouldBe(7); context.Calls.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), context));
        OwnedOptionsContext.Default.Entry.ShouldBeSameAs(context.GetTypeInfo(typeof(ContextOptionsModel))); other.Options.ShouldNotBeSameAs(context.Options);
    }
    [TestCase("dtd")] [TestCase("depth")] [TestCase("document")] [TestCase("entities")] [TestCase("external")] [TestCase("external-subset")]
    public void Factory_options_preserve_bounded_native_reader_security_and_source_ownership(string policy)
    {
        var options = new XmlSerializerOptions(); string xml, message;
        switch (policy) {
            case "dtd": xml = "<!DOCTYPE r [<!ENTITY x 'value'>]><r>&x;</r>"; message = "DTD"; break;
            case "depth": options.MaxDepth = 1; xml = "<r><c/></r>"; message = "XML element nesting limit exceeded."; break;
            case "document": options.MaxCharactersInDocument = 32; xml = "<r>" + new string('x', 64) + "</r>"; message = "XML document character limit exceeded."; break;
            case "entities": options.AllowDtd = true; options.MaxCharactersFromEntities = 4; xml = "<!DOCTYPE r [<!ENTITY x '12345'>]><r>&x;</r>"; message = "XML expanded entity character limit exceeded."; break;
            case "external": options.AllowDtd = true; xml = "<!DOCTYPE r [<!ENTITY x SYSTEM 'urn:stx:blocked'>]><r>&x;</r>"; message = "External XML entities and DTDs are not permitted."; break;
            default: options.AllowDtd = true; xml = "<!DOCTYPE r SYSTEM 'urn:stx:blocked'><r/>"; message = "External XML entities and DTDs are not permitted."; break;
        }
        var context = new FactoryContext(() => options);
        foreach (bool bytes in new[] { false, true }) {
            using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { using var reader = bytes ? context.Options.CreateReader(stream) : context.Options.CreateReader(text); while (reader.Read()) { } });
            error.Message.ShouldContain(message,Shouldly.Case.Sensitive);
            ParserErrorCode? code = policy switch { "depth" => ParserErrorCode.ElementNestingLimit, "document" => ParserErrorCode.DocumentLimit, "entities" => ParserErrorCode.EntityLimit, _ => null };
            if (code is { } quota)
            {
                var failure = error.InnerException.ShouldBeOfType<ParserFailure>();
                failure.Code.ShouldBe(quota); failure.RawMessage.ShouldBe(message);
            }
            stream.CanRead.ShouldBeTrue(); _ = text.Peek();
        }
        context.Calls.ShouldBe(1);
    }

    [Test]
    public void Factory_reader_keeps_stream_encoding_detection_and_text_reader_decoding_boundary()
    {
        const string xml = "<?xml version='1.0' encoding='utf-16'?><r>é</r>";
        var context = new FactoryContext(() => null); byte[] bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray();
        using var stream = new MemoryStream(bytes); using var text = new StringReader(xml);
        foreach (bool fromBytes in new[] { false, true }) { using var reader = fromBytes ? context.Options.CreateReader(stream) : context.Options.CreateReader(text); reader.MoveToContent(); reader.ReadElementContentAsString().ShouldBe("é"); reader.Read().ShouldBeFalse(); }
        stream.CanRead.ShouldBeTrue(); _ = text.Peek(); context.Calls.ShouldBe(1);
    }

    private sealed class FactoryContext : XmlSerializerContext
    {
        private readonly Func<XmlSerializerOptions?> _factory; private bool _constructed; private int _calls, _queries;
        internal FactoryContext(Func<XmlSerializerOptions?> factory) { _factory = factory; _constructed = true; }
        internal FactoryContext(XmlSerializerOptions? options, Func<XmlSerializerOptions?> factory) : base(options) { _factory = factory; _constructed = true; }
        internal int Calls => Volatile.Read(ref _calls); internal int Queries => Volatile.Read(ref _queries);
        protected override XmlSerializerOptions? CreateGeneratedOptions() { _constructed.ShouldBeTrue(); Interlocked.Increment(ref _calls); return _factory(); }
        public override XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref _queries); return OwnedOptionsContext.Default.GetTypeInfo(type); }
    }
    private sealed class CountingResolver : IXmlTypeInfoResolver { internal int Queries; public XmlTypeInfo? GetTypeInfo(Type type) { Queries++; return null; } }
    private sealed class OffsetConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }
}
