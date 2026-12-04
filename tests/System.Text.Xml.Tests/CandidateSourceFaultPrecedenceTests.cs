using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateSourceFaultPrecedenceTests
{
    [Theory]
    [InlineData(false, -1)] [InlineData(false, 0)] [InlineData(false, 1)]
    [InlineData(true, -1)] [InlineData(true, 0)] [InlineData(true, 1)]
    public void Swallowed_source_reentry_wins_over_invalid_counts_and_EOF(bool byteSource, int returnMode)
    {
        foreach (int buffer in new[] { 1, 64 })
        foreach (int operation in new[] { 0, 1, 2 })
        {
            using var stream = new CallbackStream();
            using var text = new CallbackReader();
            using var reader = byteSource ? new CandidateXmlReader(stream, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new CandidateXmlReader(text, bufferSize: buffer, historicalExperimentalSemantics: true);
            int calls = 0;
            Func<int, int> sourceRead = count =>
            {
                calls++;
                var nested = Assert.Throws<ParserFailure>(() =>
                {
                    switch (operation)
                    {
                        case 0: reader.Read(); break;
                        case 1: reader.Close(); break;
                        default: reader.Input.Dispose(); break;
                    }
                });
                Assert.Equal(ParserErrorCode.ReentrantOperation, nested.Code);
                return returnMode < 0 ? -1 : returnMode == 0 ? 0 : count + 1;
            };
            stream.ReadCount = sourceRead; text.ReadCount = sourceRead;
            Assert.Equal(0, calls);
            var failure = Assert.Throws<ParserFailure>(() => reader.Read());
            Assert.Equal(ParserErrorCode.ReentrantOperation, failure.Code);
            Assert.Equal(1, calls); Assert.Equal(0, reader.Input.Budget.DocumentCharacters);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.EOF);
            Assert.Equal(CoreXmlNodeType.None, reader.NodeType); Assert.Empty(reader.Value); Assert.Equal(0, reader.AttributeCount);
            Assert.Equal(0, reader.Input.EntityDepth);
            Assert.False(reader.Read()); Assert.False(reader.Read()); reader.Close(); reader.Close();
            Assert.Equal(CoreXmlReadState.Closed, reader.ReadState); Assert.False(reader.Read()); Assert.Equal(1, calls);
            Assert.True(stream.CanRead); Assert.False(text.IsDisposed);
        }
    }

    private sealed class CallbackStream : MemoryStream
    {
        internal Func<int, int>? ReadCount { get; set; }
        public override int Read(byte[] buffer, int offset, int count) => ReadCount!(count);
    }

    private sealed class CallbackReader : TextReader
    {
        internal Func<int, int>? ReadCount { get; set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(char[] buffer, int index, int count) => ReadCount!(count);
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
