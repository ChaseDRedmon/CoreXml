// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests;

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
    [TestCase("text")]
    [TestCase("wrapped")]
    [TestCase("binary")]
    public void Charges_all_decoded_attributes_on_entry_even_outside_the_reused_slots(string transport)
    {
        string longValue = new('x', 257);
        string xml = $"<part a='α&amp;🌲' b='{longValue}' c='3' d='4' e='extra' xmlns:q='urn:q' q:f='6'/>";
        int limit = "α&🌲".Length + longValue.Length + "34extraurn:q6".Length;
        var reader = new XmlDictionaryCoreXmlReader();
        using var tooMuch = Open(xml, transport);
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.Reset(tooMuch,
            new XmlSerializerOptions { MaxCharactersInDocument = limit - 1 }));
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.Value.ShouldBe(string.Empty);
        using var source = Open(xml, transport);
        reader.Reset(source, new XmlSerializerOptions { MaxCharactersInDocument = limit });
        reader.AttributeCount.ShouldBe(7);
        reader.MoveToFirstAttribute().ShouldBeTrue();
        for (int i = 0; i < reader.AttributeCount; i++)
        {
            if (i > 0) reader.MoveToNextAttribute().ShouldBeTrue();
            reader.Value.ShouldBe(source.GetAttribute(i));
            reader.Value.ShouldBe(reader.GetAttribute(reader.LocalName, reader.NamespaceURI));
        }
        reader.MoveToNextAttribute().ShouldBeFalse();
        reader.Value.ShouldBe(source.Value);
        reader.MoveToElement().ShouldBeTrue();
        if (!reader.IsEmptyElement)
        {
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.LocalName.ShouldBe("part");
        }
        reader.Read().ShouldBeFalse();
        reader.EOF.ShouldBeTrue();
    }
    [TestCase("text")]
    [TestCase("wrapped")]
    [TestCase("binary")]
    public void Repositioning_and_siblings_do_not_share_values(string transport)
    {
        const string xml = "<r><a x='first' y='second' z='third'/><b x='next'/><c x='after'/></r>";
        using var source = Open(xml, transport);
        var reader = new XmlDictionaryCoreXmlReader();
        reader.Reset(source, new XmlSerializerOptions { MaxCharactersInDocument = 25 });
        reader.Read().ShouldBeTrue();
        reader.MoveToFirstAttribute().ShouldBeTrue();
        reader.Value.ShouldBe("first");
        reader.MoveToNextAttribute().ShouldBeTrue();
        reader.Value.ShouldBe("second");
        reader.MoveToFirstAttribute().ShouldBeTrue();
        reader.MoveToAttribute("absent").ShouldBeFalse();
        reader.Value.ShouldBe("first");
        reader.MoveToAttribute("y").ShouldBeTrue();
        reader.Value.ShouldBe("second");
        reader.MoveToNextAttribute().ShouldBeTrue();
        reader.Value.ShouldBe("third");
        reader.MoveToAttribute("x", "").ShouldBeTrue();
        reader.Value.ShouldBe("first");
        reader.MoveToAttribute(2);
        reader.Value.ShouldBe("third");
        reader.ReadAttributeValue().ShouldBeTrue();
        reader.Value.ShouldBe("third");
        reader.MoveToElement().ShouldBeTrue();
        reader.Skip();
        reader.MoveToFirstAttribute().ShouldBeTrue();
        reader.Value.ShouldBe("next");
        reader.Read().ShouldBeTrue();
        if (reader.NodeType == CoreXmlNodeType.EndElement)
        {
            reader.LocalName.ShouldBe("b");
            reader.Read().ShouldBeTrue();
        }
        reader.LocalName.ShouldBe("c");
        reader.MoveToFirstAttribute().ShouldBeTrue();
        reader.Value.ShouldBe("after");
        reader.Detach();
        reader.Value.ShouldBe(string.Empty);
        using var replacement = Open("<d x='fresh'/>", transport);
        reader.Reset(replacement);
        reader.MoveToFirstAttribute().ShouldBeTrue();
        reader.Value.ShouldBe("fresh");
    }
    [TestCase("text",false)]
    [TestCase("text",true)]
    [TestCase("binary",false)]
    [TestCase("binary",true)]
    [TestCase("wrapped",false)]
    [TestCase("wrapped",true)]
    public void Chunk_and_revisit_follow_the_underlying_cursor(string transport, bool inspectFirst)
    {
        const string xml = "<part id='abcdef' other='more'/>";
        using var reference = Open(xml, transport);
        using var source = Open(xml, transport);
        var reader = new XmlDictionaryCoreXmlReader();
        reader.Reset(source, new XmlSerializerOptions { MaxCharactersInDocument = 10 });
        reference.MoveToFirstAttribute().ShouldBeTrue();
        reader.MoveToFirstAttribute().ShouldBeTrue();
        if (inspectFirst) reader.Value.ShouldBe(reference.Value);
        char[] expected = new char[2], actual = new char[2];
        reader.ReadValueChunk(actual, 0, 2).ShouldBe(reference.ReadValueChunk(expected, 0, 2));
        actual.ShouldBe(expected);
        reader.Value.ShouldBe(reference.Value);
        reference.MoveToElement().ShouldBeTrue();
        reader.MoveToElement().ShouldBeTrue();
        reference.MoveToFirstAttribute().ShouldBeTrue();
        reader.MoveToFirstAttribute().ShouldBeTrue();
        reader.Value.ShouldBe(reference.Value);
        reader.MoveToNextAttribute().ShouldBeTrue();
        reader.Value.ShouldBe("more");
    }
    [TestCase("text")]
    [TestCase("wrapped")]
    [TestCase("binary")]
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
            reader.Reset(source, new XmlSerializerOptions());
            ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => read(reader));
            source.IsStartElement("child").ShouldBeTrue();
            reader.MoveToFirstAttribute().ShouldBeTrue();
            reader.Value.ShouldBe("inner");
        }
    }

    [Test]
    public void Detach_releases_decoded_values_even_on_an_incomplete_scan()
    {
        var reader = new XmlDictionaryCoreXmlReader();
        WeakReference decoded = DetachDuringScan(reader);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        decoded.IsAlive.ShouldBeFalse();
        GC.KeepAlive(reader);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DetachDuringScan(XmlDictionaryCoreXmlReader reader)
    {
        using var source = Open("<part id='decoded-text-for-one-request-only'/>", "text");
        reader.Reset(source, new XmlSerializerOptions());
        reader.MoveToFirstAttribute().ShouldBeTrue();
        var value = new WeakReference(reader.Value);
        reader.Detach();
        return value;
    }
}
