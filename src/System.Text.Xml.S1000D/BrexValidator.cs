using System.Text.Xml.Dom;
using System.Text.Xml.Schematron;
using System.Text.Xml.XPath;
using System.Text.Xml.XPath2;

namespace System.Text.Xml.S1000D;

/// <summary>Selects the XPath engine used when evaluating S1000D BREX <c>objectPath</c> rules.</summary>
public enum BrexXPathVersion
{
    /// <summary>Evaluates rules using <see cref="XmlXPath2Expression"/> (default, supporting XPath 1.0 and 2.0 paths).</summary>
    Auto = 0,
    /// <summary>Evaluates rules strictly using <see cref="XmlXPathExpression"/> (XPath 1.0).</summary>
    XPath1 = 1,
    /// <summary>Evaluates rules strictly using <see cref="XmlXPath2Expression"/> (XPath 2.0).</summary>
    XPath2 = 2,
}

/// <summary>Form of an S1000D BREX <c>objectValue</c> constraint.</summary>
public enum BrexObjectValueForm
{
    /// <summary>Exact single value match.</summary>
    SingleValue = 0,
    /// <summary>Tilde-delimited (<c>low~high</c>) exact numeric or ordinal range.</summary>
    Range = 1,
    /// <summary>Bounded non-backtracking regular expression pattern.</summary>
    Pattern = 2,
}

/// <summary>Represents a single <c>&lt;objectValue&gt;</c> constraint within a BREX structure object rule.</summary>
public sealed record BrexObjectValueRule(string ValueAllowed, BrexObjectValueForm ValueForm);

/// <summary>Represents a single <c>&lt;structureObjectRule&gt;</c> from an S1000D BREX data module.</summary>
public sealed record BrexRule(
    string ObjectPath,
    int AllowedObjectFlag,
    IReadOnlyList<BrexObjectValueRule> AllowedValues,
    string? ObjectUse = null,
    BrexXPathVersion? XPathVersionOverride = null);

