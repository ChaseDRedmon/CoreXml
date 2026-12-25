using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using CoreXml.Dom;

namespace CoreXml.S1000D;

/// <summary>S1000D applicability property categories.</summary>
public enum ApplicabilityPropertyType
{
    /// <summary>Product attribute defined in an ACT (<c>prodattr</c>).</summary>
    ProductAttribute = 0,
    /// <summary>Condition defined in a CCT (<c>condition</c>).</summary>
    Condition = 1,
}

/// <summary>Boolean combinator for an S1000D applicability evaluation node.</summary>
public enum ApplicabilityOperator
{
    /// <summary>All child nodes must evaluate to <see langword="true"/>.</summary>
    And = 0,
    /// <summary>At least one child node must evaluate to <see langword="true"/>.</summary>
    Or = 1,
    /// <summary>Negates the single child node result.</summary>
    Not = 2,
}

/// <summary>Base node for a parsed S1000D applicability expression tree.</summary>
public abstract record ApplicabilityNode;

/// <summary>Leaf assertion testing a product attribute or condition against a value specification (single, range <c>~</c>, or pipe-delimited list).</summary>
public sealed record ApplicabilityAssert(
    string PropertyIdent,
    ApplicabilityPropertyType PropertyType,
    string PropertyValues) : ApplicabilityNode;

/// <summary>Boolean combinator group (<c>and</c>, <c>or</c>, or <c>not</c>) over child applicability nodes.</summary>
public sealed record ApplicabilityGroup(
    ApplicabilityOperator Operator,
    IReadOnlyList<ApplicabilityNode> Children) : ApplicabilityNode;

/// <summary>Definition of a product attribute in an Applicability Cross-reference Table (ACT).</summary>
public sealed record ActPropertyDefinition(
    string Id,
    IReadOnlyList<string> AllowedValueSpecs,
    string? ValuePattern = null);

/// <summary>Parsed Applicability Cross-reference Table (ACT).</summary>
public sealed class ActTable
{
    private readonly Dictionary<string, ActPropertyDefinition> _attributes;

    /// <summary>Initializes an <see cref="ActTable"/>.</summary>
    public ActTable(IReadOnlyDictionary<string, ActPropertyDefinition> productAttributes)
    {
        ArgumentNullException.ThrowIfNull(productAttributes);
        _attributes = new Dictionary<string, ActPropertyDefinition>(productAttributes, StringComparer.Ordinal);
    }

    /// <summary>Gets the registered product attribute definitions.</summary>
    public IReadOnlyDictionary<string, ActPropertyDefinition> ProductAttributes => _attributes;

    /// <summary>Parses an ACT XML document using <see cref="XmlDocument"/> (DTDs rejected).</summary>
    public static ActTable Parse(ReadOnlySpan<byte> utf8Xml, bool privacySafeDiagnostics = true)
    {
        using XmlDocument doc = ApplicabilityXmlHelper.ParseSafe(utf8Xml, privacySafeDiagnostics);
        return Parse(doc, privacySafeDiagnostics);
    }

    /// <summary>Parses an ACT XML document.</summary>
    public static ActTable Parse(XmlDocument document, bool privacySafeDiagnostics = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        var attrs = new Dictionary<string, ActPropertyDefinition>(StringComparer.Ordinal);
        foreach (XmlElementView el in ApplicabilityXmlHelper.EnumerateDescendants(document.RootElement, "productAttribute"))
        {
            string? id = el.GetAttribute("id");
            if (string.IsNullOrEmpty(id))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.MissingRequiredContent,
                    "S1000D_ACT_MISSING_ID",
                    "ACT productAttribute element is missing a required id attribute.",
                    privacySafeDiagnostics);
            }

            if (attrs.ContainsKey(id))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.DuplicateElement,
                    "S1000D_ACT_DUPLICATE_ATTR",
                    "Duplicate productAttribute identifier in ACT.",
                    privacySafeDiagnostics);
            }

            var allowed = new List<string>();
            foreach (XmlElementView en in el.Elements())
            {
                if (string.Equals(en.LocalName, "enumeration", StringComparison.Ordinal))
                {
                    string? vals = en.GetAttribute("applicPropertyValues");
                    if (!string.IsNullOrEmpty(vals))
                        allowed.Add(vals);
                }
            }

            string? pattern = el.GetAttribute("valuePattern");
            attrs[id] = new ActPropertyDefinition(id, allowed, pattern);
        }

        return new ActTable(attrs);
    }
}

/// <summary>Definition of a condition type in a Conditions Cross-reference Table (CCT).</summary>
public sealed record CctConditionType(
    string Id,
    IReadOnlyList<string> AllowedValueSpecs,
    string? ValuePattern = null);

/// <summary>Definition of a condition in a Conditions Cross-reference Table (CCT).</summary>
public sealed record CctCondition(string Id, string ConditionTypeRefId);

/// <summary>Parsed Conditions Cross-reference Table (CCT).</summary>
public sealed class CctTable
{
    private readonly Dictionary<string, CctConditionType> _types;
    private readonly Dictionary<string, CctCondition> _conditions;

    /// <summary>Initializes a <see cref="CctTable"/>.</summary>
    public CctTable(
        IReadOnlyDictionary<string, CctConditionType> conditionTypes,
        IReadOnlyDictionary<string, CctCondition> conditions)
    {
        ArgumentNullException.ThrowIfNull(conditionTypes);
        ArgumentNullException.ThrowIfNull(conditions);
        _types = new Dictionary<string, CctConditionType>(conditionTypes, StringComparer.Ordinal);
        _conditions = new Dictionary<string, CctCondition>(conditions, StringComparer.Ordinal);
    }

    /// <summary>Gets the condition type definitions.</summary>
    public IReadOnlyDictionary<string, CctConditionType> ConditionTypes => _types;

    /// <summary>Gets the condition definitions.</summary>
    public IReadOnlyDictionary<string, CctCondition> Conditions => _conditions;

    /// <summary>Parses a CCT XML document using <see cref="XmlDocument"/> (DTDs rejected).</summary>
    public static CctTable Parse(ReadOnlySpan<byte> utf8Xml, bool privacySafeDiagnostics = true)
    {
        using XmlDocument doc = ApplicabilityXmlHelper.ParseSafe(utf8Xml, privacySafeDiagnostics);
        return Parse(doc, privacySafeDiagnostics);
    }

