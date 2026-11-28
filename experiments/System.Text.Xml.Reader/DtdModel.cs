// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Collections.ObjectModel;

#if XML_EXPERIMENTAL_READER
namespace System.Text.Xml.Experimental.Reader;
#else
namespace System.Text.Xml.Internal.Reader;
#endif

// Nonvalidating declaration data only: no schema/validator dependency or namespace binding.
internal enum DtdAttributeType { CData, Id, IdRef, IdRefs, Entity, Entities, NmToken, NmTokens, Enumeration, Notation }
internal enum DtdDefaultKind { Default, Required, Implied, Fixed }
internal enum DtdContentKind { Empty, Any, Mixed, Children }

internal sealed record DtdElementDefinition(string Name, DtdContentKind ContentKind,
    string ContentModel, DeclarationOrigin Origin);

internal sealed record DtdNotationDefinition(string Name, string? PublicId, string? SystemId,
    DeclarationOrigin Origin)
{
    internal string? NormalizedPublicId => PublicIdNormalization.Normalize(PublicId);
}

// For parsed PubidLiteral values only; character validation remains in the scanner.
internal static class PublicIdNormalization
{
    internal static string? Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        int i = 0;
        for (; i < value.Length; i++)
        {
            char c = value[i];
            if (c is '\r' or '\n' || c == ' ' &&
                (i == 0 || i == value.Length - 1 || value[i - 1] == ' ')) break;
        }
        if (i == value.Length) return value;

        var result = new System.Text.StringBuilder(value.Length);
        bool pendingSpace = false;
        foreach (char c in value)
        {
            if (c is ' ' or '\r' or '\n')
                pendingSpace = result.Length != 0;
            else
            {
                if (pendingSpace) result.Append(' ');
                result.Append(c);
                pendingSpace = false;
            }
        }
        return result.ToString();
    }
}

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
