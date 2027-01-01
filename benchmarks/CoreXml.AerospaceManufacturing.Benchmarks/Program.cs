using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using CoreXml.Manufacturing;
using CoreXml.Packaging.Zip;
using CoreXml.S1000D;
using BclXmlReader = System.Xml.XmlReader;
using BclXmlReaderSettings = System.Xml.XmlReaderSettings;
using BclDtdProcessing = System.Xml.DtdProcessing;
using BclXmlNodeType = System.Xml.XmlNodeType;

namespace CoreXml.AerospaceManufacturing.Benchmarks;

internal static class Program
{
    private const long MiB = 1024L * 1024L;

    private static int Main(string[] args)
    {
        bool verifyOnly = args.Length == 1 && string.Equals(args[0], "--verify", StringComparison.Ordinal);
        bool runFull = args.Length == 0 || string.Equals(args[0], "--run", StringComparison.Ordinal);
        if (!verifyOnly && !runFull)
        {
            Console.Error.WriteLine("Usage: CoreXml.AerospaceManufacturing.Benchmarks [--verify|--run]");
            return 2;
        }

        try
        {
            VerifyEquivalence();
            if (verifyOnly)
                return 0;

            Console.WriteLine($"RUNTIME {Environment.Version} OS={Environment.OSVersion}");
            Console.WriteLine("# Note: peak_rss_mb reports cumulative process-wide Process.PeakWorkingSet64. Streaming generators allocate zero >500 MiB arrays.");
            Console.WriteLine("# Note: STEP-XML 10MiB/100MiB build disk-spilled id/ref index (stx_spill_idx/stx_zip_spill); 512MiB streams without full index (buildIndex=false, stx_stream/stx_zip_stream).");
            Console.WriteLine("workload,size_or_count,engine,throughput_mib_s,dms_per_s,p50_ms,p95_ms,alloc_B_per_op,B_per_dm,spill_bytes,gen0,gen1,gen2,peak_rss_mb");

            RunIpcBenchmarks();
            RunStepBenchmarks();
            RunS1000DBenchmarks();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void VerifyEquivalence()
    {
        long targetBytes = 10L * MiB;
        Ipc2581Summary stxIpc;
        using (var s = new SyntheticIpc2581Stream(targetBytes))
            stxIpc = Ipc2581Reader.Read(s);

        long bclNets = CountBclElements(new SyntheticIpc2581Stream(targetBytes), "LogicalNet");
        if (stxIpc.LogicalNetCount != bclNets)
            throw new InvalidOperationException($"IPC-2581 net count mismatch: STX={stxIpc.LogicalNetCount} BCL={bclNets}");

        string spillDir = Path.Combine(Path.GetTempPath(), "stx-bench-verify-spill-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spillDir);
        try
        {
            long stxEntities;
            long spillBytes;
            using (var s = new SyntheticStepXmlStream(targetBytes))
            using (StepXmlIndex idx = StepXmlReader.ReadStpx(s, new StepXmlReaderOptions { InMemoryRefThreshold = 20_000, SpillDirectory = spillDir }))
            {
                stxEntities = idx.EntityCount;
                spillBytes = idx.SpillBytesWritten;
            }

            long bclParts = CountBclElements(new SyntheticStepXmlStream(targetBytes), "product");
            if (stxEntities != bclParts)
                throw new InvalidOperationException($"STEP-XML entity count mismatch: STX={stxEntities} BCL={bclParts}");

            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"VERIFY ipc_10MiB nets={stxIpc.LogicalNetCount} bytes={stxIpc.TotalBytesRead} step_10MiB entities={stxEntities} spill_bytes={spillBytes}"));
        }
        finally
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
        }

        // Verify chained S1000D CSDB (100 DMs)
        byte[] csdbZip = BuildSyntheticCsdbZip(100);
        int validDms = ValidateAllDmsInCsdb(csdbZip, 100);
        if (validDms != 100)
            throw new InvalidOperationException($"S1000D verify mismatch: {validDms} vs 100");
        Console.WriteLine($"VERIFY s1000d_100dms valid={validDms}");
    }

