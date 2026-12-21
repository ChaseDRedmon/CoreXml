using System.Text;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Utf8XmlStartTagTests
{
    [Fact]
    public void TryResolveNamespaces_ValidAndConvenienceHelpers_Work()
    {
        byte[] xml = """<p:Item xmlns:p="urn:item" p:attr="val&amp;1" plain="ok"/>"""u8.ToArray();
        var reader = new Utf8XmlReader(xml, isFinalBlock: true);
        using var resolver = new Utf8XmlNamespaceResolver();
        using var tag = new Utf8XmlStartTag();

        Assert.True(reader.Read());
        Assert.Equal(XmlTokenType.StartElement, reader.TokenType);
        tag.SetElement(in reader);
        resolver.PushScope();

        while (reader.Read() && reader.TokenType == XmlTokenType.Attribute)
        {
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declared))
                _ = resolver.DeclareAttributeValue(declared, ref reader);
            else
                tag.AddAttribute(in reader, skipNamespaceDeclarations: true);
        }

        Assert.True(tag.TryResolveNamespaces(resolver, out ReadOnlySpan<byte> unbound, checkDuplicateExpandedAttributes: true));
        Assert.True(unbound.IsEmpty);
        Assert.True(tag.ElementLocalNameEquals("Item"));
        Assert.True(tag.ElementNamespaceEquals("urn:item"));
        Assert.False(tag.ElementLocalNameEquals("Other"));
        Assert.True(tag.TryGetAttributeString("urn:item"u8, "attr"u8, out string? nsVal));
        Assert.Equal("val&1", nsVal);
        Assert.True(tag.TryGetAttributeString("plain"u8, out string? qVal));
        Assert.Equal("ok", qVal);
        Assert.False(tag.TryGetAttributeString("missing"u8, out string? missing));
        Assert.Null(missing);
    }

    [Fact]
    public void TryResolveNamespaces_UnboundElementAndAttributePrefixes_RollbackCleanly()
    {
        using var resolver = new Utf8XmlNamespaceResolver();
        using var tag = new Utf8XmlStartTag();

        // Unbound element prefix.
        byte[] elemXml = """<bad:Item a="1"/>"""u8.ToArray();
        var elemReader = new Utf8XmlReader(elemXml, isFinalBlock: true);
        Assert.True(elemReader.Read());
        tag.SetElement(in elemReader);
        resolver.PushScope();
        while (elemReader.Read() && elemReader.TokenType == XmlTokenType.Attribute)
            tag.AddAttribute(in elemReader, skipNamespaceDeclarations: true);

        Assert.False(tag.TryResolveNamespaces(resolver, out ReadOnlySpan<byte> unboundElem));
        Assert.Equal("bad", Encoding.UTF8.GetString(unboundElem));
        Assert.True(tag.ElementNamespaceUriUtf8.IsEmpty);

        // Bind prefix and re-resolve the same staged tag without re-staging.
        resolver.Declare("bad"u8, "urn:bound"u8);
        Assert.True(tag.TryResolveNamespaces(resolver, out ReadOnlySpan<byte> none));
        Assert.True(none.IsEmpty);
        Assert.True(tag.ElementNamespaceEquals("urn:bound"));
        resolver.PopScope();

        // Unbound attribute prefix.
        byte[] attrXml = """<Item xmlns="urn:elem" ghost:k="v"/>"""u8.ToArray();
        var attrReader = new Utf8XmlReader(attrXml, isFinalBlock: true);
        Assert.True(attrReader.Read());
        tag.SetElement(in attrReader);
        resolver.PushScope();
        while (attrReader.Read() && attrReader.TokenType == XmlTokenType.Attribute)
        {
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(attrReader.PrefixSpan, attrReader.LocalNameSpan, out ReadOnlySpan<byte> declared))
                _ = resolver.DeclareAttributeValue(declared, ref attrReader);
            else
                tag.AddAttribute(in attrReader, skipNamespaceDeclarations: true);
        }

        Assert.False(tag.TryResolveNamespaces(resolver, out ReadOnlySpan<byte> unboundAttr));
        Assert.Equal("ghost", Encoding.UTF8.GetString(unboundAttr));
        Assert.True(tag.ElementNamespaceUriUtf8.IsEmpty);
        Assert.True(tag.GetAttributeNamespaceUriUtf8(0).IsEmpty);
        resolver.PopScope();
    }

    [Fact]
    public void TryResolveNamespaces_DuplicateExpandedAttributes_ThrowsFormatException()
    {
        byte[] xml = """<Item xmlns:a="urn:dup" xmlns:b="urn:dup" a:k="1" b:k="2"/>"""u8.ToArray();
        var reader = new Utf8XmlReader(xml, isFinalBlock: true);
        using var resolver = new Utf8XmlNamespaceResolver();
        using var tag = new Utf8XmlStartTag();

        Assert.True(reader.Read());
        tag.SetElement(in reader);
        resolver.PushScope();
        while (reader.Read() && reader.TokenType == XmlTokenType.Attribute)
        {
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declared))
                _ = resolver.DeclareAttributeValue(declared, ref reader);
            else
                tag.AddAttribute(in reader, skipNamespaceDeclarations: true);
        }

        Assert.Throws<FormatException>(() => tag.TryResolveNamespaces(resolver, out _, checkDuplicateExpandedAttributes: true));
    }

    [Fact]
    public void ElementEquality_HandlesNonAsciiUtf8()
    {
        byte[] xml = Encoding.UTF8.GetBytes("""<café xmlns="urn:é"/>""");
        var reader = new Utf8XmlReader(xml, isFinalBlock: true);
        using var resolver = new Utf8XmlNamespaceResolver();
        using var tag = new Utf8XmlStartTag();

        Assert.True(reader.Read());
        tag.SetElement(in reader);
        resolver.PushScope();
        while (reader.Read() && reader.TokenType == XmlTokenType.Attribute)
        {
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declared))
                _ = resolver.DeclareAttributeValue(declared, ref reader);
            else
                tag.AddAttribute(in reader, skipNamespaceDeclarations: true);
        }

        Assert.True(tag.TryResolveNamespaces(resolver, out _));
        Assert.True(tag.ElementLocalNameEquals("café"));
        Assert.True(tag.ElementNamespaceEquals("urn:é"));
        Assert.False(tag.ElementLocalNameEquals("cafe"));
    }
}
