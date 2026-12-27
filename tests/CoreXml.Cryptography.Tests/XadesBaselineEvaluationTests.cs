using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using CoreXml;
using CoreXml.Cryptography;
using StxDomDocument = CoreXml.Dom.XmlDocument;
using StxElementView = CoreXml.Dom.XmlElementView;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

/// <summary>
/// Offline evaluation suite for P16.10 (#690): independently verifies a synthetic ETSI EN 319 132-1 V1.3.1
/// XAdES-B-B positive fixture (generated and cross-checked with offline Python signxml 5.4.0 XAdESSigner /
/// XAdESVerifier) and exercises the required 4-case negative rejection matrix without exposing a premature
/// public XAdES API or coupling ordinary SAML/SOAP signatures to XAdES.
/// </summary>
public sealed class XadesBaselineEvaluationTests : IDisposable
{
    private const string DsNs = "http://www.w3.org/2000/09/xmldsig#";
    private const string XadesNs = "http://uri.etsi.org/01903/v1.3.2#";
    private const string SignedPropertiesRefType = "http://uri.etsi.org/01903#SignedProperties";

    private readonly RSA _rsa;
    private readonly X509Certificate2 _cert;
    private readonly RSA _otherRsa;
    private readonly X509Certificate2 _otherCert;

    public XadesBaselineEvaluationTests()
    {
        (_rsa, _cert) = CreateSyntheticCert("CN=xades-signer.stx.invalid");
        (_otherRsa, _otherCert) = CreateSyntheticCert("CN=xades-other.stx.invalid");
    }

    public void Dispose()
    {
        _cert.Dispose();
        _rsa.Dispose();
        _otherCert.Dispose();
        _otherRsa.Dispose();
    }