    private static void RunIpcBenchmarks()
    {
        foreach ((string label, long bytes) in new[] { ("10MiB", 10L * MiB), ("100MiB", 100L * MiB), ("512MiB", 512L * MiB) })
        {
            RunStreamScenario("ipc2581_revC", label, "stx_stream", bytes, () =>
            {
                using var s = new SyntheticIpc2581Stream(bytes);
                Ipc2581Summary sum = Ipc2581Reader.Read(s);
                return (sum.TotalBytesRead, 0L);
            });

            RunStreamScenario("ipc2581_revC", label, "bcl_xmlreader", bytes, () =>
            {
                using var s = new SyntheticIpc2581Stream(bytes);
                long nets = CountBclElements(s, "LogicalNet");
                return (bytes, nets * 0);
            });
        }
    }

    private static void RunStepBenchmarks()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "stx-step-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            foreach ((string label, long bytes) in new[] { ("10MiB", 10L * MiB), ("100MiB", 100L * MiB), ("512MiB", 512L * MiB) })
            {
                bool buildIndex = bytes <= 100L * MiB;
                RunStreamScenario("step_ap242_stpx", label, buildIndex ? "stx_spill_idx" : "stx_stream", bytes, () =>
                {
                    string spill = Path.Combine(tempRoot, "sp-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(spill);
                    try
                    {
                        using var s = new SyntheticStepXmlStream(bytes);
                        using StepXmlIndex idx = StepXmlReader.ReadStpx(s, new StepXmlReaderOptions
                        {
                            InMemoryRefThreshold = 20_000,
                            SpillDirectory = spill,
                            BuildReferenceIndex = buildIndex,
                            MaxEntities = 20_000_000,
                        });
                        return (bytes, idx.SpillBytesWritten);
                    }
                    finally
                    {
                        if (Directory.Exists(spill))
                            Directory.Delete(spill, recursive: true);
                    }
                });

                RunStreamScenario("step_ap242_stpx", label, "bcl_xmlreader", bytes, () =>
                {
                    using var s = new SyntheticStepXmlStream(bytes);
                    _ = CountBclElements(s, "product");
                    return (bytes, 0L);
                });

                // Compressed .stpxz archive benchmark (temp file on disk, zero 500 MiB RAM buffer)
                string stpxzPath = Path.Combine(tempRoot, $"model-{label}.stpxz");
                using (var fs = new FileStream(stpxzPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                using (XmlZipPackageWriter w = XmlZipPackageWriter.Create(fs, leaveOpen: false))
                using (var src = new SyntheticStepXmlStream(bytes))
                {
                    w.AddEntry("model.stpx", src, CompressionLevel.Fastest);
                    w.Finish();
                }

                RunStreamScenario("step_ap242_stpxz", label, buildIndex ? "stx_zip_spill" : "stx_zip_stream", bytes, () =>
                {
                    string spill = Path.Combine(tempRoot, "zsp-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(spill);
                    try
                    {
                        using var fs = new FileStream(stpxzPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
                        using StepXmlIndex idx = StepXmlReader.ReadStpxz(fs, new StepXmlReaderOptions
                        {
                            InMemoryRefThreshold = 20_000,
                            SpillDirectory = spill,
                            BuildReferenceIndex = buildIndex,
                            MaxEntities = 20_000_000,
                            ZipLimits = new XmlZipPackageLimits
                            {
                                MaxEntries = 16,
                                MaxEntryBytes = bytes + 64 * MiB,
                                MaxTotalBytes = bytes + 64 * MiB,
                                MaxCompressionRatio = 500.0,
                            },
                        });
                        return (bytes, idx.SpillBytesWritten);
                    }
                    finally
                    {
                        if (Directory.Exists(spill))
                            Directory.Delete(spill, recursive: true);
                    }
                });

                File.Delete(stpxzPath);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static void RunS1000DBenchmarks()
    {
        foreach (int dmCount in new[] { 100, 2000 })
        {
            byte[] zip = BuildSyntheticCsdbZip(dmCount);
            // Warmup
            _ = ValidateAllDmsInCsdb(zip, dmCount);

            const int trials = 3;
            var dmsPerSec = new double[trials];
            var p50Ms = new double[trials];
            var allocPerDm = new double[trials];
            var gen0 = new int[trials];
            var gen1 = new int[trials];
            var gen2 = new int[trials];

            for (int t = 0; t < trials; t++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                int g0 = GC.CollectionCount(0);
                int g1 = GC.CollectionCount(1);
                int g2 = GC.CollectionCount(2);
                long alloc0 = GC.GetTotalAllocatedBytes(precise: true);
                long t0 = Stopwatch.GetTimestamp();

                int validated = ValidateAllDmsInCsdb(zip, dmCount);
                if (validated != dmCount)
                    throw new InvalidOperationException("Unexpected DM count");

                double elapsedSec = Stopwatch.GetElapsedTime(t0).TotalSeconds;
                long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - alloc0;
                dmsPerSec[t] = dmCount / elapsedSec;
                p50Ms[t] = elapsedSec * 1000.0;
                allocPerDm[t] = (double)allocDelta / dmCount;
                gen0[t] = GC.CollectionCount(0) - g0;
                gen1[t] = GC.CollectionCount(1) - g1;
                gen2[t] = GC.CollectionCount(2) - g2;
            }

            double rssMb = Process.GetCurrentProcess().PeakWorkingSet64 / (double)MiB;
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"s1000d_csdb_brex,{dmCount}dms,stx_csdb,0.00,{Median(dmsPerSec):F2},{Median(p50Ms):F2},{Median(p50Ms):F2},0,{Median(allocPerDm):F0},0,{MedianInt(gen0)},{MedianInt(gen1)},{MedianInt(gen2)},{rssMb:F1}"));
        }
    }

    private static void RunStreamScenario(string workload, string label, string engine, long bytes, Func<(long Bytes, long SpillBytes)> action)
    {
        // Warmup
        _ = action();

        const int trials = 3;
        var mibPerSec = new double[trials];
        var msArr = new double[trials];
        var allocArr = new double[trials];
        var spillArr = new long[trials];
        var gen0 = new int[trials];
        var gen1 = new int[trials];
        var gen2 = new int[trials];

        for (int t = 0; t < trials; t++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            int g0 = GC.CollectionCount(0);
            int g1 = GC.CollectionCount(1);
            int g2 = GC.CollectionCount(2);
            long alloc0 = GC.GetTotalAllocatedBytes(precise: true);
            long t0 = Stopwatch.GetTimestamp();

            (long readBytes, long spillBytes) = action();

            double sec = Stopwatch.GetElapsedTime(t0).TotalSeconds;
            long allocDelta = GC.GetTotalAllocatedBytes(precise: true) - alloc0;
            mibPerSec[t] = (readBytes / (double)MiB) / sec;
            msArr[t] = sec * 1000.0;
            allocArr[t] = allocDelta;
            spillArr[t] = spillBytes;
            gen0[t] = GC.CollectionCount(0) - g0;
            gen1[t] = GC.CollectionCount(1) - g1;
            gen2[t] = GC.CollectionCount(2) - g2;
        }

        double rssMb = Process.GetCurrentProcess().PeakWorkingSet64 / (double)MiB;
        Array.Sort(spillArr);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{workload},{label},{engine},{Median(mibPerSec):F2},0.00,{Median(msArr):F2},{Max(msArr):F2},{Median(allocArr):F0},0,{spillArr[1]},{MedianInt(gen0)},{MedianInt(gen1)},{MedianInt(gen2)},{rssMb:F1}"));
    }

    private static long CountBclElements(Stream stream, string localName)
    {
        using (stream)
        using (BclXmlReader reader = BclXmlReader.Create(stream, new BclXmlReaderSettings { DtdProcessing = BclDtdProcessing.Prohibit, IgnoreWhitespace = true }))
        {
            long count = 0;
            while (reader.Read())
            {
                if (reader.NodeType == BclXmlNodeType.Element && string.Equals(reader.LocalName, localName, StringComparison.Ordinal))
                    count++;
            }

            return count;
        }
    }

    private static byte[] BuildSyntheticCsdbZip(int dmCount)
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter w = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            w.AddEntry("DMC-AEROX-A-00-00-00-00A-022A-D_00001-00_EN-US.XML", Encoding.UTF8.GetBytes("""
                <dmodule><identAndStatusSection><dmStatus/></identAndStatusSection><content>
                  <brex><contextRules><structureObjectRuleGroup>
                    <structureObjectRule><objectPath allowedObjectFlag="2">//description</objectPath></structureObjectRule>
                  </structureObjectRuleGroup></contextRules></brex>
                </content></dmodule>
                """));

            w.AddEntry("DMC-AEROX-A-29-00-00-00A-022A-D_00001-00_EN-US.XML", Encoding.UTF8.GetBytes("""
                <dmodule><identAndStatusSection><dmStatus>
                  <brexDmRef><dmRef><dmRefIdent>
                    <dmCode modelIdentCode="AEROX" systemDiffCode="A" systemCode="00" subSystemCode="0" subSubSystemCode="0"
                            assyCode="00" disassyCode="00" disassyCodeVariant="A" infoCode="022" infoCodeVariant="A" itemLocationCode="D"/>
                  </dmRefIdent></dmRef></brexDmRef>
                </dmStatus></identAndStatusSection><content>
                  <brex><contextRules><structureObjectRuleGroup>
                    <structureObjectRule><objectPath allowedObjectFlag="0">//forbidden</objectPath></structureObjectRule>
                  </structureObjectRuleGroup></contextRules></brex>
                </content></dmodule>
                """));

            for (int i = 0; i < dmCount; i++)
            {
                string assy = i.ToString("D4", CultureInfo.InvariantCulture);
                string fileName = $"DMC-AEROX-A-29-10-{assy}-00A-040A-A_00001-00_EN-US.XML";
                string xml = """
                    <dmodule><identAndStatusSection><dmStatus>
                      <brexDmRef><dmRef><dmRefIdent>
                        <dmCode modelIdentCode="AEROX" systemDiffCode="A" systemCode="29" subSystemCode="0" subSubSystemCode="0"
                                assyCode="00" disassyCode="00" disassyCodeVariant="A" infoCode="022" infoCodeVariant="A" itemLocationCode="D"/>
                      </dmRefIdent></dmRef></brexDmRef>
                    </dmStatus></identAndStatusSection><content><description><para>Synthetic content</para></description></content></dmodule>
                    """;
                w.AddEntry(fileName, Encoding.UTF8.GetBytes(xml));
            }
            w.Finish();
        }

        return ms.ToArray();
    }

    private static int ValidateAllDmsInCsdb(byte[] zipBytes, int dmCount)
    {
        using var ms = new MemoryStream(zipBytes);
        using CsdbPackageReader csdb = CsdbPackageReader.OpenZip(ms);
        int valid = 0;
        for (int i = 0; i < dmCount; i++)
        {
            string assy = i.ToString("D4", CultureInfo.InvariantCulture);
            DmcCode dmc = DmcParser.Parse($"DMC-AEROX-A-29-10-{assy}-00A-040A-A");
            if (csdb.ValidateBrex(dmc).IsValid)
                valid++;
        }

        return valid;
    }

    private static double Median(double[] values)
    {
        Array.Sort(values);
        return values[values.Length / 2];
    }

    private static double Max(double[] values)
    {
        double m = values[0];
        for (int i = 1; i < values.Length; i++)
            if (values[i] > m) m = values[i];
        return m;
    }

    private static int MedianInt(int[] values)
    {
        Array.Sort(values);
        return values[values.Length / 2];
    }

    private sealed class SyntheticIpc2581Stream(long targetBytes) : Stream
    {
        private static readonly byte[] s_header = Encoding.UTF8.GetBytes("<IPC-2581 revision=\"C\"><Content><Bom><BomItem OEMDesignNumberRef=\"R-1\" quantity=\"10\"><RefDes name=\"R1\"/></BomItem></Bom></Content><Ecad><CadData><Step><Stackup><Layer name=\"TOP\" layerFunction=\"CONDUCTOR\"><Spec thickness=\"0.035\"/></Layer></Stackup>");
        private static readonly byte[] s_footer = Encoding.UTF8.GetBytes("<DfxMeasurementList><DfxMeasurement id=\"D1\" severity=\"INFO\" measurementMode=\"FAST\"/></DfxMeasurementList></Step></CadData></Ecad></IPC-2581>");

        private readonly byte[] _scratch = new byte[128];
        private int _phase;
        private int _chunkPos;
        private int _chunkLen;
        private long _emitted;
        private int _netIdx;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                if (_chunkPos >= _chunkLen)
                {
                    if (_phase == 0)
                    {
                        _phase = 1;
                        _chunkPos = 0;
                        _chunkLen = s_header.Length;
                        return CopySlice(s_header, buffer, offset + total, count - total, ref total);
                    }

                    if (_phase == 1)
                    {
                        if (_emitted >= targetBytes)
                        {
                            _phase = 2;
                            _chunkPos = 0;
                            _chunkLen = s_footer.Length;
                            continue;
                        }

                        _netIdx++;
                        _chunkLen = Encoding.UTF8.GetBytes(
                            string.Create(CultureInfo.InvariantCulture, $"<LogicalNet name=\"NET_{_netIdx:D8}\"><PinRef componentRef=\"U1\" pin=\"{_netIdx % 64}\"/></LogicalNet>\n"),
                            _scratch);
                        _chunkPos = 0;
                    }
                    else
                    {
                        break;
                    }
                }

                byte[] src = _phase == 0 ? s_header : _phase == 1 ? _scratch : s_footer;
                int copied = Math.Min(_chunkLen - _chunkPos, count - total);
                Buffer.BlockCopy(src, _chunkPos, buffer, offset + total, copied);
                _chunkPos += copied;
                total += copied;
                _emitted += copied;
            }

            return total;
        }

        private int CopySlice(byte[] src, byte[] dest, int destOffset, int remaining, ref int total)
        {
            int take = Math.Min(src.Length - _chunkPos, remaining);
            Buffer.BlockCopy(src, _chunkPos, dest, destOffset, take);
            _chunkPos += take;
            total += take;
            _emitted += take;
            return total;
        }
    }

