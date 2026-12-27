// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase("lang='US' xml:lang='en-US'","US","en-US")]
    [TestCase("xml:lang='fr-CA' lang='CA'","CA","fr-CA")]
    [TestCase("xml:lang=''",null,"")]
    [TestCase("lang='und'","und",null)]
    [TestCase("xmlns:p='urn:other' p:lang='other'",null,null)]
    [TestCase("xmlns:xml='http://www.w3.org/XML/1998/namespace' xml:lang='zh-Hant'",null,"zh-Hant")]
    public void Attributes_match_by_expanded_name(string attrs, string? plain, string? language)
    {
        byte[] xml = Encoding.UTF8.GetBytes(Root + attrs + " />");
        var context = LocalizedEntryContext.Default;
        (context.TryDeserialize(typeof(LocalizedEntry), xml, out var value)).ShouldBeTrue();
        Check(value.ShouldBeOfType<LocalizedEntry>());
        Check(S.Deserialize<LocalizedEntry>(xml, new XmlSerializerOptions())!);
        using var reader = new XmlByteReader(xml, context.Options, normalizeParserFailures: true);
        reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
        (context.TryDeserialize(typeof(LocalizedEntry), reader, out value)).ShouldBeTrue();
        Check(value.ShouldBeOfType<LocalizedEntry>());

        void Check(LocalizedEntry model)
        {
            model.Plain.ShouldBe(plain);
            model.Language.ShouldBe(language);
        }
    }
    [TestCase("xmlns:xml='urn:wrong' xml:lang='en'")]
    [TestCase("xmlns:p='http://www.w3.org/XML/1998/namespace' p:lang='en'")]
    [TestCase("xml:lang='en' xml:lang='fr'")]
    public void Invalid_bindings_and_duplicates_do_not_commit(string attrs)
    {
        byte[] xml = Encoding.UTF8.GetBytes(Root + attrs + " />");
        var context = LocalizedEntryContext.Default;
        (context.TryDeserialize(typeof(LocalizedEntry), xml, out var value)).ShouldBeFalse();
        value.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<LocalizedEntry>(xml, context));
    }

    [Test]
    public void Invalid_language_characters_fail_before_attribute_output()
    {
        var context = LocalizedEntryContext.Default;
        var sample = new LocalizedEntry { Language = "fr\u0001" };
        var buffer = new ArrayBufferWriter<byte>();
        using var core = CoreUtf8XmlWriter.Create(buffer, context.Options);
        var direct = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => context.TrySerialize(typeof(LocalizedEntry), sample, out _));
        var bridged = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => context.TrySerialize(typeof(LocalizedEntry), sample, core));
        bridged.Message.ShouldBe(direct.Message);
        bridged.ParamName.ShouldBe(direct.ParamName);
    }

    [Test]
    public void Other_namespace_and_space_stay_on_their_existing_paths()
    {
        var context = LocalizedEntryContext.Default;
        (context.TrySerialize(typeof(OtherLanguageEntry), new OtherLanguageEntry(), out _)).ShouldBeFalse();
        (context.TryDeserialize(typeof(OtherLanguageEntry), "<OtherLanguageEntry />"u8, out _)).ShouldBeFalse();
        (context.TrySerialize(typeof(SpaceEntry), new SpaceEntry(), out _)).ShouldBeFalse();
        (context.TryDeserialize(typeof(SpaceEntry), "<SpaceEntry />"u8, out _)).ShouldBeFalse();
    }
    [TestCase(false,false,XmlIgnoreCondition.Never)]
    [TestCase(false,true,XmlIgnoreCondition.WhenWritingNull)]
    [TestCase(true,false,XmlIgnoreCondition.Never)]
    [TestCase(true,true,XmlIgnoreCondition.WhenWritingDefault)]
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
        context.TrySerialize(typeof(LocalizedEntry), model, out var bytes).ShouldBeTrue();
        bytes.ShouldBe(expected);
        CheckShape(expected);

        var buffer = new ArrayBufferWriter<byte>();
        context.TrySerialize(typeof(LocalizedEntry), model, buffer).ShouldBeTrue();
        buffer.WrittenSpan.ToArray().ShouldBe(expected);

        using var output = new MemoryStream();
        var writer = PipeWriter.Create(output, new StreamPipeWriterOptions(leaveOpen: true));
        context.TrySerializeAsync(typeof(LocalizedEntry), model, writer, CancellationToken.None, out Task? task).ShouldBeTrue();
        await task!;
        await writer.CompleteAsync();
        output.ToArray().ShouldBe(expected);

        // The writer bridge has its own settings and XML prefix handling.
        var bridge = new LocalizedEntryContext(new XmlSerializerOptions { DefaultIgnoreCondition = global });
        buffer.Clear();
        using (var core = CoreUtf8XmlWriter.Create(buffer, bridge.Options))
        {
            bridge.TrySerialize(typeof(LocalizedEntry), model, core).ShouldBeTrue();
            core.Flush();
        }
        CheckShape(buffer.WrittenSpan.ToArray());
        var copy = S.Deserialize<LocalizedEntry>(expected, context)!;
        copy.Language.ShouldBe(model.Language);
        copy.Title.ShouldBe(model.Title);
        copy.Data.ShouldBe(model.Data);
        (copy.Label?.Language).ShouldBe(model.Label?.Language);
        (copy.More?.Count).ShouldBe(model.More?.Count);

        void CheckShape(byte[] result)
        {
            var root = XElement.Load(new MemoryStream(result));
            ((string?)root.Attribute("lang")).ShouldBe("plain");
            ((string?)root.Attribute(XmlLang)).ShouldBe("fr-CA");
            if (present)
            {
                root.Element("Title").ShouldNotBeNull();
                ((string?)root.Element("Label")!.Attribute(XmlLang)).ShouldBe("it-IT");
                root.Element("More")!.Elements().Count().ShouldBe(200);
                root.Element("More")!.Descendants("Caption").ShouldBeEmpty();
                root.Descendants("Other").Count(e => string.Equals((string?)e.Attribute(Nil), "true", StringComparison.Ordinal)).ShouldBe(global == XmlIgnoreCondition.Never ? 201 : 0);
            }
            else
            {
                foreach (string name in new[] { "Title", "Data", "Label", "More" }) root.Element(name).ShouldBeNull();
            }
            if (global == XmlIgnoreCondition.Never) ((string?)root.Element("Ordinary")?.Attribute(Nil)).ShouldBe("true");
            else root.Element("Ordinary").ShouldBeNull();
        }
    }
}
