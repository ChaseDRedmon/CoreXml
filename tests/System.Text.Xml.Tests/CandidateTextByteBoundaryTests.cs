using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateTextByteBoundaryTests
{
    private const string Document = "<r>é€😀\r\nx\rY&amp;&#xD;&#x1F642;]]&gt;<e/>tail</r>";
    private const string LogicalText = "é€😀\nx\nY&\r🙂]]>";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(64)]
    public void Complete_text_and_following_events_are_independent_of_every_byte_cut(int characterBuffer)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: characterBuffer,
                documentLimit: Document.Length, historicalExperimentalSemantics: true);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            Assert.Equal("r", reader.Name);
            Assert.Equal(0, reader.Depth);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
            Assert.Equal(LogicalText, reader.Value);
            Assert.Equal(1, reader.Depth);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            Assert.Equal("e", reader.Name);
            Assert.True(reader.IsEmptyElement);
            Assert.Equal(1, reader.Depth);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
            Assert.Equal("tail", reader.Value);
            Assert.Equal(1, reader.Depth);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.Equal("r", reader.Name);
            Assert.Equal(0, reader.Depth);
            Assert.False(reader.Read());
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            Assert.Equal(Document.Length, reader.Input.Budget.DocumentCharacters);
            Assert.Equal(0, reader.Input.Budget.EntityCharacters);
            int calls = source.ReadCalls;
            Assert.False(reader.Read());
            reader.Close();
            Assert.Equal(calls, source.ReadCalls);
            Assert.True(source.CanRead);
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

    [Theory]
    [MemberData(nameof(InvalidCases))]
    public void Invalid_or_final_truncated_text_fails_terminally_at_every_byte_cut(byte[] bytes, string code)
    {
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            var error = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
            Assert.Equal(Enum.Parse<ParserErrorCode>(code), error.Code);
            if (error.Code == ParserErrorCode.InvalidEncoding)
                Assert.IsType<DecoderFallbackException>(error.InnerException);
            AssertTerminal(reader, source);
        }
    }

    [Fact]
    public void Document_limit_is_not_reset_by_text_refills_or_references()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer,
                documentLimit: Document.Length - 1, historicalExperimentalSemantics: true);
            var error = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
            Assert.Equal(ParserErrorCode.DocumentLimit, error.Code);
            AssertTerminal(reader, source);
        }
    }

    private static void AssertTerminal(CandidateXmlReader reader, BoundaryStream source)
    {
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
        Assert.Equal(0, reader.Input.EntityDepth);
        int calls = source.ReadCalls;
        Assert.False(reader.Read());
        Assert.False(reader.Read());
        reader.Close();
        reader.Close();
        Assert.Equal(calls, source.ReadCalls);
        Assert.True(source.CanRead);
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
