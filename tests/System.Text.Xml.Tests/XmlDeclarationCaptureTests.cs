using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlDeclarationCaptureTests
{
    [Theory]
    [InlineData("utf-8")]
    [InlineData("windows-1252")]
    [InlineData("iso-8859-1")]
    public async Task QuotedFieldsCanCrossCaptureBlocks(string encoding)
    {
        const string start = "version='1.0'\r\nencoding\t=";
        foreach (int position in new[] { 62, 63, 64, 65, 126, 127, 128, 129, 4095, 8191, 16383 })
        {
            string gap = new(' ', position - start.Length - 1);
            string fields = $"{start}{gap}\"{encoding}\" standalone = 'yes'";
            string declaration = $"<?xml {fields} \t\r\n?>";
            using var source = new MemoryStream(Encoding.ASCII.GetBytes(declaration + "<r/>"));
            using var reader = new StandardXmlReader(source, strictUtf8Utf16: true, allowLatin1AndWindows1252: true,
                bufferSize: 7, byteBufferSize: 17);
            Assert.True(await reader.ReadAsync());
            Assert.Equal(declaration.Length, source.Position);
            Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.Equal(fields.Replace("\r\n", "\n", StringComparison.Ordinal), reader.Value);
            Assert.Equal("1.0", reader.GetAttribute("version"));
            Assert.Equal("yes", reader.GetAttribute("standalone"));
            Assert.True(reader.MoveToAttribute("encoding"));
            Assert.Equal(2, reader.LineNumber);
            Assert.Equal(1, reader.LinePosition);
            Assert.Equal('"', reader.QuoteChar);
            Assert.Equal(encoding, reader.Value);
            Assert.True(reader.MoveToElement());
            Assert.True(await reader.ReadAsync());
            Assert.Equal("r", reader.Name);
            Assert.False(await reader.ReadAsync());
        }
    }

    [Theory]
    [InlineData("version='1.0'")]
    [InlineData("version=\"1.0\" encoding='UTF-8'")]
    [InlineData("version='1.0' standalone='no'")]
    public void DeclarationAndDtdKeepTheirOwnText(string fields)
    {
        const string subset = "<!ELEMENT r EMPTY>";
        using var text = new StringReader($"<?xml {fields} \t?><!DOCTYPE r [{subset}]><r/>");
        using var reader = new StandardXmlReader(text, allowDtd: true, bufferSize: 1);
        Assert.True(reader.Read());
        Assert.Equal(fields, reader.Value);
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
        Assert.Equal(subset, reader.Value);
        Assert.True(reader.Read());
        Assert.Equal("r", reader.Name);
        Assert.False(reader.Read());
    }

    [Theory]
    [InlineData("version=''")]
    [InlineData("version='1.0' encoding=''")]
    [InlineData("version='1.0' standalone='yes '")]
    [InlineData("version='1.0' encoding='utf&amp;8'")]
    [InlineData("version='1.0' encoding='utf\u0085-8'")]
    public void InvalidFieldsNeverExposeAPartialDeclaration(string fields)
    {
        using var text = new StringReader($"<?xml {fields}?><r/>");
        using var reader = new StandardXmlReader(text, bufferSize: 1);
        var error = Assert.Throws<ParserFailure>(() => reader.Read());
        Assert.Equal(ParserErrorCode.MalformedDocument, error.Code);
        Assert.Null(reader.Standalone);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.False(reader.Read());
    }
}
