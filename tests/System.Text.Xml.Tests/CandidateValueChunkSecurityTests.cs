using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class CandidateValueChunkSecurityTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Cached_chunks_do_not_read_sources_charge_characters_or_change_entity_frames(bool bytes)
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e 'value😀<child/>'>]><r>&e;end</r>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var text = new RecordingReader(xml, 1);
            using var stream = new TrackingStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new CandidateXmlReader(text, true, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.True(reader.CanReadValueChunk);
            Assert.True(reader.Read()); Assert.True(reader.Read()); Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
            Assert.Equal(1, reader.Input.EntityDepth);
            var location = reader.Input.Location;
            long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
            int calls = bytes ? stream.Calls : text.Requests.Count;
            var value = new StringBuilder(); var output = new char[3];
            int count;
            while ((count = reader.ReadValueChunk(output, 0, output.Length)) != 0) value.Append(output, 0, count);
            Assert.Equal("value😀", value.ToString()); Assert.Equal("", reader.Value);
            Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count);
            Assert.Equal(location, reader.Input.Location); Assert.Equal(1, reader.Input.EntityDepth);
            Assert.Equal(document, reader.Input.Budget.DocumentCharacters); Assert.Equal(entity, reader.Input.Budget.EntityCharacters);
            Assert.True(reader.Read()); Assert.Equal("child", reader.Name);
            while (reader.Read()) { }
            reader.Close(); reader.Close();
            Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Surrogate_capacity_error_is_terminal_without_more_input_or_caller_disposal(bool bytes)
    {
        const string xml = "<r>A😀</r>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var text = new RecordingReader(xml, 1);
            using var stream = new TrackingStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new CandidateXmlReader(stream, bufferSize: buffer, baseUri: "source []", historicalExperimentalSemantics: true)
                : new CandidateXmlReader(text, bufferSize: buffer, baseUri: "source []", historicalExperimentalSemantics: true);
            Assert.True(reader.Read()); Assert.True(reader.Read());
            Assert.Equal(1, reader.ReadValueChunk(new char[2], 0, 2));
            int calls = bytes ? stream.Calls : text.Requests.Count;
            long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
            var error = Assert.Throws<ParserFailure>(() => reader.ReadValueChunk(new char[1], 0, 1));
            Assert.Equal(ParserErrorCode.ValueChunkCapacity, error.Code);
            Assert.Equal("source []", error.Location.BaseUri);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.Equal(ParserInputState.Error, reader.Input.State);
            Assert.Equal(CoreXmlNodeType.None, reader.NodeType); Assert.Equal("", reader.Value);
            Assert.Equal(0, reader.Input.EntityDepth); Assert.Equal(0, reader.Input.BufferedCharacters);
            Assert.False(reader.Read()); Assert.False(reader.Read());
            Assert.Throws<InvalidOperationException>(() => reader.ReadValueChunk(Array.Empty<char>(), 0, 0));
            Assert.Equal(document, reader.Input.Budget.DocumentCharacters); Assert.Equal(entity, reader.Input.Budget.EntityCharacters);
            Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count);
            reader.Close(); reader.Close();
            Assert.Equal(CoreXmlReadState.Closed, reader.ReadState); Assert.True(reader.CanReadValueChunk);
            Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public void Source_callback_chunk_reentry_is_fail_closed_even_when_swallowed(bool bytes, bool swallow)
    {
        using var text = new RecordingReader("<r>value</r>", 1);
        using var stream = new TrackingStream(Encoding.UTF8.GetBytes("<r>value</r>"));
        CandidateXmlReader? reader = null;
        Action callback = () => reader!.ReadValueChunk(Array.Empty<char>(), 0, 0);
        text.BeforeRead = callback; text.SwallowCallbackError = swallow;
        stream.BeforeRead = callback; stream.SwallowCallbackError = swallow;
        using (reader = bytes ? new CandidateXmlReader(stream, bufferSize: 1, historicalExperimentalSemantics: true) : new CandidateXmlReader(text, bufferSize: 1, historicalExperimentalSemantics: true))
        {
            var error = Assert.Throws<ParserFailure>(() => reader.Read());
            Assert.Equal(ParserErrorCode.ReentrantOperation, error.Code);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
            int calls = bytes ? stream.Calls : text.Requests.Count;
            Assert.Equal(1, calls); Assert.False(reader.Read());
            reader.Close(); reader.Close();
            Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count);
            Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    private sealed class TrackingStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        internal Action? BeforeRead { get; set; }
        internal bool SwallowCallbackError { get; set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            Calls++;
            var callback = BeforeRead; BeforeRead = null;
            try { callback?.Invoke(); }
            catch when (SwallowCallbackError) { }
            return base.Read(buffer, offset, Math.Min(1, count));
        }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
