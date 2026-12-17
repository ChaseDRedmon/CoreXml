using System.Text;

namespace System.Text.Xml.Fuzzing;

internal static class SeedCorpusGenerator
{
    public static void GenerateAll(string rootDirectory)
    {
        Directory.CreateDirectory(rootDirectory);

        WriteCorpus(Path.Combine(rootDirectory, "corpus_xml"), CreateXmlSeeds());
        WriteCorpus(Path.Combine(rootDirectory, "corpus_soap"), CreateSoapSeeds());
        WriteCorpus(Path.Combine(rootDirectory, "corpus_json"), CreateJsonSeeds());

        IReadOnlyList<(string Name, byte[] Data)> zstdSeeds = ZstdSeedHelper.CreateZstdSeeds();
        if (zstdSeeds.Count > 0)
            WriteCorpus(Path.Combine(rootDirectory, "corpus_zstd"), zstdSeeds);
    }

    private static void WriteCorpus(string dir, IReadOnlyList<(string Name, byte[] Data)> seeds)
    {
        Directory.CreateDirectory(dir);
        foreach ((string name, byte[] data) in seeds)
        {
            File.WriteAllBytes(Path.Combine(dir, name), data);
        }
    }

    private static IReadOnlyList<(string Name, byte[] Data)> CreateXmlSeeds()
    {
        static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);
        byte[] utf8Bom = [0xEF, 0xBB, 0xBF, .. Utf8("<?xml version=\"1.0\" encoding=\"utf-8\"?><root a=\"1\">text &amp; &#x20;</root>")];
        byte[] utf16Le = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<root>utf16le</root>")];
        byte[] rsFramed = [0x1E, .. Utf8("<String>one</String>"), 0x1E, .. Utf8("<String>two</String>")];

