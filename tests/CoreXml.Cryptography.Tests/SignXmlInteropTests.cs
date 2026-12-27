using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using CoreXml;
using CoreXml.Cryptography;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

/// <summary>
/// Bidirectional XMLDSig 1.1 cross-signing and canonical-byte equivalence tests against
/// the independent Python SignXML + lxml stack.
/// </summary>
public sealed class SignXmlInteropTests : IDisposable
{
    private readonly RSA _rsa;
    private readonly X509Certificate2 _cert;
    private readonly string _certPem;
    private readonly string _keyPem;

    public SignXmlInteropTests()
    {
        _rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=interop.stx.invalid", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        _cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        _certPem = _cert.ExportCertificatePem();
        _keyPem = _rsa.ExportPkcs8PrivateKeyPem();
    }

    public void Dispose()
    {
        _cert.Dispose();
        _rsa.Dispose();
    }

    [SignXmlInteropFact]
    public void BidirectionalInterop_WholeDocument_TwoNamespaceContexts_Utf8AndUtf16_MatchesSignXmlAndLxmlC14n()
    {
        string python = ResolveSignXmlPython();

        string[] cases =
        [
            // Context 1: Default namespace + nested prefixed namespace + empty elements + whitespace-sensitive text + comments
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<!-- outer comment -->" +
            "<Invoice xmlns=\"urn:example:billing\" xmlns:ext=\"urn:example:ext\">" +
            "  <Line>  item &amp; tax\n  second line\t </Line>" +
            "  <Empty/>" +
            "  <ext:Meta xmlns=\"\">reset-default</ext:Meta>" +
            "</Invoice>",

            // Context 2: Prefixed root namespace + unused namespace + attributes + non-ASCII text
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<ord:Order xmlns:ord=\"urn:example:orders\" xmlns:unused=\"urn:example:unused\" code=\"A-1\" priority=\"high\">" +
            "  <ord:Buyer>Zoë &amp; 李</ord:Buyer>" +
            "  <ord:Zero></ord:Zero>" +
            "</ord:Order>",
        ];

        var trustPolicy = new PinnedCertificateTrustPolicy([_cert], requireDigitalSignatureKeyUsage: true);
        var credentials = XmlSigningCredentials.FromCertificate(_cert);

        var entries = new List<(byte[] DotnetSigned, byte[] WireInput)>(cases.Length * 2);
        var batchOps = new List<object>(cases.Length * 4);
        foreach (string xml in cases)
        {
            // Test both UTF-8 and UTF-16 LE source encodings in BOTH directions.
            byte[][] encodings =
            [
                Encoding.UTF8.GetBytes(xml),
                [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(xml.Replace("encoding=\"utf-8\"", "encoding=\"utf-16\"", StringComparison.Ordinal))],
            ];

            foreach (byte[] wireInput in encodings)
            {
                byte[] dotnetSigned = XmlEnvelopedSignature.Sign(wireInput, XmlTargetSelector.WholeDocument, credentials);
                entries.Add((dotnetSigned, wireInput));
                batchOps.Add(new
                {
                    op = "verify",
                    xml = Convert.ToBase64String(dotnetSigned),
                    cert = Convert.ToBase64String(Encoding.UTF8.GetBytes(_certPem)),
                    id = string.Empty,
                });
                batchOps.Add(new
                {
                    op = "sign",
                    xml = Convert.ToBase64String(wireInput),
                    key = Convert.ToBase64String(Encoding.UTF8.GetBytes(_keyPem)),
                    cert = Convert.ToBase64String(Encoding.UTF8.GetBytes(_certPem)),
                    id = string.Empty,
                });
            }
        }

        byte[][] batchResults = RunSignXmlBatch(python, batchOps);
        for (int i = 0; i < entries.Count; i++)
        {
            byte[] pythonVerifiedCanonical = batchResults[i * 2];
            byte[] pythonSigned = batchResults[i * 2 + 1];

            // Direction A: .NET signs -> Python SignXML verifies -> compare canonical bytes against lxml Exc-C14N
            using VerifiedXmlSelection dotnetVerifiedOwn = XmlEnvelopedSignature.Verify(entries[i].DotnetSigned, XmlTargetSelector.WholeDocument, trustPolicy);
            dotnetVerifiedOwn.ToUtf8Bytes().ShouldBe(pythonVerifiedCanonical);

            // Direction B: Python SignXML signs -> .NET verifies -> compare canonical bytes against lxml Exc-C14N
            using VerifiedXmlSelection dotnetVerifiedPython = XmlEnvelopedSignature.Verify(pythonSigned, XmlTargetSelector.WholeDocument, trustPolicy);
            dotnetVerifiedPython.ToUtf8Bytes().ShouldBe(pythonVerifiedCanonical);
        }
    }

