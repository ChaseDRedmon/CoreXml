using System.Collections.ObjectModel;
using System.Text.Xml.Internal.Reader;

namespace System.Text.Xml;

/// <summary>A DTD notation declaration. Identifiers are data, not resolved resource locations.</summary>
public sealed record XmlDtdNotation(string Name, string? PublicId, string? SystemId);

/// <summary>The effective binding of an unparsed general entity.</summary>
public sealed record XmlDtdUnparsedEntity(string Name, string? PublicId, string? SystemId, string NotationName);

/// <summary>An observed ENTITY or ENTITIES attribute token, linked by name to the effective entity binding.</summary>
public sealed record XmlDtdEntityUse(string ElementName, string AttributeName, string EntityName, bool IsDefault);

/// <summary>An actual processing instruction recognized in the internal DTD.</summary>
/// <remarks>Data is the normalized PI data, without the target separator or closing delimiter.
/// The coordinates identify the observed instruction start. No instruction is invoked.</remarks>
public sealed record XmlDtdProcessingInstruction(string Target, string Data, string BaseUri, int LineNumber, int LinePosition);

/// <summary>Immutable application metadata from a successfully read internal DTD.</summary>
/// <remarks>Names use ordinal comparison. Public identifiers are normalized; system identifiers are
/// the parsed literal values, not resolved URIs. Null distinguishes an absent identifier from an empty
/// identifier. Declarations are not a validity verdict. No external resource is accessed.</remarks>
public sealed class XmlDtdMetadata
{
    internal XmlDtdMetadata(DtdModel model, IReadOnlyList<XmlDtdProcessingInstruction> processingInstructions)
    {
        ProcessingInstructions = processingInstructions;
        var notations = model.Notations.Count == 0 ? null : new Dictionary<string, XmlDtdNotation>(model.Notations.Count, StringComparer.Ordinal);
        foreach (var notation in model.Notations.Values)
            notations!.Add(notation.Name, new(notation.Name, notation.NormalizedPublicId, notation.SystemId));
        Notations = notations is null ? ReadOnlyDictionary<string, XmlDtdNotation>.Empty : new ReadOnlyDictionary<string, XmlDtdNotation>(notations);

        Dictionary<string, XmlDtdUnparsedEntity>? entities = null;
        foreach (var entity in model.Entities.Values)
            if (!entity.IsParameter && entity.NotationName is { } notationName)
                (entities ??= new(StringComparer.Ordinal)).Add(entity.Name, new(entity.Name, entity.NormalizedPublicId, entity.SystemId, notationName));
        UnparsedEntities = entities is null ? ReadOnlyDictionary<string, XmlDtdUnparsedEntity>.Empty : new ReadOnlyDictionary<string, XmlDtdUnparsedEntity>(entities);
    }

    /// <summary>Effective notation declarations, including unused declarations.</summary>
    public IReadOnlyDictionary<string, XmlDtdNotation> Notations { get; }
    /// <summary>Effective unparsed general entity declarations, including unused declarations.</summary>
    public IReadOnlyDictionary<string, XmlDtdUnparsedEntity> UnparsedEntities { get; }
    /// <summary>Actual internal-subset processing instructions in scan order, including admitted
    /// parameter-entity replacement text actually read. Available after successful DOCTYPE publication.
    /// Document-content and prolog/epilog PIs remain reader events.</summary>
    public IReadOnlyList<XmlDtdProcessingInstruction> ProcessingInstructions { get; }
}
