using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlReaderSetupTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ClearingNestedScopesKeepsOnlyImplicitBindings(bool fault, bool xml11)
    {
        using var reader = new StandardXmlReader(new StringReader(
            (xml11 ? "<?xml version='1.1'?>" : "") +
            "<r xmlns='urn:outer' xmlns:p='urn:one'><n xmlns:p='urn:two'></wrong>"), xml11: xml11);
        var table = reader.NameTable;
        var xml = table.Get("xml");
        Assert.NotNull(xml);
        if (xml11) Assert.True(reader.Read());
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        Assert.Equal("urn:two", reader.LookupNamespace("p"));
        var prior = reader.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        if (fault)
        {
            Assert.Throws<ParserFailure>(() => reader.Read());
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
            CheckBindings();
        }
        reader.Close();
        CheckBindings();
        reader.Close();
        CheckBindings();

        void CheckBindings()
        {
            Assert.Same(table, reader.NameTable);
            Assert.Same(xml, reader.LookupPrefix("http://www.w3.org/XML/1998/namespace"));
            Assert.Equal("", reader.LookupNamespace(""));
            Assert.Null(reader.LookupNamespace("p"));
            Assert.Null(reader.LookupPrefix("urn:outer"));
            Assert.Empty(reader.GetNamespacesInScope(CoreXmlNamespaceScope.Local));
            Assert.Empty(reader.GetNamespacesInScope(CoreXmlNamespaceScope.ExcludeXml));
            Assert.Equal("urn:two", prior["p"]);
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 4096)]
    [InlineData(true, 4096)]
    public async Task RepeatedMarkupAndNestedEntityExpansionRemainReaderLocal(bool asynchronous, int cap)
    {
        const string xml = "<!DOCTYPE r [<!ENTITY a 'A'><!ENTITY b '&a;B'>]>" +
            "<r><!--first--><?p alpha?>&b;&a;<!--last--><?q beta?></r>";
        using var reader = new StandardXmlReader(new StringReader(xml), allowDtd: true, bufferSize: cap);
        var values = new List<string>();
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.NodeType is CoreXmlNodeType.Comment or CoreXmlNodeType.Text or CoreXmlNodeType.ProcessingInstruction)
                values.Add(reader.Name + "/" + reader.Value);
        }
        Assert.Equal(new[] { "/first", "p/alpha", "/ABA", "/last", "q/beta" }, values, StringComparer.Ordinal);
        Assert.Equal(0, reader.Input.EntityDepth);
        Assert.False(reader.Input.InParameterEntityExpansion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeclarationMapsAndFirstBindingAreIsolated(bool asynchronous)
    {
        using var input = new ParserInput(new StringReader(
            "<!ELEMENT r EMPTY><!ATTLIST r id CDATA 'x'><!NOTATION n SYSTEM 'urn:n'>" +
            "<!ENTITY e 'first'><!ENTITY e 'second'>"));
        using var empty = new ParserInput(new StringReader(""));
        var first = new InternalSubsetReader(input);
        var second = new InternalSubsetReader(empty);
        var model = asynchronous ? await first.ReadModelAsync() : first.ReadModel();
        var other = asynchronous ? await second.ReadModelAsync() : second.ReadModel();
        Assert.Equal("first", model.Entities[("e", false)].Text);
        Assert.Contains("r", model.Elements.Keys, StringComparer.Ordinal);
        Assert.Contains(("r", "id"), model.Attributes.Keys);
        Assert.Contains("n", model.Notations.Keys, StringComparer.Ordinal);
        Assert.Empty(other.Entities);
        Assert.Empty(other.Elements);
        Assert.Empty(other.Attributes);
        Assert.Empty(other.Notations);
    }

    [Fact]
    public void RecursiveParameterEntityFailureReleasesBothStacks()
    {
        using var input = new ParserInput(new StringReader("doc"));
        Assert.Equal(0, input.EntityDepth);
        Assert.False(input.InParameterEntityExpansion);
        var entity = new EntityDefinition("e", true, "x");
        input.PushEntity(entity);
        input.PushEntity(new EntityDefinition("e", false, "y"));
        Assert.Equal(2, input.EntityDepth);
        Assert.True(input.InParameterEntityExpansion);
        var error = Assert.Throws<ParserFailure>(() => input.PushEntity(entity));
        Assert.Equal(ParserErrorCode.RecursiveEntity, error.Code);
        Assert.Equal(0, input.EntityDepth);
        Assert.False(input.InParameterEntityExpansion);
        Assert.Equal(ParserInputState.Error, input.State);
    }
}
