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

/// <summary>An actual literal whitespace event in declared element-only content.</summary>
/// <remarks>Value is the reader's normalized event value. The coordinates identify the observed event
/// start, not necessarily every source character in a coalesced event. XmlSpace is the inherited
/// application preference; it is independent of the DTD content classification.</remarks>
public sealed record XmlDtdWhitespace(string ElementName, string Value, CoreXmlSpace XmlSpace,
    string BaseUri, int LineNumber, int LinePosition);

/// <summary>The outcome of an opt-in whole-document internal-DTD validation.</summary>
/// <remarks>Parser, syntax, policy, resource and I/O failures throw instead of returning a result.
/// A missing DTD is incomplete, not valid. An invalid result can also have incomplete evidence.
/// Locations are observed source locations; an anonymous input has an empty base URI.</remarks>
public sealed class XmlDtdValidationResult
{
    internal XmlDtdValidationResult(bool reachedEndOfFile, bool isComplete, string? documentTypeName,
        bool? standalone, (string Rule, string Message, SourceLocation Location)? diagnostic,
        XmlDtdMetadata? dtdMetadata, IReadOnlyList<XmlDtdEntityUse> entityUses, bool entityUsesComplete,
        IReadOnlyList<XmlDtdWhitespace> elementContentWhitespace, bool whitespaceComplete)
    {
        ElementContentWhitespace = elementContentWhitespace;
        IsElementContentWhitespaceComplete = whitespaceComplete;
        DtdMetadata = dtdMetadata;
        EntityUses = entityUses;
        IsEntityUseComplete = entityUsesComplete;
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
    /// <summary>Application metadata for the observed internal DTD, or null when absent.</summary>
    public XmlDtdMetadata? DtdMetadata { get; }
    /// <summary>Observed actual ENTITY and ENTITIES tokens naming effective unparsed entities.
    /// Repeated tokens are retained in observation order, including applied defaults.
    /// Resolve the entity and notation identifiers by name in DtdMetadata.</summary>
    public IReadOnlyList<XmlDtdEntityUse> EntityUses { get; }
    /// <summary>Whether complete valid-document coverage includes all supported typed uses through EOF,
    /// within the separate notification budget. False means EntityUses may omit uses; it does not
    /// change the validity verdict.</summary>
    public bool IsEntityUseComplete { get; }
    /// <summary>Observed literal whitespace events in declared element-only content, in reader order.
    /// This does not classify whitespace in ANY, mixed or empty content as element-content whitespace.</summary>
    public IReadOnlyList<XmlDtdWhitespace> ElementContentWhitespace { get; }
    /// <summary>Whether complete valid-document coverage includes all element-content whitespace events
    /// through EOF within the separate 4096-unit notification budget (one per event plus retained name,
    /// value and base-URI UTF-16 units). False means observations may be omitted after ambiguous or
    /// incomplete evidence or budget exhaustion; it does not change the validity verdict.</summary>
    public bool IsElementContentWhitespaceComplete { get; }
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
