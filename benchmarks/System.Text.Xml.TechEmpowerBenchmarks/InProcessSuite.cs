using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Xml;

namespace SystemTextXml.TechEmpowerBenchmarks;

internal sealed record InProcRow(
    string Section,
    string Payload,
    int TxCount,
    string Engine,
    int Threads,
    int WireBytes,
    double MeanNs,
    double OpsPerSec,
    double TxPerSec,
    double MiBPerSec,
    double BytesPerOp,
    int Gen0,
    int Gen1,
    int Gen2);

internal static class InProcessSuite
{
    private const string HelloJsonExpected = """{"message":"Hello, World!"}""";
    private const string HelloCompactXmlExpected = "<message>Hello, World!</message>";
    private const string HelloXmlExpected = "<Message><message>Hello, World!</message></Message>";

    public static void VerifyAll()
    {
        Console.WriteLine("[verify] In-process serialization & deserialization checks...");
        var buf = new ArrayBufferWriter<byte>(8192);

        // 1a. Compact hello-32 (27 B JSON vs 32 B XML)
        VerifyCompactHello(buf, "stj-writer", () => TfbSerializers.WriteJsonHello(buf, new TfbHelloStruct("Hello, World!")), HelloJsonExpected, isJson: true);
        VerifyCompactHello(buf, "stj-sourcegen", () => TfbSerializers.WriteStjSourceGen(buf, new TfbCompactHelloMessage { Message = "Hello, World!" }, TfbJsonContext.Default.TfbCompactHelloMessage), HelloJsonExpected, isJson: true);
        VerifyCompactHello(buf, "stj-reflection", () => TfbSerializers.WriteStjReflection(buf, new TfbCompactHelloMessage { Message = "Hello, World!" }), HelloJsonExpected, isJson: true);

        VerifyCompactHello(buf, "stx-writer", () => TfbSerializers.WriteXmlCompactHello(buf, new TfbHelloStruct("Hello, World!")), HelloCompactXmlExpected, isJson: false);
        VerifyCompactHello(buf, "stx-sourcegen", () => XmlSerializer.Serialize(buf, new TfbCompactHelloMessage { Message = "Hello, World!" }, TfbXmlContext.Default), HelloCompactXmlExpected, isJson: false);
        VerifyCompactHello(buf, "stx-reflection", () => XmlSerializer.Serialize(buf, new TfbCompactHelloMessage { Message = "Hello, World!" }, TfbSerializers.StxOptions), HelloCompactXmlExpected, isJson: false);
        VerifyCompactHello(buf, "bcl-xml", () => TfbSerializers.WriteBclXml(buf, TfbSerializers.BclCompactHello, new TfbCompactHelloMessage { Message = "Hello, World!" }), HelloCompactXmlExpected, isJson: false);
        Console.WriteLine($"  [PASS] hello-32: json={HelloJsonExpected.Length} B, xml={HelloCompactXmlExpected.Length} B");

        // 1b. Element-wrapped hello-51 (27 B JSON vs 51 B XML) + DCS
        VerifyHello(buf, "stj-writer", () => TfbSerializers.WriteJsonHello(buf, new TfbHelloStruct("Hello, World!")), HelloJsonExpected, isJson: true);
        VerifyHello(buf, "stj-sourcegen", () => TfbSerializers.WriteStjSourceGen(buf, new TfbHelloMessage { Message = "Hello, World!" }, TfbJsonContext.Default.TfbHelloMessage), HelloJsonExpected, isJson: true);
        VerifyHello(buf, "stj-reflection", () => TfbSerializers.WriteStjReflection(buf, new TfbHelloMessage { Message = "Hello, World!" }), HelloJsonExpected, isJson: true);

        VerifyHello(buf, "stx-writer", () => TfbSerializers.WriteXmlHello(buf, new TfbHelloStruct("Hello, World!")), HelloXmlExpected, isJson: false);
        VerifyHello(buf, "stx-sourcegen", () => XmlSerializer.Serialize(buf, new TfbHelloMessage { Message = "Hello, World!" }, TfbXmlContext.Default), HelloXmlExpected, isJson: false);
        VerifyHello(buf, "stx-reflection", () => XmlSerializer.Serialize(buf, new TfbHelloMessage { Message = "Hello, World!" }, TfbSerializers.StxOptions), HelloXmlExpected, isJson: false);
        VerifyHello(buf, "bcl-xml", () => TfbSerializers.WriteBclXml(buf, TfbSerializers.BclHello, new TfbHelloMessage { Message = "Hello, World!" }), HelloXmlExpected, isJson: false);

        buf.ResetWrittenCount();
        TfbSerializers.WriteDcs(buf, TfbSerializers.DcsHello, new TfbHelloMessage { Message = "Hello, World!" });
        string dcsHello = Encoding.UTF8.GetString(buf.WrittenSpan);
        if (!dcsHello.Contains("Hello, World!", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"bcl-dcs hello unexpected: {dcsHello}");
        }
        Console.WriteLine($"  [PASS] hello-51: json={HelloJsonExpected.Length} B, xml={HelloXmlExpected.Length} B, dcs={buf.WrittenCount} B");

        // 2. Queries-20 round-trip
        VerifyRoundTrip(buf, "queries-20", TfbFixtures.Queries20,
            b => TfbSerializers.WriteJsonWorlds(b, TfbFixtures.Queries20),
            b => TfbSerializers.WriteStjSourceGen(b, TfbFixtures.Queries20, TfbJsonContext.Default.TfbWorldsResponse),
            b => TfbSerializers.WriteXmlWorlds(b, TfbFixtures.Queries20),
            b => XmlSerializer.Serialize(b, TfbFixtures.Queries20, TfbXmlContext.Default),
            b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclWorlds, TfbFixtures.Queries20),
            b => TfbSerializers.WriteDcs(b, TfbSerializers.DcsWorlds, TfbFixtures.Queries20),
            bytes => TfbSerializers.ReadStjSourceGen<TfbWorldsResponse>(bytes.Span)?.Worlds.Count == 20,
            bytes => TfbSerializers.ReadStxSourceGen<TfbWorldsResponse>(bytes.Span)?.Worlds.Count == 20,
            bytes => TfbSerializers.ReadBclXml<TfbWorldsResponse>(bytes, TfbSerializers.BclWorlds)?.Worlds.Count == 20);

