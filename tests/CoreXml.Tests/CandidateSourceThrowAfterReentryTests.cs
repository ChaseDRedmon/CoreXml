using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateSourceThrowAfterReentryTests
{
    [TestCase(false,false)] [TestCase(false,true)]
    [TestCase(true,false)] [TestCase(true,true)]
    public void Source_throw_after_swallowed_reentry_preserves_thrown_identity(bool byteSource, bool decoderException)
    {
        foreach (int buffer in new[] { 1, 64 })
        foreach (int operation in new[] { 0, 1, 2 })
        {
            using var stream = new CallbackStream();
            using var text = new CallbackReader();
            using var reader = byteSource ? new Utf16ConformanceXmlReader(stream, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(text, bufferSize: buffer, historicalExperimentalSemantics: true);
            int calls = 0;
            Exception sourceFailure = decoderException ? new System.Text.DecoderFallbackException("source after reentry")
                : new IOException("source after reentry");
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
                throw sourceFailure;
            };
            stream.ReadCount = sourceRead; text.ReadCount = sourceRead;
            calls.ShouldBe(0);
            TestRecord.Exception(() => { reader.Read(); }).ShouldBeSameAs(sourceFailure);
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
