using System.Text;
using System.Buffers;
using System.Xml;
using CoreWCF.Channels;
using Xunit;

namespace CoreXml.CoreWCF.Tests;

public sealed class BinaryPartTests
{
    private const string Ns = "urn:parts";

    private sealed class Owner(byte[] data) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => data;
        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void BinaryPartsPreserveContentAndCanonicalForm(bool binary, bool header)
    {
        byte[] data = new byte[65_540];
        new Random(123).NextBytes(data);
        using var owner = new Owner(data);
        foreach (int length in new[] { 0, 1, 2, 3, 65_536 })
        {
            byte[] expected = data.AsSpan(2, length).ToArray();
            Verify(typeof(byte[]), expected, expected);
            Verify(typeof(Memory<byte>), data.AsMemory(2, length), expected);
            Verify(typeof(ReadOnlyMemory<byte>), new ReadOnlyMemory<byte>(data, 2, length), expected);
            Verify(typeof(Memory<byte>), owner.Memory.Slice(2, length), expected);
            Verify(typeof(ReadOnlyMemory<byte>), (ReadOnlyMemory<byte>)owner.Memory.Slice(2, length), expected);
        }
        Verify(typeof(byte[]), null, null);
        Verify(typeof(Memory<byte>?), null, null);

        void Verify(Type type, object value, byte[] expected)
        {
            var part = new CoreXmlWcfSerializer.PartInfo("Blob", type, 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer(null, Ns, false, [part], [part], false);
            using var wire = new MemoryStream();
            using var canonical = new MemoryStream();
            using (var writer = binary
                ? XmlDictionaryWriter.CreateBinaryWriter(wire, null, null, false)
                : XmlDictionaryWriter.CreateTextWriter(wire, Encoding.UTF8, false))
            {
                writer.StartCanonicalization(canonical, false, null);
                if (header)
                    serializer.CreateMessageHeaders([value])[0].WriteHeader(writer, MessageVersion.Soap12);
                else
                    serializer.SerializeBody(writer, null, [value]);
                writer.EndCanonicalization();
            }

            using var reader = binary
                ? XmlDictionaryReader.CreateBinaryReader(wire.ToArray(), XmlDictionaryReaderQuotas.Max)
                : XmlDictionaryReader.CreateTextReader(wire.ToArray(), XmlDictionaryReaderQuotas.Max);
            Assert.True(reader.IsStartElement("Blob", Ns));
            object decoded = CoreXmlWcfSerializer.DeserializePart(reader, type, "Blob", Ns);
            if (expected is null)
            {
                Assert.Null(decoded);
                Assert.Contains("nil=\"true\"", Encoding.UTF8.GetString(canonical.ToArray()));
                return;
            }

            Assert.Equal(expected, decoded switch
            {
                byte[] bytes => bytes,
                Memory<byte> memory => memory.ToArray(),
                ReadOnlyMemory<byte> memory => memory.ToArray(),
                _ => throw new InvalidOperationException()
            });
            Assert.Equal($"<Blob xmlns=\"{Ns}\">{Convert.ToBase64String(expected)}</Blob>",
                Encoding.UTF8.GetString(canonical.ToArray()));
        }
    }
}
