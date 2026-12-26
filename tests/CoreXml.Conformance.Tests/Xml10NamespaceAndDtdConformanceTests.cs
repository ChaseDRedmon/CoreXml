using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using static CoreXml.TestSupport.ShouldlyTestExtensions;

namespace CoreXml.Conformance.Tests;

/// <summary>
/// Spec-derived Namespaces in XML 1.0 and internal DTD / entity security conformance tests
/// across Fourth Edition and Fifth Edition.
/// </summary>
public sealed class Xml10NamespaceAndDtdConformanceTests
{
    private static readonly Xml10Edition[] BothEditions = [Xml10Edition.Fourth, Xml10Edition.Fifth];

    [Test]
    public void Namespace_scoping_shadowing_and_default_undeclaration_conform_to_spec()
    {
        const string xml = """
            <root xmlns="urn:outer" xmlns:p="urn:p1">
              <child p:a="1" b="2">
                <p:nested xmlns="urn:inner" xmlns:p="urn:p2">
                  <innerChild />
                  <unqualified xmlns="" />
                </p:nested>
                <afterShadow />
              </child>
            </root>
            """;

        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition };
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using CoreXmlReader reader = options.CreateReader(ms);

            var elements = new List<(string Local, string Prefix, string Ns)>();
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.Element)
                {
                    elements.Add((reader.LocalName, reader.Prefix, reader.NamespaceURI));
                    if (string.Equals(reader.LocalName, "child", StringComparison.Ordinal))
                    {
                        // Unprefixed attributes do NOT inherit default namespace (Namespaces in XML 1.0 §6.2)
                        reader.GetAttribute("a", "urn:p1").ShouldBe("1");
                        reader.GetAttribute("b", "").ShouldBe("2");
                    }
                }
            }

            elements.ShouldBe(
                [
                    ("root", "", "urn:outer"),
                    ("child", "", "urn:outer"),
                    ("nested", "p", "urn:p2"),
                    ("innerChild", "", "urn:inner"),
                    ("unqualified", "", ""),
                    ("afterShadow", "", "urn:outer"),
                ]);
        }
    }

    [TestCase("<p:root />")]                                                          // Unbound element prefix
    [TestCase("<root p:a=\"1\" />")]                                                  // Unbound attribute prefix
    [TestCase("<root xmlns:a=\"urn:x\" xmlns:b=\"urn:x\" a:k=\"1\" b:k=\"2\" />")]    // Duplicate expanded attribute name
    [TestCase("<root xmlns:p=\"\" />")]                                               // Empty URI for prefixed binding (illegal in Namespaces 1.0)
    [TestCase("<root xmlns:xml=\"urn:wrong\" />")]                                    // Wrong URI for reserved xml prefix
    [TestCase("<root xmlns:other=\"http://www.w3.org/XML/1998/namespace\" />")]       // Non-xml prefix bound to xml URI
    [TestCase("<root xmlns:xmlns=\"urn:bad\" />")]                                    // Declaring xmlns prefix
    [TestCase("<root xmlns:p=\"http://www.w3.org/2000/xmlns/\" />")]                  // Binding prefix to xmlns URI
    [TestCase("<a:b:c xmlns:a=\"urn:a\" />")]                                         // Multiple colons in QName
    [TestCase("<:local />")]                                                          // Leading colon
    [TestCase("<prefix: />")]                                                         // Trailing colon
    public void Namespace_constraint_violations_are_rejected_in_both_editions(string xml)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition };
            using var ms = new MemoryStream(utf8);
            using CoreXmlReader reader = options.CreateReader(ms);
            ShouldThrowExact<XmlProcessingException>(() =>
            {
                while (reader.Read()) { }
            });
        }
    }

    [Test]
    public void Dtd_is_prohibited_by_default_in_both_editions()
    {
        const string xml = "<!DOCTYPE root [ <!ENTITY x \"safe\"> ]><root>&x;</root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition }; // AllowDtd defaults to false
            options.AllowDtd.ShouldBeFalse();

            using var ms = new MemoryStream(utf8);
            using CoreXmlReader reader = options.CreateReader(ms);
            ShouldThrowExact<XmlProcessingException>(() =>
            {
                while (reader.Read()) { }
            });
        }
    }

    [Test]
    public void Internal_general_entity_expands_when_AllowDtd_is_enabled()
    {
        const string xml = "<!DOCTYPE root [ <!ENTITY greeting \"Hello &amp; welcome\"> ]><root>&greeting;!</root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            using var ms = new MemoryStream(utf8);
            using CoreXmlReader reader = options.CreateReader(ms);

            var sb = new StringBuilder();
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.Text)
                {
                    sb.Append(reader.Value);
                }
            }

            sb.ToString().ShouldBe("Hello & welcome!");
        }
    }

    [TestCase("<!DOCTYPE root [ <!ENTITY a \"&b;\"><!ENTITY b \"&a;\"> ]><root>&a;</root>")]
    [TestCase("<!DOCTYPE root [ <!ENTITY a \"&a;\"> ]><root>&a;</root>")]
    [TestCase("<!DOCTYPE root SYSTEM \"file:///etc/passwd\"><root />")]
    [TestCase("<!DOCTYPE root [ <!ENTITY ext SYSTEM \"file:///etc/passwd\"> ]><root>&ext;</root>")]
    public void Recursive_entities_and_external_dtd_or_entity_resources_are_rejected(string xml)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            using var ms = new MemoryStream(utf8);
            using CoreXmlReader reader = options.CreateReader(ms);
            ShouldThrowExact<XmlProcessingException>(() =>
            {
                while (reader.Read()) { }
            });
        }
    }

    [Test]
    public void Billion_laughs_entity_expansion_is_stopped_by_quota()
    {
        const string xml = """
            <!DOCTYPE lolz [
              <!ENTITY lol "lol">
              <!ENTITY lol2 "&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;">
              <!ENTITY lol3 "&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;">
              <!ENTITY lol4 "&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;">
              <!ENTITY lol5 "&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;&lol4;">
              <!ENTITY lol6 "&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;&lol5;">
              <!ENTITY lol7 "&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;&lol6;">
              <!ENTITY lol8 "&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;&lol7;">
            ]>
            <lolz>&lol8;</lolz>
            """;

        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition, AllowDtd = true };
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using CoreXmlReader reader = options.CreateReader(ms);
            ShouldThrowExact<XmlProcessingException>(() =>
            {
                while (reader.Read()) { }
            });
        }
    }
}
