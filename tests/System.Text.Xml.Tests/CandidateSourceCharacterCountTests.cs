using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateSourceCharacterCountTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public void Invalid_source_character_counts_fault_before_charge_and_stop_later_IO(bool afterRoot, bool oversized)
    {
        foreach (int buffer in new[] { 1, 64 })
        {
            using var source = new BadCountReader(afterRoot, oversized);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.Equal(0, source.ReadCalls);
            if (afterRoot)
            {
                Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType); Assert.Equal("r", reader.Name);
                Assert.Equal(3, source.Supplied); Assert.Equal(3, reader.Input.Budget.DocumentCharacters);
            }
            Assert.Throws<IOException>(() => reader.Read()); Assert.Equal(1, source.BadReads);
            Assert.Equal(afterRoot ? 3 : 0, reader.Input.Budget.DocumentCharacters);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.EOF);
            Assert.Equal(CoreXmlNodeType.None, reader.NodeType); Assert.Empty(reader.Value); Assert.Equal(0, reader.AttributeCount);
            Assert.Equal(0, reader.Input.EntityDepth);
            int calls = source.ReadCalls;
            Assert.False(reader.Read()); Assert.False(reader.Read()); reader.Close(); reader.Close();
            Assert.Equal(CoreXmlReadState.Closed, reader.ReadState); Assert.False(reader.Read());
            Assert.Equal(calls, source.ReadCalls); Assert.False(source.IsDisposed);
        }
    }

    // Contract-violating caller TextReader, not malformed XML or a decoder.
    private sealed class BadCountReader(bool afterRoot, bool oversized) : TextReader
    {
        private readonly StringReader _inner = new("<r>x</r>");
        internal int ReadCalls { get; private set; }
        internal int BadReads { get; private set; }
        internal int Supplied { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(char[] buffer, int index, int count)
        {
            ReadCalls++;
            if (!afterRoot || Supplied >= 3)
            {
                BadReads++;
                return oversized ? count + 1 : -1;
            }
            int read = _inner.Read(buffer, index, Math.Min(count, 1));
            Supplied += read;
            return read;
        }
        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
