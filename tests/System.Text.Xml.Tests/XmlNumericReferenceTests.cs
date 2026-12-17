using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlNumericReferenceTests
{
    [Fact]
    public void ReadsOnlyCompleteLegalScalarsAndCountsTheSourceSpelling()
    {
        foreach (var (spelling, scalar) in new[]
        {
            ("&#9;", 9), ("&#xA;", 10), ("&#13;", 13), ("&#0000032;", 32),
            ("&#xD7ff;", 0xD7FF), ("&#xE000;", 0xE000), ("&#65533;", 0xFFFD),
            ("&#x010000;", 0x10000), ("&#128512;", 0x1F600), ("&#x10fFfF;", 0x10FFFF),
            ("&#1114111;", 0x10FFFF)
        })
        {
            for (int n = 1; n <= spelling.Length; n++)
            {
                using var input = new ParserInput(new StringReader(spelling + "<"), bufferSize: n);
                Assert.Equal('&', input.Peek());
                var start = input.Location;
                bool complete = n == spelling.Length;
                Assert.Equal(complete, input.TryReadBufferedNumericReference(out int decoded));
                Assert.Equal(complete ? scalar : 0, decoded);
                Assert.Equal(start with { Column = start.Column + (complete ? n : 0) }, input.Location);
                Assert.Equal(n, input.Budget.DocumentCharacters);
                Assert.Equal(complete ? '<' : '&', input.Peek());
            }
        }
    }

    [Fact]
    public void LeavesOtherSpellingsAndNonPhysicalInputUntouched()
    {
        foreach (string spelling in new[]
        {
            "&amp;", "a#65;", "&#;", "&#x;", "&#X41;", "&#0;", "&#x1F;", "&#١;", "&#６５;",
            "&#-12;", "&# 65;", "&#13\0;", "&#xD800;", "&#xDfff;", "&#65534;", "&#xFFFF;",
            "&#1114112;", "&#x110000;", "&#x0000041;", "&#00000065;", "&#xD", "&#13 "
        })
        {
            using var input = new ParserInput(new StringReader(spelling));
            Unchanged(input);
        }

        using var capture = new ParserInput(new StringReader("&#65;"));
        capture.BeginCapture();
        Unchanged(capture);
        var builder = new StringBuilder();
        new InternalSubsetReader(capture).ReadValueReference(builder, EntityReferenceContext.Content);
        Assert.Equal("A", builder.ToString());
        Assert.Equal("&#65;", capture.EndCapture());

        using var nested = new ParserInput(new StringReader("body"));
        nested.PushEntity(new EntityDefinition("nested", false, "&#65;"));
        Unchanged(nested);

        static void Unchanged(ParserInput input)
        {
            int next = input.Peek();
            var location = input.Location;
            int available = input.BufferedCharacters;
            Assert.False(input.TryReadBufferedNumericReference(out int scalar));
            Assert.Equal(0, scalar);
            Assert.Equal(location, input.Location);
            Assert.Equal(available, input.BufferedCharacters);
            Assert.Equal(next, input.Peek());
        }
    }

    [Fact]
    public async Task ContentAndAttributesKeepReferencesSeparateFromLiteralNormalization()
    {
        const string refs = "&#xD;&#10;&#x9;&#x26;&#60;&#x22;]]&#62;&#00000065;&#x1F600;";
        const string expected = "\r\n\t&<\"]]>A😀";
        string xml = $"<r a=\"{refs}\r\n!\">{new string('q', 1023)}{refs}\r\n<t/></r>";
        foreach (bool fourth in new[] { false, true })
        foreach (int size in new[] { 1, 3, 5, 9, 57, 1024, 4096 })
        {
            using var reader = new StandardXmlReader(new StringReader(xml), bufferSize: size,
                documentLimit: xml.Length, fourthEdition: fourth);
            Assert.True(await reader.ReadAsync());
            Assert.Equal(expected + " !", reader.GetAttribute("a"));
            Assert.True(reader.Read());
            Assert.Equal(new string('q', 1023) + expected + "\n", reader.Value);
            Assert.True(await reader.ReadAsync());
            Assert.Equal(("t", 3), (reader.Name, reader.LineNumber));
            Assert.True(reader.Read());
            Assert.False(await reader.ReadAsync());
            Assert.Equal(xml.Length, reader.Input.Budget.DocumentCharacters);
        }
    }

    [Fact]
    public async Task InvalidReferencesKeepTheLexerErrorAndLocation()
    {
        foreach (string tail in new[] { "&#;", "&#X9;", "&#65", "&#xD800;", "&#0;", "&#x110000;", "&#4294967296;", "&#４１;" })
        foreach (string prefix in new[] { "<r>", "<r a='" })
        {
            string xml = prefix + "&#xD;&#x1F600;&amp;\r\n" + tail + "'/></r>";
            using var reference = new StandardXmlReader(new StringReader(xml), bufferSize: 1);
            var expected = Assert.Throws<ParserFailure>(() => { while (reference.Read()) { } });
            foreach (int size in new[] { 5, 17, 4096 })
            {
                using var reader = new StandardXmlReader(new StringReader(xml), bufferSize: size);
                var failure = await Assert.ThrowsAsync<ParserFailure>(async () => { while (await reader.ReadAsync()) { } });
                Assert.Equal((expected.Code, expected.Location, expected.Message), (failure.Code, failure.Location, failure.Message));
                Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            }
        }
    }

    [Fact]
    public async Task Xml11RestrictedControlsStayWithTheXml11Lexer()
    {
        using var input = new ParserInput(new StringReader("&#1;&#x10000;"), xml11: true);
        var lexer = new InternalSubsetReader(input);
        var value = new StringBuilder();
        Assert.Equal('&', input.Peek());
        Assert.False(input.TryReadBufferedNumericReference(out _));
        await lexer.ReadValueReferenceAsync(value, EntityReferenceContext.Content);
        lexer.ReadValueReference(value, EntityReferenceContext.Content);
        Assert.Equal("\u0001\U00010000", value.ToString());
        Assert.Equal(-1, input.Peek());
    }
}
