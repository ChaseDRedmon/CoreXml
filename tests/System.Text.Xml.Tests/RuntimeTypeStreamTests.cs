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

public sealed class RuntimeTypeStreamTests
{
    [Fact]
    public void Public_signature_and_warnings_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Serialize), BindingFlags.Public | BindingFlags.Static,
            binder: null, [typeof(Stream), typeof(object), typeof(Type), typeof(XmlSerializerOptions)], modifiers: null)!;
        Assert.NotNull(method); Assert.False(method.IsGenericMethod); Assert.Equal(typeof(void), method.ReturnType);
        var args = method.GetParameters();
        Assert.Equal(new[] { "utf8Xml", "value", "inputType", "options" }, args.Select(p => p.Name), StringComparer.Ordinal);
        Assert.All(args.Take(3), p => Assert.False(p.IsOptional)); Assert.True(args[3].IsOptional); Assert.Null(args[3].DefaultValue);
        var nullable = new NullabilityInfoContext();
        Assert.Equal(new[] { NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.NotNull, NullabilityState.Nullable },
            args.Select(p => nullable.Create(p).ReadState));
        Assert.Equal("Nested XML contracts may reflect over members removed by trimming.", method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal("XML collection construction and nested contracts may require runtime code generation.", method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Theory]
    [InlineData(true, "utf8Xml")] [InlineData(false, "inputType")]
    public void Null_guards_precede_freezing_stream_access_and_collaborators(bool missingStream, string parameter)
    {
        int calls = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception("lookup"); }) };
        using var stream = new Output();
        Assert.Equal(parameter, Assert.Throws<ArgumentNullException>(() =>
            S.Serialize(missingStream ? null! : stream, null, (Type)null!, options)).ParamName);
        Assert.False(options.IsReadOnly); Assert.Equal(0, calls);
        Assert.Equal(0, stream.Accesses + stream.Reads + stream.Seeks + stream.Writes + stream.Flushes); Assert.False(stream.Closed);
    }

    [Theory]
    [InlineData("void")] [InlineData("open")] [InlineData("generic parameter")] [InlineData("byref")]
    [InlineData("pointer")] [InlineData("byreflike")] [InlineData("function-pointer")]
    public void Every_invalid_root_precedes_preparation_and_stream_access(string kind)
    {
        Type type = kind switch {
            "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(),
            "function-pointer" => FunctionPointer(), _ => typeof(Span<int>)
        };
        int calls = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception("lookup"); }) };
        using var output = new Output();
        Assert.Equal($"'{type}' cannot be used as an XML metadata root.",
            Assert.Throws<NotSupportedException>(() => S.Serialize(output, null, type, options)).Message);
        Assert.False(options.IsReadOnly); Assert.Equal(0, calls);
        Assert.Equal(0, output.Accesses + output.Reads + output.Seeks + output.Writes + output.Flushes); Assert.False(output.Closed);
    }

    [Fact]
    public void Real_generated_options_write_exact_unicode_and_entitized_newlines_to_borrowed_output()
    {
        var value = new Record { Id = 11, Label = "Ω😀<&\r\n", Numbers = [17] };
        var options = TestContext.Default.Options;
        using var output = new Output();
        S.Serialize(output, (object?)value, typeof(Record), options);
        var expected = S.SerializeToUtf8Bytes(value, typeof(Record), options);
        Assert.Equal(expected, output.Bytes); Assert.Equal((byte)'<', output.Bytes[0]);
        var wire = new UTF8Encoding(false, true).GetString(output.Bytes);
        Assert.Contains("Ω😀&lt;&amp;&#xD;\n", wire);
        using var input = new MemoryStream(output.Bytes);
        var copy = S.Deserialize<Record>(input, options)!;
        Assert.Equal(11, copy.Id); Assert.Equal(value.Label, copy.Label); Assert.Equal([17], copy.Numbers);
        Assert.True(input.CanRead); Assert.False(output.Closed); Assert.True(output.Writes > 0);
        Assert.Equal(0, output.Reads + output.Seeks); Assert.Same(options, TestContext.Default.Options);
    }

    [Theory]
    [InlineData("scalar")] [InlineData("nullable")] [InlineData("nil")]
    [InlineData("array")] [InlineData("list")] [InlineData("dictionary")]
    public void Declared_scalar_and_container_shapes_equal_the_existing_byte_route(string kind)
    {
        (object? value, Type type) profile = kind switch {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>))
        };
        var (value, type) = profile;
        using var output = new Output();
        S.Serialize(output, value, type, new XmlSerializerOptions());
        Assert.Equal(S.SerializeToUtf8Bytes(value, type, new XmlSerializerOptions()), output.Bytes);
        Assert.False(output.Closed); Assert.Equal(0, output.Reads + output.Seeks);
    }

    [Fact]
    public void Omitted_and_null_options_select_shared_defaults_without_changing_null_rules()
    {
        using var omitted = new Output(); using var explicitNull = new Output();
        S.Serialize(omitted, 17, typeof(int)); S.Serialize(explicitNull, 17, typeof(int), (XmlSerializerOptions?)null);
        Assert.Equal("<Int32>17</Int32>", Encoding.UTF8.GetString(omitted.Bytes)); Assert.Equal(omitted.Bytes, explicitNull.Bytes);
        using var invalid = new Output();
        Assert.Equal("Null cannot represent 'System.Int32'.",
            Assert.Throws<InvalidOperationException>(() => S.Serialize(invalid, null, typeof(int))).Message);
        Assert.False(invalid.Closed);
    }

    [Fact]
    public void Untyped_metadata_cache_identity_declared_type_and_callback_order_are_preserved()
    {
        int resolutions = 0, factories = 0, gets = 0, predicates = 0;
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "selected", () => { factories++; return new Base(); }, [
            new XmlPropertyInfo("b", typeof(int), o => { gets++; trace.Add("get"); return ((Base)o).Value; },
                (_, _) => throw new Exception("must not set"), XmlMemberKind.Element, "", false, 0,
                (_, v) => { predicates++; trace.Add("predicate"); return (int)v! == 17; })
        ], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { resolutions++; Assert.Equal(typeof(Base), t); return info; }) };
        using var output = new Output();
        S.Serialize(output, new Base { Value = 17 }, typeof(Base), options);
        Assert.Equal("<selected><b>17</b></selected>", Encoding.UTF8.GetString(output.Bytes));
        Assert.Equal(new[] { "before", "get", "predicate", "after" }, trace, StringComparer.Ordinal);
        Assert.Equal(1, gets); Assert.Equal(1, predicates); Assert.Equal(0, factories);
        Assert.Same(info, options.GetTypeInfo(typeof(Base))); Assert.Equal(1, resolutions);
        trace.Clear();
        using var derived = new Output(); using var wrong = new Output();
        Assert.Equal("Polymorphism requires an explicit converter (not implicit type truncation).",
            Assert.Throws<NotSupportedException>(() => S.Serialize(derived, new Derived(), typeof(Base), options)).Message);
        Assert.Throws<ArgumentException>(() => S.Serialize(wrong, "wrong", typeof(Base), options));
        Assert.Empty(trace); Assert.Equal(1, resolutions); Assert.Equal(1, gets); Assert.Equal(1, predicates);
        Assert.True(options.IsReadOnly); Assert.False(derived.Closed); Assert.False(wrong.Closed);
    }

    [Fact]
    public void Declared_base_converter_accepts_derived_and_receives_actual_options()
    {
        var converter = new BaseConverter();
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("unexpected lookup")) };
        options.Converters.Add(converter);
        using var output = new Output();
        S.Serialize(output, new Derived { Value = 17 }, typeof(Base), options);
        Assert.Equal("<Base>17</Base>", Encoding.UTF8.GetString(output.Bytes));
        Assert.Equal(1, converter.Writes); Assert.Same(options, converter.Options);
        using var nil = new Output(); using var wrong = new Output();
        S.Serialize(nil, null, typeof(Base), options);
        Assert.Contains("xsi:nil=\"true\"", Encoding.UTF8.GetString(nil.Bytes));
        Assert.Throws<ArgumentException>(() => S.Serialize(wrong, "wrong", typeof(Base), options));
        Assert.Equal(1, converter.Writes); Assert.False(output.Closed); Assert.False(nil.Closed); Assert.False(wrong.Closed);
    }

    [Fact]
    public void Current_output_offset_is_not_reset_and_caller_can_continue_writing()
    {
        using var output = new MemoryStream();
        output.Write("prefix:"u8); S.Serialize(output, 17, typeof(int)); output.WriteByte((byte)'!');
        Assert.Equal("prefix:<Int32>17</Int32>!", Encoding.UTF8.GetString(output.ToArray()));
        Assert.True(output.CanWrite);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Model_and_converter_faults_leave_observable_partial_output_but_do_not_close_destination(bool useConverter)
    {
        var fault = new ApplicationException("model");
        var info = new XmlTypeInfo(typeof(Base), "r", null, [
            new XmlPropertyInfo("first", typeof(string), _ => new string('x', 10000), null),
            new XmlPropertyInfo("bad", typeof(string), _ => throw fault, null)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        if (useConverter) options.Converters.Add(new FailingConverter());
        using var output = new Output();
        Assert.Throws<ApplicationException>(() => S.Serialize(output, new Base(), typeof(Base), options));
        Assert.NotEmpty(output.Bytes); Assert.False(output.Closed); Assert.True(options.IsReadOnly);
        Assert.Contains(new string('x', 64), Encoding.UTF8.GetString(output.Bytes));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Native_readonly_and_transport_write_failures_do_not_close_caller_stream(bool readOnly)
    {
        if (readOnly)
        {
            using var output = new MemoryStream(new byte[128], writable: false);
            Assert.Throws<NotSupportedException>(() => S.Serialize(output, 17, typeof(int)));
            Assert.True(output.CanRead);
        }
        else
        {
            using var output = new Output { FailWrite = true };
            Assert.Throws<IOException>(() => S.Serialize(output, 17, typeof(int)));
            Assert.True(output.Writes > 0); Assert.False(output.Closed);
        }
    }

    [Fact]
    public void Hooks_are_not_delivery_confirmation_when_final_flush_fails()
    {
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "r", null, [], "",
            _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        using var output = new Output { FailFlush = true };
        Assert.Throws<IOException>(() => S.Serialize(output, new Base(), typeof(Base), options));
        Assert.Equal(new[] { "before", "after" }, trace, StringComparer.Ordinal);
        Assert.True(output.Writes > 0); Assert.True(output.Flushes > 0); Assert.False(output.Closed);
    }

    [Fact]
    public void Native_depth_and_character_errors_keep_the_destination_open_and_options_frozen()
    {
        var options = new XmlSerializerOptions { MaxDepth = 1 };
        using var depth = new Output(); using var character = new Output();
        Assert.Throws<XmlProcessingException>(() => S.Serialize(depth, new Record { Id = 11 }, typeof(Record), options));
        Assert.True(options.IsReadOnly); Assert.False(depth.Closed);
        Assert.Throws<ArgumentException>(() => S.Serialize(character, "\ud800", typeof(string)));
        Assert.False(character.Closed);
    }

    [Fact]
    public void Actual_writer_indentation_is_used_without_changing_scalar_text_newlines()
    {
        var value = new Record { Id = 11, Label = "Ω😀<&\r\n", Numbers = [17] };
        using var compact = new Output(); using var indented = new Output();
        S.Serialize(compact, value, typeof(Record));
        var options = new XmlSerializerOptions { WriteIndented = true };
        S.Serialize(indented, value, typeof(Record), options);
        Assert.NotEqual(compact.Bytes, indented.Bytes);
        var wire = Encoding.UTF8.GetString(indented.Bytes);
        Assert.Contains(Environment.NewLine + "  <", wire); Assert.Contains("&#xD;\n", wire);
        Assert.True(options.IsReadOnly); Assert.False(indented.Closed);
    }

    [Fact]
    public void Resolver_fault_remains_frozen_and_cached_with_existing_lookup()
    {
        int calls = 0; var fault = new InvalidOperationException("selected fault");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw fault; }) };
        using var output = new Output();
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.Serialize(output, new Base(), typeof(Base), options)));
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => options.GetTypeInfo(typeof(Base))));
        Assert.Equal(1, calls); Assert.True(options.IsReadOnly); Assert.False(output.Closed);
    }

    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("RuntimeTypeStreamFunctionPointer",
            [CSharpSyntaxTree.ParseText("public unsafe class FunctionPointerHolder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var image = new MemoryStream(); var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("FunctionPointerHolder")!.GetField("Value")!.FieldType;
        Assert.True(type.IsFunctionPointer); return type;
    }

    private class Base { public int Value { get; set; } }
    private sealed class Derived : Base;
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class BaseConverter : XmlConverter<Base>
    {
        public int Writes; public XmlSerializerOptions? Options;
        public override Base Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new Exception("must not read");
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Base value, XmlSerializerOptions options)
        { Writes++; Options = options; writer.WriteString(XmlConvert.ToString(value.Value)); }
    }
    private sealed class FailingConverter : XmlConverter<Base>
    {
        public override Base Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new Exception("must not read");
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Base value, XmlSerializerOptions options)
        { writer.WriteString(new string('x', 10000)); throw new ApplicationException("converter"); }
    }
    private sealed class Output : Stream
    {
        private readonly MemoryStream _buffer = new();
        public int Reads, Writes, Seeks, Accesses, Flushes; public bool Closed, FailWrite, FailFlush;
        public byte[] Bytes => _buffer.ToArray();
        public override bool CanRead { get { Accesses++; return false; } }
        public override bool CanWrite { get { Accesses++; return !Closed; } }
        public override bool CanSeek { get { Accesses++; return false; } }
        public override long Length { get { Accesses++; throw new NotSupportedException(); } }
        public override long Position { get { Accesses++; throw new NotSupportedException(); } set { Accesses++; throw new NotSupportedException(); } }
        public override int Read(byte[] buffer, int offset, int count) { Reads++; throw new NotSupportedException(); }
        public override int Read(Span<byte> buffer) { Reads++; throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { Writes++; if (FailWrite) throw new IOException("write"); _buffer.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Writes++; if (FailWrite) throw new IOException("write"); _buffer.Write(buffer); }
        public override void Flush() { Flushes++; if (FailFlush) throw new IOException("flush"); _buffer.Flush(); }
        public override long Seek(long offset, SeekOrigin origin) { Seeks++; throw new NotSupportedException(); }
        public override void SetLength(long value) { Seeks++; throw new NotSupportedException(); }
        protected override void Dispose(bool disposing) { Closed = true; if (disposing) _buffer.Dispose(); base.Dispose(disposing); }
    }
}
