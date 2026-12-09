using System.Text.Xml;
using System.Xml;
using Xunit;
using XmlTools.Shared.HistoricalNativeReader;

namespace SystemTextXml.Tests;

public sealed class NormalizedBindingRuleTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";

    [Theory]
    [InlineData("xmlns")]
    [InlineData("xmlns:p")]
    public void Checks_reported_declaration_value_before_exposing_element(string attribute)
    {
        // A test reader supplies the already-normalized attribute event. This is a
        // wrapper contract check, not a claim about native acceptance of invalid XML.
        using var source = new DeclarationEvents(attribute);
        using var reader = new FrameworkNativeReaderGuard(source, 16);
        Assert.True(reader.Read());
        Assert.Equal(XmlNodeType.DocumentType, reader.NodeType);
        Assert.Contains("Invalid namespace declaration", Assert.Throws<XmlException>(() => reader.Read()).Message);
        Assert.Equal(ReadState.Error, reader.ReadState);
        Assert.False(reader.Read());
    }

    private sealed class DeclarationEvents(string attribute) : XmlTextReader(new StringReader(
        $"<!DOCTYPE r><r {attribute}='urn:test'/>"))
    {
        public override string Value => NodeType == XmlNodeType.Attribute && string.Equals(Name, attribute, StringComparison.Ordinal) ? Xmlns : base.Value;
    }

    // Values here are already normalized by the reader. Do not resolve, trim or fold them.
    [Theory]
    [InlineData("", "", false)]
    [InlineData("p", "", true)]
    [InlineData("xml", Xml, false)]
    [InlineData("xml", "relative", true)]
    [InlineData("", Xml, true)]
    [InlineData("p", Xml, true)]
    [InlineData("p", Xmlns, true)]
    [InlineData("", Xmlns, true)]
    [InlineData("xmlns", "ordinary", true)]
    [InlineData("XMLprefix", "relative", false)]
    [InlineData("p", " " + Xml + " ", false)]
    public void Applies_namespace_constraint_to_supplied_value(string prefix, string uri, bool invalid) =>
        Assert.Equal(invalid, Utf8XmlNamespaceScope.InvalidBinding(prefix, uri));
}
