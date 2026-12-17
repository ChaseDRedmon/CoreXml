using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Xml;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;

namespace Xua;

internal sealed record Verified(string AssertionId, ClaimsPrincipal User);

/// <summary>Fixture-only verifier for one pinned issuer, subject profile and historical clock.</summary>
internal sealed class Receiver(X509Certificate2 trusted)
{
    internal const string Soap = "http://www.w3.org/2003/05/soap-envelope";
    internal const string Issuer = "https://issuer.example.invalid/xua";
    internal const string Audience = "https://service.example.invalid/xua";
    internal const int Maximum = 64 * 1024;
    private const string Ds = SignedXml.XmlDsigNamespaceUrl;
    private const string Saml = CarequalityNamespaces.Saml2;
    private static readonly DateTime Clock = new(2026, 4, 1, 12, 5, 0, DateTimeKind.Utc);

    internal Verified Verify(Stream message)
    {
        using var source = XmlReader.Create(message, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = Maximum,
        });
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        document.Load(source);
        var envelope = document.DocumentElement!;
        Require(string.Equals(envelope.LocalName, "Envelope", StringComparison.Ordinal) && string.Equals(envelope.NamespaceURI, Soap, StringComparison.Ordinal));
        XmlElement header = Only(document, envelope, "Header", Soap);
        _ = Only(document, envelope, "Body", Soap);
        var security = Only(document, header, "Security", CarequalityNamespaces.Wsse);
        Require(string.Equals(security.GetAttribute("mustUnderstand", Soap), "1", StringComparison.Ordinal) && !security.HasAttribute("role", Soap));
        var assertion = Only(document, security, "Assertion", Saml);
        var signature = Only(document, assertion, "Signature", Ds);
        string id = assertion.GetAttribute("ID");
        Require(id.Length > 1 && string.Equals(assertion.GetAttribute("Version"), "2.0", StringComparison.Ordinal));
        XmlConvert.VerifyNCName(id);
        // Bind the unique same-document reference to this exact header assertion.
        var signed = new SignedXml(document) { Resolver = XmlResolver.ThrowingResolver };
        Require(ReferenceEquals(signed.GetIdElement(document, id), assertion));
        var info = Only(document, signature, "SignedInfo", Ds);
        var reference = Only(document, info, "Reference", Ds);
        Require(string.Equals(reference.GetAttribute("URI"), "#" + id, StringComparison.Ordinal));
        Require(string.Equals(Only(document, info, "CanonicalizationMethod", Ds).GetAttribute("Algorithm"), SignedXml.XmlDsigExcC14NTransformUrl, StringComparison.Ordinal));
        Require(string.Equals(Only(document, info, "SignatureMethod", Ds).GetAttribute("Algorithm"), SignedXml.XmlDsigRSASHA256Url, StringComparison.Ordinal));
        Require(string.Equals(Only(document, reference, "DigestMethod", Ds).GetAttribute("Algorithm"), SignedXml.XmlDsigSHA256Url, StringComparison.Ordinal));
        var transforms = Only(document, reference, "Transforms", Ds).ChildNodes.OfType<XmlElement>().ToArray();
        Require(transforms.Length == 2 && transforms.All(t => string.Equals(t.NamespaceURI, Ds, StringComparison.Ordinal) && string.Equals(t.LocalName, "Transform", StringComparison.Ordinal) && !t.HasChildNodes));
        Require(string.Equals(transforms[0].GetAttribute("Algorithm"), SignedXml.XmlDsigEnvelopedSignatureTransformUrl, StringComparison.Ordinal) &&
            string.Equals(transforms[1].GetAttribute("Algorithm"), SignedXml.XmlDsigExcC14NTransformUrl, StringComparison.Ordinal));
        var key = Only(document, signature, "KeyInfo", Ds);
        var data = Only(document, key, "X509Data", Ds);
        var declared = Only(document, data, "X509Certificate", Ds);
        if (!CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(declared.InnerText), trusted.RawData))
            throw new Rejection("trust");

        signed.LoadXml(signature);
        if (!signed.CheckSignature(trusted, verifySignatureOnly: true))
            throw new Rejection("signature");

        // Both verifiers use the selected element in the original SOAP document.
        // No reserialization via a contract class and no use of claims before validation.
        var handler = new Saml2SecurityTokenHandler { MaximumTokenSizeInBytes = Maximum };
        var policy = new TokenValidationParameters
        {
            IssuerSigningKey = new X509SecurityKey(trusted),
            TryAllIssuerSigningKeys = false,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeyValidator = (signingKey, _, _) => signingKey is X509SecurityKey certificate &&
                certificate.Certificate.RawData.AsSpan().SequenceEqual(trusted.RawData) &&
                trusted.NotBefore.ToUniversalTime() <= Clock && Clock < trusted.NotAfter.ToUniversalTime(),
            RequireSignedTokens = true,
            ValidAlgorithms = [SignedXml.XmlDsigRSASHA256Url],
            ValidateIssuer = true,
            ValidIssuer = Issuer,
            ValidateAudience = true,
            ValidAudience = Audience,
            RequireAudience = true,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.Zero,
            LifetimeValidator = (starts, ends, _, _) => starts <= Clock && Clock < ends,
            AuthenticationType = "SyntheticXua",
        };
        using var tokenReader = new XmlNodeReader(assertion);
        tokenReader.MoveToContent();
        var claims = handler.ValidateToken(tokenReader, policy, out var validated);
        Require(validated is Saml2SecurityToken token && string.Equals(token.Id, id, StringComparison.Ordinal) && string.Equals(token.Issuer, Issuer, StringComparison.Ordinal) &&
            token.Assertion.Conditions?.AudienceRestrictions.Count == 1 &&
            token.Assertion.Conditions.NotBefore == token.Assertion.IssueInstant &&
            token.Assertion.Subject?.SubjectConfirmations.Count == 1 &&
            string.Equals(token.Assertion.Subject.SubjectConfirmations.Single().Method.AbsoluteUri, "urn:oasis:names:tc:SAML:2.0:cm:bearer", StringComparison.Ordinal) &&
            claims.Identity?.IsAuthenticated == true);
        return new Verified(id, claims);
    }

    private static XmlElement Only(XmlDocument doc, XmlElement parent, string name, string ns)
    {
        XmlNodeList nodes = doc.GetElementsByTagName(name, ns);
        if (nodes.Count != 1 || nodes[0] is not XmlElement element || !ReferenceEquals(element.ParentNode, parent))
            throw new Rejection("profile");
        return element;
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new Rejection("profile");
    }
}

internal sealed class Rejection(string reason) : Exception(reason);
