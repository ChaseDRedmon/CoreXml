using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using CoreXml.Cryptography;
using CoreXml.Dom;

namespace CoreXml.Saml2;

/// <summary>
/// Bounded, NativeAOT-compatible OASIS SAML 2.0 protocol serializer and reader built directly on
/// <see cref="Utf8XmlWriter"/> and <see cref="Utf8XmlReader"/>.
/// Preserves exact text whitespace and rejects XML comments/PIs inside identifier elements fail-closed.
/// </summary>
public static class Saml2ProtocolSerializer
{
    private const string DateTimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    /// <summary>Serializes a <see cref="Saml2AuthnRequest"/> to UTF-8 XML bytes.</summary>
    public static byte[] WriteAuthnRequest(Saml2AuthnRequest request, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var buffer = new XmlPooledBufferWriter(1024);
        WriteAuthnRequest(buffer, request, limits);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes a <see cref="Saml2AuthnRequest"/> as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void WriteAuthnRequest(IBufferWriter<byte> destination, Saml2AuthnRequest request, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(request);
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        using var writer = new Utf8XmlWriter(destination, Saml2XmlScanner.CreateWriterOptions(effective));
        writer.StartElement("samlp:AuthnRequest");
        writer.Attribute("xmlns:samlp", Saml2Constants.ProtocolNamespace);
        writer.Attribute("xmlns:saml", Saml2Constants.AssertionNamespace);
        writer.Attribute("ID", request.Id);
        writer.Attribute("Version", request.Version);
        writer.Attribute("IssueInstant", FormatInstant(request.IssueInstant));
        if (request.Destination is not null)
            writer.Attribute("Destination", request.Destination);
        if (request.AssertionConsumerServiceUrl is not null)
            writer.Attribute("AssertionConsumerServiceURL", request.AssertionConsumerServiceUrl);
        if (request.ProtocolBinding is not null)
            writer.Attribute("ProtocolBinding", request.ProtocolBinding);
        if (request.ForceAuthn.HasValue)
            writer.Attribute("ForceAuthn", request.ForceAuthn.Value ? "true" : "false");
        if (request.IsPassive.HasValue)
            writer.Attribute("IsPassive", request.IsPassive.Value ? "true" : "false");

        WriteIssuer(writer, request.Issuer);

        if (request.NameIdPolicyFormat is not null || request.NameIdPolicyAllowCreate.HasValue)
        {
            writer.StartElement("samlp:NameIDPolicy");
            if (request.NameIdPolicyFormat is not null)
                writer.Attribute("Format", request.NameIdPolicyFormat);
            if (request.NameIdPolicyAllowCreate.HasValue)
                writer.Attribute("AllowCreate", request.NameIdPolicyAllowCreate.Value ? "true" : "false");
            writer.EndElement();
        }

        writer.EndElement();
        writer.Complete();
    }

    /// <summary>Serializes a <see cref="Saml2Response"/> to UTF-8 XML bytes.</summary>
    public static byte[] WriteResponse(Saml2Response response, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        using var buffer = new XmlPooledBufferWriter(2048);
        WriteResponse(buffer, response, limits);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes a <see cref="Saml2Response"/> as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void WriteResponse(IBufferWriter<byte> destination, Saml2Response response, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(response);
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        using var writer = new Utf8XmlWriter(destination, Saml2XmlScanner.CreateWriterOptions(effective));
        writer.StartElement("samlp:Response");
        writer.Attribute("xmlns:samlp", Saml2Constants.ProtocolNamespace);
        writer.Attribute("xmlns:saml", Saml2Constants.AssertionNamespace);
        writer.Attribute("ID", response.Id);
        writer.Attribute("Version", response.Version);
        writer.Attribute("IssueInstant", FormatInstant(response.IssueInstant));
        if (response.Destination is not null)
            writer.Attribute("Destination", response.Destination);
        if (response.InResponseTo is not null)
            writer.Attribute("InResponseTo", response.InResponseTo);

        if (response.Issuer is not null)
            WriteIssuer(writer, response.Issuer);

        WriteStatus(writer, response.Status);

        if (response.Assertions is not null)
        {
            foreach (Saml2Assertion assertion in response.Assertions)
                WriteAssertionCore(writer, assertion, declareNamespaces: false);
        }

        writer.EndElement();
        writer.Complete();
    }

    /// <summary>Serializes a <see cref="Saml2LogoutRequest"/> to UTF-8 XML bytes.</summary>
    public static byte[] WriteLogoutRequest(Saml2LogoutRequest request, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var buffer = new XmlPooledBufferWriter(1024);
        WriteLogoutRequest(buffer, request, limits);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes a <see cref="Saml2LogoutRequest"/> as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void WriteLogoutRequest(IBufferWriter<byte> destination, Saml2LogoutRequest request, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(request);
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        using var writer = new Utf8XmlWriter(destination, Saml2XmlScanner.CreateWriterOptions(effective));
        writer.StartElement("samlp:LogoutRequest");
        writer.Attribute("xmlns:samlp", Saml2Constants.ProtocolNamespace);
        writer.Attribute("xmlns:saml", Saml2Constants.AssertionNamespace);
        writer.Attribute("ID", request.Id);
        writer.Attribute("Version", request.Version);
        writer.Attribute("IssueInstant", FormatInstant(request.IssueInstant));
        if (request.Destination is not null)
            writer.Attribute("Destination", request.Destination);
        if (request.Reason is not null)
            writer.Attribute("Reason", request.Reason);
        if (request.NotOnOrAfter.HasValue)
            writer.Attribute("NotOnOrAfter", FormatInstant(request.NotOnOrAfter.Value));

        WriteIssuer(writer, request.Issuer);
        WriteNameId(writer, request.NameId);

        if (request.SessionIndex is not null)
        {
            writer.StartElement("samlp:SessionIndex");
            writer.Text(request.SessionIndex);
            writer.EndElement();
        }

        writer.EndElement();
        writer.Complete();
    }

    /// <summary>Serializes a <see cref="Saml2LogoutResponse"/> to UTF-8 XML bytes.</summary>
    public static byte[] WriteLogoutResponse(Saml2LogoutResponse response, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        using var buffer = new XmlPooledBufferWriter(1024);
        WriteLogoutResponse(buffer, response, limits);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes a <see cref="Saml2LogoutResponse"/> as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void WriteLogoutResponse(IBufferWriter<byte> destination, Saml2LogoutResponse response, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(response);
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        using var writer = new Utf8XmlWriter(destination, Saml2XmlScanner.CreateWriterOptions(effective));
        writer.StartElement("samlp:LogoutResponse");
        writer.Attribute("xmlns:samlp", Saml2Constants.ProtocolNamespace);
        writer.Attribute("xmlns:saml", Saml2Constants.AssertionNamespace);
        writer.Attribute("ID", response.Id);
        writer.Attribute("Version", response.Version);
        writer.Attribute("IssueInstant", FormatInstant(response.IssueInstant));
        if (response.Destination is not null)
            writer.Attribute("Destination", response.Destination);
        if (response.InResponseTo is not null)
            writer.Attribute("InResponseTo", response.InResponseTo);

        if (response.Issuer is not null)
            WriteIssuer(writer, response.Issuer);

        WriteStatus(writer, response.Status);

        writer.EndElement();
        writer.Complete();
    }

    /// <summary>Serializes a standalone <see cref="Saml2Assertion"/> to UTF-8 XML bytes.</summary>
    public static byte[] WriteAssertion(Saml2Assertion assertion, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(assertion);
        using var buffer = new XmlPooledBufferWriter(1536);
        WriteAssertion(buffer, assertion, limits);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes a standalone <see cref="Saml2Assertion"/> as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void WriteAssertion(IBufferWriter<byte> destination, Saml2Assertion assertion, Saml2Limits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(assertion);
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        using var writer = new Utf8XmlWriter(destination, Saml2XmlScanner.CreateWriterOptions(effective));
        WriteAssertionCore(writer, assertion, declareNamespaces: true);
        writer.Complete();
    }

    /// <summary>Parses a <see cref="Saml2AuthnRequest"/> with strict comment/PI-injection and duplicate-ID enforcement.</summary>
    public static Saml2AuthnRequest ReadAuthnRequest(ReadOnlySpan<byte> utf8Xml, Saml2Limits? limits = null)
    {
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        _ = Saml2XmlScanner.InspectWireSafety(utf8Xml, effective);
        using XmlDocument doc = ParseStrictDocument(utf8Xml, effective);
        XmlElementView root = doc.RootElement;
        ExpectElement(root, Saml2Constants.ProtocolNamespace, "AuthnRequest");
        return ParseAuthnRequest(root);
    }

    /// <summary>Parses a <see cref="Saml2Response"/> with strict comment/PI-injection and duplicate-ID enforcement.</summary>
    public static Saml2Response ReadResponse(ReadOnlySpan<byte> utf8Xml, Saml2Limits? limits = null)
    {
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        _ = Saml2XmlScanner.InspectWireSafety(utf8Xml, effective);
        using XmlDocument doc = ParseStrictDocument(utf8Xml, effective);
        XmlElementView root = doc.RootElement;
        ExpectElement(root, Saml2Constants.ProtocolNamespace, "Response");
        return ParseResponse(root, effective);
    }

    /// <summary>Parses a <see cref="Saml2LogoutRequest"/> with strict comment/PI-injection and duplicate-ID enforcement.</summary>
    public static Saml2LogoutRequest ReadLogoutRequest(ReadOnlySpan<byte> utf8Xml, Saml2Limits? limits = null)
    {
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        _ = Saml2XmlScanner.InspectWireSafety(utf8Xml, effective);
        using XmlDocument doc = ParseStrictDocument(utf8Xml, effective);
        XmlElementView root = doc.RootElement;
        ExpectElement(root, Saml2Constants.ProtocolNamespace, "LogoutRequest");
        return ParseLogoutRequest(root);
    }

    /// <summary>Parses a <see cref="Saml2LogoutResponse"/> with strict comment/PI-injection and duplicate-ID enforcement.</summary>
    public static Saml2LogoutResponse ReadLogoutResponse(ReadOnlySpan<byte> utf8Xml, Saml2Limits? limits = null)
    {
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        _ = Saml2XmlScanner.InspectWireSafety(utf8Xml, effective);
        using XmlDocument doc = ParseStrictDocument(utf8Xml, effective);
        XmlElementView root = doc.RootElement;
        ExpectElement(root, Saml2Constants.ProtocolNamespace, "LogoutResponse");
        return ParseLogoutResponse(root);
    }

    /// <summary>Parses a <see cref="Saml2Assertion"/> with strict comment/PI-injection and duplicate-ID enforcement.</summary>
    public static Saml2Assertion ReadAssertion(ReadOnlySpan<byte> utf8Xml, Saml2Limits? limits = null)
    {
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        _ = Saml2XmlScanner.InspectWireSafety(utf8Xml, effective);
        using XmlDocument doc = ParseStrictDocument(utf8Xml, effective);
        XmlElementView root = doc.RootElement;
        ExpectElement(root, Saml2Constants.AssertionNamespace, "Assertion");
        return ParseAssertion(root, effective);
    }

    internal static XmlDocument ParseStrictDocument(ReadOnlySpan<byte> utf8Xml, Saml2Limits limits)
    {
        utf8Xml = Saml2XmlScanner.StripSingleUtf8Bom(utf8Xml);
        try
        {
            return XmlDocument.Parse(utf8Xml, new XmlDocumentOptions
            {
                MaxDocumentBytes = limits.MaxXmlBytes,
                ReaderOptions = Saml2XmlScanner.CreateStrictReaderOptions(limits),
            });
        }
        catch (XmlProcessingException ex)
        {
            throw Saml2Exception.FromXmlProcessing(ex);
        }
    }

    internal static Saml2AuthnRequest ParseAuthnRequest(XmlElementView root)
    {
        string id = RequireAttr(root, "ID");
        string version = GetAttr(root, "Version") ?? "2.0";
        if (!string.Equals(version, "2.0", StringComparison.Ordinal))
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_UNSUPPORTED_VERSION");
        DateTimeOffset issueInstant = ParseInstant(RequireAttr(root, "IssueInstant"));
        Saml2Issuer? issuer = null;
        bool seenNameIdPolicy = false;
        string? nameIdPolicyFormat = null;
        bool? nameIdPolicyAllowCreate = null;

        foreach (XmlElementView child in root.Elements())
        {
            if (IsElement(child, Saml2Constants.AssertionNamespace, "Issuer"))
            {
                EnsureUnique(issuer is not null);
                issuer = ParseIssuer(child);
            }
            else if (IsElement(child, Saml2Constants.ProtocolNamespace, "NameIDPolicy"))
            {
                EnsureUnique(seenNameIdPolicy);
                seenNameIdPolicy = true;
                nameIdPolicyFormat = GetAttr(child, "Format");
                nameIdPolicyAllowCreate = ParseOptionalBool(GetAttr(child, "AllowCreate"));
            }
        }

        if (issuer is null)
            throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ISSUER");

        return new Saml2AuthnRequest(
            id,
            issueInstant,
            issuer,
            Destination: GetAttr(root, "Destination"),
            AssertionConsumerServiceUrl: GetAttr(root, "AssertionConsumerServiceURL"),
            ProtocolBinding: GetAttr(root, "ProtocolBinding"),
            ForceAuthn: ParseOptionalBool(GetAttr(root, "ForceAuthn")),
            IsPassive: ParseOptionalBool(GetAttr(root, "IsPassive")),
            NameIdPolicyFormat: nameIdPolicyFormat,
            NameIdPolicyAllowCreate: nameIdPolicyAllowCreate,
            Version: version);
    }

    internal static Saml2Response ParseResponse(XmlElementView root, Saml2Limits limits)
    {
        string id = RequireAttr(root, "ID");
        string version = GetAttr(root, "Version") ?? "2.0";
        if (!string.Equals(version, "2.0", StringComparison.Ordinal))
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_UNSUPPORTED_VERSION");
        DateTimeOffset issueInstant = ParseInstant(RequireAttr(root, "IssueInstant"));
        Saml2Issuer? issuer = null;
        Saml2Status? status = null;
        List<Saml2Assertion>? assertions = null;

        foreach (XmlElementView child in root.Elements())
        {
            if (IsElement(child, Saml2Constants.AssertionNamespace, "Issuer"))
            {
                EnsureUnique(issuer is not null);
                issuer = ParseIssuer(child);
            }
            else if (IsElement(child, Saml2Constants.ProtocolNamespace, "Status"))
            {
                EnsureUnique(status is not null);
                status = ParseStatus(child);
            }
            else if (IsElement(child, Saml2Constants.AssertionNamespace, "Assertion"))
            {
                assertions ??= [];
                assertions.Add(ParseAssertion(child, limits));
            }
        }

        if (status is null)
            throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_STATUS");

        return new Saml2Response(
            id,
            issueInstant,
            status,
            issuer,
            Destination: GetAttr(root, "Destination"),
            InResponseTo: GetAttr(root, "InResponseTo"),
            Assertions: assertions,
            Version: version);
    }

    internal static Saml2LogoutRequest ParseLogoutRequest(XmlElementView root)
    {
        string id = RequireAttr(root, "ID");
        string version = GetAttr(root, "Version") ?? "2.0";
        if (!string.Equals(version, "2.0", StringComparison.Ordinal))
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_UNSUPPORTED_VERSION");
        DateTimeOffset issueInstant = ParseInstant(RequireAttr(root, "IssueInstant"));
        Saml2Issuer? issuer = null;
        Saml2NameId? nameId = null;
        string? sessionIndex = null;

        foreach (XmlElementView child in root.Elements())
        {
            if (IsElement(child, Saml2Constants.AssertionNamespace, "Issuer"))
            {
                EnsureUnique(issuer is not null);
                issuer = ParseIssuer(child);
            }
            else if (IsElement(child, Saml2Constants.AssertionNamespace, "NameID"))
            {
                EnsureUnique(nameId is not null);
                nameId = ParseNameId(child);
            }
            else if (IsElement(child, Saml2Constants.ProtocolNamespace, "SessionIndex"))
            {
                EnsureUnique(sessionIndex is not null);
                sessionIndex = child.GetInnerText();
            }
        }

        if (issuer is null)
            throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ISSUER");
        if (nameId is null)
            throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_NAMEID");

        return new Saml2LogoutRequest(
            id,
            issueInstant,
            issuer,
            nameId,
            Destination: GetAttr(root, "Destination"),
            Reason: GetAttr(root, "Reason"),
            NotOnOrAfter: ParseOptionalInstant(GetAttr(root, "NotOnOrAfter")),
            SessionIndex: sessionIndex,
            Version: version);
    }

    internal static Saml2LogoutResponse ParseLogoutResponse(XmlElementView root)
    {
        string id = RequireAttr(root, "ID");
        string version = GetAttr(root, "Version") ?? "2.0";
        if (!string.Equals(version, "2.0", StringComparison.Ordinal))
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_UNSUPPORTED_VERSION");
        DateTimeOffset issueInstant = ParseInstant(RequireAttr(root, "IssueInstant"));
        Saml2Issuer? issuer = null;
        Saml2Status? status = null;

        foreach (XmlElementView child in root.Elements())
        {
            if (IsElement(child, Saml2Constants.AssertionNamespace, "Issuer"))
            {
                EnsureUnique(issuer is not null);
                issuer = ParseIssuer(child);
            }
            else if (IsElement(child, Saml2Constants.ProtocolNamespace, "Status"))
            {
                EnsureUnique(status is not null);
                status = ParseStatus(child);
            }
        }

        if (status is null)
            throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_STATUS");

        return new Saml2LogoutResponse(
            id,
            issueInstant,
            status,
            issuer,
            Destination: GetAttr(root, "Destination"),
            InResponseTo: GetAttr(root, "InResponseTo"),
            Version: version);
    }

    internal static Saml2Assertion ParseAssertion(XmlElementView elem, Saml2Limits limits)
    {
        string id = RequireAttr(elem, "ID");
        string version = GetAttr(elem, "Version") ?? "2.0";
        if (!string.Equals(version, "2.0", StringComparison.Ordinal))
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_UNSUPPORTED_VERSION");
        DateTimeOffset issueInstant = ParseInstant(RequireAttr(elem, "IssueInstant"));
        Saml2Issuer? issuer = null;
        Saml2Subject? subject = null;
        Saml2Conditions? conditions = null;
        List<Saml2AuthnStatement>? authnStatements = null;
        List<Saml2AttributeStatement>? attributeStatements = null;

        foreach (XmlElementView child in elem.Elements())
        {
            if (IsElement(child, Saml2Constants.AssertionNamespace, "Issuer"))
            {
                EnsureUnique(issuer is not null);
                issuer = ParseIssuer(child);
            }
            else if (IsElement(child, Saml2Constants.AssertionNamespace, "Subject"))
            {
                EnsureUnique(subject is not null);
                subject = ParseSubject(child);
            }
            else if (IsElement(child, Saml2Constants.AssertionNamespace, "Conditions"))
            {
                EnsureUnique(conditions is not null);
                conditions = ParseConditions(child);
            }
            else if (IsElement(child, Saml2Constants.AssertionNamespace, "AuthnStatement"))
            {
                authnStatements ??= [];
                authnStatements.Add(ParseAuthnStatement(child));
            }
            else if (IsElement(child, Saml2Constants.AssertionNamespace, "AttributeStatement"))
            {
                attributeStatements ??= [];
                attributeStatements.Add(ParseAttributeStatement(child, limits));
            }
        }

        if (issuer is null)
            throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ISSUER");

        return new Saml2Assertion(id, issueInstant, issuer, subject, conditions, authnStatements, attributeStatements, version);
    }

    private static void WriteAssertionCore(Utf8XmlWriter writer, Saml2Assertion assertion, bool declareNamespaces)
    {
        writer.StartElement("saml:Assertion");
        if (declareNamespaces)
            writer.Attribute("xmlns:saml", Saml2Constants.AssertionNamespace);
        writer.Attribute("ID", assertion.Id);
        writer.Attribute("Version", assertion.Version);
        writer.Attribute("IssueInstant", FormatInstant(assertion.IssueInstant));

        WriteIssuer(writer, assertion.Issuer);

        if (assertion.Subject is { } subject)
        {
            writer.StartElement("saml:Subject");
            if (subject.NameId is not null)
                WriteNameId(writer, subject.NameId);
            foreach (Saml2SubjectConfirmation sc in subject.Confirmations)
            {
                writer.StartElement("saml:SubjectConfirmation");
                writer.Attribute("Method", sc.Method);
                if (sc.ConfirmationData is { } scd)
                {
                    writer.StartElement("saml:SubjectConfirmationData");
                    if (scd.NotBefore.HasValue)
                        writer.Attribute("NotBefore", FormatInstant(scd.NotBefore.Value));
                    if (scd.NotOnOrAfter.HasValue)
                        writer.Attribute("NotOnOrAfter", FormatInstant(scd.NotOnOrAfter.Value));
                    if (scd.Recipient is not null)
                        writer.Attribute("Recipient", scd.Recipient);
                    if (scd.InResponseTo is not null)
                        writer.Attribute("InResponseTo", scd.InResponseTo);
                    if (scd.Address is not null)
                        writer.Attribute("Address", scd.Address);
                    writer.EndElement();
                }
                writer.EndElement();
            }
            writer.EndElement();
        }

        if (assertion.Conditions is { } conditions)
        {
            writer.StartElement("saml:Conditions");
            if (conditions.NotBefore.HasValue)
                writer.Attribute("NotBefore", FormatInstant(conditions.NotBefore.Value));
            if (conditions.NotOnOrAfter.HasValue)
                writer.Attribute("NotOnOrAfter", FormatInstant(conditions.NotOnOrAfter.Value));
            if (conditions.AudienceRestrictions is not null)
            {
                foreach (Saml2AudienceRestriction ar in conditions.AudienceRestrictions)
                {
                    writer.StartElement("saml:AudienceRestriction");
                    foreach (string audience in ar.Audiences)
                    {
                        writer.StartElement("saml:Audience");
                        writer.Text(audience);
                        writer.EndElement();
                    }
                    writer.EndElement();
                }
            }
            writer.EndElement();
        }

        if (assertion.AuthnStatements is not null)
        {
            foreach (Saml2AuthnStatement authn in assertion.AuthnStatements)
            {
                writer.StartElement("saml:AuthnStatement");
                writer.Attribute("AuthnInstant", FormatInstant(authn.AuthnInstant));
                if (authn.SessionIndex is not null)
                    writer.Attribute("SessionIndex", authn.SessionIndex);
                if (authn.SessionNotOnOrAfter.HasValue)
                    writer.Attribute("SessionNotOnOrAfter", FormatInstant(authn.SessionNotOnOrAfter.Value));
                writer.StartElement("saml:AuthnContext");
                if (authn.AuthnContext.AuthnContextClassRef is not null)
                {
                    writer.StartElement("saml:AuthnContextClassRef");
                    writer.Text(authn.AuthnContext.AuthnContextClassRef);
                    writer.EndElement();
                }
                if (authn.AuthnContext.AuthnContextDeclRef is not null)
                {
                    writer.StartElement("saml:AuthnContextDeclRef");
                    writer.Text(authn.AuthnContext.AuthnContextDeclRef);
                    writer.EndElement();
                }
                writer.EndElement();
                writer.EndElement();
            }
        }

        if (assertion.AttributeStatements is not null)
        {
            foreach (Saml2AttributeStatement stmt in assertion.AttributeStatements)
            {
                writer.StartElement("saml:AttributeStatement");
                foreach (Saml2Attribute attr in stmt.Attributes)
                {
                    writer.StartElement("saml:Attribute");
                    writer.Attribute("Name", attr.Name);
                    if (attr.NameFormat is not null)
                        writer.Attribute("NameFormat", attr.NameFormat);
                    if (attr.FriendlyName is not null)
                        writer.Attribute("FriendlyName", attr.FriendlyName);
                    foreach (string val in attr.Values)
                    {
                        writer.StartElement("saml:AttributeValue");
                        writer.Text(val);
                        writer.EndElement();
                    }
                    writer.EndElement();
                }
                writer.EndElement();
            }
        }

        writer.EndElement();
    }

    private static void WriteIssuer(Utf8XmlWriter writer, Saml2Issuer issuer)
    {
        writer.StartElement("saml:Issuer");
        if (issuer.Format is not null)
            writer.Attribute("Format", issuer.Format);
        writer.Text(issuer.Value);
        writer.EndElement();
    }

    private static void WriteNameId(Utf8XmlWriter writer, Saml2NameId nameId)
    {
        writer.StartElement("saml:NameID");
        if (nameId.Format is not null)
            writer.Attribute("Format", nameId.Format);
        if (nameId.NameQualifier is not null)
            writer.Attribute("NameQualifier", nameId.NameQualifier);
        if (nameId.SpNameQualifier is not null)
            writer.Attribute("SPNameQualifier", nameId.SpNameQualifier);
        writer.Text(nameId.Value);
        writer.EndElement();
    }

    private static void WriteStatus(Utf8XmlWriter writer, Saml2Status status)
    {
        writer.StartElement("samlp:Status");
        WriteStatusCode(writer, status.StatusCode);
        if (status.StatusMessage is not null)
        {
            writer.StartElement("samlp:StatusMessage");
            writer.Text(status.StatusMessage);
            writer.EndElement();
        }
        writer.EndElement();
    }

    private static void WriteStatusCode(Utf8XmlWriter writer, Saml2StatusCode code)
    {
        writer.StartElement("samlp:StatusCode");
        writer.Attribute("Value", code.Value);
        if (code.SubCode is not null)
            WriteStatusCode(writer, code.SubCode);
        writer.EndElement();
    }

    private static Saml2Issuer ParseIssuer(XmlElementView elem) =>
        new(elem.GetInnerText(), GetAttr(elem, "Format"));

    private static Saml2NameId ParseNameId(XmlElementView elem) =>
        new(
            elem.GetInnerText(),
            GetAttr(elem, "Format"),
            GetAttr(elem, "NameQualifier"),
            GetAttr(elem, "SPNameQualifier"));

    private static Saml2Subject ParseSubject(XmlElementView elem)
    {
        Saml2NameId? nameId = null;
        var confirmations = new List<Saml2SubjectConfirmation>();
        foreach (XmlElementView child in elem.Elements())
        {
            if (IsElement(child, Saml2Constants.AssertionNamespace, "NameID"))
            {
                EnsureUnique(nameId is not null);
                nameId = ParseNameId(child);
            }
            else if (IsElement(child, Saml2Constants.AssertionNamespace, "SubjectConfirmation"))
            {
                string method = RequireAttr(child, "Method");
                Saml2SubjectConfirmationData? data = null;
                foreach (XmlElementView scChild in child.Elements())
                {
                    if (IsElement(scChild, Saml2Constants.AssertionNamespace, "SubjectConfirmationData"))
                    {
                        EnsureUnique(data is not null);
                        data = new Saml2SubjectConfirmationData(
                            NotBefore: ParseOptionalInstant(GetAttr(scChild, "NotBefore")),
                            NotOnOrAfter: ParseOptionalInstant(GetAttr(scChild, "NotOnOrAfter")),
                            Recipient: GetAttr(scChild, "Recipient"),
                            InResponseTo: GetAttr(scChild, "InResponseTo"),
                            Address: GetAttr(scChild, "Address"));
                    }
                }
                confirmations.Add(new Saml2SubjectConfirmation(method, data));
            }
        }
        return new Saml2Subject(nameId, confirmations);
    }

    private static Saml2Conditions ParseConditions(XmlElementView elem)
    {
        List<Saml2AudienceRestriction>? restrictions = null;
        foreach (XmlElementView child in elem.Elements())
        {
            if (IsElement(child, Saml2Constants.AssertionNamespace, "AudienceRestriction"))
            {
                var audiences = new List<string>();
                foreach (XmlElementView aud in child.Elements())
                {
                    if (IsElement(aud, Saml2Constants.AssertionNamespace, "Audience"))
                        audiences.Add(aud.GetInnerText());
                }
                restrictions ??= [];
                restrictions.Add(new Saml2AudienceRestriction(audiences));
            }
        }

        return new Saml2Conditions(
            ParseOptionalInstant(GetAttr(elem, "NotBefore")),
            ParseOptionalInstant(GetAttr(elem, "NotOnOrAfter")),
            restrictions);
    }

    private static Saml2AuthnStatement ParseAuthnStatement(XmlElementView elem)
    {
        DateTimeOffset authnInstant = ParseInstant(RequireAttr(elem, "AuthnInstant"));
        Saml2AuthnContext? context = null;
        foreach (XmlElementView child in elem.Elements())
        {
            if (IsElement(child, Saml2Constants.AssertionNamespace, "AuthnContext"))
            {
                EnsureUnique(context is not null);
                string? classRef = null;
                string? declRef = null;
                foreach (XmlElementView ctxChild in child.Elements())
                {
                    if (IsElement(ctxChild, Saml2Constants.AssertionNamespace, "AuthnContextClassRef"))
                    {
                        EnsureUnique(classRef is not null);
                        classRef = ctxChild.GetInnerText();
                    }
                    else if (IsElement(ctxChild, Saml2Constants.AssertionNamespace, "AuthnContextDeclRef"))
                    {
                        EnsureUnique(declRef is not null);
                        declRef = ctxChild.GetInnerText();
                    }
                }
                context = new Saml2AuthnContext(classRef, declRef);
            }
        }

        return new Saml2AuthnStatement(
            authnInstant,
            context ?? new Saml2AuthnContext(),
            GetAttr(elem, "SessionIndex"),
            ParseOptionalInstant(GetAttr(elem, "SessionNotOnOrAfter")));
    }

    private static Saml2AttributeStatement ParseAttributeStatement(XmlElementView elem, Saml2Limits limits)
    {
        var attributes = new List<Saml2Attribute>();
        foreach (XmlElementView child in elem.Elements())
        {
            if (IsElement(child, Saml2Constants.AssertionNamespace, "Attribute"))
            {
                if (attributes.Count >= limits.MaxAttributesPerAssertion)
                    throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_ATTRIBUTES");
                string name = RequireAttr(child, "Name");
                var values = new List<string>();
                foreach (XmlElementView val in child.Elements())
                {
                    if (IsElement(val, Saml2Constants.AssertionNamespace, "AttributeValue"))
                    {
                        if (values.Count >= limits.MaxAttributeValuesPerAttribute)
                            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_LIMIT_ATTRIBUTE_VALUES");
                        values.Add(val.GetInnerText());
                    }
                }
                attributes.Add(new Saml2Attribute(name, values, GetAttr(child, "NameFormat"), GetAttr(child, "FriendlyName")));
            }
        }
        return new Saml2AttributeStatement(attributes);
    }

    private static Saml2Status ParseStatus(XmlElementView elem)
    {
        Saml2StatusCode? code = null;
        string? message = null;
        foreach (XmlElementView child in elem.Elements())
        {
            if (IsElement(child, Saml2Constants.ProtocolNamespace, "StatusCode"))
            {
                EnsureUnique(code is not null);
                code = ParseStatusCode(child);
            }
            else if (IsElement(child, Saml2Constants.ProtocolNamespace, "StatusMessage"))
            {
                EnsureUnique(message is not null);
                message = child.GetInnerText();
            }
        }
        if (code is null)
            throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_STATUS_CODE");
        return new Saml2Status(code, message);
    }

    private static Saml2StatusCode ParseStatusCode(XmlElementView elem)
    {
        string value = RequireAttr(elem, "Value");
        Saml2StatusCode? sub = null;
        foreach (XmlElementView child in elem.Elements())
        {
            if (IsElement(child, Saml2Constants.ProtocolNamespace, "StatusCode"))
            {
                EnsureUnique(sub is not null);
                sub = ParseStatusCode(child);
            }
        }
        return new Saml2StatusCode(value, sub);
    }

    private static void EnsureUnique(bool alreadySeen)
    {
        if (alreadySeen)
            throw Saml2Exception.Create(Saml2FailureKind.AmbiguousTarget, "CXML_SAML2_AMBIGUOUS_ELEMENT");
    }

    internal static string FormatInstant(DateTimeOffset instant) =>
        instant.ToUniversalTime().ToString(DateTimeFormat, CultureInfo.InvariantCulture);

    internal static DateTimeOffset ParseInstant(string value)
    {
        if (value is null || !TryParseStrictSaml2UtcInstant(value.AsSpan(), out DateTimeOffset result))
            throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_TIMESTAMP");
        return result;
    }

    internal static bool TryParseStrictSaml2UtcInstant(ReadOnlySpan<char> value, out DateTimeOffset result)
    {
        if (!XmlScalar.TryParseXsdDateTime(value, out DateTimeOffset parsed, requireTimezone: true, requireUtcZ: true))
        {
            result = default;
            return false;
        }
        result = parsed;
        return true;
    }

    internal static DateTimeOffset AddSkewClamped(DateTimeOffset value, TimeSpan skew)
    {
        if (skew >= TimeSpan.Zero)
            return DateTimeOffset.MaxValue - value <= skew ? DateTimeOffset.MaxValue : value + skew;
        if (skew == TimeSpan.MinValue)
            return DateTimeOffset.MinValue;
        TimeSpan absSkew = -skew;
        return value - DateTimeOffset.MinValue <= absSkew ? DateTimeOffset.MinValue : value + skew;
    }

    internal static DateTimeOffset SubtractSkewClamped(DateTimeOffset value, TimeSpan skew)
    {
        if (skew >= TimeSpan.Zero)
            return value - DateTimeOffset.MinValue <= skew ? DateTimeOffset.MinValue : value - skew;
        if (skew == TimeSpan.MinValue)
            return DateTimeOffset.MaxValue;
        TimeSpan absSkew = -skew;
        return DateTimeOffset.MaxValue - value <= absSkew ? DateTimeOffset.MaxValue : value - skew;
    }

    internal static DateTimeOffset? ParseOptionalInstant(string? value) =>
        value is null ? null : ParseInstant(value);

    internal static bool? ParseOptionalBool(string? value) => value switch
    {
        null or "" => null,
        "true" or "1" => true,
        "false" or "0" => false,
        _ => throw Saml2Exception.Create(Saml2FailureKind.InvalidInput, "CXML_SAML2_INVALID_BOOLEAN"),
    };

    internal static bool IsElement(XmlElementView elem, string ns, string localName) =>
        elem.LocalNameEquals(localName.AsSpan()) && elem.NamespaceUriEquals(ns.AsSpan());

    internal static void ExpectElement(XmlElementView elem, string ns, string localName)
    {
        if (!IsElement(elem, ns, localName))
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_UNEXPECTED_ROOT");
    }

    internal static string? GetAttr(XmlElementView elem, string localName)
    {
        foreach (XmlAttributeView attr in elem.Attributes())
        {
            if (attr.NamespaceUri.Length == 0 && attr.LocalNameEquals(localName.AsSpan()))
                return attr.Value;
        }
        return null;
    }

    internal static string RequireAttr(XmlElementView elem, string localName) =>
        GetAttr(elem, localName) ?? throw Saml2Exception.Create(Saml2FailureKind.TargetNotFound, "CXML_SAML2_MISSING_ATTRIBUTE");
}

/// <summary>
/// Enveloped XMLDSig signing and fail-closed XSW-resistant verification for SAML 2.0 protocol messages and assertions.
/// Never deserializes unverified bytes; always consumes <see cref="VerifiedXmlSelection.OpenVerifiedDocument"/>.
/// </summary>
public static class Saml2ProtocolVerifier
{
    /// <summary>Signs a standalone <c>saml:Assertion</c> using <see cref="XmlIdAttributeRule.SamlId"/>.</summary>
    public static byte[] SignAssertion(
        ReadOnlySpan<byte> assertionXml,
        XmlSigningCredentials credentials,
        XmlSignatureAlgorithm algorithm = XmlSignatureAlgorithm.RsaSha256,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha256,
        Saml2Limits? limits = null) =>
        SignCore(assertionXml, Saml2Constants.AssertionElement, null, credentials, algorithm, digestAlgorithm, limits);

    /// <summary>Signs a standalone <c>saml:Assertion</c> using explicit <see cref="XmlSigningOptions"/> (for example, strict classical or post-quantum profiles).</summary>
    public static byte[] SignAssertion(
        ReadOnlySpan<byte> assertionXml,
        XmlSigningCredentials credentials,
        XmlSigningOptions options,
        Saml2Limits? limits = null) =>
        SignCoreWithOptions(assertionXml, Saml2Constants.AssertionElement, null, credentials, options, limits);

    /// <summary>Signs a <c>samlp:Response</c> root element using <see cref="XmlIdAttributeRule.SamlId"/>.</summary>
    public static byte[] SignResponse(
        ReadOnlySpan<byte> responseXml,
        XmlSigningCredentials credentials,
        XmlSignatureAlgorithm algorithm = XmlSignatureAlgorithm.RsaSha256,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha256,
        Saml2Limits? limits = null) =>
        SignCore(responseXml, Saml2Constants.ResponseElement, null, credentials, algorithm, digestAlgorithm, limits);

    /// <summary>Signs a <c>samlp:Response</c> root element using explicit <see cref="XmlSigningOptions"/> (for example, strict classical or post-quantum profiles).</summary>
    public static byte[] SignResponse(
        ReadOnlySpan<byte> responseXml,
        XmlSigningCredentials credentials,
        XmlSigningOptions options,
        Saml2Limits? limits = null) =>
        SignCoreWithOptions(responseXml, Saml2Constants.ResponseElement, null, credentials, options, limits);

    /// <summary>Signs the <c>saml:Assertion</c> child inside a <c>samlp:Response</c> using <see cref="XmlIdAttributeRule.SamlId"/>.</summary>
    public static byte[] SignResponseAssertion(
        ReadOnlySpan<byte> responseXml,
        XmlSigningCredentials credentials,
        XmlSignatureAlgorithm algorithm = XmlSignatureAlgorithm.RsaSha256,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha256,
        Saml2Limits? limits = null) =>
        SignCore(responseXml, Saml2Constants.AssertionElement, [Saml2Constants.ResponseElement], credentials, algorithm, digestAlgorithm, limits);

    /// <summary>Signs the <c>saml:Assertion</c> child inside a <c>samlp:Response</c> using explicit <see cref="XmlSigningOptions"/> (for example, strict classical or post-quantum profiles).</summary>
    public static byte[] SignResponseAssertion(
        ReadOnlySpan<byte> responseXml,
        XmlSigningCredentials credentials,
        XmlSigningOptions options,
        Saml2Limits? limits = null) =>
        SignCoreWithOptions(responseXml, Saml2Constants.AssertionElement, [Saml2Constants.ResponseElement], credentials, options, limits);

    /// <summary>Signs a <c>samlp:AuthnRequest</c> root element using <see cref="XmlIdAttributeRule.SamlId"/>.</summary>
    public static byte[] SignAuthnRequest(
        ReadOnlySpan<byte> authnRequestXml,
        XmlSigningCredentials credentials,
        XmlSignatureAlgorithm algorithm = XmlSignatureAlgorithm.RsaSha256,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha256,
        Saml2Limits? limits = null) =>
        SignCore(authnRequestXml, Saml2Constants.AuthnRequestElement, null, credentials, algorithm, digestAlgorithm, limits);

    /// <summary>Signs a <c>samlp:LogoutRequest</c> root element using <see cref="XmlIdAttributeRule.SamlId"/>.</summary>
    public static byte[] SignLogoutRequest(
        ReadOnlySpan<byte> logoutRequestXml,
        XmlSigningCredentials credentials,
        XmlSignatureAlgorithm algorithm = XmlSignatureAlgorithm.RsaSha256,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha256,
        Saml2Limits? limits = null) =>
        SignCore(logoutRequestXml, Saml2Constants.LogoutRequestElement, null, credentials, algorithm, digestAlgorithm, limits);

    /// <summary>Signs a <c>samlp:LogoutResponse</c> root element using <see cref="XmlIdAttributeRule.SamlId"/>.</summary>
    public static byte[] SignLogoutResponse(
        ReadOnlySpan<byte> logoutResponseXml,
        XmlSigningCredentials credentials,
        XmlSignatureAlgorithm algorithm = XmlSignatureAlgorithm.RsaSha256,
        XmlDigestAlgorithm digestAlgorithm = XmlDigestAlgorithm.Sha256,
        Saml2Limits? limits = null) =>
        SignCore(logoutResponseXml, Saml2Constants.LogoutResponseElement, null, credentials, algorithm, digestAlgorithm, limits);

    /// <summary>
    /// Verifies a standalone signed <c>saml:Assertion</c> with comment-injection, duplicate-ID, condition, and replay checks.
    /// </summary>
    public static Saml2VerifiedAssertion VerifyAssertion(
        ReadOnlySpan<byte> assertionXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        Saml2VerificationOptions effective = options ?? Saml2VerificationOptions.Default;
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = Saml2Telemetry.StartActivity("verify-assertion");

        try
        {
            (Saml2VerifiedAssertion result, string? sigAlgUri, XmlAlgorithmSecurityTier? tier) =
                VerifyAssertionWithoutReplay(assertionXml, trustPolicy, effective, CancellationToken.None);
            CheckAssertionReplaySync(result.Assertion, effective);
            Saml2Telemetry.RecordSuccess(
                activity,
                "verify-assertion",
                result.ProfileName,
                sigAlgUri,
                tier,
                result.Signer.ThumbprintSha256,
                BoundedXmlReplayCache.ComputeHashedKey(result.Assertion.Issuer.Value, result.Assertion.Id),
                startTs,
                effective);
            return result;
        }
        catch (Saml2Exception ex)
        {
            Saml2Telemetry.RecordFailure(activity, "verify-assertion", ex, startTs, effective);
            throw;
        }
    }

    /// <summary>
    /// Asynchronously verifies a standalone signed <c>saml:Assertion</c> with comment-injection, duplicate-ID, condition,
    /// and non-blocking replay checks.
    /// </summary>
    public static ValueTask<Saml2VerifiedAssertion> VerifyAssertionAsync(
        ReadOnlyMemory<byte> assertionXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        return VerifyAssertionAsyncCore(assertionXml, asyncPolicy: null, trustPolicy, options ?? Saml2VerificationOptions.Default, cancellationToken);
    }

    /// <summary>
    /// Asynchronously verifies a standalone signed <c>saml:Assertion</c> using an <see cref="IAsyncXmlSignerTrustPolicy"/>
    /// with comment-injection, duplicate-ID, condition, and non-blocking replay checks.
    /// </summary>
    [OverloadResolutionPriority(1)]
    public static ValueTask<Saml2VerifiedAssertion> VerifyAssertionAsync(
        ReadOnlyMemory<byte> assertionXml,
        IAsyncXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        return VerifyAssertionAsyncCore(assertionXml, trustPolicy, syncPolicy: null, options ?? Saml2VerificationOptions.Default, cancellationToken);
    }

    private static async ValueTask<Saml2VerifiedAssertion> VerifyAssertionAsyncCore(
        ReadOnlyMemory<byte> assertionXml,
        IAsyncXmlSignerTrustPolicy? asyncPolicy,
        IXmlSignerTrustPolicy? syncPolicy,
        Saml2VerificationOptions effective,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = Saml2Telemetry.StartActivity("verify-assertion");

        try
        {
            XmlTargetSelector selector = InspectAssertionWireSafety(assertionXml.Span, effective.Limits);
            using VerifiedXmlSelection verified = await VerifyXmlAsyncCore(assertionXml, selector, asyncPolicy, syncPolicy, effective, cancellationToken).ConfigureAwait(false);
            (Saml2VerifiedAssertion result, string? sigAlgUri, XmlAlgorithmSecurityTier? tier) =
                ParseAndValidateVerifiedAssertion(verified, effective);
            await CheckAssertionReplayAsync(result.Assertion, effective, cancellationToken).ConfigureAwait(false);
            Saml2Telemetry.RecordSuccess(
                activity,
                "verify-assertion",
                result.ProfileName,
                sigAlgUri,
                tier,
                result.Signer.ThumbprintSha256,
                BoundedXmlReplayCache.ComputeHashedKey(result.Assertion.Issuer.Value, result.Assertion.Id),
                startTs,
                effective);
            return result;
        }
        catch (Saml2Exception ex)
        {
            Saml2Telemetry.RecordFailure(activity, "verify-assertion", ex, startTs, effective);
            throw;
        }
    }

    private static XmlTargetSelector InspectAssertionWireSafety(ReadOnlySpan<byte> assertionXml, Saml2Limits limits)
    {
        Saml2XmlScanner.WireInspectionResult wire = Saml2XmlScanner.InspectWireSafety(assertionXml, limits);
        if (!string.Equals(wire.RootNamespaceUri, Saml2Constants.AssertionNamespace, StringComparison.Ordinal) ||
            !string.Equals(wire.RootLocalName, "Assertion", StringComparison.Ordinal))
        {
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_UNEXPECTED_ROOT");
        }

        if (wire.SignatureCount != 1 || !wire.RootHasDirectSignature)
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_INVALID_SIGNATURE_SLOT");
        if (wire.TotalAssertionCount != 1 || wire.TotalEncryptedAssertionCount != 0)
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_XSW_DETECTED");

        return XmlTargetSelector.ForIdentifiedElement(Saml2Constants.AssertionElement, XmlIdAttributeRule.SamlId);
    }

    private static (Saml2VerifiedAssertion Result, string? AlgorithmUri, XmlAlgorithmSecurityTier? SecurityTier) ParseAndValidateVerifiedAssertion(
        VerifiedXmlSelection verified,
        Saml2VerificationOptions effective)
    {
        using XmlDocument verifiedDoc = verified.OpenVerifiedDocument(Saml2XmlScanner.CreateStrictReaderOptions(effective.Limits));
        Saml2Assertion assertion = Saml2ProtocolSerializer.ParseAssertion(verifiedDoc.RootElement, effective.Limits);
        ValidateAssertionConditions(assertion, effective, inResponseToOverride: null);
        return (new Saml2VerifiedAssertion(assertion, verified.Signer, verified.ProfileName), verified.AlgorithmUri, verified.SecurityTier);
    }

    private static (Saml2VerifiedAssertion Result, string? AlgorithmUri, XmlAlgorithmSecurityTier? SecurityTier) VerifyAssertionWithoutReplay(
        ReadOnlySpan<byte> assertionXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions effective,
        CancellationToken cancellationToken)
    {
        XmlTargetSelector selector = InspectAssertionWireSafety(assertionXml, effective.Limits);
        using VerifiedXmlSelection verified = VerifyXml(assertionXml, selector, trustPolicy, effective, cancellationToken);
        return ParseAndValidateVerifiedAssertion(verified, effective);
    }

    /// <summary>
    /// Verifies a <c>samlp:Response</c> where either the <c>Response</c> or its direct <c>saml:Assertion</c> child carries
    /// the single enveloped XMLDSig signature. Defends against XSW 1-8, comment injection, and assertion replay.
    /// </summary>
    public static Saml2VerifiedResponse VerifyResponse(
        ReadOnlySpan<byte> responseXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        Saml2VerificationOptions effective = options ?? Saml2VerificationOptions.Default;
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = Saml2Telemetry.StartActivity("verify-response");

        try
        {
            (Saml2VerifiedResponse result, string? sigAlgUri, XmlAlgorithmSecurityTier? tier) =
                VerifyResponseWithoutReplay(responseXml, trustPolicy, effective, CancellationToken.None);
            CheckAssertionReplaySync(result.Assertion, effective);
            Saml2Telemetry.RecordSuccess(
                activity,
                "verify-response",
                result.ProfileName,
                sigAlgUri,
                tier,
                result.Signer.ThumbprintSha256,
                BoundedXmlReplayCache.ComputeHashedKey(result.Assertion.Issuer.Value, result.Assertion.Id),
                startTs,
                effective);
            return result;
        }
        catch (Saml2Exception ex)
        {
            Saml2Telemetry.RecordFailure(activity, "verify-response", ex, startTs, effective);
            throw;
        }
    }

    /// <summary>
    /// Asynchronously verifies a <c>samlp:Response</c> where either the <c>Response</c> or its direct <c>saml:Assertion</c> child carries
    /// the single enveloped XMLDSig signature. Defends against XSW 1-8, comment injection, and assertion replay without blocking.
    /// </summary>
    public static ValueTask<Saml2VerifiedResponse> VerifyResponseAsync(
        ReadOnlyMemory<byte> responseXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        return VerifyResponseAsyncCore(responseXml, asyncPolicy: null, trustPolicy, options ?? Saml2VerificationOptions.Default, cancellationToken);
    }

    /// <summary>
    /// Asynchronously verifies a <c>samlp:Response</c> using an <see cref="IAsyncXmlSignerTrustPolicy"/> where either the
    /// <c>Response</c> or its direct <c>saml:Assertion</c> child carries the single enveloped XMLDSig signature.
    /// Defends against XSW 1-8, comment injection, and assertion replay without blocking.
    /// </summary>
    [OverloadResolutionPriority(1)]
    public static ValueTask<Saml2VerifiedResponse> VerifyResponseAsync(
        ReadOnlyMemory<byte> responseXml,
        IAsyncXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        return VerifyResponseAsyncCore(responseXml, trustPolicy, syncPolicy: null, options ?? Saml2VerificationOptions.Default, cancellationToken);
    }

    private static async ValueTask<Saml2VerifiedResponse> VerifyResponseAsyncCore(
        ReadOnlyMemory<byte> responseXml,
        IAsyncXmlSignerTrustPolicy? asyncPolicy,
        IXmlSignerTrustPolicy? syncPolicy,
        Saml2VerificationOptions effective,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = Saml2Telemetry.StartActivity("verify-response");

        try
        {
            XmlTargetSelector selector = InspectResponseWireSafety(responseXml.Span, effective.Limits, out bool isResponseSigned);
            using VerifiedXmlSelection verified = await VerifyXmlAsyncCore(responseXml, selector, asyncPolicy, syncPolicy, effective, cancellationToken).ConfigureAwait(false);
            (Saml2VerifiedResponse result, string? sigAlgUri, XmlAlgorithmSecurityTier? tier) =
                ParseAndValidateVerifiedResponse(verified, isResponseSigned, effective);
            await CheckAssertionReplayAsync(result.Assertion, effective, cancellationToken).ConfigureAwait(false);
            Saml2Telemetry.RecordSuccess(
                activity,
                "verify-response",
                result.ProfileName,
                sigAlgUri,
                tier,
                result.Signer.ThumbprintSha256,
                BoundedXmlReplayCache.ComputeHashedKey(result.Assertion.Issuer.Value, result.Assertion.Id),
                startTs,
                effective);
            return result;
        }
        catch (Saml2Exception ex)
        {
            Saml2Telemetry.RecordFailure(activity, "verify-response", ex, startTs, effective);
            throw;
        }
    }

    private static XmlTargetSelector InspectResponseWireSafety(
        ReadOnlySpan<byte> responseXml,
        Saml2Limits limits,
        out bool isResponseSigned)
    {
        Saml2XmlScanner.WireInspectionResult wire = Saml2XmlScanner.InspectWireSafety(responseXml, limits);
        if (!string.Equals(wire.RootNamespaceUri, Saml2Constants.ProtocolNamespace, StringComparison.Ordinal) ||
            !string.Equals(wire.RootLocalName, "Response", StringComparison.Ordinal))
        {
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_UNEXPECTED_ROOT");
        }

        if (wire.SignatureCount != 1)
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_INVALID_SIGNATURE_SLOT");
        if (wire.DirectAssertionCount != 1 || wire.TotalAssertionCount != 1 || wire.TotalEncryptedAssertionCount != 0)
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_XSW_DETECTED");

        if (wire.RootHasDirectSignature)
        {
            isResponseSigned = true;
            return XmlTargetSelector.ForIdentifiedElement(Saml2Constants.ResponseElement, XmlIdAttributeRule.SamlId);
        }

        if (wire.DirectAssertionHasDirectSignature)
        {
            isResponseSigned = false;
            return XmlTargetSelector.ForIdentifiedElement(
                Saml2Constants.AssertionElement,
                XmlIdAttributeRule.SamlId,
                [Saml2Constants.ResponseElement]);
        }

        throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_INVALID_SIGNATURE_SLOT");
    }

    private static (Saml2VerifiedResponse Result, string? AlgorithmUri, XmlAlgorithmSecurityTier? SecurityTier) ParseAndValidateVerifiedResponse(
        VerifiedXmlSelection verified,
        bool isResponseSigned,
        Saml2VerificationOptions effective)
    {
        using XmlDocument verifiedDoc = verified.OpenVerifiedDocument(Saml2XmlScanner.CreateStrictReaderOptions(effective.Limits));
        if (isResponseSigned)
        {
            Saml2Response response = Saml2ProtocolSerializer.ParseResponse(verifiedDoc.RootElement, effective.Limits);
            if (response.Assertions is not { Count: 1 })
                throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_XSW_DETECTED");
            Saml2Assertion assertion = response.Assertions[0];
            ValidateAssertionConditions(assertion, effective, response.InResponseTo);
            return (new Saml2VerifiedResponse(response, assertion, verified.Signer, IsResponseSigned: true, verified.ProfileName), verified.AlgorithmUri, verified.SecurityTier);
        }

        Saml2Assertion signedAssertion = Saml2ProtocolSerializer.ParseAssertion(verifiedDoc.RootElement, effective.Limits);
        ValidateAssertionConditions(signedAssertion, effective, inResponseToOverride: null);
        // Outer Response envelope is unauthenticated when only Assertion is signed; expose a minimal envelope carrying the verified assertion only.
        var verifiedOnlyResponse = new Saml2Response(
            Id: signedAssertion.Id,
            IssueInstant: signedAssertion.IssueInstant,
            Status: new Saml2Status(new Saml2StatusCode(Saml2Constants.StatusSuccess)),
            Issuer: signedAssertion.Issuer,
            Assertions: [signedAssertion]);
        return (new Saml2VerifiedResponse(verifiedOnlyResponse, signedAssertion, verified.Signer, IsResponseSigned: false, verified.ProfileName), verified.AlgorithmUri, verified.SecurityTier);
    }

    private static (Saml2VerifiedResponse Result, string? AlgorithmUri, XmlAlgorithmSecurityTier? SecurityTier) VerifyResponseWithoutReplay(
        ReadOnlySpan<byte> responseXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions effective,
        CancellationToken cancellationToken)
    {
        XmlTargetSelector selector = InspectResponseWireSafety(responseXml, effective.Limits, out bool isResponseSigned);
        using VerifiedXmlSelection verified = VerifyXml(responseXml, selector, trustPolicy, effective, cancellationToken);
        return ParseAndValidateVerifiedResponse(verified, isResponseSigned, effective);
    }

    /// <summary>Verifies a signed <c>samlp:AuthnRequest</c>.</summary>
    public static (Saml2AuthnRequest Request, XmlVerifiedSigner Signer) VerifyAuthnRequest(
        ReadOnlySpan<byte> authnRequestXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        Saml2VerificationOptions effective = options ?? Saml2VerificationOptions.Default;
        Saml2AuthnRequest req = VerifyRootProtocolMessage(authnRequestXml, Saml2Constants.AuthnRequestElement, "verify-authn-request", trustPolicy, effective, Saml2ProtocolSerializer.ParseAuthnRequest, out XmlVerifiedSigner signer);
        return (req, signer);
    }

    /// <summary>Verifies a signed <c>samlp:LogoutRequest</c>.</summary>
    public static (Saml2LogoutRequest Request, XmlVerifiedSigner Signer) VerifyLogoutRequest(
        ReadOnlySpan<byte> logoutRequestXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        Saml2VerificationOptions effective = options ?? Saml2VerificationOptions.Default;
        Saml2LogoutRequest req = VerifyRootProtocolMessage(logoutRequestXml, Saml2Constants.LogoutRequestElement, "verify-logout-request", trustPolicy, effective, Saml2ProtocolSerializer.ParseLogoutRequest, out XmlVerifiedSigner signer);
        return (req, signer);
    }

    /// <summary>Asynchronously verifies a signed <c>samlp:LogoutRequest</c> using an <see cref="IXmlSignerTrustPolicy"/>.</summary>
    public static ValueTask<(Saml2LogoutRequest Request, XmlVerifiedSigner Signer)> VerifyLogoutRequestAsync(
        ReadOnlyMemory<byte> logoutRequestXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        return VerifyRootProtocolMessageAsync(
            logoutRequestXml,
            Saml2Constants.LogoutRequestElement,
            "verify-logout-request",
            asyncPolicy: null,
            trustPolicy,
            options ?? Saml2VerificationOptions.Default,
            Saml2ProtocolSerializer.ParseLogoutRequest,
            cancellationToken);
    }

    /// <summary>Asynchronously verifies a signed <c>samlp:LogoutRequest</c> using an <see cref="IAsyncXmlSignerTrustPolicy"/>.</summary>
    [OverloadResolutionPriority(1)]
    public static ValueTask<(Saml2LogoutRequest Request, XmlVerifiedSigner Signer)> VerifyLogoutRequestAsync(
        ReadOnlyMemory<byte> logoutRequestXml,
        IAsyncXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        return VerifyRootProtocolMessageAsync(
            logoutRequestXml,
            Saml2Constants.LogoutRequestElement,
            "verify-logout-request",
            trustPolicy,
            syncPolicy: null,
            options ?? Saml2VerificationOptions.Default,
            Saml2ProtocolSerializer.ParseLogoutRequest,
            cancellationToken);
    }

    /// <summary>Verifies a signed <c>samlp:LogoutResponse</c>.</summary>
    public static (Saml2LogoutResponse Response, XmlVerifiedSigner Signer) VerifyLogoutResponse(
        ReadOnlySpan<byte> logoutResponseXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        Saml2VerificationOptions effective = options ?? Saml2VerificationOptions.Default;
        Saml2LogoutResponse resp = VerifyRootProtocolMessage(logoutResponseXml, Saml2Constants.LogoutResponseElement, "verify-logout-response", trustPolicy, effective, Saml2ProtocolSerializer.ParseLogoutResponse, out XmlVerifiedSigner signer);
        return (resp, signer);
    }

    /// <summary>Asynchronously verifies a signed <c>samlp:LogoutResponse</c> using an <see cref="IXmlSignerTrustPolicy"/>.</summary>
    public static ValueTask<(Saml2LogoutResponse Response, XmlVerifiedSigner Signer)> VerifyLogoutResponseAsync(
        ReadOnlyMemory<byte> logoutResponseXml,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        return VerifyRootProtocolMessageAsync(
            logoutResponseXml,
            Saml2Constants.LogoutResponseElement,
            "verify-logout-response",
            asyncPolicy: null,
            trustPolicy,
            options ?? Saml2VerificationOptions.Default,
            Saml2ProtocolSerializer.ParseLogoutResponse,
            cancellationToken);
    }

    /// <summary>Asynchronously verifies a signed <c>samlp:LogoutResponse</c> using an <see cref="IAsyncXmlSignerTrustPolicy"/>.</summary>
    [OverloadResolutionPriority(1)]
    public static ValueTask<(Saml2LogoutResponse Response, XmlVerifiedSigner Signer)> VerifyLogoutResponseAsync(
        ReadOnlyMemory<byte> logoutResponseXml,
        IAsyncXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        return VerifyRootProtocolMessageAsync(
            logoutResponseXml,
            Saml2Constants.LogoutResponseElement,
            "verify-logout-response",
            trustPolicy,
            syncPolicy: null,
            options ?? Saml2VerificationOptions.Default,
            Saml2ProtocolSerializer.ParseLogoutResponse,
            cancellationToken);
    }

    internal static void ValidateAssertionConditions(
        Saml2Assertion assertion,
        Saml2VerificationOptions options,
        string? inResponseToOverride)
    {
        DateTimeOffset now = options.TimeProvider.GetUtcNow();
        TimeSpan skew = options.ClockSkew;

        if (options.ValidateLifetime)
        {
            DateTimeOffset notBeforeNow = Saml2ProtocolSerializer.AddSkewClamped(now, skew);
            DateTimeOffset notAfterNow = Saml2ProtocolSerializer.SubtractSkewClamped(now, skew);

            if (assertion.Conditions is { } cond)
            {
                if (cond.NotBefore.HasValue && cond.NotOnOrAfter.HasValue && cond.NotBefore.Value >= cond.NotOnOrAfter.Value)
                    throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_INVALID_VALIDITY_WINDOW");
                if (cond.NotOnOrAfter.HasValue)
                {
                    long startTicks = (cond.NotBefore ?? assertion.IssueInstant).UtcTicks;
                    if (cond.NotOnOrAfter.Value.UtcTicks <= startTicks)
                        throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_INVALID_VALIDITY_WINDOW");
                    if (cond.NotOnOrAfter.Value.UtcTicks - startTicks > options.MaxAssertionLifetime.Ticks)
                        throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_ASSERTION_LIFETIME_EXCEEDED");
                }
                if (cond.NotBefore.HasValue && notBeforeNow < cond.NotBefore.Value)
                    throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_ASSERTION_NOT_YET_VALID");
                if (cond.NotOnOrAfter.HasValue && notAfterNow >= cond.NotOnOrAfter.Value)
                    throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_ASSERTION_EXPIRED");
            }

            if (assertion.Subject is { } lifetimeSubject)
            {
                foreach (Saml2SubjectConfirmation sc in lifetimeSubject.Confirmations)
                {
                    if (sc.ConfirmationData is { } scd)
                    {
                        if (scd.NotBefore.HasValue && scd.NotOnOrAfter.HasValue && scd.NotBefore.Value >= scd.NotOnOrAfter.Value)
                            throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_INVALID_VALIDITY_WINDOW");
                        if (scd.NotOnOrAfter.HasValue)
                        {
                            long scStartTicks = (scd.NotBefore ?? assertion.IssueInstant).UtcTicks;
                            if (scd.NotOnOrAfter.Value.UtcTicks <= scStartTicks)
                                throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_INVALID_VALIDITY_WINDOW");
                            if (scd.NotOnOrAfter.Value.UtcTicks - scStartTicks > options.MaxAssertionLifetime.Ticks)
                                throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_ASSERTION_LIFETIME_EXCEEDED");
                        }
                        if (scd.NotBefore.HasValue && notBeforeNow < scd.NotBefore.Value)
                            throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_CONFIRMATION_NOT_YET_VALID");
                        if (scd.NotOnOrAfter.HasValue && notAfterNow >= scd.NotOnOrAfter.Value)
                            throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_CONFIRMATION_EXPIRED");
                    }
                }
            }

            if (assertion.AuthnStatements is { } authnStatements)
            {
                for (int i = 0; i < authnStatements.Count; i++)
                {
                    if (authnStatements[i].SessionNotOnOrAfter is { } sessionExp &&
                        now >= Saml2ProtocolSerializer.AddSkewClamped(sessionExp, skew))
                    {
                        throw Saml2Exception.Create(Saml2FailureKind.ValidityWindowFailed, "CXML_SAML2_SESSION_EXPIRED");
                    }
                }
            }
        }

        if (options.ExpectedAudience is not null)
        {
            bool matched = false;
            if (assertion.Conditions?.AudienceRestrictions is { } restrictions)
            {
                foreach (Saml2AudienceRestriction restriction in restrictions)
                {
                    foreach (string audience in restriction.Audiences)
                    {
                        if (string.Equals(audience, options.ExpectedAudience, StringComparison.Ordinal))
                        {
                            matched = true;
                            break;
                        }
                    }
                    if (matched)
                        break;
                }
            }
            if (!matched)
                throw Saml2Exception.Create(Saml2FailureKind.ConditionFailed, "CXML_SAML2_AUDIENCE_MISMATCH");
        }

        if (options.ExpectedRecipient is not null)
        {
            bool matched = false;
            if (assertion.Subject is { } subject)
            {
                foreach (Saml2SubjectConfirmation sc in subject.Confirmations)
                {
                    if (string.Equals(sc.ConfirmationData?.Recipient, options.ExpectedRecipient, StringComparison.Ordinal))
                    {
                        matched = true;
                        break;
                    }
                }
            }
            if (!matched)
                throw Saml2Exception.Create(Saml2FailureKind.ConditionFailed, "CXML_SAML2_RECIPIENT_MISMATCH");
        }

        if (options.ExpectedInResponseTo is not null)
        {
            if (inResponseToOverride is not null &&
                !string.Equals(inResponseToOverride, options.ExpectedInResponseTo, StringComparison.Ordinal))
            {
                throw Saml2Exception.Create(Saml2FailureKind.ConditionFailed, "CXML_SAML2_IN_RESPONSE_TO_MISMATCH");
            }

            bool matched = string.Equals(inResponseToOverride, options.ExpectedInResponseTo, StringComparison.Ordinal);
            if (assertion.Subject is { } subject)
            {
                foreach (Saml2SubjectConfirmation sc in subject.Confirmations)
                {
                    string? scInResponseTo = sc.ConfirmationData?.InResponseTo;
                    if (scInResponseTo is not null)
                    {
                        if (!string.Equals(scInResponseTo, options.ExpectedInResponseTo, StringComparison.Ordinal))
                            throw Saml2Exception.Create(Saml2FailureKind.ConditionFailed, "CXML_SAML2_IN_RESPONSE_TO_MISMATCH");
                        matched = true;
                    }
                }
            }
            if (!matched)
                throw Saml2Exception.Create(Saml2FailureKind.ConditionFailed, "CXML_SAML2_IN_RESPONSE_TO_MISMATCH");
        }
    }

    private static XmlTargetSelector InspectRootProtocolWireSafety(
        ReadOnlySpan<byte> xml,
        XmlExpandedName expectedRoot,
        Saml2Limits limits)
    {
        Saml2XmlScanner.WireInspectionResult wire = Saml2XmlScanner.InspectWireSafety(xml, limits);
        if (!string.Equals(wire.RootNamespaceUri, expectedRoot.Namespace, StringComparison.Ordinal) ||
            !string.Equals(wire.RootLocalName, expectedRoot.Name, StringComparison.Ordinal))
        {
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_UNEXPECTED_ROOT");
        }

        if (wire.SignatureCount != 1 || !wire.RootHasDirectSignature)
            throw Saml2Exception.Create(Saml2FailureKind.SecurityViolation, "CXML_SAML2_INVALID_SIGNATURE_SLOT");

        return XmlTargetSelector.ForIdentifiedElement(expectedRoot, XmlIdAttributeRule.SamlId);
    }

    private static T ParseVerifiedRootProtocolMessage<T>(
        VerifiedXmlSelection verified,
        string auditOperation,
        Saml2VerificationOptions options,
        Func<XmlElementView, T> parser,
        long startTs,
        Activity? activity,
        out XmlVerifiedSigner signer)
    {
        signer = verified.Signer;
        using XmlDocument verifiedDoc = verified.OpenVerifiedDocument(Saml2XmlScanner.CreateStrictReaderOptions(options.Limits));
        T parsed = parser(verifiedDoc.RootElement);
        Saml2Telemetry.RecordSuccess(
            activity,
            auditOperation,
            verified.ProfileName,
            verified.AlgorithmUri,
            verified.SecurityTier,
            verified.Signer.ThumbprintSha256,
            replayKeyHashSha256: null,
            startTs,
            options);
        return parsed;
    }

    private static T VerifyRootProtocolMessage<T>(
        ReadOnlySpan<byte> xml,
        XmlExpandedName expectedRoot,
        string auditOperation,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions options,
        Func<XmlElementView, T> parser,
        out XmlVerifiedSigner signer)
    {
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = Saml2Telemetry.StartActivity(auditOperation);
        try
        {
            XmlTargetSelector selector = InspectRootProtocolWireSafety(xml, expectedRoot, options.Limits);
            using VerifiedXmlSelection verified = VerifyXml(xml, selector, trustPolicy, options);
            return ParseVerifiedRootProtocolMessage(verified, auditOperation, options, parser, startTs, activity, out signer);
        }
        catch (Saml2Exception ex)
        {
            Saml2Telemetry.RecordFailure(activity, auditOperation, ex, startTs, options);
            throw;
        }
    }

    private static async ValueTask<(T Message, XmlVerifiedSigner Signer)> VerifyRootProtocolMessageAsync<T>(
        ReadOnlyMemory<byte> xml,
        XmlExpandedName expectedRoot,
        string auditOperation,
        IAsyncXmlSignerTrustPolicy? asyncPolicy,
        IXmlSignerTrustPolicy? syncPolicy,
        Saml2VerificationOptions options,
        Func<XmlElementView, T> parser,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = Saml2Telemetry.StartActivity(auditOperation);
        try
        {
            XmlTargetSelector selector = InspectRootProtocolWireSafety(xml.Span, expectedRoot, options.Limits);
            using VerifiedXmlSelection verified = await VerifyXmlAsyncCore(xml, selector, asyncPolicy, syncPolicy, options, cancellationToken).ConfigureAwait(false);
            T parsed = ParseVerifiedRootProtocolMessage(verified, auditOperation, options, parser, startTs, activity, out XmlVerifiedSigner signer);
            return (parsed, signer);
        }
        catch (Saml2Exception ex)
        {
            Saml2Telemetry.RecordFailure(activity, auditOperation, ex, startTs, options);
            throw;
        }
    }

    private static byte[] SignCore(
        ReadOnlySpan<byte> xml,
        XmlExpandedName elementName,
        IReadOnlyList<XmlExpandedName>? ancestorPath,
        XmlSigningCredentials credentials,
        XmlSignatureAlgorithm algorithm,
        XmlDigestAlgorithm digestAlgorithm,
        Saml2Limits? limits)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        Saml2Limits effective = limits ?? Saml2Limits.Default;
        XmlTargetSelector selector = XmlTargetSelector.ForIdentifiedElement(elementName, XmlIdAttributeRule.SamlId, ancestorPath);
        try
        {
            return XmlEnvelopedSignature.Sign(
                xml,
                selector,
                credentials,
                new XmlSigningOptions
                {
                    Profile = Saml2SignatureProfiles.ModernV1,
                    Limits = effective.ToXmlSecurityLimits(),
                    SignatureAlgorithm = algorithm,
                    DigestAlgorithm = digestAlgorithm,
                });
        }
        catch (XmlSecurityException ex)
        {
            throw Saml2Exception.FromXmlSecurity(ex);
        }
    }

    private static byte[] SignCoreWithOptions(
        ReadOnlySpan<byte> xml,
        XmlExpandedName elementName,
        IReadOnlyList<XmlExpandedName>? ancestorPath,
        XmlSigningCredentials credentials,
        XmlSigningOptions options,
        Saml2Limits? limits)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(options);
        XmlSigningOptions effectiveOptions = limits is null
            ? options
            : options.WithLimits(limits.ToXmlSecurityLimits());
        XmlTargetSelector selector = XmlTargetSelector.ForIdentifiedElement(elementName, XmlIdAttributeRule.SamlId, ancestorPath);
        try
        {
            return XmlEnvelopedSignature.Sign(xml, selector, credentials, effectiveOptions);
        }
        catch (XmlSecurityException ex)
        {
            throw Saml2Exception.FromXmlSecurity(ex);
        }
    }

    private static (string KeyHash, DateTimeOffset ReplayExpiryUtc, DateTimeOffset NowUtc) BuildReplayCheckArgs(
        Saml2Assertion assertion,
        Saml2VerificationOptions options)
    {
        DateTimeOffset nowUtc = options.TimeProvider.GetUtcNow();
        DateTimeOffset maxReplayExpiry = Saml2ProtocolSerializer.AddSkewClamped(
            Saml2ProtocolSerializer.AddSkewClamped(
                Saml2ProtocolSerializer.AddSkewClamped(nowUtc, options.MaxAssertionLifetime),
                options.ClockSkew),
            options.ClockSkew);

        DateTimeOffset replayExpiry = assertion.Conditions?.NotOnOrAfter is { } condExp
            ? Saml2ProtocolSerializer.AddSkewClamped(condExp, options.ClockSkew)
            : maxReplayExpiry;
        if (replayExpiry > maxReplayExpiry || replayExpiry <= nowUtc)
            replayExpiry = maxReplayExpiry;

        string keyHash = BoundedXmlReplayCache.ComputeHashedKey(assertion.Issuer.Value, assertion.Id);
        return (keyHash, replayExpiry, nowUtc);
    }

    private static void ThrowForReplayOutcome(XmlReplayCheckOutcome outcome)
    {
        if (outcome == XmlReplayCheckOutcome.Replayed)
            throw Saml2Exception.Create(Saml2FailureKind.ReplayDetected, "CXML_SAML2_REPLAY_DETECTED");
        if (outcome != XmlReplayCheckOutcome.Accepted)
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_REPLAY_CACHE_UNAVAILABLE");
    }

    private static void CheckAssertionReplaySync(Saml2Assertion assertion, Saml2VerificationOptions options)
    {
        IXmlAsyncReplayCache? cache = options.ReplayCache;
        if (cache is null)
            return;

        (string keyHash, DateTimeOffset replayExpiry, DateTimeOffset nowUtc) = BuildReplayCheckArgs(assertion, options);
        XmlReplayCheckOutcome outcome;
        bool requiresAsync = false;
        try
        {
            if (!cache.TryCheckAndRecordSynchronously(keyHash, replayExpiry, nowUtc, out outcome))
                requiresAsync = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_REPLAY_CACHE_UNAVAILABLE", ex);
        }

        if (requiresAsync)
            throw new InvalidOperationException("The configured IXmlAsyncReplayCache requires asynchronous execution; call VerifyAssertionAsync or VerifyResponseAsync instead.");

        ThrowForReplayOutcome(outcome);
    }

    private static async ValueTask CheckAssertionReplayAsync(
        Saml2Assertion assertion,
        Saml2VerificationOptions options,
        CancellationToken cancellationToken)
    {
        IXmlAsyncReplayCache? cache = options.ReplayCache;
        if (cache is null)
            return;

        (string keyHash, DateTimeOffset replayExpiry, DateTimeOffset nowUtc) = BuildReplayCheckArgs(assertion, options);
        XmlReplayCheckOutcome outcome;
        try
        {
            outcome = await cache.CheckAndRecordAsync(keyHash, replayExpiry, nowUtc, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Saml2Exception.Create(Saml2FailureKind.LimitExceeded, "CXML_SAML2_REPLAY_CACHE_UNAVAILABLE", ex);
        }

        ThrowForReplayOutcome(outcome);
    }

    private static async ValueTask<VerifiedXmlSelection> VerifyXmlAsyncCore(
        ReadOnlyMemory<byte> xml,
        XmlTargetSelector selector,
        IAsyncXmlSignerTrustPolicy? asyncPolicy,
        IXmlSignerTrustPolicy? syncPolicy,
        Saml2VerificationOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            var verifyOptions = new XmlVerificationOptions
            {
                Profile = options.SignatureProfile,
                Limits = options.Limits.ToXmlSecurityLimits(),
            };
            return asyncPolicy is not null
                ? await XmlEnvelopedSignature.VerifyAsync(xml, selector, asyncPolicy, verifyOptions, cancellationToken).ConfigureAwait(false)
                : await XmlEnvelopedSignature.VerifyAsync(xml, selector, syncPolicy!, verifyOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (XmlSecurityException ex)
        {
            throw Saml2Exception.FromXmlSecurity(ex);
        }
    }

    internal static VerifiedXmlSelection VerifyXml(
        ReadOnlySpan<byte> xml,
        XmlTargetSelector selector,
        IXmlSignerTrustPolicy trustPolicy,
        Saml2VerificationOptions options,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return XmlEnvelopedSignature.Verify(
                xml,
                selector,
                trustPolicy,
                new XmlVerificationOptions
                {
                    Profile = options.SignatureProfile,
                    Limits = options.Limits.ToXmlSecurityLimits(),
                },
                cancellationToken);
        }
        catch (XmlSecurityException ex)
        {
            throw Saml2Exception.FromXmlSecurity(ex);
        }
    }
}
