using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlDeclarationCaptureTests
{
    [TestCase("utf-8")]
    [TestCase("windows-1252")]
    [TestCase("iso-8859-1")]
    public async Task QuotedFieldsCanCrossCaptureBlocks(string encoding)
    {
        const string start = "version='1.0'\r\nencoding\t=";
        foreach (int position in new[] { 62, 63, 64, 65, 126, 127, 128, 129, 4095, 8191, 16383 })
        {
            string gap = new(' ', position - start.Length - 1);
            string fields = $"{start}{gap}\"{encoding}\" standalone = 'yes'";
            string declaration = $"<?xml {fields} \t\r\n?>";
            using var source = new MemoryStream(Encoding.ASCII.GetBytes(declaration + "<r/>"));
            using var reader = new Utf16ConformanceXmlReader(source, strictUtf8Utf16: true, allowLatin1AndWindows1252: true,
                bufferSize: 7, byteBufferSize: 17);
            (await reader.ReadAsync()).ShouldBeTrue();
            source.Position.ShouldBe(declaration.Length);
            reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            reader.Value.ShouldBe(fields.Replace("\r\n", "\n", StringComparison.Ordinal));
            reader.GetAttribute("version").ShouldBe("1.0");
            reader.GetAttribute("standalone").ShouldBe("yes");
            reader.MoveToAttribute("encoding").ShouldBeTrue();
            reader.LineNumber.ShouldBe(2);
            reader.LinePosition.ShouldBe(1);
            reader.QuoteChar.ShouldBe('"');
            reader.Value.ShouldBe(encoding);
            reader.MoveToElement().ShouldBeTrue();
            (await reader.ReadAsync()).ShouldBeTrue();
            reader.Name.ShouldBe("r");
            (await reader.ReadAsync()).ShouldBeFalse();
        }
    }
    [TestCase("version='1.0'")]
    [TestCase("version=\"1.0\" encoding='UTF-8'")]
    [TestCase("version='1.0' standalone='no'")]
    public void DeclarationAndDtdKeepTheirOwnText(string fields)
    {
        const string subset = "<!ELEMENT r EMPTY>";
        using var text = new StringReader($"<?xml {fields} \t?><!DOCTYPE r [{subset}]><r/>");
        using var reader = new Utf16ConformanceXmlReader(text, allowDtd: true, bufferSize: 1);
        reader.Read().ShouldBeTrue();
        reader.Value.ShouldBe(fields);
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
        reader.Value.ShouldBe(subset);
        reader.Read().ShouldBeTrue();
        reader.Name.ShouldBe("r");
        reader.Read().ShouldBeFalse();
    }
    [TestCase("version=''")]
    [TestCase("version='1.0' encoding=''")]
    [TestCase("version='1.0' standalone='yes '")]
    [TestCase("version='1.0' encoding='utf&amp;8'")]
    [TestCase("version='1.0' encoding='utf\u0085-8'")]
    public void InvalidFieldsNeverExposeAPartialDeclaration(string fields)
    {
        using var text = new StringReader($"<?xml {fields}?><r/>");
        using var reader = new Utf16ConformanceXmlReader(text, bufferSize: 1);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
        error.Code.ShouldBe(ParserErrorCode.MalformedDocument);
        reader.Standalone.ShouldBeNull();
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.Read().ShouldBeFalse();
    }
}
