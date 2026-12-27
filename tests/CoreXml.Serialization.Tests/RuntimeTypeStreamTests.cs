using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class RuntimeTypeStreamTests
{
    [Test]
    public void Public_signature_and_warnings_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Serialize), BindingFlags.Public | BindingFlags.Static,
            binder: null, [typeof(Stream), typeof(object), typeof(Type), typeof(XmlSerializerOptions)], modifiers: null)!;
        method.ShouldNotBeNull(); method.IsGenericMethod.ShouldBeFalse(); method.ReturnType.ShouldBe(typeof(void));
        var args = method.GetParameters();
        NUnit.Framework.Assert.That(args.Select(p => p.Name), Is.EqualTo(new[] { "utf8Xml", "value", "inputType", "options" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        args.Take(3).ShouldAllMatch(p => p.IsOptional.ShouldBeFalse()); args[3].IsOptional.ShouldBeTrue(); args[3].DefaultValue.ShouldBeNull();
        var nullable = new NullabilityInfoContext();
        args.Select(p => nullable.Create(p).ReadState).ShouldBe(new[] { NullabilityState.NotNull, NullabilityState.Nullable, NullabilityState.NotNull, NullabilityState.Nullable });
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message.ShouldBe("Nested XML contracts may reflect over members removed by trimming.");
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message.ShouldBe("XML collection construction and nested contracts may require runtime code generation.");
    }
    [TestCase(true,"utf8Xml")] [TestCase(false,"inputType")]
    public void Null_guards_precede_freezing_stream_access_and_collaborators(bool missingStream, string parameter)
    {
        int calls = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception("lookup"); }) };
        using var stream = new Output();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() =>
            S.Serialize(missingStream ? null! : stream, null, (Type)null!, options)).ParamName.ShouldBe(parameter);
        options.IsReadOnly.ShouldBeFalse(); calls.ShouldBe(0);
        (stream.Accesses + stream.Reads + stream.Seeks + stream.Writes + stream.Flushes).ShouldBe(0); stream.Closed.ShouldBeFalse();
    }
    [TestCase("void")] [TestCase("open")] [TestCase("generic parameter")] [TestCase("byref")]
    [TestCase("pointer")] [TestCase("byreflike")] [TestCase("function-pointer")]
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
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(output, null, type, options)).Message.ShouldBe($"'{type}' cannot be used as an XML metadata root.");
        options.IsReadOnly.ShouldBeFalse(); calls.ShouldBe(0);
        (output.Accesses + output.Reads + output.Seeks + output.Writes + output.Flushes).ShouldBe(0); output.Closed.ShouldBeFalse();
    }

    [Test]
    public void Real_generated_options_write_exact_unicode_and_entitized_newlines_to_borrowed_output()
    {
        var value = new Record { Id = 11, Label = "Ω😀<&\r\n", Numbers = [17] };
        var options = TestContext.Default.Options;
        using var output = new Output();
        S.Serialize(output, (object?)value, typeof(Record), options);
        var expected = S.SerializeToUtf8Bytes(value, typeof(Record), options);
        output.Bytes.ShouldBe(expected); output.Bytes[0].ShouldBe((byte)'<');
        var wire = new UTF8Encoding(false, true).GetString(output.Bytes);
        wire.ShouldContain("Ω😀&lt;&amp;&#xD;\n",Shouldly.Case.Sensitive);
        using var input = new MemoryStream(output.Bytes);
        var copy = S.Deserialize<Record>(input, options)!;
        copy.Id.ShouldBe(11); copy.Label.ShouldBe(value.Label); copy.Numbers.ShouldBe([17]);
        input.CanRead.ShouldBeTrue(); output.Closed.ShouldBeFalse(); (output.Writes > 0).ShouldBeTrue();
        (output.Reads + output.Seeks).ShouldBe(0); TestContext.Default.Options.ShouldBeSameAs(options);
    }
    [TestCase("scalar")] [TestCase("nullable")] [TestCase("nil")]
    [TestCase("array")] [TestCase("list")] [TestCase("dictionary")]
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
        output.Bytes.ShouldBe(S.SerializeToUtf8Bytes(value, type, new XmlSerializerOptions()));
        output.Closed.ShouldBeFalse(); (output.Reads + output.Seeks).ShouldBe(0);
    }

    [Test]
    public void Omitted_and_null_options_select_shared_defaults_without_changing_null_rules()
    {
        using var omitted = new Output(); using var explicitNull = new Output();
        S.Serialize(omitted, 17, typeof(int)); S.Serialize(explicitNull, 17, typeof(int), (XmlSerializerOptions?)null);
        Encoding.UTF8.GetString(omitted.Bytes).ShouldBe("<Int32>17</Int32>"); explicitNull.Bytes.ShouldBe(omitted.Bytes);
        using var invalid = new Output();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(invalid, null, typeof(int))).Message.ShouldBe("Null cannot represent 'System.Int32'.");
        invalid.Closed.ShouldBeFalse();
    }

    [Test]
    public void Untyped_metadata_cache_identity_declared_type_and_callback_order_are_preserved()
    {
        int resolutions = 0, factories = 0, gets = 0, predicates = 0;
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "selected", () => { factories++; return new Base(); }, [
            new XmlPropertyInfo("b", typeof(int), o => { gets++; trace.Add("get"); return ((Base)o).Value; },
                (_, _) => throw new Exception("must not set"), XmlMemberKind.Element, "", false, 0,
                (_, v) => { predicates++; trace.Add("predicate"); return (int)v! == 17; })
        ], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { resolutions++; t.ShouldBe(typeof(Base)); return info; }) };
        using var output = new Output();
        S.Serialize(output, new Base { Value = 17 }, typeof(Base), options);
        Encoding.UTF8.GetString(output.Bytes).ShouldBe("<selected><b>17</b></selected>");
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before", "get", "predicate", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        gets.ShouldBe(1); predicates.ShouldBe(1); factories.ShouldBe(0);
        options.GetTypeInfo(typeof(Base)).ShouldBeSameAs(info); resolutions.ShouldBe(1);
        trace.Clear();
        using var derived = new Output(); using var wrong = new Output();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(derived, new Derived(), typeof(Base), options)).Message.ShouldBe("Polymorphism requires an explicit converter (not implicit type truncation).");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(wrong, "wrong", typeof(Base), options));
        trace.ShouldBeEmpty(); resolutions.ShouldBe(1); gets.ShouldBe(1); predicates.ShouldBe(1);
        options.IsReadOnly.ShouldBeTrue(); derived.Closed.ShouldBeFalse(); wrong.Closed.ShouldBeFalse();
    }

    [Test]
    public void Declared_base_converter_accepts_derived_and_receives_actual_options()
    {
        var converter = new BaseConverter();
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("unexpected lookup")) };
        options.Converters.Add(converter);
        using var output = new Output();
        S.Serialize(output, new Derived { Value = 17 }, typeof(Base), options);
        Encoding.UTF8.GetString(output.Bytes).ShouldBe("<Base>17</Base>");
        converter.Writes.ShouldBe(1); converter.Options.ShouldBeSameAs(options);
        using var nil = new Output(); using var wrong = new Output();
        S.Serialize(nil, null, typeof(Base), options);
        Encoding.UTF8.GetString(nil.Bytes).ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(wrong, "wrong", typeof(Base), options));
        converter.Writes.ShouldBe(1); output.Closed.ShouldBeFalse(); nil.Closed.ShouldBeFalse(); wrong.Closed.ShouldBeFalse();
    }

    [Test]
    public void Current_output_offset_is_not_reset_and_caller_can_continue_writing()
    {
        using var output = new MemoryStream();
        output.Write("prefix:"u8); S.Serialize(output, 17, typeof(int)); output.WriteByte((byte)'!');
        Encoding.UTF8.GetString(output.ToArray()).ShouldBe("prefix:<Int32>17</Int32>!");
        output.CanWrite.ShouldBeTrue();
    }
    [TestCase(false)] [TestCase(true)]
    public void Model_and_converter_faults_leave_observable_partial_output_but_do_not_close_destination(bool useConverter)
    {
        var fault = new ApplicationException("model");
        var info = new XmlTypeInfo(typeof(Base), "r", null, [
            new XmlPropertyInfo("first", typeof(string), _ => new string('x', 10000), null),
            new XmlPropertyInfo("bad", typeof(string), _ => throw fault, null)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        if (useConverter) options.Converters.Add(new FailingConverter());
        using var output = new Output();
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Serialize(output, new Base(), typeof(Base), options));
        output.Bytes.ShouldNotBeEmpty(); output.Closed.ShouldBeFalse(); options.IsReadOnly.ShouldBeTrue();
        Encoding.UTF8.GetString(output.Bytes).ShouldContain(new string('x', 64),Shouldly.Case.Sensitive);
    }
    [TestCase(false)] [TestCase(true)]
    public void Native_readonly_and_transport_write_failures_do_not_close_caller_stream(bool readOnly)
    {
        if (readOnly)
        {
            using var output = new MemoryStream(new byte[128], writable: false);
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(output, 17, typeof(int)));
            output.CanRead.ShouldBeTrue();
        }
        else
        {
            using var output = new Output { FailWrite = true };
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize(output, 17, typeof(int)));
            (output.Writes > 0).ShouldBeTrue(); output.Closed.ShouldBeFalse();
        }
    }

    [Test]
    public void Hooks_are_not_delivery_confirmation_when_final_flush_fails()
    {
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "r", null, [], "",
            _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        using var output = new Output { FailFlush = true };
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize(output, new Base(), typeof(Base), options));
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        (output.Writes > 0).ShouldBeTrue(); (output.Flushes > 0).ShouldBeTrue(); output.Closed.ShouldBeFalse();
    }

    [Test]
    public void Native_depth_and_character_errors_keep_the_destination_open_and_options_frozen()
    {
        var options = new XmlSerializerOptions { MaxDepth = 1 };
        using var depth = new Output(); using var character = new Output();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(depth, new Record { Id = 11 }, typeof(Record), options));
        options.IsReadOnly.ShouldBeTrue(); depth.Closed.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(character, "\ud800", typeof(string)));
        character.Closed.ShouldBeFalse();
    }

    [Test]
    public void Actual_writer_indentation_is_used_without_changing_scalar_text_newlines()
    {
        var value = new Record { Id = 11, Label = "Ω😀<&\r\n", Numbers = [17] };
        using var compact = new Output(); using var indented = new Output();
        S.Serialize(compact, value, typeof(Record));
        var options = new XmlSerializerOptions { WriteIndented = true };
        S.Serialize(indented, value, typeof(Record), options);
        indented.Bytes.ShouldNotBe(compact.Bytes);
        var wire = Encoding.UTF8.GetString(indented.Bytes);
        wire.ShouldContain(Environment.NewLine + "  <",Shouldly.Case.Sensitive); wire.ShouldContain("&#xD;\n",Shouldly.Case.Sensitive);
        options.IsReadOnly.ShouldBeTrue(); indented.Closed.ShouldBeFalse();
    }

    [Test]
    public void Resolver_fault_remains_frozen_and_cached_with_existing_lookup()
    {
        int calls = 0; var fault = new InvalidOperationException("selected fault");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw fault; }) };
        using var output = new Output();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(output, new Base(), typeof(Base), options)).ShouldBeSameAs(fault);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.GetTypeInfo(typeof(Base))).ShouldBeSameAs(fault);
        calls.ShouldBe(1); options.IsReadOnly.ShouldBeTrue(); output.Closed.ShouldBeFalse();
    }

    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("RuntimeTypeStreamFunctionPointer",
            [CSharpSyntaxTree.ParseText("public unsafe class FunctionPointerHolder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var image = new MemoryStream(); var emitted = compilation.Emit(image);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("FunctionPointerHolder")!.GetField("Value")!.FieldType;
        type.IsFunctionPointer.ShouldBeTrue(); return type;
    }

    private class Base { public int Value { get; set; } }
    private sealed class Derived : Base;
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class BaseConverter : XmlConverter<Base>
    {
        public int Writes; public XmlSerializerOptions? Options;
        public override Base Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new Exception("must not read");
        public override void Write(global::CoreXml.CoreXmlWriter writer, Base value, XmlSerializerOptions options)
        { Writes++; Options = options; writer.WriteString(XmlConvert.ToString(value.Value)); }
    }
    private sealed class FailingConverter : XmlConverter<Base>
    {
        public override Base Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new Exception("must not read");
        public override void Write(global::CoreXml.CoreXmlWriter writer, Base value, XmlSerializerOptions options)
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
