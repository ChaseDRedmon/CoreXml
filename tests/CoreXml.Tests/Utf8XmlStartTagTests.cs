using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8XmlStartTagTests
{
    [Test]
    public void TryResolveNamespaces_ValidAndConvenienceHelpers_Work()
    {
        byte[] xml = """<p:Item xmlns:p="urn:item" p:attr="val&amp;1" plain="ok"/>"""u8.ToArray();
        var reader = new Utf8XmlReader(xml, isFinalBlock: true);
        using var resolver = new Utf8XmlNamespaceResolver();
        using var tag = new Utf8XmlStartTag();

        reader.Read().ShouldBeTrue();
        reader.TokenType.ShouldBe(XmlTokenType.StartElement);
        tag.SetElement(in reader);
        resolver.PushScope();

        while (reader.Read() && reader.TokenType == XmlTokenType.Attribute)
        {
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declared))
                _ = resolver.DeclareAttributeValue(declared, ref reader);
            else
                tag.AddAttribute(in reader, skipNamespaceDeclarations: true);
        }

        tag.TryResolveNamespaces(resolver, out ReadOnlySpan<byte> unbound, checkDuplicateExpandedAttributes: true).ShouldBeTrue();
        unbound.IsEmpty.ShouldBeTrue();
        tag.ElementLocalNameEquals("Item").ShouldBeTrue();
        tag.ElementNamespaceEquals("urn:item").ShouldBeTrue();
        tag.ElementLocalNameEquals("Other").ShouldBeFalse();
        tag.TryGetAttributeString("urn:item"u8, "attr"u8, out string? nsVal).ShouldBeTrue();
        nsVal.ShouldBe("val&1");
        tag.TryGetAttributeString("plain"u8, out string? qVal).ShouldBeTrue();
        qVal.ShouldBe("ok");
        tag.TryGetAttributeString("missing"u8, out string? missing).ShouldBeFalse();
        missing.ShouldBeNull();
    }

    [Test]
    public void TryResolveNamespaces_UnboundElementAndAttributePrefixes_RollbackCleanly()
    {
        using var resolver = new Utf8XmlNamespaceResolver();
        using var tag = new Utf8XmlStartTag();

        // Unbound element prefix.
        byte[] elemXml = """<bad:Item a="1"/>"""u8.ToArray();
        var elemReader = new Utf8XmlReader(elemXml, isFinalBlock: true);
        elemReader.Read().ShouldBeTrue();
        tag.SetElement(in elemReader);
        resolver.PushScope();
        while (elemReader.Read() && elemReader.TokenType == XmlTokenType.Attribute)
            tag.AddAttribute(in elemReader, skipNamespaceDeclarations: true);

        tag.TryResolveNamespaces(resolver, out ReadOnlySpan<byte> unboundElem).ShouldBeFalse();
        Encoding.UTF8.GetString(unboundElem).ShouldBe("bad");
        tag.ElementNamespaceUriUtf8.IsEmpty.ShouldBeTrue();

        // Bind prefix and re-resolve the same staged tag without re-staging.
        resolver.Declare("bad"u8, "urn:bound"u8);
        tag.TryResolveNamespaces(resolver, out ReadOnlySpan<byte> none).ShouldBeTrue();
        none.IsEmpty.ShouldBeTrue();
        tag.ElementNamespaceEquals("urn:bound").ShouldBeTrue();
        resolver.PopScope();

        // Unbound attribute prefix.
        byte[] attrXml = """<Item xmlns="urn:elem" ghost:k="v"/>"""u8.ToArray();
        var attrReader = new Utf8XmlReader(attrXml, isFinalBlock: true);
        attrReader.Read().ShouldBeTrue();
        tag.SetElement(in attrReader);
        resolver.PushScope();
        while (attrReader.Read() && attrReader.TokenType == XmlTokenType.Attribute)
        {
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(attrReader.PrefixSpan, attrReader.LocalNameSpan, out ReadOnlySpan<byte> declared))
                _ = resolver.DeclareAttributeValue(declared, ref attrReader);
            else
                tag.AddAttribute(in attrReader, skipNamespaceDeclarations: true);
        }

        tag.TryResolveNamespaces(resolver, out ReadOnlySpan<byte> unboundAttr).ShouldBeFalse();
        Encoding.UTF8.GetString(unboundAttr).ShouldBe("ghost");
        tag.ElementNamespaceUriUtf8.IsEmpty.ShouldBeTrue();
        tag.GetAttributeNamespaceUriUtf8(0).IsEmpty.ShouldBeTrue();
        resolver.PopScope();
    }

    [Test]
    public void TryResolveNamespaces_DuplicateExpandedAttributes_ThrowsFormatException()
    {
        byte[] xml = """<Item xmlns:a="urn:dup" xmlns:b="urn:dup" a:k="1" b:k="2"/>"""u8.ToArray();
        var reader = new Utf8XmlReader(xml, isFinalBlock: true);
        using var resolver = new Utf8XmlNamespaceResolver();
        using var tag = new Utf8XmlStartTag();

        reader.Read().ShouldBeTrue();
        tag.SetElement(in reader);
        resolver.PushScope();
        while (reader.Read() && reader.TokenType == XmlTokenType.Attribute)
        {
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declared))
                _ = resolver.DeclareAttributeValue(declared, ref reader);
            else
                tag.AddAttribute(in reader, skipNamespaceDeclarations: true);
        }

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => tag.TryResolveNamespaces(resolver, out _, checkDuplicateExpandedAttributes: true));
    }

    [Test]
    public void ElementEquality_HandlesNonAsciiUtf8()
    {
        byte[] xml = Encoding.UTF8.GetBytes("""<café xmlns="urn:é"/>""");
        var reader = new Utf8XmlReader(xml, isFinalBlock: true);
        using var resolver = new Utf8XmlNamespaceResolver();
        using var tag = new Utf8XmlStartTag();

        reader.Read().ShouldBeTrue();
        tag.SetElement(in reader);
        resolver.PushScope();
        while (reader.Read() && reader.TokenType == XmlTokenType.Attribute)
        {
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declared))
                _ = resolver.DeclareAttributeValue(declared, ref reader);
            else
                tag.AddAttribute(in reader, skipNamespaceDeclarations: true);
        }

        tag.TryResolveNamespaces(resolver, out _).ShouldBeTrue();
        tag.ElementLocalNameEquals("café").ShouldBeTrue();
        tag.ElementNamespaceEquals("urn:é").ShouldBeTrue();
        tag.ElementLocalNameEquals("cafe").ShouldBeFalse();
    }
}
