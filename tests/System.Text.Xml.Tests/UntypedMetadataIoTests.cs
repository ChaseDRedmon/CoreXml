using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class UntypedMetadataIoTests
{
    [Fact]
    public void Four_IO_methods_require_explicit_options_and_metadata_and_retain_warnings()
    {
        var includingCharSpan = typeof(S).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => !m.IsGenericMethod && m.GetParameters().LastOrDefault()?.Name == "typeInfo").ToArray();
        Assert.Equal(7, includingCharSpan.Length);
        var charSpan = Assert.Single(includingCharSpan, m => m.GetParameters()[0].ParameterType == typeof(ReadOnlySpan<char>));
        Assert.Equal(nameof(S.Deserialize), charSpan.Name); Assert.Equal(typeof(object), charSpan.ReturnType);
        Assert.Equal(new[] { typeof(ReadOnlySpan<char>), typeof(XmlSerializerOptions), typeof(XmlTypeInfo) }, charSpan.GetParameters().Select(p => p.ParameterType));
        Assert.Equal(new[] { "xml", "options", "typeInfo" }, charSpan.GetParameters().Select(p => p.Name));
        var methods = includingCharSpan.Where(m => m != charSpan).ToArray();
        Assert.Equal(6, methods.Length);
        var added = methods.Where(m => m.ReturnType == typeof(byte[]) || m.ReturnType == typeof(void) || m.GetParameters()[0].ParameterType == typeof(Stream) || m.GetParameters()[0].ParameterType == typeof(ReadOnlySpan<byte>)).ToArray();
        Assert.Equal(4, added.Length);
        foreach (var method in added) {
            Assert.All(method.GetParameters(), p => Assert.False(p.IsOptional));
            Assert.NotNull(method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()); Assert.NotNull(method.GetCustomAttribute<RequiresDynamicCodeAttribute>());
            var args = method.GetParameters(); Assert.Equal(typeof(XmlSerializerOptions), args[^2].ParameterType); Assert.Equal(typeof(XmlTypeInfo), args[^1].ParameterType);
            Assert.Equal(NullabilityState.NotNull, new NullabilityInfoContext().Create(args[^2]).ReadState);
            Assert.Equal(NullabilityState.NotNull, new NullabilityInfoContext().Create(args[^1]).ReadState);
            if (method.Name == nameof(S.Deserialize)) Assert.Equal(NullabilityState.Nullable, new NullabilityInfoContext().Create(method.ReturnParameter).ReadState);
            else Assert.Equal(NullabilityState.Nullable, new NullabilityInfoContext().Create(args[method.ReturnType == typeof(void) ? 1 : 0]).ReadState);
        }
    }

    [Theory]
    [InlineData("bytes", 0, "typeInfo")] [InlineData("bytes", 1, "options")]
    [InlineData("write", 0, "utf8Xml")] [InlineData("write", 1, "typeInfo")] [InlineData("write", 2, "options")]
    [InlineData("read", 0, "xml")] [InlineData("read", 1, "typeInfo")] [InlineData("read", 2, "options")]
    [InlineData("span", 0, "typeInfo")] [InlineData("span", 1, "options")]
    public void Invalid_arguments_precede_freeze_collaborators_and_stream_access(string route, int stage, string parameter)
    {
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception("resolver"); }) };
        var info = Definition(() => { calls++; throw new Exception("factory"); }); using var stream = new BorrowedStream("<r/>"u8.ToArray());
        bool hasStream = route is "write" or "read"; bool noInfo = stage == (hasStream ? 1 : 0), noOptions = stage == (hasStream ? 2 : 1);
        var error = Assert.Throws<ArgumentNullException>(() => {
            if (route == "bytes") S.SerializeToUtf8Bytes(new Node(), noOptions ? null! : options, noInfo ? null! : info);
            else if (route == "write") S.Serialize(stage == 0 ? null! : stream, new Node(), noOptions ? null! : options, noInfo ? null! : info);
            else if (route == "read") S.Deserialize(stage == 0 ? (Stream)null! : stream, noOptions ? null! : options, noInfo ? null! : info);
            else S.Deserialize("<r/>"u8, noOptions ? null! : options, noInfo ? null! : info);
        });
        Assert.Equal(parameter, error.ParamName); Assert.False(options.IsReadOnly); Assert.Equal(0, calls);
        Assert.Equal(0, stream.Reads + stream.Writes + stream.Accesses); Assert.False(stream.Closed);
        if (route == "write" && stage == 0) Assert.Equal("utf8Xml", Assert.Throws<ArgumentNullException>(() => S.Serialize(utf8Xml: null!, value: null, options: null!, typeInfo: (XmlTypeInfo)null!)).ParamName);
        if (route == "read" && stage == 0) Assert.Equal("xml", Assert.Throws<ArgumentNullException>(() => S.Deserialize(xml: (Stream)null!, options: null!, typeInfo: (XmlTypeInfo)null!)).ParamName);
    }

    [Fact]
    public void All_new_routes_reuse_manual_recursive_contracts_with_exact_UTF8_output_and_borrowed_streams()
    {
        var options = new XmlSerializerOptions { IgnoreNullValues = true, WriteIndented = true, TypeInfoResolver = new Resolver(_ => throw new Exception("root rediscovery")) };
        var info = Definition(ns: "urn:manual"); var value = new Node { Value = "é😀<&\r\n", Next = new Node { Value = "child" } };
        string xml = S.Serialize(value, options, info); byte[] bytes = S.SerializeToUtf8Bytes(value, options, info);
        Assert.Equal(Encoding.UTF8.GetBytes(xml), bytes); Assert.Equal((byte)'<', bytes[0]);
        using var output = new BorrowedStream([]); S.Serialize(output, value, options, info);
        Assert.Equal(bytes, output.Bytes); Assert.False(output.Closed); Assert.Equal(0, output.Seeks);
        using var input = new BorrowedStream(bytes); Check(S.Deserialize(input, options, info));
        Assert.False(input.Closed); Assert.True(input.Reads > 4); Assert.Equal(0, input.Seeks);
        byte[] before = bytes.ToArray(); Check(S.Deserialize(bytes.AsSpan(), options, info)); Assert.Equal(before, bytes);
        void Check(object? raw) { var result = Assert.IsType<Node>(raw); Assert.Equal(value.Value, result.Value); Assert.Equal("child", result.Next!.Value); }
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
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
                Assert.Equal(CoreXmlNodeType.Element, historical.MoveToContent());
                Assert.Equal(value, historical.ReadElementContentAsString());
                Assert.False(historical.Read());
            }
            Assert.False(historicalInput.Closed);
            using var rejected = new BorrowedStream(bytes);
            AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(rejected, options, info)), ParserErrorCode.UnsupportedEncoding);
            Assert.False(rejected.Closed);
            AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes.AsSpan(), options, info)), ParserErrorCode.UnsupportedEncoding);
            return;
        }
        using var stream = new BorrowedStream(bytes); Assert.Equal(value, S.Deserialize(stream, options, info));
        Assert.False(stream.Closed); Assert.Equal(value, S.Deserialize(bytes.AsSpan(), options, info));
    }

    [Theory]
    [InlineData("utf-8")][InlineData("utf-16")][InlineData("utf-16BE")]
    public void Default_stream_and_span_accept_supported_encoding_declarations(string declaration)
    {
        Encoding encoding = declaration switch { "utf-16" => Encoding.Unicode, "utf-16BE" => Encoding.BigEndianUnicode, _ => Encoding.UTF8 };
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes($"<?xml version='1.0' encoding='{declaration}'?><r>éΩ😀</r>")).ToArray();
        var info = new XmlTypeInfo(typeof(string), "r", null, []); var options = new XmlSerializerOptions();
        using var stream = new BorrowedStream(bytes);
        Assert.Equal("éΩ😀", S.Deserialize(stream, options, info));
        Assert.False(stream.Closed); Assert.Equal(0, stream.Seeks);
        Assert.Equal("éΩ😀", S.Deserialize(bytes.AsSpan(), options, info));
    }

    [Fact]
    public void Default_stream_and_span_reject_unsupported_Latin1_declaration()
    {
        byte[] bytes = Encoding.Latin1.GetBytes("<?xml version='1.0' encoding='iso-8859-1'?><r>é</r>");
        var info = new XmlTypeInfo(typeof(string), "r", null, []); var options = new XmlSerializerOptions();
        using var stream = new BorrowedStream(bytes);
        AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(stream, options, info)), ParserErrorCode.UnsupportedEncoding);
        Assert.False(stream.Closed); Assert.Equal(0, stream.Seeks);
        AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes.AsSpan(), options, info)), ParserErrorCode.UnsupportedEncoding);
    }

    [Fact]
    public void Stack_allocated_span_is_consumed_without_escape_and_default_span_is_empty_XML_not_null()
    {
        ReadOnlySpan<byte> bytes = stackalloc byte[] { 60, 114, 47, 62 }; var info = Definition();
        Assert.NotNull(S.Deserialize(bytes, new XmlSerializerOptions(), info));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<byte>), new XmlSerializerOptions(), info));
    }

    [Theory]
    [InlineData("<r><missing><deeper/></missing></r>", false, 2, 4096, 1024, "depth")]
    [InlineData("<r>123456789</r>", false, 64, 8, 1024, "MaxCharactersInDocument")]
    [InlineData("<!DOCTYPE r [<!ENTITY e '123456'>]><r>&e;</r>", true, 64, 4096, 2, "MaxCharactersFromEntities")]
    [InlineData("<!DOCTYPE r [<!ENTITY e 'ok'>]><r>&e;</r>", false, 64, 4096, 1024, "DTD")]
    [InlineData("<!DOCTYPE r SYSTEM 'urn:blocked'><r/>", true, 64, 4096, 1024, "")]
    [InlineData("<!DOCTYPE r [<!ENTITY e SYSTEM 'urn:blocked'>]><r>&e;</r>", true, 64, 4096, 1024, "")]
    public void Both_input_routes_enforce_existing_reader_limits_and_external_denial(string xml, bool dtd, int depth, int document, int entities, string message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml); var options = new XmlSerializerOptions { AllowDtd = dtd, MaxDepth = depth, MaxCharactersInDocument = document, MaxCharactersFromEntities = entities };
        // Only the depth row binds an object: other rows must not fail just because objects reject text.
        var info = Definition(); var scalar = new XmlTypeInfo(typeof(string), "r", null, []); using var stream = new BorrowedStream(bytes);
        Action readStream = message == "depth" ? () => S.Deserialize(stream, options, info) : () => S.Deserialize(stream, options, scalar);
        Action readSpan = message == "depth" ? () => S.Deserialize(bytes.AsSpan(), options, info) : () => S.Deserialize(bytes.AsSpan(), options, scalar);
        var first = Assert.Throws<XmlProcessingException>(readStream); Assert.False(stream.Closed);
        var second = Assert.Throws<XmlProcessingException>(readSpan);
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
            if (message == "depth") { Assert.NotNull(S.Deserialize(control, relaxed, info)); Assert.NotNull(S.Deserialize(bytes.AsSpan(), relaxed, info)); }
            else { string expected = message == "MaxCharactersInDocument" ? "123456789" : message == "MaxCharactersFromEntities" ? "123456" : "ok"; Assert.Equal(expected, S.Deserialize(control, relaxed, scalar)); Assert.Equal(expected, S.Deserialize(bytes.AsSpan(), relaxed, scalar)); }
            Assert.False(control.Closed);
        }
    }

    [Theory]
    [InlineData("<wrong/>")] [InlineData("<r/>\u0001")] [InlineData("<r/><r/>")] [InlineData("<r>")]
    public void Rejected_documents_do_not_take_ownership_or_become_successful_prefixes(string xml)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml); using var stream = new BorrowedStream(bytes); var info = Definition(); var options = new XmlSerializerOptions();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(stream, options, info)); Assert.False(stream.Closed);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes.AsSpan(), options, info));
    }

    [Fact]
    public void Reader_accepts_internal_DTD_but_invalid_UTF8_still_fails_without_a_decoding_retry()
    {
        var info = new XmlTypeInfo(typeof(string), "r", null, []); var options = new XmlSerializerOptions { AllowDtd = true };
        byte[] valid = Encoding.UTF8.GetBytes("<!DOCTYPE r [<!ENTITY e 'ok'>]><r>&e;</r>");
        using var input = new BorrowedStream(valid); Assert.Equal("ok", S.Deserialize(input, options, info)); Assert.Equal("ok", S.Deserialize(valid.AsSpan(), options, info));
        byte[] invalid = [60, 114, 62, 0xc0, 0xaf, 60, 47, 114, 62]; using var bad = new BorrowedStream(invalid);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(bad, options, info)); Assert.False(bad.Closed);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(invalid.AsSpan(), options, info));
    }

    [Fact]
    public void User_and_transport_failures_leave_borrowed_streams_open_with_no_output_rollback()
    {
        var fault = new ApplicationException("getter"); var info = new XmlTypeInfo(typeof(Node), "r", () => new Node(), [
            new XmlPropertyInfo("first", typeof(string), _ => new string('x', 10000), null),
            new XmlPropertyInfo("bad", typeof(string), _ => throw fault, null)]);
        using var output = new BorrowedStream([]); Assert.Same(fault, Assert.Throws<ApplicationException>(() => S.Serialize(output, new Node(), new XmlSerializerOptions(), info)));
        Assert.False(output.Closed); Assert.NotEmpty(output.Bytes);
        using var failedRead = new BorrowedStream("<r/>"u8.ToArray()) { FailReads = true };
        var readError = Xunit.Record.Exception(() => S.Deserialize(failedRead, new XmlSerializerOptions(), Definition()));
        Assert.True(readError is IOException or XmlException); Assert.True(failedRead.Reads > 0); Assert.False(failedRead.Closed);
        using var failedWrite = new BorrowedStream([]) { FailWrites = true };
        Assert.Throws<IOException>(() => S.Serialize(failedWrite, new Node(), new XmlSerializerOptions(), Definition()));
        Assert.True(failedWrite.Writes > 0); Assert.False(failedWrite.Closed);
    }

    [Fact]
    public void Parallel_manual_definitions_share_options_without_inserting_a_root_override_in_the_cache()
    {
        int resolutions = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { Interlocked.Increment(ref resolutions); return null; }) };
        var a = Definition(root: "a"); var b = Definition(root: "b");
        var prior = Assert.Throws<NotSupportedException>(() => S.Serialize(new Node(), options));
        Parallel.For(0, 32, i => {
            var info = i % 2 == 0 ? a : b; var value = new Node { Value = i.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            byte[] bytes = S.SerializeToUtf8Bytes(value, options, info); using var stream = new BorrowedStream(bytes);
            Assert.Equal(value.Value, Assert.IsType<Node>(S.Deserialize(stream, options, info)).Value); Assert.Equal(value.Value, Assert.IsType<Node>(S.Deserialize(bytes.AsSpan(), options, info)).Value);
        });
        Assert.Same(prior, Assert.Throws<NotSupportedException>(() => S.Serialize(new Node(), options))); Assert.Equal(1, resolutions);
    }

    [Theory]
    [InlineData("void")] [InlineData("open")] [InlineData("parameter")] [InlineData("byref")] [InlineData("pointer")] [InlineData("byreflike")]
    public void Unsupported_metadata_root_is_rejected_before_io_or_prepare_on_all_four_routes(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "parameter" => typeof(List<>).GetGenericArguments()[0], "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), _ => typeof(Span<int>) };
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; return null; }) };
        var info = new XmlTypeInfo(type, "bad", () => { calls++; return new Node(); }, []);
        using var input = new BorrowedStream("<bad xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>"u8.ToArray());
        using var output = new BorrowedStream([]);
        Assert.Contains("XML metadata root", Assert.Throws<NotSupportedException>(() => S.SerializeToUtf8Bytes(null, options, info)).Message);
        Assert.Contains("XML metadata root", Assert.Throws<NotSupportedException>(() => S.Serialize(output, null, options, info)).Message);
        Assert.Contains("XML metadata root", Assert.Throws<NotSupportedException>(() => S.Deserialize(input, options, info)).Message);
        Assert.Contains("XML metadata root", Assert.Throws<NotSupportedException>(() => S.Deserialize("<badxml"u8, options, info)).Message);
        Assert.False(options.IsReadOnly); Assert.Equal(0, calls);
        Assert.Equal(0, input.Reads + input.Writes + input.Accesses + output.Reads + output.Writes + output.Accesses);
        Assert.False(input.Closed); Assert.False(output.Closed);
    }

    [Fact]
    public void Wrong_implicit_metadata_writes_reject_values_at_runtime_and_nullability_remains_native()
    {
        var wrong = new XmlTypeInfo<string>("wrong", null, []);
        using var output = new BorrowedStream([]);
        Assert.Throws<ArgumentException>(() => S.SerializeToUtf8Bytes(new Node(), new XmlSerializerOptions(), wrong));
        Assert.Throws<ArgumentException>(() => S.Serialize(output, new Node(), new XmlSerializerOptions(), wrong)); Assert.False(output.Closed);
        var number = new XmlTypeInfo(typeof(int), "n", null, []);
        Assert.Throws<InvalidOperationException>(() => S.SerializeToUtf8Bytes(null, new XmlSerializerOptions(), number));
        var nullable = new XmlTypeInfo(typeof(int?), "n", null, []); var options = new XmlSerializerOptions();
        byte[] nil = S.SerializeToUtf8Bytes(null, options, nullable); using var input = new BorrowedStream(nil);
        Assert.Null(S.Deserialize(input, options, nullable)); Assert.Null(S.Deserialize(nil.AsSpan(), options, nullable)); Assert.False(input.Closed);
        byte[] boxed = S.SerializeToUtf8Bytes((object?)(int?)4, options, nullable);
        Assert.Equal(4, S.Deserialize(boxed.AsSpan(), options, nullable));
        using var boxedInput = new BorrowedStream(boxed); Assert.Equal(4, S.Deserialize(boxedInput, options, nullable)); Assert.False(boxedInput.Closed);
    }

    // Native exception type/text is retired; these are owned parser reasons.
    private static void AssertOwnedFailure(XmlProcessingException error, ParserErrorCode code)
    {
        var cause = Assert.IsType<ParserFailure>(error.InnerException);
        Assert.Equal(code, cause.Code);
        string expected = code switch {
            ParserErrorCode.DocumentLimit => "XML document character limit exceeded.",
            ParserErrorCode.EntityLimit => "XML expanded entity character limit exceeded.",
            ParserErrorCode.ElementNestingLimit => "XML element nesting limit exceeded.",
            ParserErrorCode.DtdProhibited => "DTD processing is prohibited.",
            ParserErrorCode.ExternalResource => "External XML entities and DTDs are not permitted.",
            ParserErrorCode.UnsupportedEncoding => "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.",
            _ => throw new ArgumentOutOfRangeException(nameof(code))
        };
        Assert.Equal(expected, cause.RawMessage);
        Assert.Equal(new XmlProcessingException(expected, null, cause.LineNumber, cause.LinePosition).Message, error.Message);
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
