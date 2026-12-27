using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlNumericReferenceTests
{
    [Test]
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
                using var input = new Utf16ParserInput(new StringReader(spelling + "<"), bufferSize: n);
                input.Peek().ShouldBe('&');
                var start = input.Location;
                bool complete = n == spelling.Length;
                input.TryReadBufferedNumericReference(out int decoded).ShouldBe(complete);
                decoded.ShouldBe(complete ? scalar : 0);
                input.Location.ShouldBe(start with { Column = start.Column + (complete ? n : 0) });
                input.Budget.DocumentCharacters.ShouldBe(n);
                input.Peek().ShouldBe(complete ? '<' : '&');
            }
        }
    }

    [Test]
    public void LeavesOtherSpellingsAndNonPhysicalInputUntouched()
    {
        foreach (string spelling in new[]
        {
            "&amp;", "a#65;", "&#;", "&#x;", "&#X41;", "&#0;", "&#x1F;", "&#١;", "&#６５;",
            "&#-12;", "&# 65;", "&#13\0;", "&#xD800;", "&#xDfff;", "&#65534;", "&#xFFFF;",
            "&#1114112;", "&#x110000;", "&#x0000041;", "&#00000065;", "&#xD", "&#13 "
        })
        {
            using var input = new Utf16ParserInput(new StringReader(spelling));
            Unchanged(input);
        }

        using var capture = new Utf16ParserInput(new StringReader("&#65;"));
        capture.BeginCapture();
        Unchanged(capture);
        var builder = new StringBuilder();
        new InternalSubsetReader(capture).ReadValueReference(builder, EntityReferenceContext.Content);
        builder.ToString().ShouldBe("A");
        capture.EndCapture().ShouldBe("&#65;");

        using var nested = new Utf16ParserInput(new StringReader("body"));
        nested.PushEntity(new EntityDefinition("nested", false, "&#65;"));
        Unchanged(nested);

        static void Unchanged(Utf16ParserInput input)
        {
            int next = input.Peek();
            var location = input.Location;
            int available = input.BufferedCharacters;
            input.TryReadBufferedNumericReference(out int scalar).ShouldBeFalse();
            scalar.ShouldBe(0);
            input.Location.ShouldBe(location);
            input.BufferedCharacters.ShouldBe(available);
            input.Peek().ShouldBe(next);
        }
    }

    [Test]
    public async Task ContentAndAttributesKeepReferencesSeparateFromLiteralNormalization()
    {
        const string refs = "&#xD;&#10;&#x9;&#x26;&#60;&#x22;]]&#62;&#00000065;&#x1F600;";
        const string expected = "\r\n\t&<\"]]>A😀";
        string xml = $"<r a=\"{refs}\r\n!\">{new string('q', 1023)}{refs}\r\n<t/></r>";
        foreach (bool fourth in new[] { false, true })
        foreach (int size in new[] { 1, 3, 5, 9, 57, 1024, 4096 })
        {
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: size,
                documentLimit: xml.Length, fourthEdition: fourth);
            (await reader.ReadAsync()).ShouldBeTrue();
            reader.GetAttribute("a").ShouldBe(expected + " !");
            reader.Read().ShouldBeTrue();
            reader.Value.ShouldBe(new string('q', 1023) + expected + "\n");
            (await reader.ReadAsync()).ShouldBeTrue();
            ((reader.Name, reader.LineNumber)).ShouldBe(("t", 3));
            reader.Read().ShouldBeTrue();
            (await reader.ReadAsync()).ShouldBeFalse();
            reader.Input.Budget.DocumentCharacters.ShouldBe(xml.Length);
        }
    }

    [Test]
    public async Task InvalidReferencesKeepTheLexerErrorAndLocation()
    {
        foreach (string tail in new[] { "&#;", "&#X9;", "&#65", "&#xD800;", "&#0;", "&#x110000;", "&#4294967296;", "&#４１;" })
        foreach (string prefix in new[] { "<r>", "<r a='" })
        {
            string xml = prefix + "&#xD;&#x1F600;&amp;\r\n" + tail + "'/></r>";
            using var reference = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: 1);
            var expected = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reference.Read()) { } });
            foreach (int size in new[] { 5, 17, 4096 })
            {
                using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), bufferSize: size);
                var failure = await ShouldlyTestExtensions.ShouldThrowExactAsync<ParserFailure>(async () => { while (await reader.ReadAsync()) { } });
                ((failure.Code, failure.Location, failure.Message)).ShouldBe((expected.Code, expected.Location, expected.Message));
                reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            }
        }
    }

    [Test]
    public async Task Xml11RestrictedControlsStayWithTheXml11Lexer()
    {
        using var input = new Utf16ParserInput(new StringReader("&#1;&#x10000;"), xml11: true);
        var lexer = new InternalSubsetReader(input);
        var value = new StringBuilder();
        input.Peek().ShouldBe('&');
        input.TryReadBufferedNumericReference(out _).ShouldBeFalse();
        await lexer.ReadValueReferenceAsync(value, EntityReferenceContext.Content);
        lexer.ReadValueReference(value, EntityReferenceContext.Content);
        value.ToString().ShouldBe("\u0001\U00010000");
        input.Peek().ShouldBe(-1);
    }
}