    private sealed class SyntheticStepXmlStream(long targetBytes) : Stream
    {
        private static readonly byte[] s_header = Encoding.UTF8.GetBytes("<uos xmlns=\"urn:example:step-xml-synthetic\"><header><name>bench</name></header><data>");
        private static readonly byte[] s_footer = Encoding.UTF8.GetBytes("</data></uos>");

        private readonly byte[] _scratch = new byte[128];
        private int _phase;
        private int _chunkPos;
        private int _chunkLen;
        private long _emitted;
        private int _idx;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                if (_chunkPos >= _chunkLen)
                {
                    if (_phase == 0)
                    {
                        _phase = 1;
                        _chunkPos = 0;
                        _chunkLen = s_header.Length;
                        int take = Math.Min(s_header.Length, count - total);
                        Buffer.BlockCopy(s_header, 0, buffer, offset + total, take);
                        _chunkPos = take;
                        total += take;
                        _emitted += take;
                        continue;
                    }

                    if (_phase == 1)
                    {
                        if (_emitted >= targetBytes)
                        {
                            _phase = 2;
                            _chunkPos = 0;
                            _chunkLen = s_footer.Length;
                            continue;
                        }

                        _idx++;
                        int refId = _idx > 1 ? _idx - 1 : 1;
                        _chunkLen = Encoding.UTF8.GetBytes(
                            string.Create(CultureInfo.InvariantCulture, $"<product id=\"E{_idx:D8}\"><parent ref=\"E{refId:D8}\"/></product>\n"),
                            _scratch);
                        _chunkPos = 0;
                    }
                    else
                    {
                        break;
                    }
                }

                byte[] src = _phase == 0 ? s_header : _phase == 1 ? _scratch : s_footer;
                int copied = Math.Min(_chunkLen - _chunkPos, count - total);
                Buffer.BlockCopy(src, _chunkPos, buffer, offset + total, copied);
                _chunkPos += copied;
                total += copied;
                _emitted += copied;
            }

            return total;
        }
    }
}
