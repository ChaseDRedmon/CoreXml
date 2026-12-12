using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Linq.Expressions;
using System.Net.Http.Headers;
using System.Net.Http.Xml;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Healthcare.Contracts.Fhir;
using System.Text.Xml.Serialization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string operation = args[0];
string charset = args[1];
string mode = args[2];
int size = int.Parse(args[3], CultureInfo.InvariantCulture);
bool core = operation.StartsWith("core-", StringComparison.Ordinal);
bool write = operation.StartsWith("write-", StringComparison.Ordinal);
bool decoderOnly = operation == "decoder";
bool chunked = operation.EndsWith("-chunked", StringComparison.Ordinal);
bool enumerate = operation.StartsWith("enumerate-", StringComparison.Ordinal);
bool directory = mode.StartsWith("directory", StringComparison.Ordinal);
bool generated = mode.EndsWith("generated", StringComparison.Ordinal);
bool optional = charset is "windows-1252" or "iso-8859-1";

// #597 and #596 need process-wide registration. Use the same precondition
// on both sides. Separate tests exercise the production local provider.
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var codec = Encoding.GetEncoding(charset, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
var header = new MediaTypeHeaderValue("application/xml") { CharSet = charset };
var options = new XmlSerializerOptions
{
    AllowLatin1AndWindows1252 = core && optional,
    DefaultIgnoreCondition = directory ? XmlIgnoreCondition.WhenWritingNull : XmlIgnoreCondition.Never
};
using var process = Process.GetCurrentProcess();
Console.Error.WriteLine($"{Environment.Version} {Environment.ProcessorCount} {operation} {charset} {mode} {size}");
foreach (var assembly in new[] { typeof(XmlContent).Assembly, typeof(XmlSerializer).Assembly,
    typeof(FhirBundle).Assembly, typeof(Inputs).Assembly })
    Console.Error.WriteLine($"{assembly.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location)))}");

if (directory)
{
    var bundle = FhirDirectoryFixtures.CreateDirectoryBundle(size);
    var context = FhirDirectoryXmlContext.Default;
    Run(bundle, context, XmlSerializer.Serialize(bundle, context));
}
else
{
    var sample = new Sample();
    string item = charset switch { "us-ascii" => "Clinic", "windows-1252" => "René – €", _ => "René" };
    string declaration = core && optional ? $"<?xml version='1.0' encoding='{charset}'?>" : "";
    int overhead = codec.GetByteCount(declaration + "<List></List>");
    int entries = size / 512;
    int unit = codec.GetByteCount("x");
    int element = codec.GetByteCount("<Item></Item>");
    bool uniform = operation is "bounded-chunked" or "decoder" || core;
    int padding = uniform ? ((size - overhead) / entries - element - codec.GetByteCount(item)) / unit : 128;
    var xml = new StringBuilder("<List>");
    for (int i = 0; i < (uniform ? entries - 1 : entries); i++)
    {
        string value = item + new string('x', padding);
        sample.Items.Add(value);
        xml.Append("<Item>").Append(value).Append("</Item>");
    }
    int missing = size - codec.GetByteCount(declaration + xml + "<Item></Item></List>");
    string last = new('y', missing / unit);
    sample.Items.Add(last);
    xml.Append("<Item>").Append(last).Append("</Item></List>");
    if (codec.GetByteCount(declaration + xml) != size) throw new InvalidDataException("Unexpected wire size.");
    Run(sample, generated && core && optional ? new Inputs(new XmlSerializerOptions(options)) : Inputs.Default,
        xml.ToString(), declaration);
}

void Run<T>(T model, XmlSerializerContext context, string xml, string declaration = "") where T : class
{
    byte[] preamble = charset == "utf-16" || (core && charset is "utf-16le" or "utf-16be") ? codec.GetPreamble() : [];
    byte[] wire = [.. preamble, .. codec.GetBytes(declaration + xml)];
    using var sink = new MemoryStream(wire.Length);
    byte[] expected = decoderOnly ? Encoding.UTF8.GetBytes(xml) : [];
    byte[] buffer = decoderOnly ? new byte[4096] : [];
    var adapt = decoderOnly && charset != "utf-8" ? Adapter() : null;
    long firstTicks = 0;
    int consumed = -1;

    async ValueTask Invoke(bool verify)
    {
        if (write)
        {
            sink.SetLength(0);
            using var output = generated ? XmlContent.Create(model, context, header) : XmlContent.Create(model, header, options);
            if (operation == "write-sync") output.CopyTo(sink, null, CancellationToken.None);
            else await output.CopyToAsync(sink);
            if (sink.Length != wire.Length || verify && !sink.GetBuffer().AsSpan(0, (int)sink.Length).SequenceEqual(wire))
                throw new InvalidDataException($"Wrong output size or bytes, {sink.Length} vs {wire.Length}.");
            return;
        }

        if (decoderOnly)
        {
            using var source = new Chunks(wire);
            using var decoded = adapt?.Invoke(source, codec);
            int total = 0;
            int count;
            while ((count = await (decoded ?? source).ReadAsync(buffer)) != 0)
            {
                if (verify && !buffer.AsSpan(0, count).SequenceEqual(expected.AsSpan(total, count)))
                    throw new InvalidDataException("Decoded bytes differ.");
                total += count;
            }
            if (verify) source.VerifyEnd();
            if (total != expected.Length) throw new InvalidDataException("Incomplete decode.");
            return;
        }

        T? result;
        if (core)
        {
            using var source = new Chunks(wire);
            if (operation == "core-stream")
                result = generated ? await XmlSerializer.DeserializeAsync<T>(source, context) :
                    await XmlSerializer.DeserializeAsync<T>(source, options);
            else
            {
                var reader = PipeReader.Create(source, new StreamPipeReaderOptions(leaveOpen: true));
                try
                {
                    result = generated ? await XmlSerializer.DeserializeAsync<T>(reader, context) :
                        await XmlSerializer.DeserializeAsync<T>(reader, options);
                }
                finally { await reader.CompleteAsync(); }
            }
            if (verify) source.VerifyEnd();
        }
        else
        {
            Chunks? source = chunked ? new Chunks(wire) : null;
            using HttpContent input = source is null ? new ByteArrayContent(wire) : new StreamContent(source);
            input.Headers.ContentType = header;
            if (enumerate)
            {
                var items = ((Sample)(object)model).Items;
                int i = 0;
                long start = Stopwatch.GetTimestamp();
                await foreach (string? value in input.ReadFromXmlAsAsyncEnumerable<string>(options))
                {
                    if (i == 0)
                    {
                        firstTicks += Stopwatch.GetTimestamp() - start;
                        consumed = source?.BytesRead ?? -1;
                    }
                    if (verify && value != items[i]) throw new InvalidDataException("Wrong item.");
                    i++;
                }
                if (verify) source?.VerifyEnd();
                if (i != items.Count) throw new InvalidDataException("Missing items.");
                return;
            }
            result = generated ? await input.ReadFromXmlAsync<T>(context) : await input.ReadFromXmlAsync<T>(options);
            if (verify) source?.VerifyEnd();
        }
        if (result is null || verify && XmlSerializer.Serialize(result, context) != xml)
            throw new InvalidDataException("Unexpected decoded model.");
    }

    void Check(bool verify)
    {
        var task = Invoke(verify);
        if (!task.IsCompleted) throw new InvalidOperationException("Async suspension would invalidate the thread counter.");
        task.GetAwaiter().GetResult();
    }

    Check(true);
    int iterations = directory ? size == 500 ? 4 : 32 : size == 4096 ? 32 : 3;
    for (int i = 0; i < Math.Min(12, iterations); i++) Check(false);
    for (int sample = 0; sample < 5; sample++)
    {
        firstTicks = 0;
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++) Check(false);
        double us = (Stopwatch.GetTimestamp() - start) * 1e6 / Stopwatch.Frequency / iterations;
        double bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)iterations;
        double first = firstTicks * 1e6 / Stopwatch.Frequency / iterations;
        int gen0 = GC.CollectionCount(0) - g0, gen1 = GC.CollectionCount(1) - g1, gen2 = GC.CollectionCount(2) - g2;
        process.Refresh();
        Console.WriteLine($"{Environment.Version},{operation},{mode},{size},{charset},{wire.Length},{sample},{iterations}," +
            $"{bytes:F2},{us:F3},{first:F3},{consumed},{gen0},{gen1},{gen2},{process.PeakWorkingSet64 / 1024}");
    }
    Check(true);
}

