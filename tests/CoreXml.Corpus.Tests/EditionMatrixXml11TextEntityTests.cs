using System.Text;
using CoreXml.Internal.Reader;
using XmlConformance;
using NUnit.Framework;
using CoreXml.TestSupport;
using Shouldly;

namespace CoreXml.Tests;

public sealed class EditionMatrixXml11TextEntityTests
{
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public void Text_entities_are_an_independent_opt_in(bool attributes, bool groups)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<?xml version='1.1'?><!DOCTYPE r [<!ELEMENT r " +
            (groups ? "(#PCDATA)" : "ANY") + "><!ENTITY e 'text&#37;'>" +
            (attributes ? "<!ATTLIST r a CDATA #IMPLIED>" : "") + "]><r>&e;</r>");
        EditionMatrix.EvaluateDecoded(xml, "valid", xml11: true,
            simpleAttributes: attributes, contentModels: groups).Status.ShouldBe("policy-excluded");
        EditionMatrix.EvaluateDecoded(xml, "valid", xml11: true,
            simpleAttributes: attributes, contentModels: groups, textEntities: true).Status.ShouldBe("pass");
    }
    [TestCase("<!ENTITY e SYSTEM 'urn:denied'>")]
    [TestCase("<!ENTITY % p 'text'>")]
    [TestCase("<!ENTITY e '&other;'>")]
    [TestCase("<!ENTITY e '&#60;'>")]
    public void Denied_features_never_receive_negative_syntax_credit(string declaration)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<?xml version='1.1'?><!DOCTYPE r [" + declaration + "]><r/>");
        EditionMatrix.EvaluateDecoded(xml, "not-wf", xml11: true,
            textEntities: true).Status.ShouldBe("policy-excluded");
    }
    [TestCase("%p;","policy-excluded")]
    [TestCase("%","pass")]
    public void Denied_parameter_references_differ_from_malformed_literal_percent(string value, string expected)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<?xml version='1.1'?><!DOCTYPE r [<!ENTITY e '" + value + "'>]><r/>");
        EditionMatrix.EvaluateDecoded(xml, "not-wf", xml11: true,
            textEntities: true).Status.ShouldBe(expected);
    }

    [Test]
    public void Preloaded_unchecked_frames_are_denied_only_in_text_entity_mode()
    {
        foreach (bool textEntities in new[] { false, true })
        {
            using var input = new Utf16ParserInput(new StringReader(""), xml11: true);
            input.PushEntity(new EntityDefinition("fragment", true, "<!ELEMENT r ANY>"));
            var lexer = new InternalSubsetReader(input, xml11ElementDeclarations: true,
                xml11TextEntities: textEntities);
            if (textEntities)
                ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => lexer.ReadModel()).Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile);
            else
                lexer.ReadModel().Elements.ContainsKey("r").ShouldBeTrue();
        }
    }
    [TestCase(1024,"pass")]
    [TestCase(1025,"policy-excluded")]
    public void Replacement_cap_is_policy_not_syntax(int length, string expected)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<?xml version='1.1'?><!DOCTYPE r [<!ENTITY e '" +
            new string('x', length) + "'>]><r>&e;</r>");
        EditionMatrix.EvaluateDecoded(xml, "valid", xml11: true,
            textEntities: true).Status.ShouldBe(expected);
    }
}
