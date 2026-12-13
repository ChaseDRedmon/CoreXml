using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using System.Text.Xml.Healthcare.Contracts.Fhir;
using System.Text.Xml.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 6 || !int.TryParse(args[0], out int entries) || entries is not (50 or 500 or 5000)
    || !int.TryParse(args[1], out int trial) || trial is not (1 or 2 or 3)
    || args[2] is not ("pipe" or "generated" or "reflection")
    || GCSettings.IsServerGC || Environment.ProcessorCount != 1)
    throw new ArgumentException("Expected entries, trial, reader and three host digests on one workstation processor.");

var assemblies = new[] { typeof(XmlSerializer).Assembly, typeof(SystemTextXmlInputFormatter).Assembly,
    typeof(FhirBundle).Assembly };
for (int i = 0; i < assemblies.Length; i++)
{
    string path = Path.Combine(AppContext.BaseDirectory, assemblies[i].GetName().Name + ".dll");
    if (assemblies[i].Location != path || !Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))
        .Equals(args[i + 3], StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(path);
}

var context = FhirDirectoryXmlContext.Default;
var data = XmlSerializer.SerializeToUtf8Bytes(FhirDirectoryFixtures.CreateDirectoryBundle(entries), context);
var formatter = args[2] == "reflection"
    ? new SystemTextXmlInputFormatter(new SystemTextXmlOptions(new XmlSerializerOptions
        { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }))
    : new SystemTextXmlInputFormatter(context);
var metadata = new EmptyModelMetadataProvider().GetMetadataForType(typeof(FhirBundle));
string digest = Convert.ToHexString(SHA256.HashData(data));
int count = entries switch { 50 => 80, 500 => 8, _ => 1 };
var held = new FhirBundle[count];
Warmup();
GC.GetTotalAllocatedBytes(true);
GC.GetAllocatedBytesForCurrentThread();
long initial = GC.GetTotalMemory(true);
long start = GC.GetTotalAllocatedBytes(true);
long threadStart = GC.GetAllocatedBytesForCurrentThread();
Fill();
long thread = GC.GetAllocatedBytesForCurrentThread() - threadStart;
long allocated = GC.GetTotalAllocatedBytes(true) - start;
long live = GC.GetTotalMemory(true);
GC.KeepAlive(held);
Array.Clear(held);
long cleared = GC.GetTotalMemory(true);
Console.WriteLine($"{Environment.Version},{trial},{entries},{args[2]},{data.Length},{digest},{count},{thread},{allocated},{initial},{live},{cleared}");

[MethodImpl(MethodImplOptions.NoInlining)]
void Warmup()
{
    FhirBundle value = Read();
    if (!data.AsSpan().SequenceEqual(XmlSerializer.SerializeToUtf8Bytes(value, context)))
        throw new InvalidDataException("Round-trip payload changed.");
    for (int i = 0; i < Math.Max(2, count / 2); i++) _ = Read();
}

[MethodImpl(MethodImplOptions.NoInlining)]
void Fill()
{
    for (int i = 0; i < count; i++) held[i] = Read();
}

FhirBundle Read()
{
    FhirBundle? value;
    if (args[2] == "pipe")
    {
        var pipe = PipeReader.Create(new ReadOnlySequence<byte>(data));
        var pending = XmlSerializer.DeserializeAsync(pipe, typeof(FhirBundle), context);
        if (!pending.IsCompletedSuccessfully) throw new InvalidOperationException("Expected a completed pipe read.");
        value = pending.Result as FhirBundle;
        pipe.Complete();
    }
    else
    {
        using var body = new MemoryStream(data, writable: false);
        var http = new DefaultHttpContext();
        http.Request.Body = body;
        http.Request.ContentLength = data.Length;
        http.Request.ContentType = "application/fhir+xml; charset=utf-8";
        var input = new InputFormatterContext(http, "bundle", new ModelStateDictionary(), metadata,
            static (stream, encoding) => new StreamReader(stream, encoding));
        var pending = formatter.ReadRequestBodyAsync(input, Encoding.UTF8);
        if (!pending.IsCompletedSuccessfully) throw new InvalidOperationException("Expected a completed formatter read.");
        var result = pending.Result;
        if (!result.IsModelSet || result.HasError) throw new InvalidDataException("Binding failed.");
        value = result.Model as FhirBundle;
        http.Request.BodyReader.Complete();
    }
    if (value?.Entries?.Count != entries || value.Total?.Value != entries / 2)
        throw new InvalidDataException("Unexpected entry or match count.");
    return value;
}
