using System.Buffers;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Text.Xml.Compression;

namespace System.Text.Xml.Fuzzing.Targets;

internal static class ZstdFuzzTarget
{
    private static readonly Lazy<byte[]> ValidFrame = new(() => CompressBytes("<root><item id=\"1\">hello-zstd-fuzz-payload-0123456789</item></root>"u8));
    private static readonly Lazy<byte[]> RepetitiveBombFrame = new(() =>
    {
        byte[] zeros = new byte[256 * 1024]; // 256 KiB highly compressible payload
        zeros.AsSpan().Fill((byte)'A');
        return CompressBytes(zeros);
    });

    public static void Run(FuzzInput input)
    {
        long maxDecompressedBytes = (input.SecondarySelector % 5) switch
        {
            0 => 0,
            1 => 64,
            2 => 1_024,
            3 => 16_384,
            _ => 65_536,
        };

        byte[] wireBytes = BuildWireBytes(input);
        int chunkSize = input.EffectiveChunkSize;
        int maxWindowLog2 = (input.Flags & 0x04) != 0 ? 12 : 20;

        PipeFuzzTarget.RunAsyncBounded(() => ExerciseZstdPipeAsync(wireBytes, chunkSize, maxDecompressedBytes, maxWindowLog2));
    }

    private static byte[] BuildWireBytes(FuzzInput input)
    {
        switch (input.MutationSelector % 6)
        {
            case 0:
                // Raw fuzzed bytes
                return input.Payload.ToArray();

            case 1:
                // High-ratio repetitive bomb frame — verifies incremental maxDecompressedBytes enforcement
                return RepetitiveBombFrame.Value;

            case 2:
                // Truncated valid frame
                byte[] valid = ValidFrame.Value;
                int cut = valid.Length == 0 ? 0 : (input.Payload.IsEmpty ? valid.Length / 2 : input.Payload[0] % valid.Length);
                return valid[..cut];

            case 3:
                // Bit-flipped valid frame
                byte[] flipped = (byte[])ValidFrame.Value.Clone();
                if (flipped.Length > 0)
                {
                    int idx = input.Payload.IsEmpty ? flipped.Length - 1 : input.Payload[0] % flipped.Length;
                    byte mask = input.Payload.Length > 1 && input.Payload[1] != 0 ? input.Payload[1] : (byte)0x01;
                    flipped[idx] ^= mask;
                }
                return flipped;

            case 4:
                // Valid frame followed by raw fuzzed trailing bytes / second frame
                byte[] prefix = ValidFrame.Value;
                byte[] combined = new byte[prefix.Length + input.Payload.Length];
                prefix.CopyTo(combined, 0);
                input.Payload.CopyTo(combined.AsSpan(prefix.Length));
                return combined;

            default:
                // Skippable frame (magic 0x184D2A50 + length + payload) + valid frame
                int skipLen = Math.Min(input.Payload.Length, 64);
                byte[] framed = new byte[8 + skipLen + ValidFrame.Value.Length];
                framed[0] = 0x50;
                framed[1] = 0x2A;
                framed[2] = 0x4D;
                framed[3] = 0x18;
                BitConverter.TryWriteBytes(framed.AsSpan(4, 4), skipLen);
                input.Payload[..skipLen].CopyTo(framed.AsSpan(8));
                ValidFrame.Value.CopyTo(framed.AsSpan(8 + skipLen));
                return framed;
        }
    }

    private static async Task ExerciseZstdPipeAsync(byte[] wireBytes, int chunkSize, long maxDecompressedBytes, int maxWindowLog2)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048, useSynchronizationContext: false));
        Task producer = ChunkedSequenceHelper.WriteChunkedToPipeAsync(pipe.Writer, wireBytes, chunkSize);

        var options = new ZstandardDecompressionOptions
        {
            MaxWindowLog2 = maxWindowLog2,
        };

        long totalOutput = 0;
        using var zstdReader = new ZstandardPipeReader(pipe.Reader, options, leaveOpen: true, maxDecompressedBytes: maxDecompressedBytes);
        try
        {
            while (true)
            {
                ReadResult result = await zstdReader.ReadAsync().ConfigureAwait(false);
                ReadOnlySequence<byte> buffer = result.Buffer;
                totalOutput += buffer.Length;

                if (totalOutput > maxDecompressedBytes)
                {
                    throw new FuzzOracleViolationException(
                        $"ZstandardPipeReader quota breach: returned {totalOutput} bytes > maxDecompressedBytes={maxDecompressedBytes}!");
                }

                zstdReader.AdvanceTo(buffer.End);
                if (result.IsCompleted)
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or OperationCanceledException)
        {
            // Expected corrupt/truncated/quota-exceeded rejection.
        }
        finally
        {
            await zstdReader.CompleteAsync().ConfigureAwait(false);
            await pipe.Reader.CompleteAsync().ConfigureAwait(false);
            await producer.ConfigureAwait(false);
        }
    }

    private static byte[] CompressBytes(ReadOnlySpan<byte> raw)
    {
        using var ms = new MemoryStream();
        using (var zs = new ZstandardStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            zs.Write(raw);
        }
        return ms.ToArray();
    }
}
