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

public sealed class RuntimeTypeContextStreamTests
{
    [Test]
    public void Public_signature_and_warning_contract_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Serialize), BindingFlags.Public | BindingFlags.Static,
            null, [typeof(Stream), typeof(object), typeof(Type), typeof(XmlSerializerContext)], null)!;
        method.ShouldNotBeNull(); method.IsGenericMethod.ShouldBeFalse(); method.ReturnType.ShouldBe(typeof(void));
        var args = method.GetParameters();
        NUnit.Framework.Assert.That(args.Select(p => p.Name), Is.EqualTo(new[] { "utf8Xml", "value", "inputType", "context" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        args.ShouldAllMatch(p => { p.IsOptional.ShouldBeFalse(); p.HasDefaultValue.ShouldBeFalse(); });
        var n = new NullabilityInfoContext();
        n.Create(args[0]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(args[1]).ReadState.ShouldBe(NullabilityState.Nullable);
        n.Create(args[2]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(args[3]).ReadState.ShouldBe(NullabilityState.NotNull);
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldBeNull();
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldBeNull();
    }

    [Test]
    public void Null_guards_run_in_order_before_context_factory_or_any_stream_access()
    {
        int calls = 0;
        var context = new OptionsContext(factory: () => { calls++; throw new Exception("unexpected factory"); });
        using var stream = new SpyStream();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize((Stream)null!, null, (Type)null!, (XmlSerializerContext)null!)).ParamName.ShouldBe("utf8Xml");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize(stream, null, (Type)null!, context)).ParamName.ShouldBe("inputType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize(stream, null, (Type)null!, (XmlSerializerContext)null!)).ParamName.ShouldBe("inputType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize(stream, null, typeof(void), (XmlSerializerContext)null!)).ParamName.ShouldBe("context");
        calls.ShouldBe(0); context.Queries.ShouldBe(0); context.OptionsCreated.ShouldBeFalse();
        AssertNoAccess(stream);
    }
    [TestCase("void")] [TestCase("open")] [TestCase("generic parameter")] [TestCase("byref")]
    [TestCase("pointer")] [TestCase("byreflike")] [TestCase("function-pointer")]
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
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(stream, null, type, context)).Message.ShouldBe($"'{type}' cannot be used as an XML metadata root.");
        calls.ShouldBe(0); context.Queries.ShouldBe(0); context.OptionsCreated.ShouldBeFalse(); AssertNoAccess(stream);
    }

    [Test]
    public void Generated_context_stream_matches_byte_route_and_round_trips_all_values()
    {
        var value = new Record { Id = 11, Count = 17, Label = "Ω😀<&\r\n", Numbers = [17] };
        XmlSerializerContext context = TestContext.Default;
        using var stream = new SpyStream();
        S.Serialize(stream, (object?)value, typeof(Record), context);
        var expected = S.SerializeToUtf8Bytes(value, typeof(Record), context.Options);
        stream.Bytes.ShouldBe(expected);
        var text = new UTF8Encoding(false, true).GetString(stream.Bytes);
        stream.Bytes[0].ShouldBe((byte)'<'); text.ShouldContain("Ω😀&lt;&amp;",Shouldly.Case.Sensitive); text.ShouldContain("&#xD;",Shouldly.Case.Sensitive);
        stream.Bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }).ShouldBeFalse();
        using var input = new MemoryStream(stream.Bytes);
        var copy = S.Deserialize<Record>(input, context.Options)!;
        copy.Id.ShouldBe(11); copy.Count.ShouldBe(17); copy.Label.ShouldBe(value.Label); copy.Numbers.ShouldBe(new[] { 17 });
        input.CanRead.ShouldBeTrue(); stream.Closed.ShouldBeFalse(); (stream.Writes > 0).ShouldBeTrue();
        (stream.Reads + stream.Seeks).ShouldBe(0);
    }

    [Test]
    public void False_supplied_options_are_whole_authority_and_default_factory_is_bypassed()
    {
        var options = new XmlSerializerOptions { WriteIndented = false, IgnoreNullValues = false };
        var context = new OptionsContext(options, () => throw new Exception("must not create defaults"));
        using var stream = new SpyStream();
        S.Serialize(stream, new Record { Count = 11, Label = null }, typeof(Record), context);
        var text = Encoding.UTF8.GetString(stream.Bytes);
        context.Options.ShouldBeSameAs(options); options.TypeInfoResolver.ShouldBeSameAs(context); options.IsReadOnly.ShouldBeTrue();
        options.WriteIndented.ShouldBeFalse(); options.IgnoreNullValues.ShouldBeFalse(); context.FactoryCalls.ShouldBe(0);
        text.ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive); text.ShouldNotContain(Environment.NewLine,Shouldly.Case.Sensitive); stream.Closed.ShouldBeFalse();
        var defaults = new OptionsContext(factory: () => new XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true });
        using var indented = new SpyStream();
        S.Serialize(indented, new Record { Count = 11, Label = null }, typeof(Record), defaults);
        var defaultText = Encoding.UTF8.GetString(indented.Bytes);
        defaults.FactoryCalls.ShouldBe(1); defaults.Options.WriteIndented.ShouldBeTrue(); defaults.Options.IgnoreNullValues.ShouldBeTrue();
        defaultText.ShouldContain(Environment.NewLine,Shouldly.Case.Sensitive); defaultText.ShouldNotContain("nil=",Shouldly.Case.Sensitive); defaults.Options.ShouldNotBeSameAs(options);
    }

    [Test]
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
        var context = new SelectiveContext(t => { t.ShouldBe(typeof(Base)); return info; });
        using var stream = new SpyStream();
        S.Serialize(stream, new Base { Value = 17 }, typeof(Base), context);
        Encoding.UTF8.GetString(stream.Bytes).ShouldBe("<selected><v>17</v></selected>");
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before", "get", "predicate", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        gets.ShouldBe(1); predicates.ShouldBe(1); factories.ShouldBe(0);
        context.Options.GetTypeInfo(typeof(Base)).ShouldBeSameAs(info); context.Queries.ShouldBe(1);
        info.CreateObject.ShouldBeSameAs(factory);
        trace.Clear(); using var repeated = new SpyStream();
        S.Serialize(repeated, new Base { Value = 17 }, typeof(Base), context);
        repeated.Bytes.ShouldBe(stream.Bytes); NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before", "get", "predicate", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        gets.ShouldBe(2); predicates.ShouldBe(2); factories.ShouldBe(0); context.Queries.ShouldBe(1);
        context.Options.IsReadOnly.ShouldBeTrue(); stream.Closed.ShouldBeFalse();
    }

    [Test]
    public void Declared_type_rejects_wrong_and_derived_values_without_truncation()
    {
        var info = new XmlTypeInfo(typeof(Base), "base", null, []);
        var context = new SelectiveContext(_ => info);
        using var derived = new SpyStream(); using var wrong = new SpyStream();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(derived, new Derived(), typeof(Base), context)).Message.ShouldBe("Polymorphism requires an explicit converter (not implicit type truncation).");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(wrong, "wrong", typeof(Base), context));
        derived.Closed.ShouldBeFalse(); wrong.Closed.ShouldBeFalse();
    }

    [Test]
    public void Declared_converter_uses_actual_options_and_skips_metadata()
    {
        var converter = new Converter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new SelectiveContext(_ => throw new Exception("must not resolve"), options);
        using var stream = new SpyStream();
        S.Serialize(stream, new Derived { Value = 17 }, typeof(Base), context);
        Encoding.UTF8.GetString(stream.Bytes).ShouldBe("<Base>17</Base>");
        converter.Options.ShouldBeSameAs(options); converter.Writes.ShouldBe(1); converter.Reads.ShouldBe(0); context.Queries.ShouldBe(0);
        using var wrong = new SpyStream(); ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(wrong, "wrong", typeof(Base), context));
    }
    [TestCase("scalar")] [TestCase("nullable")] [TestCase("nil")]
    [TestCase("array")] [TestCase("list")] [TestCase("dictionary")]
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
        stream.Bytes.ShouldBe(S.SerializeToUtf8Bytes(value, type, context.Options));
        context.Queries.ShouldBe(0); stream.Closed.ShouldBeFalse();
    }

    [Test]
    public void Borrowed_nonseekable_current_offset_stream_remains_open_and_appendable()
    {
        using var stream = new SpyStream();
        stream.Write("prefix:"u8);
        S.Serialize(stream, 17, typeof(int), TestContext.Default);
        stream.WriteByte((byte)'!');
        Encoding.UTF8.GetString(stream.Bytes).ShouldBe("prefix:<Int32>17</Int32>!");
        stream.CanWrite.ShouldBeTrue(); stream.Closed.ShouldBeFalse(); (stream.Reads + stream.Seeks).ShouldBe(0);
    }
    [TestCase(false)] [TestCase(true)]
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
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Serialize(stream, new Base(), typeof(Base), context)).ShouldBeSameAs(fault);
        stream.Bytes.ShouldNotBeEmpty(); Encoding.UTF8.GetString(stream.Bytes).ShouldContain(new string('x', 64),Shouldly.Case.Sensitive);
        context.Options.IsReadOnly.ShouldBeTrue(); stream.Closed.ShouldBeFalse();
    }

    [Test]
    public void Final_flush_failure_is_ioexception_after_hooks_and_keeps_stream_open()
    {
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "r", null, [], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        var context = new SelectiveContext(_ => info);
        using var stream = new SpyStream { FailFlush = true };
        var fault = ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize(stream, new Base(), typeof(Base), context));
        fault.Message.ShouldBe("flush sentinel"); NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        (stream.Writes > 0).ShouldBeTrue(); (stream.Flushes > 0).ShouldBeTrue(); stream.Closed.ShouldBeFalse();
    }

    [Test]
    public void Native_depth_and_invalid_character_failures_keep_destination_open()
    {
        var options = new XmlSerializerOptions { MaxDepth = 1 };
        var context = new OptionsContext(options);
        using var depth = new SpyStream(); using var character = new SpyStream();
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(depth, new Record { Id = 11 }, typeof(Record), context));
        error.Message.ShouldContain("depth",Shouldly.Case.Insensitive);
        options.IsReadOnly.ShouldBeTrue(); depth.Closed.ShouldBeFalse();
        using var relaxed = new SpyStream();
        S.Serialize(relaxed, new Record { Id = 11 }, typeof(Record), new OptionsContext(new XmlSerializerOptions { MaxDepth = 64 }));
        relaxed.Bytes.ShouldNotBeEmpty(); relaxed.Closed.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(character, "\ud800", typeof(string), TestContext.Default));
        character.Closed.ShouldBeFalse();
    }

    [Test]
    public void Cached_factory_and_resolver_failures_are_not_repaired_or_requeried()
    {
        var factoryFault = new InvalidOperationException("factory fault");
        var brokenFactory = new OptionsContext(factory: () => throw factoryFault);
        using var factoryStream = new SpyStream();
        for (int i = 0; i < 2; i++)
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(factoryStream, "x", typeof(string), brokenFactory)).ShouldBeSameAs(factoryFault);
        brokenFactory.FactoryCalls.ShouldBe(1); brokenFactory.Queries.ShouldBe(0); factoryStream.Closed.ShouldBeFalse();

        int calls = 0; var fault = new InvalidOperationException("selected resolver fault");
        var context = new SelectiveContext(_ => { calls++; throw fault; });
        using var stream = new SpyStream();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(stream, new Base(), typeof(Base), context)).ShouldBeSameAs(fault);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => context.Options.GetTypeInfo(typeof(Base))).ShouldBeSameAs(fault);
        calls.ShouldBe(1); context.Queries.ShouldBe(1); context.Options.IsReadOnly.ShouldBeTrue(); stream.Closed.ShouldBeFalse();
    }

    [Test]
    public void Missing_and_wrong_metadata_remain_actual_context_cache_failures()
    {
        var missing = new SelectiveContext(_ => null); using var missingStream = new SpyStream();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(missingStream, new Base(), typeof(Base), missing));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => missing.Options.GetTypeInfo(typeof(Base)));
        missing.Queries.ShouldBe(1); missing.Options.IsReadOnly.ShouldBeTrue(); missingStream.Closed.ShouldBeFalse();
        var wrong = new SelectiveContext(_ => new XmlTypeInfo(typeof(string), "wrong", null, []));
        using var wrongStream = new SpyStream();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(wrongStream, new Base(), typeof(Base), wrong)).Message.ShouldBe("Resolver returned metadata for a different type.");
        wrongStream.Closed.ShouldBeFalse();
    }
    [TestCase(false)] [TestCase(true)]
    public void Native_readonly_and_write_failures_do_not_close_the_destination(bool readOnly)
    {
        var context = new OptionsContext();
        if (readOnly)
        {
            using var output = new MemoryStream(new byte[128], writable: false);
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(output, 17, typeof(int), context));
            output.CanRead.ShouldBeTrue();
        }
        else
        {
            using var output = new SpyStream { FailWrite = true };
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize(output, 17, typeof(int), context)).Message.ShouldBe("write sentinel");
            (output.Writes > 0).ShouldBeTrue(); output.Closed.ShouldBeFalse();
        }
        context.Options.IsReadOnly.ShouldBeTrue();
    }

    private static void AssertNoAccess(SpyStream stream)
    {
        (stream.Accesses + stream.Reads + stream.Seeks + stream.Writes + stream.Flushes + stream.Disposals).ShouldBe(0);
        stream.Closed.ShouldBeFalse();
    }

    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("RuntimeTypeContextStreamFunctionPointer",
            [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var image = new MemoryStream(); var emitted = compilation.Emit(image);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType;
        type.IsFunctionPointer.ShouldBeTrue(); return type;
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
        public override void Write(global::CoreXml.CoreXmlWriter writer, Base value, XmlSerializerOptions options)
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
