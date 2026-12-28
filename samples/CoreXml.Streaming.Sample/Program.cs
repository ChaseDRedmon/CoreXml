using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;

namespace CoreXml.Streaming.Sample;

[XmlRoot("record")]
public sealed class TelemetryRecord
{
    [XmlAttribute("seq")]
    public int Sequence { get; set; }

    [XmlElement("reading")]
    public int Reading { get; set; }
}

[XmlSerializable(typeof(TelemetryRecord))]
public sealed partial class TelemetryContext : XmlSerializerContext;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        int count = ParseCount(args, defaultCount: 5_000);
        long expectedSum = (long)count * (count + 1) / 2;
        var sw = Stopwatch.StartNew();

        // 1. WrappedDocument async streaming over System.IO.Pipelines.Pipe
        await RunAsyncSequenceAsync(count, expectedSum, XmlAsyncSequenceMode.WrappedDocument);

        // 2. Record-separator (0x1E) FramedDocuments async streaming over Pipe
        await RunAsyncSequenceAsync(count, expectedSum, XmlAsyncSequenceMode.FramedDocuments);

        // 3. Resumable zero-allocation Utf8XmlReader over segmented PipeReader
        await RunTokenPipeScanAsync(count, expectedSum);

        sw.Stop();
        Console.WriteLine($"PASS CoreXml.Streaming.Sample ({count:N0} records x 3 modes in {sw.ElapsedMilliseconds} ms, alloc={GC.GetAllocatedBytesForCurrentThread():N0} B)");
        return 0;
    }

    private static async Task RunAsyncSequenceAsync(int count, long expectedSum, XmlAsyncSequenceMode mode)
    {
        var pipe = new Pipe();
        Task writeTask = Task.Run(async () =>
        {
            Exception? error = null;
            try
            {
                await XmlSerializer.SerializeAsyncEnumerable(
                    pipe.Writer,
                    GenerateRecordsAsync(count),
                    TelemetryContext.Default,
                    mode);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                await pipe.Writer.CompleteAsync(error);
            }
        });

        long actualCount = 0;
        long actualSum = 0;
        await foreach (TelemetryRecord? item in XmlSerializer.DeserializeAsyncEnumerable<TelemetryRecord>(
            pipe.Reader,
            TelemetryContext.Default,
            mode))
        {
            if (item is not null)
            {
                actualCount++;
                actualSum += item.Reading;
            }
        }

        await pipe.Reader.CompleteAsync();
        await writeTask;

        if (actualCount != count || actualSum != expectedSum)
        {
            throw new InvalidOperationException($"Mode {mode} mismatch: count={actualCount}/{count}, sum={actualSum}/{expectedSum}.");
        }
    }

    private static async Task RunTokenPipeScanAsync(int count, long expectedSum)
    {
        var pipe = new Pipe();
        Task writeTask = Task.Run(async () =>
        {
            Exception? error = null;
            try
            {
                var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                byte[] open = utf8.GetBytes("<stream>");
                byte[] close = utf8.GetBytes("</stream>");
                await pipe.Writer.WriteAsync(open);
                var sb = new StringBuilder(128);
                for (int i = 1; i <= count; i++)
                {
                    sb.Clear();
                    sb.Append("<record seq=\"").Append(i).Append("\"><reading>").Append(i).Append("</reading></record>");
                    await pipe.Writer.WriteAsync(utf8.GetBytes(sb.ToString()));
                }

                await pipe.Writer.WriteAsync(close);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                await pipe.Writer.CompleteAsync(error);
            }
        });

        var state = new Utf8XmlReaderState();
        long records = 0;
        long sum = 0;
        bool inReading = false;

        while (true)
        {
            ReadResult read = await pipe.Reader.ReadAsync();
            ReadOnlySequence<byte> buffer = read.Buffer;
            SequencePosition consumed = ScanBuffer(buffer, read.IsCompleted, ref state, ref records, ref sum, ref inReading);
            pipe.Reader.AdvanceTo(consumed, buffer.End);
            if (read.IsCompleted)
            {
                break;
            }
        }

        await pipe.Reader.CompleteAsync();
        await writeTask;

        if (records != count || sum != expectedSum)
        {
            throw new InvalidOperationException($"Pipe token scan mismatch: count={records}/{count}, sum={sum}/{expectedSum}.");
        }
    }

    private static SequencePosition ScanBuffer(
        ReadOnlySequence<byte> buffer,
        bool isFinalBlock,
        ref Utf8XmlReaderState state,
        ref long records,
        ref long sum,
        ref bool inReading)
    {
        var reader = new Utf8XmlReader(buffer, isFinalBlock, state);
        while (reader.Read())
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                if (reader.LocalNameEquals("record"u8))
                {
                    records++;
                }
                else if (reader.LocalNameEquals("reading"u8))
                {
                    inReading = true;
                }
            }
            else if (reader.TokenType == XmlTokenType.EndElement && reader.LocalNameEquals("reading"u8))
            {
                inReading = false;
            }
            else if (inReading && reader.TokenType == XmlTokenType.Text)
            {
                if (!reader.TryGetInt64(out long val))
                {
                    throw new FormatException("Expected integer <reading> value.");
                }

                sum += val;
            }
        }

        state = reader.CurrentState;
        return reader.Position;
    }

    private static async IAsyncEnumerable<TelemetryRecord> GenerateRecordsAsync(int count)
    {
        await Task.Yield();
        for (int i = 1; i <= count; i++)
        {
            yield return new TelemetryRecord { Sequence = i, Reading = i };
        }
    }

    private static int ParseCount(string[] args, int defaultCount)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--count", StringComparison.Ordinal)
                && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)
                && parsed > 0)
            {
                return parsed;
            }
        }

        return defaultCount;
    }
}
