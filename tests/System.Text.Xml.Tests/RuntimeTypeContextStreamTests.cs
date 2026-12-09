using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class RuntimeTypeContextStreamTests
{
    [Fact]
    public void Public_signature_and_warning_contract_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Serialize), BindingFlags.Public | BindingFlags.Static,
            null, [typeof(Stream), typeof(object), typeof(Type), typeof(XmlSerializerContext)], null)!;
        Assert.NotNull(method); Assert.False(method.IsGenericMethod); Assert.Equal(typeof(void), method.ReturnType);
        var args = method.GetParameters();
        Assert.Equal(new[] { "utf8Xml", "value", "inputType", "context" }, args.Select(p => p.Name), StringComparer.Ordinal);
        Assert.All(args, p => { Assert.False(p.IsOptional); Assert.False(p.HasDefaultValue); });
        var n = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.NotNull, n.Create(args[0]).ReadState);
        Assert.Equal(NullabilityState.Nullable, n.Create(args[1]).ReadState);
        Assert.Equal(NullabilityState.NotNull, n.Create(args[2]).ReadState);
        Assert.Equal(NullabilityState.NotNull, n.Create(args[3]).ReadState);
        Assert.Equal("Nested XML contracts may reflect over members removed by trimming.", method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal("XML collection construction and nested contracts may require runtime code generation.", method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Fact]
    public void Null_guards_run_in_order_before_context_factory_or_any_stream_access()
    {
        int calls = 0;
        var context = new OptionsContext(factory: () => { calls++; throw new Exception("unexpected factory"); });
        using var stream = new SpyStream();
        Assert.Equal("utf8Xml", Assert.Throws<ArgumentNullException>(() => S.Serialize((Stream)null!, null, (Type)null!, (XmlSerializerContext)null!)).ParamName);
        Assert.Equal("inputType", Assert.Throws<ArgumentNullException>(() => S.Serialize(stream, null, (Type)null!, context)).ParamName);
        Assert.Equal("inputType", Assert.Throws<ArgumentNullException>(() => S.Serialize(stream, null, (Type)null!, (XmlSerializerContext)null!)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => S.Serialize(stream, null, typeof(void), (XmlSerializerContext)null!)).ParamName);
        Assert.Equal(0, calls); Assert.Equal(0, context.Queries); Assert.False(context.OptionsCreated);
        AssertNoAccess(stream);
    }

    [Theory]
    [InlineData("void")] [InlineData("open")] [InlineData("generic parameter")] [InlineData("byref")]
    [InlineData("pointer")] [InlineData("byreflike")] [InlineData("function-pointer")]
    public void Invalid_roots_precede_factory_resolver_and_stream_access(string kind)
    {
        Type type = kind switch
        {
            "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(),
            "function-pointer" => FunctionPointer(), _ => typeof(Span<int>)
        };
        int calls = 0;
        var context = new OptionsContext(factory: () => { calls++; throw new Exception("unexpected factory"); });
        using var stream = new SpyStream();
        Assert.Equal($"'{type}' cannot be used as an XML metadata root.",
            Assert.Throws<NotSupportedException>(() => S.Serialize(stream, null, type, context)).Message);
        Assert.Equal(0, calls); Assert.Equal(0, context.Queries); Assert.False(context.OptionsCreated); AssertNoAccess(stream);
    }

    [Fact]
    public void Generated_context_stream_matches_byte_route_and_round_trips_all_values()
    {
        var value = new Record { Id = 11, Count = 17, Label = "Ω😀<&\r\n", Numbers = [17] };
        XmlSerializerContext context = TestContext.Default;
        using var stream = new SpyStream();
        S.Serialize(stream, (object?)value, typeof(Record), context);
        var expected = S.SerializeToUtf8Bytes(value, typeof(Record), context.Options);
        Assert.Equal(expected, stream.Bytes);
        var text = new UTF8Encoding(false, true).GetString(stream.Bytes);
        Assert.Equal((byte)'<', stream.Bytes[0]); Assert.Contains("Ω😀&lt;&amp;", text); Assert.Contains("&#xD;", text);
        Assert.False(stream.Bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
        using var input = new MemoryStream(stream.Bytes);
        var copy = S.Deserialize<Record>(input, context.Options)!;
        Assert.Equal(11, copy.Id); Assert.Equal(17, copy.Count); Assert.Equal(value.Label, copy.Label); Assert.Equal(new[] { 17 }, copy.Numbers);
        Assert.True(input.CanRead); Assert.False(stream.Closed); Assert.True(stream.Writes > 0);
        Assert.Equal(0, stream.Reads + stream.Seeks);
    }

    [Fact]
    public void False_supplied_options_are_whole_authority_and_default_factory_is_bypassed()
    {
        var options = new XmlSerializerOptions { WriteIndented = false, IgnoreNullValues = false };
        var context = new OptionsContext(options, () => throw new Exception("must not create defaults"));
        using var stream = new SpyStream();
        S.Serialize(stream, new Record { Count = 11, Label = null }, typeof(Record), context);
        var text = Encoding.UTF8.GetString(stream.Bytes);
        Assert.Same(options, context.Options); Assert.Same(context, options.TypeInfoResolver); Assert.True(options.IsReadOnly);
        Assert.False(options.WriteIndented); Assert.False(options.IgnoreNullValues); Assert.Equal(0, context.FactoryCalls);
        Assert.Contains("nil=\"true\"", text); Assert.DoesNotContain(Environment.NewLine, text); Assert.False(stream.Closed);
        var defaults = new OptionsContext(factory: () => new XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true });
        using var indented = new SpyStream();
        S.Serialize(indented, new Record { Count = 11, Label = null }, typeof(Record), defaults);
        var defaultText = Encoding.UTF8.GetString(indented.Bytes);
        Assert.Equal(1, defaults.FactoryCalls); Assert.True(defaults.Options.WriteIndented); Assert.True(defaults.Options.IgnoreNullValues);
        Assert.Contains(Environment.NewLine, defaultText); Assert.DoesNotContain("nil=", defaultText); Assert.NotSame(options, defaults.Options);
    }

    [Fact]
    public void Selected_untyped_metadata_cache_and_user_callback_order_are_preserved()
    {
        int factories = 0, gets = 0, predicates = 0;
        var trace = new List<string>();
        Func<object> factory = () => { factories++; return new Base(); };
        var info = new XmlTypeInfo(typeof(Base), "selected", factory, [
            new XmlPropertyInfo("v", typeof(int), o => { gets++; trace.Add("get"); return ((Base)o).Value; },
                (_, _) => throw new Exception("write must not set"), XmlMemberKind.Element, "", false, 0,
                (_, v) => { predicates++; trace.Add("predicate"); return (int)v! == 17; })
        ], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        var context = new SelectiveContext(t => { Assert.Equal(typeof(Base), t); return info; });
        using var stream = new SpyStream();
        S.Serialize(stream, new Base { Value = 17 }, typeof(Base), context);
        Assert.Equal("<selected><v>17</v></selected>", Encoding.UTF8.GetString(stream.Bytes));
        Assert.Equal(new[] { "before", "get", "predicate", "after" }, trace, StringComparer.Ordinal);
        Assert.Equal(1, gets); Assert.Equal(1, predicates); Assert.Equal(0, factories);
        Assert.Same(info, context.Options.GetTypeInfo(typeof(Base))); Assert.Equal(1, context.Queries);
        Assert.Same(factory, info.CreateObject);
        trace.Clear(); using var repeated = new SpyStream();
        S.Serialize(repeated, new Base { Value = 17 }, typeof(Base), context);
        Assert.Equal(stream.Bytes, repeated.Bytes); Assert.Equal(new[] { "before", "get", "predicate", "after" }, trace, StringComparer.Ordinal);
        Assert.Equal(2, gets); Assert.Equal(2, predicates); Assert.Equal(0, factories); Assert.Equal(1, context.Queries);
        Assert.True(context.Options.IsReadOnly); Assert.False(stream.Closed);
    }

    [Fact]
    public void Declared_type_rejects_wrong_and_derived_values_without_truncation()
    {
        var info = new XmlTypeInfo(typeof(Base), "base", null, []);
        var context = new SelectiveContext(_ => info);
        using var derived = new SpyStream(); using var wrong = new SpyStream();
        Assert.Equal("Polymorphism requires an explicit converter (not implicit type truncation).",
            Assert.Throws<NotSupportedException>(() => S.Serialize(derived, new Derived(), typeof(Base), context)).Message);
        Assert.Throws<ArgumentException>(() => S.Serialize(wrong, "wrong", typeof(Base), context));
        Assert.False(derived.Closed); Assert.False(wrong.Closed);
    }

    [Fact]
    public void Declared_converter_uses_actual_options_and_skips_metadata()
    {
        var converter = new Converter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new SelectiveContext(_ => throw new Exception("must not resolve"), options);
        using var stream = new SpyStream();
        S.Serialize(stream, new Derived { Value = 17 }, typeof(Base), context);
        Assert.Equal("<Base>17</Base>", Encoding.UTF8.GetString(stream.Bytes));
        Assert.Same(options, converter.Options); Assert.Equal(1, converter.Writes); Assert.Equal(0, converter.Reads); Assert.Equal(0, context.Queries);
        using var wrong = new SpyStream(); Assert.Throws<ArgumentException>(() => S.Serialize(wrong, "wrong", typeof(Base), context));
    }

    [Theory]
    [InlineData("scalar")] [InlineData("nullable")] [InlineData("nil")]
    [InlineData("array")] [InlineData("list")] [InlineData("dictionary")]
    public void Basic_declared_shapes_match_existing_byte_route_without_registration(string kind)
    {
        (object? Value, Type Type) profile = kind switch
        {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>))
        };
        var (value, type) = profile;
        var context = new SelectiveContext(_ => throw new Exception("primitive metadata should not be queried"));
        using var stream = new SpyStream();
        S.Serialize(stream, value, type, context);
        Assert.Equal(S.SerializeToUtf8Bytes(value, type, context.Options), stream.Bytes);
        Assert.Equal(0, context.Queries); Assert.False(stream.Closed);
    }

    [Fact]
    public void Borrowed_nonseekable_current_offset_stream_remains_open_and_appendable()
    {
        using var stream = new SpyStream();
        stream.Write("prefix:"u8);
        S.Serialize(stream, 17, typeof(int), TestContext.Default);
        stream.WriteByte((byte)'!');
        Assert.Equal("prefix:<Int32>17</Int32>!", Encoding.UTF8.GetString(stream.Bytes));
        Assert.True(stream.CanWrite); Assert.False(stream.Closed); Assert.Equal(0, stream.Reads + stream.Seeks);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void User_fault_leaves_partial_bytes_and_does_not_close_borrowed_stream(bool useConverter)
    {
        var fault = new ApplicationException("model");
        var info = new XmlTypeInfo(typeof(Base), "r", null, [
            new XmlPropertyInfo("first", typeof(string), _ => new string('x', 10000), null),
            new XmlPropertyInfo("bad", typeof(string), _ => throw fault, null)]);
        var options = new XmlSerializerOptions();
        if (useConverter) options.Converters.Add(new Converter { Fault = fault });
        var context = new SelectiveContext(_ => info, options);
        using var stream = new SpyStream();
        Assert.Same(fault, Assert.Throws<ApplicationException>(() => S.Serialize(stream, new Base(), typeof(Base), context)));
        Assert.NotEmpty(stream.Bytes); Assert.Contains(new string('x', 64), Encoding.UTF8.GetString(stream.Bytes));
        Assert.True(context.Options.IsReadOnly); Assert.False(stream.Closed);
    }

    [Fact]
    public void Final_flush_failure_is_ioexception_after_hooks_and_keeps_stream_open()
    {
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "r", null, [], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        var context = new SelectiveContext(_ => info);
        using var stream = new SpyStream { FailFlush = true };
        var fault = Assert.Throws<IOException>(() => S.Serialize(stream, new Base(), typeof(Base), context));
        Assert.Equal("flush sentinel", fault.Message); Assert.Equal(new[] { "before", "after" }, trace, StringComparer.Ordinal);
        Assert.True(stream.Writes > 0); Assert.True(stream.Flushes > 0); Assert.False(stream.Closed);
    }

    [Fact]
    public void Native_depth_and_invalid_character_failures_keep_destination_open()
    {
        var options = new XmlSerializerOptions { MaxDepth = 1 };
        var context = new OptionsContext(options);
        using var depth = new SpyStream(); using var character = new SpyStream();
        var error = Assert.Throws<XmlProcessingException>(() => S.Serialize(depth, new Record { Id = 11 }, typeof(Record), context));
        Assert.Contains("depth", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(options.IsReadOnly); Assert.False(depth.Closed);
        using var relaxed = new SpyStream();
        S.Serialize(relaxed, new Record { Id = 11 }, typeof(Record), new OptionsContext(new XmlSerializerOptions { MaxDepth = 64 }));
        Assert.NotEmpty(relaxed.Bytes); Assert.False(relaxed.Closed);
        Assert.Throws<ArgumentException>(() => S.Serialize(character, "\ud800", typeof(string), TestContext.Default));
        Assert.False(character.Closed);
    }

    [Fact]
    public void Cached_factory_and_resolver_failures_are_not_repaired_or_requeried()
    {
        var factoryFault = new InvalidOperationException("factory fault");
        var brokenFactory = new OptionsContext(factory: () => throw factoryFault);
        using var factoryStream = new SpyStream();
        for (int i = 0; i < 2; i++)
            Assert.Same(factoryFault, Assert.Throws<InvalidOperationException>(() => S.Serialize(factoryStream, "x", typeof(string), brokenFactory)));
        Assert.Equal(1, brokenFactory.FactoryCalls); Assert.Equal(0, brokenFactory.Queries); Assert.False(factoryStream.Closed);

        int calls = 0; var fault = new InvalidOperationException("selected resolver fault");
        var context = new SelectiveContext(_ => { calls++; throw fault; });
        using var stream = new SpyStream();
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.Serialize(stream, new Base(), typeof(Base), context)));
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => context.Options.GetTypeInfo(typeof(Base))));
        Assert.Equal(1, calls); Assert.Equal(1, context.Queries); Assert.True(context.Options.IsReadOnly); Assert.False(stream.Closed);
    }

    [Fact]
    public void Missing_and_wrong_metadata_remain_actual_context_cache_failures()
    {
        var missing = new SelectiveContext(_ => null); using var missingStream = new SpyStream();
        Assert.Throws<NotSupportedException>(() => S.Serialize(missingStream, new Base(), typeof(Base), missing));
        Assert.Throws<NotSupportedException>(() => missing.Options.GetTypeInfo(typeof(Base)));
        Assert.Equal(1, missing.Queries); Assert.True(missing.Options.IsReadOnly); Assert.False(missingStream.Closed);
        var wrong = new SelectiveContext(_ => new XmlTypeInfo(typeof(string), "wrong", null, []));
        using var wrongStream = new SpyStream();
        Assert.Equal("Resolver returned metadata for a different type.",
            Assert.Throws<InvalidOperationException>(() => S.Serialize(wrongStream, new Base(), typeof(Base), wrong)).Message);
        Assert.False(wrongStream.Closed);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Native_readonly_and_write_failures_do_not_close_the_destination(bool readOnly)
    {
        var context = new OptionsContext();
        if (readOnly)
        {
            using var output = new MemoryStream(new byte[128], writable: false);
            Assert.Throws<NotSupportedException>(() => S.Serialize(output, 17, typeof(int), context));
            Assert.True(output.CanRead);
        }
        else
        {
            using var output = new SpyStream { FailWrite = true };
            Assert.Equal("write sentinel", Assert.Throws<IOException>(() => S.Serialize(output, 17, typeof(int), context)).Message);
            Assert.True(output.Writes > 0); Assert.False(output.Closed);
        }
        Assert.True(context.Options.IsReadOnly);
    }

    private static void AssertNoAccess(SpyStream stream)
    {
        Assert.Equal(0, stream.Accesses + stream.Reads + stream.Seeks + stream.Writes + stream.Flushes + stream.Disposals);
        Assert.False(stream.Closed);
    }

    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("RuntimeTypeContextStreamFunctionPointer",
            [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var image = new MemoryStream(); var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType;
        Assert.True(type.IsFunctionPointer); return type;
    }

    private class Base { public int Value { get; set; } }
    private sealed class Derived : Base;
    private sealed class OptionsContext : XmlSerializerContext
    {
        private readonly Func<XmlSerializerOptions?> _factory;
        internal int FactoryCalls, Queries;
        internal bool OptionsCreated;
        internal OptionsContext(XmlSerializerOptions? options = null, Func<XmlSerializerOptions?>? factory = null) : base(options) => _factory = factory ?? (() => null);
        protected override XmlSerializerOptions? CreateGeneratedOptions() { Interlocked.Increment(ref FactoryCalls); OptionsCreated = true; return _factory(); }
        public override XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Queries); return TestContext.Default.GetTypeInfo(type); }
    }
    private sealed class SelectiveContext(Func<Type, XmlTypeInfo?> resolve, XmlSerializerOptions? options = null) : XmlSerializerContext(options)
    {
        public int Queries;
        public override XmlTypeInfo? GetTypeInfo(Type type) { Queries++; return resolve(type); }
    }
    private sealed class Converter : XmlConverter<Base>
    {
        public int Reads, Writes; public XmlSerializerOptions? Options; public Exception? Fault;
        public override Base Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw new NotSupportedException(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Base value, XmlSerializerOptions options)
        { Writes++; Options = options; writer.WriteString(Fault is null ? XmlConvert.ToString(value.Value) : new string('x', 10000)); if (Fault is not null) throw Fault; }
    }
    private sealed class SpyStream : Stream
    {
        private readonly MemoryStream _buffer = new();
        public int Reads, Writes, Seeks, Accesses, Flushes, Disposals; public bool Closed, FailFlush, FailWrite;
        public byte[] Bytes => _buffer.ToArray();
        public override bool CanRead { get { Accesses++; return false; } }
        public override bool CanWrite { get { Accesses++; return !Closed; } }
        public override bool CanSeek { get { Accesses++; return false; } }
        public override long Length { get { Accesses++; throw new NotSupportedException(); } }
        public override long Position { get { Accesses++; throw new NotSupportedException(); } set { Accesses++; throw new NotSupportedException(); } }
        public override int Read(byte[] buffer, int offset, int count) { Reads++; throw new NotSupportedException(); }
        public override int Read(Span<byte> buffer) { Reads++; throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { Writes++; if (FailWrite) throw new IOException("write sentinel"); _buffer.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Writes++; if (FailWrite) throw new IOException("write sentinel"); _buffer.Write(buffer); }
        public override void Flush() { Flushes++; if (FailFlush) throw new IOException("flush sentinel"); _buffer.Flush(); }
        public override long Seek(long offset, SeekOrigin origin) { Seeks++; throw new NotSupportedException(); }
        public override void SetLength(long value) { Seeks++; throw new NotSupportedException(); }
        protected override void Dispose(bool disposing) { Disposals++; Closed = true; if (disposing) _buffer.Dispose(); base.Dispose(disposing); }
    }
}