    /// <summary>Parses a CCT XML document.</summary>
    public static CctTable Parse(XmlDocument document, bool privacySafeDiagnostics = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        var types = new Dictionary<string, CctConditionType>(StringComparer.Ordinal);
        foreach (XmlElementView el in ApplicabilityXmlHelper.EnumerateDescendants(document.RootElement, "condType"))
        {
            string? id = el.GetAttribute("id");
            if (string.IsNullOrEmpty(id))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.MissingRequiredContent,
                    "S1000D_CCT_MISSING_TYPE_ID",
                    "CCT condType element is missing a required id attribute.",
                    privacySafeDiagnostics);
            }

            if (types.ContainsKey(id))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.DuplicateElement,
                    "S1000D_CCT_DUPLICATE_TYPE",
                    "Duplicate condType identifier in CCT.",
                    privacySafeDiagnostics);
            }

            var allowed = new List<string>();
            foreach (XmlElementView en in el.Elements())
            {
                if (string.Equals(en.LocalName, "enumeration", StringComparison.Ordinal))
                {
                    string? vals = en.GetAttribute("applicPropertyValues");
                    if (!string.IsNullOrEmpty(vals))
                        allowed.Add(vals);
                }
            }

            types[id] = new CctConditionType(id, allowed, el.GetAttribute("valuePattern"));
        }

        var conditions = new Dictionary<string, CctCondition>(StringComparer.Ordinal);
        foreach (XmlElementView el in ApplicabilityXmlHelper.EnumerateDescendants(document.RootElement, "cond"))
        {
            string? id = el.GetAttribute("id");
            string? typeRef = el.GetAttribute("condTypeRefId");
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(typeRef))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.MissingRequiredContent,
                    "S1000D_CCT_MISSING_COND_ATTR",
                    "CCT cond element is missing required id or condTypeRefId attribute.",
                    privacySafeDiagnostics);
            }

            if (!types.ContainsKey(typeRef))
            {
                if (conditions.ContainsKey(id))
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.DuplicateElement,
                        "S1000D_CCT_DUPLICATE_COND",
                        "Duplicate cond identifier in CCT.",
                        privacySafeDiagnostics);
                }

                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidApplicability,
                    "S1000D_CCT_UNKNOWN_TYPE",
                    "CCT cond element references an unknown condType.",
                    privacySafeDiagnostics);
            }

            if (!conditions.TryAdd(id, new CctCondition(id, typeRef)))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.DuplicateElement,
                    "S1000D_CCT_DUPLICATE_COND",
                    "Duplicate cond identifier in CCT.",
                    privacySafeDiagnostics);
            }
        }

        return new CctTable(types, conditions);
    }
}

/// <summary>Represents a product instance defined in a Product Cross-reference Table (PCT).</summary>
public sealed class PctProduct
{
    private readonly Dictionary<(ApplicabilityPropertyType Type, string Ident), string> _assignments;

    /// <summary>Initializes a <see cref="PctProduct"/>.</summary>
    public PctProduct(
        string id,
        IReadOnlyDictionary<(ApplicabilityPropertyType Type, string Ident), string> assignments)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(assignments);
        Id = id;
        _assignments = new Dictionary<(ApplicabilityPropertyType, string), string>(assignments);
    }

    /// <summary>Gets the product identifier.</summary>
    public string Id { get; }

    /// <summary>Gets the assigned property values keyed by property type and identifier.</summary>
    public IReadOnlyDictionary<(ApplicabilityPropertyType Type, string Ident), string> Assignments => _assignments;
}

/// <summary>Parsed Product Cross-reference Table (PCT).</summary>
public sealed class PctTable
{
    private readonly Dictionary<string, PctProduct> _products;

    /// <summary>Initializes a <see cref="PctTable"/>.</summary>
    public PctTable(IReadOnlyDictionary<string, PctProduct> products)
    {
        ArgumentNullException.ThrowIfNull(products);
        _products = new Dictionary<string, PctProduct>(products, StringComparer.Ordinal);
    }

    /// <summary>Gets the products registered in this PCT.</summary>
    public IReadOnlyDictionary<string, PctProduct> Products => _products;

    /// <summary>Parses a PCT XML document using <see cref="XmlDocument"/> (DTDs rejected).</summary>
    public static PctTable Parse(ReadOnlySpan<byte> utf8Xml, bool privacySafeDiagnostics = true)
    {
        using XmlDocument doc = ApplicabilityXmlHelper.ParseSafe(utf8Xml, privacySafeDiagnostics);
        return Parse(doc, privacySafeDiagnostics);
    }

    /// <summary>Parses a PCT XML document.</summary>
    public static PctTable Parse(XmlDocument document, bool privacySafeDiagnostics = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        var products = new Dictionary<string, PctProduct>(StringComparer.Ordinal);
        foreach (XmlElementView el in ApplicabilityXmlHelper.EnumerateDescendants(document.RootElement, "product"))
        {
            string? id = el.GetAttribute("id");
            if (string.IsNullOrEmpty(id))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.MissingRequiredContent,
                    "S1000D_PCT_MISSING_PRODUCT_ID",
                    "PCT product element is missing a required id attribute.",
                    privacySafeDiagnostics);
            }

            if (products.ContainsKey(id))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.DuplicateElement,
                    "S1000D_PCT_DUPLICATE_PRODUCT",
                    "Duplicate product identifier in PCT.",
                    privacySafeDiagnostics);
            }

            var assigns = new Dictionary<(ApplicabilityPropertyType, string), string>();
            foreach (XmlElementView child in el.Elements())
            {
                if (!string.Equals(child.LocalName, "assign", StringComparison.Ordinal))
                    continue;

                string? ident = child.GetAttribute("applicPropertyIdent");
                string? typeText = child.GetAttribute("applicPropertyType");
                string? val = child.GetAttribute("applicPropertyValue");
                if (string.IsNullOrEmpty(ident) || string.IsNullOrEmpty(typeText) || val is null)
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.MissingRequiredContent,
                        "S1000D_PCT_MISSING_ASSIGN",
                        "PCT assign element is missing required attributes.",
                        privacySafeDiagnostics);
                }

                ApplicabilityPropertyType type = ApplicabilityXmlHelper.ParsePropertyType(typeText, privacySafeDiagnostics);
                if (!assigns.TryAdd((type, ident), val))
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.DuplicateElement,
                        "S1000D_PCT_DUPLICATE_ASSIGN",
                        "Duplicate applicability assignment on PCT product.",
                        privacySafeDiagnostics);
                }
            }

            products[id] = new PctProduct(id, assigns);
        }

        return new PctTable(products);
    }
}