    [SignXmlInteropFact]
    public void BidirectionalInterop_IdentifiedElement_InheritedNamespacesAndUntrustedSibling_MatchesSignXmlAndLxmlC14n()
    {
        string python = ResolveSignXmlPython();

        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<env:Envelope xmlns:env=\"urn:example:env\" xmlns:p=\"urn:example:outer\" xmlns:pay=\"urn:example:pay\" xmlns:unused=\"urn:example:unused\">" +
            "  <env:Header>" +
            "    <pay:Record Id=\"rec-99\" xmlns:p=\"urn:example:inner\">" +
            "      <p:Note>  exact text\n  line2  </p:Note>" +
            "      <pay:Empty/>" +
            "    </pay:Record>" +
            "  </env:Header>" +
            "  <env:Body><Untrusted>DO_NOT_TRUST</Untrusted></env:Body>" +
            "</env:Envelope>";

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Record", "urn:example:pay"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope", "urn:example:env"), new XmlExpandedName("Header", "urn:example:env")]);

        var trustPolicy = new PinnedCertificateTrustPolicy([_cert], requireDigitalSignatureKeyUsage: true);
        var credentials = XmlSigningCredentials.FromCertificate(_cert);

        byte[][] encodings =
        [
            Encoding.UTF8.GetBytes(xml),
            [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(xml.Replace("encoding=\"utf-8\"", "encoding=\"utf-16\"", StringComparison.Ordinal))],
        ];

        var dotnetSignedList = new List<byte[]>(encodings.Length);
        var batchOps = new List<object>(encodings.Length * 2);
        foreach (byte[] wireInput in encodings)
        {
            byte[] dotnetSigned = XmlEnvelopedSignature.Sign(wireInput, selector, credentials);
            dotnetSignedList.Add(dotnetSigned);
            batchOps.Add(new
            {
                op = "verify",
                xml = Convert.ToBase64String(dotnetSigned),
                cert = Convert.ToBase64String(Encoding.UTF8.GetBytes(_certPem)),
                id = "rec-99",
            });
            batchOps.Add(new
            {
                op = "sign",
                xml = Convert.ToBase64String(wireInput),
                key = Convert.ToBase64String(Encoding.UTF8.GetBytes(_keyPem)),
                cert = Convert.ToBase64String(Encoding.UTF8.GetBytes(_certPem)),
                id = "rec-99",
            });
        }

        byte[][] batchResults = RunSignXmlBatch(python, batchOps);
        for (int i = 0; i < dotnetSignedList.Count; i++)
        {
            byte[] pythonVerifiedCanonical = batchResults[i * 2];
            byte[] pythonSigned = batchResults[i * 2 + 1];

            // Direction A: .NET signs #rec-99 -> Python SignXML verifies -> canonical bytes match bit-for-bit
            using VerifiedXmlSelection dotnetVerifiedOwn = XmlEnvelopedSignature.Verify(dotnetSignedList[i], selector, trustPolicy);
            dotnetVerifiedOwn.TargetId.ShouldBe("rec-99");
            dotnetVerifiedOwn.ToUtf8Bytes().ShouldBe(pythonVerifiedCanonical);
            Encoding.UTF8.GetString(dotnetVerifiedOwn.ToUtf8Bytes()).ShouldNotContain("DO_NOT_TRUST",Shouldly.Case.Sensitive);

            // Direction B: Python SignXML signs #rec-99 -> .NET verifies -> canonical bytes match bit-for-bit
            using VerifiedXmlSelection dotnetVerifiedPython = XmlEnvelopedSignature.Verify(pythonSigned, selector, trustPolicy);
            dotnetVerifiedPython.TargetId.ShouldBe("rec-99");
            dotnetVerifiedPython.ToUtf8Bytes().ShouldBe(pythonVerifiedCanonical);
            Encoding.UTF8.GetString(dotnetVerifiedPython.ToUtf8Bytes()).ShouldNotContain("DO_NOT_TRUST",Shouldly.Case.Sensitive);
        }
    }

    private static readonly ConcurrentDictionary<string, bool> s_signXmlModuleCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (string? Python, bool ExplicitlyConfigured)> s_probeCache = new(StringComparer.Ordinal);

    internal static string? TryProbeSignXmlPython(out bool explicitlyConfigured)
    {
        string configured = Environment.GetEnvironmentVariable("STX_SIGNXML_PYTHON") ?? string.Empty;
        (string? python, bool isExplicit) = s_probeCache.GetOrAdd(configured, static env =>
        {
            if (!string.IsNullOrWhiteSpace(env))
                return (File.Exists(env) ? env : null, true);

            const string defaultVenv = "/tmp/stx-p16-venv/bin/python";
            if (File.Exists(defaultVenv) && HasSignXmlAndLxml(defaultVenv))
                return (defaultVenv, false);

            if (HasSignXmlAndLxml("python3"))
                return ("python3", false);

            return (null, false);
        });
        explicitlyConfigured = isExplicit;
        return python;
    }

    private static bool HasSignXmlAndLxml(string pythonExecutable) =>
        s_signXmlModuleCache.GetOrAdd(pythonExecutable, static executable =>
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = executable,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("import signxml, lxml");
                using Process? proc = Process.Start(psi);
                if (proc is null)
                    return false;
                if (!proc.WaitForExit(10_000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return false;
                }
                return proc.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        });

    private static string ResolveSignXmlPython()
    {
        string? python = TryProbeSignXmlPython(out bool explicitlyConfigured);
        if (python is not null)
            return python;

        string reason = explicitlyConfigured
            ? "STX_SIGNXML_PYTHON was set but does not point to an existing executable."
            : "Python SignXML/lxml runtime not found at /tmp/stx-p16-venv/bin/python or python3 on PATH.";
        throw new FileNotFoundException(reason);
    }

    private sealed class SignXmlInteropFactAttribute : TestAttribute, IApplyToTest
    {
        private static readonly Lazy<(string? Python, bool ExplicitlyConfigured)> CachedProbe = new(() =>
        {
            string? py = TryProbeSignXmlPython(out bool explicitEnv);
            return (py, explicitEnv);
        });

        public new void ApplyToTest(Test test)
        {
            base.ApplyToTest(test);
            (string? python, bool explicitlyConfigured) = CachedProbe.Value;
            // Fail closed when STX_SIGNXML_PYTHON is explicitly configured; skip cleanly only when unconfigured on a clean host.
            if (!explicitlyConfigured && python is null)
            {
                test.RunState = RunState.Ignored;
                test.Properties.Set(PropertyNames.SkipReason, "Python SignXML/lxml interop runtime not provisioned (set STX_SIGNXML_PYTHON to require).");
            }
        }
    }

    private static byte[][] RunSignXmlBatch(string python, List<object> operations)
    {
        const string script = """
import base64, json, sys
from lxml import etree
from signxml import XMLSigner, XMLVerifier, methods

ops = json.load(sys.stdin)
results = []
for item in ops:
    if item["op"] == "verify":
        raw = base64.b64decode(item["xml"])
        cert_pem = base64.b64decode(item["cert"])
        expected_id = item["id"]
        root = etree.fromstring(raw)
        verifier = XMLVerifier()
        result = verifier.verify(root, x509_cert=cert_pem, id_attribute="Id")
        signed_elem = result.signed_xml
        if expected_id:
            assert signed_elem.get("Id") == expected_id, f"Expected Id={expected_id}, got {signed_elem.get('Id')}"
        canonical = etree.tostring(signed_elem, method="c14n", exclusive=True, with_comments=False)
        results.append(base64.b64encode(canonical).decode("ascii"))
    elif item["op"] == "sign":
        raw = base64.b64decode(item["xml"])
        key_pem = base64.b64decode(item["key"])
        cert_pem = base64.b64decode(item["cert"])
        target_id = item["id"]
        is_utf16 = raw.startswith(b"\xff\xfe") or raw.startswith(b"\xfe\xff")
        root = etree.fromstring(raw)
        signer = XMLSigner(
            method=methods.enveloped,
            signature_algorithm="rsa-sha256",
            digest_algorithm="sha256",
            c14n_algorithm="http://www.w3.org/2001/10/xml-exc-c14n#",
        )
        if target_id:
            matches = root.xpath(f"//*[@Id='{target_id}']")
            assert len(matches) == 1
            target = matches[0]
            signed_target = signer.sign(target, key=key_pem, cert=cert_pem, reference_uri=f"#{target_id}", id_attribute="Id")
            parent = target.getparent()
            idx = list(parent).index(target)
            parent.remove(target)
            parent.insert(idx, signed_target)
            out_root = root
        else:
            out_root = signer.sign(root, key=key_pem, cert=cert_pem, reference_uri=None)
        if is_utf16:
            encoded = etree.tostring(out_root, encoding="utf-16", xml_declaration=True)
        else:
            encoded = etree.tostring(out_root, encoding="utf-8", xml_declaration=True)
        results.append(base64.b64encode(encoded).decode("ascii"))
    else:
        raise ValueError(f"Unknown op: {item['op']}")

json.dump(results, sys.stdout)
""";

        string output = RunPython(python, script, JsonSerializer.Serialize(operations));
        string[] encodedResults = JsonSerializer.Deserialize<string[]>(output)
            ?? throw new InvalidOperationException("Python SignXML batch returned null JSON.");
        encodedResults.Length.ShouldBe(operations.Count);
        return Array.ConvertAll(encodedResults, Convert.FromBase64String);
    }

    private static string RunPython(string python, string script, string stdinText)
    {
        var psi = new ProcessStartInfo
        {
            FileName = python,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(script);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Python interop process.");
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        proc.StandardInput.Write(stdinText);
        proc.StandardInput.Close();

        if (!proc.WaitForExit(30_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("Python SignXML interop timed out after 30 seconds.");
        }

        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"Python SignXML interop failed (exit {proc.ExitCode}): {stderr}");

        return stdout;
    }
}
