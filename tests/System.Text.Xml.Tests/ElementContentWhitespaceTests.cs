using System.Text;
using System.Text.Xml;
using Xunit;
using static SystemTextXml.Tests.P3InternalDtdValidationTests;

namespace SystemTextXml.Tests;

public sealed class ElementContentWhitespaceTests
{
    // XML 1.0 §2.10: inherited application intent is separate from the DTD's
    // element-content whitespace classification. All names and documents are ordinary.
    private const string Document = "<!DOCTYPE r [<!ELEMENT r (p,d,m,a)><!ELEMENT p (e)>" +
        "<!ELEMENT d (e)><!ELEMENT e EMPTY><!ELEMENT m (#PCDATA)><!ELEMENT a ANY>" +
        "<!ATTLIST r xml:space (default|preserve) 'preserve'>" +
        "<!ATTLIST d xml:space (default|preserve) #IMPLIED>]>\r\n" +
        "<r>\r\n<p> \t<e/>\r</p>\t<d xml:space='default'> \n<e/>  </d>\r\n<m> \t</m>\n<a> \r</a>\t</r>\r\n";

    private static readonly XmlDtdWhitespace[] ExpectedElementContent =
    [
        new("r", "\n", CoreXmlSpace.Preserve, "", 2, 4),
        new("p", " \t", CoreXmlSpace.Preserve, "", 3, 4),
        new("p", "\n", CoreXmlSpace.Preserve, "", 3, 10),
        new("r", "\t", CoreXmlSpace.Preserve, "", 4, 5),
        new("d", " \n", CoreXmlSpace.Default, "", 4, 29),
        new("d", "  ", CoreXmlSpace.Default, "", 5, 5),
        new("r", "\n", CoreXmlSpace.Preserve, "", 5, 11),
        new("r", "\n", CoreXmlSpace.Preserve, "", 6, 10),
        new("r", "\t", CoreXmlSpace.Preserve, "", 8, 5)
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Readers_deliver_all_whitespace_and_inherit_or_restore_xml_space(bool asynchronous)
    {
        (CoreXmlNodeType Kind, string Value, CoreXmlSpace Space)[] expected =
        [
            (CoreXmlNodeType.Whitespace, "\n", CoreXmlSpace.None),
            (CoreXmlNodeType.SignificantWhitespace, "\n", CoreXmlSpace.Preserve),
            (CoreXmlNodeType.SignificantWhitespace, " \t", CoreXmlSpace.Preserve),
            (CoreXmlNodeType.SignificantWhitespace, "\n", CoreXmlSpace.Preserve),
            (CoreXmlNodeType.SignificantWhitespace, "\t", CoreXmlSpace.Preserve),
            (CoreXmlNodeType.Whitespace, " \n", CoreXmlSpace.Default),
            (CoreXmlNodeType.Whitespace, "  ", CoreXmlSpace.Default),
            (CoreXmlNodeType.SignificantWhitespace, "\n", CoreXmlSpace.Preserve),
            (CoreXmlNodeType.SignificantWhitespace, " \t", CoreXmlSpace.Preserve),
            (CoreXmlNodeType.SignificantWhitespace, "\n", CoreXmlSpace.Preserve),
            (CoreXmlNodeType.SignificantWhitespace, " \n", CoreXmlSpace.Preserve),
            (CoreXmlNodeType.SignificantWhitespace, "\t", CoreXmlSpace.Preserve),
            (CoreXmlNodeType.Whitespace, "\n", CoreXmlSpace.None)
        ];
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        foreach (bool events in new[] { false, true })
        foreach (int cap in new[] { int.MaxValue, 1 })
        {
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(Document), cap);
            using var text = new BorrowedText(Document, cap);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            using var reader = bytes ? (events ? options.CreateEventReader(stream) : options.CreateReader(stream))
                : (events ? options.CreateEventReader(text) : options.CreateReader(text));
            Task<bool> Read() => asynchronous ? reader.ReadAsync() : Task.FromResult(reader.Read());
            Assert.Equal(CoreXmlSpace.None, reader.XmlSpace);
            var actual = new List<(CoreXmlNodeType, string, CoreXmlSpace)>();
            var scopes = new List<(string, CoreXmlSpace)>();
            while (await Read())
            {
                if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                    actual.Add((reader.NodeType, reader.Value, reader.XmlSpace));
                if (reader.NodeType == CoreXmlNodeType.Element)
                {
                    scopes.Add((reader.Name, reader.XmlSpace));
                    if (string.Equals(reader.Name, "r", StringComparison.Ordinal))
                    {
                        Assert.True(reader.MoveToAttribute("xml:space"));
                        Assert.True(reader.IsDefault); Assert.Equal(CoreXmlSpace.Preserve, reader.XmlSpace);
                        Assert.True(reader.MoveToElement());
                    }
                }
            }
            Assert.Equal(expected, actual);
            Assert.Equal(new[] { ("r", CoreXmlSpace.Preserve), ("p", CoreXmlSpace.Preserve), ("e", CoreXmlSpace.Preserve),
                ("d", CoreXmlSpace.Default), ("e", CoreXmlSpace.Default), ("m", CoreXmlSpace.Preserve),
                ("a", CoreXmlSpace.Preserve) }, scopes);
            Assert.True(reader.EOF); Assert.Equal(CoreXmlSpace.None, reader.XmlSpace);
            reader.Close(); Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);
        }
    }

    [Fact]
    public void Validator_identifies_literal_element_content_whitespace_independently_of_xml_space()
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        foreach (int cap in new[] { int.MaxValue, 1 })
        {
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(Document), cap);
            using var text = new BorrowedText(Document, cap);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            var result = bytes ? options.ValidateInternalDtd(stream) : options.ValidateInternalDtd(text);
            AssertVerdict(result, null);
            Assert.True(result.IsElementContentWhitespaceComplete);
            Assert.Equal(ExpectedElementContent, result.ElementContentWhitespace);
            Assert.Throws<NotSupportedException>(() => ((IList<XmlDtdWhitespace>)result.ElementContentWhitespace).Clear());
            Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);
        }
    }

    [Theory]
    [InlineData(4094, true)]
    [InlineData(4095, false)]
    public void Notification_limit_does_not_change_validity(int length, bool observationComplete)
    {
        const string prefix = "<!DOCTYPE r [<!ELEMENT r (e)><!ELEMENT e EMPTY>]><r>";
        string whitespace = new(' ', length);
        using var text = new StringReader(prefix + whitespace + "<e/></r>");
        var result = new XmlSerializerOptions { AllowDtd = true }.ValidateInternalDtd(text);
        AssertVerdict(result, null);
        Assert.True(result.IsEntityUseComplete);
        Assert.Equal(observationComplete, result.IsElementContentWhitespaceComplete);
        if (observationComplete)
            Assert.Equal(new XmlDtdWhitespace("r", whitespace, CoreXmlSpace.None, "", 1, prefix.Length + 1),
                Assert.Single(result.ElementContentWhitespace));
        else Assert.Empty(result.ElementContentWhitespace);
    }

    [Fact]
    public void No_DTD_has_no_element_content_classification()
    {
        using var text = new StringReader("<r xml:space='preserve'> \n<e/> </r>");
        var result = new XmlSerializerOptions { AllowDtd = true }.ValidateInternalDtd(text);
        Assert.Equal(XmlDtdValidity.Incomplete, result.Validity);
        Assert.True(result.ReachedEndOfFile); Assert.False(result.IsElementContentWhitespaceComplete);
        Assert.Empty(result.ElementContentWhitespace);
    }
}