/// <summary>Safety quotas and cross-reference options for <see cref="ApplicabilityEvaluator"/>.</summary>
public sealed class ApplicabilityEvaluationOptions
{
    /// <summary>Gets or sets the maximum nesting depth permitted in applicability trees. Defaults to <c>32</c>.</summary>
    public int MaxDepth { get; set; } = 32;

    /// <summary>Gets or sets the maximum total AST nodes permitted in applicability trees. Defaults to <c>1024</c>.</summary>
    public int MaxNodes { get; set; } = 1024;

    /// <summary>Gets or sets the maximum number of pipe-delimited values allowed in a single assertion. Defaults to <c>256</c>.</summary>
    public int MaxValueAlternates { get; set; } = 256;

    /// <summary>Gets or sets the optional ACT used to validate product attributes.</summary>
    public ActTable? Act { get; set; }

    /// <summary>Gets or sets the optional CCT used to validate conditions.</summary>
    public CctTable? Cct { get; set; }

    /// <summary>Gets or sets a value indicating whether diagnostics redact raw XML values and paths. Defaults to <see langword="true"/>.</summary>
    public bool PrivacySafeDiagnostics { get; set; } = true;

    internal ApplicabilityEvaluationOptions ValidateAndClone()
    {
        if (MaxDepth is <= 0 or > 1024)
            throw new InvalidOperationException("MaxDepth must be between 1 and 1024.");
        if (MaxNodes <= 0)
            throw new InvalidOperationException("MaxNodes must be positive.");
        if (MaxValueAlternates <= 0)
            throw new InvalidOperationException("MaxValueAlternates must be positive.");

        return new ApplicabilityEvaluationOptions
        {
            MaxDepth = MaxDepth,
            MaxNodes = MaxNodes,
            MaxValueAlternates = MaxValueAlternates,
            Act = Act,
            Cct = Cct,
            PrivacySafeDiagnostics = PrivacySafeDiagnostics,
        };
    }
}

/// <summary>Result of evaluating an S1000D applicability expression.</summary>
/// <param name="IsApplicable">Whether the expression matched the supplied product/condition assignment.</param>
/// <param name="NodesEvaluated">Number of applicability AST nodes evaluated.</param>
public sealed record ApplicabilityEvaluationResult(bool IsApplicable, int NodesEvaluated);