    [XadesOracleFact]
    public void XadesBB_SyntheticPositiveFixture_AndFourCaseRejectionMatrix_VerifiedOffline()
    {
        string pythonExe = ResolvePythonOracle();
        byte[] payload = "<ClinicalDocument xmlns=\"urn:hl7-org:v3\" Id=\"doc-1\"><title>Synthetic XAdES-B-B Fixture</title></ClinicalDocument>"u8.ToArray();

        // 1. Generate synthetic XAdES-B-B signature offline with independent Python signxml 5.4.0 oracle
        //    and verify positive acceptance in BOTH Python XAdESVerifier and our STX B-B evaluator in one subprocess.
        (byte[] signedXades, bool pyOk, string pyStatus) = GenerateAndVerifyPositiveWithPythonXades(pythonExe, payload, _rsa, _cert);
        pyOk.ShouldBeTrue($"Python XAdESVerifier rejected valid fixture: {pyStatus}");
        pyStatus.ShouldBe("OK");

        XadesEvalResult positive = EvaluateXadesBB(signedXades, _cert);
        positive.IsValid.ShouldBeTrue(positive.FailureCode);
        positive.EvaluatedProfile.ShouldBe("XAdES-B-B");
        positive.HasVerifiedTimestamp.ShouldBeFalse(); // Claimed SigningTime is NEVER an independently verified TSA timestamp.
        string.IsNullOrWhiteSpace(positive.ClaimedSigningTime).ShouldBeFalse();

        // Prepare all 3 Python-verified rejection mutations and check them in one batched subprocess.
        string xmlText = Encoding.UTF8.GetString(signedXades);
        string alteredPropsXml = xmlText.Replace(positive.ClaimedSigningTime!, "2020-01-01T00:00:00+00:00", StringComparison.Ordinal);
        string.Equals(xmlText, alteredPropsXml, StringComparison.Ordinal).ShouldBeFalse();
        byte[] alteredPropsBytes = Encoding.UTF8.GetBytes(alteredPropsXml);

        string missingRefTypeXml = xmlText.Replace(SignedPropertiesRefType, "http://example.invalid/wrong-type", StringComparison.Ordinal);
        string.Equals(xmlText, missingRefTypeXml, StringComparison.Ordinal).ShouldBeFalse();
        byte[] missingRefTypeBytes = Encoding.UTF8.GetBytes(missingRefTypeXml);

        (bool Ok, string Status)[] pyNegResults = VerifyBatchWithPythonXadesVerifier(
            pythonExe,
            [
                (alteredPropsBytes, _cert),
                (signedXades, _otherCert),
                (missingRefTypeBytes, _cert),
            ]);

        // 2. Rejection Case 1: Altered SignedProperties (mutating claimed SigningTime breaks SignedProperties digest)
        (bool pyNeg1Ok, string pyNeg1Status) = pyNegResults[0];
        pyNeg1Ok.ShouldBeFalse();
        pyNeg1Status.ShouldBe("ERR:InvalidDigest");
        XadesEvalResult r1 = EvaluateXadesBB(alteredPropsBytes, _cert);
        r1.IsValid.ShouldBeFalse();
        r1.FailureCode.ShouldBe("XADES_SIGNED_PROPERTIES_DIGEST_MISMATCH");

        // 3. Rejection Case 2: Certificate mismatch (SigningCertificateV2 digest does not match trusted signer cert)
        (bool pyNeg2Ok, _) = pyNegResults[1];
        pyNeg2Ok.ShouldBeFalse();
        XadesEvalResult r2 = EvaluateXadesBB(signedXades, _otherCert);
        r2.IsValid.ShouldBeFalse();
        r2.FailureCode.ShouldBe("XADES_SIGNING_CERT_DIGEST_MISMATCH");

        // 4. Rejection Case 3: Missing SignedProperties reference (wrong Type or wrong QualifyingProperties Target)
        (bool pyNeg3aOk, _) = pyNegResults[2];
        pyNeg3aOk.ShouldBeFalse();
        XadesEvalResult r3a = EvaluateXadesBB(missingRefTypeBytes, _cert);
        r3a.IsValid.ShouldBeFalse();
        r3a.FailureCode.ShouldBe("XADES_MISSING_SIGNED_PROPERTIES_REFERENCE");

        string wrongTargetXml = xmlText.Replace($"Target=\"#{positive.SignatureId}\"", "Target=\"#WrongSignatureId\"", StringComparison.Ordinal);
        string.Equals(xmlText, wrongTargetXml, StringComparison.Ordinal).ShouldBeFalse();
        XadesEvalResult r3b = EvaluateXadesBB(Encoding.UTF8.GetBytes(wrongTargetXml), _cert);
        r3b.IsValid.ShouldBeFalse();
        r3b.FailureCode.ShouldBe("XADES_TARGET_BINDING_MISMATCH");

        // 5. Rejection Case 4: Assertion of unsupported timestamp evidence (B-T SignatureTimeStamp injected into unsigned properties)
        const string unsupportedTsSnippet =
            "<xades:UnsignedProperties><xades:UnsignedSignatureProperties>" +
            "<xades:SignatureTimeStamp><xades:EncapsulatedTimeStamp>AAAA</xades:EncapsulatedTimeStamp></xades:SignatureTimeStamp>" +
            "</xades:UnsignedSignatureProperties></xades:UnsignedProperties></xades:QualifyingProperties>";
        string withUnsupportedTsXml = xmlText.Replace("</xades:QualifyingProperties>", unsupportedTsSnippet, StringComparison.Ordinal);
        string.Equals(xmlText, withUnsupportedTsXml, StringComparison.Ordinal).ShouldBeFalse();
        XadesEvalResult r4 = EvaluateXadesBB(Encoding.UTF8.GetBytes(withUnsupportedTsXml), _cert);
        r4.IsValid.ShouldBeFalse();
        r4.FailureCode.ShouldBe("XADES_UNSUPPORTED_TIMESTAMP_EVIDENCE");
    }

    [Test]
    public void OrdinaryEnvelopedSignatures_RemainUsableWithoutXadesServices()
    {
        byte[] payload = "<Assertion xmlns=\"urn:oasis:names:tc:SAML:2.0:assertion\" ID=\"id-saml-1\"><Issuer>https://idp.stx.invalid</Issuer></Assertion>"u8.ToArray();
        XmlTargetSelector selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"),
            XmlIdAttributeRule.SamlId);

