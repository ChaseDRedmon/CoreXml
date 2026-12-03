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

internal enum DtdParticleKind { Name, Sequence, Choice }
internal enum DtdOccurrence { Once, Optional, ZeroOrMore, OneOrMore }

// Preorder, parent-before-child representation: -1 denotes the root. A one-child
// group is a Sequence. Mixed content uses parentless Name particles (no #PCDATA node).
internal sealed record DtdContentParticle(int ParentIndex, DtdParticleKind Kind, string? Name,
    DtdOccurrence Occurrence, SourceLocation Location);
internal sealed record DtdElementContentEvidence(string Name, DtdContentKind Kind,
    IReadOnlyList<DtdContentParticle> Particles, DeclarationOrigin Origin);
// Scanner order, including losing declarations; defaults use the scanner's existing
// normalization and unresolved ValueParts. Only IsFirstBinding entries are effective
// bindings: repeated attribute declarations are not themselves validity diagnostics.
internal sealed record DtdAttributeDeclarationEvidence(string ElementName, string Name,
    DtdAttributeType Type, DtdDefaultKind DefaultKind, string? DefaultValue,
    IReadOnlyList<AttributeValuePart>? ValueParts, IReadOnlyList<string> AllowedValues,
    bool IsFirstBinding, SourceLocation Location);
// DuplicateEnumerationToken covers both enumeration and NOTATION token lists.
internal enum DtdDeclarationRule { DuplicateElement, DuplicateNotation, DuplicateMixedName, DuplicateEnumerationToken, EntityDeclared }
internal sealed record DtdDeclarationDiagnostic(DtdDeclarationRule Rule, SourceLocation Location);

// Optional observations, not a validity verdict or evidence of external eligibility.
// A consumer must require IsComplete before using the retained prefix as a whole DTD.
internal sealed class DtdValidationEvidence
{
    // ponytail: one shared 4096-unit ceiling; raise only with a separate evidence contract.
    // Each declaration/token/particle costs one unit, plus retained name/default UTF-16
    // units (including pre-collapse default whitespace). The one diagnostic is fixed-size;
    // notation bindings already live in DtdModel. A scalar scan can transiently add two
    // UTF-16 units before the ceiling is detected; no further losing value is retained.
    internal const int Limit = 4096;
    private int _used;
    private readonly List<DtdElementContentEvidence> _elements = new();
    private readonly List<DtdAttributeDeclarationEvidence> _attributes = new();
    private readonly List<(string Name, SourceLocation Location)> _losingNotationReferences = new();
    internal DtdValidationEvidence()
    {
        Elements = _elements.AsReadOnly();
        Attributes = _attributes.AsReadOnly();
        LosingNotationReferences = _losingNotationReferences.AsReadOnly();
    }
    internal IReadOnlyList<DtdElementContentEvidence> Elements { get; }
    internal IReadOnlyList<DtdAttributeDeclarationEvidence> Attributes { get; }
    internal IReadOnlyList<(string Name, SourceLocation Location)> LosingNotationReferences { get; }
    internal bool IsComplete { get; private set; } = true;
    internal DtdDeclarationDiagnostic? FirstDiagnostic { get; private set; }
    internal bool Reserve(int units)
    {
        if (!IsComplete) return false;
        if (units > Limit - _used) { IsComplete = false; return false; }
        _used += units;
        return true;
    }
    internal void Observe(DtdDeclarationRule rule, SourceLocation location)
    {
        if (IsComplete) FirstDiagnostic ??= new(rule, location);
    }
    internal void Add(DtdElementContentEvidence element) { if (IsComplete) _elements.Add(element); }
    internal void Add(DtdAttributeDeclarationEvidence attribute) { if (IsComplete) _attributes.Add(attribute); }
    internal void ObserveLosingNotationReference(string name, SourceLocation location)
    {
        // Only the notation reference is needed; never retain losing external identifiers.
        if (Reserve(1) && Reserve(name.Length)) _losingNotationReferences.Add((name, location));
    }
}

internal sealed class DtdModel
{
    internal DtdModel(Dictionary<(string Name, bool IsParameter), EntityDefinition> entities,
        Dictionary<(string ElementName, string Name), DtdAttributeDefinition> attributes,
        Dictionary<string, DtdElementDefinition> elements,
        Dictionary<string, DtdNotationDefinition> notations, bool hasParameterEntityReferences,
        DtdValidationEvidence? validationEvidence = null)
    {
        Entities = new ReadOnlyDictionary<(string Name, bool IsParameter), EntityDefinition>(entities);
        Attributes = new ReadOnlyDictionary<(string ElementName, string Name), DtdAttributeDefinition>(attributes);
        Elements = new ReadOnlyDictionary<string, DtdElementDefinition>(elements);
        Notations = new ReadOnlyDictionary<string, DtdNotationDefinition>(notations);
        HasParameterEntityReferences = hasParameterEntityReferences;
        ValidationEvidence = validationEvidence;
    }

    internal IReadOnlyDictionary<(string Name, bool IsParameter), EntityDefinition> Entities { get; }
    internal IReadOnlyDictionary<(string ElementName, string Name), DtdAttributeDefinition> Attributes { get; }
    internal IReadOnlyDictionary<string, DtdElementDefinition> Elements { get; }
    internal IReadOnlyDictionary<string, DtdNotationDefinition> Notations { get; }
    internal bool HasParameterEntityReferences { get; }
    internal DtdValidationEvidence? ValidationEvidence { get; }
}
