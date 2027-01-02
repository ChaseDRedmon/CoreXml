using CoreXml.XPath;
using CoreXml.XPath2;

namespace CoreXml.CodeLists;

/// <summary>Selects the XPath engine used to compile and evaluate OASIS CVA 1.0 contexts.</summary>
public enum CvaXPathVersion
{
    /// <summary>Honors the CVA document's <c>queryBinding</c> attribute, defaulting to XPath 1.0.</summary>
    Auto = 0,

    /// <summary>Forces XPath 1.0 evaluation via <see cref="XmlXPathExpression"/>.</summary>
    XPath10 = 1,

    /// <summary>Forces XPath 2.0 evaluation via <see cref="XmlXPath2Expression"/>.</summary>
    XPath20 = 2,
}

/// <summary>Compilation options for <see cref="CvaCompiler"/>.</summary>
public sealed class CvaOptions
{
    /// <summary>Gets or sets the maximum permitted UTF-8 byte size for a CVA document (default 8 MiB).</summary>
    public long MaxBytes { get; set; } = 8L * 1024 * 1024;

    /// <summary>Gets or sets the maximum XML nesting depth (default 64).</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum number of value-list declarations (default 1,024).</summary>
    public int MaxValueLists { get; set; } = 1_024;

    /// <summary>Gets or sets the maximum number of context rules (default 4,096).</summary>
    public int MaxContexts { get; set; } = 4_096;

    /// <summary>Gets or sets the maximum permitted <c>Include</c> nesting depth (default 8).</summary>
    public int MaxIncludeDepth { get; set; } = 8;

    /// <summary>Gets or sets the maximum total number of <c>Include</c> documents processed across a compilation (default 64).</summary>
    public int MaxIncludedDocuments { get; set; } = 64;

    /// <summary>Gets or sets the XPath version policy (default <see cref="CvaXPathVersion.Auto"/>).</summary>
    public CvaXPathVersion XPathVersion { get; set; } = CvaXPathVersion.Auto;

    /// <summary>Gets or sets optional XPath 1.0 compilation/execution options.</summary>
    public XmlXPathOptions? XPath1Options { get; set; }

    /// <summary>Gets or sets optional XPath 2.0 compilation/execution options.</summary>
    public XmlXPath2Options? XPath2Options { get; set; }

    /// <summary>Gets or sets optional handler for resolving CVA <c>&lt;Include uri="..."/&gt;</c> documents (fail-closed when <see langword="null"/>).</summary>
    public Func<string, ReadOnlyMemory<byte>?>? IncludeResolver { get; set; }

    /// <summary>Gets or sets whether to trim leading/trailing XML whitespace on evaluated node values before lookup (default <see langword="true"/>).</summary>
    public bool TrimCodeValues { get; set; } = true;

    internal CvaOptions ValidateAndClone()
    {
        if (MaxBytes <= 0 || MaxDepth <= 0 || MaxValueLists <= 0 || MaxContexts <= 0 || MaxIncludeDepth <= 0 || MaxIncludedDocuments <= 0)
            throw new CodeListsException("CvaOptions limits must all be positive.", CodeListsFailureKind.InvalidDocument);

        return new CvaOptions
        {
            MaxBytes = MaxBytes,
            MaxDepth = MaxDepth,
            MaxValueLists = MaxValueLists,
            MaxContexts = MaxContexts,
            MaxIncludeDepth = MaxIncludeDepth,
            MaxIncludedDocuments = MaxIncludedDocuments,
            XPathVersion = XPathVersion,
            XPath1Options = XPath1Options,
            XPath2Options = XPath2Options,
            IncludeResolver = IncludeResolver,
            TrimCodeValues = TrimCodeValues,
        };
    }
}

/// <summary>Runtime validation options for <see cref="CvaValidator"/>.</summary>
public sealed class CvaValidationOptions
{
    /// <summary>Gets or sets the maximum number of violations recorded before truncating (default 1,000).</summary>
    public int MaxDiagnostics { get; set; } = 1_000;

    /// <summary>Gets or sets optional XPath 1.0 execution options.</summary>
    public XmlXPathOptions? XPath1Options { get; set; }

    /// <summary>Gets or sets optional XPath 2.0 execution options.</summary>
    public XmlXPath2Options? XPath2Options { get; set; }

    /// <summary>Gets or sets a cancellation token checked during rule evaluation.</summary>
    public CancellationToken CancellationToken { get; set; }
}

