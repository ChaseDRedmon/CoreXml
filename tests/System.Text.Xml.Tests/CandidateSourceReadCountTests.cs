using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateSourceReadCountTests
{
    private const string Declaration = "<?xml version='1.0' encoding='utf-8'?>";

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public void Invalid_source_byte_counts_fault_before_decode_and_stop_later_IO(bool afterDeclaration, bool oversized)
    {
        foreach (int buffer in new[] { 1, 64 })
        {
            using var source = new BadCountStream(afterDeclaration, oversized);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.Equal(0, source.ReadCalls);
            if (afterDeclaration)
            {
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
                Assert.Equal(Declaration.Length, source.Position);
                Assert.Equal(Declaration.Length, reader.Input.Budget.DocumentCharacters);
            }
            Assert.Throws<IOException>(() => reader.Read());
            Assert.Equal(1, source.BadReads);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.EOF);
            Assert.Equal(CoreXmlNodeType.None, reader.NodeType); Assert.Empty(reader.Value); Assert.Equal(0, reader.AttributeCount);
            Assert.Equal(0, reader.Input.EntityDepth);
            int calls = source.ReadCalls;
            Assert.False(reader.Read()); Assert.False(reader.Read()); reader.Close(); reader.Close();
            Assert.Equal(CoreXmlReadState.Closed, reader.ReadState); Assert.False(reader.Read());
            Assert.Equal(calls, source.ReadCalls); Assert.True(source.CanRead);
        }
    }

    // Deliberately violates Stream.Read's contract; not a claim about malicious XML bytes.
    private sealed class BadCountStream(bool afterDeclaration, bool oversized)
        : MemoryStream(Encoding.UTF8.GetBytes(Declaration + "<r/>"), writable: false)
    {
        internal int ReadCalls { get; private set; }
        internal int BadReads { get; private set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++;
            if (!afterDeclaration || count > 4)
            {
                BadReads++;
                return oversized ? count + 1 : -1;
            }
            return base.Read(buffer, offset, Math.Min(count, 1));
        }
    }
}
