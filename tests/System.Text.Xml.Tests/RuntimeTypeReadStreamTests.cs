using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XmlTools.Shared.HistoricalNativeReader;
using Xunit;
using static SystemTextXml.Tests.OwnedReaderFailureAssertions;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class RuntimeTypeReadStreamTests
{
    [Fact]
    public void Public_signature_and_warnings_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static,
            binder: null, [typeof(Stream), typeof(Type), typeof(XmlSerializerOptions)], modifiers: null)!;
        Assert.NotNull(method); Assert.False(method.IsGenericMethod); Assert.Equal(typeof(object), method.ReturnType);
        var args = method.GetParameters(); Assert.Equal(new[] { "xml", "returnType", "options" }, args.Select(p => p.Name), StringComparer.Ordinal);
        Assert.False(args[0].IsOptional); Assert.False(args[1].IsOptional); Assert.True(args[2].IsOptional); Assert.Null(args[2].DefaultValue);
        var nullable = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.NotNull, nullable.Create(args[0]).ReadState);
        Assert.Equal(NullabilityState.NotNull, nullable.Create(args[1]).ReadState);
        Assert.Equal(NullabilityState.Nullable, nullable.Create(args[2]).ReadState);
        Assert.Equal(NullabilityState.Nullable, nullable.Create(method.ReturnParameter).ReadState);
        Assert.Equal("Nested XML contracts may reflect over members removed by trimming.", method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal("XML collection construction and nested contracts may require runtime code generation.", method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Theory]
    [InlineData(true, "xml")]
    [InlineData(false, "returnType")]
    public void Null_arguments_precede_prepare_and_stream_access(bool nullStream, string parameter)
    {
        int calls = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception("unexpected resolver"); }) };
        using var input = new Input("<Int32>17</Int32>"u8.ToArray());
        var error = Assert.Throws<ArgumentNullException>(() => S.Deserialize(nullStream ? null! : input, nullStream ? typeof(int) : (Type)null!, options));
        Assert.Equal(parameter, error.ParamName); Assert.False(options.IsReadOnly); Assert.Equal(0, calls);
        Assert.Equal(0, input.Reads + input.Accesses); Assert.False(input.Closed);
    }

    [Fact]
    public void Null_options_select_shared_defaults()
    {
        using var first = new Input("<Int32>17</Int32>"u8.ToArray());
        using var second = new Input("<Int32>17</Int32>"u8.ToArray());
        Assert.Equal(17, S.Deserialize(first, typeof(int)));
        Assert.Equal(17, S.Deserialize(second, typeof(int), (XmlSerializerOptions?)null));
        Assert.True(first.CanRead); Assert.True(second.CanRead);
    }

    [Theory]
    [InlineData("void")] [InlineData("open")] [InlineData("generic parameter")] [InlineData("byref")]
    [InlineData("pointer")] [InlineData("byreflike")] [InlineData("function-pointer")]
    public void Every_invalid_root_fails_before_prepare_or_read(string kind)
    {
        Type type = kind switch {
            "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(),
            "function-pointer" => FunctionPointer(), _ => typeof(Span<int>)
        };
        int calls = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception("unexpected resolver"); }) };
        using var input = new Input("<x/>"u8.ToArray());
        Assert.Equal($"'{type}' cannot be used as an XML metadata root.",
            Assert.Throws<NotSupportedException>(() => S.Deserialize(input, type, options)).Message);
        Assert.False(options.IsReadOnly); Assert.Equal(0, calls); Assert.Equal(0, input.Accesses + input.Reads); Assert.False(input.Closed);
    }

    [Fact]
    public void Generated_record_roundtrips_through_readonly_nonseekable_short_reads_and_keeps_stream_open()
    {
        var value = new Record { Id = 11, Label = "Ω😀<&\r\n", Count = 17, Numbers = [17] };
        byte[] bytes = S.SerializeToUtf8Bytes(value, TestContext.Default.Options);
        using var input = new Input(bytes, maxRead: 1);
        var result = Assert.IsType<Record>(S.Deserialize(input, typeof(Record), TestContext.Default.Options));
        Assert.Equal(11, result.Id); Assert.Equal(value.Label, result.Label); Assert.Equal(17, result.Count);
        Assert.Equal([17], result.Numbers); Assert.True(input.CanRead); Assert.False(input.Closed);
        Assert.True(input.ZeroReads > 0); Assert.Equal(0, input.Writes + input.Seeks);
    }

    [Fact]
    public void Reads_from_current_position_without_seeking_or_closing_input()
    {
        byte[] document = "<Int32>17</Int32>"u8.ToArray();
        using var input = new MemoryStream("prefix:"u8.ToArray().Concat(document).ToArray()); input.Position = 7;
        Assert.Equal(17, S.Deserialize(input, typeof(int)));
        Assert.True(input.CanRead); Assert.Equal(7 + document.Length, input.Position);
    }

    [Theory]
    [InlineData("utf8", false)] [InlineData("utf8bom", true)] [InlineData("utf16le", true)]
    [InlineData("utf16be", true)] [InlineData("latin1", false)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Native_xml_encoding_detection_is_preserved(string profile, bool hasBom)
    {
        string value = profile is "utf16le" or "utf16be" ? "Ω😀" : "é";
        Encoding encoding = profile switch { "utf16le" => Encoding.Unicode, "utf16be" => Encoding.BigEndianUnicode, "latin1" => Encoding.Latin1, _ => new UTF8Encoding(false) };
        string declaration = string.Equals(profile, "latin1", StringComparison.Ordinal) ? "<?xml version='1.0' encoding='iso-8859-1'?>" : "";
        if (string.Equals(profile, "utf8bom", StringComparison.Ordinal)) encoding = new UTF8Encoding(true);
        byte[] bytes = (hasBom ? encoding.GetPreamble() : []).Concat(encoding.GetBytes(declaration + $"<String>{value}</String>")).ToArray();
        using var input = new Input(bytes, maxRead: 1);
        // Retain the Latin1 row/value through the genuine historical reader, not a shipping fallback.
        if (string.Equals(profile, "latin1", StringComparison.Ordinal))
        {
            using var historicalInput = new Input(bytes, maxRead: 1);
            using (var historical = HistoricalNativeReaderFactory.CreateReader(historicalInput, new XmlSerializerOptions()))
            {
                Assert.Equal(CoreXmlNodeType.Element, historical.MoveToContent());
                Assert.Equal("String", historical.LocalName); Assert.Empty(historical.NamespaceURI);
                Assert.Equal(value, historical.ReadElementContentAsString());
                Assert.Equal(CoreXmlNodeType.None, historical.MoveToContent());
                Assert.True(historical.EOF);
            }
            Assert.True(historicalInput.CanRead); Assert.False(historicalInput.Closed);
            AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(string), new XmlSerializerOptions())), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        }
        else Assert.Equal(value, S.Deserialize(input, typeof(string), new XmlSerializerOptions()));
        Assert.True(input.CanRead); Assert.False(input.Closed);
    }

    [Theory]
    [InlineData("<wrong/>")]
    [InlineData("<Int32>17</Int32><Int32>18</Int32>")]
    [InlineData("<Int32>17</Int32><")]
    [InlineData("<Int32>")]
    [InlineData("<Int32>17</Int32>\u0001")]
    public void Full_document_errors_are_not_accepted_as_successful_prefixes(string xml)
    {
        using var input = new Input(Encoding.UTF8.GetBytes(xml), maxRead: 1);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(int)));
        Assert.True(input.CanRead); Assert.False(input.Closed);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Invalid_utf8_or_utf16_surrogate_fails_without_retry_and_keeps_stream_open(bool utf16)
    {
        byte[] bytes = utf16
            ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<String>"))
                .Concat(new byte[] { 0x00, 0xd8 }).Concat(Encoding.Unicode.GetBytes("</String>")).ToArray()
            : [60, 83, 116, 114, 105, 110, 103, 62, 0xc0, 0xaf, 60, 47, 83, 116, 114, 105, 110, 103, 62];
        using var input = new Input(bytes, maxRead: 1);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(string)));
        Assert.True(input.CanRead); Assert.False(input.Closed);
    }

    [Fact]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Default_DTD_policy_denies_internal_entities_and_external_DTDs_are_rejected()
    {
        byte[] internalDtd = "<!DOCTYPE String [<!ENTITY e 'no'>]><String>&e;</String>"u8.ToArray();
        using var denied = new Input(internalDtd);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(denied, typeof(string)));
        Assert.True(denied.CanRead);
        byte[] external = "<!DOCTYPE String SYSTEM 'urn:not-a-file'><String>ok</String>"u8.ToArray();
        using var blocked = new Input(external);
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(blocked, typeof(string), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        Assert.True(blocked.CanRead); Assert.False(blocked.Closed);
        using var admitted = new Input(internalDtd);
        Assert.Equal("no", S.Deserialize(admitted, typeof(string), new XmlSerializerOptions { AllowDtd = true }));
        Assert.False(admitted.Closed);
        using var entity = new Input("<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>"u8.ToArray());
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(entity, typeof(string), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        Assert.False(entity.Closed);
    }

    [Theory]
    [InlineData("<String>123456789</String>", "document", false)]
    [InlineData("<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>", "entity", false)]
    [InlineData("<String>123456789</String>", "document", true)]
    [InlineData("<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>", "entity", true)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Existing_character_quotas_are_enforced(string xml, string quota, bool utf16)
    {
        var options = string.Equals(quota, "document"
, StringComparison.Ordinal) ? new XmlSerializerOptions { MaxCharactersInDocument = 8, AllowDtd = true }
            : new XmlSerializerOptions { MaxCharactersFromEntities = 2, AllowDtd = true };
        byte[] bytes = utf16
            ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray()
            : Encoding.UTF8.GetBytes(xml);
        using var input = new Input(bytes);
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(string), options)), string.Equals(quota, "document", StringComparison.Ordinal) ? ParserErrorCode.DocumentLimit : ParserErrorCode.EntityLimit, string.Equals(quota, "document", StringComparison.Ordinal) ? "XML document character limit exceeded." : "XML expanded entity character limit exceeded.");
        Assert.True(input.CanRead); Assert.False(input.Closed);
        var permitted = new XmlSerializerOptions { AllowDtd = true };
        if (utf16)
        {
            // This finite UTF-16 profile checks character rather than physical byte charging, not UTF-8 bootstrap boundaries.
            if (string.Equals(quota, "document", StringComparison.Ordinal)) permitted.MaxCharactersInDocument = xml.Length;
            else permitted.MaxCharactersFromEntities = 9;
            Assert.True(bytes.Length > (string.Equals(quota, "document", StringComparison.Ordinal) ? xml.Length : 9));
        }
        using var relaxed = new Input(bytes);
        Assert.Equal("123456789", S.Deserialize(relaxed, typeof(string), permitted));
        Assert.False(relaxed.Closed);
    }

    [Fact]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Depth_limit_is_enforced_by_the_existing_reader_wrapper()
    {
        byte[] bytes = S.SerializeToUtf8Bytes(new Record { Children = [new Child { Name = "x" }] }, TestContext.Default.Options);
        using var input = new Input(bytes);
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize(input, typeof(Record), new XmlSerializerOptions { MaxDepth = 2 })), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        Assert.True(input.CanRead); Assert.False(input.Closed);
        using var relaxed = new Input(bytes);
        Assert.Equal("x", Assert.Single(Assert.IsType<Record>(S.Deserialize(relaxed, typeof(Record), new XmlSerializerOptions { MaxDepth = 64 })).Children).Name);
        Assert.False(relaxed.Closed);
    }

    [Fact]
    public void Untyped_resolver_cache_identity_and_callbacks_follow_selected_declared_contract()
    {
        int resolutions = 0, factories = 0, sets = 0; var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "selected", () => { factories++; trace.Add("factory"); return new Base(); }, [
            new XmlPropertyInfo("value", typeof(int), _ => throw new Exception("read must not get"),
                (o, v) => { sets++; trace.Add("set"); ((Base)o).Value = (int)v!; })
        ], "", null, null, o => trace.Add("before:" + ((Base)o).Value), o => trace.Add("after:" + ((Base)o).Value));
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { resolutions++; Assert.Equal(typeof(Base), t); return info; }) };
        using var input = new Input("<selected><value>17</value></selected>"u8.ToArray());
        var result = Assert.IsType<Base>(S.Deserialize(input, typeof(Base), options));
        Assert.Equal(17, result.Value); Assert.Equal(1, factories); Assert.Equal(1, sets);
        Assert.Equal(new[] { "factory", "before:0", "set", "after:17" }, trace, StringComparer.Ordinal); Assert.Same(info, options.GetTypeInfo(typeof(Base)));
        Assert.Equal(1, resolutions); Assert.True(options.IsReadOnly); Assert.True(input.CanRead);
    }

    [Fact]
    public void Declared_type_converter_is_used_without_resolver_and_gets_actual_options()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("resolver must not run")) };
        options.Converters.Add(converter);
        using var input = new Input("<Int32>17</Int32>"u8.ToArray());
        Assert.Equal(17, S.Deserialize(input, typeof(int), options));
        Assert.Same(options, converter.Options); Assert.Equal(1, converter.Reads); Assert.True(input.CanRead);
    }

    [Fact]
    public void Faulted_type_resolver_is_cached_and_does_not_become_an_invalid_cast()
    {
        int calls = 0; var fault = new InvalidOperationException("selected resolver fault");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw fault; }) };
        using var input = new Input("<record/>"u8.ToArray());
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.Deserialize(input, typeof(Record), options)));
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => options.GetTypeInfo(typeof(Record))));
        Assert.Equal(1, calls); Assert.True(options.IsReadOnly); Assert.True(input.CanRead);
    }

    [Fact]
    // Owned transport faults escape as IOException; retain the historical method label.
    public void Native_transport_fault_may_be_wrapped_but_does_not_close_stream()
    {
        using var input = new Input("<Int32>17</Int32>"u8.ToArray(), maxRead: 1, failAfterReads: true);
        var error = Assert.Throws<IOException>(() => S.Deserialize(input, typeof(int), new XmlSerializerOptions()));
        Assert.Equal("transport read", error.Message);
        Assert.True(input.TransportFaultRaised); Assert.True(input.Reads > 1); Assert.False(input.Closed);
    }

    [Theory]
    [InlineData("scalar")] [InlineData("nullable")] [InlineData("nil")]
    [InlineData("array")] [InlineData("list")] [InlineData("dictionary")]
    public void Declared_nil_scalar_and_container_shapes_use_existing_contracts(string kind)
    {
        (object? value, Type type) profile = kind switch {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>))
        };
        var (value, type) = profile;
        using var input = new Input(S.SerializeToUtf8Bytes(value, type, new XmlSerializerOptions()), maxRead: 1);
        var copy = S.Deserialize(input, type, new XmlSerializerOptions());
        if (kind is "scalar" or "nullable") Assert.Equal(value, copy);
        else if (string.Equals(kind, "nil", StringComparison.Ordinal)) Assert.Null(copy);
        else if (string.Equals(kind, "dictionary", StringComparison.Ordinal)) Assert.Equal(17, Assert.IsType<Dictionary<string, int>>(copy)["Ω<&"]);
        else Assert.Equal(new[] { 11, 17 }, Assert.IsAssignableFrom<IEnumerable<int>>(copy));
        Assert.False(input.Closed); Assert.True(input.ZeroReads > 0);
    }

    [Theory]
    [InlineData("<r/>", "Required member 'v' is missing.")]
    [InlineData("<r><v>11</v><v>17</v></r>", "Duplicate member 'v'.")]
    [InlineData("<r><unknown/></r>", "Unmapped XML member '{}unknown'.")]
    public void Required_duplicate_and_unmapped_rules_keep_prior_model_effects(string xml, string message)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Base), "r", () => { factories++; return new Base(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read must not get"), (o,v) => ((Base)o).Value = (int)v!,
                XmlMemberKind.Element, "", true)
        ], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        using var input = new Input(Encoding.UTF8.GetBytes(xml), maxRead: 1);
        Assert.Contains(message, Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), options)).Message);
        Assert.Equal(1, factories); Assert.Equal(1, before); Assert.Equal(0, after);
        Assert.True(options.IsReadOnly); Assert.False(input.Closed);
    }

    [Fact]
    public void Completed_model_callbacks_do_not_make_trailing_document_failure_transactional()
    {
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "selected", () => { trace.Add("factory"); return new Base(); }, [
            new XmlPropertyInfo("value", typeof(int), _ => throw new Exception("read must not get"),
                (o,v) => { trace.Add("set"); ((Base)o).Value = (int)v!; })
        ], "", null, null, _ => trace.Add("before"), _ => trace.Add("after"));
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        using var input = new Input(Encoding.UTF8.GetBytes("<selected><value>17</value></selected><!--ok--><broken"), maxRead: 1);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), options));
        Assert.Equal(new[] { "factory", "before", "set", "after" }, trace, StringComparer.Ordinal);
        Assert.True(options.IsReadOnly); Assert.False(input.Closed);
    }

    [Fact]
    public void DTD_denial_precedes_factory_and_read_callbacks_in_this_profile()
    {
        int calls = 0;
        var info = new XmlTypeInfo(typeof(Base), "r", () => { calls++; return new Base(); }, [], "", null, null, _ => calls++, _ => calls++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        using var input = new Input("<!DOCTYPE r [<!ENTITY e 'x'>]><r/>"u8.ToArray(), maxRead: 1);
        Assert.Contains("DTD", Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), options)).Message);
        Assert.Equal(0, calls); Assert.True(options.IsReadOnly); Assert.False(input.Closed);
    }

    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("RuntimeTypeReadStreamFunctionPointer",
            [CSharpSyntaxTree.ParseText("public unsafe class FunctionPointerHolder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var image = new MemoryStream(); var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("FunctionPointerHolder")!.GetField("Value")!.FieldType;
        Assert.True(type.IsFunctionPointer); return type;
    }

    private sealed class Base { public int Value { get; set; } }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class IntConverter : XmlConverter<int>
    {
        public int Reads; public XmlSerializerOptions? Options;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Options = options; return XmlConvert.ToInt32(reader.ReadElementContentAsString()); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteString(XmlConvert.ToString(value));
    }
    private sealed class Input(byte[] bytes, int maxRead = int.MaxValue, bool failAfterReads = false) : Stream
    {
        private readonly MemoryStream _stream = new(bytes, writable: false);
        public int Reads, Accesses, Writes, Seeks, ZeroReads; public bool Closed, TransportFaultRaised;
        public override bool CanRead { get { Accesses++; return !Closed; } }
        public override bool CanSeek { get { Accesses++; return false; } }
        public override bool CanWrite { get { Accesses++; return false; } }
        public override long Length { get { Accesses++; throw new NotSupportedException(); } }
        public override long Position { get { Accesses++; throw new NotSupportedException(); } set { Accesses++; throw new NotSupportedException(); } }
        private void BeforeRead() { Reads++; if (failAfterReads && Reads > 1) { TransportFaultRaised = true; throw new IOException("transport read"); } }
        public override int Read(byte[] buffer, int offset, int count)
        { BeforeRead(); int result = _stream.Read(buffer, offset, Math.Min(maxRead, count)); if (result == 0) ZeroReads++; return result; }
        public override int Read(Span<byte> buffer)
        { BeforeRead(); int result = _stream.Read(buffer[..Math.Min(maxRead, buffer.Length)]); if (result == 0) ZeroReads++; return result; }
        public override void Write(byte[] buffer, int offset, int count) { Writes++; throw new NotSupportedException(); }
        public override void Write(ReadOnlySpan<byte> buffer) { Writes++; throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) { Seeks++; throw new NotSupportedException(); }
        public override void SetLength(long value) { Writes++; throw new NotSupportedException(); }
        protected override void Dispose(bool disposing) { Closed = true; if (disposing) _stream.Dispose(); base.Dispose(disposing); }
    }
}
