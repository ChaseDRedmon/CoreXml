using System.Globalization;
using System.IO.Compression;
using System.Text;
using CoreXml.Packaging.Zip;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Manufacturing.Tests;

public sealed class ManufacturingFailurePathTests
{
    private sealed class CustomCallbackException(string message) : Exception(message);

    private sealed class CancelingStream(byte[] prefix) : Stream
    {
        private bool _sentPrefix;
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
            if (!_sentPrefix)
            {
                _sentPrefix = true;
                int n = Math.Min(count, prefix.Length);
                Buffer.BlockCopy(prefix, 0, buffer, offset, n);
                return n;
            }

            throw new OperationCanceledException("Simulated cancellation mid-stream.");
        }
    }

    [Test]
    public void Ipc2581Reader_PropagatesOperationCanceledAndCallbackExceptions()
    {
        const string xml = """
            <IPC-2581 revision="C">
              <Content><Bom><BomItem OEMDesignNumberRef="PN-1" quantity="1"/></Bom></Content>
            </IPC-2581>
            """;

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        {
            ShouldlyTestExtensions.ShouldThrowExact<CustomCallbackException>(() =>
                Ipc2581Reader.Read(ms, new Ipc2581ReaderOptions
                {
                    OnBomItem = _ => throw new CustomCallbackException("caller-boom"),
                }));
        }

        // Standard .NET exceptions (InvalidOperationException / ArgumentException) thrown by callbacks must also propagate unmodified.
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        {
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                Ipc2581Reader.Read(ms, new Ipc2581ReaderOptions
                {
                    OnBomItem = _ => throw new InvalidOperationException("caller-inv-op"),
                }));
        }

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        {
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
                Ipc2581Reader.Read(ms, new Ipc2581ReaderOptions
                {
                    OnBomItem = item => throw new ArgumentException("caller-arg", nameof(item)),
                }));
        }

        using var canceling = new CancelingStream(Encoding.UTF8.GetBytes("<IPC-2581 revision=\"C\"><Content>"));
        ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() =>
            Ipc2581Reader.Read(canceling));
    }

    [Test]
    public void QifDocumentReader_PropagatesOperationCanceledAndCallbackExceptions()
    {
        const string xml = """
            <QIFDocument xmlns="http://qifstandards.org/xsd/qif3" versionQIF="3.0.0">
              <MeasurementsResults>
                <MeasurementResults>
                  <CharacteristicMeasurements>
                    <CharacteristicMeasurement id="m1">
                      <Name>HoleDiameter</Name>
                      <Value>10.0</Value>
                      <Status>PASS</Status>
                    </CharacteristicMeasurement>
                  </CharacteristicMeasurements>
                </MeasurementResults>
              </MeasurementsResults>
            </QIFDocument>
            """;

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        {
            ShouldlyTestExtensions.ShouldThrowExact<CustomCallbackException>(() =>
                QifDocumentReader.Read(ms, new QifDocumentOptions
                {
                    OnCharacteristic = _ => throw new CustomCallbackException("qif-caller-boom"),
                }));
        }

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        {
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                QifDocumentReader.Read(ms, new QifDocumentOptions
                {
                    OnCharacteristic = _ => throw new InvalidOperationException("qif-caller-inv-op"),
                }));
        }

        using var canceling = new CancelingStream(Encoding.UTF8.GetBytes("<QIFDocument versionQIF=\"3.0.0\">"));
        ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() =>
            QifDocumentReader.Read(canceling));
    }

    [Test]
    public void StepXmlReader_CallbackStandardExceptions_PropagateUnmodifiedThroughStpxAndStpxz()
    {
        byte[] stpx = Encoding.UTF8.GetBytes("<uos><data><part id=\"p1\"/></data></uos>");

        using (var ms = new MemoryStream(stpx))
        {
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions
                {
                    OnEntity = _ => throw new InvalidOperationException("step-caller-inv-op"),
                }));
        }

        using var zipMs = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(zipMs, leaveOpen: true))
        {
            writer.AddEntry("model.stpx", stpx, CompressionLevel.Fastest);
            writer.Finish();
        }

        zipMs.Position = 0;
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            StepXmlReader.ReadStpxz(zipMs, new StepXmlReaderOptions
            {
                OnEntity = entity => throw new ArgumentException("step-zip-caller-arg", nameof(entity)),
            }, leaveOpen: true));
    }

    [Test]
    public void StepXmlReader_ReadStpx_OperationCanceledPropagatesAndCleansUpSpillDirectory()
    {
        string spillDir = Path.Combine(Path.GetTempPath(), "stx-step-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spillDir);
        try
        {
            var sb = new StringBuilder();
            sb.Append("<uos><data>");
            for (int i = 0; i < 40; i++)
                sb.Append(CultureInfo.InvariantCulture, $"<part id=\"id{i}\"/>");
            // Truncated right before stream cancels after spilling to disk.
            byte[] prefix = Encoding.UTF8.GetBytes(sb.ToString());
            using var canceling = new CancelingStream(prefix);

            ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() =>
                StepXmlReader.ReadStpx(canceling, new StepXmlReaderOptions
                {
                    InMemoryRefThreshold = 4,
                    SpillDirectory = spillDir,
                }));

            // Ensure no spill subdirectories/files leaked when cancellation unwound StepXmlReader.
            Directory.EnumerateFileSystemEntries(spillDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
        }
    }

    [Test]
    public void StepXmlReader_ReadStpxz_CorruptDeflateEntry_WrapsInvalidDataExceptionPrivacySafely()
    {
        byte[] zipBytes = BuildZipWithCorruptDeflateEntry("model.stpx", Encoding.UTF8.GetBytes("<uos><data><part id=\"p1\"/></data></uos>"));
        using var ms = new MemoryStream(zipBytes);

        ManufacturingException ex = ShouldlyTestExtensions.ShouldThrowExact<ManufacturingException>(() =>
            StepXmlReader.ReadStpxz(ms));

        ex.InnerException.ShouldBeNull();
        ex.Message.ShouldNotContain("model.stpx", Shouldly.Case.Sensitive);
    }

    [Test]
    public void StepXmlIndex_ConcurrentDisposeDuringSpilledLookup_CleansUpSpillDirectory()
    {
        string spillDir = Path.Combine(Path.GetTempPath(), "stx-step-race-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spillDir);
        try
        {
            var sb = new StringBuilder();
            sb.Append("<uos><data>");
            for (int i = 0; i < 200; i++)
                sb.Append(CultureInfo.InvariantCulture, $"<part id=\"p{i}\"/>");
            sb.Append("</data></uos>");

            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString()));
            StepXmlIndex index = StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions
            {
                InMemoryRefThreshold = 8,
                SpillDirectory = spillDir,
            });
            index.HasSpilled.ShouldBeTrue();

            using var started = new ManualResetEventSlim(false);
            Task readerTask = Task.Run(() =>
            {
                started.Set();
                for (int i = 0; i < 500; i++)
                {
                    try
                    {
                        index.TryGetEntity($"p{i % 200}", out _);
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                }
            });

            started.Wait();
            index.Dispose();
            readerTask.GetAwaiter().GetResult();

            // Once all active readers exit after Dispose(), deferred cleanup must leave spillDir empty.
            Directory.EnumerateFileSystemEntries(spillDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
        }
    }

    private static byte[] BuildZipWithCorruptDeflateEntry(string entryName, byte[] payload)
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry(entryName, payload, CompressionLevel.Optimal);
            writer.Finish();
        }

        byte[] bytes = ms.ToArray();
        // Flip compressed bytes immediately after the local file header (30 + filename length)
        // to trigger a System.IO.InvalidDataException inside DeflateStream during decompression.
        int dataOffset = 30 + Encoding.UTF8.GetByteCount(entryName);
        for (int i = dataOffset; i < Math.Min(bytes.Length, dataOffset + 8); i++)
            bytes[i] ^= 0xFF;
        return bytes;
    }
}