/// <summary>Parses and evaluates S1000D <c>&lt;applic&gt;</c> boolean trees against PCT, ACT, and CCT tables.</summary>
public static class ApplicabilityEvaluator
{
    private static readonly TimeSpan s_regexTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>Parses an <c>&lt;applic&gt;</c> element into a validated <see cref="ApplicabilityNode"/> tree.</summary>
    public static ApplicabilityNode ParseApplicElement(XmlElementView applicElement, ApplicabilityEvaluationOptions? options = null)
    {
        ApplicabilityEvaluationOptions opts = (options ?? new ApplicabilityEvaluationOptions()).ValidateAndClone();

        if (!string.Equals(applicElement.LocalName, "applic", StringComparison.Ordinal))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.InvalidApplicability,
                "S1000D_APPLIC_ROOT",
                "Expected an applic element.",
                opts.PrivacySafeDiagnostics);
        }

        ApplicabilityNode? root = null;
        int nodeCount = 0;
        foreach (XmlElementView child in applicElement.Elements())
        {
            if (string.Equals(child.LocalName, "displayText", StringComparison.Ordinal))
                continue;

            if (string.Equals(child.LocalName, "evaluate", StringComparison.Ordinal) ||
                string.Equals(child.LocalName, "assert", StringComparison.Ordinal) ||
                string.Equals(child.LocalName, "not", StringComparison.Ordinal))
            {
                if (root is not null)
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.DuplicateElement,
                        "S1000D_APPLIC_MULTIPLE_ROOTS",
                        "An applic element must contain only one root evaluation expression.",
                        opts.PrivacySafeDiagnostics);
                }

                root = ParseNode(child, opts, depth: 1, ref nodeCount);
            }
        }

        if (root is null)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.MissingRequiredContent,
                "S1000D_APPLIC_EMPTY",
                "The applic element does not contain an assert or evaluate expression.",
                opts.PrivacySafeDiagnostics);
        }

        return root;
    }

    /// <summary>Evaluates an <see cref="ApplicabilityNode"/> tree against a PCT product instance.</summary>
    public static ApplicabilityEvaluationResult Evaluate(
        ApplicabilityNode expression,
        PctProduct product,
        ApplicabilityEvaluationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(product);
        return Evaluate(expression, product.Assignments, options);
    }

    /// <summary>Evaluates an <see cref="ApplicabilityNode"/> tree against an explicit property assignment map.</summary>
    public static ApplicabilityEvaluationResult Evaluate(
        ApplicabilityNode expression,
        IReadOnlyDictionary<(ApplicabilityPropertyType Type, string Ident), string> assignments,
        ApplicabilityEvaluationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(assignments);
        ApplicabilityEvaluationOptions opts = (options ?? new ApplicabilityEvaluationOptions()).ValidateAndClone();

        int evaluated = 0;
        bool result = EvalNode(expression, assignments, opts, depth: 1, ref evaluated);
        return new ApplicabilityEvaluationResult(result, evaluated);
    }

    private static ApplicabilityNode ParseNode(
        XmlElementView element,
        ApplicabilityEvaluationOptions opts,
        int depth,
        ref int nodeCount)
    {
        if (depth > opts.MaxDepth)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_APPLIC_MAX_DEPTH",
                "Applicability expression exceeded maximum allowed nesting depth.",
                opts.PrivacySafeDiagnostics);
        }

        if (++nodeCount > opts.MaxNodes)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_APPLIC_MAX_NODES",
                "Applicability expression exceeded maximum allowed node count.",
                opts.PrivacySafeDiagnostics);
        }

        if (string.Equals(element.LocalName, "assert", StringComparison.Ordinal))
        {
            string? ident = element.GetAttribute("applicPropertyIdent");
            string? typeText = element.GetAttribute("applicPropertyType");
            string? values = element.GetAttribute("applicPropertyValues");
            if (string.IsNullOrEmpty(ident) || string.IsNullOrEmpty(typeText) || string.IsNullOrEmpty(values))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.MissingRequiredContent,
                    "S1000D_APPLIC_ASSERT_ATTR",
                    "Applicability assert element is missing required attributes.",
                    opts.PrivacySafeDiagnostics);
            }

            ApplicabilityPropertyType propType = ApplicabilityXmlHelper.ParsePropertyType(typeText, opts.PrivacySafeDiagnostics);
            ValidateAgainstTables(ident, propType, values, opts);
            return new ApplicabilityAssert(ident, propType, values);
        }

        if (string.Equals(element.LocalName, "not", StringComparison.Ordinal))
        {
            var children = new List<ApplicabilityNode>();
            foreach (XmlElementView child in element.Elements())
            {
                children.Add(ParseNode(child, opts, depth + 1, ref nodeCount));
            }

            if (children.Count != 1)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidApplicability,
                    "S1000D_APPLIC_NOT_ARITY",
                    "Applicability not element must contain exactly one child expression.",
                    opts.PrivacySafeDiagnostics);
            }

            return new ApplicabilityGroup(ApplicabilityOperator.Not, children);
        }

        if (string.Equals(element.LocalName, "evaluate", StringComparison.Ordinal))
        {
            string? andOr = element.GetAttribute("andOr");
            ApplicabilityOperator op = andOr switch
            {
                "and" => ApplicabilityOperator.And,
                "or" => ApplicabilityOperator.Or,
                "not" => ApplicabilityOperator.Not,
                _ => throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidApplicability,
                    "S1000D_APPLIC_INVALID_OPERATOR",
                    "Applicability evaluate element has an invalid or missing andOr operator.",
                    opts.PrivacySafeDiagnostics),
            };

            var children = new List<ApplicabilityNode>();
            foreach (XmlElementView child in element.Elements())
            {
                children.Add(ParseNode(child, opts, depth + 1, ref nodeCount));
            }

            if (children.Count == 0 || (op == ApplicabilityOperator.Not && children.Count != 1))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidApplicability,
                    "S1000D_APPLIC_EMPTY_GROUP",
                    "Applicability evaluate element has invalid child count for its operator.",
                    opts.PrivacySafeDiagnostics);
            }

            return new ApplicabilityGroup(op, children);
        }

        throw S1000DDiagnostics.Create(
            S1000DFailureKind.InvalidApplicability,
            "S1000D_APPLIC_UNKNOWN_ELEMENT",
            "Applicability tree contains an unsupported element.",
            opts.PrivacySafeDiagnostics);
    }

    private static bool EvalNode(
        ApplicabilityNode node,
        IReadOnlyDictionary<(ApplicabilityPropertyType Type, string Ident), string> assignments,
        ApplicabilityEvaluationOptions opts,
        int depth,
        ref int evaluated)
    {
        if (depth > opts.MaxDepth)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_APPLIC_MAX_DEPTH",
                "Applicability evaluation exceeded maximum allowed nesting depth.",
                opts.PrivacySafeDiagnostics);
        }

        if (++evaluated > opts.MaxNodes)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_APPLIC_MAX_NODES",
                "Applicability evaluation exceeded maximum allowed node count.",
                opts.PrivacySafeDiagnostics);
        }

        if (node is ApplicabilityAssert assert)
        {
            ValidateAgainstTables(assert.PropertyIdent, assert.PropertyType, assert.PropertyValues, opts);
            if (!assignments.TryGetValue((assert.PropertyType, assert.PropertyIdent), out string? actual))
                return false;

            return MatchesValueSpecification(actual, assert.PropertyValues, opts);
        }

        if (node is ApplicabilityGroup group)
        {
            if (group.Children.Count == 0)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidApplicability,
                    "S1000D_APPLIC_EMPTY_GROUP",
                    "Applicability group contains no child expressions.",
                    opts.PrivacySafeDiagnostics);
            }

            switch (group.Operator)
            {
                case ApplicabilityOperator.And:
                    foreach (ApplicabilityNode child in group.Children)
                    {
                        if (!EvalNode(child, assignments, opts, depth + 1, ref evaluated))
                            return false;
                    }

                    return true;

                case ApplicabilityOperator.Or:
                    foreach (ApplicabilityNode child in group.Children)
                    {
                        if (EvalNode(child, assignments, opts, depth + 1, ref evaluated))
                            return true;
                    }

                    return false;

                case ApplicabilityOperator.Not:
                    if (group.Children.Count != 1)
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.InvalidApplicability,
                            "S1000D_APPLIC_NOT_ARITY",
                            "Applicability not operator requires exactly one child expression.",
                            opts.PrivacySafeDiagnostics);
                    }

                    return !EvalNode(group.Children[0], assignments, opts, depth + 1, ref evaluated);
            }
        }

        throw S1000DDiagnostics.Create(
            S1000DFailureKind.InvalidApplicability,
            "S1000D_APPLIC_UNKNOWN_NODE",
            "Unsupported applicability node kind.",
            opts.PrivacySafeDiagnostics);
    }

    private static void ValidateAgainstTables(
        string ident,
        ApplicabilityPropertyType propType,
        string valueSpec,
        ApplicabilityEvaluationOptions opts)
    {
        if (propType == ApplicabilityPropertyType.ProductAttribute && opts.Act is not null)
        {
            if (!opts.Act.ProductAttributes.TryGetValue(ident, out ActPropertyDefinition? def))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidApplicability,
                    "S1000D_ACT_UNKNOWN_ATTR",
                    "Applicability references a product attribute not defined in the ACT.",
                    opts.PrivacySafeDiagnostics);
            }

            ValidateSpecAgainstDomain(valueSpec, def.AllowedValueSpecs, def.ValuePattern, opts);
        }
        else if (propType == ApplicabilityPropertyType.Condition && opts.Cct is not null)
        {
            if (!opts.Cct.Conditions.TryGetValue(ident, out CctCondition? cond) ||
                !opts.Cct.ConditionTypes.TryGetValue(cond.ConditionTypeRefId, out CctConditionType? typeDef))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidApplicability,
                    "S1000D_CCT_UNKNOWN_COND",
                    "Applicability references a condition not defined in the CCT.",
                    opts.PrivacySafeDiagnostics);
            }

            ValidateSpecAgainstDomain(valueSpec, typeDef.AllowedValueSpecs, typeDef.ValuePattern, opts);
        }
    }

    private static void ValidateSpecAgainstDomain(
        string valueSpec,
        IReadOnlyList<string> allowedSpecs,
        string? pattern,
        ApplicabilityEvaluationOptions opts)
    {
        ReadOnlySpan<char> specSpan = valueSpec.AsSpan();
        if (specSpan.Count('|') + 1 > opts.MaxValueAlternates)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_APPLIC_MAX_ALTERNATES",
                "Applicability value list exceeded maximum alternate count.",
                opts.PrivacySafeDiagnostics);
        }

        if (allowedSpecs.Count == 0 && string.IsNullOrEmpty(pattern))
            return;

        foreach (Range partRange in specSpan.Split('|'))
        {
            ReadOnlySpan<char> part = specSpan[partRange];
            int tilde = part.IndexOf('~');
            if (tilde >= 0)
            {
                if (part[(tilde + 1)..].Contains('~'))
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.InvalidApplicability,
                        "S1000D_APPLIC_INVALID_RANGE",
                        "Applicability range contains multiple tilde separators.",
                        opts.PrivacySafeDiagnostics);
                }

                ReadOnlySpan<char> low = part[..tilde];
                ReadOnlySpan<char> high = part[(tilde + 1)..];
                if (low.IsEmpty || high.IsEmpty)
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.InvalidApplicability,
                        "S1000D_APPLIC_INVALID_RANGE",
                        "Applicability range is missing a bound.",
                        opts.PrivacySafeDiagnostics);
                }

                if (IsNumericSyntax(low) || IsNumericSyntax(high))
                {
                    if (!XmlScalar.TryParseExactDecimal(low, out decimal lowDec) ||
                        !XmlScalar.TryParseExactDecimal(high, out decimal highDec))
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.InvalidApplicability,
                            "S1000D_APPLIC_RANGE_PRECISION",
                            "Applicability numeric range exceeds exact decimal precision or is invalid.",
                            opts.PrivacySafeDiagnostics);
                    }

                    if (lowDec > highDec)
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.InvalidApplicability,
                            "S1000D_APPLIC_RANGE_ORDER",
                            "Applicability numeric range lower bound exceeds upper bound.",
                            opts.PrivacySafeDiagnostics);
                    }
                }
                else if (low.SequenceCompareTo(high) > 0)
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.InvalidApplicability,
                        "S1000D_APPLIC_RANGE_ORDER",
                        "Applicability range lower bound exceeds upper bound.",
                        opts.PrivacySafeDiagnostics);
                }

                continue;
            }

            if (allowedSpecs.Count > 0)
            {
                bool ok = false;
                for (int i = 0; i < allowedSpecs.Count; i++)
                {
                    if (MatchesValueSpecification(part, allowedSpecs[i].AsSpan(), opts))
                    {
                        ok = true;
                        break;
                    }
                }

                if (!ok)
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.InvalidApplicability,
                        "S1000D_APPLIC_VALUE_OUT_OF_DOMAIN",
                        "Applicability assertion value is outside the declared cross-reference table domain.",
                        opts.PrivacySafeDiagnostics);
                }
            }

            if (!string.IsNullOrEmpty(pattern) && !MatchesSafeRegex(part, pattern, opts.PrivacySafeDiagnostics))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidApplicability,
                    "S1000D_APPLIC_VALUE_PATTERN",
                    "Applicability assertion value does not match the declared pattern.",
                    opts.PrivacySafeDiagnostics);
            }
        }
    }

    internal static bool MatchesValueSpecification(string actual, string spec, ApplicabilityEvaluationOptions opts) =>
        MatchesValueSpecification(actual.AsSpan(), spec.AsSpan(), opts);

    internal static bool MatchesValueSpecification(ReadOnlySpan<char> actual, ReadOnlySpan<char> spec, ApplicabilityEvaluationOptions opts)
    {
        if (spec.Count('|') + 1 > opts.MaxValueAlternates)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_APPLIC_MAX_ALTERNATES",
                "Applicability value list exceeded maximum alternate count.",
                opts.PrivacySafeDiagnostics);
        }

        foreach (Range candidateRange in spec.Split('|'))
        {
            ReadOnlySpan<char> candidate = spec[candidateRange];
            int tilde = candidate.IndexOf('~');
            if (tilde < 0)
            {
                if (actual.SequenceEqual(candidate))
                    return true;
                continue;
            }

            if (candidate[(tilde + 1)..].Contains('~'))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidApplicability,
                    "S1000D_APPLIC_INVALID_RANGE",
                    "Applicability range contains multiple tilde separators.",
                    opts.PrivacySafeDiagnostics);
            }

            ReadOnlySpan<char> low = candidate[..tilde];
            ReadOnlySpan<char> high = candidate[(tilde + 1)..];
            if (low.IsEmpty || high.IsEmpty)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidApplicability,
                    "S1000D_APPLIC_INVALID_RANGE",
                    "Applicability range is missing a bound.",
                    opts.PrivacySafeDiagnostics);
            }

            if (TryCompareExactDecimalRange(actual, low, high, opts.PrivacySafeDiagnostics, out bool numericMatch))
            {
                if (numericMatch)
                    return true;
            }
            else if (low.SequenceCompareTo(high) <= 0 &&
                     actual.SequenceCompareTo(low) >= 0 &&
                     actual.SequenceCompareTo(high) <= 0)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryCompareExactDecimalRange(ReadOnlySpan<char> actual, ReadOnlySpan<char> low, ReadOnlySpan<char> high, bool privacySafe, out bool inRange)
    {
        inRange = false;
        bool lowNumeric = IsNumericSyntax(low);
        bool highNumeric = IsNumericSyntax(high);
        if (lowNumeric || highNumeric)
        {
            if (!XmlScalar.TryParseExactDecimal(low, out decimal lowDec) ||
                !XmlScalar.TryParseExactDecimal(high, out decimal highDec))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.InvalidApplicability,
                    "S1000D_APPLIC_RANGE_PRECISION",
                    "Applicability numeric range exceeds exact decimal precision or is invalid.",
                    privacySafe);
            }

            if (!XmlScalar.TryParseExactDecimal(actual, out decimal actualDec))
                return true; // Bounds are numeric, non-numeric actual is outside numeric range.

            if (lowDec > highDec)
                return true;

            inRange = actualDec >= lowDec && actualDec <= highDec;
            return true;
        }

        return false;
    }

    internal static bool IsNumericSyntax(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
            return false;

        int start = text[0] is '+' or '-' ? 1 : 0;
        if (start >= text.Length)
            return false;

        bool seenDot = false;
        bool seenDigit = false;
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '.')
            {
                if (seenDot)
                    return false;
                seenDot = true;
            }
            else if (c is >= '0' and <= '9')
            {
                seenDigit = true;
            }
            else
            {
                return false;
            }
        }

        return seenDigit;
    }

    private const int MaxRegexPatternLength = 256;
    private const int MaxRegexQuantifierBound = 1024;
    private const int MaxCachedRegexCount = 64;
    private static readonly ConcurrentDictionary<string, Regex> s_regexCache = new(StringComparer.Ordinal);

    internal static bool MatchesSafeRegex(ReadOnlySpan<char> input, string pattern, bool privacySafe)
    {
        if (pattern.Length > MaxRegexPatternLength)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_PATTERN_TOO_LONG",
                "Regular expression pattern exceeds the maximum allowed length.",
                privacySafe);
        }

        ValidateSafeRegexPattern(pattern, privacySafe);

        try
        {
            if (!s_regexCache.TryGetValue(pattern, out Regex? regex))
            {
                regex = new Regex(
                    pattern,
                    RegexOptions.NonBacktracking | RegexOptions.CultureInvariant,
                    s_regexTimeout);
                if (s_regexCache.Count >= MaxCachedRegexCount)
                    s_regexCache.Clear();
                s_regexCache.TryAdd(pattern, regex);
            }
            return regex.IsMatch(input);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.InvalidApplicability,
                "S1000D_PATTERN_INVALID",
                "Regular expression pattern is invalid or exceeded execution limits.",
                privacySafe,
                ex);
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private struct RegexGroupFrame(bool savedIgnoreWs)
    {
        public long BranchSum;
        public long MaxBranch;
        public long LastAtom;
        public readonly bool SavedIgnoreWs = savedIgnoreWs;
    }

    private static void ValidateSafeRegexPattern(string pattern, bool privacySafe)
    {
        int charClassDepth = 0;
        bool hasElement = false;
        bool prevWasAtom = false;
        bool inRange = false;
        bool expectingClosingBracket = false;
        bool ignoreWs = false;
        var groupStack = new List<RegexGroupFrame>(4) { new(savedIgnoreWs: false) };

        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            bool inCharClass = charClassDepth > 0;

            if (inCharClass && expectingClosingBracket)
            {
                if (c != ']')
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.InvalidApplicability,
                        "S1000D_PATTERN_INVALID",
                        "Regular expression pattern contains an invalid character class subtraction.",
                        privacySafe);
                }

                charClassDepth--;
                if (charClassDepth == 0)
                {
                    expectingClosingBracket = false;
                    RecordSafeRegexAtom(groupStack, 1L, privacySafe);
                }
                continue;
            }

            if (c == '\\')
            {
                if (i + 1 >= pattern.Length)
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.InvalidApplicability,
                        "S1000D_PATTERN_INVALID",
                        "Regular expression pattern contains a trailing escape.",
                        privacySafe);
                }

                char next = pattern[++i];
                if (!inCharClass && ((uint)(next - '1') <= 8 || next == 'k'))
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.InvalidApplicability,
                        "S1000D_PATTERN_INVALID",
                        "Regular expression backreferences are not supported.",
                        privacySafe);
                }

                bool isMultiCharEscape = next is 'd' or 'D' or 's' or 'S' or 'w' or 'W' or 'p' or 'P';
                bool isAnchorEscape = !inCharClass && next is 'b' or 'B' or 'A' or 'Z' or 'z' or 'G';
                if (next == 'c')
                {
                    if (i + 1 >= pattern.Length)
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.InvalidApplicability,
                            "S1000D_PATTERN_INVALID",
                            "Regular expression pattern contains an incomplete control-character escape.",
                            privacySafe);
                    }
                    i++;
                }
                else if (next is 'p' or 'P' && i + 1 < pattern.Length && pattern[i + 1] == '{')
                {
                    int close = pattern.AsSpan(i + 1).IndexOf('}');
                    if (close < 0)
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.InvalidApplicability,
                            "S1000D_PATTERN_INVALID",
                            "Regular expression pattern contains an unterminated Unicode property escape.",
                            privacySafe);
                    }
                    i += close + 1;
                }
                else if (next == 'x' && i + 2 < pattern.Length && IsAsciiHex(pattern[i + 1]) && IsAsciiHex(pattern[i + 2]))
                {
                    i += 2;
                }
                else if (next == 'u' && i + 4 < pattern.Length &&
                         IsAsciiHex(pattern[i + 1]) && IsAsciiHex(pattern[i + 2]) &&
                         IsAsciiHex(pattern[i + 3]) && IsAsciiHex(pattern[i + 4]))
                {
                    i += 4;
                }

                if (inCharClass)
                {
                    hasElement = true;
                    if (inRange)
                    {
                        inRange = false;
                        prevWasAtom = false;
                    }
                    else
                    {
                        prevWasAtom = !isMultiCharEscape;
                    }
                }
                else if (!isAnchorEscape)
                {
                    RecordSafeRegexAtom(groupStack, 1L, privacySafe);
                }
                continue;
            }

            if (inCharClass)
            {
                if (c == ']')
                {
                    if (!hasElement)
                    {
                        hasElement = true;
                        prevWasAtom = true;
                        continue;
                    }

                    charClassDepth--;
                    if (charClassDepth > 0)
                    {
                        expectingClosingBracket = true;
                    }
                    else
                    {
                        hasElement = false;
                        prevWasAtom = false;
                        inRange = false;
                        RecordSafeRegexAtom(groupStack, 1L, privacySafe);
                    }
                    continue;
                }

                if (c == '-' && !inRange)
                {
                    if (hasElement && i + 1 < pattern.Length && pattern[i + 1] == '[')
                    {
                        charClassDepth++;
                        hasElement = false;
                        prevWasAtom = false;
                        inRange = false;
                        i++;
                        if (i + 1 < pattern.Length && pattern[i + 1] == '^')
                            i++;
                        continue;
                    }

                    if (prevWasAtom && i + 1 < pattern.Length && pattern[i + 1] != ']')
                    {
                        inRange = true;
                        prevWasAtom = false;
                        continue;
                    }

                    hasElement = true;
                    prevWasAtom = true;
                    continue;
                }

                hasElement = true;
                if (inRange)
                {
                    inRange = false;
                    prevWasAtom = false;
                }
                else
                {
                    prevWasAtom = true;
                }
                continue;
            }

            if (ignoreWs)
            {
                if (c == '#')
                {
                    int nl = pattern.AsSpan(i + 1).IndexOf('\n');
                    i = nl >= 0 ? i + 1 + nl : pattern.Length - 1;
                    continue;
                }

                if (char.IsWhiteSpace(c))
                    continue;
            }

            if (c == '[')
            {
                charClassDepth = 1;
                hasElement = false;
                prevWasAtom = false;
                inRange = false;
                expectingClosingBracket = false;
                if (i + 1 < pattern.Length && pattern[i + 1] == '^')
                    i++;
                continue;
            }

            if (c == '(')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '?')
                {
                    if (i + 2 >= pattern.Length)
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.InvalidApplicability,
                            "S1000D_PATTERN_INVALID",
                            "Regular expression pattern contains an incomplete group construct.",
                            privacySafe);
                    }

                    char kind = pattern[i + 2];
                    if (kind == '#')
                    {
                        int close = pattern.AsSpan(i + 3).IndexOf(')');
                        if (close < 0)
                        {
                            throw S1000DDiagnostics.Create(
                                S1000DFailureKind.InvalidApplicability,
                                "S1000D_PATTERN_INVALID",
                                "Regular expression pattern contains an unterminated comment.",
                                privacySafe);
                        }
                        i += 3 + close;
                        continue;
                    }

                    if (kind is '=' or '!' or '>' or '(')
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.InvalidApplicability,
                            "S1000D_PATTERN_INVALID",
                            "Regular expression pattern contains an unsupported group construct.",
                            privacySafe);
                    }

                    if (kind == '<')
                    {
                        if (i + 3 < pattern.Length && pattern[i + 3] is '=' or '!')
                        {
                            throw S1000DDiagnostics.Create(
                                S1000DFailureKind.InvalidApplicability,
                                "S1000D_PATTERN_INVALID",
                                "Regular expression pattern contains an unsupported lookbehind construct.",
                                privacySafe);
                        }

                        int closeAngle = pattern.AsSpan(i + 3).IndexOf('>');
                        if (closeAngle < 0)
                        {
                            throw S1000DDiagnostics.Create(
                                S1000DFailureKind.InvalidApplicability,
                                "S1000D_PATTERN_INVALID",
                                "Regular expression pattern contains an unterminated named group.",
                                privacySafe);
                        }

                        groupStack.Add(new RegexGroupFrame(ignoreWs));
                        i += 3 + closeAngle;
                        continue;
                    }

                    if (kind == '\'')
                    {
                        int closeQuote = pattern.AsSpan(i + 3).IndexOf('\'');
                        if (closeQuote < 0)
                        {
                            throw S1000DDiagnostics.Create(
                                S1000DFailureKind.InvalidApplicability,
                                "S1000D_PATTERN_INVALID",
                                "Regular expression pattern contains an unterminated named group.",
                                privacySafe);
                        }

                        groupStack.Add(new RegexGroupFrame(ignoreWs));
                        i += 3 + closeQuote;
                        continue;
                    }

                    int optPos = i + 2;
                    bool nextIgnoreWs = ignoreWs;
                    ScanInlineRegexOptions(pattern, ref optPos, ref nextIgnoreWs);
                    if (optPos >= pattern.Length)
                    {
                        throw S1000DDiagnostics.Create(
                            S1000DFailureKind.InvalidApplicability,
                            "S1000D_PATTERN_INVALID",
                            "Regular expression pattern contains an unterminated inline option construct.",
                            privacySafe);
                    }

                    if (pattern[optPos] == ')')
                    {
                        ignoreWs = nextIgnoreWs;
                        i = optPos;
                        continue;
                    }

                    if (pattern[optPos] == ':')
                    {
                        groupStack.Add(new RegexGroupFrame(ignoreWs));
                        ignoreWs = nextIgnoreWs;
                        i = optPos;
                        continue;
                    }

                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.InvalidApplicability,
                        "S1000D_PATTERN_INVALID",
                        "Regular expression pattern contains an unsupported inline option construct.",
                        privacySafe);
                }

                groupStack.Add(new RegexGroupFrame(ignoreWs));
                continue;
            }

            if (c == ')')
            {
                if (groupStack.Count <= 1)
                {
                    throw S1000DDiagnostics.Create(
                        S1000DFailureKind.InvalidApplicability,
                        "S1000D_PATTERN_INVALID",
                        "Regular expression pattern contains unbalanced parentheses.",
                        privacySafe);
                }

                RegexGroupFrame closed = groupStack[^1];
                groupStack.RemoveAt(groupStack.Count - 1);
                ignoreWs = closed.SavedIgnoreWs;
                long groupCost = Math.Max(1L, Math.Max(closed.MaxBranch, closed.BranchSum));
                RecordSafeRegexAtom(groupStack, groupCost, privacySafe);
                continue;
            }

            if (c == '|')
            {
                RegexGroupFrame current = groupStack[^1];
                if (current.BranchSum > current.MaxBranch)
                    current.MaxBranch = current.BranchSum;
                current.BranchSum = 0;
                current.LastAtom = 0;
                groupStack[^1] = current;
                continue;
            }

            if (c is '^' or '$')
                continue;

            if (c is '?' or '*' or '+')
                continue;

            if (c == '{')
            {
                int pos = i + 1;
                if (TryParseRegexQuantifierBound(pattern, ref pos, out long minBound))
                {
                    bool exceeded = minBound > MaxRegexQuantifierBound;
                    long effectiveBound = minBound;
                    if (pos < pattern.Length && pattern[pos] == ',')
                    {
                        pos++;
                        if (pos < pattern.Length && pattern[pos] != '}')
                        {
                            if (!TryParseRegexQuantifierBound(pattern, ref pos, out long maxBound))
                            {
                                RecordSafeRegexAtom(groupStack, 1L, privacySafe);
                                continue;
                            }
                            if (maxBound > MaxRegexQuantifierBound)
                                exceeded = true;
                            if (maxBound > effectiveBound)
                                effectiveBound = maxBound;
                        }
                    }

                    if (pos < pattern.Length && pattern[pos] == '}')
                    {
                        if (exceeded)
                        {
                            throw S1000DDiagnostics.Create(
                                S1000DFailureKind.LimitExceeded,
                                "S1000D_PATTERN_QUANTIFIER_LIMIT",
                                "Regular expression quantifier bound exceeds the maximum allowed limit.",
                                privacySafe);
                        }

                        ApplySafeRegexQuantifier(groupStack, Math.Max(1L, effectiveBound), privacySafe);
                        i = pos;
                        continue;
                    }
                }
            }

            RecordSafeRegexAtom(groupStack, 1L, privacySafe);
        }

        if (charClassDepth != 0 || groupStack.Count != 1)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.InvalidApplicability,
                "S1000D_PATTERN_INVALID",
                "Regular expression pattern contains unbalanced brackets or parentheses.",
                privacySafe);
        }
    }

    private static void ScanInlineRegexOptions(string pattern, ref int pos, ref bool ignoreWs)
    {
        bool negate = false;
        while (pos < pattern.Length)
        {
            char c = pattern[pos];
            if (c == '-')
            {
                negate = true;
            }
            else if (c == '+')
            {
                negate = false;
            }
            else
            {
                char lower = (char)(c | 0x20);
                if (lower is not ('i' or 'm' or 'n' or 's' or 'x'))
                    return;
                if (lower == 'x')
                    ignoreWs = !negate;
            }
            pos++;
        }
    }

    private static bool IsAsciiHex(char c) =>
        c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');

    private static void RecordSafeRegexAtom(List<RegexGroupFrame> groupStack, long atomCost, bool privacySafe)
    {
        RegexGroupFrame frame = groupStack[^1];
        frame.LastAtom = atomCost;
        frame.BranchSum = SaturatingRegexAdd(frame.BranchSum, atomCost);
        if (frame.BranchSum > MaxRegexQuantifierBound)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_PATTERN_QUANTIFIER_LIMIT",
                "Regular expression quantifier bound exceeds the maximum allowed limit.",
                privacySafe);
        }
        groupStack[^1] = frame;
    }

    private static void ApplySafeRegexQuantifier(List<RegexGroupFrame> groupStack, long bound, bool privacySafe)
    {
        RegexGroupFrame frame = groupStack[^1];
        long prevAtom = frame.LastAtom > 0 ? frame.LastAtom : 1L;
        long multiplied = SaturatingRegexMultiply(prevAtom, bound);
        long baseWithoutPrev = frame.LastAtom > 0 ? frame.BranchSum - frame.LastAtom : frame.BranchSum;
        long newBranchSum = SaturatingRegexAdd(baseWithoutPrev, multiplied);
        if (multiplied > MaxRegexQuantifierBound || newBranchSum > MaxRegexQuantifierBound)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.LimitExceeded,
                "S1000D_PATTERN_QUANTIFIER_LIMIT",
                "Regular expression quantifier bound exceeds the maximum allowed limit.",
                privacySafe);
        }

        frame.LastAtom = multiplied;
        frame.BranchSum = newBranchSum;
        groupStack[^1] = frame;
    }

    private static long SaturatingRegexAdd(long a, long b)
    {
        if (a > MaxRegexQuantifierBound || b > MaxRegexQuantifierBound)
            return MaxRegexQuantifierBound + 1L;
        long sum = a + b;
        return sum > MaxRegexQuantifierBound ? MaxRegexQuantifierBound + 1L : sum;
    }

    private static long SaturatingRegexMultiply(long a, long b)
    {
        if (a <= 0 || b <= 0)
            return 0;
        if (a > MaxRegexQuantifierBound || b > MaxRegexQuantifierBound || a > MaxRegexQuantifierBound / b)
            return MaxRegexQuantifierBound + 1L;
        return a * b;
    }

    private static bool TryParseRegexQuantifierBound(string pattern, ref int pos, out long value)
    {
        value = 0;
        int start = pos;
        while (pos < pattern.Length && pattern[pos] is >= '0' and <= '9')
        {
            int digit = pattern[pos] - '0';
            if (value <= MaxRegexQuantifierBound)
                value = (value * 10) + digit;
            pos++;
        }
        return pos > start;
    }
}

