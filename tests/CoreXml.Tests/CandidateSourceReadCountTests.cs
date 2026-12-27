using System.Text;
using CoreXml.Internal.Reader;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateSourceReadCountTests
{
    private const string Declaration = "<?xml version='1.0' encoding='utf-8'?>";
    [TestCase(false,false)] [TestCase(false,true)]
    [TestCase(true,false)] [TestCase(true,true)]
    public void Invalid_source_byte_counts_fault_before_decode_and_stop_later_IO(bool afterDeclaration, bool oversized)
    {
        foreach (int buffer in new[] { 1, 64 })
        {
            using var source = new BadCountStream(afterDeclaration, oversized);
            using var reader = new StandardXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            source.ReadCalls.ShouldBe(0);
            if (afterDeclaration)
            {
                reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
                source.Position.ShouldBe(Declaration.Length);
                reader.Input.Budget.DocumentCharacters.ShouldBe(Declaration.Length);
            }
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => reader.Read());
            source.BadReads.ShouldBe(1);
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.EOF.ShouldBeFalse();
            reader.NodeType.ShouldBe(CoreXmlNodeType.None); reader.Value.ShouldBeEmpty(); reader.AttributeCount.ShouldBe(0);
            reader.Input.EntityDepth.ShouldBe(0);
            int calls = source.ReadCalls;
            reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
            reader.ReadState.ShouldBe(CoreXmlReadState.Closed); reader.Read().ShouldBeFalse();
            source.ReadCalls.ShouldBe(calls); source.CanRead.ShouldBeTrue();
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
