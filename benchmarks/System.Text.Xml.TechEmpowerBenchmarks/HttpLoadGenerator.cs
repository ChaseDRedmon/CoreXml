using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SystemTextXml.TechEmpowerBenchmarks;

internal sealed record HttpBenchRow(
    string Section,
    string Payload,
    int TxCount,
    string Engine,
    int Connections,
    int WireBytes,
    double ReqPerSec,
    double TxPerSec,
    double MiBPerSec,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double ServerBytesPerReq,
    int ServerGen0,
    int ServerGen1,
    int ServerGen2,
    double ServerRssMiB);

internal static class HttpLoadGenerator
{
    private const int SampleCapacityPerWorker = 4096;

    private static ReadOnlySpan<byte> HeaderTerminator => "\r\n\r\n"u8;
    private static ReadOnlySpan<byte> ContentLengthHeader => "content-length:"u8;
    private static ReadOnlySpan<byte> TransferEncodingHeader => "transfer-encoding:"u8;
    private static ReadOnlySpan<byte> ChunkedValue => "chunked"u8;
    private static ReadOnlySpan<byte> ServerHeader => "server:"u8;
    private static ReadOnlySpan<byte> DateHeader => "date:"u8;
    private static ReadOnlySpan<byte> ContentTypeHeader => "content-type:"u8;

    private sealed class ConnBuffer
    {
        public readonly byte[] Data = new byte[65536];
        public int Start;
        public int Length;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct ServerMetrics(long AllocBytes, int Gen0, int Gen1, int Gen2, long WorkingSetBytes);

    public static async Task VerifyEndpointAsync(
        int port,
        string path,
        string expectedContentTypeContains,
        Action<ReadOnlyMemory<byte>> validateBody)
    {
        using Socket sock = await ConnectAsync(port).ConfigureAwait(false);
        byte[] req = BuildRequestBytes(path);
        byte[] buf = new byte[65536];
        var bodyOut = new MemoryStream();
        await SendAsync(sock, req).ConfigureAwait(false);

        int headLen = 0;
        int filled = 0;
        while (true)
        {
            int n = await sock.ReceiveAsync(buf.AsMemory(filled), SocketFlags.None).ConfigureAwait(false);
            if (n == 0)
            {
                throw new InvalidOperationException($"Unexpected EOF verifying {path}");
            }
            filled += n;
            int idx = buf.AsSpan(0, filled).IndexOf(HeaderTerminator);
            if (idx >= 0)
            {
                headLen = idx + 4;
                break;
            }
        }

        ReadOnlySpan<byte> headers = buf.AsSpan(0, headLen);
        ParseHeaders(headers, out int statusCode, out int contentLength, out bool chunked, out bool hasServer, out bool hasDate, out string contentType);
        if (statusCode != 200)
        {
            throw new InvalidOperationException($"{path} returned HTTP {statusCode}");
        }
        if (!hasServer || !hasDate)
        {
            throw new InvalidOperationException($"{path} missing required TFB Server ({hasServer}) or Date ({hasDate}) header.");
        }
        if (!contentType.Contains(expectedContentTypeContains, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{path} expected Content-Type containing '{expectedContentTypeContains}', got '{contentType}'.");
        }

        int leftover = filled - headLen;
        if (chunked)
        {
            await ReadChunkedBodyAsync(sock, buf, headLen, leftover, bodyOut).ConfigureAwait(false);
        }
        else if (contentLength >= 0)
        {
            bodyOut.Write(buf, headLen, Math.Min(leftover, contentLength));
            while (bodyOut.Length < contentLength)
            {
                int n = await sock.ReceiveAsync(buf.AsMemory(), SocketFlags.None).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new InvalidOperationException($"Truncated body verifying {path}");
                }
                int take = (int)Math.Min(n, contentLength - bodyOut.Length);
                bodyOut.Write(buf, 0, take);
            }
        }
        else
        {
            throw new InvalidOperationException($"{path} lacked both Content-Length and chunked framing.");
        }

        validateBody(bodyOut.ToArray());
    }

