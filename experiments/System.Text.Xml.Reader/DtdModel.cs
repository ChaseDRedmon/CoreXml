// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Collections.ObjectModel;

namespace System.Text.Xml.Experimental.Reader;

// Nonvalidating declaration data only: no schema/validator dependency or namespace binding.
internal enum DtdAttributeType { CData, Id, IdRef, IdRefs, Entity, Entities, NmToken, NmTokens, Enumeration, Notation }
internal enum DtdDefaultKind { Default, Required, Implied, Fixed }
internal enum DtdContentKind { Empty, Any, Mixed, Children }

internal sealed record DtdElementDefinition(string Name, DtdContentKind ContentKind,
    string ContentModel, DeclarationOrigin Origin);

internal sealed record DtdNotationDefinition(string Name, string? PublicId, string? SystemId,
    DeclarationOrigin Origin);

internal sealed record DtdAttributeDefinition(string ElementName, string Name, DtdAttributeType Type,
    DtdDefaultKind DefaultKind, string? DefaultValue, IReadOnlyList<string> AllowedValues, DeclarationOrigin Origin)
{
    internal IReadOnlyList<AttributeValuePart>? ValueParts { get; init; }
}

internal sealed class DtdModel
{
    internal DtdModel(Dictionary<(string Name, bool IsParameter), EntityDefinition> entities,
        Dictionary<(string ElementName, string Name), DtdAttributeDefinition> attributes,
        Dictionary<string, DtdElementDefinition> elements,
        Dictionary<string, DtdNotationDefinition> notations, bool hasParameterEntityReferences)
    {
        Entities = new ReadOnlyDictionary<(string Name, bool IsParameter), EntityDefinition>(entities);
        Attributes = new ReadOnlyDictionary<(string ElementName, string Name), DtdAttributeDefinition>(attributes);
        Elements = new ReadOnlyDictionary<string, DtdElementDefinition>(elements);
        Notations = new ReadOnlyDictionary<string, DtdNotationDefinition>(notations);
        HasParameterEntityReferences = hasParameterEntityReferences;
    }

    internal IReadOnlyDictionary<(string Name, bool IsParameter), EntityDefinition> Entities { get; }
    internal IReadOnlyDictionary<(string ElementName, string Name), DtdAttributeDefinition> Attributes { get; }
    internal IReadOnlyDictionary<string, DtdElementDefinition> Elements { get; }
    internal IReadOnlyDictionary<string, DtdNotationDefinition> Notations { get; }
    internal bool HasParameterEntityReferences { get; }
}
