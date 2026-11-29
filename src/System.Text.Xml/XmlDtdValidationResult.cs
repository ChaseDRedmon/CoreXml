using System.Text.Xml.Internal.Reader;

namespace System.Text.Xml;

/// <summary>Normative internal-DTD validity, distinct from parsing success and observation coverage.</summary>
public enum XmlDtdValidity
{
    /// <summary>Complete supported evidence through document EOF, with no validity violation.</summary>
    Valid,
    /// <summary>A definite validity violation, even if other observations are incomplete.</summary>
    Invalid,
    /// <summary>No definite violation was observed, but validity could not be established.</summary>
    Incomplete
}

/// <summary>The outcome of an opt-in whole-document internal-DTD validation.</summary>
/// <remarks>Parser, syntax, policy, resource and I/O failures throw instead of returning a result.
/// A missing DTD is incomplete, not valid. An invalid result can also have incomplete evidence.
/// Locations are observed source locations; an anonymous input has an empty base URI.</remarks>
public sealed class XmlDtdValidationResult
{
    internal XmlDtdValidationResult(bool reachedEndOfFile, bool isComplete, string? documentTypeName,
        bool? standalone, (string Rule, string Message, SourceLocation Location)? diagnostic)
    {
        ReachedEndOfFile = reachedEndOfFile;
        IsComplete = isComplete;
        DocumentTypeName = documentTypeName;
        Standalone = standalone;
        Validity = diagnostic.HasValue ? XmlDtdValidity.Invalid
            : isComplete && reachedEndOfFile ? XmlDtdValidity.Valid : XmlDtdValidity.Incomplete;
        Rule = diagnostic?.Rule;
        Message = diagnostic?.Message;
        BaseUri = diagnostic?.Location.BaseUri;
        LineNumber = diagnostic?.Location.Line;
        LinePosition = diagnostic?.Location.Column;
    }

    /// <summary>The validity verdict; not a claim of general XML certification.</summary>
    public XmlDtdValidity Validity { get; }
    /// <summary>Whether the actual reader reached clean document EOF.</summary>
    public bool ReachedEndOfFile { get; }
    /// <summary>Whether declaration, content and attribute evidence covers the whole supported document.</summary>
    public bool IsComplete { get; }
    /// <summary>The observed DOCTYPE name, or null when no DOCTYPE occurred.</summary>
    public string? DocumentTypeName { get; }
    /// <summary>The actual standalone declaration, or null when absent.</summary>
    public bool? Standalone { get; }
    /// <summary>The first observed validity rule identifier, or null.</summary>
    public string? Rule { get; }
    /// <summary>The first observed validity message, or null.</summary>
    public string? Message { get; }
    /// <summary>The diagnostic's actual base URI; null when there is no diagnostic.</summary>
    public string? BaseUri { get; }
    /// <summary>The diagnostic's source line, or null when there is no diagnostic.</summary>
    public int? LineNumber { get; }
    /// <summary>The diagnostic's source column, or null when there is no diagnostic.</summary>
    public int? LinePosition { get; }
}
