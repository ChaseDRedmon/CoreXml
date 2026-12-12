using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Xml;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.CoreWCF.Tests;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
foreach (var assembly in new[] { typeof(SoapLayoutHost).Assembly, typeof(UseSystemTextXmlAttribute).Assembly,
    typeof(XmlSerializer).Assembly, typeof(CoreWCF.Channels.Message).Assembly })
{
    Console.Error.WriteLine($"{assembly.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location)))}");
}
Console.WriteLine("runtime,cpus,soap,addressing,codepage,mode,sample,ops,request_bytes,reply_bytes,us_op,managed_B_op,gen0,gen1,gen2");
foreach (int soap in new[] { 11, 12 })
foreach (int addressing in new[] { 0, 10, 2004 })
foreach (int codePage in new[] { 65001, 1200, 1201 })
{
    var version = SoapLayoutHost.Version(soap, addressing);
    var encoding = SoapLayoutHost.Codec(codePage);
    await using var app = SoapLayoutHost.Create(version, encoding);
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var modes = SoapLayoutHost.Modes;
    var endpoints = modes.Select(mode => new Uri(client.BaseAddress, mode)).ToArray();
    int[] replies = new int[modes.Length];
    long[] requests = new long[modes.Length];

    async Task Call(int index, bool verify)
    {
        using var request = SoapLayoutHost.Request(endpoints[index], version, encoding, out string id);
        using var response = await client.SendAsync(request);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        if (verify)
        {
            SoapLayoutHost.Verify(response, bytes, version, encoding, id);
            if (replies[index] == 0)
            {
                replies[index] = bytes.Length;
                requests[index] = request.Content.Headers.ContentLength.Value;
            }
        }
        if (!response.IsSuccessStatusCode || bytes.Length != replies[index] ||
            request.Content.Headers.ContentLength != requests[index])
            throw new InvalidDataException("Response status or wire length changed.");
    }

    for (int j = 0; j < modes.Length; j++)
    {
        await Call(j, true);
        for (int i = 0; i < 64; i++) await Call(j, false);
    }
    for (int sample = 0; sample < 3; sample++)
    for (int r = 0; r < modes.Length; r++)
    {
        int j = (r + sample) % modes.Length;
        const int ops = 128;
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        long before = GC.GetTotalAllocatedBytes(true);
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < ops; i++) await Call(j, false);
        long stop = Stopwatch.GetTimestamp();
        long allocated = GC.GetTotalAllocatedBytes(true) - before;
        int c0 = GC.CollectionCount(0) - g0, c1 = GC.CollectionCount(1) - g1, c2 = GC.CollectionCount(2) - g2;
        double us = (stop - start) * 1e6 / Stopwatch.Frequency / ops;
        Console.WriteLine($"{Environment.Version},{Environment.ProcessorCount},{soap},{addressing},{codePage},{modes[j]}," +
            $"{sample},{ops},{requests[j]},{replies[j]},{us:F3},{allocated / (double)ops:F2},{c0},{c1},{c2}");
    }
    for (int j = 0; j < modes.Length; j++) await Call(j, true);
    await app.StopAsync();
}