// Bind once outside the intervals. No reflection, boxing or new output
// arrays per invocation of the decoder-only measurement.
static Func<Stream, Encoding, Stream> Adapter()
{
    var type = typeof(XmlSerializer).Assembly.GetType("System.Text.Xml.Internal.Reader.XmlTranscodingReadStream", true)!;
    var constructor = type.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
        [typeof(Stream), typeof(Encoding), typeof(bool), typeof(bool)], null)!;
    var stream = Expression.Parameter(typeof(Stream));
    var encoding = Expression.Parameter(typeof(Encoding));
    return Expression.Lambda<Func<Stream, Encoding, Stream>>(Expression.New(constructor, stream, encoding,
        Expression.Constant(true), Expression.Constant(false)), stream, encoding).Compile();
}

[XmlRoot("List")]
public sealed class Sample
{
    [XmlElement("Item", IsUnwrapped = true)]
    public List<string> Items { get; set; } = [];
}

[XmlSerializable(typeof(Sample))]
public sealed partial class Inputs : XmlSerializerContext;

sealed class Chunks(byte[] input) : Stream
{
    public int BytesRead { get; private set; }
    public bool SawEof { get; private set; }
    public void VerifyEnd()
    {
        if (!SawEof || BytesRead != input.Length) throw new InvalidDataException("Source did not reach EOF.");
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long p, SeekOrigin origin) => throw new NotSupportedException();
    public override void Flush() { }
    public override void SetLength(long n) => throw new NotSupportedException();
    public override void Write(byte[] a, int b, int c) => throw new NotSupportedException();
    public override int Read(byte[] a, int b, int c) => throw new NotSupportedException();
    public override Task<int> ReadAsync(byte[] a, int b, int c, CancellationToken ct) => ReadAsync(a.AsMemory(b, c), ct).AsTask();
    public override ValueTask<int> ReadAsync(Memory<byte> dst, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        int n = Math.Min(997, Math.Min(input.Length - BytesRead, dst.Length));
        input.AsMemory(BytesRead, n).CopyTo(dst);
        if (n == 0 && !dst.IsEmpty) SawEof = true;
        BytesRead += n;
        return ValueTask.FromResult(n);
    }
}
