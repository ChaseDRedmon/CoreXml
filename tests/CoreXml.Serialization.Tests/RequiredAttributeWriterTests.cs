using System.Buffers;
using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class RequiredAttributeWriterTests
{
    public sealed class Envelope
    {
        public string? Label { get; set; }

        [XmlElement("entry", IsUnwrapped = true)]
        public List<Entry>? Entries { get; set; }
    }

    public sealed class Entry
    {
        [XmlRequired, XmlAttribute("url")]
        public string? Url { get; set; }

        [XmlRequired, XmlAttribute("count")]
        public int Count { get; set; }

        [XmlRequired, XmlAttribute("active")]
        public bool Active { get; set; }

        [XmlRequired, XmlAttribute("score")]
        public decimal? Score { get; set; } = 0m;

        [XmlAttribute("optional")]
        public int Optional { get; set; }
    }

    public sealed class RequiredElement
    {
        [XmlRequired] public string? Data { get; set; }
    }

    public sealed class Qualified
    {
        [XmlRequired, XmlAttribute("url", Namespace = "urn:label")]
        public string? Url { get; set; }
    }

    public sealed class Observed
    {
        private int _reads;
        internal int Reads => _reads;

        [XmlRequired, XmlAttribute("url")]
        public string Url
        {
            get
            {
                _reads++;
                throw new InvalidOperationException("getter failed");
            }
        }
    }

    [Test]
    public void Only_optional_attributes_can_bypass_the_required_value_check()
    {
        var model = new Entry { Url = "a" };
        var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        _ = XmlSerializer.SerializeToUtf8Bytes(model, options);

        bool found = ReflectionFastWrite.TryGetStreamingPlan(model, typeof(Entry), options, null, out var plan);
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
        {
            found.ShouldBeFalse();
            return;
        }
        found.ShouldBeTrue();
        plan!.Attributes.Where(a => string.Equals(a.Name, "count", StringComparison.Ordinal)).ShouldHaveSingleItem().WriteDirect.ShouldBeNull();
        plan.Attributes.Where(a => string.Equals(a.Name, "active", StringComparison.Ordinal)).ShouldHaveSingleItem().WriteDirect.ShouldBeNull();
        plan.Attributes.Where(a => string.Equals(a.Name, "optional", StringComparison.Ordinal)).ShouldHaveSingleItem().WriteDirect.ShouldNotBeNull();
    }
    [TestCase(XmlIgnoreCondition.Never)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault)]
    public async Task Required_attributes_preserve_defaults_in_all_writers(XmlIgnoreCondition condition)
    {
        var model = new Envelope { Entries = [new() { Url = "a<&\"" }, new() { Url = "b", Active = true, Count = 3 }] };
        var options = new XmlSerializerOptions { DefaultIgnoreCondition = condition, DefaultBufferSize = 32 };
        // Cycle-ignoring mode selects the general writer on this non-polymorphic contract.
        var general = new XmlSerializerOptions(options) { IgnoreReferenceCycles = true };
        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(model, general);
        ReflectionFastWrite.TryGetStreamingPlan(model, typeof(Envelope), general, null, out _).ShouldBeFalse();
        XmlSerializer.SerializeToUtf8Bytes(model, options).ShouldBe(expected);
        ReflectionFastWrite.TryGetStreamingPlan(model, typeof(Envelope), options, null, out var plan).ShouldBeTrue();
        plan!.HasRequiredAttributes.ShouldBeTrue();
        plan.CanPrecompute.ShouldBeFalse();
        ReflectionFastWrite.TrySerializeToBytes(model, typeof(Envelope), options, null, out var bytes).ShouldBeTrue();
        bytes.ShouldBe(expected);
        var root = XElement.Parse(XmlSerializer.Serialize(model, options));
        XElement first = root.Elements("entry").First();
        (first.Attribute("url")?.Value).ShouldBe("a<&\"");
        (first.Attribute("count")?.Value).ShouldBe("0");
        (first.Attribute("active")?.Value).ShouldBe("false");
        (first.Attribute("score")?.Value).ShouldBe("0");
        (first.Attribute("optional")?.Value).ShouldBe(condition == XmlIgnoreCondition.WhenWritingDefault ? null : "0");

        var sink = new ArrayBufferWriter<byte>();
        using (var writer = CoreUtf8XmlWriter.Create(sink, options))
            XmlSerializer.Serialize(writer, model, options);
        sink.WrittenSpan.ToArray().ShouldBe(expected);
        using var memory = new MemoryStream();
        XmlSerializer.Serialize(memory, model, options);
        memory.ToArray().ShouldBe(expected);
        memory.SetLength(0);
        await XmlSerializer.SerializeAsync(memory, model, options);
        memory.ToArray().ShouldBe(expected);
        memory.SetLength(0);
        var pipe = PipeWriter.Create(memory, new StreamPipeWriterOptions(leaveOpen: true));
        await XmlSerializer.SerializeAsync(pipe, model, options);
        await pipe.CompleteAsync();
        memory.ToArray().ShouldBe(expected);
    }
    [TestCase("url")]
    [TestCase("score")]
    public async Task Null_required_attribute_throws_after_earlier_siblings(string name)
    {
        var invalid = new Entry { Url = name is "url" ? null : "second", Score = name is "score" ? null : 1m };
        var model = new Envelope { Label = new string('x', 32768), Entries = [new() { Url = "one" }, invalid] };
        var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault, DefaultBufferSize = 128 };
        string message = $"Required attribute '{name}' is null.";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(model, options)).Message.ShouldBe(message);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.SerializeToUtf8Bytes(invalid, options)).Message.ShouldBe(message);
        var sink = new ArrayBufferWriter<byte>();
        using (var writer = CoreUtf8XmlWriter.Create(sink, options))
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(writer, invalid, options)).Message.ShouldBe(message);
        using var stream = new MemoryStream();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(stream, model, options)).Message.ShouldBe(message);
        (stream.Length > 0).ShouldBeTrue();
        stream.SetLength(0);
        var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => XmlSerializer.SerializeAsync(stream, model, options));
        error.Message.ShouldBe(message);
        (stream.Length > 0).ShouldBeTrue();
        stream.SetLength(0);
        var pipe = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
        var pipelineError = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => XmlSerializer.SerializeAsync(pipe, model, options));
        pipelineError.Message.ShouldBe(message);
        (stream.Length > 0).ShouldBeTrue();
        await pipe.CompleteAsync();
        Encoding.UTF8.GetString(stream.ToArray()).ShouldNotContain("</Envelope>",Shouldly.Case.Sensitive);
    }

    [Test]
    public async Task Pre_cancel_and_getter_failure_do_not_speculate_or_replay()
    {
        var model = new Observed();
        var options = new XmlSerializerOptions();
        using var buffer = new MemoryStream();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() =>
            XmlSerializer.SerializeAsync(buffer, model, options, cancellation.Token));
        model.Reads.ShouldBe(0);
        buffer.Length.ShouldBe(0);
        var failure = await ShouldlyTestExtensions.ShouldThrowExactAsync<TargetInvocationException>(() => XmlSerializer.SerializeAsync(buffer, model, options));
        failure.InnerException.ShouldBeOfType<InvalidOperationException>().Message.ShouldBe("getter failed");
        model.Reads.ShouldBe(1);
    }

    [Test]
    public void Required_elements_override_when_writing_null_and_qualified_attributes_keep_the_general_path()
    {
        var defaultOptions = new XmlSerializerOptions();
        var whenNullOptions = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        var generalWhenNull = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull, IgnoreReferenceCycles = true };
        ReflectionFastWrite.TryGetStreamingPlan(new RequiredElement(), typeof(RequiredElement), defaultOptions, null, out _).ShouldBeTrue();
        ReflectionFastWrite.TryGetStreamingPlan(new RequiredElement(), typeof(RequiredElement), whenNullOptions, null, out _).ShouldBeTrue();
        for (int i = 0; i < 4; i++)
        {
            XmlSerializer.SerializeToUtf8Bytes(new RequiredElement(), whenNullOptions).ShouldBe(                XmlSerializer.SerializeToUtf8Bytes(new RequiredElement(), generalWhenNull));
        }
        ReflectionFastWrite.TryGetStreamingPlan(new Qualified(), typeof(Qualified), defaultOptions, null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(new Qualified(), defaultOptions));
    }

    public sealed class CancelFromAttribute
    {
        internal CancellationTokenSource? Source { get; set; }
        internal int Reads { get; private set; }

        [XmlAttribute("first")]
        public string First
        {
            get { Source!.Cancel(); return "first"; }
        }

        [XmlRequired, XmlAttribute("next")]
        public string? Next
        {
            get { Reads++; return null; }
        }
    }

    [Test]
    public async Task Getter_cancellation_precedes_the_next_required_getter_in_batches_and_at_root()
    {
        await VerifyAsync(x => x);
        await VerifyAsync(x => new List<CancelFromAttribute> { x });

        static async Task VerifyAsync<T>(Func<CancelFromAttribute, T> wrap)
        {
            using var source = new CancellationTokenSource();
            var item = new CancelFromAttribute { Source = source };
            var pipe = new Pipe();
            await Should.ThrowAsync<OperationCanceledException>(() =>
                XmlSerializer.SerializeAsync(pipe.Writer, wrap(item), new XmlSerializerOptions(), source.Token));
            item.Reads.ShouldBe(0);
            await pipe.Writer.CompleteAsync();
            await pipe.Reader.CompleteAsync();
        }
    }

    public sealed class AttributeAndText
    {
        [XmlAttribute("url"), XmlRequired] public string? Url { get; set; }
        [XmlText] public string? Content { get; set; }
    }

    public sealed class TextWrapper
    {
        public AttributeAndText? Inner { get; set; }
    }

    [Test]
    public async Task Text_survives_root_list_and_array_writes_at_both_depths()
    {
        var item = new AttributeAndText { Url = "urn:test", Content = "A & B" };
        var wrapper = new TextWrapper { Inner = item };
        await CheckAsync(new List<AttributeAndText> { item });
        await CheckAsync(new[] { item });
        await CheckAsync(new List<TextWrapper> { wrapper });
        await CheckAsync(new[] { wrapper });

        static async Task CheckAsync<T>(T value)
        {
            var general = new XmlSerializerOptions { IgnoreReferenceCycles = true };
            byte[] expected = XmlSerializer.SerializeToUtf8Bytes(value, general);
            Encoding.UTF8.GetString(expected).ShouldContain("A &amp; B",Shouldly.Case.Sensitive);
            using var stream = new MemoryStream();
            await XmlSerializer.SerializeAsync(stream, value, new XmlSerializerOptions());
            stream.ToArray().ShouldBe(expected);
            stream.SetLength(0);
            var pipe = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
            await XmlSerializer.SerializeAsync(pipe, value, new XmlSerializerOptions());
            await pipe.CompleteAsync();
            stream.ToArray().ShouldBe(expected);
        }
    }

    public sealed class Container
    {
        public NamedItem? Child { get; set; }
    }

    public sealed class NamedItem
    {
        [XmlAttribute("url"), XmlRequired] public string? Url { get; set; }
        public string? DisplayName { get; set; }
    }
    [TestCase(true)]
    [TestCase(false)]
    public async Task Nested_naming_policy_is_independent_of_cache_warmup(bool warm)
    {
        var item = new NamedItem { Url = "urn:sample", DisplayName = "clinic" };
        var value = new Container { Child = item };
        var options = new XmlSerializerOptions { PropertyNamingPolicy = XmlNamingPolicy.CamelCase };
        var general = new XmlSerializerOptions(options) { IgnoreReferenceCycles = true };
        if (warm) _ = XmlSerializer.Serialize(item, options);
        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(value, general);
        Encoding.UTF8.GetString(expected).ShouldContain("<displayName>clinic</displayName>",Shouldly.Case.Sensitive);
        XmlSerializer.SerializeToUtf8Bytes(value, options).ShouldBe(expected);

        using var stream = new MemoryStream();
        var list = new List<NamedItem> { item };
        await XmlSerializer.SerializeAsync(stream, list, new XmlSerializerOptions(options));
        stream.ToArray().ShouldBe(XmlSerializer.SerializeToUtf8Bytes(list, general));
    }

    private sealed class SharedRootContext(XmlTypeInfo root, bool required) : XmlSerializerContext
    {
        private readonly XmlTypeInfo _item = new XmlTypeInfo<NamedItem>("named", static () => new NamedItem(),
            [new XmlPropertyInfo("url", typeof(string), static o => ((NamedItem)o).Url, null,
                XmlMemberKind.Attribute, isRequired: required)]);

        public override XmlTypeInfo? GetTypeInfo(Type type) =>
            type == typeof(Container) ? root : type == typeof(NamedItem) ? _item : null;
    }

    [Test]
    public async Task Contexts_sharing_parent_metadata_do_not_share_child_requiredness()
    {
        var shared = new XmlTypeInfo<Container>("container", static () => new Container(),
            [new XmlPropertyInfo("item", typeof(NamedItem), static o => ((Container)o).Child, null)]);
        var optional = new SharedRootContext(shared, required: false);
        var strict = new SharedRootContext(shared, required: true);
        var model = new Container { Child = new NamedItem() };
        for (int i = 0; i < 3; i++)
        {
            XmlSerializer.Serialize(model, optional).ShouldNotContain("url",Shouldly.Case.Sensitive);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(model, strict));
            using var buffer = new MemoryStream();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => XmlSerializer.SerializeAsync(buffer, model, strict));
        }
    }
}
