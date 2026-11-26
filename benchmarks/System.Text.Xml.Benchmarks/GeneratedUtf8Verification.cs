using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Xml;
using Serializer = System.Text.Xml.XmlSerializer;

// Fixed fixture only. Capture buffers below belong to the verifier, not the generated handler.
internal static class GeneratedUtf8Verification
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static void Run(string[] args)
    {
        if (args.Length != 0) throw new ArgumentException("Use --verify-generated-utf8 without options.");
        var options = new XmlSerializerOptions { TypeInfoResolver = WriteCostContext.Default };
        options.MakeReadOnly();
        (string Name, WriteCostSample Value, string Token, string Native)[] cases = [
            ("unicode-escaping", new() { Id = -42, Name = "Ω😀 <&> \"'\r\n\t", Enabled = true },
                "<WriteCostSample><Id>-42</Id><Name>Ω😀 &lt;&amp;&gt; \"'&#xD;\n\t</Name><Enabled>true</Enabled></WriteCostSample>",
                "<WriteCostSample><Id>-42</Id><Name>Ω😀 &lt;&amp;&gt; \"'&#xD;\n\t</Name><Enabled>true</Enabled></WriteCostSample>"),
            ("minimum-empty", new() { Id = int.MinValue, Name = "", Enabled = false },
                "<WriteCostSample><Id>-2147483648</Id><Name></Name><Enabled>false</Enabled></WriteCostSample>",
                "<WriteCostSample><Id>-2147483648</Id><Name></Name><Enabled>false</Enabled></WriteCostSample>"),
            ("maximum-null", new() { Id = int.MaxValue, Name = null!, Enabled = true },
                "<WriteCostSample><Id>2147483647</Id><Name xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/><Enabled>true</Enabled></WriteCostSample>",
                "<WriteCostSample><Id>2147483647</Id><Name xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><Enabled>true</Enabled></WriteCostSample>")
        ];
        var reports = new List<object>();
        foreach (var c in cases)
        {
            var sink = new ProbeSink(4096);
            byte[] prefix = [0x50, 0x52, 0x45];
            sink.Append(prefix);
            GeneratedWriteCostHandler.WriteUtf8(sink, c.Value);
            Require(sink.Bytes.AsSpan(0, prefix.Length).SequenceEqual(prefix), c.Name + ": prefix");
            byte[] token = sink.Bytes[prefix.Length..];
            // Continued writes are observable evidence that the borrowed sink remains usable.
            sink.Append([0x21]);
            Require(sink.Bytes[^1] == 0x21 && !sink.Disposed, c.Name + ": borrowed sink");
            using var stream = new MemoryStream();
            Serializer.Serialize(stream, c.Value, options);
            Require(stream.CanWrite, c.Name + ": borrowed stream");
            byte[] native = stream.ToArray();
            Require(token.AsSpan().SequenceEqual(Utf8.GetBytes(c.Token)), c.Name + ": token literal");
            Require(native.AsSpan().SequenceEqual(Utf8.GetBytes(c.Native)), c.Name + ": native literal");
            Require(!token.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) &&
                !native.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }), c.Name + ": BOM");
            Require(Events(token).SequenceEqual(Events(native)), c.Name + ": reader events");
            using var input = new MemoryStream(token);
            var actual = Serializer.Deserialize<WriteCostSample>(input, options);
            Require(actual is not null && actual.Id == c.Value.Id && actual.Name == c.Value.Name &&
                actual.Enabled == c.Value.Enabled, c.Name + ": generated metadata roundtrip");
            bool equal = token.AsSpan().SequenceEqual(native);
            reports.Add(new { c.Name, Token = Describe(token), Native = Describe(native), ByteEqual = equal,
                LiteralVerified = true, ReaderEventsVerified = true, GeneratedMetadataValuesVerified = true,
                Comparison = equal ? "verified-byte-equal" : "semantic-only-between-paths",
                BorrowedSinkPrefixVerified = true });
        }
        // A hard bounded sink fails after some output. No fallback/retry is allowed to hide its exception.
        var bounded = new ProbeSink(32);
        bool failed = false;
        try { GeneratedWriteCostHandler.WriteUtf8(bounded, cases[0].Value); }
        catch (SinkLimitException) { failed = true; }
        Require(failed && bounded.Bytes.Length > 0 && bounded.Bytes.Length <= 32 && !bounded.Disposed,
            "bounded sink failure propagation");
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
            Profile = "fixed-generated-utf8-verification-v1", VerifyOnly = true, Cases = reports,
            BoundedSink = new { Exception = nameof(SinkLimitException), Propagated = failed,
                PartialOutput = Describe(bounded.Bytes), bounded.MaxSizeHint, Borrowed = !bounded.Disposed },
            Limits = "Fixed non-null WriteCostSample and frozen default generated metadata only. No timings, rewriting, fallback, general parity or AOT claim. Sink failure checks propagation and partial effects, not allocation bounds or proof against whole-document buffering; inspect emitted handler source separately."
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    private static object Describe(byte[] bytes) => new {
        Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes))
    };

    private static void Require(bool valid, string label)
    {
        if (!valid) throw new InvalidOperationException("Generated UTF8 verification: " + label);
    }

    // Expand self-closing elements into start/end events without rewriting either byte output.
    private static string[] Events(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = false
        });
        var events = new List<string>();
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                string name = reader.LocalName, ns = reader.NamespaceURI;
                bool empty = reader.IsEmptyElement;
                events.Add("start:" + ns + ":" + name);
                var attributes = new List<string>();
                while (reader.MoveToNextAttribute())
                    attributes.Add(reader.NamespaceURI + ":" + reader.LocalName + "=" + reader.Value);
                events.AddRange(attributes.Order(StringComparer.Ordinal));
                reader.MoveToElement();
                if (empty) events.Add("end:" + ns + ":" + name);
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
                events.Add("end:" + reader.NamespaceURI + ":" + reader.LocalName);
            else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                events.Add("text:" + reader.Value);
            else throw new InvalidOperationException("Unexpected XML event: " + reader.NodeType);
        }
        return events.ToArray();
    }

    private sealed class SinkLimitException : Exception;

    private sealed class ProbeSink(int capacity) : IBufferWriter<byte>, IDisposable
    {
        private readonly byte[] buffer = new byte[capacity];
        private int count;
        public bool Disposed { get; private set; }
        public int MaxSizeHint { get; private set; }
        public byte[] Bytes => buffer[..count];
        public void Dispose() => Disposed = true;
        public void Advance(int length)
        {
            if (Disposed || length < 0 || length > buffer.Length - count) throw new SinkLimitException();
            count += length;
        }
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            MaxSizeHint = Math.Max(MaxSizeHint, sizeHint);
            if (Disposed || sizeHint < 0 || Math.Max(1, sizeHint) > buffer.Length - count)
                throw new SinkLimitException();
            return buffer.AsMemory(count);
        }
        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
        public void Append(byte[] bytes) { bytes.CopyTo(GetSpan(bytes.Length)); Advance(bytes.Length); }
    }
}