        byte[] signed = XmlEnvelopedSignature.Sign(
            payload,
            selector,
            XmlSigningCredentials.FromRsa(_rsa, _cert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });
        var trust = new PinnedCertificateTrustPolicy([_cert], requireDigitalSignatureKeyUsage: true);
        using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
            signed,
            selector,
            trust,
            new XmlVerificationOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });
        verified.TargetId.ShouldBe("id-saml-1");
        Encoding.UTF8.GetString(signed).ShouldNotContain("QualifyingProperties",Shouldly.Case.Sensitive);
    }

    private sealed record XadesEvalResult(
        bool IsValid,
        string FailureCode,
        string EvaluatedProfile,
        string? SignatureId,
        string? ClaimedSigningTime,
        bool HasVerifiedTimestamp);

    private static XadesEvalResult EvaluateXadesBB(byte[] signedXmlUtf8, X509Certificate2 trustedCert)
    {
        using StxDomDocument doc = StxDomDocument.Parse(signedXmlUtf8);
        StxElementView? sig = FindFirstDescendant(doc.RootElement, "Signature", DsNs);
        if (sig is null)
            return Fail("XADES_MISSING_SIGNATURE");

        string? sigId = sig.Value.GetAttribute("Id");
        if (string.IsNullOrEmpty(sigId))
            return Fail("XADES_MISSING_SIGNATURE_ID");

        StxElementView? qp = FindFirstDescendant(sig.Value, "QualifyingProperties", XadesNs);
        if (qp is null)
            return Fail("XADES_MISSING_QUALIFYING_PROPERTIES");

        string? qpTarget = qp.Value.GetAttribute("Target");
        if (!string.Equals(qpTarget, "#" + sigId, StringComparison.Ordinal))
            return Fail("XADES_TARGET_BINDING_MISMATCH");

        // Reject unsupported B-T / B-LT / B-LTA timestamp or unsigned preservation evidence when evaluating B-B.
        if (FindFirstDescendant(qp.Value, "SignatureTimeStamp", XadesNs) is not null
            || FindFirstDescendant(qp.Value, "ArchiveTimeStamp", XadesNs) is not null)
        {
            return Fail("XADES_UNSUPPORTED_TIMESTAMP_EVIDENCE");
        }

        StxElementView? signedProps = FindFirstDescendant(qp.Value, "SignedProperties", XadesNs);
        if (signedProps is null)
            return Fail("XADES_MISSING_SIGNED_PROPERTIES");

        string? signedPropsId = signedProps.Value.GetAttribute("Id");
        if (string.IsNullOrEmpty(signedPropsId))
            return Fail("XADES_MISSING_SIGNED_PROPERTIES_ID");

        StxElementView? signedInfo = FindFirstDescendant(sig.Value, "SignedInfo", DsNs);
        StxElementView? sigValue = FindFirstDescendant(sig.Value, "SignatureValue", DsNs);
        if (signedInfo is null || sigValue is null)
            return Fail("XADES_MISSING_SIGNED_INFO");

        // Verify a ds:Reference binds SignedProperties with exact ETSI Type="http://uri.etsi.org/01903#SignedProperties".
        StxElementView? signedPropsRef = null;
        foreach (StxElementView child in signedInfo.Value.EnumerateElements())
        {
            if (child.LocalNameEquals("Reference") && child.NamespaceUriEquals(DsNs)
                && string.Equals(child.GetAttribute("URI"), "#" + signedPropsId, StringComparison.Ordinal)
                && string.Equals(child.GetAttribute("Type"), SignedPropertiesRefType, StringComparison.Ordinal))
            {
                signedPropsRef = child;
                break;
            }
        }

        if (signedPropsRef is null)
            return Fail("XADES_MISSING_SIGNED_PROPERTIES_REFERENCE");

        // Verify SigningCertificateV2 (specifically V2, not legacy SigningCertificate) SHA-256 digest matches the trusted signer cert DER.
        StxElementView? signingCertV2 = FindFirstDescendant(signedProps.Value, "SigningCertificateV2", XadesNs);
        StxElementView? certDigestElem = signingCertV2 is null ? null : FindFirstDescendant(signingCertV2.Value, "CertDigest", XadesNs);
        StxElementView? certDigestAlgElem = certDigestElem is null ? null : FindFirstDescendant(certDigestElem.Value, "DigestMethod", DsNs);
        StxElementView? certDigestValElem = certDigestElem is null ? null : FindFirstDescendant(certDigestElem.Value, "DigestValue", DsNs);
        if (certDigestAlgElem is null || certDigestValElem is null)
            return Fail("XADES_MISSING_SIGNING_CERT_DIGEST");
        if (!string.Equals(certDigestAlgElem.Value.GetAttribute("Algorithm"), XmlSecurityAlgorithmUris.Sha256, StringComparison.Ordinal))
            return Fail("XADES_UNSUPPORTED_CERT_DIGEST_ALG");

        byte[] expectedCertHash = SHA256.HashData(trustedCert.RawData);
        byte[] claimedCertHash = Convert.FromBase64String(certDigestValElem.Value.GetInnerText().Trim());
        if (!CryptographicOperations.FixedTimeEquals(expectedCertHash, claimedCertHash))
            return Fail("XADES_SIGNING_CERT_DIGEST_MISMATCH");

        // Verify SignedProperties digest using the C14N algorithm declared on signedPropsRef's ds:Transforms (or SignedInfo fallback).
        StxElementView? refDigestElem = FindFirstDescendant(signedPropsRef.Value, "DigestValue", DsNs);
        if (refDigestElem is null)
            return Fail("XADES_MISSING_REFERENCE_DIGEST");

        byte[] expectedSpDigest = Convert.FromBase64String(refDigestElem.Value.GetInnerText().Trim());
        XmlTargetSelector spSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("SignedProperties", XadesNs),
            XmlIdAttributeRule.Id,
            expectedAncestorPath:
            [
                new XmlExpandedName(doc.RootElement.LocalName, doc.RootElement.NamespaceUri),
                new XmlExpandedName("Signature", DsNs),
                new XmlExpandedName("Object", DsNs),
                new XmlExpandedName("QualifyingProperties", XadesNs),
            ]);

        XmlCanonicalizationAlgorithm signedInfoC14n = ResolveSignedInfoC14nAlgorithm(signedInfo.Value);
        XmlCanonicalizationAlgorithm signedPropsC14n = ResolveReferenceC14nAlgorithm(signedPropsRef.Value, signedInfoC14n);
        byte[] actualSpDigest = Utf8Canonicalizer.ComputeDigest(
            signedXmlUtf8,
            XmlDigestAlgorithm.Sha256,
            new XmlCanonicalizationOptions
            {
                Algorithm = signedPropsC14n,
                TargetSelector = spSelector,
            });

        if (!CryptographicOperations.FixedTimeEquals(expectedSpDigest, actualSpDigest))
            return Fail("XADES_SIGNED_PROPERTIES_DIGEST_MISMATCH");

        // Verify RSA-SHA256 signature over canonical SignedInfo.
        byte[] canonicalSignedInfo = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            signedXmlUtf8,
            new XmlCanonicalizationOptions
            {
                Algorithm = signedInfoC14n,
                TargetSelector = XmlTargetSelector.ForElement(
                    new XmlExpandedName("SignedInfo", DsNs),
                    expectedAncestorPath:
                    [
                        new XmlExpandedName(doc.RootElement.LocalName, doc.RootElement.NamespaceUri),
                        new XmlExpandedName("Signature", DsNs),
                    ]),
            });

        byte[] sigBytes = Convert.FromBase64String(sigValue.Value.GetInnerText().Trim());
        using RSA? rsaPub = trustedCert.GetRSAPublicKey();
        if (rsaPub is null || !rsaPub.VerifyData(canonicalSignedInfo, sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            return Fail("XADES_SIGNATURE_VALUE_INVALID");

        StxElementView? signingTimeElem = FindFirstDescendant(signedProps.Value, "SigningTime", XadesNs);
        return new XadesEvalResult(
            IsValid: true,
            FailureCode: "XADES_BB_OK",
            EvaluatedProfile: "XAdES-B-B",
            SignatureId: sigId,
            ClaimedSigningTime: signingTimeElem?.GetInnerText().Trim(),
            HasVerifiedTimestamp: false);
    }

    private static XadesEvalResult Fail(string code) =>
        new(false, code, "XAdES-B-B", null, null, false);

    private static XmlCanonicalizationAlgorithm ResolveSignedInfoC14nAlgorithm(StxElementView signedInfo)
    {
        StxElementView? cm = FindFirstDescendant(signedInfo, "CanonicalizationMethod", DsNs);
        string? uri = cm?.GetAttribute("Algorithm");
        return XmlSecurityAlgorithmUris.TryParseCanonicalizationAlgorithm(uri, out XmlCanonicalizationAlgorithm alg)
            ? alg
            : XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments;
    }

    private static XmlCanonicalizationAlgorithm ResolveReferenceC14nAlgorithm(StxElementView reference, XmlCanonicalizationAlgorithm fallback)
    {
        StxElementView? transforms = FindFirstDescendant(reference, "Transforms", DsNs);
        if (transforms is not null)
        {
            foreach (StxElementView child in transforms.Value.EnumerateElements())
            {
                if (child.LocalNameEquals("Transform") && child.NamespaceUriEquals(DsNs))
                {
                    string? uri = child.GetAttribute("Algorithm");
                    if (XmlSecurityAlgorithmUris.TryParseCanonicalizationAlgorithm(uri, out XmlCanonicalizationAlgorithm alg))
                        return alg;
                }
            }
        }

        return fallback;
    }

    private static StxElementView? FindFirstDescendant(StxElementView root, string localName, string ns)
    {
        foreach (StxElementView child in root.EnumerateElements())
        {
            if (child.LocalNameEquals(localName) && child.NamespaceUriEquals(ns))
                return child;

            StxElementView? nested = FindFirstDescendant(child, localName, ns);
            if (nested is not null)
                return nested;
        }

        return null;
    }

    private static (RSA Key, X509Certificate2 Cert) CreateSyntheticCert(string subject)
    {
        var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return (rsa, cert);
    }

    private static readonly ConcurrentDictionary<string, bool> s_xadesModuleCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (string? Python, bool ExplicitlyConfigured)> s_xadesProbeCache = new(StringComparer.Ordinal);

    internal static string? TryProbePythonOracle(out bool explicitlyConfigured)
    {
        string configured = Environment.GetEnvironmentVariable("STX_SIGNXML_PYTHON") ?? string.Empty;
        (string? python, bool isExplicit) = s_xadesProbeCache.GetOrAdd(configured, static env =>
        {
            if (!string.IsNullOrWhiteSpace(env))
                return (HasSignXmlXades(env) ? env : null, true);

            const string defaultVenv = "/tmp/stx-p16-venv/bin/python";
            if (File.Exists(defaultVenv) && HasSignXmlXades(defaultVenv))
                return (defaultVenv, false);

            if (HasSignXmlXades("python3"))
                return ("python3", false);

            return (null, false);
        });
        explicitlyConfigured = isExplicit;
        return python;
    }

    private static bool HasSignXmlXades(string pythonExecutable) =>
        s_xadesModuleCache.GetOrAdd(pythonExecutable, static executable =>
        {
            try
            {
                (int code, _, _) = RunPython(executable, "import signxml.xades, lxml", string.Empty);
                return code == 0;
            }
            catch
            {
                return false;
            }
        });

    private static string ResolvePythonOracle()
    {
        string? python = TryProbePythonOracle(out bool explicitlyConfigured);
        if (python is not null)
            return python;

        throw new InvalidOperationException(explicitlyConfigured
            ? "STX_SIGNXML_PYTHON was set but could not import signxml.xades and lxml."
            : "Offline Python signxml.xades/lxml oracle not found.");
    }

    private static (byte[] SignedXml, bool Ok, string Status) GenerateAndVerifyPositiveWithPythonXades(
        string pythonExe,
        byte[] xmlPayload,
        RSA key,
        X509Certificate2 cert)
    {
        const string script = """
            import base64, json, sys
            from lxml import etree
            from signxml import CanonicalizationMethod
            from signxml.xades import XAdESSigner, XAdESVerifier, XAdESDataObjectFormat

            req = json.load(sys.stdin)
            payload = base64.b64decode(req["payload"])
            key_pem = base64.b64decode(req["key"])
            cert_pem = base64.b64decode(req["cert"])

            doc = etree.fromstring(payload)
            signer = XAdESSigner(
                c14n_algorithm=CanonicalizationMethod.CANONICAL_XML_1_0,
                data_object_format=XAdESDataObjectFormat(Description="Synthetic XAdES-B-B", MimeType="text/xml"),
            )
            signed = signer.sign(doc, key=key_pem, cert=cert_pem)
            signed_bytes = etree.tostring(signed)
            try:
                XAdESVerifier().verify(etree.fromstring(signed_bytes), x509_cert=cert_pem)
                ok, status = True, "OK"
            except Exception as exc:
                ok, status = False, "ERR:" + type(exc).__name__
            json.dump({"signed": base64.b64encode(signed_bytes).decode("ascii"), "ok": ok, "status": status}, sys.stdout)
            """;

        string stdin = JsonSerializer.Serialize(new
        {
            payload = Convert.ToBase64String(xmlPayload),
            key = Convert.ToBase64String(Encoding.UTF8.GetBytes(key.ExportPkcs8PrivateKeyPem())),
            cert = Convert.ToBase64String(Encoding.UTF8.GetBytes(cert.ExportCertificatePem())),
        });

        (int code, string stdout, string stderr) = RunPython(pythonExe, script, stdin);
        (code == 0).ShouldBeTrue($"Python XAdESSigner failed (exit {code}): {stderr}");
        using JsonDocument doc = JsonDocument.Parse(stdout);
        JsonElement root = doc.RootElement;
        return (
            Convert.FromBase64String(root.GetProperty("signed").GetString()!),
            root.GetProperty("ok").GetBoolean(),
            root.GetProperty("status").GetString()!);
    }

    private static (bool Ok, string Status)[] VerifyBatchWithPythonXadesVerifier(
        string pythonExe,
        (byte[] SignedXml, X509Certificate2 Cert)[] items)
    {
        const string script = """
            import base64, json, sys
            from lxml import etree
            from signxml.xades import XAdESVerifier

            req = json.load(sys.stdin)
            results = []
            for item in req:
                signed = base64.b64decode(item["signed"])
                cert_pem = base64.b64decode(item["cert"])
                try:
                    XAdESVerifier().verify(etree.fromstring(signed), x509_cert=cert_pem)
                    results.append({"ok": True, "status": "OK"})
                except Exception as exc:
                    results.append({"ok": False, "status": "ERR:" + type(exc).__name__})
            json.dump(results, sys.stdout)
            """;

        var payload = Array.ConvertAll(items, static item => new
        {
            signed = Convert.ToBase64String(item.SignedXml),
            cert = Convert.ToBase64String(Encoding.UTF8.GetBytes(item.Cert.ExportCertificatePem())),
        });

        (int code, string stdout, string stderr) = RunPython(pythonExe, script, JsonSerializer.Serialize(payload));
        (code == 0).ShouldBeTrue($"Python XAdESVerifier batch failed (exit {code}): {stderr}");
        using JsonDocument doc = JsonDocument.Parse(stdout);
        var results = new (bool Ok, string Status)[items.Length];
        int i = 0;
        foreach (JsonElement elem in doc.RootElement.EnumerateArray())
        {
            results[i++] = (elem.GetProperty("ok").GetBoolean(), elem.GetProperty("status").GetString()!);
        }
        i.ShouldBe(items.Length);
        return results;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPython(string pythonExe, string script, string stdin)
    {
        var psi = new ProcessStartInfo(pythonExe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(script);

        using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start python oracle.");
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        proc.StandardInput.Write(stdin);
        proc.StandardInput.Close();

        if (!proc.WaitForExit(30_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* best effort */ }
            throw new TimeoutException("Offline Python XAdES oracle timed out after 30 seconds.");
        }

        return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private sealed class XadesOracleFactAttribute : TestAttribute, IApplyToTest
    {
        private static readonly Lazy<(string? Python, bool ExplicitlyConfigured)> CachedProbe =
            new(() =>
            {
                string? py = TryProbePythonOracle(out bool explicitCfg);
                return (py, explicitCfg);
            });

        public new void ApplyToTest(Test test)
        {
            base.ApplyToTest(test);
            (string? python, bool explicitlyConfigured) = CachedProbe.Value;
            if (python is null && !explicitlyConfigured)
            {
                test.RunState = RunState.Ignored;
                test.Properties.Set(PropertyNames.SkipReason, "Offline Python signxml.xades/lxml oracle not available (set STX_SIGNXML_PYTHON to require).");
            }
        }
    }
}
