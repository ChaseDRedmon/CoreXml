using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateValueChunkSecurityTests
{
    [TestCase(false)] [TestCase(true)]
    public void Cached_chunks_do_not_read_sources_charge_characters_or_change_entity_frames(bool bytes)
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e 'value😀<child/>'>]><r>&e;end</r>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var text = new RecordingReader(xml, 1);
            using var stream = new TrackingStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(text, true, bufferSize: buffer, historicalExperimentalSemantics: true);
            reader.CanReadValueChunk.ShouldBeTrue();
            reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
            reader.Input.EntityDepth.ShouldBe(1);
            var location = reader.Input.Location;
            long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
            int calls = bytes ? stream.Calls : text.Requests.Count;
            var value = new StringBuilder(); var output = new char[3];
            int count;
            while ((count = reader.ReadValueChunk(output, 0, output.Length)) != 0) value.Append(output, 0, count);
            value.ToString().ShouldBe("value😀"); reader.Value.ShouldBe("");
            (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls);
            reader.Input.Location.ShouldBe(location); reader.Input.EntityDepth.ShouldBe(1);
            reader.Input.Budget.DocumentCharacters.ShouldBe(document); reader.Input.Budget.EntityCharacters.ShouldBe(entity);
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("child");
            while (reader.Read()) { }
            reader.Close(); reader.Close();
            text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Surrogate_capacity_error_is_terminal_without_more_input_or_caller_disposal(bool bytes)
    {
        const string xml = "<r>A😀</r>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var text = new RecordingReader(xml, 1);
            using var stream = new TrackingStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, bufferSize: buffer, baseUri: "source []", historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(text, bufferSize: buffer, baseUri: "source []", historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue();
            reader.ReadValueChunk(new char[2], 0, 2).ShouldBe(1);
            int calls = bytes ? stream.Calls : text.Requests.Count;
            long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.ReadValueChunk(new char[1], 0, 1));
            error.Code.ShouldBe(ParserErrorCode.ValueChunkCapacity);
            error.Location.BaseUri.ShouldBe("source []");
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Input.State.ShouldBe(ParserInputState.Error);
            reader.NodeType.ShouldBe(CoreXmlNodeType.None); reader.Value.ShouldBe("");
            reader.Input.EntityDepth.ShouldBe(0); reader.Input.BufferedCharacters.ShouldBe(0);
            reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.ReadValueChunk(Array.Empty<char>(), 0, 0));
            reader.Input.Budget.DocumentCharacters.ShouldBe(document); reader.Input.Budget.EntityCharacters.ShouldBe(entity);
            (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls);
            reader.Close(); reader.Close();
            reader.ReadState.ShouldBe(CoreXmlReadState.Closed); reader.CanReadValueChunk.ShouldBeTrue();
            text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }
    [TestCase(false,false)] [TestCase(false,true)]
    [TestCase(true,false)] [TestCase(true,true)]
    public void Source_callback_chunk_reentry_is_fail_closed_even_when_swallowed(bool bytes, bool swallow)
    {
        using var text = new RecordingReader("<r>value</r>", 1);
        using var stream = new TrackingStream(Encoding.UTF8.GetBytes("<r>value</r>"));
        Utf16ConformanceXmlReader? reader = null;
        Action callback = () => reader!.ReadValueChunk(Array.Empty<char>(), 0, 0);
        text.BeforeRead = callback; text.SwallowCallbackError = swallow;
        stream.BeforeRead = callback; stream.SwallowCallbackError = swallow;
        using (reader = bytes ? new Utf16ConformanceXmlReader(stream, bufferSize: 1, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, bufferSize: 1, historicalExperimentalSemantics: true))
        {
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            error.Code.ShouldBe(ParserErrorCode.ReentrantOperation);
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.NodeType.ShouldBe(CoreXmlNodeType.None);
            int calls = bytes ? stream.Calls : text.Requests.Count;
            calls.ShouldBe(1); reader.Read().ShouldBeFalse();
            reader.Close(); reader.Close();
            (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls);
            text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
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
