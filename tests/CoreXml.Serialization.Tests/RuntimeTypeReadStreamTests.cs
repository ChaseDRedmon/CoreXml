using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XmlTools.Shared.HistoricalNativeReader;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class RuntimeTypeReadStreamTests
{
    [Test]
    public void Public_signature_and_warnings_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static,
            binder: null, [typeof(Stream), typeof(Type), typeof(XmlSerializerOptions)], modifiers: null)!;
        method.ShouldNotBeNull(); method.IsGenericMethod.ShouldBeFalse(); method.ReturnType.ShouldBe(typeof(object));
        var args = method.GetParameters(); NUnit.Framework.Assert.That(args.Select(p => p.Name), Is.EqualTo(new[] { "xml", "returnType", "options" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        args[0].IsOptional.ShouldBeFalse(); args[1].IsOptional.ShouldBeFalse(); args[2].IsOptional.ShouldBeTrue(); args[2].DefaultValue.ShouldBeNull();
        var nullable = new NullabilityInfoContext();
        nullable.Create(args[0]).ReadState.ShouldBe(NullabilityState.NotNull);
        nullable.Create(args[1]).ReadState.ShouldBe(NullabilityState.NotNull);
        nullable.Create(args[2]).ReadState.ShouldBe(NullabilityState.Nullable);
        nullable.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message.ShouldBe("Nested XML contracts may reflect over members removed by trimming.");
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message.ShouldBe("XML collection construction and nested contracts may require runtime code generation.");
    }
    [TestCase(true,"xml")]
    [TestCase(false,"returnType")]
    public void Null_arguments_precede_prepare_and_stream_access(bool nullStream, string parameter)
    {
        int calls = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception("unexpected resolver"); }) };
        using var input = new Input("<Int32>17</Int32>"u8.ToArray());
        var error = ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize(nullStream ? null! : input, nullStream ? typeof(int) : (Type)null!, options));
        error.ParamName.ShouldBe(parameter); options.IsReadOnly.ShouldBeFalse(); calls.ShouldBe(0);
        (input.Reads + input.Accesses).ShouldBe(0); input.Closed.ShouldBeFalse();
    }

    [Test]
    public void Null_options_select_shared_defaults()
    {
        using var first = new Input("<Int32>17</Int32>"u8.ToArray());
        using var second = new Input("<Int32>17</Int32>"u8.ToArray());
        S.Deserialize(first, typeof(int)).ShouldBe(17);
        S.Deserialize(second, typeof(int), (XmlSerializerOptions?)null).ShouldBe(17);
        first.CanRead.ShouldBeTrue(); second.CanRead.ShouldBeTrue();
    }
    [TestCase("void")] [TestCase("open")] [TestCase("generic parameter")] [TestCase("byref")]
    [TestCase("pointer")] [TestCase("byreflike")] [TestCase("function-pointer")]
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
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(input, type, options)).Message.ShouldBe($"'{type}' cannot be used as an XML metadata root.");
        options.IsReadOnly.ShouldBeFalse(); calls.ShouldBe(0); (input.Accesses + input.Reads).ShouldBe(0); input.Closed.ShouldBeFalse();
    }

    [Test]
    public void Generated_record_roundtrips_through_readonly_nonseekable_short_reads_and_keeps_stream_open()
    {
        var value = new Record { Id = 11, Label = "Ω😀<&\r\n", Count = 17, Numbers = [17] };
        byte[] bytes = S.SerializeToUtf8Bytes(value, TestContext.Default.Options);
        using var input = new Input(bytes, maxRead: 1);
        var result = S.Deserialize(input, typeof(Record), TestContext.Default.Options).ShouldBeOfType<Record>();
        result.Id.ShouldBe(11); result.Label.ShouldBe(value.Label); result.Count.ShouldBe(17);
        result.Numbers.ShouldBe([17]); input.CanRead.ShouldBeTrue(); input.Closed.ShouldBeFalse();
        (input.ZeroReads > 0).ShouldBeTrue(); (input.Writes + input.Seeks).ShouldBe(0);
    }

    [Test]
    public void Reads_from_current_position_without_seeking_or_closing_input()
    {
        byte[] document = "<Int32>17</Int32>"u8.ToArray();
        using var input = new MemoryStream("prefix:"u8.ToArray().Concat(document).ToArray()); input.Position = 7;
        S.Deserialize(input, typeof(int)).ShouldBe(17);
        input.CanRead.ShouldBeTrue(); input.Position.ShouldBe(7 + document.Length);
    }
    [TestCase("utf8",false)] [TestCase("utf8bom",true)] [TestCase("utf16le",true)]
    [TestCase("utf16be",true)] [TestCase("latin1",false)]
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
                historical.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                historical.LocalName.ShouldBe("String"); historical.NamespaceURI.ShouldBeEmpty();
                historical.ReadElementContentAsString().ShouldBe(value);
                historical.MoveToContent().ShouldBe(CoreXmlNodeType.None);
                historical.EOF.ShouldBeTrue();
            }
            historicalInput.CanRead.ShouldBeTrue(); historicalInput.Closed.ShouldBeFalse();
            AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(string), new XmlSerializerOptions())), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        }
        else S.Deserialize(input, typeof(string), new XmlSerializerOptions()).ShouldBe(value);
        input.CanRead.ShouldBeTrue(); input.Closed.ShouldBeFalse();
    }
    [TestCase("<wrong/>")]
    [TestCase("<Int32>17</Int32><Int32>18</Int32>")]
    [TestCase("<Int32>17</Int32><")]
    [TestCase("<Int32>")]
    [TestCase("<Int32>17</Int32>\u0001")]
    public void Full_document_errors_are_not_accepted_as_successful_prefixes(string xml)
    {
        using var input = new Input(Encoding.UTF8.GetBytes(xml), maxRead: 1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(int)));
        input.CanRead.ShouldBeTrue(); input.Closed.ShouldBeFalse();
    }
    [TestCase(false)] [TestCase(true)]
    public void Invalid_utf8_or_utf16_surrogate_fails_without_retry_and_keeps_stream_open(bool utf16)
    {
        byte[] bytes = utf16
            ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<String>"))
                .Concat(new byte[] { 0x00, 0xd8 }).Concat(Encoding.Unicode.GetBytes("</String>")).ToArray()
            : [60, 83, 116, 114, 105, 110, 103, 62, 0xc0, 0xaf, 60, 47, 83, 116, 114, 105, 110, 103, 62];
        using var input = new Input(bytes, maxRead: 1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(string)));
        input.CanRead.ShouldBeTrue(); input.Closed.ShouldBeFalse();
    }

    [Test]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Default_DTD_policy_denies_internal_entities_and_external_DTDs_are_rejected()
    {
        byte[] internalDtd = "<!DOCTYPE String [<!ENTITY e 'no'>]><String>&e;</String>"u8.ToArray();
        using var denied = new Input(internalDtd);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(denied, typeof(string)));
        denied.CanRead.ShouldBeTrue();
        byte[] external = "<!DOCTYPE String SYSTEM 'urn:not-a-file'><String>ok</String>"u8.ToArray();
        using var blocked = new Input(external);
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(blocked, typeof(string), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        blocked.CanRead.ShouldBeTrue(); blocked.Closed.ShouldBeFalse();
        using var admitted = new Input(internalDtd);
        S.Deserialize(admitted, typeof(string), new XmlSerializerOptions { AllowDtd = true }).ShouldBe("no");
        admitted.Closed.ShouldBeFalse();
        using var entity = new Input("<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>"u8.ToArray());
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(entity, typeof(string), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        entity.Closed.ShouldBeFalse();
    }
    [TestCase("<String>123456789</String>","document",false)]
    [TestCase("<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>","entity",false)]
    [TestCase("<String>123456789</String>","document",true)]
    [TestCase("<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>","entity",true)]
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
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(string), options)), string.Equals(quota, "document", StringComparison.Ordinal) ? ParserErrorCode.DocumentLimit : ParserErrorCode.EntityLimit, string.Equals(quota, "document", StringComparison.Ordinal) ? "XML document character limit exceeded." : "XML expanded entity character limit exceeded.");
        input.CanRead.ShouldBeTrue(); input.Closed.ShouldBeFalse();
        var permitted = new XmlSerializerOptions { AllowDtd = true };
        if (utf16)
        {
            // This finite UTF-16 profile checks character rather than physical byte charging, not UTF-8 bootstrap boundaries.
            if (string.Equals(quota, "document", StringComparison.Ordinal)) permitted.MaxCharactersInDocument = xml.Length;
            else permitted.MaxCharactersFromEntities = 9;
            (bytes.Length > (string.Equals(quota, "document", StringComparison.Ordinal) ? xml.Length : 9)).ShouldBeTrue();
        }
        using var relaxed = new Input(bytes);
        S.Deserialize(relaxed, typeof(string), permitted).ShouldBe("123456789");
        relaxed.Closed.ShouldBeFalse();
    }

    [Test]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Depth_limit_is_enforced_by_the_existing_reader_wrapper()
    {
        byte[] bytes = S.SerializeToUtf8Bytes(new Record { Children = [new Child { Name = "x" }] }, TestContext.Default.Options);
        using var input = new Input(bytes);
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize(input, typeof(Record), new XmlSerializerOptions { MaxDepth = 2 })), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        input.CanRead.ShouldBeTrue(); input.Closed.ShouldBeFalse();
        using var relaxed = new Input(bytes);
        S.Deserialize(relaxed, typeof(Record), new XmlSerializerOptions { MaxDepth = 64 }).ShouldBeOfType<Record>().Children.ShouldHaveSingleItem().Name.ShouldBe("x");
        relaxed.Closed.ShouldBeFalse();
    }

    [Test]
    public void Untyped_resolver_cache_identity_and_callbacks_follow_selected_declared_contract()
    {
        int resolutions = 0, factories = 0, sets = 0; var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "selected", () => { factories++; trace.Add("factory"); return new Base(); }, [
            new XmlPropertyInfo("value", typeof(int), _ => throw new Exception("read must not get"),
                (o, v) => { sets++; trace.Add("set"); ((Base)o).Value = (int)v!; })
        ], "", null, null, o => trace.Add("before:" + ((Base)o).Value), o => trace.Add("after:" + ((Base)o).Value));
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { resolutions++; t.ShouldBe(typeof(Base)); return info; }) };
        using var input = new Input("<selected><value>17</value></selected>"u8.ToArray());
        var result = S.Deserialize(input, typeof(Base), options).ShouldBeOfType<Base>();
        result.Value.ShouldBe(17); factories.ShouldBe(1); sets.ShouldBe(1);
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "factory", "before:0", "set", "after:17" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); options.GetTypeInfo(typeof(Base)).ShouldBeSameAs(info);
        resolutions.ShouldBe(1); options.IsReadOnly.ShouldBeTrue(); input.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Declared_type_converter_is_used_without_resolver_and_gets_actual_options()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("resolver must not run")) };
        options.Converters.Add(converter);
        using var input = new Input("<Int32>17</Int32>"u8.ToArray());
        S.Deserialize(input, typeof(int), options).ShouldBe(17);
        converter.Options.ShouldBeSameAs(options); converter.Reads.ShouldBe(1); input.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Faulted_type_resolver_is_cached_and_does_not_become_an_invalid_cast()
    {
        int calls = 0; var fault = new InvalidOperationException("selected resolver fault");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw fault; }) };
        using var input = new Input("<record/>"u8.ToArray());
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(input, typeof(Record), options)).ShouldBeSameAs(fault);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.GetTypeInfo(typeof(Record))).ShouldBeSameAs(fault);
        calls.ShouldBe(1); options.IsReadOnly.ShouldBeTrue(); input.CanRead.ShouldBeTrue();
    }

    [Test]
    // Owned transport faults escape as IOException; retain the historical method label.
    public void Native_transport_fault_may_be_wrapped_but_does_not_close_stream()
    {
        using var input = new Input("<Int32>17</Int32>"u8.ToArray(), maxRead: 1, failAfterReads: true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Deserialize(input, typeof(int), new XmlSerializerOptions()));
        error.Message.ShouldBe("transport read");
        input.TransportFaultRaised.ShouldBeTrue(); (input.Reads > 1).ShouldBeTrue(); input.Closed.ShouldBeFalse();
    }
    [TestCase("scalar")] [TestCase("nullable")] [TestCase("nil")]
    [TestCase("array")] [TestCase("list")] [TestCase("dictionary")]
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
        if (kind is "scalar" or "nullable") copy.ShouldBe(value);
        else if (string.Equals(kind, "nil", StringComparison.Ordinal)) copy.ShouldBeNull();
        else if (string.Equals(kind, "dictionary", StringComparison.Ordinal)) copy.ShouldBeOfType<Dictionary<string, int>>()["Ω<&"].ShouldBe(17);
        else copy.ShouldBeAssignableTo<IEnumerable<int>>().ShouldBe(new[] { 11, 17 });
        input.Closed.ShouldBeFalse(); (input.ZeroReads > 0).ShouldBeTrue();
    }
    [TestCase("<r/>","Required member 'v' is missing.")]
    [TestCase("<r><v>11</v><v>17</v></r>","Duplicate member 'v'.")]
    [TestCase("<r><unknown/></r>","Unmapped XML member '{}unknown'.")]
    public void Required_duplicate_and_unmapped_rules_keep_prior_model_effects(string xml, string message)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Base), "r", () => { factories++; return new Base(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read must not get"), (o,v) => ((Base)o).Value = (int)v!,
                XmlMemberKind.Element, "", true)
        ], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        using var input = new Input(Encoding.UTF8.GetBytes(xml), maxRead: 1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), options)).Message.ShouldContain(message,Shouldly.Case.Sensitive);
        factories.ShouldBe(1); before.ShouldBe(1); after.ShouldBe(0);
        options.IsReadOnly.ShouldBeTrue(); input.Closed.ShouldBeFalse();
    }

    [Test]
    public void Completed_model_callbacks_do_not_make_trailing_document_failure_transactional()
    {
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "selected", () => { trace.Add("factory"); return new Base(); }, [
            new XmlPropertyInfo("value", typeof(int), _ => throw new Exception("read must not get"),
                (o,v) => { trace.Add("set"); ((Base)o).Value = (int)v!; })
        ], "", null, null, _ => trace.Add("before"), _ => trace.Add("after"));
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        using var input = new Input(Encoding.UTF8.GetBytes("<selected><value>17</value></selected><!--ok--><broken"), maxRead: 1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), options));
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "factory", "before", "set", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        options.IsReadOnly.ShouldBeTrue(); input.Closed.ShouldBeFalse();
    }

    [Test]
    public void DTD_denial_precedes_factory_and_read_callbacks_in_this_profile()
    {
        int calls = 0;
        var info = new XmlTypeInfo(typeof(Base), "r", () => { calls++; return new Base(); }, [], "", null, null, _ => calls++, _ => calls++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        using var input = new Input("<!DOCTYPE r [<!ENTITY e 'x'>]><r/>"u8.ToArray(), maxRead: 1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), options)).Message.ShouldContain("DTD",Shouldly.Case.Sensitive);
        calls.ShouldBe(0); options.IsReadOnly.ShouldBeTrue(); input.Closed.ShouldBeFalse();
    }

    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("RuntimeTypeReadStreamFunctionPointer",
            [CSharpSyntaxTree.ParseText("public unsafe class FunctionPointerHolder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var image = new MemoryStream(); var emitted = compilation.Emit(image);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("FunctionPointerHolder")!.GetField("Value")!.FieldType;
        type.IsFunctionPointer.ShouldBeTrue(); return type;
    }

    private sealed class Base { public int Value { get; set; } }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class IntConverter : XmlConverter<int>
    {
        public int Reads; public XmlSerializerOptions? Options;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Options = options; return XmlConvert.ToInt32(reader.ReadElementContentAsString()); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteString(XmlConvert.ToString(value));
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
