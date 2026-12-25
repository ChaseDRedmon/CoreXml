using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace CoreXml.Fuzzing;

/// <summary>
/// Bounded, deterministic in-process mutation fuzzer for environments without native libFuzzer.
/// Supports bit/byte flips, splice/crossover, slice insert/delete, dictionary token injection,
/// automatic crash saving, and greedy crash minimization.
/// </summary>
internal static class InProcessFuzzer
{
    private static readonly byte[][] DictionaryTokens =
    [
        "<!DOCTYPE "u8.ToArray(),
        "<!ENTITY "u8.ToArray(),
        "SYSTEM \"file:///etc/passwd\""u8.ToArray(),
        "<![CDATA["u8.ToArray(),
        "]]>"u8.ToArray(),
        "<!--"u8.ToArray(),
        "-->"u8.ToArray(),
        "<?xml version=\"1.1\" encoding=\"utf-16\"?>"u8.ToArray(),
        "xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\""u8.ToArray(),
        "xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\""u8.ToArray(),
        "s:mustUnderstand=\"1\""u8.ToArray(),
        "wsu:Id=\"target-1\""u8.ToArray(),
        "Id=\"target-1\""u8.ToArray(),
        "xml:id=\"target-1\""u8.ToArray(),
        "xml:base=\"../a\""u8.ToArray(),
        "xsi:nil=\"true\""u8.ToArray(),
        "&amp;&lt;&#x0;&#xD800;"u8.ToArray(),
        "\"resourceType\":\"Bundle\""u8.ToArray(),
        "\"@attr\":null"u8.ToArray(),
        "\"#text\":"u8.ToArray(),
        [0x1E],
        [0xEF, 0xBB, 0xBF],
        [0xFF, 0xFE],
        [0xFE, 0xFF],
        [0x28, 0xB5, 0x2F, 0xFD], // Zstd frame magic
        [0x50, 0x2A, 0x4D, 0x18], // Zstd skippable magic
        [0xC0, 0xAF],             // Overlong UTF-8
        [0xED, 0xA0, 0x80],       // UTF-8 surrogate
        [0xFF, 0xFE, 0x00, 0x00], // UTF-32 LE BOM collision
        "z:Id=\"1\""u8.ToArray(),
        "z:Ref=\"1\""u8.ToArray(),
        "xsi:type=\"xs:string\""u8.ToArray(),
        "xs:schema"u8.ToArray(),
        "xs:duration"u8.ToArray(),
        "--fuzz-boundary-020"u8.ToArray(),
        [0x50, 0x4B, 0x03, 0x04], // ZIP LFH magic
        [0x50, 0x4B, 0x01, 0x02], // ZIP CD magic
        "24:00:00Z"u8.ToArray(),
        "P400Y"u8.ToArray(),
    ];

    public sealed record FuzzSummary(
        string Target,
        long Executions,
        TimeSpan Elapsed,
        int UniqueFindings,
        IReadOnlyList<string> CrashFiles);

    public static FuzzSummary Run(
        string target,
        string corpusDir,
        TimeSpan duration,
        string crashesDir,
        int seed)
    {
        Directory.CreateDirectory(crashesDir);
        List<byte[]> seeds = LoadSeeds(corpusDir);
        if (seeds.Count == 0)
            seeds.Add(FuzzInput.Frame(0, 1, 0, 0, "<root/>"u8));

        var rng = new Random(seed);
        var seenSignatures = new HashSet<string>(StringComparer.Ordinal);
        var crashFiles = new List<string>();

        // Always execute every seed verbatim first
        long execs = 0;
        var sw = Stopwatch.StartNew();
        foreach (byte[] s in seeds)
        {
            execs++;
            Evaluate(target, s, crashesDir, seenSignatures, crashFiles);
        }

        // Mutation loop
        while (sw.Elapsed < duration)
        {
            byte[] parent = seeds[rng.Next(seeds.Count)];
            byte[] candidate = Mutate(parent, seeds, rng);
            execs++;
            Evaluate(target, candidate, crashesDir, seenSignatures, crashFiles);
        }

        sw.Stop();
        return new FuzzSummary(target, execs, sw.Elapsed, seenSignatures.Count, crashFiles);
    }

