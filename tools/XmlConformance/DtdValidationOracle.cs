using System.Collections.Generic;

namespace XmlConformance;

internal sealed record DtdFilePin(string Path, string Sha256, int Length);
internal sealed record DtdCasePin(string Id, string Expected, string Rule, DtdFilePin Input,
    DtdFilePin[] Dependencies);

// Independent catalog/specification oracle, not observed parser results.
// Original ZIP and catalog provenance: docs/DTD-VALIDATION-CONTROLS.md.
internal static class DtdValidationOracle
{
    // Separate local-rule cohort: never appended to or substituted for the historical DTD32.
    // Both originals declare one.chapter and two.chapter CDATA #REQUIRED internally.
    // v02 supplies both; i01 supplies only one.chapter. TYPE is provenance, not the rule oracle.
    internal sealed record RequiredAttributeRulePin(DtdCasePin Original, string ExpectedLocalObservation);
    internal static readonly IReadOnlyList<RequiredAttributeRulePin> RequiredAttributeCases = System.Array.AsReadOnly(new[]
    {
        new RequiredAttributeRulePin(new DtdCasePin(
            "ibm-valid-P60-ibm60v02.xml", "valid",
            "XML 1.0 Fifth Edition section 3.3.2, VC: Required Attribute (https://www.w3.org/TR/2008/REC-xml-20081126/#RequiredAttr)",
            new DtdFilePin("xmlconf/ibm/valid/P60/ibm60v02.xml",
                "c8f0eaa33995ef9e52d21e71189f11541f39b9689493bdc590488a517b5357e5", 477), []),
            "no-local-violation"),
        new RequiredAttributeRulePin(new DtdCasePin(
            "ibm-invalid-P60-ibm60i01.xml", "invalid",
            "XML 1.0 Fifth Edition section 3.3.2, VC: Required Attribute (https://www.w3.org/TR/2008/REC-xml-20081126/#RequiredAttr)",
            new DtdFilePin("xmlconf/ibm/invalid/P60/ibm60i01.xml",
                "49ec141156e8cd5dd11374cb044d90412994bd9af3ffd1792045e60121e667fe", 472), []),
            "missing:two.chapter")
    });

    // Separate production-only original, using EditionMatrix's exact authenticated E13 pin.
    // Normative invalidity is independent of the public validator's observed result.
    internal static readonly DtdCasePin ProductionEntityDeclaredCase = new(
        "rmt-e3e-13", "invalid",
        "XML 1.0 Fifth Edition section 4.1, VC: Entity Declared (https://www.w3.org/TR/2008/REC-xml-20081126/#vc-entdecl)",
        new DtdFilePin("xmlconf/eduni/errata-3e/E13.xml",
            "40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14", 252), []);

