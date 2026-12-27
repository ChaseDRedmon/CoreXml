using System.Text;
using CoreXml;
using static CoreXml.Tests.DtdVerdictAssertions;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(false)]
    [TestCase(true)]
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
            reader.XmlSpace.ShouldBe(CoreXmlSpace.None);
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
                        reader.MoveToAttribute("xml:space").ShouldBeTrue();
                        reader.IsDefault.ShouldBeTrue(); reader.XmlSpace.ShouldBe(CoreXmlSpace.Preserve);
                        reader.MoveToElement().ShouldBeTrue();
                    }
                }
            }
            actual.ShouldBe(expected);
            scopes.ShouldBe(new[] { ("r", CoreXmlSpace.Preserve), ("p", CoreXmlSpace.Preserve), ("e", CoreXmlSpace.Preserve),
                ("d", CoreXmlSpace.Default), ("e", CoreXmlSpace.Default), ("m", CoreXmlSpace.Preserve),
                ("a", CoreXmlSpace.Preserve) });
            reader.EOF.ShouldBeTrue(); reader.XmlSpace.ShouldBe(CoreXmlSpace.None);
            reader.Close(); stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);
        }
    }

    [Test]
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
            result.IsElementContentWhitespaceComplete.ShouldBeTrue();
            result.ElementContentWhitespace.ShouldBe(ExpectedElementContent);
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IList<XmlDtdWhitespace>)result.ElementContentWhitespace).Clear());
            stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);
        }
    }
    [TestCase(4094,true)]
    [TestCase(4095,false)]
    public void Notification_limit_does_not_change_validity(int length, bool observationComplete)
    {
        const string prefix = "<!DOCTYPE r [<!ELEMENT r (e)><!ELEMENT e EMPTY>]><r>";
        string whitespace = new(' ', length);
        using var text = new StringReader(prefix + whitespace + "<e/></r>");
        var result = new XmlSerializerOptions { AllowDtd = true }.ValidateInternalDtd(text);
        AssertVerdict(result, null);
        result.IsEntityUseComplete.ShouldBeTrue();
        result.IsElementContentWhitespaceComplete.ShouldBe(observationComplete);
        if (observationComplete)
            result.ElementContentWhitespace.ShouldHaveSingleItem().ShouldBe(new XmlDtdWhitespace("r", whitespace, CoreXmlSpace.None, "", 1, prefix.Length + 1));
        else result.ElementContentWhitespace.ShouldBeEmpty();
    }

    [Test]
    public void No_DTD_has_no_element_content_classification()
    {
        using var text = new StringReader("<r xml:space='preserve'> \n<e/> </r>");
        var result = new XmlSerializerOptions { AllowDtd = true }.ValidateInternalDtd(text);
        result.Validity.ShouldBe(XmlDtdValidity.Incomplete);
        result.ReachedEndOfFile.ShouldBeTrue(); result.IsElementContentWhitespaceComplete.ShouldBeFalse();
        result.ElementContentWhitespace.ShouldBeEmpty();
    }
}
