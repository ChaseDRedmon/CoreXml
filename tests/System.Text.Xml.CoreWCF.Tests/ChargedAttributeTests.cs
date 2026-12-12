// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.CompilerServices;
using System.Xml;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests;

public sealed class ChargedAttributeTests
{
    private static XmlDictionaryReader Open(string xml, string transport)
    {
        XmlDictionaryReader reader;
        if (string.Equals(transport, "binary", StringComparison.Ordinal))
        {
            using var stream = new MemoryStream();
            using (var source = XmlReader.Create(new StringReader(xml)))
            using (var writer = XmlDictionaryWriter.CreateBinaryWriter(stream, null, null, false))
                writer.WriteNode(source, false);
            reader = XmlDictionaryReader.CreateBinaryReader(stream.ToArray(), XmlDictionaryReaderQuotas.Max);
        }
        else if (string.Equals(transport, "wrapped", StringComparison.Ordinal))
        {
            reader = XmlDictionaryReader.CreateDictionaryReader(XmlReader.Create(new StringReader(xml)));
        }
        else
        {
            reader = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(xml), XmlDictionaryReaderQuotas.Max);
        }
        reader.MoveToContent();
        return reader;
    }

    [Theory]
    [InlineData("text")]
    [InlineData("wrapped")]
    [InlineData("binary")]
    public void Charges_all_decoded_attributes_on_entry_even_outside_the_reused_slots(string transport)
    {
        string longValue = new('x', 257);
        string xml = $"<part a='α&amp;🌲' b='{longValue}' c='3' d='4' e='extra' xmlns:q='urn:q' q:f='6'/>";
        int limit = "α&🌲".Length + longValue.Length + "34extraurn:q6".Length;
        var reader = new XmlDictionaryCoreXmlReader();
        using var tooMuch = Open(xml, transport);
        Assert.Throws<XmlException>(() => reader.Reset(tooMuch, null, null,
            new XmlSerializerOptions { MaxCharactersInDocument = limit - 1 }));
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.Equal(string.Empty, reader.Value);
        using var source = Open(xml, transport);
        reader.Reset(source, null, null, new XmlSerializerOptions { MaxCharactersInDocument = limit });
        Assert.Equal(7, reader.AttributeCount);
        Assert.True(reader.MoveToFirstAttribute());
        for (int i = 0; i < reader.AttributeCount; i++)
        {
            if (i > 0) Assert.True(reader.MoveToNextAttribute());
            Assert.Equal(source.GetAttribute(i), reader.Value);
            Assert.Equal(reader.GetAttribute(reader.LocalName, reader.NamespaceURI), reader.Value);
        }
        Assert.False(reader.MoveToNextAttribute());
        Assert.Equal(source.Value, reader.Value);
        Assert.True(reader.MoveToElement());
        if (!reader.IsEmptyElement)
        {
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.Equal("part", reader.LocalName);
        }
        Assert.False(reader.Read());
        Assert.True(reader.EOF);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("wrapped")]
    [InlineData("binary")]
    public void Repositioning_and_siblings_do_not_share_values(string transport)
    {
        const string xml = "<r><a x='first' y='second' z='third'/><b x='next'/><c x='after'/></r>";
        using var source = Open(xml, transport);
        var reader = new XmlDictionaryCoreXmlReader();
        reader.Reset(source, null, null, new XmlSerializerOptions { MaxCharactersInDocument = 25 });
        Assert.True(reader.Read());
        Assert.True(reader.MoveToFirstAttribute());
        Assert.Equal("first", reader.Value);
        Assert.True(reader.MoveToNextAttribute());
        Assert.Equal("second", reader.Value);
        Assert.True(reader.MoveToFirstAttribute());
        Assert.False(reader.MoveToAttribute("absent"));
        Assert.Equal("first", reader.Value);
        Assert.True(reader.MoveToAttribute("y"));
        Assert.Equal("second", reader.Value);
        Assert.True(reader.MoveToNextAttribute());
        Assert.Equal("third", reader.Value);
        Assert.True(reader.MoveToAttribute("x", ""));
        Assert.Equal("first", reader.Value);
        reader.MoveToAttribute(2);
        Assert.Equal("third", reader.Value);
        Assert.True(reader.ReadAttributeValue());
        Assert.Equal("third", reader.Value);
        Assert.True(reader.MoveToElement());
        reader.Skip();
        Assert.True(reader.MoveToFirstAttribute());
        Assert.Equal("next", reader.Value);
        Assert.True(reader.Read());
        if (reader.NodeType == CoreXmlNodeType.EndElement)
        {
            Assert.Equal("b", reader.LocalName);
            Assert.True(reader.Read());
        }
        Assert.Equal("c", reader.LocalName);
        Assert.True(reader.MoveToFirstAttribute());
        Assert.Equal("after", reader.Value);
        reader.Detach();
        Assert.Equal(string.Empty, reader.Value);
        using var replacement = Open("<d x='fresh'/>", transport);
        reader.Reset(replacement, null, null);
        Assert.True(reader.MoveToFirstAttribute());
        Assert.Equal("fresh", reader.Value);
    }

    [Theory]
    [InlineData("text", false)]
    [InlineData("text", true)]
    [InlineData("binary", false)]
    [InlineData("binary", true)]
    [InlineData("wrapped", false)]
    [InlineData("wrapped", true)]
    public void Chunk_and_revisit_follow_the_underlying_cursor(string transport, bool inspectFirst)
    {
        const string xml = "<part id='abcdef' other='more'/>";
        using var reference = Open(xml, transport);
        using var source = Open(xml, transport);
        var reader = new XmlDictionaryCoreXmlReader();
        reader.Reset(source, null, null, new XmlSerializerOptions { MaxCharactersInDocument = 10 });
        Assert.True(reference.MoveToFirstAttribute());
        Assert.True(reader.MoveToFirstAttribute());
        if (inspectFirst) Assert.Equal(reference.Value, reader.Value);
        char[] expected = new char[2], actual = new char[2];
        Assert.Equal(reference.ReadValueChunk(expected, 0, 2), reader.ReadValueChunk(actual, 0, 2));
        Assert.Equal(expected, actual);
        Assert.Equal(reference.Value, reader.Value);
        Assert.True(reference.MoveToElement());
        Assert.True(reader.MoveToElement());
        Assert.True(reference.MoveToFirstAttribute());
        Assert.True(reader.MoveToFirstAttribute());
        Assert.Equal(reference.Value, reader.Value);
        Assert.True(reader.MoveToNextAttribute());
        Assert.Equal("more", reader.Value);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("wrapped")]
    [InlineData("binary")]
    public void Failed_scalar_leaves_the_child_owning_its_attributes(string transport)
    {
        const string xml = "<n a='outer'>1<child a='inner'/>2</n>";
        Check(reader => reader.ReadElementContentAsString());
        Check(reader => reader.ReadElementContentAsInt());
        Check(reader => reader.ReadElementContentAsLong());
        Check(reader => reader.ReadElementContentAsDecimal());
        Check(reader => reader.ReadElementContentAsBoolean());

        void Check(Action<XmlDictionaryCoreXmlReader> read)
        {
            using var source = Open(xml, transport);
            var reader = new XmlDictionaryCoreXmlReader();
            reader.Reset(source, null, null, new XmlSerializerOptions());
            Assert.Throws<XmlException>(() => read(reader));
            Assert.True(source.IsStartElement("child"));
            Assert.True(reader.MoveToFirstAttribute());
            Assert.Equal("inner", reader.Value);
        }
    }

    [Fact]
    public void Detach_releases_decoded_values_even_on_an_incomplete_scan()
    {
        var reader = new XmlDictionaryCoreXmlReader();
        WeakReference decoded = DetachDuringScan(reader);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(decoded.IsAlive);
        GC.KeepAlive(reader);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DetachDuringScan(XmlDictionaryCoreXmlReader reader)
    {
        using var source = Open("<part id='decoded-text-for-one-request-only'/>", "text");
        reader.Reset(source, null, null, new XmlSerializerOptions());
        Assert.True(reader.MoveToFirstAttribute());
        var value = new WeakReference(reader.Value);
        reader.Detach();
        return value;
    }
}