        // 3. Fortunes round-trip (verifies <script> escaping and Unicode)
        VerifyRoundTrip(buf, "fortunes", TfbFixtures.Fortunes,
            b => TfbSerializers.WriteJsonFortunes(b, TfbFixtures.Fortunes),
            b => TfbSerializers.WriteStjSourceGen(b, TfbFixtures.Fortunes, TfbJsonContext.Default.TfbFortunesResponse),
            b => TfbSerializers.WriteXmlFortunes(b, TfbFixtures.Fortunes),
            b => XmlSerializer.Serialize(b, TfbFixtures.Fortunes, TfbXmlContext.Default),
            b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclFortunes, TfbFixtures.Fortunes),
            b => TfbSerializers.WriteDcs(b, TfbSerializers.DcsFortunes, TfbFixtures.Fortunes),
            bytes => TfbSerializers.ReadStjSourceGen<TfbFortunesResponse>(bytes.Span)?.Fortunes.Count == 13,
            bytes =>
            {
                TfbFortunesResponse? r = TfbSerializers.ReadStxSourceGen<TfbFortunesResponse>(bytes.Span);
                return r?.Fortunes.Count == 13
                    && r.Fortunes.Any(f => f.Message.Contains("<script>", StringComparison.Ordinal))
                    && r.Fortunes.Any(f => f.Message.Contains("フレームワーク", StringComparison.Ordinal));
            },
            bytes => TfbSerializers.ReadBclXml<TfbFortunesResponse>(bytes, TfbSerializers.BclFortunes)?.Fortunes.Count == 13);

        // 4. camt.053 (1, 10, 100)
        foreach ((string name, Camt053Message msg) in new[] { ("camt053-1", TfbFixtures.Camt053_1), ("camt053-10", TfbFixtures.Camt053_10), ("camt053-100", TfbFixtures.Camt053_100) })
        {
            int expected = msg.Entries.Count;
            VerifyRoundTrip(buf, name, msg,
                b => TfbSerializers.WriteJsonCamt053(b, msg),
                b => TfbSerializers.WriteStjSourceGen(b, msg, TfbJsonContext.Default.Camt053Message),
                b => TfbSerializers.WriteXmlCamt053(b, msg),
                b => XmlSerializer.Serialize(b, msg, TfbXmlContext.Default),
                b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclCamt053, msg),
                b => TfbSerializers.WriteDcs(b, TfbSerializers.DcsCamt053, msg),
                bytes => TfbSerializers.ReadStjSourceGen<Camt053Message>(bytes.Span)?.Entries.Count == expected,
                bytes => TfbSerializers.ReadStxSourceGen<Camt053Message>(bytes.Span)?.Entries.Count == expected,
                bytes => TfbSerializers.ReadBclXml<Camt053Message>(bytes, TfbSerializers.BclCamt053)?.Entries.Count == expected);
        }

        // 5. pain.001 (10)
        VerifyRoundTrip(buf, "pain001-10", TfbFixtures.Pain001_10,
            b => TfbSerializers.WriteJsonPain001(b, TfbFixtures.Pain001_10),
            b => TfbSerializers.WriteStjSourceGen(b, TfbFixtures.Pain001_10, TfbJsonContext.Default.Pain001Message),
            b => TfbSerializers.WriteXmlPain001(b, TfbFixtures.Pain001_10),
            b => XmlSerializer.Serialize(b, TfbFixtures.Pain001_10, TfbXmlContext.Default),
            b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclPain001, TfbFixtures.Pain001_10),
            b => TfbSerializers.WriteDcs(b, TfbSerializers.DcsPain001, TfbFixtures.Pain001_10),
            bytes => TfbSerializers.ReadStjSourceGen<Pain001Message>(bytes.Span)?.Transactions.Count == 10,
            bytes => TfbSerializers.ReadStxSourceGen<Pain001Message>(bytes.Span)?.Transactions.Count == 10,
            bytes => TfbSerializers.ReadBclXml<Pain001Message>(bytes, TfbSerializers.BclPain001)?.Transactions.Count == 10);
    }

    private static void VerifyCompactHello(ArrayBufferWriter<byte> buf, string engine, Action write, string expected, bool isJson)
    {
        buf.ResetWrittenCount();
        write();
        string actual = Encoding.UTF8.GetString(buf.WrittenSpan);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{engine} hello-32 mismatch: expected '{expected}', got '{actual}'.");
        }
        TfbCompactHelloMessage? roundTrip = isJson
            ? JsonSerializer.Deserialize(buf.WrittenSpan, TfbJsonContext.Default.TfbCompactHelloMessage)
            : XmlSerializer.Deserialize<TfbCompactHelloMessage>(buf.WrittenSpan, TfbXmlContext.Default);
        if (roundTrip is null || !string.Equals(roundTrip.Message, "Hello, World!", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{engine} hello-32 round-trip failed.");
        }
    }

    private static void VerifyHello(ArrayBufferWriter<byte> buf, string engine, Action write, string expected, bool isJson)
    {
        buf.ResetWrittenCount();
        write();
        string actual = Encoding.UTF8.GetString(buf.WrittenSpan);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{engine} hello mismatch: expected '{expected}', got '{actual}'.");
        }
        TfbHelloMessage? roundTrip = isJson
            ? JsonSerializer.Deserialize(buf.WrittenSpan, TfbJsonContext.Default.TfbHelloMessage)
            : XmlSerializer.Deserialize<TfbHelloMessage>(buf.WrittenSpan, TfbXmlContext.Default);
        if (roundTrip is null || !string.Equals(roundTrip.Message, "Hello, World!", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{engine} hello round-trip failed.");
        }
    }

    private static void VerifyRoundTrip<T>(
        ArrayBufferWriter<byte> buf,
        string name,
        T value,
        Action<ArrayBufferWriter<byte>> jsonWriter,
        Action<ArrayBufferWriter<byte>> jsonSg,
        Action<ArrayBufferWriter<byte>> xmlWriter,
        Action<ArrayBufferWriter<byte>> xmlSg,
        Action<ArrayBufferWriter<byte>> bclXml,
        Action<ArrayBufferWriter<byte>> bclDcs,
        Func<ReadOnlyMemory<byte>, bool> jsonCheck,
        Func<ReadOnlyMemory<byte>, bool> xmlCheck,
        Func<ReadOnlyMemory<byte>, bool> bclCheck)
    {
        _ = value;
        buf.ResetWrittenCount(); jsonWriter(buf);
        byte[] jw = buf.WrittenSpan.ToArray();
        buf.ResetWrittenCount(); jsonSg(buf);
        byte[] js = buf.WrittenSpan.ToArray();
        if (!jw.AsSpan().SequenceEqual(js) || !jsonCheck(js))
        {
            throw new InvalidOperationException($"{name} JSON writer vs sourcegen mismatch.");
        }

        buf.ResetWrittenCount(); xmlWriter(buf);
        byte[] xw = buf.WrittenSpan.ToArray();
        buf.ResetWrittenCount(); xmlSg(buf);
        byte[] xs = buf.WrittenSpan.ToArray();
        buf.ResetWrittenCount(); bclXml(buf);
        byte[] xb = buf.WrittenSpan.ToArray();
        buf.ResetWrittenCount(); bclDcs(buf);
        byte[] xd = buf.WrittenSpan.ToArray();

        if (!xw.AsSpan().SequenceEqual(xs))
        {
            throw new InvalidOperationException($"{name} XML writer ({xw.Length} B) vs STX sourcegen ({xs.Length} B) mismatch.");
        }
        if (!xmlCheck(xs))
        {
            throw new InvalidOperationException($"{name} STX round-trip check failed.");
        }
        if (!bclCheck(xb))
        {
            throw new InvalidOperationException($"{name} BCL XmlSerializer round-trip check failed.");
        }
        Console.WriteLine($"  [PASS] {name}: json={js.Length} B, stx-xml={xs.Length} B, bcl-xml={xb.Length} B, dcs={xd.Length} B");
    }

    public static List<InProcRow> RunAll(int warmupMs, int durationMs)
    {
        var rows = new List<InProcRow>();
        int[] threadCounts = Environment.ProcessorCount > 1 ? [1, Environment.ProcessorCount] : [1];

        foreach (int threads in threadCounts)
        {
            Console.WriteLine($"[inproc-ser] Running serialization ladder on {threads} thread(s) ({warmupMs} ms warmup, {durationMs} ms measure)...");
            // Compact 32 B XML (<message>Hello, World!</message>) vs 27 B JSON ({"message":"Hello, World!"})
            rows.Add(MeasureWrite("hello-32", 1, "stx-writer", threads, warmupMs, durationMs, b => TfbSerializers.WriteXmlCompactHello(b, new TfbHelloStruct("Hello, World!"))));
            rows.Add(MeasureWrite("hello-32", 1, "stx-sourcegen", threads, warmupMs, durationMs, b => XmlSerializer.Serialize(b, new TfbCompactHelloMessage { Message = "Hello, World!" }, TfbXmlContext.Default)));
            rows.Add(MeasureWrite("hello-32", 1, "stx-reflection", threads, warmupMs, durationMs, b => XmlSerializer.Serialize(b, new TfbCompactHelloMessage { Message = "Hello, World!" }, TfbSerializers.StxOptions)));
            rows.Add(MeasureWrite("hello-32", 1, "stj-writer", threads, warmupMs, durationMs, b => TfbSerializers.WriteJsonHello(b, new TfbHelloStruct("Hello, World!"))));
            rows.Add(MeasureWrite("hello-32", 1, "stj-sourcegen", threads, warmupMs, durationMs, b => TfbSerializers.WriteStjSourceGen(b, new TfbCompactHelloMessage { Message = "Hello, World!" }, TfbJsonContext.Default.TfbCompactHelloMessage)));
            rows.Add(MeasureWrite("hello-32", 1, "stj-reflection", threads, warmupMs, durationMs, b => TfbSerializers.WriteStjReflection(b, new TfbCompactHelloMessage { Message = "Hello, World!" })));
            rows.Add(MeasureWrite("hello-32", 1, "bcl-xml", threads, warmupMs, durationMs, b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclCompactHello, new TfbCompactHelloMessage { Message = "Hello, World!" })));

            RunSerPayload(rows, "hello-51", 1, threads, warmupMs, durationMs,
                b => TfbSerializers.WriteXmlHello(b, new TfbHelloStruct("Hello, World!")),
                b => XmlSerializer.Serialize(b, new TfbHelloMessage { Message = "Hello, World!" }, TfbXmlContext.Default),
                b => XmlSerializer.Serialize(b, new TfbHelloMessage { Message = "Hello, World!" }, TfbSerializers.StxOptions),
                b => TfbSerializers.WriteJsonHello(b, new TfbHelloStruct("Hello, World!")),
                b => TfbSerializers.WriteStjSourceGen(b, new TfbHelloMessage { Message = "Hello, World!" }, TfbJsonContext.Default.TfbHelloMessage),
                b => TfbSerializers.WriteStjReflection(b, new TfbHelloMessage { Message = "Hello, World!" }),
                b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclHello, new TfbHelloMessage { Message = "Hello, World!" }),
                b => TfbSerializers.WriteDcs(b, TfbSerializers.DcsHello, new TfbHelloMessage { Message = "Hello, World!" }));

            RunSerPayload(rows, "queries-20", 20, threads, warmupMs, durationMs,
                b => TfbSerializers.WriteXmlWorlds(b, TfbFixtures.Queries20),
                b => XmlSerializer.Serialize(b, TfbFixtures.Queries20, TfbXmlContext.Default),
                b => XmlSerializer.Serialize(b, TfbFixtures.Queries20, TfbSerializers.StxOptions),
                b => TfbSerializers.WriteJsonWorlds(b, TfbFixtures.Queries20),
                b => TfbSerializers.WriteStjSourceGen(b, TfbFixtures.Queries20, TfbJsonContext.Default.TfbWorldsResponse),
                b => TfbSerializers.WriteStjReflection(b, TfbFixtures.Queries20),
                b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclWorlds, TfbFixtures.Queries20),
                b => TfbSerializers.WriteDcs(b, TfbSerializers.DcsWorlds, TfbFixtures.Queries20));

            RunSerPayload(rows, "fortunes", 13, threads, warmupMs, durationMs,
                b => TfbSerializers.WriteXmlFortunes(b, TfbFixtures.Fortunes),
                b => XmlSerializer.Serialize(b, TfbFixtures.Fortunes, TfbXmlContext.Default),
                b => XmlSerializer.Serialize(b, TfbFixtures.Fortunes, TfbSerializers.StxOptions),
                b => TfbSerializers.WriteJsonFortunes(b, TfbFixtures.Fortunes),
                b => TfbSerializers.WriteStjSourceGen(b, TfbFixtures.Fortunes, TfbJsonContext.Default.TfbFortunesResponse),
                b => TfbSerializers.WriteStjReflection(b, TfbFixtures.Fortunes),
                b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclFortunes, TfbFixtures.Fortunes),
                b => TfbSerializers.WriteDcs(b, TfbSerializers.DcsFortunes, TfbFixtures.Fortunes));

            RunSerPayload(rows, "camt053-1", 1, threads, warmupMs, durationMs,
                b => TfbSerializers.WriteXmlCamt053(b, TfbFixtures.Camt053_1),
                b => XmlSerializer.Serialize(b, TfbFixtures.Camt053_1, TfbXmlContext.Default),
                b => XmlSerializer.Serialize(b, TfbFixtures.Camt053_1, TfbSerializers.StxOptions),
                b => TfbSerializers.WriteJsonCamt053(b, TfbFixtures.Camt053_1),
                b => TfbSerializers.WriteStjSourceGen(b, TfbFixtures.Camt053_1, TfbJsonContext.Default.Camt053Message),
                b => TfbSerializers.WriteStjReflection(b, TfbFixtures.Camt053_1),
                b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclCamt053, TfbFixtures.Camt053_1),
                b => TfbSerializers.WriteDcs(b, TfbSerializers.DcsCamt053, TfbFixtures.Camt053_1));

            RunSerPayload(rows, "camt053-10", 10, threads, warmupMs, durationMs,
                b => TfbSerializers.WriteXmlCamt053(b, TfbFixtures.Camt053_10),
                b => XmlSerializer.Serialize(b, TfbFixtures.Camt053_10, TfbXmlContext.Default),
                b => XmlSerializer.Serialize(b, TfbFixtures.Camt053_10, TfbSerializers.StxOptions),
                b => TfbSerializers.WriteJsonCamt053(b, TfbFixtures.Camt053_10),
                b => TfbSerializers.WriteStjSourceGen(b, TfbFixtures.Camt053_10, TfbJsonContext.Default.Camt053Message),
                b => TfbSerializers.WriteStjReflection(b, TfbFixtures.Camt053_10),
                b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclCamt053, TfbFixtures.Camt053_10),
                b => TfbSerializers.WriteDcs(b, TfbSerializers.DcsCamt053, TfbFixtures.Camt053_10));

            RunSerPayload(rows, "pain001-10", 10, threads, warmupMs, durationMs,
                b => TfbSerializers.WriteXmlPain001(b, TfbFixtures.Pain001_10),
                b => XmlSerializer.Serialize(b, TfbFixtures.Pain001_10, TfbXmlContext.Default),
                b => XmlSerializer.Serialize(b, TfbFixtures.Pain001_10, TfbSerializers.StxOptions),
                b => TfbSerializers.WriteJsonPain001(b, TfbFixtures.Pain001_10),
                b => TfbSerializers.WriteStjSourceGen(b, TfbFixtures.Pain001_10, TfbJsonContext.Default.Pain001Message),
                b => TfbSerializers.WriteStjReflection(b, TfbFixtures.Pain001_10),
                b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclPain001, TfbFixtures.Pain001_10),
                b => TfbSerializers.WriteDcs(b, TfbSerializers.DcsPain001, TfbFixtures.Pain001_10));

            RunSerPayload(rows, "camt053-100", 100, threads, warmupMs, durationMs,
                b => TfbSerializers.WriteXmlCamt053(b, TfbFixtures.Camt053_100),
                b => XmlSerializer.Serialize(b, TfbFixtures.Camt053_100, TfbXmlContext.Default),
                b => XmlSerializer.Serialize(b, TfbFixtures.Camt053_100, TfbSerializers.StxOptions),
                b => TfbSerializers.WriteJsonCamt053(b, TfbFixtures.Camt053_100),
                b => TfbSerializers.WriteStjSourceGen(b, TfbFixtures.Camt053_100, TfbJsonContext.Default.Camt053Message),
                b => TfbSerializers.WriteStjReflection(b, TfbFixtures.Camt053_100),
                b => TfbSerializers.WriteBclXml(b, TfbSerializers.BclCamt053, TfbFixtures.Camt053_100),
                b => TfbSerializers.WriteDcs(b, TfbSerializers.DcsCamt053, TfbFixtures.Camt053_100));
        }

        // Deserialization comparison (1 thread + all threads) on hello-32 and camt053-10
        byte[] helloXml = XmlSerializer.SerializeToUtf8Bytes(new TfbCompactHelloMessage { Message = "Hello, World!" }, TfbXmlContext.Default);
        byte[] helloJson = JsonSerializer.SerializeToUtf8Bytes(new TfbCompactHelloMessage { Message = "Hello, World!" }, TfbJsonContext.Default.TfbCompactHelloMessage);
        byte[] camt10Xml = XmlSerializer.SerializeToUtf8Bytes(TfbFixtures.Camt053_10, TfbXmlContext.Default);
        byte[] camt10Json = JsonSerializer.SerializeToUtf8Bytes(TfbFixtures.Camt053_10, TfbJsonContext.Default.Camt053Message);

        foreach (int threads in threadCounts)
        {
            Console.WriteLine($"[inproc-deser] Running deserialization comparison on {threads} thread(s)...");
            rows.Add(Measure("inproc-deser", "hello-32", 1, "stx-sourcegen", threads, helloXml.Length, warmupMs, durationMs,
                () => _ = TfbSerializers.ReadStxSourceGen<TfbCompactHelloMessage>(helloXml)));
            rows.Add(Measure("inproc-deser", "hello-32", 1, "stx-reflection", threads, helloXml.Length, warmupMs, durationMs,
                () => _ = TfbSerializers.ReadStxReflection<TfbCompactHelloMessage>(helloXml)));
            rows.Add(Measure("inproc-deser", "hello-32", 1, "stj-sourcegen", threads, helloJson.Length, warmupMs, durationMs,
                () => _ = TfbSerializers.ReadStjSourceGen<TfbCompactHelloMessage>(helloJson)));
            rows.Add(Measure("inproc-deser", "hello-32", 1, "stj-reflection", threads, helloJson.Length, warmupMs, durationMs,
                () => _ = TfbSerializers.ReadStjReflection<TfbCompactHelloMessage>(helloJson)));
            rows.Add(Measure("inproc-deser", "hello-32", 1, "bcl-xml", threads, helloXml.Length, warmupMs, durationMs,
                () => _ = TfbSerializers.ReadBclXml<TfbCompactHelloMessage>(helloXml, TfbSerializers.BclCompactHello)));

            rows.Add(Measure("inproc-deser", "camt053-10", 10, "stx-sourcegen", threads, camt10Xml.Length, warmupMs, durationMs,
                () => _ = TfbSerializers.ReadStxSourceGen<Camt053Message>(camt10Xml)));
            rows.Add(Measure("inproc-deser", "camt053-10", 10, "stx-reflection", threads, camt10Xml.Length, warmupMs, durationMs,
                () => _ = TfbSerializers.ReadStxReflection<Camt053Message>(camt10Xml)));
            rows.Add(Measure("inproc-deser", "camt053-10", 10, "stj-sourcegen", threads, camt10Json.Length, warmupMs, durationMs,
                () => _ = TfbSerializers.ReadStjSourceGen<Camt053Message>(camt10Json)));
            rows.Add(Measure("inproc-deser", "camt053-10", 10, "stj-reflection", threads, camt10Json.Length, warmupMs, durationMs,
                () => _ = TfbSerializers.ReadStjReflection<Camt053Message>(camt10Json)));
            rows.Add(Measure("inproc-deser", "camt053-10", 10, "bcl-xml", threads, camt10Xml.Length, warmupMs, durationMs,
                () => _ = TfbSerializers.ReadBclXml<Camt053Message>(camt10Xml, TfbSerializers.BclCamt053)));
        }

        return rows;
    }

    private static void RunSerPayload(
        List<InProcRow> rows,
        string payload,
        int txCount,
        int threads,
        int warmupMs,
        int durationMs,
        Action<ArrayBufferWriter<byte>> stxWriter,
        Action<ArrayBufferWriter<byte>> stxSg,
        Action<ArrayBufferWriter<byte>> stxRefl,
        Action<ArrayBufferWriter<byte>> stjWriter,
        Action<ArrayBufferWriter<byte>> stjSg,
        Action<ArrayBufferWriter<byte>> stjRefl,
        Action<ArrayBufferWriter<byte>> bclXml,
        Action<ArrayBufferWriter<byte>> bclDcs)
    {
        rows.Add(MeasureWrite(payload, txCount, "stx-writer", threads, warmupMs, durationMs, stxWriter));
        rows.Add(MeasureWrite(payload, txCount, "stx-sourcegen", threads, warmupMs, durationMs, stxSg));
        rows.Add(MeasureWrite(payload, txCount, "stx-reflection", threads, warmupMs, durationMs, stxRefl));
        rows.Add(MeasureWrite(payload, txCount, "stj-writer", threads, warmupMs, durationMs, stjWriter));
        rows.Add(MeasureWrite(payload, txCount, "stj-sourcegen", threads, warmupMs, durationMs, stjSg));
        rows.Add(MeasureWrite(payload, txCount, "stj-reflection", threads, warmupMs, durationMs, stjRefl));
        rows.Add(MeasureWrite(payload, txCount, "bcl-xml", threads, warmupMs, durationMs, bclXml));
        rows.Add(MeasureWrite(payload, txCount, "bcl-dcs", threads, warmupMs, durationMs, bclDcs));
    }

    private static InProcRow MeasureWrite(
        string payload,
        int txCount,
        string engine,
        int threads,
        int warmupMs,
        int durationMs,
        Action<ArrayBufferWriter<byte>> action)
    {
        var probe = new ArrayBufferWriter<byte>(8192);
        action(probe);
        int wireBytes = probe.WrittenCount;

        if (threads == 1)
        {
            var buf = new ArrayBufferWriter<byte>(Math.Max(8192, wireBytes + 1024));
            long warmupEnd = Stopwatch.GetTimestamp() + (long)(warmupMs * (Stopwatch.Frequency / 1000.0));
            do
            {
                buf.ResetWrittenCount();
                action(buf);
            }
            while (Stopwatch.GetTimestamp() < warmupEnd);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            int g0 = GC.CollectionCount(0);
            int g1 = GC.CollectionCount(1);
            int g2 = GC.CollectionCount(2);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            long end = start + (long)(durationMs * (Stopwatch.Frequency / 1000.0));
            long ops = 0;

            do
            {
                for (int i = 0; i < 64; i++)
                {
                    buf.ResetWrittenCount();
                    action(buf);
                }
                ops += 64;
            }
            while (Stopwatch.GetTimestamp() < end);

            double elapsedSec = Stopwatch.GetElapsedTime(start).TotalSeconds;
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            return BuildRow("inproc-ser", payload, txCount, engine, 1, wireBytes, ops, elapsedSec, allocDelta,
                GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2);
        }

        // Multi-threaded aggregate throughput
        long opsTotal = 0;
        long allocTotal = 0;
        int mg0 = 0, mg1 = 0, mg2 = 0;
        long mtStart = 0;
        double mtElapsedSec = 0;
        using var ready = new CountdownEvent(threads);
        using var go = new ManualResetEventSlim(false);
        using var done = new ManualResetEventSlim(false);
        long stopFlag = 0;

        var workers = new Task[threads];
        for (int t = 0; t < threads; t++)
        {
            workers[t] = Task.Factory.StartNew(() =>
            {
                var buf = new ArrayBufferWriter<byte>(Math.Max(8192, wireBytes + 1024));
                long warmupEnd = Stopwatch.GetTimestamp() + (long)(warmupMs * (Stopwatch.Frequency / 1000.0));
                do
                {
                    buf.ResetWrittenCount();
                    action(buf);
                }
                while (Stopwatch.GetTimestamp() < warmupEnd);

                ready.Signal();
                go.Wait();

                long localAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                long localOps = 0;
                while (Volatile.Read(ref stopFlag) == 0)
                {
                    for (int i = 0; i < 64; i++)
                    {
                        buf.ResetWrittenCount();
                        action(buf);
                    }
                    localOps += 64;
                }
                Interlocked.Add(ref allocTotal, GC.GetAllocatedBytesForCurrentThread() - localAllocBefore);
                Interlocked.Add(ref opsTotal, localOps);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        WaitForWorkersReady(ready, () =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            mg0 = GC.CollectionCount(0);
            mg1 = GC.CollectionCount(1);
            mg2 = GC.CollectionCount(2);
            mtStart = Stopwatch.GetTimestamp();
            go.Set();
        }, durationMs, () => Volatile.Write(ref stopFlag, 1), done, workers, out mtElapsedSec, mtStartRef: () => mtStart);

        return BuildRow("inproc-ser", payload, txCount, engine, threads, wireBytes, opsTotal, mtElapsedSec, allocTotal,
            GC.CollectionCount(0) - mg0, GC.CollectionCount(1) - mg1, GC.CollectionCount(2) - mg2);
    }

    private static InProcRow Measure(
        string section,
        string payload,
        int txCount,
        string engine,
        int threads,
        int wireBytes,
        int warmupMs,
        int durationMs,
        Action action)
    {
        if (threads == 1)
        {
            long warmupEnd = Stopwatch.GetTimestamp() + (long)(warmupMs * (Stopwatch.Frequency / 1000.0));
            do { action(); } while (Stopwatch.GetTimestamp() < warmupEnd);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            int g0 = GC.CollectionCount(0);
            int g1 = GC.CollectionCount(1);
            int g2 = GC.CollectionCount(2);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            long end = start + (long)(durationMs * (Stopwatch.Frequency / 1000.0));
            long ops = 0;

            do
            {
                for (int i = 0; i < 64; i++)
                {
                    action();
                }
                ops += 64;
            }
            while (Stopwatch.GetTimestamp() < end);

            double elapsedSec = Stopwatch.GetElapsedTime(start).TotalSeconds;
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            return BuildRow(section, payload, txCount, engine, 1, wireBytes, ops, elapsedSec, allocDelta,
                GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2);
        }

        long opsTotal = 0;
        long allocTotal = 0;
        int mg0 = 0, mg1 = 0, mg2 = 0;
        long mtStart = 0;
        using var ready = new CountdownEvent(threads);
        using var go = new ManualResetEventSlim(false);
        using var done = new ManualResetEventSlim(false);
        long stopFlag = 0;

        var workers = new Task[threads];
        for (int t = 0; t < threads; t++)
        {
            workers[t] = Task.Factory.StartNew(() =>
            {
                long warmupEnd = Stopwatch.GetTimestamp() + (long)(warmupMs * (Stopwatch.Frequency / 1000.0));
                do { action(); } while (Stopwatch.GetTimestamp() < warmupEnd);

                ready.Signal();
                go.Wait();

                long localAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                long localOps = 0;
                while (Volatile.Read(ref stopFlag) == 0)
                {
                    for (int i = 0; i < 64; i++)
                    {
                        action();
                    }
                    localOps += 64;
                }
                Interlocked.Add(ref allocTotal, GC.GetAllocatedBytesForCurrentThread() - localAllocBefore);
                Interlocked.Add(ref opsTotal, localOps);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        WaitForWorkersReady(ready, () =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            mg0 = GC.CollectionCount(0);
            mg1 = GC.CollectionCount(1);
            mg2 = GC.CollectionCount(2);
            mtStart = Stopwatch.GetTimestamp();
            go.Set();
        }, durationMs, () => Volatile.Write(ref stopFlag, 1), done, workers, out double mtElapsedSec, () => mtStart);

        return BuildRow(section, payload, txCount, engine, threads, wireBytes, opsTotal, mtElapsedSec, allocTotal,
            GC.CollectionCount(0) - mg0, GC.CollectionCount(1) - mg1, GC.CollectionCount(2) - mg2);
    }

    private static void WaitForWorkersReady(
        CountdownEvent ready,
        Action startWindow,
        int durationMs,
        Action signalStop,
        ManualResetEventSlim done,
        Task[] workers,
        out double elapsedSec,
        Func<long> mtStartRef)
    {
        _ = done;
        ready.Wait();
        startWindow();
        Thread.Sleep(durationMs);
        signalStop();
        Task.WaitAll(workers);
        elapsedSec = Stopwatch.GetElapsedTime(mtStartRef()).TotalSeconds;
    }

    private static InProcRow BuildRow(
        string section,
        string payload,
        int txCount,
        string engine,
        int threads,
        int wireBytes,
        long ops,
        double elapsedSec,
        long allocDelta,
        int g0,
        int g1,
        int g2)
    {
        double opsPerSec = ops / elapsedSec;
        double meanNs = (elapsedSec * 1_000_000_000.0) / ops;
        double txPerSec = opsPerSec * txCount;
        double mibPerSec = (opsPerSec * wireBytes) / (1024.0 * 1024.0);
        double bytesPerOp = allocDelta / (double)ops;
        return new InProcRow(section, payload, txCount, engine, threads, wireBytes, meanNs, opsPerSec, txPerSec, mibPerSec, bytesPerOp, g0, g1, g2);
    }
}
