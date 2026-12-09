using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class WriterPrimaryFailureTests
{
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public void Stream_routes_preserve_primary_and_normal_cleanup_failures(int route)
    {
        foreach (bool failOperation in new[] { false, true })
        foreach (int cleanup in new[] { 0, 1, 2 })
        {
            var primary = new ApplicationException("converter primary");
            var secondary = new IOException("sink cleanup");
            var converter = new Converter(failOperation ? primary : null);
            var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            var info = new XmlTypeInfo<Payload>("r", null, []);
            var context = new Context(options);
            using var sink = new Sink(cleanup, secondary);
            var observed = Xunit.Record.Exception(() => Write(route, sink, options, info, context));
            // A physical write can fail inside WriteString before the converter throws.
            if (cleanup == 1) Assert.Same(secondary, observed);
            else if (failOperation)
            {
                Assert.Same(primary, observed);
                Assert.Contains(nameof(ThrowPrimary), observed!.StackTrace);
            }
            else if (cleanup != 0) Assert.Same(secondary, observed);
            else
            {
                Assert.Null(observed);
                string root = route is 2 or 3 ? "r" : "Payload";
                Assert.Equal(Encoding.UTF8.GetBytes($"<{root}>value</{root}>"), sink.ToArray());
            }
            Assert.Equal(1, converter.Writes);
            Assert.True(options.IsReadOnly);
            Assert.Equal(0, context.Resolutions);
            Assert.True(sink.CanWrite); Assert.False(sink.Disposed);
            Assert.Equal(cleanup == 0 ? 0 : 1, sink.Failures);
            Assert.Equal(cleanup == 1 ? 1 : 3, sink.Writes); // Single-span <root>, value, </root>.
            Assert.Equal(cleanup == 1 ? 0 : 1, sink.Flushes);
            string selectedRoot = route is 2 or 3 ? "r" : "Payload";
            Assert.Equal(cleanup == 1 ? "" : $"<{selectedRoot}>value</{selectedRoot}>", Encoding.UTF8.GetString(sink.ToArray()));
        }
    }

    [Theory]
    [InlineData("getter")] [InlineData("callback")]
    [InlineData("characters")] [InlineData("depth")]
    public void Other_primary_failures_are_not_replaced_by_cleanup(string scenario)
    {
        foreach (int cleanup in new[] { 1, 2 })
        {
            var primary = new ApplicationException("model primary");
            var secondary = new IOException("secondary cleanup");
            var options = new XmlSerializerOptions { MaxDepth = string.Equals(scenario, "depth", StringComparison.Ordinal) ? 1 : 64 };
            var info = new XmlTypeInfo(typeof(Payload), "r", null, [
                new XmlPropertyInfo("first", typeof(string), _ => "ok", null),
                new XmlPropertyInfo("bad", typeof(string), _ =>
                {
                    if (string.Equals(scenario, "getter", StringComparison.Ordinal)) ThrowPrimary(primary);
                    return string.Equals(scenario, "characters", StringComparison.Ordinal) ? "\ud800" : "value";
                }, null)], "", string.Equals(scenario, "callback", StringComparison.Ordinal) ? _ => ThrowPrimary(primary) : null, null, null, null);
            using var sink = new Sink(cleanup, secondary);
            var observed = Xunit.Record.Exception(() => S.Serialize(sink, new Payload(), options, info));
            bool earlyTransport = cleanup == 1 && (scenario is "getter" or "characters");
            if (earlyTransport) Assert.Same(secondary, observed);
            else if (scenario is "getter" or "callback")
            {
                Assert.Same(primary, observed);
                Assert.Contains(nameof(ThrowPrimary), observed!.StackTrace);
            }
            else if (string.Equals(scenario, "characters", StringComparison.Ordinal)) Assert.IsType<ArgumentException>(observed);
            else Assert.IsType<XmlProcessingException>(observed);
            bool terminalCharacters = string.Equals(scenario, "characters", StringComparison.Ordinal) && cleanup == 2;
            Assert.Equal(terminalCharacters ? 0 : 1, sink.Failures);
            Assert.Equal(earlyTransport || cleanup == 1 || terminalCharacters ? 0 : 1, sink.Flushes);
            Assert.Equal(cleanup == 1 ? 1 : scenario is "callback" or "depth" ? 1 : string.Equals(scenario, "characters", StringComparison.Ordinal) ? 4 : 5, sink.Writes);
            Assert.Equal(cleanup == 1 ? "" : scenario switch
            {
                "callback" or "depth" => "<r />",
                "characters" => "<r><first>ok</first>",
                _ => "<r><first>ok</first></r>"
            }, Encoding.UTF8.GetString(sink.ToArray()));
            Assert.False(sink.Disposed); Assert.True(sink.CanWrite);
        }
    }

    [Fact]
    public void Owned_string_and_byte_facades_complete_output_or_preserve_primary()
    {
        foreach (int route in Enumerable.Range(0, 6))
        foreach (bool bytes in new[] { false, true })
        foreach (bool fail in new[] { false, true })
        {
            var primary = new ApplicationException("owned output primary");
            var converter = new Converter(fail ? primary : null);
            var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            var info = new XmlTypeInfo<Payload>("r", null, []);
            var context = new Context(options);
            string? output = null;
            var observed = Xunit.Record.Exception(() => output = bytes
                ? Encoding.UTF8.GetString(Bytes(route, options, info, context))
                : Text(route, options, info, context));
            if (fail) Assert.Same(primary, observed);
            else
            {
                Assert.Null(observed);
                string root = route is 2 or 3 ? "r" : "Payload";
                Assert.Equal($"<{root}>value</{root}>", output);
            }
            Assert.Equal(1, converter.Writes);
            Assert.True(options.IsReadOnly); Assert.Equal(0, context.Resolutions);
        }
    }

    private static void Write(int route, Stream sink, XmlSerializerOptions options, XmlTypeInfo<Payload> info, Context context)
    {
        switch (route)
        {
            case 0: S.Serialize(sink, new Payload(), options); break;
            case 1: S.Serialize(sink, new Payload(), typeof(Payload), options); break;
            case 2: S.Serialize(sink, new Payload(), options, info); break;
            case 3: S.Serialize(sink, new Payload(), options, (XmlTypeInfo)info); break;
            case 4: S.Serialize(sink, new Payload(), context); break;
            default: S.Serialize(sink, new Payload(), typeof(Payload), context); break;
        }
    }

    private static string Text(int route, XmlSerializerOptions options, XmlTypeInfo<Payload> info, Context context) => route switch
    {
        0 => S.Serialize(new Payload(), options),
        1 => S.Serialize(new Payload(), typeof(Payload), options),
        2 => S.Serialize(new Payload(), options, info),
        3 => S.Serialize(new Payload(), options, (XmlTypeInfo)info),
        4 => S.Serialize(new Payload(), context),
        _ => S.Serialize(new Payload(), typeof(Payload), context)
    };

    private static byte[] Bytes(int route, XmlSerializerOptions options, XmlTypeInfo<Payload> info, Context context) => route switch
    {
        0 => S.SerializeToUtf8Bytes(new Payload(), options),
        1 => S.SerializeToUtf8Bytes(new Payload(), typeof(Payload), options),
        2 => S.SerializeToUtf8Bytes(new Payload(), options, info),
        3 => S.SerializeToUtf8Bytes(new Payload(), options, (XmlTypeInfo)info),
        4 => S.SerializeToUtf8Bytes(new Payload(), context),
        _ => S.SerializeToUtf8Bytes(new Payload(), typeof(Payload), context)
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowPrimary(Exception failure) => throw failure;
    private sealed class Payload;
    private sealed class Converter(Exception? failure) : XmlConverter<Payload>
    {
        internal int Writes;
        public override Payload Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Payload value, XmlSerializerOptions options)
        {
            Writes++; writer.WriteString("value");
            if (failure is not null) ThrowPrimary(failure);
        }
    }
    private sealed class Context(XmlSerializerOptions options) : XmlSerializerContext(options)
    {
        internal int Resolutions;
        public override XmlTypeInfo? GetTypeInfo(Type type) { Resolutions++; return null; }
    }
    private sealed class Sink(int cleanup, Exception failure) : MemoryStream
    {
        internal int Writes, Flushes, Failures;
        internal bool Disposed;
        public override void Write(byte[] buffer, int offset, int count)
        {
            Writes++;
            if (cleanup == 1) { Failures++; throw failure; }
            base.Write(buffer, offset, count);
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            // Count the actual owned transport call once, without MemoryStream redispatch.
            Writes++;
            if (cleanup == 1) { Failures++; throw failure; }
            byte[] bytes = buffer.ToArray();
            base.Write(bytes, 0, bytes.Length);
        }
        public override void Flush()
        {
            Flushes++;
            if (cleanup == 2) { Failures++; throw failure; }
            base.Flush();
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
