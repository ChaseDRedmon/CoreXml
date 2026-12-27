using CoreXml.Internal.Reader;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateSourceCharacterCountTests
{
    [TestCase(false,false)] [TestCase(false,true)]
    [TestCase(true,false)] [TestCase(true,true)]
    public void Invalid_source_character_counts_fault_before_charge_and_stop_later_IO(bool afterRoot, bool oversized)
    {
        foreach (int buffer in new[] { 1, 64 })
        {
            using var source = new BadCountReader(afterRoot, oversized);
            using var reader = new StandardXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            source.ReadCalls.ShouldBe(0);
            if (afterRoot)
            {
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element); reader.Name.ShouldBe("r");
                source.Supplied.ShouldBe(3); reader.Input.Budget.DocumentCharacters.ShouldBe(3);
            }
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => reader.Read()); source.BadReads.ShouldBe(1);
            reader.Input.Budget.DocumentCharacters.ShouldBe(afterRoot ? 3 : 0);
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.EOF.ShouldBeFalse();
            reader.NodeType.ShouldBe(CoreXmlNodeType.None); reader.Value.ShouldBeEmpty(); reader.AttributeCount.ShouldBe(0);
            reader.Input.EntityDepth.ShouldBe(0);
            int calls = source.ReadCalls;
            reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
            reader.ReadState.ShouldBe(CoreXmlReadState.Closed); reader.Read().ShouldBeFalse();
            source.ReadCalls.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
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