/// <summary>Parsed S1000D BREX data module containing structure object rules and an optional parent <c>brexDmRef</c>.</summary>
public sealed class BrexDocument
{
    /// <summary>Initializes a new <see cref="BrexDocument"/>.</summary>
    public BrexDocument(
        DmcCode? moduleCode,
        DmcCode? parentBrexDmRef,
        IReadOnlyList<BrexRule> rules,
        BrexXPathVersion defaultXPathVersion = BrexXPathVersion.Auto)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ModuleCode = moduleCode;
        ParentBrexDmRef = parentBrexDmRef;
        Rules = rules;
        DefaultXPathVersion = defaultXPathVersion;
    }

    /// <summary>Gets the optional DMC of this BREX data module.</summary>
    public DmcCode? ModuleCode { get; }

    /// <summary>Gets the optional parent <c>brexDmRef</c> DMC referenced by this BREX data module.</summary>
    public DmcCode? ParentBrexDmRef { get; }

    /// <summary>Gets the parsed structure object rules.</summary>
    public IReadOnlyList<BrexRule> Rules { get; }

    /// <summary>Gets the default XPath version declared or inferred for this BREX document.</summary>
    public BrexXPathVersion DefaultXPathVersion { get; }

    /// <summary>Parses a BREX XML document from UTF-8 bytes (DTDs and XSLT bindings are rejected).</summary>
    public static BrexDocument Parse(ReadOnlySpan<byte> utf8Xml, bool privacySafeDiagnostics = true)
    {
        using XmlDocument doc = ApplicabilityXmlHelper.ParseSafe(utf8Xml, privacySafeDiagnostics);
        return Parse(doc, privacySafeDiagnostics);
    }

    /// <summary>Parses a BREX XML document from an already-parsed <see cref="XmlDocument"/>.</summary>
    public static BrexDocument Parse(XmlDocument document, bool privacySafeDiagnostics = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        RejectXsltConstructs(document.RootElement, privacySafeDiagnostics);

        DmcCode? selfDmc = BrexXmlHelpers.TryExtractSelfDmCode(document.RootElement, privacySafeDiagnostics);
        DmcCode? parentBrex = BrexXmlHelpers.ExtractBrexDmRef(document.RootElement, privacySafeDiagnostics);

        BrexXPathVersion defaultVersion = BrexXPathVersion.Auto;
        string? queryBinding = document.RootElement.GetAttribute("queryBinding");
        if (!string.IsNullOrEmpty(queryBinding))
            defaultVersion = ParseQueryBinding(queryBinding, privacySafeDiagnostics);

        var rules = new List<BrexRule>();
        foreach (XmlElementView ruleEl in ApplicabilityXmlHelper.EnumerateDescendants(document.RootElement, "structureObjectRule"))
        {
            string? objPath = null;
            int allowedFlag = 1;
            string? objUse = null;
            BrexXPathVersion? versionOverride = null;
            var values = new List<BrexObjectValueRule>();

            foreach (XmlElementView child in ruleEl.Elements())
            {
                if (string.Equals(child.LocalName, "objectPath", StringComparison.Ordinal))
                {
                    if (objPath is not null)
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.DuplicateElement,
                            "S1000D_BREX_DUPLICATE_OBJECT_PATH",
                            "A BREX structureObjectRule must contain only one objectPath element.",
                            privacySafeDiagnostics);
                    }

                    string? flagText = child.GetAttribute("allowedObjectFlag");
                    allowedFlag = flagText switch
                    {
                        null or "1" => 1,
                        "0" => 0,
                        "2" => 2,
                        _ => throw S1000DDiagnostics.Create(
                            S1000DFailureKind.InvalidXml,
                            "S1000D_BREX_INVALID_FLAG",
                            "BREX objectPath allowedObjectFlag must be 0, 1, or 2.",
                            privacySafeDiagnostics),
                    };

                    string? pathQb = child.GetAttribute("queryBinding");
                    if (!string.IsNullOrEmpty(pathQb))
                        versionOverride = ParseQueryBinding(pathQb, privacySafeDiagnostics);

                    objPath = child.GetInnerText().Trim();
                    if (objPath.Length == 0)
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.MissingRequiredContent,
                            "S1000D_BREX_EMPTY_OBJECT_PATH",
                            "BREX objectPath element must not be empty.",
                            privacySafeDiagnostics);
                    }
                }
                else if (string.Equals(child.LocalName, "objectUse", StringComparison.Ordinal))
                {
                    objUse = child.GetInnerText().Trim();
                }
                else if (string.Equals(child.LocalName, "objectValue", StringComparison.Ordinal))
                {
                    string? allowed = child.GetAttribute("valueAllowed");
                    if (string.IsNullOrEmpty(allowed))
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.MissingRequiredContent,
                            "S1000D_BREX_EMPTY_OBJECT_VALUE",
                            "BREX objectValue element is missing valueAllowed.",
                            privacySafeDiagnostics);
                    }

                    string? formText = child.GetAttribute("valueForm");
                    BrexObjectValueForm form = formText switch
                    {
                        null or "single" => BrexObjectValueForm.SingleValue,
                        "range" => BrexObjectValueForm.Range,
                        "pattern" => BrexObjectValueForm.Pattern,
                        _ => throw S1000DDiagnostics.Create(
                            S1000DFailureKind.InvalidXml,
                            "S1000D_BREX_INVALID_VALUE_FORM",
                            "Unsupported BREX objectValue valueForm attribute.",
                            privacySafeDiagnostics),
                    };

                    values.Add(new BrexObjectValueRule(allowed, form));
                }
            }

            if (objPath is null)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.MissingRequiredContent,
                    "S1000D_BREX_MISSING_OBJECT_PATH",
                    "BREX structureObjectRule is missing required objectPath element.",
                    privacySafeDiagnostics);
            }

            rules.Add(new BrexRule(objPath, allowedFlag, values, objUse, versionOverride));
        }

        return new BrexDocument(selfDmc, parentBrex, rules, defaultVersion);
    }

    private static BrexXPathVersion ParseQueryBinding(string binding, bool privacySafe)
    {
        if (binding.StartsWith("xslt", StringComparison.OrdinalIgnoreCase))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.XsltProhibited,
                "S1000D_BREX_XSLT_PROHIBITED",
                "XSLT query bindings are prohibited in BREX validation.",
                privacySafe);
        }

        if (string.Equals(binding, "XPATH", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(binding, "XPATH1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(binding, "XPATH1.0", StringComparison.OrdinalIgnoreCase))
        {
            return BrexXPathVersion.XPath1;
        }

        if (string.Equals(binding, "XPATH2", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(binding, "XPATH2.0", StringComparison.OrdinalIgnoreCase))
        {
            return BrexXPathVersion.XPath2;
        }

        throw S1000DDiagnostics.Create(
            S1000DFailureKind.InvalidXPath,
            "S1000D_BREX_UNSUPPORTED_BINDING",
            "Unsupported BREX query binding.",
            privacySafe);
    }

    private static void RejectXsltConstructs(XmlElementView root, bool privacySafe)
    {
        var stack = new Stack<XmlElementView>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            XmlElementView current = stack.Pop();
            if (string.Equals(current.LocalName, "xslt", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(current.NamespaceUri, "http://www.w3.org/1999/XSL/Transform", StringComparison.OrdinalIgnoreCase))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.XsltProhibited,
                    "S1000D_BREX_XSLT_PROHIBITED",
                    "XSLT elements are prohibited in BREX data modules.",
                    privacySafe);
            }

            string? qb = current.GetAttribute("queryBinding");
            if (!string.IsNullOrEmpty(qb) && qb.StartsWith("xslt", StringComparison.OrdinalIgnoreCase))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.XsltProhibited,
                    "S1000D_BREX_XSLT_PROHIBITED",
                    "XSLT query bindings are prohibited in BREX validation.",
                    privacySafe);
            }

            foreach (XmlElementView child in current.Elements())
                stack.Push(child);
        }
    }
}

