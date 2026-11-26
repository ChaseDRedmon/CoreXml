using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class NormalizedBindingRuleTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";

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
