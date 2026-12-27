using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateSourceFaultPrecedenceTests
{
    [TestCase(false,-1)] [TestCase(false,0)] [TestCase(false,1)]
    [TestCase(true,-1)] [TestCase(true,0)] [TestCase(true,1)]
    public void Swallowed_source_reentry_wins_over_invalid_counts_and_EOF(bool byteSource, int returnMode)
    {
        foreach (int buffer in new[] { 1, 64 })
        foreach (int operation in new[] { 0, 1, 2 })
        {
            using var stream = new CallbackStream();
            using var text = new CallbackReader();
            using var reader = byteSource ? new Utf16ConformanceXmlReader(stream, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(text, bufferSize: buffer, historicalExperimentalSemantics: true);
            int calls = 0;
            Func<int, int> sourceRead = count =>
            {
                calls++;
                var nested = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() =>
                {
                    switch (operation)
                    {
                        case 0: reader.Read(); break;
                        case 1: reader.Close(); break;
                        default: reader.Input.Dispose(); break;
                    }
                });
                nested.Code.ShouldBe(ParserErrorCode.ReentrantOperation);
                return returnMode < 0 ? -1 : returnMode == 0 ? 0 : count + 1;
            };
            stream.ReadCount = sourceRead; text.ReadCount = sourceRead;
            calls.ShouldBe(0);
            var failure = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            failure.Code.ShouldBe(ParserErrorCode.ReentrantOperation);
            calls.ShouldBe(1); reader.Input.Budget.DocumentCharacters.ShouldBe(0);
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.EOF.ShouldBeFalse();
            reader.NodeType.ShouldBe(CoreXmlNodeType.None); reader.Value.ShouldBeEmpty(); reader.AttributeCount.ShouldBe(0);
            reader.Input.EntityDepth.ShouldBe(0);
            reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
            reader.ReadState.ShouldBe(CoreXmlReadState.Closed); reader.Read().ShouldBeFalse(); calls.ShouldBe(1);
            stream.CanRead.ShouldBeTrue(); text.IsDisposed.ShouldBeFalse();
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