/// <summary>Configuration and safety quotas for <see cref="BrexValidator"/>.</summary>
public sealed class BrexValidationOptions
{
    /// <summary>Gets or sets the maximum number of chained <c>brexDmRef</c> layers allowed. Defaults to <c>8</c>.</summary>
    public int MaxBrexDepth { get; set; } = 8;

    /// <summary>Gets or sets the maximum total BREX rules evaluated per validation run. Defaults to <c>2,048</c>.</summary>
    public int MaxTotalRules { get; set; } = 2_048;

    /// <summary>Gets or sets the maximum XPath evaluation steps permitted across all BREX rules. Defaults to <c>500,000</c>.</summary>
    public long MaxXPathSteps { get; set; } = 500_000;

    /// <summary>Gets or sets the maximum number of findings recorded before stopping. Defaults to <c>256</c>.</summary>
    public int MaxFindings { get; set; } = 256;

    /// <summary>Gets or sets the XPath engine selection. Defaults to <see cref="BrexXPathVersion.Auto"/>.</summary>
    public BrexXPathVersion XPathVersion { get; set; } = BrexXPathVersion.Auto;

    /// <summary>Gets or sets optional namespace bindings used when evaluating BREX XPath rules.</summary>
    public XmlNamespaceContext? Namespaces { get; set; }

    /// <summary>Gets or sets an optional compiled ISO Schematron schema evaluated on the same parsed <see cref="XmlDocument"/>.</summary>
    public SchematronSchema? CompanionSchematron { get; set; }

    /// <summary>Gets or sets a cancellation token checked between BREX layers and rules.</summary>
    public CancellationToken CancellationToken { get; set; }

    /// <summary>Gets or sets a value indicating whether diagnostics redact raw XML content, paths, and URLs. Defaults to <see langword="true"/>.</summary>
    public bool PrivacySafeDiagnostics { get; set; } = true;