/// <summary>Describes a compiled CVA <c>ValueList</c> bound to a <see cref="CodeListTable"/>.</summary>
public sealed class CvaValueList
{
    /// <summary>Initializes a new <see cref="CvaValueList"/>.</summary>
    public CvaValueList(string id, string uri, string? keyColumnId, CodeListTable table)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(table);
        Id = id;
        Uri = uri;
        KeyColumnId = keyColumnId;
        Table = table;
    }

    /// <summary>Gets the value-list identifier (<c>xml:id</c> or <c>id</c>).</summary>
    public string Id { get; }

    /// <summary>Gets the declared URI reference for the genericode table.</summary>
    public string Uri { get; }

    /// <summary>Gets the optional column identifier used for lookup; <see langword="null"/> uses the table primary key.</summary>
    public string? KeyColumnId { get; }

    /// <summary>Gets the bound immutable <see cref="CodeListTable"/>.</summary>
    public CodeListTable Table { get; }
}

/// <summary>Describes a single CVA <c>Context</c> association rule.</summary>
public sealed class CvaContext
{
    /// <summary>Initializes a new <see cref="CvaContext"/>.</summary>
    public CvaContext(
        string item,
        string? scope,
        IReadOnlyList<string> valueListIds,
        string? address = null,
        string? mark = null,
        string? message = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(item);
        ArgumentNullException.ThrowIfNull(valueListIds);
        Item = item;
        Scope = scope;
        ValueListIds = valueListIds;
        Address = address;
        Mark = mark;
        Message = message;
    }

    /// <summary>Gets the XPath item expression identifying nodes to validate.</summary>
    public string Item { get; }

    /// <summary>Gets the optional XPath scope expression bounding where <see cref="Item"/> applies.</summary>
    public string? Scope { get; }

    /// <summary>Gets the referenced <see cref="CvaValueList.Id"/> identifiers (valid when matched in any listed table).</summary>
    public IReadOnlyList<string> ValueListIds { get; }

    /// <summary>Gets the optional CVA <c>address</c> expression.</summary>
    public string? Address { get; }

    /// <summary>Gets the optional severity or mark label.</summary>
    public string? Mark { get; }

    /// <summary>Gets the optional custom violation message.</summary>
    public string? Message { get; }
}

/// <summary>Represents a single code-list violation discovered by <see cref="CvaValidator"/>.</summary>
public sealed class CvaViolation
{
    /// <summary>Initializes a new <see cref="CvaViolation"/>.</summary>
    public CvaViolation(
        string contextItem,
        string? scope,
        IReadOnlyList<string> valueListIds,
        string codeValue,
        string nodeName,
        string nodePath,
        string message,
        string? mark,
        int documentOrder)
    {
        ContextItem = contextItem;
        Scope = scope;
        ValueListIds = valueListIds;
        CodeValue = codeValue;
        NodeName = nodeName;
        NodePath = nodePath;
        Message = message;
        Mark = mark;
        DocumentOrder = documentOrder;
    }

    /// <summary>Gets the CVA context item expression.</summary>
    public string ContextItem { get; }

    /// <summary>Gets the optional CVA context scope expression.</summary>
    public string? Scope { get; }

    /// <summary>Gets the referenced value-list identifiers.</summary>
    public IReadOnlyList<string> ValueListIds { get; }

    /// <summary>Gets the invalid code value encountered in the XML instance.</summary>
    public string CodeValue { get; }

    /// <summary>Gets the matched node name.</summary>
    public string NodeName { get; }

    /// <summary>Gets a deterministic XPath-like path to the failing node.</summary>
    public string NodePath { get; }

    /// <summary>Gets the human-readable failure message.</summary>
    public string Message { get; }

    /// <summary>Gets the optional CVA mark label.</summary>
    public string? Mark { get; }

    /// <summary>Gets the document-order index of the failing node.</summary>
    public int DocumentOrder { get; }
}

/// <summary>Aggregated result returned by <see cref="CvaValidator"/>.</summary>
public sealed class CvaValidationResult
{
    /// <summary>Initializes a new <see cref="CvaValidationResult"/>.</summary>
    public CvaValidationResult(IReadOnlyList<CvaViolation> violations, int nodesChecked, bool truncated = false)
    {
        ArgumentNullException.ThrowIfNull(violations);
        Violations = violations;
        NodesChecked = nodesChecked;
        Truncated = truncated;
    }

    /// <summary>Gets a value indicating whether validation succeeded with zero violations.</summary>
    public bool IsValid => Violations.Count == 0 && !Truncated;

    /// <summary>Gets the collected violations.</summary>
    public IReadOnlyList<CvaViolation> Violations { get; }

    /// <summary>Gets the total number of matched XML nodes checked against value lists.</summary>
    public int NodesChecked { get; }

    /// <summary>Gets whether evaluation stopped early because <see cref="CvaValidationOptions.MaxDiagnostics"/> was reached.</summary>
    public bool Truncated { get; }
}