    public static async Task<HttpBenchRow> MeasureAsync(
        int port,
        string section,
        string payload,
        int txCount,
        string engine,
        string path,
        int connections,
        int warmupMs,
        int durationMs)
    {
        // Clean server GC before starting this benchmark window.
        _ = await GetStringAsync(port, "/__gc").ConfigureAwait(false);

        byte[] reqBytes = BuildRequestBytes(path);
        long stopWarmup = 0;
        long measuring = 0;
        long stopMeasure = 0;

        long totalRequests = 0;
        long totalBodyBytes = 0;
        long firstWireBytes = 0;
        var workerSamples = new long[connections][];
        var workerSampleCounts = new int[connections];
        int readyCount = 0;
        var warmupDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = new Task[connections];
        for (int c = 0; c < connections; c++)
        {
            int idx = c;
            var samples = new long[SampleCapacityPerWorker];
            workerSamples[idx] = samples;

            tasks[idx] = Task.Run(async () =>
            {
                using Socket sock = await ConnectAsync(port).ConfigureAwait(false);
                var cb = new ConnBuffer();

                // Warmup loop
                while (Volatile.Read(ref stopWarmup) == 0)
                {
                    int bodyBytes = await ExecuteOneAsync(sock, reqBytes, cb).ConfigureAwait(false);
                    if (Volatile.Read(ref firstWireBytes) == 0)
                    {
                        Volatile.Write(ref firstWireBytes, bodyBytes);
                    }
                }

                if (Interlocked.Increment(ref readyCount) == connections)
                {
                    warmupDone.TrySetResult();
                }

                while (Volatile.Read(ref measuring) == 0)
                {
                    await Task.Yield();
                }

                long localReqs = 0;
                long localBytes = 0;
                int sampleIdx = 0;
                int sampleStep = 0;

                while (Volatile.Read(ref stopMeasure) == 0)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    int bodyBytes = await ExecuteOneAsync(sock, reqBytes, cb).ConfigureAwait(false);
                    long elapsedTicks = Stopwatch.GetTimestamp() - t0;

                    localReqs++;
                    localBytes += bodyBytes;
                    if ((sampleStep++ & 7) == 0 && sampleIdx < SampleCapacityPerWorker)
                    {
                        samples[sampleIdx++] = elapsedTicks;
                    }
                }

                Interlocked.Add(ref totalRequests, localReqs);
                Interlocked.Add(ref totalBodyBytes, localBytes);
                workerSampleCounts[idx] = sampleIdx;
            });
        }

        await Task.Delay(warmupMs).ConfigureAwait(false);
        Volatile.Write(ref stopWarmup, 1);
        await warmupDone.Task.ConfigureAwait(false);

        ServerMetrics before = ParseMetrics(await GetStringAsync(port, "/__metrics").ConfigureAwait(false));
        long startTs = Stopwatch.GetTimestamp();
        Volatile.Write(ref measuring, 1);

        await Task.Delay(durationMs).ConfigureAwait(false);
        Volatile.Write(ref stopMeasure, 1);
        await Task.WhenAll(tasks).ConfigureAwait(false);

        double elapsedSec = Stopwatch.GetElapsedTime(startTs).TotalSeconds;
        ServerMetrics after = ParseMetrics(await GetStringAsync(port, "/__metrics").ConfigureAwait(false));

        int totalSamples = 0;
        for (int c = 0; c < connections; c++)
        {
            totalSamples += workerSampleCounts[c];
        }
        long[] merged = new long[totalSamples];
        int pos = 0;
        for (int c = 0; c < connections; c++)
        {
            int count = workerSampleCounts[c];
            Array.Copy(workerSamples[c], 0, merged, pos, count);
            pos += count;
        }
        Array.Sort(merged);

        double ticksToMs = 1000.0 / Stopwatch.Frequency;
        double p50 = merged.Length > 0 ? merged[(int)((merged.Length - 1) * 0.50)] * ticksToMs : 0;
        double p95 = merged.Length > 0 ? merged[(int)((merged.Length - 1) * 0.95)] * ticksToMs : 0;
        double p99 = merged.Length > 0 ? merged[(int)((merged.Length - 1) * 0.99)] * ticksToMs : 0;

