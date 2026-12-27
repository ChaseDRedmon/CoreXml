using CoreXml;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class NormalizedBindingRuleTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    [TestCase("xmlns")]
    [TestCase("xmlns:p")]
    public void Checks_reported_declaration_value_before_exposing_element(string attribute)
    {
        // A test reader supplies the already-normalized attribute event. This is a
        // wrapper contract check, not a claim about native acceptance of invalid XML.
        using var source = new DeclarationEvents(attribute);
        using var reader = new FrameworkNativeReaderGuard(source, 16);
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(XmlNodeType.DocumentType);
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.Read()).Message.ShouldContain("Invalid namespace declaration",Shouldly.Case.Sensitive);
        reader.ReadState.ShouldBe(ReadState.Error);
        reader.Read().ShouldBeFalse();
    }

    private sealed class DeclarationEvents(string attribute) : XmlTextReader(new StringReader(
        $"<!DOCTYPE r><r {attribute}='urn:test'/>"))
    {
        public override string Value => NodeType == XmlNodeType.Attribute && string.Equals(Name, attribute, StringComparison.Ordinal) ? Xmlns : base.Value;
    }
    [TestCase("","",false)]
    [TestCase("p","",true)]
    [TestCase("xml",Xml,false)]
    [TestCase("xml","relative",true)]
    [TestCase("",Xml,true)]
    [TestCase("p",Xml,true)]
    [TestCase("p",Xmlns,true)]
    [TestCase("",Xmlns,true)]
    [TestCase("xmlns","ordinary",true)]
    [TestCase("XMLprefix","relative",false)]
    [TestCase("p"," " + Xml + " ",false)]
    public void Applies_namespace_constraint_to_supplied_value(string prefix, string uri, bool invalid) =>
        Utf8XmlNamespaceScope.InvalidBinding(prefix, uri).ShouldBe(invalid);
}
