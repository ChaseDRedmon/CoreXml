using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateTextByteBoundaryTests
{
    private const string Document = "<r>é€😀\r\nx\rY&amp;&#xD;&#x1F642;]]&gt;<e/>tail</r>";
    private const string LogicalText = "é€😀\nx\nY&\r🙂]]>";
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(7)]
    [TestCase(64)]
    public void Complete_text_and_following_events_are_independent_of_every_byte_cut(int characterBuffer)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: characterBuffer,
                documentLimit: Document.Length, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            reader.Name.ShouldBe("r");
            reader.Depth.ShouldBe(0);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
            reader.Value.ShouldBe(LogicalText);
            reader.Depth.ShouldBe(1);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            reader.Name.ShouldBe("e");
            reader.IsEmptyElement.ShouldBeTrue();
            reader.Depth.ShouldBe(1);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
            reader.Value.ShouldBe("tail");
            reader.Depth.ShouldBe(1);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.Name.ShouldBe("r");
            reader.Depth.ShouldBe(0);
            reader.Read().ShouldBeFalse();
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            reader.Input.Budget.DocumentCharacters.ShouldBe(Document.Length);
            reader.Input.Budget.EntityCharacters.ShouldBe(0);
            int calls = source.ReadCalls;
            reader.Read().ShouldBeFalse();
            reader.Close();
            source.ReadCalls.ShouldBe(calls);
            source.CanRead.ShouldBeTrue();
        }
    }

    public static IEnumerable<object[]> InvalidCases()
    {
        foreach (string hex in new[] { "C0AF", "EDA080", "F4908080", "80" })
            yield return [Encoding.UTF8.GetBytes("<r>é😀").Concat(Convert.FromHexString(hex))
                .Concat(Encoding.UTF8.GetBytes("</r>")).ToArray(), "InvalidEncoding"];
        foreach (string hex in new[] { "C2", "E282", "F09F92" })
            yield return [Encoding.UTF8.GetBytes("<r>é😀").Concat(Convert.FromHexString(hex)).ToArray(), "InvalidEncoding"];
        yield return [Encoding.UTF8.GetBytes("<r>é😀&amp"), "TruncatedToken"];
        yield return [Encoding.UTF8.GetBytes("<r>é😀&#x1F64"), "TruncatedToken"];
        yield return [Encoding.UTF8.GetBytes("<r>é😀]]></r>"), "MalformedDocument"];
        yield return [Encoding.UTF8.GetBytes("<r>é😀&#xD800;</r>"), "MalformedSubset"];
    }
    [TestCaseSource(nameof(InvalidCases))]
    public void Invalid_or_final_truncated_text_fails_terminally_at_every_byte_cut(byte[] bytes, string code)
    {
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
            error.Code.ShouldBe(Enum.Parse<ParserErrorCode>(code));
            if (error.Code == ParserErrorCode.InvalidEncoding)
                error.InnerException.ShouldBeOfType<DecoderFallbackException>();
            AssertTerminal(reader, source);
        }
    }

    [Test]
    public void Document_limit_is_not_reset_by_text_refills_or_references()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer,
                documentLimit: Document.Length - 1, historicalExperimentalSemantics: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
            error.Code.ShouldBe(ParserErrorCode.DocumentLimit);
            AssertTerminal(reader, source);
        }
    }

    private static void AssertTerminal(Utf16ConformanceXmlReader reader, BoundaryStream source)
    {
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.NodeType.ShouldBe(CoreXmlNodeType.None);
        reader.Input.EntityDepth.ShouldBe(0);
        int calls = source.ReadCalls;
        reader.Read().ShouldBeFalse();
        reader.Read().ShouldBeFalse();
        reader.Close();
        reader.Close();
        source.ReadCalls.ShouldBe(calls);
        source.CanRead.ShouldBeTrue();
    }

    // Stream transport cuts, not ReadOnlySequence input or nonfinal reader checkpoints.
    private static IEnumerable<(int Cut, int Chunk)> Partitions(int length)
    {
        yield return (length, int.MaxValue); // Contiguous transport control.
        for (int cut = 1; cut < length; cut++) yield return (cut, int.MaxValue);
        yield return (length, 1); // Repeated refills, including inside multibyte scalars.
    }

    private sealed class BoundaryStream(byte[] bytes, int cut, int chunk) : MemoryStream(bytes, writable: false)
    {
        internal int ReadCalls { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++;
            int available = (int)(Position < cut ? cut - Position : Length - Position);
            return base.Read(buffer, offset, Math.Min(count, Math.Min(chunk, available)));
        }
    }
}