    internal void Validate()
    {
        if (MaxBrexDepth <= 0)
            throw new InvalidOperationException("MaxBrexDepth must be positive.");
        if (MaxTotalRules <= 0)
            throw new InvalidOperationException("MaxTotalRules must be positive.");
        if (MaxXPathSteps <= 0)
            throw new InvalidOperationException("MaxXPathSteps must be positive.");
        if (MaxFindings <= 0)
            throw new InvalidOperationException("MaxFindings must be positive.");
    }
}

/// <summary>Outcome of validating a data module against a layered BREX chain.</summary>
public sealed record BrexValidationResult(
    bool IsValid,
    int LayersEvaluated,
    int RulesEvaluated,
    long XPathStepsEvaluated,
    IReadOnlyList<S1000DDiagnostic> Diagnostics,
    bool Truncated = false);

/// <summary>Validates S1000D data modules against layered <c>&lt;brexDmRef&gt;</c> chains using XPath 1.0 and XPath 2.0 (zero XSLT).</summary>
public static class BrexValidator
{
    /// <summary>Validates <paramref name="dataModuleUtf8"/> against its layered BREX chain resolved by <paramref name="brexResolver"/>.</summary>
    public static BrexValidationResult Validate(
        ReadOnlySpan<byte> dataModuleUtf8,
        Func<DmcCode, ReadOnlyMemory<byte>?> brexResolver,
        BrexValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(brexResolver);
        BrexValidationOptions opts = options ?? new BrexValidationOptions();
        opts.Validate();
        using XmlDocument doc = ApplicabilityXmlHelper.ParseSafe(dataModuleUtf8, opts.PrivacySafeDiagnostics);
        return Validate(doc, brexResolver, opts);
    }

