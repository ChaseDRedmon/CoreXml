using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Xml;
using System.Xml;
using Kind = System.Text.Xml.Utf8XmlReader.TokenKind;
using Token = System.Text.Xml.Utf8XmlReader.Token;

namespace P4Performance;

// Separate incremental validating consumer, not a materialized BDN operation.
// The external Linux runner observes each direct child's process-lifetime peak RSS.
internal static class TokenPeakMemoryProbe
{
    private const string Profile = "process-fresh-incremental-token-read-v1";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";

    private static NamespaceTokenBench Fixture(string size) => new()
    {
        Items = size switch
        {
            "40000" => 40000,
            "100000" => 100000,
            _ => throw new ArgumentException("Use 40000 or 100000 items.")
        }
    };

    private static byte[] PrepareWire(NamespaceTokenBench fixture)
    {
        byte[] wire = fixture.CreateWire();
        var pin = fixture.FixturePin();
        if (wire.Length != pin.Bytes || !string.Equals(Convert.ToHexString(SHA256.HashData(wire)), pin.WireSha256, StringComparison.Ordinal) ||
!string.Equals(NamespaceTokenBench.EventHash(fixture.ExpectedEvents()), pin.EventSha256, StringComparison.Ordinal))
            throw new InvalidOperationException("Incremental token fixture identity mismatch.");
        return wire;
    }

    internal static void Prepare(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("--token-peak-prepare requires <items> <new-file>.");
        byte[] wire = PrepareWire(Fixture(args[0]));
        using var output = new FileStream(args[1], FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(wire);
    }

    internal static void Verify(string[] args)
    {
        if (args.Length != 0) throw new ArgumentException("--token-peak-verify takes no additional arguments.");
        foreach (string size in new[] { "40000", "100000" })
        {
            var fixture = Fixture(size);
            byte[] wire = PrepareWire(fixture);
            foreach (bool native in new[] { true, false })
            {
                using var stream = new MemoryStream(wire, writable: false);
                Validate(fixture, stream, native);
            }
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(wire)), fixture.FixturePin().WireSha256, StringComparison.Ordinal))
                throw new InvalidOperationException("Incremental token input changed.");
        }
        Console.WriteLine("TOKEN-PEAK-VERIFY: 4/4 incremental fixture routes passed (no peak measurements).");
    }

    internal static void Run(string[] args)
    {
        if (args.Length != 3 || args[1] is not ("native" or "public"))
            throw new ArgumentException("--token-peak requires <items> <native|public> <pinned-file>.");
        var fixture = Fixture(args[0]);
        var pin = fixture.FixturePin();
        int events;
        using (var stream = new FileStream(args[2], FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 4096, options: FileOptions.SequentialScan))
            events = Validate(fixture, stream, string.Equals(args[1], "native", StringComparison.Ordinal));

        // The runner pins actual file bytes before and after; do not construct or hash
        // the whole document or expected-event array inside the observed child.
        var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic &&
            a.GetName().Name is "System.Text.Xml" or "System.Text.Xml.Benchmarks" or "System.Private.Xml")
            .Select(a => new { Name = a.GetName().Name, Path = a.Location, Mvid = a.ManifestModule.ModuleVersionId }).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Profile, ProcessId = Environment.ProcessId, Route = args[1], fixture.Items,
            WireBytes = pin.Bytes, ExpectedWireSha256 = pin.WireSha256, ExpectedEventSha256 = pin.EventSha256,
            Events = events, Valid = true, Eof = true, BorrowedReadOnly = true,
            Framework = RuntimeInformation.FrameworkDescription, OS = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(), ServerGC = GCSettings.IsServerGC,
            AssembliesAfterOperation = assemblies
        }));
    }

    private static int Validate(NamespaceTokenBench fixture, Stream stream, bool native)
    {
        var pin = fixture.FixturePin();
        if (stream.Position != 0 || stream.Length != pin.Bytes || stream.CanWrite)
            throw new InvalidOperationException("Incremental read carrier mismatch.");
        using var expected = fixture.ExpectedEvents().GetEnumerator();
        int count = 0;
        void Match(Token token)
        {
            if (!expected.MoveNext() || !expected.Current.Equals(token))
                throw new InvalidOperationException("Incremental ordered token mismatch at event " + count);
            count++;
        }

        if (native)
        {
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = true,
                IgnoreWhitespace = false, CloseInput = false, ConformanceLevel = ConformanceLevel.Document,
                MaxCharactersInDocument = 67108864
            });
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        var start = NamespaceTokenBench.Event(Kind.StartElement, reader.Name, "", reader.NamespaceURI);
                        Match(start);
                        bool empty = reader.IsEmptyElement;
                        if (reader.MoveToFirstAttribute())
                        {
                            do { Match(NamespaceTokenBench.Event(string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal) ? Kind.NamespaceDeclaration : Kind.Attribute,
                                reader.Name, reader.Value, reader.NamespaceURI)); } while (reader.MoveToNextAttribute());
                            reader.MoveToElement();
                        }
                        if (empty) Match(NamespaceTokenBench.Event(Kind.EndElement, start.Name, "", start.NamespaceUri));
                        break;
                    case XmlNodeType.EndElement: Match(NamespaceTokenBench.Event(Kind.EndElement, reader.Name, "", reader.NamespaceURI)); break;
                    case XmlNodeType.Text: Match(NamespaceTokenBench.Event(Kind.Text, "", reader.Value, "")); break;
                    default: throw new InvalidOperationException("Unexpected native node: " + reader.NodeType);
                }
            }
            if (!reader.EOF) throw new InvalidOperationException("Incremental native reader did not reach EOF.");
        }
        else
        {
            using var reader = new Utf8XmlStreamReader(stream, bufferSize: 4096, namespaceAware: true);
            while (reader.Read() is { } batch)
                foreach (var token in batch) Match(token);
            if (reader.BytesProcessed != pin.Bytes || reader.CompletedReadBytes != (ulong)pin.Bytes)
                throw new InvalidOperationException("Incremental public reader did not complete the document.");
        }
        // No prior event array or batch is retained by the consumer.
        if (expected.MoveNext() || count != pin.Events || !stream.CanRead || !stream.CanSeek || stream.CanWrite ||
            stream.Position != pin.Bytes || stream.Length != pin.Bytes)
            throw new InvalidOperationException("Incremental event completion/borrowed ownership mismatch.");
        return count;
    }
}
