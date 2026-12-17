using System.IO.Compression;

namespace System.Text.Xml.Fuzzing;

internal static class ZstdSeedHelper
{
    public static IReadOnlyList<(string Name, byte[] Data)> CreateZstdSeeds()
    {
        byte[] smallXml = "<root><item id=\"1\">hello</item></root>"u8.ToArray();
        byte[] validFrame = Compress(smallXml);

        byte[] repeated = new byte[64 * 1024];
        repeated.AsSpan().Fill((byte)'X');
        byte[] bombFrame = Compress(repeated);

        byte[] twoFrames = new byte[validFrame.Length * 2];
        validFrame.CopyTo(twoFrames, 0);
        validFrame.CopyTo(twoFrames, validFrame.Length);

        byte[] truncatedHeader = validFrame.Length >= 3 ? validFrame[..3] : validFrame;
        byte[] truncatedBody = validFrame.Length >= 2 ? validFrame[..^2] : validFrame;
        byte[] corruptChecksum = (byte[])validFrame.Clone();
        if (corruptChecksum.Length > 0)
            corruptChecksum[^1] ^= 0xFF;

        byte[] skippablePlusValid = new byte[12 + validFrame.Length];
        skippablePlusValid[0] = 0x50;
        skippablePlusValid[1] = 0x2A;
        skippablePlusValid[2] = 0x4D;
        skippablePlusValid[3] = 0x18;
        BitConverter.TryWriteBytes(skippablePlusValid.AsSpan(4, 4), 4);
        skippablePlusValid[8] = 1;
        skippablePlusValid[9] = 2;
        skippablePlusValid[10] = 3;
        skippablePlusValid[11] = 4;
        validFrame.CopyTo(skippablePlusValid.AsSpan(12));

        return
        [
            ("zstd_valid_1byte.bin", FuzzInput.Frame(0x02, 1, 0, 4, validFrame)),
            ("zstd_valid_chunk7.bin", FuzzInput.Frame(0x00, 7, 0, 3, validFrame)),
            ("zstd_bomb_cap64.bin", FuzzInput.Frame(0x02, 1, 1, 1, bombFrame)),
            ("zstd_bomb_raw.bin", FuzzInput.Frame(0x00, 16, 0, 2, bombFrame)),
            ("zstd_concat_frames.bin", FuzzInput.Frame(0x00, 5, 0, 4, twoFrames)),
            ("zstd_trunc_header.bin", FuzzInput.Frame(0x02, 1, 0, 3, truncatedHeader)),
            ("zstd_trunc_body.bin", FuzzInput.Frame(0x00, 3, 2, 3, truncatedBody)),
            ("zstd_corrupt_tail.bin", FuzzInput.Frame(0x00, 4, 3, 3, corruptChecksum)),
            ("zstd_skippable.bin", FuzzInput.Frame(0x02, 1, 5, 4, skippablePlusValid)),
            ("zstd_zero_cap.bin", FuzzInput.Frame(0x00, 1, 0, 0, validFrame)),
        ];
    }

    private static byte[] Compress(ReadOnlySpan<byte> raw)
    {
        using var ms = new MemoryStream();
        using (var zs = new ZstandardStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            zs.Write(raw);
        return ms.ToArray();
    }
}