    /// <summary>Validates <paramref name="dataModuleDocument"/> against its layered BREX chain resolved by <paramref name="brexResolver"/>.</summary>
    public static BrexValidationResult Validate(
        XmlDocument dataModuleDocument,
        Func<DmcCode, ReadOnlyMemory<byte>?> brexResolver,
        BrexValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(dataModuleDocument);
        ArgumentNullException.ThrowIfNull(brexResolver);
        BrexValidationOptions opts = options ?? new BrexValidationOptions();
        opts.Validate();

        var diagnostics = new List<S1000DDiagnostic>();
        DmcCode? initialRef = BrexXmlHelpers.ExtractBrexDmRef(dataModuleDocument.RootElement, opts.PrivacySafeDiagnostics);
        if (initialRef is null)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.BrexReferenceNotFound,
                "S1000D_BREX_REF_MISSING",
                "Data module is missing a required brexDmRef reference.",
                opts.PrivacySafeDiagnostics);
        }

        List<BrexDocument> chain = ResolveBrexChain(initialRef, brexResolver, opts);
        var budget = new XmlXPathExecutionBudget(opts.MaxXPathSteps);
        var xpathDoc = XmlXPathDocument.Create(dataModuleDocument);
        var xpath1Options = new XmlXPathOptions { MaxEvaluationSteps = (int)Math.Min(int.MaxValue, opts.MaxXPathSteps) };
        var xpath1Context = new XmlXPathContext { Options = xpath1Options, Budget = budget, CancellationToken = opts.CancellationToken };
        var xpath2Options = new XmlXPath2Options { MaxEvaluationSteps = (int)Math.Min(int.MaxValue, opts.MaxXPathSteps) };
        var xpath2Context = new XmlXPath2Context { Options = xpath2Options, Budget = budget, CancellationToken = opts.CancellationToken };
        XmlNamespaceContext ns = opts.Namespaces ?? XmlNamespaceContext.Empty;
        var applicOpts = new ApplicabilityEvaluationOptions { PrivacySafeDiagnostics = opts.PrivacySafeDiagnostics };

        int totalRules = 0;
        for (int layer = 0; layer < chain.Count; layer++)
        {
            BrexDocument brex = chain[layer];
            for (int r = 0; r < brex.Rules.Count; r++)
            {
                opts.CancellationToken.ThrowIfCancellationRequested();
                if (++totalRules > opts.MaxTotalRules)
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.LimitExceeded,
                        "S1000D_BREX_MAX_RULES",
                        "Layered BREX chain exceeded maximum rule count.",
                        opts.PrivacySafeDiagnostics);
                }

                EvaluateRule(brex.Rules[r], r, brex.DefaultXPathVersion, xpathDoc, ns, xpath1Options, xpath1Context, xpath2Options, xpath2Context, applicOpts, opts, diagnostics);
                if (diagnostics.Count >= opts.MaxFindings)
                    return new BrexValidationResult(false, chain.Count, totalRules, budget.StepsEvaluated, diagnostics, Truncated: true);
            }
        }

        bool truncated = false;
        if (opts.CompanionSchematron is not null)
        {
            SchematronReport report;
            try
            {
                report = opts.CompanionSchematron.Validate(
                    dataModuleDocument,
                    new SchematronValidationOptions
                    {
                        MaxXPathSteps = Math.Max(1, opts.MaxXPathSteps - budget.StepsEvaluated),
                        MaxFindings = Math.Max(1, opts.MaxFindings - diagnostics.Count),
                        CancellationToken = opts.CancellationToken,
                    });
            }
            catch (Exception ex) when (ex is SchematronException or XmlXPathException or InvalidOperationException or FormatException)
            {
                throw S1000DDiagnostics.WrapUnexpected(
                    S1000DFailureKind.InvalidXml,
                    "S1000D_BREX_SCHEMATRON_ERROR",
                    "Companion Schematron validation failed safely.",
                    ex,
                    opts.PrivacySafeDiagnostics);
            }

            truncated = report.Truncated;
            foreach (SchematronFinding finding in report.Findings)
            {
                if (finding.Kind == SchematronFindingKind.FailedAssert)
                {
                    if (diagnostics.Count >= opts.MaxFindings)
                    {
                        truncated = true;
                        break;
                    }

                    diagnostics.Add(new S1000DDiagnostic(
                        S1000DFailureKind.InvalidXml,
                        "S1000D_BREX_SCHEMATRON_FAIL",
                        "Data module failed companion Schematron validation rule.",
                        ElementName: S1000DDiagnostics.SanitizeElementName(finding.AssertionId)));
                }
            }
        }

        return new BrexValidationResult(diagnostics.Count == 0, chain.Count, totalRules, budget.StepsEvaluated, diagnostics, truncated);
    }

    private static List<BrexDocument> ResolveBrexChain(
        DmcCode initialRef,
        Func<DmcCode, ReadOnlyMemory<byte>?> resolver,
        BrexValidationOptions opts)
    {
        var chain = new List<BrexDocument>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        DmcCode? current = initialRef;

        while (current is not null)
        {
            opts.CancellationToken.ThrowIfCancellationRequested();
            string key = current.ToCanonicalBaseCode();
            if (!visited.Add(key))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.BrexCycleDetected,
                    "S1000D_BREX_CYCLE",
                    "Detected a cycle in the brexDmRef inheritance chain.",
                    opts.PrivacySafeDiagnostics);
            }

            if (chain.Count >= opts.MaxBrexDepth)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.BrexDepthExceeded,
                    "S1000D_BREX_DEPTH_EXCEEDED",
                    "BREX inheritance chain exceeded maximum allowed depth.",
                    opts.PrivacySafeDiagnostics);
            }

            ReadOnlyMemory<byte>? bytes = resolver(current);
            if (bytes is null || bytes.Value.IsEmpty)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.BrexReferenceNotFound,
                    "S1000D_BREX_NOT_FOUND",
                    "Referenced BREX data module was not found in the CSDB.",
                    opts.PrivacySafeDiagnostics);
            }

            BrexDocument brex = BrexDocument.Parse(bytes.Value.Span, opts.PrivacySafeDiagnostics);
            chain.Add(brex);
            current = brex.ParentBrexDmRef;
        }

        return chain;
    }

    private static void EvaluateRule(
        BrexRule rule,
        int ruleIndex,
        BrexXPathVersion docDefaultVersion,
        XmlXPathDocument xpathDoc,
        XmlNamespaceContext ns,
        XmlXPathOptions xpath1Options,
        XmlXPathContext xpath1Context,
        XmlXPath2Options xpath2Options,
        XmlXPath2Context xpath2Context,
        ApplicabilityEvaluationOptions applicOpts,
        BrexValidationOptions opts,
        List<S1000DDiagnostic> diagnostics)
    {
        BrexXPathVersion engine = rule.XPathVersionOverride ??
            (opts.XPathVersion != BrexXPathVersion.Auto ? opts.XPathVersion : docDefaultVersion);

        IReadOnlyList<XmlXPathNode> matched;
        try
        {
            if (engine == BrexXPathVersion.XPath1)
            {
                XmlXPathExpression expr = XmlXPathExpression.Compile(rule.ObjectPath, ns, xpath1Options);
                matched = expr.EvaluateNodeSet(xpathDoc.RootNode, xpath1Context);
            }
            else
            {
                XmlXPath2Expression expr2 = XmlXPath2Expression.Compile(rule.ObjectPath, ns, xpath2Options);
                matched = expr2.EvaluateNodes(xpathDoc.RootNode, xpath2Context);
            }
        }
        catch (Exception ex) when (ex is XmlXPathException or FormatException or InvalidOperationException)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DFailureKind.InvalidXPath,
                "S1000D_BREX_XPATH_FAILED",
                "Failed to compile or evaluate a BREX objectPath expression.",
                ex,
                opts.PrivacySafeDiagnostics);
        }

        if (rule.AllowedObjectFlag == 0 && matched.Count > 0)
        {
            diagnostics.Add(new S1000DDiagnostic(
                S1000DFailureKind.InvalidXml,
                "S1000D_BREX_OBJECT_PROHIBITED",
                "Document contains an object prohibited by a BREX rule.",
                RuleIndex: ruleIndex,
                ElementName: S1000DDiagnostics.SanitizeElementName(matched[0].LocalName)));
            return;
        }

        if (rule.AllowedObjectFlag == 2 && matched.Count == 0)
        {
            diagnostics.Add(new S1000DDiagnostic(
                S1000DFailureKind.MissingRequiredContent,
                "S1000D_BREX_OBJECT_REQUIRED",
                "Document is missing an object required by a BREX rule.",
                RuleIndex: ruleIndex));
            return;
        }

        if (rule.AllowedValues.Count == 0)
            return;

        for (int i = 0; i < matched.Count; i++)
        {
            string actual = matched[i].StringValue;
            if (!MatchesAnyObjectValue(actual, rule.AllowedValues, applicOpts, opts.PrivacySafeDiagnostics))
            {
                diagnostics.Add(new S1000DDiagnostic(
                    S1000DFailureKind.InvalidXml,
                    "S1000D_BREX_VALUE_DISALLOWED",
                    "Document object value violates a BREX objectValue constraint.",
                    RuleIndex: ruleIndex,
                    ElementName: S1000DDiagnostics.SanitizeElementName(matched[i].LocalName)));
                if (diagnostics.Count >= opts.MaxFindings)
                    return;
            }
        }
    }

    private static bool MatchesAnyObjectValue(
        string actual,
        IReadOnlyList<BrexObjectValueRule> rules,
        ApplicabilityEvaluationOptions applicOpts,
        bool privacySafe)
    {
        for (int i = 0; i < rules.Count; i++)
        {
            BrexObjectValueRule rule = rules[i];
            switch (rule.ValueForm)
            {
                case BrexObjectValueForm.SingleValue:
                    if (string.Equals(actual, rule.ValueAllowed, StringComparison.Ordinal))
                        return true;
                    break;

                case BrexObjectValueForm.Range:
                    if (ApplicabilityEvaluator.MatchesValueSpecification(actual, rule.ValueAllowed, applicOpts))
                        return true;
                    break;

                case BrexObjectValueForm.Pattern:
                    if (ApplicabilityEvaluator.MatchesSafeRegex(actual, rule.ValueAllowed, privacySafe))
                        return true;
                    break;
            }
        }

        return false;
    }
}