internal static class ApplicabilityXmlHelper
{
    internal static XmlDocument ParseSafe(ReadOnlySpan<byte> utf8Xml, bool privacySafe)
    {
        try
        {
            return XmlDocument.Parse(utf8Xml, new Utf8XmlReaderOptions { MaxDepth = 64 });
        }
        catch (Exception ex)
        {
            throw S1000DDiagnostics.WrapUnexpected(
                S1000DDiagnostics.ClassifyXmlException(ex),
                "S1000D_XML_PARSE_FAILED",
                "Failed to parse S1000D XML document safely.",
                ex,
                privacySafe);
        }
    }

    internal static ApplicabilityPropertyType ParsePropertyType(string value, bool privacySafe) =>
        value switch
        {
            "prodattr" => ApplicabilityPropertyType.ProductAttribute,
            "condition" => ApplicabilityPropertyType.Condition,
            _ => throw S1000DDiagnostics.Create(
                S1000DFailureKind.InvalidApplicability,
                "S1000D_APPLIC_INVALID_PROP_TYPE",
                "Unsupported applicability property type.",
                privacySafe),
        };

    internal static IEnumerable<XmlElementView> EnumerateDescendants(XmlElementView root, string localName)
    {
        var stack = new Stack<XmlElementView>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            XmlElementView current = stack.Pop();
            if (string.Equals(current.LocalName, localName, StringComparison.Ordinal))
                yield return current;

            var children = new List<XmlElementView>();
            foreach (XmlElementView child in current.Elements())
                children.Add(child);

            for (int i = children.Count - 1; i >= 0; i--)
                stack.Push(children[i]);
        }
    }
}
