using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlReaderSetupTests
{
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public void ClearingNestedScopesKeepsOnlyImplicitBindings(bool fault, bool xml11)
    {
        using var reader = new Utf16ConformanceXmlReader(new StringReader(
            (xml11 ? "<?xml version='1.1'?>" : "") +
            "<r xmlns='urn:outer' xmlns:p='urn:one'><n xmlns:p='urn:two'></wrong>"), xml11: xml11);
        var table = reader.NameTable;
        var xml = table.Get("xml");
        xml.ShouldNotBeNull();
        if (xml11) reader.Read().ShouldBeTrue();
        reader.Read().ShouldBeTrue();
        reader.Read().ShouldBeTrue();
        reader.LookupNamespace("p").ShouldBe("urn:two");
        var prior = reader.GetNamespacesInScope(CoreXmlNamespaceScope.All);
        if (fault)
        {
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
            CheckBindings();
        }
        reader.Close();
        CheckBindings();
        reader.Close();
        CheckBindings();

        void CheckBindings()
        {
            reader.NameTable.ShouldBeSameAs(table);
            reader.LookupPrefix("http://www.w3.org/XML/1998/namespace").ShouldBeSameAs(xml);
            reader.LookupNamespace("").ShouldBe("");
            reader.LookupNamespace("p").ShouldBeNull();
            reader.LookupPrefix("urn:outer").ShouldBeNull();
            reader.GetNamespacesInScope(CoreXmlNamespaceScope.Local).ShouldBeEmpty();
            reader.GetNamespacesInScope(CoreXmlNamespaceScope.ExcludeXml).ShouldBeEmpty();
            prior["p"].ShouldBe("urn:two");
        }
    }
    [TestCase(false,1)]
    [TestCase(true,1)]
    [TestCase(false,4096)]
    [TestCase(true,4096)]
    public async Task RepeatedMarkupAndNestedEntityExpansionRemainReaderLocal(bool asynchronous, int cap)
    {
        const string xml = "<!DOCTYPE r [<!ENTITY a 'A'><!ENTITY b '&a;B'>]>" +
            "<r><!--first--><?p alpha?>&b;&a;<!--last--><?q beta?></r>";
        using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), allowDtd: true, bufferSize: cap);
        var values = new List<string>();
        while (asynchronous ? await reader.ReadAsync() : reader.Read())
        {
            if (reader.NodeType is CoreXmlNodeType.Comment or CoreXmlNodeType.Text or CoreXmlNodeType.ProcessingInstruction)
                values.Add(reader.Name + "/" + reader.Value);
        }
        NUnit.Framework.Assert.That(values, Is.EqualTo(new[] { "/first", "p/alpha", "/ABA", "/last", "q/beta" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        reader.Input.EntityDepth.ShouldBe(0);
        reader.Input.InParameterEntityExpansion.ShouldBeFalse();
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task DeclarationMapsAndFirstBindingAreIsolated(bool asynchronous)
    {
        using var input = new Utf16ParserInput(new StringReader(
            "<!ELEMENT r EMPTY><!ATTLIST r id CDATA 'x'><!NOTATION n SYSTEM 'urn:n'>" +
            "<!ENTITY e 'first'><!ENTITY e 'second'>"));
        using var empty = new Utf16ParserInput(new StringReader(""));
        var first = new InternalSubsetReader(input);
        var second = new InternalSubsetReader(empty);
        var model = asynchronous ? await first.ReadModelAsync() : first.ReadModel();
        var other = asynchronous ? await second.ReadModelAsync() : second.ReadModel();
        model.Entities[("e", false)].Text.ShouldBe("first");
        model.Elements.Keys.Contains("r", StringComparer.Ordinal).ShouldBeTrue();
        model.Attributes.Keys.ShouldContain(("r", "id"));
        model.Notations.Keys.Contains("n", StringComparer.Ordinal).ShouldBeTrue();
        other.Entities.ShouldBeEmpty();
        other.Elements.ShouldBeEmpty();
        other.Attributes.ShouldBeEmpty();
        other.Notations.ShouldBeEmpty();
    }

    [Test]
    public void RecursiveParameterEntityFailureReleasesBothStacks()
    {
        using var input = new Utf16ParserInput(new StringReader("doc"));
        input.EntityDepth.ShouldBe(0);
        input.InParameterEntityExpansion.ShouldBeFalse();
        var entity = new EntityDefinition("e", true, "x");
        input.PushEntity(entity);
        input.PushEntity(new EntityDefinition("e", false, "y"));
        input.EntityDepth.ShouldBe(2);
        input.InParameterEntityExpansion.ShouldBeTrue();
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => input.PushEntity(entity));
        error.Code.ShouldBe(ParserErrorCode.RecursiveEntity);
        input.EntityDepth.ShouldBe(0);
        input.InParameterEntityExpansion.ShouldBeFalse();
        input.State.ShouldBe(ParserInputState.Error);
    }
}