    private static void Evaluate(
        string target,
        byte[] candidate,
        string crashesDir,
        HashSet<string> seenSignatures,
        List<string> crashFiles)
    {
        try
        {
            FuzzTargetRunner.Run(target, candidate);
        }
        catch (Exception ex)
        {
            string sig = $"{ex.GetType().FullName}|{ex.TargetSite?.DeclaringType?.Name}.{ex.TargetSite?.Name}|{ex.Message}";
            if (!seenSignatures.Add(sig))
                return;

            byte[] minimized = Minimize(target, candidate, ex.GetType());
            string hash = Convert.ToHexStringLower(SHA256.HashData(minimized))[..12];
            string path = Path.Combine(crashesDir, $"crash-{target}-{hash}.bin");
            File.WriteAllBytes(path, minimized);
            File.WriteAllText(path + ".txt",
                $"Target: {target}\nHeader: [{string.Join(", ", minimized.Take(Math.Min(4, minimized.Length)).Select(b => $"0x{b:X2}"))}]\nLength: {minimized.Length}\nException: {ex}\n");
            crashFiles.Add(path);
            Console.Error.WriteLine($"[FINDING] target={target} type={ex.GetType().Name} saved={path} len={minimized.Length}: {ex.Message}");
        }
    }

    private static byte[] Minimize(string target, byte[] failing, Type expectedExceptionType)
    {
        if (failing.Length <= FuzzInput.HeaderLength + 1)
            return failing;

        byte[] best = failing;
        // Greedy delta-debugging over payload slice while keeping the 4-byte control header intact
        int chunk = Math.Max(1, (best.Length - FuzzInput.HeaderLength) / 2);
        int steps = 0;
        while (chunk >= 1 && steps < 256)
        {
            bool improved = false;
            for (int pos = FuzzInput.HeaderLength; pos < best.Length && steps < 256; pos += chunk)
            {
                int removeLen = Math.Min(chunk, best.Length - pos);
                if (best.Length - removeLen < FuzzInput.HeaderLength)
                    break;

                byte[] trial = new byte[best.Length - removeLen];
                best.AsSpan(0, pos).CopyTo(trial);
                best.AsSpan(pos + removeLen).CopyTo(trial.AsSpan(pos));
                steps++;

                if (TriggersSameException(target, trial, expectedExceptionType))
                {
                    best = trial;
                    improved = true;
                    break;
                }
            }

            if (!improved)
                chunk /= 2;
        }

        return best;
    }

    private static bool TriggersSameException(string target, byte[] candidate, Type expectedType)
    {
        try
        {
            FuzzTargetRunner.Run(target, candidate);
            return false;
        }
        catch (Exception ex)
        {
            return ex.GetType() == expectedType;
        }
    }

