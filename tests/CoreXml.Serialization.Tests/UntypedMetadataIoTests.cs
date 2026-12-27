using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization.Metadata;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class UntypedMetadataIoTests
{
    [Test]
    public void Four_IO_methods_require_explicit_options_and_metadata_and_retain_warnings()
    {
        var includingCharSpan = typeof(S).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => !m.IsGenericMethod && string.Equals(m.GetParameters().LastOrDefault()?.Name, "typeInfo", StringComparison.Ordinal)).ToArray();
        includingCharSpan.Length.ShouldBe(10);
        var charSpan = includingCharSpan.Where(m => m.GetParameters()[0].ParameterType == typeof(ReadOnlySpan<char>)).ShouldHaveSingleItem();
        charSpan.Name.ShouldBe(nameof(S.Deserialize)); charSpan.ReturnType.ShouldBe(typeof(object));
        charSpan.GetParameters().Select(p => p.ParameterType).ShouldBe(new[] { typeof(ReadOnlySpan<char>), typeof(XmlSerializerOptions), typeof(XmlTypeInfo) });
        NUnit.Framework.Assert.That(charSpan.GetParameters().Select(p => p.Name), Is.EqualTo(new[] { "xml", "options", "typeInfo" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        var methods = includingCharSpan.Where(m => m != charSpan).ToArray();
        methods.Length.ShouldBe(9);
        var added = methods.Where(m => m.ReturnType == typeof(byte[]) || m.ReturnType == typeof(void) || m.GetParameters()[0].ParameterType == typeof(Stream) || m.GetParameters()[0].ParameterType == typeof(ReadOnlySpan<byte>) || m.GetParameters()[0].ParameterType == typeof(CoreXmlWriter) || m.GetParameters()[0].ParameterType == typeof(CoreXmlReader)).ToArray();
        added.Length.ShouldBe(6);
        foreach (var method in added) {
            method.GetParameters().ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
            method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldNotBeNull(); method.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldNotBeNull();
            var args = method.GetParameters(); args[^2].ParameterType.ShouldBe(typeof(XmlSerializerOptions)); args[^1].ParameterType.ShouldBe(typeof(XmlTypeInfo));
            new NullabilityInfoContext().Create(args[^2]).ReadState.ShouldBe(NullabilityState.NotNull);
            new NullabilityInfoContext().Create(args[^1]).ReadState.ShouldBe(NullabilityState.NotNull);
            if (string.Equals(method.Name, nameof(S.Deserialize), StringComparison.Ordinal)) new NullabilityInfoContext().Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
            else new NullabilityInfoContext().Create(args[method.ReturnType == typeof(void) ? 1 : 0]).ReadState.ShouldBe(NullabilityState.Nullable);
        }
    }
    [TestCase("bytes",0,"typeInfo")] [TestCase("bytes",1,"options")]
    [TestCase("write",0,"utf8Xml")] [TestCase("write",1,"typeInfo")] [TestCase("write",2,"options")]
    [TestCase("read",0,"xml")] [TestCase("read",1,"typeInfo")] [TestCase("read",2,"options")]
    [TestCase("span",0,"typeInfo")] [TestCase("span",1,"options")]
    public void Invalid_arguments_precede_freeze_collaborators_and_stream_access(string route, int stage, string parameter)
    {
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception("resolver"); }) };
        var info = Definition(() => { calls++; throw new Exception("factory"); }); using var stream = new BorrowedStream("<r/>"u8.ToArray());
        bool hasStream = route is "write" or "read"; bool noInfo = stage == (hasStream ? 1 : 0), noOptions = stage == (hasStream ? 2 : 1);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => {
            if (string.Equals(route, "bytes", StringComparison.Ordinal)) S.SerializeToUtf8Bytes(new Node(), noOptions ? null! : options, noInfo ? null! : info);
            else if (string.Equals(route, "write", StringComparison.Ordinal)) S.Serialize(stage == 0 ? null! : stream, new Node(), noOptions ? null! : options, noInfo ? null! : info);
            else if (string.Equals(route, "read", StringComparison.Ordinal)) S.Deserialize(stage == 0 ? (Stream)null! : stream, noOptions ? null! : options, noInfo ? null! : info);
            else S.Deserialize("<r/>"u8, noOptions ? null! : options, noInfo ? null! : info);
        });
        error.ParamName.ShouldBe(parameter); options.IsReadOnly.ShouldBeFalse(); calls.ShouldBe(0);
        (stream.Reads + stream.Writes + stream.Accesses).ShouldBe(0); stream.Closed.ShouldBeFalse();
        if (string.Equals(route, "write", StringComparison.Ordinal) && stage == 0) ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize(utf8Xml: null!, value: null, options: null!, typeInfo: (XmlTypeInfo)null!)).ParamName.ShouldBe("utf8Xml");
        if (string.Equals(route, "read", StringComparison.Ordinal) && stage == 0) ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize(xml: (Stream)null!, options: null!, typeInfo: (XmlTypeInfo)null!)).ParamName.ShouldBe("xml");
    }

    [Test]
    public void All_new_routes_reuse_manual_recursive_contracts_with_exact_UTF8_output_and_borrowed_streams()
    {
        var options = new XmlSerializerOptions { IgnoreNullValues = true, WriteIndented = true, TypeInfoResolver = new Resolver(_ => throw new Exception("root rediscovery")) };
        var info = Definition(ns: "urn:manual"); var value = new Node { Value = "é😀<&\r\n", Next = new Node { Value = "child" } };
        string xml = S.Serialize(value, options, info); byte[] bytes = S.SerializeToUtf8Bytes(value, options, info);
        bytes.ShouldBe(Encoding.UTF8.GetBytes(xml)); bytes[0].ShouldBe((byte)'<');
        using var output = new BorrowedStream([]); S.Serialize(output, value, options, info);
        output.Bytes.ShouldBe(bytes); output.Closed.ShouldBeFalse(); output.Seeks.ShouldBe(0);
        using var input = new BorrowedStream(bytes); Check(S.Deserialize(input, options, info));
        input.Closed.ShouldBeFalse(); (input.Reads > 4).ShouldBeTrue(); input.Seeks.ShouldBe(0);
        byte[] before = bytes.ToArray(); Check(S.Deserialize(bytes.AsSpan(), options, info)); bytes.ShouldBe(before);
        void Check(object? raw) { var result = raw.ShouldBeOfType<Node>(); result.Value.ShouldBe(value.Value); result.Next!.Value.ShouldBe("child"); }
    }
    [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)] [TestCase(4)]
    public void Stream_and_copied_span_keep_native_BOM_and_declaration_decoding(int encoding)
    {
        string value = encoding == 4 ? "é" : "é😀";
        string xml = encoding == 4 ? "<?xml version='1.0' encoding='iso-8859-1'?><r>é</r>" : "<r>" + value + "</r>";
        Encoding codec = encoding switch { 2 => Encoding.Unicode, 3 => Encoding.BigEndianUnicode, 4 => Encoding.Latin1, _ => Encoding.UTF8 };
        byte[] preamble = encoding is 1 or 2 or 3 ? codec.GetPreamble() : [];
        byte[] bytes = preamble.Concat(codec.GetBytes(xml)).ToArray(); var info = new XmlTypeInfo(typeof(string), "r", null, []); var options = new XmlSerializerOptions();
        if (encoding == 4) {
            // Keep the original Latin1 bytes/value on the direct historical factory, not a binder clone.
            using var historicalInput = new BorrowedStream(bytes);
            using (var historical = HistoricalNativeReaderFactory.CreateReader(historicalInput, new XmlSerializerOptions())) {
                historical.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                historical.LocalName.ShouldBe("r"); historical.NamespaceURI.ShouldBeEmpty();
                historical.ReadElementContentAsString().ShouldBe(value);
                historical.Read().ShouldBeFalse();
                historical.EOF.ShouldBeTrue();
            }
            historicalInput.Closed.ShouldBeFalse();
            using var rejected = new BorrowedStream(bytes);
            AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(rejected, options, info)), ParserErrorCode.UnsupportedEncoding);
            rejected.Closed.ShouldBeFalse();
            AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes.AsSpan(), options, info)), ParserErrorCode.UnsupportedEncoding);
            return;
        }
        using var stream = new BorrowedStream(bytes); S.Deserialize(stream, options, info).ShouldBe(value);
        stream.Closed.ShouldBeFalse(); S.Deserialize(bytes.AsSpan(), options, info).ShouldBe(value);
    }
    [TestCase("utf-8")][TestCase("utf-16")][TestCase("utf-16BE")]
    public void Default_stream_and_span_accept_supported_encoding_declarations(string declaration)
    {
        Encoding encoding = declaration switch { "utf-16" => Encoding.Unicode, "utf-16BE" => Encoding.BigEndianUnicode, _ => Encoding.UTF8 };
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes($"<?xml version='1.0' encoding='{declaration}'?><r>éΩ😀</r>")).ToArray();
        var info = new XmlTypeInfo(typeof(string), "r", null, []); var options = new XmlSerializerOptions();
        using var stream = new BorrowedStream(bytes);
        S.Deserialize(stream, options, info).ShouldBe("éΩ😀");
        stream.Closed.ShouldBeFalse(); stream.Seeks.ShouldBe(0);
        S.Deserialize(bytes.AsSpan(), options, info).ShouldBe("éΩ😀");
    }

    [Test]
    public void Default_stream_and_span_reject_unsupported_Latin1_declaration()
    {
        byte[] bytes = Encoding.Latin1.GetBytes("<?xml version='1.0' encoding='iso-8859-1'?><r>é</r>");
        var info = new XmlTypeInfo(typeof(string), "r", null, []); var options = new XmlSerializerOptions();
        using var stream = new BorrowedStream(bytes);
        AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(stream, options, info)), ParserErrorCode.UnsupportedEncoding);
        stream.Closed.ShouldBeFalse(); stream.Seeks.ShouldBe(0);
        AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes.AsSpan(), options, info)), ParserErrorCode.UnsupportedEncoding);
    }

    [Test]
    public void Stack_allocated_span_is_consumed_without_escape_and_default_span_is_empty_XML_not_null()
    {
        ReadOnlySpan<byte> bytes = stackalloc byte[] { 60, 114, 47, 62 }; var info = Definition();
        S.Deserialize(bytes, new XmlSerializerOptions(), info).ShouldNotBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<byte>), new XmlSerializerOptions(), info));
    }
    [TestCase("<r><missing><deeper/></missing></r>",false,2,4096,1024,"depth")]
    [TestCase("<r>123456789</r>",false,64,8,1024,"MaxCharactersInDocument")]
    [TestCase("<!DOCTYPE r [<!ENTITY e '123456'>]><r>&e;</r>",true,64,4096,2,"MaxCharactersFromEntities")]
    [TestCase("<!DOCTYPE r [<!ENTITY e 'ok'>]><r>&e;</r>",false,64,4096,1024,"DTD")]
    [TestCase("<!DOCTYPE r SYSTEM 'urn:blocked'><r/>",true,64,4096,1024,"")]
    [TestCase("<!DOCTYPE r [<!ENTITY e SYSTEM 'urn:blocked'>]><r>&e;</r>",true,64,4096,1024,"")]
    public void Both_input_routes_enforce_existing_reader_limits_and_external_denial(string xml, bool dtd, int depth, int document, int entities, string message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml); var options = new XmlSerializerOptions { AllowDtd = dtd, MaxDepth = depth, MaxCharactersInDocument = document, MaxCharactersFromEntities = entities };
        // Only the depth row binds an object: other rows must not fail just because objects reject text.
        var info = Definition(); var scalar = new XmlTypeInfo(typeof(string), "r", null, []); using var stream = new BorrowedStream(bytes);
        Action readStream = string.Equals(message, "depth", StringComparison.Ordinal) ? () => S.Deserialize(stream, options, info) : () => S.Deserialize(stream, options, scalar);
        Action readSpan = string.Equals(message, "depth", StringComparison.Ordinal) ? () => S.Deserialize(bytes.AsSpan(), options, info) : () => S.Deserialize(bytes.AsSpan(), options, scalar);
        var first = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(readStream); stream.Closed.ShouldBeFalse();
        var second = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(readSpan);
        // Legacy row labels select the same binding/relaxed oracles, not native diagnostics.
        ParserErrorCode reason = message switch {
            "depth" => ParserErrorCode.ElementNestingLimit,
            "MaxCharactersInDocument" => ParserErrorCode.DocumentLimit,
            "MaxCharactersFromEntities" => ParserErrorCode.EntityLimit,
            "DTD" => ParserErrorCode.DtdProhibited,
            "" => ParserErrorCode.ExternalResource,
            _ => throw new ArgumentOutOfRangeException(nameof(message))
        };
        AssertOwnedFailure(first, reason); AssertOwnedFailure(second, reason);
        if (message.Length != 0) {
            var relaxed = new XmlSerializerOptions { AllowDtd = true, MaxDepth = 64, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 1024 };
            using var control = new BorrowedStream(bytes);
            if (string.Equals(message, "depth", StringComparison.Ordinal)) { S.Deserialize(control, relaxed, info).ShouldNotBeNull(); S.Deserialize(bytes.AsSpan(), relaxed, info).ShouldNotBeNull(); }
            else { string expected = string.Equals(message, "MaxCharactersInDocument", StringComparison.Ordinal) ? "123456789" : string.Equals(message, "MaxCharactersFromEntities", StringComparison.Ordinal) ? "123456" : "ok"; S.Deserialize(control, relaxed, scalar).ShouldBe(expected); S.Deserialize(bytes.AsSpan(), relaxed, scalar).ShouldBe(expected); }
            control.Closed.ShouldBeFalse();
        }
    }
    [TestCase("<wrong/>")] [TestCase("<r/>\u0001")] [TestCase("<r/><r/>")] [TestCase("<r>")]
    public void Rejected_documents_do_not_take_ownership_or_become_successful_prefixes(string xml)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml); using var stream = new BorrowedStream(bytes); var info = Definition(); var options = new XmlSerializerOptions();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(stream, options, info)); stream.Closed.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes.AsSpan(), options, info));
    }

    [Test]
    public void Reader_accepts_internal_DTD_but_invalid_UTF8_still_fails_without_a_decoding_retry()
    {
        var info = new XmlTypeInfo(typeof(string), "r", null, []); var options = new XmlSerializerOptions { AllowDtd = true };
        byte[] valid = Encoding.UTF8.GetBytes("<!DOCTYPE r [<!ENTITY e 'ok'>]><r>&e;</r>");
        using var input = new BorrowedStream(valid); S.Deserialize(input, options, info).ShouldBe("ok"); S.Deserialize(valid.AsSpan(), options, info).ShouldBe("ok");
        byte[] invalid = [60, 114, 62, 0xc0, 0xaf, 60, 47, 114, 62]; using var bad = new BorrowedStream(invalid);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bad, options, info)); bad.Closed.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(invalid.AsSpan(), options, info));
    }

    [Test]
    public void User_and_transport_failures_leave_borrowed_streams_open_with_no_output_rollback()
    {
        var fault = new ApplicationException("getter"); var info = new XmlTypeInfo(typeof(Node), "r", () => new Node(), [
            new XmlPropertyInfo("first", typeof(string), _ => new string('x', 10000), null),
            new XmlPropertyInfo("bad", typeof(string), _ => throw fault, null)]);
        using var output = new BorrowedStream([]); ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Serialize(output, new Node(), new XmlSerializerOptions(), info)).ShouldBeSameAs(fault);
        output.Closed.ShouldBeFalse(); output.Bytes.ShouldNotBeEmpty();
        using var failedRead = new BorrowedStream("<r/>"u8.ToArray()) { FailReads = true };
        var readError = TestRecord.Exception(() => S.Deserialize(failedRead, new XmlSerializerOptions(), Definition()));
        (readError is IOException or XmlException).ShouldBeTrue(); (failedRead.Reads > 0).ShouldBeTrue(); failedRead.Closed.ShouldBeFalse();
        using var failedWrite = new BorrowedStream([]) { FailWrites = true };
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize(failedWrite, new Node(), new XmlSerializerOptions(), Definition()));
        (failedWrite.Writes > 0).ShouldBeTrue(); failedWrite.Closed.ShouldBeFalse();
    }

    [Test]
    public void Parallel_manual_definitions_share_options_without_inserting_a_root_override_in_the_cache()
    {
        int resolutions = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { Interlocked.Increment(ref resolutions); return null; }) };
        var a = Definition(root: "a"); var b = Definition(root: "b");
        var prior = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new Node(), options));
        Parallel.For(0, 32, i => {
            var info = i % 2 == 0 ? a : b; var value = new Node { Value = i.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            byte[] bytes = S.SerializeToUtf8Bytes(value, options, info); using var stream = new BorrowedStream(bytes);
            S.Deserialize(stream, options, info).ShouldBeOfType<Node>().Value.ShouldBe(value.Value); S.Deserialize(bytes.AsSpan(), options, info).ShouldBeOfType<Node>().Value.ShouldBe(value.Value);
        });
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new Node(), options)).ShouldBeSameAs(prior); resolutions.ShouldBe(1);
    }
    [TestCase("void")] [TestCase("open")] [TestCase("parameter")] [TestCase("byref")] [TestCase("pointer")] [TestCase("byreflike")]
    public void Unsupported_metadata_root_is_rejected_before_io_or_prepare_on_all_four_routes(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "parameter" => typeof(List<>).GetGenericArguments()[0], "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), _ => typeof(Span<int>) };
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; return null; }) };
        var info = new XmlTypeInfo(type, "bad", () => { calls++; return new Node(); }, []);
        using var input = new BorrowedStream("<bad xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>"u8.ToArray());
        using var output = new BorrowedStream([]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.SerializeToUtf8Bytes(null, options, info)).Message.ShouldContain("XML metadata root",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(output, null, options, info)).Message.ShouldContain("XML metadata root",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(input, options, info)).Message.ShouldContain("XML metadata root",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<badxml"u8, options, info)).Message.ShouldContain("XML metadata root",Shouldly.Case.Sensitive);
        options.IsReadOnly.ShouldBeFalse(); calls.ShouldBe(0);
        (input.Reads + input.Writes + input.Accesses + output.Reads + output.Writes + output.Accesses).ShouldBe(0);
        input.Closed.ShouldBeFalse(); output.Closed.ShouldBeFalse();
    }

    [Test]
    public void Wrong_implicit_metadata_writes_reject_values_at_runtime_and_nullability_remains_native()
    {
        var wrong = new XmlTypeInfo<string>("wrong", null, []);
        using var output = new BorrowedStream([]);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.SerializeToUtf8Bytes(new Node(), new XmlSerializerOptions(), wrong));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(output, new Node(), new XmlSerializerOptions(), wrong)); output.Closed.ShouldBeFalse();
        var number = new XmlTypeInfo(typeof(int), "n", null, []);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.SerializeToUtf8Bytes(null, new XmlSerializerOptions(), number));
        var nullable = new XmlTypeInfo(typeof(int?), "n", null, []); var options = new XmlSerializerOptions();
        byte[] nil = S.SerializeToUtf8Bytes(null, options, nullable); using var input = new BorrowedStream(nil);
        S.Deserialize(input, options, nullable).ShouldBeNull(); S.Deserialize(nil.AsSpan(), options, nullable).ShouldBeNull(); input.Closed.ShouldBeFalse();
        byte[] boxed = S.SerializeToUtf8Bytes((object?)(int?)4, options, nullable);
        S.Deserialize(boxed.AsSpan(), options, nullable).ShouldBe(4);
        using var boxedInput = new BorrowedStream(boxed); S.Deserialize(boxedInput, options, nullable).ShouldBe(4); boxedInput.Closed.ShouldBeFalse();
    }

    private static XmlTypeInfo Definition(Func<Node>? factory = null, string root = "r", string ns = "") => new(typeof(Node), root, factory ?? (() => new Node()), [
        new XmlPropertyInfo("Content", typeof(string), o => ((Node)o).Value, (o,v) => ((Node)o).Value = (string?)v),
        new XmlPropertyInfo("Child", typeof(Node), o => ((Node)o).Next, (o,v) => ((Node)o).Next = (Node?)v)], ns);
    private sealed class Node { public string? Value { get; set; } public Node? Next { get; set; } }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class BorrowedStream : Stream
    {
        private readonly MemoryStream _buffer;
        public int Reads, Writes, Seeks, Accesses; public bool Closed, FailReads, FailWrites;
        public BorrowedStream(byte[] input) { _buffer = new MemoryStream(); _buffer.Write(input); _buffer.Position = 0; }
        public byte[] Bytes => _buffer.ToArray();
        public override bool CanRead { get { Accesses++; return !Closed; } }
        public override bool CanWrite { get { Accesses++; return !Closed; } }
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) { Reads++; if (FailReads) throw new IOException("transport read"); return _buffer.Read(buffer, offset, Math.Min(1, count)); }
        public override int Read(Span<byte> buffer) { Reads++; if (FailReads) throw new IOException("transport read"); return _buffer.Read(buffer[..Math.Min(1, buffer.Length)]); }
        public override void Write(byte[] buffer, int offset, int count) { Writes++; if (FailWrites) throw new IOException("transport write"); _buffer.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Writes++; if (FailWrites) throw new IOException("transport write"); _buffer.Write(buffer); }
        public override void Flush() => _buffer.Flush();
        public override long Seek(long offset, SeekOrigin origin) { Seeks++; throw new NotSupportedException(); }
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Closed = true; if (disposing) _buffer.Dispose(); base.Dispose(disposing); }
    }
}
