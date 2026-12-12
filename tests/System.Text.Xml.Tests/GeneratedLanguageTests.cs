// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Internal.Writer;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

[XmlRoot("Entry", Namespace = "urn:example:entry")]
public sealed class LocalizedEntry
{
    [XmlAttribute("lang")] public string? Plain { get; set; }
    [XmlAttribute("lang", Namespace = "http://www.w3.org/XML/1998/namespace")]
    public string? Language { get; set; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public string? Title { get; set; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public byte[]? Data { get; set; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public LocalizedLabel? Label { get; set; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public List<LocalizedLabel>? More { get; set; }
    public string? Ordinary { get; set; }
}

public sealed class LocalizedLabel
{
    [XmlAttribute("lang", Namespace = "http://www.w3.org/XML/1998/namespace")]
    public string? Language { get; set; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public string? Caption { get; set; }
    public string? Other { get; set; }
}

public sealed class OtherLanguageEntry
{
    [XmlAttribute("lang", Namespace = "urn:other")]
    public string? Language { get; set; }
}

public sealed class SpaceEntry
{
    [XmlAttribute("space", Namespace = "http://www.w3.org/XML/1998/namespace")]
    public string? Space { get; set; }
}

[XmlSerializable(typeof(LocalizedEntry))]
[XmlSerializable(typeof(LocalizedLabel))]
[XmlSerializable(typeof(OtherLanguageEntry))]
[XmlSerializable(typeof(SpaceEntry))]
public sealed partial class LocalizedEntryContext : XmlSerializerContext;

public sealed class GeneratedLanguageTests
{
    private static readonly XName XmlLang = XNamespace.Xml + "lang";
    private static readonly XName Nil = XNamespace.Get("http://www.w3.org/2001/XMLSchema-instance") + "nil";
    private const string Root = "<Entry xmlns=\"urn:example:entry\" ";

    [Theory]
    [InlineData("lang='US' xml:lang='en-US'", "US", "en-US")]
    [InlineData("xml:lang='fr-CA' lang='CA'", "CA", "fr-CA")]
    [InlineData("xml:lang=''", null, "")]
    [InlineData("lang='und'", "und", null)]
    [InlineData("xmlns:p='urn:other' p:lang='other'", null, null)]
    [InlineData("xmlns:xml='http://www.w3.org/XML/1998/namespace' xml:lang='zh-Hant'", null, "zh-Hant")]
    public void Attributes_match_by_expanded_name(string attrs, string? plain, string? language)
    {
        byte[] xml = Encoding.UTF8.GetBytes(Root + attrs + " />");
        var context = LocalizedEntryContext.Default;
        Assert.True(context.TryDeserialize(typeof(LocalizedEntry), xml, out var value));
        Check(Assert.IsType<LocalizedEntry>(value));
        Check(S.Deserialize<LocalizedEntry>(xml, new XmlSerializerOptions())!);
        using var reader = new XmlByteReader(xml, context.Options, normalizeParserFailures: true);
        Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
        Assert.True(context.TryDeserialize(typeof(LocalizedEntry), reader, out value));
        Check(Assert.IsType<LocalizedEntry>(value));

        void Check(LocalizedEntry model)
        {
            Assert.Equal(plain, model.Plain);
            Assert.Equal(language, model.Language);
        }
    }

    [Theory]
    [InlineData("xmlns:xml='urn:wrong' xml:lang='en'")]
    [InlineData("xmlns:p='http://www.w3.org/XML/1998/namespace' p:lang='en'")]
    [InlineData("xml:lang='en' xml:lang='fr'")]
    public void Invalid_bindings_and_duplicates_do_not_commit(string attrs)
    {
        byte[] xml = Encoding.UTF8.GetBytes(Root + attrs + " />");
        var context = LocalizedEntryContext.Default;
        Assert.False(context.TryDeserialize(typeof(LocalizedEntry), xml, out var value));
        Assert.Null(value);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<LocalizedEntry>(xml, context));
    }

    [Fact]
    public void Invalid_language_characters_fail_before_attribute_output()
    {
        var context = LocalizedEntryContext.Default;
        var sample = new LocalizedEntry { Language = "fr\u0001" };
        var buffer = new ArrayBufferWriter<byte>();
        using var core = CoreUtf8XmlWriter.Create(buffer, context.Options);
        var direct = Assert.Throws<ArgumentException>(() => context.TrySerialize(typeof(LocalizedEntry), sample, out _));
        var bridged = Assert.Throws<ArgumentException>(() => context.TrySerialize(typeof(LocalizedEntry), sample, core));
        Assert.Equal(direct.Message, bridged.Message);
        Assert.Equal(direct.ParamName, bridged.ParamName);
    }

    [Fact]
    public void Other_namespace_and_space_stay_on_their_existing_paths()
    {
        var context = LocalizedEntryContext.Default;
        Assert.False(context.TrySerialize(typeof(OtherLanguageEntry), new OtherLanguageEntry(), out _));
        Assert.False(context.TryDeserialize(typeof(OtherLanguageEntry), "<OtherLanguageEntry />"u8, out _));
        Assert.False(context.TrySerialize(typeof(SpaceEntry), new SpaceEntry(), out _));
        Assert.False(context.TryDeserialize(typeof(SpaceEntry), "<SpaceEntry />"u8, out _));
    }

    [Theory]
    [InlineData(false, false, XmlIgnoreCondition.Never)]
    [InlineData(false, true, XmlIgnoreCondition.WhenWritingNull)]
    [InlineData(true, false, XmlIgnoreCondition.Never)]
    [InlineData(true, true, XmlIgnoreCondition.WhenWritingDefault)]
    public async Task Member_omission_stays_local_across_writers(bool present, bool indent, XmlIgnoreCondition global)
    {
        var model = new LocalizedEntry { Plain = "plain", Language = "fr-CA" };
        if (present)
        {
            model.Title = "";
            model.Data = new byte[32_768];
            model.Data[^1] = 42;
            model.Label = new() { Language = "it-IT", Caption = "one & two" };
            model.More = Enumerable.Range(0, 200).Select(_ => new LocalizedLabel { Language = "de" }).ToList();
        }

        var context = new LocalizedEntryContext(new XmlSerializerOptions { WriteIndented = indent, DefaultIgnoreCondition = global });
        var reflection = new XmlSerializerOptions { WriteIndented = indent, DefaultIgnoreCondition = global };
        byte[] expected = S.SerializeToUtf8Bytes(model, reflection);
        Assert.True(context.TrySerialize(typeof(LocalizedEntry), model, out var bytes));
        Assert.Equal(expected, bytes);
        CheckShape(expected);

        var buffer = new ArrayBufferWriter<byte>();
        Assert.True(context.TrySerialize(typeof(LocalizedEntry), model, buffer));
        Assert.Equal(expected, buffer.WrittenSpan.ToArray());

        using var output = new MemoryStream();
        var writer = PipeWriter.Create(output, new StreamPipeWriterOptions(leaveOpen: true));
        Assert.True(context.TrySerializeAsync(typeof(LocalizedEntry), model, writer, CancellationToken.None, out Task? task));
        await task!;
        await writer.CompleteAsync();
        Assert.Equal(expected, output.ToArray());

        // The writer bridge has its own settings and XML prefix handling.
        var bridge = new LocalizedEntryContext(new XmlSerializerOptions { DefaultIgnoreCondition = global });
        buffer.Clear();
        using (var core = CoreUtf8XmlWriter.Create(buffer, bridge.Options))
        {
            Assert.True(bridge.TrySerialize(typeof(LocalizedEntry), model, core));
            core.Flush();
        }
        CheckShape(buffer.WrittenSpan.ToArray());
        var copy = S.Deserialize<LocalizedEntry>(expected, context)!;
        Assert.Equal(model.Language, copy.Language);
        Assert.Equal(model.Title, copy.Title);
        Assert.Equal(model.Data, copy.Data);
        Assert.Equal(model.Label?.Language, copy.Label?.Language);
        Assert.Equal(model.More?.Count, copy.More?.Count);

        void CheckShape(byte[] result)
        {
            var root = XElement.Load(new MemoryStream(result));
            Assert.Equal("plain", (string?)root.Attribute("lang"));
            Assert.Equal("fr-CA", (string?)root.Attribute(XmlLang));
            if (present)
            {
                Assert.NotNull(root.Element("Title"));
                Assert.Equal("it-IT", (string?)root.Element("Label")!.Attribute(XmlLang));
                Assert.Equal(200, root.Element("More")!.Elements().Count());
                Assert.Empty(root.Element("More")!.Descendants("Caption"));
                Assert.Equal(global == XmlIgnoreCondition.Never ? 201 : 0,
                    root.Descendants("Other").Count(e => string.Equals((string?)e.Attribute(Nil), "true", StringComparison.Ordinal)));
            }
            else
            {
                foreach (string name in new[] { "Title", "Data", "Label", "More" }) Assert.Null(root.Element(name));
            }
            if (global == XmlIgnoreCondition.Never) Assert.Equal("true", (string?)root.Element("Ordinary")?.Attribute(Nil));
            else Assert.Null(root.Element("Ordinary"));
        }
    }
}
