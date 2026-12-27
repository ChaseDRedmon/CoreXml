using System.Text;
using CoreXml.Saml2;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Saml2.Tests;

public sealed class Saml2WireSafetyOptimizationTests
{
    [Test]
    public void Self_closing_root_and_assertion_elements_preserve_scope_and_capture_ids()
    {
        byte[] responseXml = """
            <samlp:Response xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol"
                            xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion"
                            xmlns:ds="http://www.w3.org/2000/09/xmldsig#"
                            ID="_resp1">
              <ds:Signature/>
              <saml:Assertion ID="_assert1"/>
            </samlp:Response>
            """u8.ToArray();

        Saml2XmlScanner.WireInspectionResult result = Saml2XmlScanner.InspectWireSafety(responseXml, Saml2Limits.Default);
        result.RootLocalName.ShouldBe("Response");
        result.RootNamespaceUri.ShouldBe(Saml2Constants.ProtocolNamespace);
        result.RootId.ShouldBe("_resp1");
        result.SignatureCount.ShouldBe(1);
        result.RootHasDirectSignature.ShouldBeTrue();
        result.DirectAssertionCount.ShouldBe(1);
        result.DirectAssertionId.ShouldBe("_assert1");
        result.TotalAssertionCount.ShouldBe(1);
        result.DirectAssertionHasDirectSignature.ShouldBeFalse();

        byte[] emptyRoot = """<samlp:Response xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol" ID="_empty"/>"""u8.ToArray();
        Saml2XmlScanner.WireInspectionResult emptyResult = Saml2XmlScanner.InspectWireSafety(emptyRoot, Saml2Limits.Default);
        emptyResult.RootLocalName.ShouldBe("Response");
        emptyResult.RootId.ShouldBe("_empty");
    }

    [Test]
    public void Duplicate_expanded_attribute_across_prefixes_is_rejected()
    {
        byte[] xml = """
            <samlp:Response xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol"
                            xmlns:a="urn:example:ns"
                            xmlns:b="urn:example:ns"
                            a:dup="1" b:dup="2"/>
            """u8.ToArray();

        Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2XmlScanner.InspectWireSafety(xml, Saml2Limits.Default));
        ex.FailureCode.ShouldBe("CXML_SAML2_DUPLICATE_ATTRIBUTE");
    }

    [Test]
    public void Pooled_id_set_handles_growth_duplicates_unicode_whitespace_and_limit()
    {
        var sb = new StringBuilder();
        sb.Append("""<samlp:Response xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol" xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" ID="_root">""");
        for (int i = 0; i < 40; i++)
            sb.Append("<saml:Assertion ID=\"_id_").Append(i).Append("_long_suffix_to_grow_arena\"/>");
        sb.Append("</samlp:Response>");

        Saml2XmlScanner.WireInspectionResult ok = Saml2XmlScanner.InspectWireSafety(Encoding.UTF8.GetBytes(sb.ToString()), Saml2Limits.Default);
        ok.DirectAssertionCount.ShouldBe(40);

        sb.Replace("</samlp:Response>", "<saml:Assertion ID=\"_id_0_long_suffix_to_grow_arena\"/></samlp:Response>");
        Saml2Exception dupEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2XmlScanner.InspectWireSafety(Encoding.UTF8.GetBytes(sb.ToString()), Saml2Limits.Default));
        dupEx.FailureCode.ShouldBe("CXML_SAML2_DUPLICATE_ID");

        byte[] nbspId = """<samlp:Response xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol" ID="&#xA0;  "/>"""u8.ToArray();
        Saml2Exception emptyEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2XmlScanner.InspectWireSafety(nbspId, Saml2Limits.Default));
        emptyEx.FailureCode.ShouldBe("CXML_SAML2_EMPTY_ID");

        var lowLimits = new Saml2Limits { MaxIdsInDocument = 3 };
        byte[] fourIds = """
            <samlp:Response xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol" xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" ID="_1">
              <saml:Assertion ID="_2"/>
              <saml:Assertion ID="_3"/>
              <saml:Assertion ID="_4"/>
            </samlp:Response>
            """u8.ToArray();
        Saml2Exception limitEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2XmlScanner.InspectWireSafety(fourIds, lowLimits));
        limitEx.FailureCode.ShouldBe("CXML_SAML2_LIMIT_IDS");
    }

    [Test]
    public void Comment_and_pi_injection_rules_and_deep_nesting_gt_64_work_accurately()
    {
        byte[] commentAllowed = """
            <samlp:Response xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol">
              <!-- allowed comment -->
              <?target allowed-pi?>
            </samlp:Response>
            """u8.ToArray();
        _ = Saml2XmlScanner.InspectWireSafety(commentAllowed, Saml2Limits.Default);

        foreach (string forbiddenXml in new[]
        {
            """<saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion"><saml:NameID>a<!--x-->b</saml:NameID></saml:Assertion>""",
            """<samlp:Response xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol"><samlp:SessionIndex>a<!--x-->b</samlp:SessionIndex></samlp:Response>""",
            """<md:EntityDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata"><md:Company>a<!--x-->b</md:Company></md:EntityDescriptor>""",
            """<ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#"><ds:X509Certificate>a<!--x-->b</ds:X509Certificate></ds:KeyInfo>""",
        })
        {
            Saml2Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2XmlScanner.InspectWireSafety(Encoding.UTF8.GetBytes(forbiddenXml), Saml2Limits.Default));
            ex.FailureCode.ShouldBe("CXML_SAML2_COMMENT_INJECTION");
        }

        byte[] piForbidden = """<saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion"><saml:Issuer>a<?pi x?>b</saml:Issuer></saml:Assertion>"""u8.ToArray();
        Saml2Exception piEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() => Saml2XmlScanner.InspectWireSafety(piForbidden, Saml2Limits.Default));
        piEx.FailureCode.ShouldBe("CXML_SAML2_PI_INJECTION");

        var deep = new StringBuilder();
        deep.Append("""<samlp:Response xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol">""");
        for (int i = 0; i < 70; i++)
            deep.Append("<e").Append(i).Append('>');
        for (int i = 69; i >= 0; i--)
            deep.Append("</e").Append(i).Append('>');
        deep.Append("</samlp:Response>");

        Saml2XmlScanner.WireInspectionResult deepRes = Saml2XmlScanner.InspectWireSafety(
            Encoding.UTF8.GetBytes(deep.ToString()),
            new Saml2Limits { MaxDepth = 80 });
        deepRes.RootLocalName.ShouldBe("Response");

        // Verify comment injection at the exact inlineFrames/overflowFrames seam (depths 64 & 65) and pop/re-push across 64.
        foreach (int targetDepth in new[] { 64, 65 })
        {
            var seam = new StringBuilder();
            seam.Append("""<saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion">""");
            for (int i = 1; i < targetDepth; i++)
                seam.Append("<e").Append(i).Append('>');
            seam.Append("<saml:NameID>a<!--seam-->b</saml:NameID>");
            for (int i = targetDepth - 1; i >= 1; i--)
                seam.Append("</e").Append(i).Append('>');
            seam.Append("</saml:Assertion>");

            Saml2Exception seamEx = ShouldlyTestExtensions.ShouldThrowExact<Saml2Exception>(() =>
                Saml2XmlScanner.InspectWireSafety(Encoding.UTF8.GetBytes(seam.ToString()), new Saml2Limits { MaxDepth = 80 }));
            seamEx.FailureCode.ShouldBe("CXML_SAML2_COMMENT_INJECTION");
        }
    }
}
