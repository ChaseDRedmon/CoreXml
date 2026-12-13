"""Sign synthetic XUA data once. Offline verification uses only public certificates."""
import argparse
from datetime import datetime, timezone
from hashlib import sha256
from importlib.metadata import version
import json
from pathlib import Path

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import rsa
from cryptography.x509.oid import NameOID
from lxml import etree as xml
from signxml import (CanonicalizationMethod, DigestAlgorithm, InvalidDigest,
                     SignatureConfiguration, SignatureMethod, XMLSigner, XMLVerifier, methods)


SAML = "urn:oasis:names:tc:SAML:2.0:assertion"
DS = "http://www.w3.org/2000/09/xmldsig#"
ENV = "http://www.w3.org/2003/05/soap-envelope"
WSSE = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"
XSI = "http://www.w3.org/2001/XMLSchema-instance"
ISSUER = "https://issuer.example.invalid/xua"
AUDIENCE = "https://service.example.invalid/xua"
ALG = SignatureMethod.RSA_SHA256
DIGEST = DigestAlgorithm.SHA256
EXC = CanonicalizationMethod.EXCLUSIVE_XML_CANONICALIZATION_1_0
CASES = ("intact", "changed", "untrusted", "expired", "audience")
HERE = Path(__file__).resolve().parent
NS = {"s": SAML, "ds": DS, "h": "urn:hl7-org:v3", "xsi": XSI}


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def identity(out, name):
    # New ephemeral keys on every regeneration. Export only self-signed public certificates.
    key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    cn = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, name + ".example.invalid")])
    cert = (x509.CertificateBuilder().issuer_name(cn).subject_name(cn).public_key(key.public_key())
            .serial_number(x509.random_serial_number())
            .not_valid_before(datetime(2025, 1, 1, tzinfo=timezone.utc))
            .not_valid_after(datetime(2030, 1, 1, tzinfo=timezone.utc))
            .sign(key, hashes.SHA256()))
    data = cert.public_bytes(serialization.Encoding.PEM)
    (out / (name + ".pem")).write_bytes(data)
    return key, data


def issue(case, identity):
    key, cert = identity
    issuer = "https://other.example.invalid" if case == "untrusted" else ISSUER
    audience = "https://elsewhere.example.invalid" if case == "audience" else AUDIENCE
    expires = "2026-04-01T12:02:00Z" if case == "expired" else "2026-04-01T12:10:00Z"
    assertion = xml.fromstring(f"""
<s:Assertion xmlns:s="{SAML}" ID="_example_{case}" Version="2.0" IssueInstant="2026-04-01T12:00:00Z">
  <s:Issuer>{issuer}</s:Issuer>
  <ds:Signature xmlns:ds="{DS}" Id="placeholder"/>
  <s:Subject>
    <s:NameID>synthetic-47</s:NameID>
    <s:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer"/>
  </s:Subject>
  <s:Conditions NotBefore="2026-04-01T12:00:00Z" NotOnOrAfter="{expires}">
    <s:AudienceRestriction><s:Audience>{audience}</s:Audience></s:AudienceRestriction>
  </s:Conditions>
  <s:AuthnStatement AuthnInstant="2026-04-01T11:59:00Z">
    <s:AuthnContext><s:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</s:AuthnContextClassRef></s:AuthnContext>
  </s:AuthnStatement>
  <s:AttributeStatement>
    <s:Attribute Name="urn:oasis:names:tc:xspa:1.0:subject:subject-id"><s:AttributeValue>Zoë &amp; 李</s:AttributeValue></s:Attribute>
    <s:Attribute Name="urn:oasis:names:tc:xspa:1.0:subject:organization">
      <s:AttributeValue>North</s:AttributeValue><s:AttributeValue>South</s:AttributeValue>
    </s:Attribute>
    <s:Attribute Name="urn:oasis:names:tc:xspa:1.0:subject:organization-id"><s:AttributeValue>urn:oid:2.25.6659001</s:AttributeValue></s:Attribute>
    <s:Attribute Name="urn:ihe:iti:xca:2010:homeCommunityId"><s:AttributeValue>urn:oid:2.25.6659002</s:AttributeValue></s:Attribute>
  </s:AttributeStatement>
  <s:AttributeStatement>
    <s:Attribute Name="urn:oasis:names:tc:xspa:1.0:subject:organization"><s:AttributeValue>West</s:AttributeValue></s:Attribute>
    <s:Attribute Name="urn:oasis:names:tc:xacml:2.0:subject:role">
      <s:AttributeValue><Role xmlns="urn:hl7-org:v3" xmlns:xsi="{XSI}" xsi:type="CE" code="46255001" codeSystem="2.16.840.1.113883.6.96" codeSystemName="SNOMED_CT" displayName="Pharmacist"/></s:AttributeValue>
    </s:Attribute>
  </s:AttributeStatement>
</s:Assertion>
""".encode())
    signed = XMLSigner(method=methods.enveloped, signature_algorithm=ALG, digest_algorithm=DIGEST,
                       c14n_algorithm=EXC).sign(assertion, key=key, cert=cert,
                                               reference_uri="#" + assertion.get("ID"), id_attribute="ID")
    return xml.tostring(signed, encoding="utf-8")


def create(out):
    out.mkdir()
    trusted, unknown = identity(out, "trusted"), identity(out, "unknown")
    for case in CASES:
        if case == "changed":
            intact = (out / "intact.xml").read_bytes()
            require(intact.count(b">West<") == 1, "Expected one organization")
            data = intact.replace(b">West<", b">East<")
        else:
            data = issue(case, unknown if case == "untrusted" else trusted)
        (out / (case + ".xml")).write_bytes(data)
    hashes = {file.name: sha256(file.read_bytes()).hexdigest() for file in sorted(out.iterdir())}
    (out / "sha256.json").write_text(json.dumps(hashes, indent=2) + "\n")


