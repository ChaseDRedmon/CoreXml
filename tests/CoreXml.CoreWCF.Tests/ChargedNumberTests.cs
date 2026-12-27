// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests;

public sealed class ChargedNumberTests
{
    private const string Surrounding = "<r><n>";
    private const string Following = "</n><sibling secret='unread'/></r>";

    private static XmlDictionaryReader Part(string content, string transport)
    {
        string xml = Surrounding + content + Following;
        XmlDictionaryReader input;
        if (transport is "binary")
        {
            using var stream = new MemoryStream();
            using (var text = XmlReader.Create(new StringReader(xml)))
            using (var binary = XmlDictionaryWriter.CreateBinaryWriter(stream, null, null, false))
                binary.WriteNode(text, false);
            input = XmlDictionaryReader.CreateBinaryReader(stream.ToArray(), XmlDictionaryReaderQuotas.Max);
        }
        else if (transport is "wrapped")
        {
            input = XmlDictionaryReader.CreateDictionaryReader(XmlReader.Create(new StringReader(xml)));
        }
        else if (transport is "dom")
        {
            var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using (var text = XmlReader.Create(new StringReader(xml))) document.Load(text);
            input = XmlDictionaryReader.CreateDictionaryReader(new XmlNodeReader(document));
        }
        else
        {
            input = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(xml), XmlDictionaryReaderQuotas.Max);
        }
        input.MoveToContent();
        input.ReadStartElement("r");
        input.IsStartElement("n").ShouldBeTrue();
        return input;
    }
    [TestCase("text")]
    [TestCase("binary")]
    [TestCase("wrapped")]
    [TestCase("dom")]
    public void Numeric_content_matches_xml_convert_and_leaves_the_sibling_untouched(string transport)
    {
        var reader = new XmlDictionaryCoreXmlReader();
        string[] values = ["1", " -0 ", "\t+000123\n", "-2147483648", "2147483648",
            "9223372036854775807", "-9223372036854775808", "9223372036854775808",
            "79228162514264337593543950335", "79228162514264337593543950336",
            "-0.0000", "1.00", ".2", "3.", "1,123", "1e4", "++3", "3 1", "四", "🚲",
            "", "  ", "&#x31;2", "1<![CDATA[2]]>3", "<![CDATA[+1]]>0",
            "1<!--ignored-->2", "<!--start-->-42", "1<!--end-->", "1&#x20;2",
            new string('0', 62) + "42", new string('0', 63) + "9", new string('0', 63) + "🧭",
            new string('0', 64) + "2", new string('0', 130) + "9.30", new string('0', 5000) + "12"];
        foreach (string value in values)
        {
            using var reference = Part(value, transport);
            string text = reference.ReadElementContentAsString();
            Check(XmlConvert.ToInt32, reader.ReadElementContentAsInt);
            Check(XmlConvert.ToInt64, reader.ReadElementContentAsLong);
            Check(XmlConvert.ToDecimal, reader.ReadElementContentAsDecimal);

            void Check<T>(Func<string, T> convert, Func<T> read)
            {
                using var source = Part(value, transport);
                reader.Reset(source, new XmlSerializerOptions { MaxCharactersInDocument = Math.Max(1, text.Length) });
                T expected = default, actual = default;
                Exception expectedError = TestRecord.Exception(() => { expected = convert(text); });
                Exception actualError = TestRecord.Exception(() => { actual = read(); });
                (actualError?.GetType()).ShouldBe(expectedError?.GetType());
                if (expectedError is null)
                {
                    actual.ShouldBe(expected);
                    if (actual is decimal result && expected is decimal baseline)
                        decimal.GetBits(result).ShouldBe(decimal.GetBits(baseline));
                }
                reader.EOF.ShouldBeTrue();
                reader.GetAttribute("secret").ShouldBeNull();
                source.IsStartElement("sibling").ShouldBeTrue();
                source.GetAttribute("secret").ShouldBe("unread");
                reader.Detach();
            }
        }
    }
    [TestCase("0001",3)]
    [TestCase("0<!--ignored-->001",3)]
    [TestCase("00<![CDATA[01]]>",3)]
    [TestCase(" -1 ",3)]
    [TestCase("&#49;2",1)]
    public void Entire_lexical_form_counts_even_when_the_number_would_fit(string text, int max)
    {
        using var raw = Part(text, "text");
        var reader = new XmlDictionaryCoreXmlReader();
        reader.Reset(raw, new XmlSerializerOptions { MaxCharactersInDocument = max });
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.ReadElementContentAsInt());
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.GetAttribute("secret").ShouldBeNull();
    }
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(65)]
    [TestCase(129)]
    public void Overflow_storage_still_enforces_the_binding_and_document_budgets(int size)
    {
        var reader = new XmlDictionaryCoreXmlReader();
        byte[] payload = Encoding.UTF8.GetBytes("<n>" + new string('0', size - 1) + "5</n>");
        foreach ((int binding, int document) in new[] { (size - 1, size), (size, size - 1), (size, size) })
        {
            using var input = XmlDictionaryReader.CreateTextReader(payload,
                new XmlDictionaryReaderQuotas { MaxStringContentLength = binding });
            input.MoveToContent();
            reader.Reset(input, new XmlSerializerOptions { MaxCharactersInDocument = document });
            if (binding == size && document == size)
            {
                reader.ReadElementContentAsDecimal().ShouldBe(5m);
                reader.EOF.ShouldBeTrue();
            }
            else
            {
                ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.ReadElementContentAsDecimal());
                reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            }
        }
    }
    [TestCase(318)]
    [TestCase(319)]
    public void Streamed_nodes_and_long_zero_padding_share_a_single_budget(int limit)
    {
        byte[] data = Encoding.UTF8.GetBytes("<n>" + new string('0', 317) + "23</n>");
        using var input = XmlDictionaryReader.CreateTextReader(new MemoryStream(data),
            new XmlDictionaryReaderQuotas { MaxBytesPerRead = 32, MaxStringContentLength = 319 });
        input.MoveToContent();
        var reader = new XmlDictionaryCoreXmlReader();
        reader.Reset(input, new XmlSerializerOptions { MaxCharactersInDocument = limit });
        if (limit == 319)
        {
            reader.ReadElementContentAsLong().ShouldBe(23L);
            reader.EOF.ShouldBeTrue();
        }
        else
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.ReadElementContentAsLong());
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
    }

    [Test]
    public void Consecutive_scopes_charge_attributes_and_numbers_once()
    {
        const string xml = "<r><a x='val'>0001</a><b>+2</b><c>-3.00</c></r>";
        var reader = new XmlDictionaryCoreXmlReader();
        foreach (int limit in new[] { 14, 13 })
        {
            using var input = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(xml), XmlDictionaryReaderQuotas.Max);
            input.MoveToContent();
            reader.Reset(input, new XmlSerializerOptions { MaxCharactersInDocument = limit });
            reader.Read().ShouldBeTrue();
            reader.ReadElementContentAsInt().ShouldBe(1);
            reader.ReadElementContentAsLong().ShouldBe(2L);
            if (limit == 14)
            {
                reader.ReadElementContentAsDecimal().ShouldBe(-3.00m);
                reader.Read().ShouldBeFalse();
            }
            else
            {
                ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.ReadElementContentAsDecimal());
            }
        }
    }

    [Test]
    public void Native_binary_numbers_retain_dictionary_lexical_conversion()
    {
        using var stream = new MemoryStream();
        using (var writer = XmlDictionaryWriter.CreateBinaryWriter(stream, null, null, false))
        {
            writer.WriteStartElement("r");
            writer.WriteStartElement("a");
            writer.WriteValue(-42);
            writer.WriteEndElement();
            writer.WriteStartElement("b");
            writer.WriteValue(long.MaxValue);
            writer.WriteEndElement();
            writer.WriteStartElement("c");
            writer.WriteValue(3.450m);
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
        using var input = XmlDictionaryReader.CreateBinaryReader(stream.ToArray(), XmlDictionaryReaderQuotas.Max);
        input.MoveToContent();
        var reader = new XmlDictionaryCoreXmlReader();
        reader.Reset(input, new XmlSerializerOptions());
        reader.Read().ShouldBeTrue();
        reader.ReadElementContentAsInt().ShouldBe(-42);
        reader.ReadElementContentAsLong().ShouldBe(long.MaxValue);
        reader.ReadElementContentAsDecimal().ShouldBe(3.450m);
        reader.Read().ShouldBeFalse();
    }
    [TestCase("1<child/>2")]
    [TestCase("<child/>42")]
    public void Nested_elements_cannot_be_hidden_in_a_number(string value)
    {
        using var input = Part(value, "text");
        var reader = new XmlDictionaryCoreXmlReader();
        reader.Reset(input, new XmlSerializerOptions());
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.ReadElementContentAsLong());
    }
}