    private static byte[] Mutate(byte[] parent, List<byte[]> corpus, Random rng)
    {
        var buf = new List<byte>(parent);
        while (buf.Count < FuzzInput.HeaderLength)
            buf.Add(0);

        int mutations = 1 + rng.Next(4);
        for (int m = 0; m < mutations; m++)
        {
            int op = rng.Next(9);
            switch (op)
            {
                case 0: // Mutate header byte
                    int h = rng.Next(FuzzInput.HeaderLength);
                    buf[h] = (byte)rng.Next(256);
                    break;

                case 1: // Bit flip
                    if (buf.Count > FuzzInput.HeaderLength)
                    {
                        int idx = FuzzInput.HeaderLength + rng.Next(buf.Count - FuzzInput.HeaderLength);
                        buf[idx] ^= (byte)(1 << rng.Next(8));
                    }
                    break;

                case 2: // Byte overwrite
                    if (buf.Count > FuzzInput.HeaderLength)
                    {
                        int idx = FuzzInput.HeaderLength + rng.Next(buf.Count - FuzzInput.HeaderLength);
                        buf[idx] = (byte)rng.Next(256);
                    }
                    break;

                case 3: // Insert dictionary token
                    if (buf.Count < 8192)
                    {
                        byte[] tok = DictionaryTokens[rng.Next(DictionaryTokens.Length)];
                        int idx = FuzzInput.HeaderLength + rng.Next(buf.Count - FuzzInput.HeaderLength + 1);
                        buf.InsertRange(idx, tok);
                    }
                    break;

                case 4: // Delete slice
                    if (buf.Count > FuzzInput.HeaderLength + 1)
                    {
                        int idx = FuzzInput.HeaderLength + rng.Next(buf.Count - FuzzInput.HeaderLength);
                        int len = 1 + rng.Next(Math.Min(32, buf.Count - idx));
                        buf.RemoveRange(idx, len);
                    }
                    break;

                case 5: // Duplicate slice
                    if (buf.Count > FuzzInput.HeaderLength && buf.Count < 4096)
                    {
                        int idx = FuzzInput.HeaderLength + rng.Next(buf.Count - FuzzInput.HeaderLength);
                        int len = 1 + rng.Next(Math.Min(64, buf.Count - idx));
                        byte[] slice = buf.GetRange(idx, len).ToArray();
                        int dst = FuzzInput.HeaderLength + rng.Next(buf.Count - FuzzInput.HeaderLength + 1);
                        buf.InsertRange(dst, slice);
                    }
                    break;

                case 6: // Splice from another seed
                    byte[] other = corpus[rng.Next(corpus.Count)];
                    if (other.Length > FuzzInput.HeaderLength && buf.Count < 8192)
                    {
                        int srcIdx = FuzzInput.HeaderLength + rng.Next(other.Length - FuzzInput.HeaderLength);
                        int len = 1 + rng.Next(Math.Min(64, other.Length - srcIdx));
                        int dst = FuzzInput.HeaderLength + rng.Next(buf.Count - FuzzInput.HeaderLength + 1);
                        buf.InsertRange(dst, other.AsSpan(srcIdx, len).ToArray());
                    }
                    break;

                case 7: // Repeat delimiter/nesting token
                    if (buf.Count < 4096)
                    {
                        int repeat = 1 + rng.Next(32);
                        byte ch = rng.Next(6) switch
                        {
                            0 => (byte)'<',
                            1 => (byte)'>',
                            2 => (byte)'&',
                            3 => (byte)'"',
                            4 => (byte)'{',
                            _ => (byte)'[',
                        };
                        int dst = FuzzInput.HeaderLength + rng.Next(buf.Count - FuzzInput.HeaderLength + 1);
                        for (int r = 0; r < repeat; r++)
                            buf.Insert(dst, ch);
                    }
                    break;

                default: // Truncate
                    if (buf.Count > FuzzInput.HeaderLength + 2)
                    {
                        int newLen = FuzzInput.HeaderLength + rng.Next(buf.Count - FuzzInput.HeaderLength);
                        buf.RemoveRange(newLen, buf.Count - newLen);
                    }
                    break;
            }
        }

        if (buf.Count > FuzzInput.HeaderLength + 16_384)
            buf.RemoveRange(FuzzInput.HeaderLength + 16_384, buf.Count - (FuzzInput.HeaderLength + 16_384));

        return buf.ToArray();
    }

    private static List<byte[]> LoadSeeds(string corpusDir)
    {
        var seeds = new List<byte[]>();
        if (!Directory.Exists(corpusDir))
            return seeds;

        foreach (string file in Directory.EnumerateFiles(corpusDir).OrderBy(static f => f, StringComparer.Ordinal))
        {
            if (file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                continue;
            seeds.Add(File.ReadAllBytes(file));
        }
        return seeds;
    }
}
