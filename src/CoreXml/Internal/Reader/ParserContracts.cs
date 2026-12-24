// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

namespace CoreXml.Internal.Reader;

internal enum ParserInputState { Active, EndOfInput, Error, Closed }
internal enum ParserErrorCode
{
    DocumentLimit, EntityLimit, EntityNestingLimit, RecursiveEntity, ExternalResource,
    MalformedSubset, TruncatedToken, LocationLimit, ReentrantOperation, ContentModelNestingLimit,
    MalformedDocument, ElementNestingLimit, DtdProhibited, InvalidEncoding, UnsupportedEncoding,
    ValueChunkCapacity, UnsupportedDtdProfile,
    AttributeCountLimit, NameLengthLimit, NamespaceDeclarationLimit,
    // Opt-in version selection policy, never evidence of an XML well-formedness violation.
    UnsupportedXml11Profile,
    // Proven content entity nesting violation (XML 1.0 §4.3.2), not an ordinary bad tag.
    EntityBoundaryMismatch,
    // Optional report for reserved xml:space values (XML §2.10), not a syntax verdict.
    InvalidXmlSpace,
    UnparsedEntityInEntityValue,
    // Namespace NCName constraint on PI targets, not XML-alone malformed syntax.
    ColonInProcessingInstructionTarget,
    ColonInDtdDeclarationName,
    // Namespace NCName constraints at notation-use sites, not notation validity checks.
    ColonInNDataNotationName,
    ColonInNotationAttributeMember,
    ColonInGeneralEntityReference,
    // Completed PEReference with no prior binding; not by itself syntax or validity evidence.
    MissingPriorParameterEntityBinding,
    SystemIdentifierFragment,
    ExternalParsedEntityInAttributeValue,
    UnparsedEntityReference
}

// Throw-site evidence for the two proven content boundary paths only.
internal enum EntityBoundaryFailureReason { MatchingEndTagCrossesEntity, ReplacementEndsWithUnclosedElement }

internal readonly record struct SourceLocation(string BaseUri, int Line, int Column, long EntityId);

internal enum EntityReferenceContext { EntityValue, Content, AttributeValue, AttributeDefault }

// Occurrence facts only, not a WFC/validity classification or permission to omit replacement text.
internal sealed record UnresolvedEntityReference(string Name, EntityReferenceContext Context, SourceLocation Location,
    bool HasParameterEntityReferences, bool IsInParameterEntity, bool IsInParameterEntityExpansion);

// Immutable backing for attribute navigation, independent of the mutable chunk remainder.
internal readonly record struct AttributeValuePart(string Value, UnresolvedEntityReference? Reference = null);

internal sealed class ParserFailure(ParserErrorCode code, string message, SourceLocation location, Exception? inner = null,
    UnresolvedEntityReference? unresolvedReference = null, bool? isInGeneralEntityReplacement = null,
    EntityBoundaryFailureReason? entityBoundaryReason = null)
    : XmlProcessingException(message, MapFailureKind(code), inner, location.Line, location.Column)
{
    private static XmlProcessingFailureKind MapFailureKind(ParserErrorCode code) => code switch
    {
        ParserErrorCode.DtdProhibited => XmlProcessingFailureKind.DtdProhibited,
        ParserErrorCode.ElementNestingLimit or
        ParserErrorCode.ContentModelNestingLimit or
        ParserErrorCode.EntityNestingLimit => XmlProcessingFailureKind.MaxDepthExceeded,
        ParserErrorCode.DocumentLimit or
        ParserErrorCode.EntityLimit or
        ParserErrorCode.ValueChunkCapacity => XmlProcessingFailureKind.MaxSizeExceeded,
        ParserErrorCode.AttributeCountLimit => XmlProcessingFailureKind.MaxAttributesExceeded,
        ParserErrorCode.NameLengthLimit => XmlProcessingFailureKind.MaxNameLengthExceeded,
        ParserErrorCode.NamespaceDeclarationLimit => XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded,
        _ => XmlProcessingFailureKind.Unspecified,
    };

    // Message already includes location; facades must not format it twice.
    internal string RawMessage { get; } = message;
    internal ParserErrorCode Code { get; } = code;
    internal SourceLocation Location { get; } = location;
    internal UnresolvedEntityReference? UnresolvedReference { get; } = unresolvedReference;
    // Throw-site evidence only; synthetic failures without evidence remain unknown.
    internal bool? IsInGeneralEntityReplacement { get; } = isInGeneralEntityReplacement;
    internal EntityBoundaryFailureReason? EntityBoundaryReason { get; } = entityBoundaryReason;
}

internal readonly record struct DeclarationOrigin(SourceLocation Location, bool IsFromParameterEntity, bool IsFromExternalSubset = false)
{
    // XML §2.9 includes declarations from external DTD subsets and parameter entities.
    internal bool IsExternalMarkupDeclaration => IsFromParameterEntity || IsFromExternalSubset;
}

internal sealed record EntityDefinition(string Name, bool IsParameter, string Text,
    string BaseUri = "", int Line = 1, int Column = 1, DeclarationOrigin? Origin = null,
    string? PublicId = null, string? SystemId = null, string? NotationName = null)
{
    internal string? NormalizedPublicId => PublicIdNormalization.Normalize(PublicId);

    // Nullness matters: an empty SYSTEM identifier is still external, never an empty expansion.
    internal bool IsExternal => SystemId is not null || PublicId is not null;
    internal bool IsUnparsed => NotationName is not null;
}

// Adapted accounting model: runtime XmlTextReaderImpl.RegisterConsumedCharacters.
// Entity syntax/replacement characters count against BOTH limits, including nested invocations.
internal sealed class CharacterBudget
{
    internal CharacterBudget(long documentLimit, long entityLimit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(documentLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entityLimit);
        DocumentLimit = documentLimit;
        EntityLimit = entityLimit;
    }

    internal long DocumentLimit { get; }
    internal long EntityLimit { get; }
    internal long DocumentCharacters { get; private set; }
    internal long EntityCharacters { get; private set; }
    internal long RemainingDocument => DocumentLimit - DocumentCharacters;

    internal bool TryCharge(long count, bool entity, out ParserErrorCode error)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        error = ParserErrorCode.DocumentLimit;
        if (count > DocumentLimit - DocumentCharacters) return false;
        error = ParserErrorCode.EntityLimit;
        if (entity && count > EntityLimit - EntityCharacters) return false;
        DocumentCharacters += count;
        if (entity) EntityCharacters += count;
        return true;
    }
}
