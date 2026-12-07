using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ContextDefaultFactoryTests
{
    [Fact]
    public void Optional_factory_is_nullable_protected_virtual_and_not_a_prototype_property()
    {
        var method = typeof(XmlSerializerContext).GetMethod("CreateGeneratedOptions", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!;
        Assert.True(method.IsFamily); Assert.True(method.IsVirtual); Assert.False(method.IsAbstract); Assert.Empty(method.GetParameters());
        Assert.Equal(typeof(XmlSerializerOptions), method.ReturnType);
        Assert.Equal(NullabilityState.Nullable, new NullabilityInfoContext().Create(method.ReturnParameter).ReadState);
        Assert.Null(typeof(XmlSerializerContext).GetProperty("GeneratedSerializerOptions", BindingFlags.Instance | BindingFlags.NonPublic));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Zero_and_null_construction_defer_null_factory_and_preserve_general_defaults(bool explicitNull)
    {
        var context = explicitNull ? new FactoryContext(null, () => null) : new FactoryContext(() => null);
        Assert.Equal(0, context.Calls); Assert.Equal(0, context.Queries);
        var options = context.Options;
        Assert.Equal(1, context.Calls); Assert.Equal(0, context.Queries); Assert.Same(options, context.Options);
        Assert.Same(context, options.TypeInfoResolver); Assert.True(options.IsReadOnly);
        Assert.Equal(Xml10Edition.Fifth, options.XmlEdition); Assert.False(options.WriteIndented); Assert.False(options.IgnoreNullValues); Assert.False(options.AllowDtd);
        Assert.Equal(64, options.MaxDepth); Assert.Equal(16 * 1024 * 1024, options.MaxCharactersInDocument);
        Assert.Equal(1024 * 1024, options.MaxCharactersFromEntities); Assert.Equal(XmlUnmappedMemberHandling.Skip, options.UnmappedMemberHandling); Assert.Empty(options.Converters);
        Assert.NotSame(options, new FactoryContext(() => null).Options);
    }

    [Fact]
    public void Returned_options_are_adopted_by_identity_with_settings_and_collaborators_then_frozen()
    {
        var converter = new OffsetConverter();
        var returned = new XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true, XmlEdition = Xml10Edition.Fourth, AllowDtd = true, MaxDepth = 5,
            MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        returned.Converters.Add(converter); var context = new FactoryContext(() => returned);
        Assert.False(returned.IsReadOnly); Assert.Null(returned.TypeInfoResolver); Assert.Equal(0, context.Calls);
        Assert.Same(returned, context.Options); Assert.True(returned.IsReadOnly); Assert.Same(context, returned.TypeInfoResolver); Assert.Equal(1, context.Calls);
        Assert.Equal(Xml10Edition.Fourth, returned.XmlEdition); Assert.True(returned.WriteIndented); Assert.True(returned.IgnoreNullValues); Assert.True(returned.AllowDtd); Assert.Equal(5, returned.MaxDepth);
        Assert.Equal(4096, returned.MaxCharactersInDocument); Assert.Equal(128, returned.MaxCharactersFromEntities);
        Assert.Equal(XmlUnmappedMemberHandling.Disallow, returned.UnmappedMemberHandling); Assert.Same(converter, Assert.Single(returned.Converters));
        Action[] mutations = [() => returned.WriteIndented = false, () => returned.IgnoreNullValues = false, () => returned.AllowDtd = false,
            () => returned.XmlEdition = Xml10Edition.Fifth, () => returned.MaxDepth = 6, () => returned.MaxCharactersInDocument = 5000, () => returned.MaxCharactersFromEntities = 200,
            () => returned.UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip, () => returned.TypeInfoResolver = null,
            () => returned.Converters.Add(converter), () => returned.Converters.Insert(0, converter), () => returned.Converters[0] = converter,
            () => returned.Converters.RemoveAt(0), () => returned.Converters.Remove(converter), () => returned.Converters.Clear()];
        Assert.All(mutations, action => Assert.Throws<InvalidOperationException>(action));
    }

    [Fact]
    public void Nonnull_supplied_options_bind_eagerly_and_never_call_or_merge_factory()
    {
        var supplied = new XmlSerializerOptions { MaxDepth = 3 };
        var context = new FactoryContext(supplied, () => throw new Exception("must bypass"));
        Assert.True(supplied.IsReadOnly); Assert.Same(context, supplied.TypeInfoResolver); Assert.Equal(0, context.Calls);
        Assert.Same(supplied, context.Options); Assert.Equal(3, context.Options.MaxDepth); Assert.False(context.Options.WriteIndented);
        Assert.Equal(0, context.Calls); Assert.Equal(0, context.Queries);
    }

    [Theory]
    [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
    public void Invalid_factory_result_is_unchanged_and_failure_is_cached(bool frozen, bool resolved)
    {
        var resolver = new CountingResolver(); var returned = new XmlSerializerOptions { WriteIndented = true, TypeInfoResolver = resolved ? resolver : null };
        if (frozen) returned.MakeReadOnly(); var context = new FactoryContext(() => returned);
        var error = Assert.Throws<InvalidOperationException>(() => { _ = context.Options; });
        Assert.Equal("Context options must be mutable and must not already specify a type-info resolver.", error.Message);
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => { _ = context.Options; })); Assert.Equal(1, context.Calls);
        Assert.Equal(frozen, returned.IsReadOnly); Assert.Same(resolved ? resolver : null, returned.TypeInfoResolver); Assert.True(returned.WriteIndented); Assert.Equal(0, resolver.Queries);
        int calls = 0;
        Assert.Throws<InvalidOperationException>(() => new FactoryContext(returned, () => { calls++; return null; })); Assert.Equal(0, calls);
    }

    [Fact]
    public void Shared_default_and_sequential_reuse_reject_without_rebinding_or_retry()
    {
        var shared = XmlSerializerOptions.Default; var resolver = shared.TypeInfoResolver;
        var invalid = new FactoryContext(() => shared);
        var firstError = Assert.Throws<InvalidOperationException>(() => { _ = invalid.Options; });
        Assert.Same(firstError, Assert.Throws<InvalidOperationException>(() => { _ = invalid.Options; })); Assert.Same(resolver, shared.TypeInfoResolver); Assert.True(shared.IsReadOnly);
        var returned = new XmlSerializerOptions(); var first = new FactoryContext(() => returned); Assert.Same(returned, first.Options);
        var second = new FactoryContext(() => returned); Assert.Throws<InvalidOperationException>(() => { _ = second.Options; });
        Assert.Same(first, returned.TypeInfoResolver); Assert.Same(returned, first.Options); Assert.Equal(1, second.Calls);
    }

    [Fact]
    public void Escaping_factory_exception_is_cached_across_all_eight_routes_before_metadata_or_IO()
    {
        var sentinel = new InvalidOperationException("factory sentinel"); var context = new FactoryContext(() => throw sentinel);
        var value = new ContextOptionsModel { Value = 7 }; const string xml = "<wire><Value>7</Value></wire>"; byte[] bytes = Encoding.UTF8.GetBytes(xml);
        using var output = new MemoryStream(); using var input = new MemoryStream(bytes);
        Action[] routes = [() => Serializer.Serialize(value, context), () => Serializer.Serialize(value, typeof(ContextOptionsModel), context),
            () => Serializer.SerializeToUtf8Bytes(value, context), () => Serializer.Serialize(output, value, context),
            () => Serializer.Deserialize<ContextOptionsModel>(xml, context), () => Serializer.Deserialize(xml, typeof(ContextOptionsModel), context),
            () => Serializer.Deserialize<ContextOptionsModel>(input, context), () => Serializer.Deserialize<ContextOptionsModel>(bytes.AsSpan(), context)];
        Assert.All(routes, route => Assert.Same(sentinel, Assert.Throws<InvalidOperationException>(route)));
        Assert.Equal(1, context.Calls); Assert.Equal(0, context.Queries); Assert.Equal(0, output.Length); Assert.Equal(0, input.Position);
        Assert.True(output.CanWrite); Assert.True(input.CanRead);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Standard_lazy_recursion_distinguishes_escaping_and_caught_nested_failure(bool catchNested)
    {
        FactoryContext context = null!; InvalidOperationException? nested = null;
        context = new FactoryContext(() => {
            if (!catchNested) return context.Options;
            nested = Assert.Throws<InvalidOperationException>(() => { _ = context.Options; });
            return new XmlSerializerOptions();
        });
        if (catchNested) { var options = context.Options; Assert.NotNull(nested); Assert.Same(options, context.Options); Assert.True(options.IsReadOnly); }
        else { var error = Assert.Throws<InvalidOperationException>(() => { _ = context.Options; }); Assert.Same(error, Assert.Throws<InvalidOperationException>(() => { _ = context.Options; })); }
        Assert.Equal(1, context.Calls);
    }

    [Fact]
    public void Gated_cold_first_access_runs_one_factory_and_publishes_one_identity()
    {
        const int count = 8; var values = new XmlSerializerOptions?[count]; var errors = new Exception?[count];
        using var ready = new CountdownEvent(count); using var attempting = new CountdownEvent(count);
        using var start = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); using var entered = new ManualResetEventSlim();
        var context = new FactoryContext(() => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("factory gate"); return new XmlSerializerOptions(); });
        var threads = Enumerable.Range(0, count).Select(i => new Thread(() => {
            errors[i] = Xunit.Record.Exception(() => { ready.Signal(); if (!start.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("start gate"); attempting.Signal(); values[i] = context.Options; });
        }) { IsBackground = true }).ToArray();
        int started = 0; var failures = new List<Exception>(count + 1);
        try {
            foreach (var thread in threads) { thread.Start(); started++; }
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10))); start.Set(); Assert.True(entered.Wait(TimeSpan.FromSeconds(10))); Assert.True(attempting.Wait(TimeSpan.FromSeconds(10)));
        }
        catch (Exception error) { failures.Add(error); }
        finally {
            start.Set(); release.Set();
            for (int i = 0; i < started; i++) if (!threads[i].Join(TimeSpan.FromSeconds(10))) failures.Add(new TimeoutException($"worker {i} join"));
        }
        if (failures.Count != 0) throw new AggregateException(failures);
        Assert.All(errors, Assert.Null); Assert.Equal(1, context.Calls);
        Assert.All(values, value => { Assert.Same(values[0], value); Assert.True(value!.IsReadOnly); Assert.Same(context, value.TypeInfoResolver); });
    }

    [Fact]
    public void Metadata_and_external_options_do_not_trigger_or_adopt_factory_defaults()
    {
        var returned = new XmlSerializerOptions { IgnoreNullValues = true }; returned.Converters.Add(new OffsetConverter());
        var context = new FactoryContext(() => returned); var other = new FactoryContext(() => new XmlSerializerOptions());
        Assert.Same(context.GetTypeInfo(typeof(ContextOptionsModel)), other.GetTypeInfo(typeof(ContextOptionsModel))); Assert.Equal(0, context.Calls);
        var external = new XmlSerializerOptions { TypeInfoResolver = context }; var value = new ContextOptionsModel { Value = 7 };
        string plain = Serializer.Serialize(value, external); Assert.Contains("<Value>7</Value>", plain); Assert.Contains("nil=", plain); Assert.Equal(0, context.Calls);
        string converted = Serializer.Serialize(value, context); Assert.Contains("<Value>107</Value>", converted); Assert.DoesNotContain("nil=", converted);
        Assert.Equal(7, Serializer.Deserialize<ContextOptionsModel>(converted, context)!.Value); Assert.Equal(1, context.Calls);
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), context));
        Assert.Same(context.GetTypeInfo(typeof(ContextOptionsModel)), OwnedOptionsContext.Default.Entry); Assert.NotSame(context.Options, other.Options);
    }

    [Theory]
    [InlineData("dtd")] [InlineData("depth")] [InlineData("document")] [InlineData("entities")] [InlineData("external")] [InlineData("external-subset")]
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
            var error = Assert.Throws<XmlProcessingException>(() => { using var reader = bytes ? context.Options.CreateReader(stream) : context.Options.CreateReader(text); while (reader.Read()) { } });
            Assert.Contains(message, error.Message);
            ParserErrorCode? code = policy switch { "depth" => ParserErrorCode.ElementNestingLimit, "document" => ParserErrorCode.DocumentLimit, "entities" => ParserErrorCode.EntityLimit, _ => null };
            if (code is { } quota)
            {
                var failure = Assert.IsType<ParserFailure>(error.InnerException);
                Assert.Equal(quota, failure.Code); Assert.Equal(message, failure.RawMessage);
            }
            Assert.True(stream.CanRead); _ = text.Peek();
        }
        Assert.Equal(1, context.Calls);
    }

    [Fact]
    public void Factory_reader_keeps_stream_encoding_detection_and_text_reader_decoding_boundary()
    {
        const string xml = "<?xml version='1.0' encoding='utf-16'?><r>é</r>";
        var context = new FactoryContext(() => null); byte[] bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray();
        using var stream = new MemoryStream(bytes); using var text = new StringReader(xml);
        foreach (bool fromBytes in new[] { false, true }) { using var reader = fromBytes ? context.Options.CreateReader(stream) : context.Options.CreateReader(text); reader.MoveToContent(); Assert.Equal("é", reader.ReadElementContentAsString()); Assert.False(reader.Read()); }
        Assert.True(stream.CanRead); _ = text.Peek(); Assert.Equal(1, context.Calls);
    }

    private sealed class FactoryContext : XmlSerializerContext
    {
        private readonly Func<XmlSerializerOptions?> _factory; private bool _constructed; private int _calls, _queries;
        internal FactoryContext(Func<XmlSerializerOptions?> factory) { _factory = factory; _constructed = true; }
        internal FactoryContext(XmlSerializerOptions? options, Func<XmlSerializerOptions?> factory) : base(options) { _factory = factory; _constructed = true; }
        internal int Calls => Volatile.Read(ref _calls); internal int Queries => Volatile.Read(ref _queries);
        protected override XmlSerializerOptions? CreateGeneratedOptions() { Assert.True(_constructed); Interlocked.Increment(ref _calls); return _factory(); }
        public override XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref _queries); return OwnedOptionsContext.Default.GetTypeInfo(type); }
    }
    private sealed class CountingResolver : IXmlTypeInfoResolver { internal int Queries; public XmlTypeInfo? GetTypeInfo(Type type) { Queries++; return null; } }
    private sealed class OffsetConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }
}
