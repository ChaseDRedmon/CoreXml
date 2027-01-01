using CoreXml.Dom;
using CoreXml.XPath;
using CoreXml.XPath2;

namespace CoreXml.Fpml;

/// <summary>Severity level of an FpML validation rule.</summary>
public enum FpmlRuleSeverity
{
    /// <summary>Blocking validation error.</summary>
    Error = 0,

    /// <summary>Non-blocking warning.</summary>
    Warning = 1,
}

/// <summary>Defines a single XPath 2.0 validation rule inside an <see cref="FpmlRulePack"/>.</summary>
public sealed record FpmlRule(
    string Id,
    string Description,
    string ContextXPath,
    string AssertionXPath,
    FpmlRuleSeverity Severity = FpmlRuleSeverity.Error);

/// <summary>Represents a single failed assertion produced by <see cref="FpmlRulePack.Validate(XmlDocument, XmlXPath2Options?)"/>.</summary>
public sealed record FpmlRuleViolation(
    string RuleId,
    FpmlRuleSeverity Severity,
    string ContextElement,
    string Description);

/// <summary>Aggregates the outcome of validating an FpML document against an <see cref="FpmlRulePack"/>.</summary>
public sealed record FpmlRuleValidationResult(
    string RulePackName,
    FpmlVersion Version,
    int RulesEvaluated,
    bool IsValid,
    IReadOnlyList<FpmlRuleViolation> Violations);

/// <summary>
/// Representative FpML 5.13 and 5.14 validation rule packs executed directly over a single parsed
/// <see cref="XmlDocument"/> using <see cref="CoreXml.XPath2"/>.
/// </summary>
public sealed class FpmlRulePack
{
    /// <summary>Gets the rule pack name.</summary>
    public string Name { get; }

    /// <summary>Gets the targeted FpML specification version.</summary>
    public FpmlVersion Version { get; }

    /// <summary>Gets the XML namespace URI bound to prefix <c>f</c>.</summary>
    public string NamespaceUri { get; }

    /// <summary>Gets the rules in this pack.</summary>
    public IReadOnlyList<FpmlRule> Rules { get; }