def check(out):
    manifest = json.loads((out / "sha256.json").read_bytes())
    require(set(manifest) == {name + ".xml" for name in CASES} | {"trusted.pem", "unknown.pem"}, "Manifest set")
    for name, digest in manifest.items():
        require(sha256((out / name).read_bytes()).hexdigest() == digest, name)
    for case in CASES:
        data = (out / (case + ".xml")).read_bytes()
        cert = (out / ("unknown.pem" if case == "untrusted" else "trusted.pem")).read_bytes()
        assertion = xml.fromstring(data, parser=xml.XMLParser(resolve_entities=False, no_network=True))
        require(assertion.tag == "{" + SAML + "}Assertion" and assertion.get("Version") == "2.0", "SAML version")
        if case == "changed":
            pristine = (out / "intact.xml").read_bytes()
            require(data != pristine and data == pristine.replace(b">West<", b">East<"), "Unexpected mutation")
        expected_id = "_example_" + ("intact" if case == "changed" else case)
        require(assertion.get("ID") == expected_id, "Assertion identity")
        require(assertion.findtext("s:Issuer", namespaces=NS) ==
                ("https://other.example.invalid" if case == "untrusted" else ISSUER), "Issuer")
        subject = assertion.find("s:Subject", NS)
        require(subject.findtext("s:NameID", namespaces=NS) == "synthetic-47", "Subject")
        require(subject.find("s:SubjectConfirmation", NS).get("Method") ==
                "urn:oasis:names:tc:SAML:2.0:cm:bearer", "Bearer")
        conditions = assertion.find("s:Conditions", NS)
        require(assertion.get("IssueInstant") == conditions.get("NotBefore") ==
                "2026-04-01T12:00:00Z", "Issue time")
        expiry = conditions.get("NotOnOrAfter")
        require(expiry == ("2026-04-01T12:02:00Z" if case == "expired" else "2026-04-01T12:10:00Z"), "Expiry")
        now = datetime(2026, 4, 1, 12, 5, tzinfo=timezone.utc)
        require((now >= datetime.fromisoformat(expiry)) == (case == "expired"), "Fixed clock")
        require(conditions.findtext("s:AudienceRestriction/s:Audience", namespaces=NS) ==
                ("https://elsewhere.example.invalid" if case == "audience" else AUDIENCE), "Audience")
        require(assertion.findtext("s:AuthnStatement/s:AuthnContext/s:AuthnContextClassRef", namespaces=NS) ==
                "urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport", "Authn")
        statements = assertion.findall("s:AttributeStatement", NS)
        require(len(statements) == 2, "Statement boundaries")
        org = "urn:oasis:names:tc:xspa:1.0:subject:organization"
        require([st.xpath("./s:Attribute[@Name=$key]/s:AttributeValue/text()", namespaces=NS, key=org)
                 for st in statements] == [["North", "South"], ["East" if case == "changed" else "West"]], "Organizations")
        require(statements[0].xpath("./s:Attribute/s:AttributeValue/text()", namespaces=NS) ==
                ["Zoë & 李", "North", "South", "urn:oid:2.25.6659001", "urn:oid:2.25.6659002"], "Attribute values")
        role = statements[1].find("s:Attribute/s:AttributeValue/h:Role", NS)
        require(role.get("code") == "46255001" and role.get("codeSystem") == "2.16.840.1.113883.6.96", "Role")
        info = assertion.find("ds:Signature/ds:SignedInfo", NS)
        require(info.find("ds:CanonicalizationMethod", NS).get("Algorithm") == EXC.value, "C14N")
        require(info.find("ds:SignatureMethod", NS).get("Algorithm") == ALG.value, "Algorithm")
        references = info.findall("ds:Reference", NS)
        require(len(references) == 1 and references[0].get("URI") == "#" + expected_id, "Reference")
        require(references[0].find("ds:DigestMethod", NS).get("Algorithm") == DIGEST.value, "Digest")
        require([node.get("Algorithm") for node in references[0].findall("ds:Transforms/ds:Transform", NS)] ==
                [DS + "enveloped-signature", EXC.value], "Transforms")
        for outer in ("", ' xmlns:alternate="urn:example:outer" xmlns="urn:example:unused"'):
            envelope = (f'<env:Envelope xmlns:env="{ENV}"{outer}><env:Header><w:Security xmlns:w="{WSSE}" '
                        'env:mustUnderstand="1">').encode() + data + b'</w:Security></env:Header><env:Body/></env:Envelope>'
            config = SignatureConfiguration(location=f"./{{{ENV}}}Header/{{{WSSE}}}Security/{{{SAML}}}Assertion/",
                                            expect_references=1, signature_methods=frozenset([ALG]),
                                            digest_algorithms=frozenset([DIGEST]))
            try:
                result = XMLVerifier().verify(envelope, x509_cert=cert, id_attribute="ID", expect_config=config)
            except InvalidDigest:
                if case != "changed":
                    raise
            else:
                require(case != "changed" and result.signed_xml.tag == assertion.tag and
                        result.signed_xml.get("ID") == assertion.get("ID"), "Wrong verification target")
        print(case, "digest rejected" if case == "changed" else "signature valid with own certificate",
              "in both namespace contexts")
    print({name: version(name) for name in ("signxml", "cryptography", "lxml")})


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--create", type=Path, help="Generate into a new directory with fresh ephemeral keys")
    options = parser.parse_args()
    if options.create:
        create(options.create)
    check(options.create or HERE / "fixtures")