        int wireBytes = totalRequests > 0 ? (int)(totalBodyBytes / totalRequests) : (int)firstWireBytes;
        double reqPerSec = totalRequests / elapsedSec;
        double txPerSec = reqPerSec * txCount;
        double mibPerSec = (totalBodyBytes / (1024.0 * 1024.0)) / elapsedSec;
        long rawAllocDelta = after.AllocBytes - before.AllocBytes;
        double serverBytesPerReq;
        if (rawAllocDelta < 0)
        {
            serverBytesPerReq = double.NaN;
            Console.Error.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"WARNING: Negative server allocation delta ({rawAllocDelta} B) for {section}/{payload}/{engine} at c={connections} ({path}); marking server bytes/req as INVALID. Known issue dotnet/runtime#118826 affects .NET 10 Server GC with DATAS enabled; set DOTNET_GCDynamicAdaptationMode=0."));
        }
        else
        {
            serverBytesPerReq = totalRequests > 0 ? rawAllocDelta / (double)totalRequests : 0;
        }

        return new HttpBenchRow(
            section,
            payload,
            txCount,
            engine,
            connections,
            wireBytes,
            reqPerSec,
            txPerSec,
            mibPerSec,
            p50,
            p95,
            p99,
            serverBytesPerReq,
            after.Gen0 - before.Gen0,
            after.Gen1 - before.Gen1,
            after.Gen2 - before.Gen2,
            after.WorkingSetBytes / (1024.0 * 1024.0));
    }

    private static async Task<int> ExecuteOneAsync(Socket sock, byte[] reqBytes, ConnBuffer cb)
    {
        await SendAsync(sock, reqBytes).ConfigureAwait(false);

        int headEnd;
        while (true)
        {
            if (cb.Length > 0)
            {
                int idx = cb.Data.AsSpan(cb.Start, cb.Length).IndexOf(HeaderTerminator);
                if (idx >= 0)
                {
                    headEnd = idx + 4;
                    break;
                }
            }
            if (cb.Start > 0 && cb.Length > 0)
            {
                Buffer.BlockCopy(cb.Data, cb.Start, cb.Data, 0, cb.Length);
                cb.Start = 0;
            }
            else if (cb.Length == 0)
            {
                cb.Start = 0;
            }
            if (cb.Start + cb.Length == cb.Data.Length)
            {
                throw new InvalidOperationException("HTTP response header exceeded 64 KiB buffer.");
            }
            int n = await sock.ReceiveAsync(cb.Data.AsMemory(cb.Start + cb.Length), SocketFlags.None).ConfigureAwait(false);
            if (n == 0)
            {
                throw new IOException("Server closed keep-alive connection unexpectedly.");
            }
            cb.Length += n;
        }

        ReadOnlySpan<byte> headers = cb.Data.AsSpan(cb.Start, headEnd);
        ParseHeaders(headers, out int statusCode, out int contentLength, out bool chunked, out _, out _, out _);
        if (statusCode != 200)
        {
            throw new InvalidOperationException($"Unexpected HTTP status {statusCode}");
        }

        cb.Start += headEnd;
        cb.Length -= headEnd;

        if (contentLength >= 0)
        {
            int remaining = contentLength;
            if (cb.Length >= remaining)
            {
                cb.Start += remaining;
                cb.Length -= remaining;
                return contentLength;
            }
            remaining -= cb.Length;
            cb.Start = 0;
            cb.Length = 0;
            while (remaining > 0)
            {
                int n = await sock.ReceiveAsync(cb.Data.AsMemory(), SocketFlags.None).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new IOException("Unexpected EOF reading Content-Length body.");
                }
                if (n >= remaining)
                {
                    cb.Start = remaining;
                    cb.Length = n - remaining;
                    remaining = 0;
                }
                else
                {
                    remaining -= n;
                }
            }
            return contentLength;
        }

        if (chunked)
        {
            return await SkipChunkedBodyAsync(sock, cb).ConfigureAwait(false);
        }

        throw new InvalidOperationException("Response lacks Content-Length and Transfer-Encoding: chunked.");
    }

    private static async Task<int> SkipChunkedBodyAsync(Socket sock, ConnBuffer cb)
    {
        int totalBody = 0;
        while (true)
        {
            int crlf;
            while (true)
            {
                crlf = cb.Length >= 2 ? cb.Data.AsSpan(cb.Start, cb.Length).IndexOf("\r\n"u8) : -1;
                if (crlf >= 0)
                {
                    break;
                }
                if (cb.Start > 0 && cb.Length > 0)
                {
                    Buffer.BlockCopy(cb.Data, cb.Start, cb.Data, 0, cb.Length);
                    cb.Start = 0;
                }
                else if (cb.Length == 0)
                {
                    cb.Start = 0;
                }
                int n = await sock.ReceiveAsync(cb.Data.AsMemory(cb.Start + cb.Length), SocketFlags.None).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new IOException("Unexpected EOF reading chunk size.");
                }
                cb.Length += n;
            }

            int chunkSize = ParseHexChunkSize(cb.Data.AsSpan(cb.Start, crlf));
            cb.Start += crlf + 2;
            cb.Length -= crlf + 2;

            int remaining = chunkSize;
            while (remaining > 0)
            {
                if (cb.Length == 0)
                {
                    cb.Start = 0;
                    int n = await sock.ReceiveAsync(cb.Data.AsMemory(), SocketFlags.None).ConfigureAwait(false);
                    if (n == 0)
                    {
                        throw new IOException("Unexpected EOF reading chunk payload.");
                    }
                    cb.Length = n;
                }
                int take = Math.Min(cb.Length, remaining);
                cb.Start += take;
                cb.Length -= take;
                remaining -= take;
            }

            // Consume trailing CRLF
            while (cb.Length < 2)
            {
                if (cb.Start > 0 && cb.Length > 0)
                {
                    Buffer.BlockCopy(cb.Data, cb.Start, cb.Data, 0, cb.Length);
                    cb.Start = 0;
                }
                else if (cb.Length == 0)
                {
                    cb.Start = 0;
                }
                int n = await sock.ReceiveAsync(cb.Data.AsMemory(cb.Start + cb.Length), SocketFlags.None).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new IOException("Unexpected EOF reading chunk terminator.");
                }
                cb.Length += n;
            }
            cb.Start += 2;
            cb.Length -= 2;

            if (chunkSize == 0)
            {
                return totalBody;
            }
            totalBody += chunkSize;
        }
    }

    private static async Task ReadChunkedBodyAsync(Socket sock, byte[] buf, int start, int len, MemoryStream output)
    {
        while (true)
        {
            int crlf;
            while (true)
            {
                crlf = len >= 2 ? buf.AsSpan(start, len).IndexOf("\r\n"u8) : -1;
                if (crlf >= 0)
                {
                    break;
                }
                if (start > 0 && len > 0)
                {
                    Buffer.BlockCopy(buf, start, buf, 0, len);
                    start = 0;
                }
                else if (len == 0)
                {
                    start = 0;
                }
                int n = await sock.ReceiveAsync(buf.AsMemory(start + len), SocketFlags.None).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new IOException("Unexpected EOF reading chunk size.");
                }
                len += n;
            }

            int chunkSize = ParseHexChunkSize(buf.AsSpan(start, crlf));
            start += crlf + 2;
            len -= crlf + 2;

            int remaining = chunkSize;
            while (remaining > 0)
            {
                if (len == 0)
                {
                    start = 0;
                    len = await sock.ReceiveAsync(buf.AsMemory(), SocketFlags.None).ConfigureAwait(false);
                    if (len == 0)
                    {
                        throw new IOException("Unexpected EOF reading chunk body.");
                    }
                }
                int take = Math.Min(len, remaining);
                output.Write(buf, start, take);
                start += take;
                len -= take;
                remaining -= take;
            }

            // Consume trailing CRLF
            while (len < 2)
            {
                if (start > 0 && len > 0)
                {
                    Buffer.BlockCopy(buf, start, buf, 0, len);
                    start = 0;
                }
                else if (len == 0)
                {
                    start = 0;
                }
                int n = await sock.ReceiveAsync(buf.AsMemory(start + len), SocketFlags.None).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new IOException("Unexpected EOF reading chunk terminator.");
                }
                len += n;
            }
            start += 2;
            len -= 2;

            if (chunkSize == 0)
            {
                return;
            }
        }
    }

    private static int ParseHexChunkSize(ReadOnlySpan<byte> line)
    {
        int semi = line.IndexOf((byte)';');
        if (semi >= 0)
        {
            line = line[..semi];
        }
        line = TrimAsciiWhitespace(line);
        int value = 0;
        foreach (byte b in line)
        {
            int digit = b switch
            {
                >= (byte)'0' and <= (byte)'9' => b - '0',
                >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
                >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
                _ => throw new FormatException($"Invalid hex chunk byte 0x{b:X2}"),
            };
            value = (value << 4) | digit;
        }
        return value;
    }

    private static void ParseHeaders(
        ReadOnlySpan<byte> headers,
        out int statusCode,
        out int contentLength,
        out bool chunked,
        out bool hasServer,
        out bool hasDate,
        out string contentType)
    {
        statusCode = 0;
        contentLength = -1;
        chunked = false;
        hasServer = false;
        hasDate = false;
        contentType = string.Empty;

        int firstEnd = headers.IndexOf("\r\n"u8);
        if (firstEnd < 12)
        {
            return;
        }
        ReadOnlySpan<byte> statusLine = headers[..firstEnd];
        // "HTTP/1.1 200 OK"
        if (statusLine.Length >= 12 &&
            statusLine[9] is >= (byte)'0' and <= (byte)'9' &&
            statusLine[10] is >= (byte)'0' and <= (byte)'9' &&
            statusLine[11] is >= (byte)'0' and <= (byte)'9')
        {
            statusCode = ((statusLine[9] - '0') * 100) + ((statusLine[10] - '0') * 10) + (statusLine[11] - '0');
        }

        ReadOnlySpan<byte> rest = headers[(firstEnd + 2)..];
        while (!rest.IsEmpty)
        {
            int lineEnd = rest.IndexOf("\r\n"u8);
            if (lineEnd <= 0)
            {
                break;
            }
            ReadOnlySpan<byte> line = rest[..lineEnd];
            rest = rest[(lineEnd + 2)..];

            if (StartsWithIgnoreCase(line, ContentLengthHeader))
            {
                ReadOnlySpan<byte> val = TrimAsciiWhitespace(line[ContentLengthHeader.Length..]);
                int parsed = 0;
                foreach (byte b in val)
                {
                    if (b is >= (byte)'0' and <= (byte)'9')
                    {
                        parsed = (parsed * 10) + (b - '0');
                    }
                }
                contentLength = parsed;
            }
            else if (StartsWithIgnoreCase(line, TransferEncodingHeader))
            {
                ReadOnlySpan<byte> val = TrimAsciiWhitespace(line[TransferEncodingHeader.Length..]);
                if (ContainsIgnoreCase(val, ChunkedValue))
                {
                    chunked = true;
                }
            }
            else if (StartsWithIgnoreCase(line, ServerHeader))
            {
                hasServer = true;
            }
            else if (StartsWithIgnoreCase(line, DateHeader))
            {
                hasDate = true;
            }
            else if (StartsWithIgnoreCase(line, ContentTypeHeader))
            {
                contentType = Encoding.ASCII.GetString(TrimAsciiWhitespace(line[ContentTypeHeader.Length..]));
            }
        }
    }

    private static bool StartsWithIgnoreCase(ReadOnlySpan<byte> span, ReadOnlySpan<byte> lowerAsciiPrefix)
    {
        if (span.Length < lowerAsciiPrefix.Length)
        {
            return false;
        }
        for (int i = 0; i < lowerAsciiPrefix.Length; i++)
        {
            if ((span[i] | 0x20) != lowerAsciiPrefix[i] && span[i] != lowerAsciiPrefix[i])
            {
                return false;
            }
        }
        return true;
    }

    private static bool ContainsIgnoreCase(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> lowerAsciiNeedle)
    {
        for (int i = 0; i <= haystack.Length - lowerAsciiNeedle.Length; i++)
        {
            if (StartsWithIgnoreCase(haystack[i..], lowerAsciiNeedle))
            {
                return true;
            }
        }
        return false;
    }

    private static ReadOnlySpan<byte> TrimAsciiWhitespace(ReadOnlySpan<byte> span)
    {
        int s = 0;
        while (s < span.Length && span[s] is (byte)' ' or (byte)'\t')
        {
            s++;
        }
        int e = span.Length;
        while (e > s && span[e - 1] is (byte)' ' or (byte)'\t')
        {
            e--;
        }
        return span[s..e];
    }

    private static byte[] BuildRequestBytes(string path) =>
        Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: keep-alive\r\n\r\n");

    private static async Task<Socket> ConnectAsync(int port)
    {
        var sock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        await sock.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
        return sock;
    }

    private static async ValueTask SendAsync(Socket sock, ReadOnlyMemory<byte> data)
    {
        int sent = 0;
        while (sent < data.Length)
        {
            sent += await sock.SendAsync(data[sent..], SocketFlags.None).ConfigureAwait(false);
        }
    }

    private static async Task<string> GetStringAsync(int port, string path)
    {
        using Socket sock = await ConnectAsync(port).ConfigureAwait(false);
        byte[] req = Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
        await SendAsync(sock, req).ConfigureAwait(false);
        byte[] buf = new byte[4096];
        using var ms = new MemoryStream();
        while (true)
        {
            int n = await sock.ReceiveAsync(buf.AsMemory(), SocketFlags.None).ConfigureAwait(false);
            if (n == 0)
            {
                break;
            }
            ms.Write(buf, 0, n);
        }
        ReadOnlySpan<byte> all = ms.GetBuffer().AsSpan(0, (int)ms.Length);
        int idx = all.IndexOf(HeaderTerminator);
        return idx >= 0 ? Encoding.UTF8.GetString(all[(idx + 4)..]) : string.Empty;
    }

    private static ServerMetrics ParseMetrics(string text)
    {
        string[] parts = text.Trim().Split(',');
        return new ServerMetrics(
            long.Parse(parts[0], CultureInfo.InvariantCulture),
            int.Parse(parts[1], CultureInfo.InvariantCulture),
            int.Parse(parts[2], CultureInfo.InvariantCulture),
            int.Parse(parts[3], CultureInfo.InvariantCulture),
            long.Parse(parts[4], CultureInfo.InvariantCulture));
    }
}