    /// <summary>Initializes a new custom <see cref="FpmlRulePack"/>.</summary>
    public FpmlRulePack(string name, FpmlVersion version, string namespaceUri, IReadOnlyList<FpmlRule> rules)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Version = version;
        NamespaceUri = namespaceUri ?? throw new ArgumentNullException(nameof(namespaceUri));
        Rules = rules ?? throw new ArgumentNullException(nameof(rules));
    }

    /// <summary>Creates the representative FpML 5.13 core XPath 2.0 validation rule pack.</summary>
    public static FpmlRulePack CreateCore513Pack(string namespaceUri = FpmlNamespaces.Confirmation) =>
        new("fpml-5.13-core", FpmlVersion.V513, namespaceUri, BuildCoreRules("5-13", includeLeiCheck: false));

    /// <summary>Creates the representative FpML 5.14 core XPath 2.0 validation rule pack.</summary>
    public static FpmlRulePack CreateCore514Pack(string namespaceUri = FpmlNamespaces.Confirmation) =>
        new("fpml-5.14-core", FpmlVersion.V514, namespaceUri, BuildCoreRules("5-14", includeLeiCheck: true));

    private static List<FpmlRule> BuildCoreRules(string versionToken, bool includeLeiCheck)
    {
        var rules = new List<FpmlRule>
        {
            new(
                "FPML-VER-1",
                $"Root element must declare fpmlVersion='{versionToken}'.",
                "/*",
                $"string(@fpmlVersion) eq '{versionToken}'"),
            new(
                "FPML-HDR-1",
                "Message header must declare non-empty messageId and sentBy.",
                "//f:header",
                "string-length(normalize-space(string(f:messageId))) gt 0 and string-length(normalize-space(string(f:sentBy))) gt 0"),
            new(
                "FPML-HDR-2",
                "Header creationTimestamp must match ISO-8601 dateTime lexical form.",
                "//f:header/f:creationTimestamp",
                "matches(normalize-space(string(.)), '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\\.[0-9]+)?(Z|[+-][0-9]{2}:[0-9]{2})$') and normalize-space(string(.)) castable as xs:dateTime"),
            new(
                "FPML-PTY-1",
                "Every party must carry an id attribute and non-empty partyId.",
                "//f:party",
                "string-length(normalize-space(string(@id))) gt 0 and string-length(normalize-space(string(f:partyId[1]))) gt 0"),
            new(
                "FPML-TRD-1",
                "Every tradeHeader must declare a valid ISO date tradeDate and at least one non-empty tradeId.",
                "//f:trade/f:tradeHeader",
                "matches(normalize-space(string(f:tradeDate)), '^[0-9]{4}-[0-9]{2}-[0-9]{2}$') and exists(f:partyTradeIdentifier/f:tradeId[string-length(normalize-space(string(.))) gt 0]) and normalize-space(string(f:tradeDate)) castable as xs:date"),
            new(
                "FPML-NOT-1",
                "Notional initialValue/amount must be a strictly positive exact decimal.",
                "//f:notionalStepSchedule/f:initialValue | //f:notional/f:amount",
                "normalize-space(string(.)) castable as xs:decimal and xs:decimal(normalize-space(string(.))) gt 0"),
            new(
                "FPML-CCY-1",
                "Currency codes must be 3-letter uppercase ISO 4217 codes.",
                "//f:currency",
                "matches(normalize-space(string(.)), '^[A-Z]{3}$')"),
            new(
                "FPML-STR-1",
                "Swap stream payerPartyReference and receiverPartyReference must reference internal fragment IDs and differ.",
                "//f:swapStream",
                "starts-with(string(f:payerPartyReference/@href), '#') and starts-with(string(f:receiverPartyReference/@href), '#') and string(f:payerPartyReference/@href) ne string(f:receiverPartyReference/@href)"),
            new(
                "FPML-DT-1",
                "Calculation period terminationDate must be on or after effectiveDate.",
                "//f:calculationPeriodDates",
                "matches(normalize-space(string(f:effectiveDate/f:unadjustedDate)), '^[0-9]{4}-[0-9]{2}-[0-9]{2}$') and matches(normalize-space(string(f:terminationDate/f:unadjustedDate)), '^[0-9]{4}-[0-9]{2}-[0-9]{2}$') and normalize-space(string(f:effectiveDate/f:unadjustedDate)) castable as xs:date and normalize-space(string(f:terminationDate/f:unadjustedDate)) castable as xs:date and xs:date(normalize-space(string(f:terminationDate/f:unadjustedDate))) ge xs:date(normalize-space(string(f:effectiveDate/f:unadjustedDate)))"),
        };

        if (includeLeiCheck)
        {
            rules.Add(new FpmlRule(
                "FPML-514-LEI-1",
                "ISO-17442 LEI party identifiers must match 20 alphanumeric characters.",
                "//f:partyId[contains(string(@partyIdScheme), 'iso17442') or contains(string(@partyIdScheme), 'lei') or contains(string(@partyIdScheme), 'LEI')]",
                "matches(normalize-space(string(.)), '^[A-Z0-9]{18}[0-9]{2}$')"));
        }

        return rules;
    }

    /// <summary>Validates a parsed <see cref="XmlDocument"/> against this rule pack using <see cref="CoreXml.XPath2"/>.</summary>
    public FpmlRuleValidationResult Validate(XmlDocument document, XmlXPath2Options? xpathOptions = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        XmlXPath2Options opts = xpathOptions ?? XmlXPath2Options.Default;
        XmlNamespaceContext ns = new XmlNamespaceContext().AddNamespace("f", NamespaceUri);
        XmlXPathDocument xpathDoc = XmlXPathDocument.Create(document);
        var context = new XmlXPath2Context { Options = opts };
        var violations = new List<FpmlRuleViolation>();

        foreach (FpmlRule rule in Rules)
        {
            XmlXPath2Expression ctxExpr = null!;
            XmlXPath2Expression testExpr = null!;
            IReadOnlyList<XmlXPathNode> nodes = [];
            try
            {
                ctxExpr = XmlXPath2Expression.Compile(rule.ContextXPath, ns, opts);
                testExpr = XmlXPath2Expression.Compile(rule.AssertionXPath, ns, opts);
                nodes = ctxExpr.EvaluateNodes(xpathDoc.RootNode, context);
            }
            catch (Exception ex) when (ex is XmlXPathException or FormatException or OverflowException or DivideByZeroException or InvalidOperationException or ArgumentException)
            {
                FpmlGuards.ThrowScrubbed(FpmlFailureKind.ValidationFailed, "CXML_FPML_RULE_EVAL", "Failed to evaluate FpML validation rule.");
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                XmlXPathNode node = nodes[i];
                bool passed = false;
                try
                {
                    passed = testExpr.EvaluateBoolean(node, context);
                }
                catch (Exception ex) when (ex is XmlXPathException or FormatException or OverflowException or DivideByZeroException or InvalidOperationException or ArgumentException)
                {
                    FpmlGuards.ThrowScrubbed(FpmlFailureKind.ValidationFailed, "CXML_FPML_RULE_EVAL", "Failed to evaluate FpML validation rule.");
                }

                if (!passed)
                {
                    violations.Add(new FpmlRuleViolation(rule.Id, rule.Severity, node.LocalName, rule.Description));
                }
            }
        }

        bool isValid = !violations.Exists(static v => v.Severity == FpmlRuleSeverity.Error);
        return new FpmlRuleValidationResult(Name, Version, Rules.Count, isValid, violations);
    }

    /// <summary>Parses a UTF-8 FpML document (refusing DTDs), verifies bounded <c>id</c>/<c>href</c> references, and executes this rule pack.</summary>
    public FpmlRuleValidationResult Validate(ReadOnlySpan<byte> utf8Xml, FpmlLimits? limits = null, XmlXPath2Options? xpathOptions = null)
    {
        FpmlLimits effectiveLimits = limits is null ? FpmlLimits.Default.CloneValidated() : limits.CloneValidated();
        if (utf8Xml.Length > effectiveLimits.MaxDocumentBytes)
            throw new FpmlException(FpmlFailureKind.LimitExceeded, "CXML_FPML_DOC_TOO_LARGE", "FpML document exceeds MaxDocumentBytes.");

        FpmlGuards.ThrowIfDtd(utf8Xml);
        XmlDocument doc = null!;
        try
        {
            doc = XmlDocument.Parse(
                utf8Xml,
                new XmlDocumentOptions
                {
                    MaxDocumentBytes = effectiveLimits.MaxDocumentBytes,
                    ReaderOptions = new Utf8XmlReaderOptions { MaxDepth = effectiveLimits.MaxDepth },
                });
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            FpmlGuards.ThrowScrubbed(FpmlFailureKind.DtdProhibited, "CXML_FPML_DTD_PROHIBITED", "DTD/DOCTYPE declarations are prohibited in FpML documents.");
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or XmlProcessingException)
        {
            FpmlGuards.ThrowScrubbed(FpmlFailureKind.InvalidEnvelope, "CXML_FPML_INVALID_XML", "Failed to parse FpML document.");
        }

        using (doc)
        {
            _ = FpmlReferenceGraph.Build(doc, effectiveLimits);
            return Validate(doc, xpathOptions);
        }
    }
}