        return
        [
            ("xml_minimal.bin", FuzzInput.Frame(0x00, 4, 0, 0, Utf8("<r/>"))),
            ("xml_attrs_ns.bin", FuzzInput.Frame(0x10, 3, 0, 0, Utf8("<a:root xmlns:a=\"urn:a\" xmlns:b=\"urn:b\" xmlns=\"urn:def\" a:x=\"1\" b:y=\"&lt;2&gt;\"><child xml:lang=\"en\"><![CDATA[raw & text]]><!-- c --><?pi data?></child></a:root>"))),
            ("xml_c14n_shadow.bin", FuzzInput.Frame(0x11, 2, 1, 0, Utf8("<e:Root xmlns:e=\"urn:1\" xmlns:u=\"urn:unused\" xmlns=\"urn:d\"><e:Child xmlns=\"\" xmlns:e=\"urn:2\" b=\"2\" a=\"1\"><!--keep--><Leaf/></e:Child></e:Root>"))),
            ("xml_c14n11_base.bin", FuzzInput.Frame(0x01, 5, 3, 0, Utf8("<doc xml:base=\"http://example.invalid/a/b/\"><sub xml:base=\"../c/d.xml\" xml:id=\"id1\">ok</sub></doc>"))),
            ("xml_edition_4e_5e.bin", FuzzInput.Frame(0x08, 1, 0, 0, Utf8("<\u0370name>\u200C</\u0370name>"))),
            ("xml_version_11.bin", FuzzInput.Frame(0x04, 3, 0, 0, Utf8("<?xml version=\"1.1\"?><r>&#x1;</r>"))),
            ("xml_dtd_internal_lol.bin", FuzzInput.Frame(0x01, 7, 0, 0, Utf8("<!DOCTYPE lolz [<!ENTITY a \"xxxxxxxxxx\"><!ENTITY b \"&a;&a;&a;&a;&a;\"><!ENTITY c \"&b;&b;&b;&b;&b;\">]><lolz>&c;</lolz>"))),
            ("xml_dtd_external_xxe.bin", FuzzInput.Frame(0x01, 4, 0, 0, Utf8("<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><foo>&xxe;</foo>"))),
            ("xml_bom_utf8.bin", FuzzInput.Frame(0x02, 1, 0, 0, utf8Bom)),
            ("xml_bom_utf16le.bin", FuzzInput.Frame(0x00, 2, 0, 0, utf16Le)),
            ("xml_dto_envelope.bin", FuzzInput.Frame(0x02, 1, 0, 0, Utf8("<FuzzEnvelopeDto><Title>Hello</Title><Count>42</Count><Items><String>A</String><String>B</String></Items></FuzzEnvelopeDto>"))),
            ("xml_seq_wrapped.bin", FuzzInput.Frame(0x02, 1, 0, 0, Utf8("<List><Item>alpha</Item><Item>beta</Item></List>"))),
            ("xml_seq_framed.bin", FuzzInput.Frame(0x22, 1, 0, 0, rsFramed)),
            ("xml_xsw_mode0.bin", FuzzInput.Frame(0x00, 4, 0, 0, Utf8("payload"))),
            ("xml_xsw_mode1.bin", FuzzInput.Frame(0x00, 4, 1, 0, Utf8("payload"))),
            ("xml_xsw_mode2.bin", FuzzInput.Frame(0x00, 4, 2, 1, Utf8("payload"))),
            ("xml_xsw_mode7.bin", FuzzInput.Frame(0x00, 4, 7, 0, Utf8("decoy"))),
            ("xml_xsw_raw_sig.bin", FuzzInput.Frame(0x00, 4, 9, 0, Utf8("<Root Id=\"x\"><ds:Signature xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:SignedInfo><ds:Reference URI=\"#x\"/></ds:SignedInfo><ds:SignatureValue>AAAA</ds:SignatureValue></ds:Signature></Root>"))),
        ];
    }

    private static IReadOnlyList<(string Name, byte[] Data)> CreateSoapSeeds()
    {
        static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

        const string soap11 =
            """<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Header><h:Auth xmlns:h="urn:test" s:mustUnderstand="1"/></s:Header><s:Body><Ping xmlns="urn:test"/></s:Body></s:Envelope>""";
        const string soap12 =
            """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing" xmlns:wsse="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"><s:Header><a:Action s:mustUnderstand="1">urn:fuzz:soap:Action</a:Action><wsse:Security s:mustUnderstand="1"/></s:Header><s:Body><Ping xmlns="urn:fuzz:soap"/></s:Body></s:Envelope>""";
        const string soapDtd =
            """<!DOCTYPE s:Envelope [<!ENTITY x "y">]><s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body/></s:Envelope>""";

        return
        [
            ("soap_mut0_expired.bin", FuzzInput.Frame(0x01, 4, 0, 0, Utf8("exp"))),
            ("soap_mut1_future.bin", FuzzInput.Frame(0x01, 4, 1, 0, Utf8("fut"))),
            ("soap_mut2_audience.bin", FuzzInput.Frame(0x01, 4, 2, 0, Utf8("aud"))),
            ("soap_mut3_subconf.bin", FuzzInput.Frame(0x01, 4, 3, 0, Utf8("cm"))),
            ("soap_mut4_dup_xsw.bin", FuzzInput.Frame(0x01, 4, 4, 0, Utf8("dup"))),
            ("soap_mut5_ns_mismatch.bin", FuzzInput.Frame(0x00, 4, 5, 0, Utf8("ns"))),
            ("soap_mut6_doctype.bin", FuzzInput.Frame(0x01, 4, 6, 0, Utf8("dtd"))),
            ("soap_mut7_ts_expired.bin", FuzzInput.Frame(0x01, 4, 7, 0, Utf8("ts"))),
            ("soap_mut8_body_tamper.bin", FuzzInput.Frame(0x01, 4, 8, 0, Utf8("body"))),
            ("soap_mut9_no_mu.bin", FuzzInput.Frame(0x01, 4, 9, 0, Utf8("mu"))),
            ("soap_raw_11.bin", FuzzInput.Frame(0x00, 4, 10, 0, Utf8(soap11))),
            ("soap_raw_12_xua.bin", FuzzInput.Frame(0x01, 4, 10, 0, Utf8(soap12))),
            ("soap_raw_12_wssec.bin", FuzzInput.Frame(0x01, 4, 11, 0, Utf8(soap12))),
            ("soap_raw_dtd.bin", FuzzInput.Frame(0x01, 4, 11, 0, Utf8(soapDtd))),
        ];
    }

    private static IReadOnlyList<(string Name, byte[] Data)> CreateJsonSeeds()
    {
        static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

        const string convXml = """<root id="1"><item>a</item><item>b</item></root>""";
        const string convJson = """{"root":{"@id":"1","item":["a","b"]}}""";
        const string schemaXml = """<FuzzJsonSchemaModel><Name>alpha</Name><Count>7</Count><Active>true</Active><Amount>12.50</Amount><Tags><String>x</String></Tags></FuzzJsonSchemaModel>""";
        const string schemaJson = """{"Name":"alpha","Count":7,"Active":true,"Amount":12.50,"Tags":["x"]}""";
        const string fhirXml = """<Organization xmlns="http://hl7.org/fhir"><id value="org-1"/><active value="true"/><name value="Test Org"/></Organization>""";
        const string fhirJson = """{"resourceType":"Organization","id":"org-1","active":true,"name":"Test Org"}""";

        return
        [
            ("json_conv_xml.bin", FuzzInput.Frame(0x02, 1, 0, 0, Utf8(convXml))),
            ("json_conv_json.bin", FuzzInput.Frame(0x06, 1, 0, 0, Utf8(convJson))),
            ("json_schema_xml.bin", FuzzInput.Frame(0x00, 3, 2, 0, Utf8(schemaXml))),
            ("json_schema_json.bin", FuzzInput.Frame(0x04, 3, 2, 0, Utf8(schemaJson))),
            ("json_fhir_xml.bin", FuzzInput.Frame(0x02, 1, 1, 0, Utf8(fhirXml))),
            ("json_fhir_json.bin", FuzzInput.Frame(0x06, 1, 1, 0, Utf8(fhirJson))),
        ];
    }
}
