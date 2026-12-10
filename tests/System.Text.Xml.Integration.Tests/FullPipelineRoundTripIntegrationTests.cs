using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using Xunit;
using NativeXmlSerializer = System.Xml.Serialization.XmlSerializer;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Integration.Tests;

/// <summary>
/// Full-document integration tests piping complex XML documents and DTOs bidirectionally
/// through every execution tier (reflection, source-generated, buffered string/UTF-8 span,
/// Stream, and chunked PipeWriter/PipeReader) and verifying both wire XML parity and deep DTO equality.
/// </summary>
public sealed class FullPipelineRoundTripIntegrationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(250)]
    public async Task Full_document_round_trips_identically_across_all_buffered_and_streaming_tiers(int lineCount)
    {
        InvoiceDocument original = IntegrationFixtures.CreateInvoice(lineCount);
        var reflOptions = new XmlSerializerOptions();
        var genOptions = new XmlSerializerOptions { TypeInfoResolver = IntegrationXmlContext.Default };

        // 1. Reflection: string, UTF-8 byte[], Stream, PipeWriter/PipeReader (chunked 17-byte segments)
        string reflStringXml = Serializer.Serialize(original, reflOptions);
        byte[] reflUtf8Bytes = Serializer.SerializeToUtf8Bytes(original, reflOptions);
        byte[] reflStreamBytes = await SerializeToStreamAsync(original, reflOptions);
        byte[] reflPipeBytes = await SerializeToPipeAsync(original, reflOptions);

        // 2. Source-Gen: string, UTF-8 byte[], Stream, PipeWriter/PipeReader (chunked 17-byte segments)
        string genStringXml = Serializer.Serialize(original, IntegrationXmlContext.Default);
        byte[] genUtf8Bytes = Serializer.SerializeToUtf8Bytes(original, IntegrationXmlContext.Default);
        byte[] genStreamBytes = await SerializeToStreamAsync(original, genOptions);
        byte[] genPipeBytes = await SerializeToPipeAsync(original, genOptions);

        // Wire parity across EVERY serialization tier (string, byte[], Stream, PipeWriter, Reflection vs Source-Gen)
        Assert.Equal(reflStringXml, genStringXml);
        Assert.Equal(Encoding.UTF8.GetBytes(reflStringXml), reflUtf8Bytes);
        Assert.Equal(reflUtf8Bytes, reflStreamBytes);
        Assert.Equal(reflUtf8Bytes, reflPipeBytes);
        Assert.Equal(reflUtf8Bytes, genUtf8Bytes);
        Assert.Equal(reflUtf8Bytes, genStreamBytes);
        Assert.Equal(reflUtf8Bytes, genPipeBytes);

        // 3. Deserialize back through every read tier and verify deep DTO equality AND second-pass XML equality
        InvoiceDocument?[] deserialized =
        [
            Serializer.Deserialize<InvoiceDocument>(reflStringXml, reflOptions),
            Serializer.Deserialize<InvoiceDocument>(reflUtf8Bytes.AsSpan(), reflOptions),
            await DeserializeFromStreamAsync(reflStreamBytes, reflOptions),
            await DeserializeFromChunkedPipeAsync(reflPipeBytes, chunkSize: 17, reflOptions),
            Serializer.Deserialize<InvoiceDocument>(genStringXml, IntegrationXmlContext.Default),
            Serializer.Deserialize<InvoiceDocument>(genUtf8Bytes.AsSpan(), IntegrationXmlContext.Default),
            await DeserializeFromStreamAsync(genStreamBytes, genOptions),
            await DeserializeFromChunkedPipeAsync(genPipeBytes, chunkSize: 17, genOptions),
        ];

        foreach (InvoiceDocument? candidate in deserialized)
        {
            IntegrationFixtures.AssertInvoiceEqual(original, candidate);
            Assert.Equal(reflStringXml, Serializer.Serialize(candidate!, reflOptions));
        }
    }

    [Fact]
    public async Task Large_multi_megabyte_document_round_trips_through_chunked_pipe_streaming()
    {
        // 7,500 lines produces ~1.4 MiB of XML, forcing multi-flush PipeWriter and multi-segment PipeReader paths.
        InvoiceDocument large = IntegrationFixtures.CreateInvoice(7_500);
        var reflOptions = new XmlSerializerOptions();
        var genOptions = new XmlSerializerOptions { TypeInfoResolver = IntegrationXmlContext.Default };

        byte[] reflWire = await SerializeToPipeAsync(large, reflOptions);
        byte[] genWire = await SerializeToPipeAsync(large, genOptions);

        Assert.True(reflWire.Length > 1_000_000, $"Expected > 1 MiB XML, got {reflWire.Length} bytes.");
        Assert.Equal(reflWire, genWire);

        InvoiceDocument? reflCopy = await DeserializeFromChunkedPipeAsync(reflWire, chunkSize: 4096, reflOptions);
        InvoiceDocument? genCopy = await DeserializeFromChunkedPipeAsync(genWire, chunkSize: 4096, genOptions);

        IntegrationFixtures.AssertInvoiceEqual(large, reflCopy);
        IntegrationFixtures.AssertInvoiceEqual(large, genCopy);
    }

    [Fact]
    public void Indented_layout_options_round_trip_without_data_loss_across_reflection_and_sourcegen()
    {
        InvoiceDocument original = IntegrationFixtures.CreateInvoice(8);
        var indentedRefl = new XmlSerializerOptions
        {
            WriteIndented = true,
            IndentCharacter = ' ',
            IndentSize = 4,
            NewLine = "\n",
        };
        var indentedGen = new XmlSerializerOptions
        {
            WriteIndented = true,
            IndentCharacter = ' ',
            IndentSize = 4,
            NewLine = "\n",
            TypeInfoResolver = IntegrationXmlContext.Default,
        };

        string reflXml = Serializer.Serialize(original, indentedRefl);
        string genXml = Serializer.Serialize(original, indentedGen);

        Assert.Contains("\n    <", reflXml, StringComparison.Ordinal);
        Assert.Equal(reflXml, genXml);

        IntegrationFixtures.AssertInvoiceEqual(original, Serializer.Deserialize<InvoiceDocument>(reflXml, indentedRefl));
        IntegrationFixtures.AssertInvoiceEqual(original, Serializer.Deserialize<InvoiceDocument>(genXml, indentedGen));
    }

    [Fact]
    public void Bidirectional_interoperability_with_native_System_Xml_XmlSerializer()
    {
        var original = new InteropOrderDto
        {
            Id = "ORD-9001",
            Customer = "Contoso & Fabrikam <EU>",
            Total = 1984.75m,
            Active = true,
            Priority = 3,
        };

        var nativeSerializer = new NativeXmlSerializer(typeof(InteropOrderDto));

        // 1. Native -> XML -> STX (Reflection & Source-Gen)
        string nativeXml;
        using (var sw = new StringWriter())
        {
            nativeSerializer.Serialize(sw, original);
            nativeXml = sw.ToString();
        }

        InteropOrderDto? stxFromNativeRefl = Serializer.Deserialize<InteropOrderDto>(nativeXml);
        InteropOrderDto? stxFromNativeGen = Serializer.Deserialize<InteropOrderDto>(nativeXml, IntegrationXmlContext.Default);
        AssertInteropEqual(original, stxFromNativeRefl);
        AssertInteropEqual(original, stxFromNativeGen);

        // 2. STX (Reflection & Source-Gen) -> XML -> Native
        string stxReflXml = Serializer.Serialize(original);
        string stxGenXml = Serializer.Serialize(original, IntegrationXmlContext.Default);
        Assert.Equal(stxReflXml, stxGenXml);

        using var srRefl = new StringReader(stxReflXml);
        var nativeFromStxRefl = (InteropOrderDto?)nativeSerializer.Deserialize(srRefl);
        AssertInteropEqual(original, nativeFromStxRefl);

        using var srGen = new StringReader(stxGenXml);
        var nativeFromStxGen = (InteropOrderDto?)nativeSerializer.Deserialize(srGen);
        AssertInteropEqual(original, nativeFromStxGen);
    }

    private static async Task<byte[]> SerializeToStreamAsync(InvoiceDocument doc, XmlSerializerOptions options)
    {
        using var ms = new MemoryStream();
        await Serializer.SerializeAsync(ms, doc, options);
        return ms.ToArray();
    }

    private static async Task<InvoiceDocument?> DeserializeFromStreamAsync(byte[] bytes, XmlSerializerOptions options)
    {
        using var ms = new MemoryStream(bytes);
        return await Serializer.DeserializeAsync<InvoiceDocument>(ms, options);
    }

    private static async Task<byte[]> SerializeToPipeAsync(InvoiceDocument doc, XmlSerializerOptions options)
    {
        var pipe = new Pipe();
        Task writeTask = Task.Run(async () =>
        {
            Exception? failure = null;
            try
            {
                await Serializer.SerializeAsync(pipe.Writer, doc, options);
            }
            catch (Exception ex)
            {
                failure = ex;
                throw;
            }
            finally
            {
                await pipe.Writer.CompleteAsync(failure);
            }
        });

        using var output = new MemoryStream();
        try
        {
            while (true)
            {
                ReadResult result = await pipe.Reader.ReadAsync();
                foreach (ReadOnlyMemory<byte> segment in result.Buffer)
                {
                    await output.WriteAsync(segment);
                }

                pipe.Reader.AdvanceTo(result.Buffer.End);
                if (result.IsCompleted)
                {
                    break;
                }
            }
        }
        finally
        {
            await pipe.Reader.CompleteAsync();
        }

        await writeTask;
        return output.ToArray();
    }

    private static async Task<InvoiceDocument?> DeserializeFromChunkedPipeAsync(
        byte[] bytes, int chunkSize, XmlSerializerOptions options)
    {
        var pipe = new Pipe();
        Task feedTask = Task.Run(async () =>
        {
            Exception? failure = null;
            try
            {
                for (int offset = 0; offset < bytes.Length; offset += chunkSize)
                {
                    int count = Math.Min(chunkSize, bytes.Length - offset);
                    FlushResult flush = await pipe.Writer.WriteAsync(bytes.AsMemory(offset, count));
                    if (flush.IsCompleted)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex;
                throw;
            }
            finally
            {
                await pipe.Writer.CompleteAsync(failure);
            }
        });

        InvoiceDocument? result;
        try
        {
            result = await Serializer.DeserializeAsync<InvoiceDocument>(pipe.Reader, options);
        }
        finally
        {
            await pipe.Reader.CompleteAsync();
        }

        await feedTask;
        return result;
    }

    private static void AssertInteropEqual(InteropOrderDto expected, InteropOrderDto? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Customer, actual.Customer);
        Assert.Equal(expected.Total, actual.Total);
        Assert.Equal(expected.Active, actual.Active);
        Assert.Equal(expected.Priority, actual.Priority);
    }
}