internal static class BrexXmlHelpers
{
    private const string XLinkNs = "http://www.w3.org/1999/xlink";

    internal static DmcCode? TryExtractSelfDmCode(XmlElementView root, bool privacySafe)
    {
        foreach (XmlElementView el in ApplicabilityXmlHelper.EnumerateDescendants(root, "dmIdent"))
        {
            XmlElementView? dmCode = FindDirectChild(el, "dmCode");
            if (dmCode is XmlElementView codeEl)
            {
                try
                {
                    return DmcParser.ParseElement(
                        codeEl,
                        FindDirectChild(el, "issueInfo"),
                        FindDirectChild(el, "language"));
                }
                catch (S1000DException)
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.InvalidIdentifier,
                        "S1000D_BREX_SELF_DMC_INVALID",
                        "BREX module dmIdent contains an invalid dmCode.",
                        privacySafe);
                }
            }
        }

        return null;
    }

    internal static DmcCode? ExtractBrexDmRef(XmlElementView root, bool privacySafe)
    {
        DmcCode? found = null;
        foreach (XmlElementView brexRef in ApplicabilityXmlHelper.EnumerateDescendants(root, "brexDmRef"))
        {
            if (found is not null)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.DuplicateElement,
                    "S1000D_BREX_DUPLICATE_REF",
                    "Data module contains duplicate brexDmRef elements.",
                    privacySafe);
            }

            XmlElementView? dmRef = null;
            foreach (XmlElementView child in brexRef.Elements())
            {
                if (string.Equals(child.LocalName, "dmRef", StringComparison.Ordinal))
                {
                    if (dmRef is not null)
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.DuplicateElement,
                            "S1000D_BREX_DUPLICATE_DMREF",
                            "brexDmRef element contains duplicate dmRef children.",
                            privacySafe);
                    }

                    dmRef = child;
                }
            }

            if (dmRef is not XmlElementView refEl)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.MissingRequiredContent,
                    "S1000D_BREX_MISSING_DMREF",
                    "brexDmRef element is missing required dmRef child.",
                    privacySafe);
            }

            RejectExternalHrefIfPresent(refEl.GetAttribute("href", XLinkNs), privacySafe);
            RejectExternalHrefIfPresent(refEl.GetAttribute("href"), privacySafe);

            XmlElementView? ident = FindDirectChild(refEl, "dmRefIdent");
            XmlElementView? codeEl = ident is XmlElementView idEl ? FindDirectChild(idEl, "dmCode") : null;
            if (codeEl is not XmlElementView cEl)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.MissingRequiredContent,
                    "S1000D_BREX_MISSING_DMCODE",
                    "brexDmRef is missing required dmRefIdent/dmCode element.",
                    privacySafe);
            }

            found = DmcParser.ParseElement(
                cEl,
                FindDirectChild(ident!.Value, "issueInfo"),
                FindDirectChild(ident.Value, "language"));
        }

        return found;
    }

    private static void RejectExternalHrefIfPresent(string? href, bool privacySafe)
    {
        if (string.IsNullOrEmpty(href))
            return;

        ReadOnlySpan<char> trimmed = href.AsSpan().TrimStart();
        if (CsdbPathGuard.ContainsControlChars(href.AsSpan()) ||
            trimmed.IsEmpty ||
            CsdbPathGuard.HasUriScheme(trimmed) ||
            trimmed[0] is '/' or '\\' ||
            href.Contains("..", StringComparison.Ordinal))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.ExternalReferenceProhibited,
                "S1000D_BREX_EXTERNAL_REF",
                "External or traversing href is prohibited on brexDmRef.",
                privacySafe);
        }
    }

    private static XmlElementView? FindDirectChild(XmlElementView parent, string localName)
    {
        foreach (XmlElementView child in parent.Elements())
        {
            if (string.Equals(child.LocalName, localName, StringComparison.Ordinal))
                return child;
        }

        return null;
    }
}