    internal static readonly IReadOnlyList<DtdCasePin> Cases = System.Array.AsReadOnly(new[]
    {
        new DtdCasePin(
            "valid-sa-078", "valid",
            "XML 1.0 Fifth Edition section 3.3.2, VC: Required Attribute (https://www.w3.org/TR/2008/REC-xml-20081126/#RequiredAttr)",
            new DtdFilePin("xmlconf/xmltest/valid/sa/078.xml",
                "7c3d10a81827dd1b76f1b03b0b0fcbcfc6a3127bd1786ad0471f76d9db8202d3", 100),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "o-p08fail1", "invalid",
            "XML 1.0 Fifth Edition section 3.3.1, VC: Name Token; section 2.3 [8] Nmtokens (https://www.w3.org/TR/2008/REC-xml-20081126/#vc-nmtoken)",
            new DtdFilePin("xmlconf/oasis/p08fail1.xml",
                "1109ee86b5a0766b850842566d6714b72fc72bd785526fe45440c4cbfb8c3244", 187),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "valid-ext-sa-001", "valid",
            "XML 1.0 Fifth Edition section 2.11 End-of-Line Handling; sections 3.2.2 and 4.3.2 (https://www.w3.org/TR/2008/REC-xml-20081126/#sec-line-ends)",
            new DtdFilePin("xmlconf/xmltest/valid/ext-sa/001.xml",
                "4844b0782236032a6232da17cd6907300b7aa94c7156b440bad41ab971d0024f", 93),
            new[]
            {
                new DtdFilePin("xmlconf/xmltest/valid/ext-sa/001.ent",
                    "88e850796c1971e0a772e56fff14bb1bbf38bbca4278129b89eb9b51c0466142", 6)
            }),
        new DtdCasePin(
            "id08", "invalid",
            "XML 1.0 Fifth Edition section 3.3.1, VC: IDREF (https://www.w3.org/TR/2008/REC-xml-20081126/#idref)",
            new DtdFilePin("xmlconf/sun/invalid/id08.xml",
                "3ab56a1a41817eda6dc7cd277b6c5961a1b46efb23e02281dae4ea1f6d81301a", 211),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "id09", "invalid",
            "XML 1.0 Fifth Edition section 3.3.1, VC: IDREF (https://www.w3.org/TR/2008/REC-xml-20081126/#idref)",
            new DtdFilePin("xmlconf/sun/invalid/id09.xml",
                "dda7506ded4bb02835af6d8ea62a2536dda271f9af9212d3024f6b7f0a4f1c8f", 262),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "ibm-invalid-P56-ibm56i01.xml", "invalid",
            "XML 1.0 Fifth Edition section 3.3.1, VC: ID, Name lexical constraint (https://www.w3.org/TR/2008/REC-xml-20081126/#id)",
            new DtdFilePin("xmlconf/ibm/invalid/P56/ibm56i01.xml",
                "26aa4b7221163e858604ae1f81168a5090d09e1f8b2b0b79c675d56660690d51", 370),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "ibm-invalid-P56-ibm56i02.xml", "invalid",
            "XML 1.0 Fifth Edition section 3.3.1, VC: ID, document-wide uniqueness (https://www.w3.org/TR/2008/REC-xml-20081126/#id)",
            new DtdFilePin("xmlconf/ibm/invalid/P56/ibm56i02.xml",
                "93ba9ec9570ccbe50f1354ca81dffeeafe713555446209fe273cdbfc03d9ba9c", 459),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "ibm-valid-P56-ibm56v04.xml", "valid",
            "XML 1.0 Fifth Edition section 3.3.1, VC: ID, distinct Name values (https://www.w3.org/TR/2008/REC-xml-20081126/#id)",
            new DtdFilePin("xmlconf/ibm/valid/P56/ibm56v04.xml",
                "19e29d15159b30acc0b2f2f1359e4de53b6ebdfe43972884d8efef888a9eb6f0", 467),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "sa01", "valid",
            "XML 1.0 Fifth Edition sections 2.9, 2.10, 3.2.1 and 3.2.2, standalone internal element-only and mixed content (https://www.w3.org/TR/2008/REC-xml-20081126/#sec-white-space)",
            new DtdFilePin("xmlconf/sun/valid/sa01.xml",
                "777ee7b988f8c61b4732802c9c9537322ea92656bafafb3ec3fb0f9059a2738b", 258),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "valid-sa-091", "valid",
            "XML 1.0 Fifth Edition sections 3.3.1 and 4.2.2, ENTITY default names declared unparsed entity with declared notation (https://www.w3.org/TR/2008/REC-xml-20081126/#sec-external-ent)",
            new DtdFilePin("xmlconf/xmltest/valid/sa/091.xml",
                "c0747b2aa09bbb96d70b03bfba6a9585e32b61492a4fa2c858d5d4439f0b3278", 181),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "ibm-valid-P54-ibm54v01.xml", "valid",
            "XML 1.0 Fifth Edition sections 3.2, 3.3.1, 3.3.2 and 4.2.2, attribute types/defaults and declared unparsed entities (https://www.w3.org/TR/2008/REC-xml-20081126/#sec-external-ent)",
            new DtdFilePin("xmlconf/ibm/valid/P54/ibm54v01.xml",
                "dec5604c178f9f1bb6be67d72c6bd3d07cf555e1fa4d0a281cd19aed32472370", 1857),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "valid-not-sa-007", "valid",
            "XML 1.0 Fifth Edition sections 3.3 and 3.3.2, external attribute declaration and default (https://www.w3.org/TR/2008/REC-xml-20081126/#sec-attlist)",
            new DtdFilePin("xmlconf/xmltest/valid/not-sa/007.xml",
                "8d7dfd7e48e0137737b830e16c37633e1993b770fddbf0259ff8cf2514367511", 46),
            new[]
            {
                new DtdFilePin("xmlconf/xmltest/valid/not-sa/007.ent",
                    "cf4639ae052de30278cf41f5f15f6e4f1b8f73fec3934061ddeda1ce66bdf851", 56)
            }),
        new DtdCasePin(
            "valid-not-sa-005", "valid",
            "XML 1.0 Fifth Edition sections 4.1 and 3.3.2, external parameter entity declaration and attribute default (https://www.w3.org/TR/2008/REC-xml-20081126/#PEReference)",
            new DtdFilePin("xmlconf/xmltest/valid/not-sa/005.xml",
                "0b1a5f842a0debc4f027c3e16662a9e19a5bfa053f554ffb73ff3e92fca879a8", 48),
            new[]
            {
                new DtdFilePin("xmlconf/xmltest/valid/not-sa/005-1.ent",
                    "40fdf576937b66e503d956146747fcac69fc7f50e23ed4af7a3a4169ae908113", 61),
                new DtdFilePin("xmlconf/xmltest/valid/not-sa/005-2.ent",
                    "ed6b0fb3986c93740daaffb2d8a85bb8dfca17b644869d1823991dbcfaf0384b", 30)
            }),
        new DtdCasePin(
            "ibm-invalid-P32-ibm32i01.xml", "invalid",
            "XML 1.0 Fifth Edition section 2.9, VC: Standalone Document Declaration, external default attribute (https://www.w3.org/TR/2008/REC-xml-20081126/#standalone)",
            new DtdFilePin("xmlconf/ibm/invalid/P32/ibm32i01.xml",
                "cb07173bc18c649c7ea949f2ec15b96ddcff3175fa90e6004bbb303a6c1fc3b0", 434),
            new[]
            {
                new DtdFilePin("xmlconf/ibm/invalid/P32/ibm32i01.dtd",
                    "64e55647c7ac58ac8a735caa4ccc2eac9f797de71aacfddd33577dbb864d1ce1", 45)
            }),
        new DtdCasePin(
            "ibm-invalid-P32-ibm32i03.xml", "invalid",
            "XML 1.0 Fifth Edition section 2.9, VC: Standalone Document Declaration, external tokenized attribute normalization (https://www.w3.org/TR/2008/REC-xml-20081126/#standalone)",
            new DtdFilePin("xmlconf/ibm/invalid/P32/ibm32i03.xml",
                "948502a42d43a8021639d2bb860125ef90a53518e2eeaef5274f0d53e7acf99e", 416),
            new[]
            {
                new DtdFilePin("xmlconf/ibm/invalid/P32/ibm32i03.dtd",
                    "81b43cb8c44ebec3f9a869bdeea2ba26120008837e1c3536e9ecc5818be7cbd9", 40)
            }),
        new DtdCasePin(
            "ibm-invalid-P32-ibm32i04.xml", "invalid",
            "XML 1.0 Fifth Edition section 2.9, VC: Standalone Document Declaration, whitespace in externally declared element content (https://www.w3.org/TR/2008/REC-xml-20081126/#standalone)",
            new DtdFilePin("xmlconf/ibm/invalid/P32/ibm32i04.xml",
                "b5abd4e775d8e021478a075a01266184712d6059107b78105c2feeed6fa3fabe", 493),
            new[]
            {
                new DtdFilePin("xmlconf/ibm/invalid/P32/ibm32i04.dtd",
                    "cbe06e79bc8723d5d24fbbb6544b509c6e5191506babae0d31981a759d051654", 83)
            }),
        new DtdCasePin(
            "ibm-invalid-P49-ibm49i01.xml", "invalid",
            "XML 1.0 Fifth Edition section 3.2.1, VC: Proper Group/PE Nesting (https://www.w3.org/TR/2008/REC-xml-20081126/#vc-PEinGroup)",
            new DtdFilePin("xmlconf/ibm/invalid/P49/ibm49i01.xml",
                "661c2dbd6832dc4af639b95173619b7e9588bf0e82520f1cc3e8b2dcf8c4aa59", 226),
            new[]
            {
                new DtdFilePin("xmlconf/ibm/invalid/P49/ibm49i01.dtd",
                    "c901bd03f969cde24ceb93e67bea2cc78fba62d21ff6d345d3b818efc4c70f6a", 241)
            }),
        new DtdCasePin(
            "id05", "invalid",
            "XML 1.0 Fifth Edition section 3.3.1, VC: ID Attribute Default (https://www.w3.org/TR/2008/REC-xml-20081126/#id-default)",
            new DtdFilePin("xmlconf/sun/invalid/id05.xml",
                "64fd94120f0f5a1551a6f06ea2bcfdde543c2dcc35ef7383b04e93d5fc36165a", 182),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "id04", "invalid",
            "XML 1.0 Fifth Edition section 3.3.1, VC: ID Attribute Default (https://www.w3.org/TR/2008/REC-xml-20081126/#id-default); section 3, VC: Element Valid (https://www.w3.org/TR/2008/REC-xml-20081126/#elementvalid)",
            new DtdFilePin("xmlconf/sun/invalid/id04.xml",
                "dd0762f3dfc0be4c98368cdd5a5b3ad00b8bbfafe75ebd3238f9bdac9247527d", 150),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "ibm-invalid-P60-ibm60i02.xml", "invalid",
            "XML 1.0 Fifth Edition section 3.3.2, VC: Fixed Attribute Default (https://www.w3.org/TR/2008/REC-xml-20081126/#FixedAttr)",
            new DtdFilePin("xmlconf/ibm/invalid/P60/ibm60i02.xml",
                "b97e39541df86a9492bf34816b889dd597549f630f6d860540f6e0a19adb8cb9", 443),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "ibm-invalid-P58-ibm58i01.xml", "invalid",
            "XML 1.0 Fifth Edition section 3.3.1, VC: Notation Attributes (https://www.w3.org/TR/2008/REC-xml-20081126/#notatn)",
            new DtdFilePin("xmlconf/ibm/invalid/P58/ibm58i01.xml",
                "0c8573d3eb53d4f55a70744ed0dc96a94776d7898b807c52afc67931be2b615d", 560),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
            "ibm-invalid-P58-ibm58i02.xml", "invalid",
            "XML 1.0 Fifth Edition section 3.3.1, VC: Notation Attributes (https://www.w3.org/TR/2008/REC-xml-20081126/#notatn)",
            new DtdFilePin("xmlconf/ibm/invalid/P58/ibm58i02.xml",
                "33f8c0dc09df4f6119aab7183f73e5fa7103bff0b50b3ea1b03b08a033894c00", 547),
            System.Array.Empty<DtdFilePin>()),
        new DtdCasePin(
        "valid-sa-069", "valid",
        "XML 1.0 Fifth Edition section 4.7 [82] NotationDecl and [83] PublicID (https://www.w3.org/TR/2008/REC-xml-20081126/#Notations)",
        new DtdFilePin("xmlconf/xmltest/valid/sa/069.xml",
            "66e4c40d6eda52f783783480d85929f3bc145fdb4f059d159c70a707d6b720d2", 93), []),
        new DtdCasePin(
            "rmt-e2e-24", "valid",
            "XML 1.0 Fifth Edition section 2.4, [14] CharData (https://www.w3.org/TR/2008/REC-xml-20081126/#syntax); Second Edition erratum E24",
            new DtdFilePin("xmlconf/eduni/errata-2e/E24.xml",
                "39682dc4e8210578ec916631d05867c0154e256f49718ab1c2ccf543cc718174", 96), []),
        new DtdCasePin(
            "rmt-e2e-2a", "invalid",
            "XML 1.0 Fifth Edition section 3.3.1, [59] Enumeration, VC: No Duplicate Tokens (https://www.w3.org/TR/2008/REC-xml-20081126/#NoDuplicateTokens); Second Edition erratum E2",
            new DtdFilePin("xmlconf/eduni/errata-2e/E2a.xml",
                "8b7c9dc1fb615accc8e8af901de6714398dd2440fded8ba7e8af13a2004b974f", 84), []),
        new DtdCasePin(
            "rmt-e2e-2b", "invalid",
            "XML 1.0 Fifth Edition section 3.3.1, [58] NotationType, VC: No Duplicate Tokens (https://www.w3.org/TR/2008/REC-xml-20081126/#NoDuplicateTokens); Second Edition erratum E2",
            new DtdFilePin("xmlconf/eduni/errata-2e/E2b.xml",
                "91a6613350270bd29faac8c40f584dec935bc738bd7fa4017a1f8cec4c821552", 137), []),
        new DtdCasePin(
            "rmt-e2e-15e", "valid",
            "XML 1.0 Fifth Edition section 3.2, children content model, VC: Element Valid (https://www.w3.org/TR/2008/REC-xml-20081126/#elementvalid); Second Edition erratum E15",
            new DtdFilePin("xmlconf/eduni/errata-2e/E15e.xml",
                "05482fd04cd5644212186a938e3fa058f87fbdb98fb1026f7c454b0876820b3b", 92), []),
        new DtdCasePin(
            "rmt-e2e-15f", "valid",
            "XML 1.0 Fifth Edition section 3.2, children content model, VC: Element Valid (https://www.w3.org/TR/2008/REC-xml-20081126/#elementvalid); Second Edition erratum E15",
            new DtdFilePin("xmlconf/eduni/errata-2e/E15f.xml",
                "2d257b9c68b70e2d0447b6a3890ed034b8036da9f86e7d2cef7f6884d57b0d1e", 96), []),
        new DtdCasePin(
            "rmt-e2e-15g", "invalid",
            "XML 1.0 Fifth Edition section 3.2, children content model, VC: Element Valid (https://www.w3.org/TR/2008/REC-xml-20081126/#elementvalid); Second Edition erratum E15",
            new DtdFilePin("xmlconf/eduni/errata-2e/E15g.xml",
                "5f3a35757058984efb8d664c9d3a7d13c9fcb998d0f7968a9ea575d46bffafdc", 70), []),
        new DtdCasePin(
            "rmt-e2e-15h", "invalid",
            "XML 1.0 Fifth Edition section 3.2, children content model, VC: Element Valid (https://www.w3.org/TR/2008/REC-xml-20081126/#elementvalid); Second Edition erratum E15",
            new DtdFilePin("xmlconf/eduni/errata-2e/E15h.xml",
                "a6fc844add6b6483a3108fde489e64f1f1475b69764b600a02ae81362cf32003", 100), []),
        new DtdCasePin(
            "rmt-e2e-9a", "valid",
            "XML 1.0 Fifth Edition section 3.3.2, VC: Attribute Default Value Syntactically Correct (https://www.w3.org/TR/2008/REC-xml-20081126/#defattrvalid); Second Edition erratum E9",
            new DtdFilePin("xmlconf/eduni/errata-2e/E9a.xml",
                "9d506f065f8d84998201c4d1e0b0c22e85e0815bdfe352bf8c72bf540b85e7d3", 193), []),
        new DtdCasePin(
            "rmt-e2e-9b", "invalid",
            "XML 1.0 Fifth Edition section 3.3.2, VC: Attribute Default Value Syntactically Correct (https://www.w3.org/TR/2008/REC-xml-20081126/#defattrvalid); Second Edition erratum E9",
            new DtdFilePin("xmlconf/eduni/errata-2e/E9b.xml",
                "ab2d9ef48f4e3d788cbb07dc48a40bb5824db19b1dc86d0c496148d236c13211", 184), [])
    });
}
