using System.Collections.Frozen;

namespace System.Text.Xml.Schema.Model;

internal readonly record struct XsdQName(string NamespaceUri, string LocalName)
{
    internal bool IsEmpty => LocalName.Length == 0;
    public override string ToString() => NamespaceUri.Length == 0 ? LocalName : $"{{{NamespaceUri}}}{LocalName}";
}

[Flags]
internal enum XsdDerivationFlags : byte
{
    None = 0,
    Extension = 1,
    Restriction = 2,
    Substitution = 4,
    List = 8,
    Union = 16,
    All = Extension | Restriction | Substitution | List | Union,
}

internal enum XsdAttributeUse : byte
{
    Optional = 0,
    Required = 1,
    Prohibited = 2,
}

internal enum XsdProcessContents : byte
{
    Strict = 0,
    Lax = 1,
    Skip = 2,
}

internal enum XsdIdentityConstraintKind : byte
{
    Unique = 0,
    Key = 1,
    KeyRef = 2,
}

internal enum XsdParticleKind : byte
{
    Empty = 0,
    Element = 1,
    Wildcard = 2,
    Sequence = 3,
    Choice = 4,
    All = 5,
    GroupRef = 6,
}

internal sealed class XsdSchemaDocumentAst
{
    internal string TargetNamespace { get; set; } = string.Empty;
    internal bool ElementFormQualified { get; set; }
    internal bool AttributeFormQualified { get; set; }
    internal XsdDerivationFlags BlockDefault { get; set; }
    internal XsdDerivationFlags FinalDefault { get; set; }
    internal string? SchemaLocation { get; set; }
    internal List<XsdDirectiveAst> Directives { get; } = [];
    internal List<XsdElementAst> GlobalElements { get; } = [];
    internal List<XsdAttributeAst> GlobalAttributes { get; } = [];
    internal List<XsdSimpleTypeAst> GlobalSimpleTypes { get; } = [];
    internal List<XsdComplexTypeAst> GlobalComplexTypes { get; } = [];
    internal List<XsdGroupAst> GlobalGroups { get; } = [];
    internal List<XsdAttributeGroupAst> GlobalAttributeGroups { get; } = [];
}

internal sealed class XsdDirectiveAst
{
    internal string Kind { get; init; } = string.Empty; // import, include, redefine
    internal string? Namespace { get; init; }
    internal string? SchemaLocation { get; init; }
}

internal sealed class XsdFacetAst
{
    internal string Name { get; init; } = string.Empty;
    internal string Value { get; init; } = string.Empty;
    internal bool Fixed { get; init; }
    internal Dictionary<string, string>? PrefixMap { get; init; }
}

internal sealed class XsdSimpleTypeAst
{
    internal string? Name { get; set; }
    internal string TargetNamespace { get; set; } = string.Empty;
    internal XsdDerivationFlags Final { get; set; }

    // Restriction
    internal XsdQName? RestrictionBase { get; set; }
    internal XsdSimpleTypeAst? InlineBaseType { get; set; }
    internal List<XsdFacetAst> Facets { get; } = [];

    // List
    internal bool IsList { get; set; }
    internal XsdQName? ListItemType { get; set; }
    internal XsdSimpleTypeAst? InlineListItemType { get; set; }

    // Union
    internal bool IsUnion { get; set; }
    internal List<XsdQName> UnionMemberTypes { get; } = [];
    internal List<XsdSimpleTypeAst> InlineUnionMemberTypes { get; } = [];
}

internal sealed class XsdAttributeAst
{
    internal string? Name { get; set; }
    internal XsdQName? Ref { get; set; }
    internal XsdQName? Type { get; set; }
    internal XsdSimpleTypeAst? InlineSimpleType { get; set; }
    internal XsdAttributeUse Use { get; set; } = XsdAttributeUse.Optional;
    internal string? DefaultValue { get; set; }
    internal string? FixedValue { get; set; }
    internal bool? FormQualified { get; set; }
    internal string TargetNamespace { get; set; } = string.Empty;
    internal bool IsGlobal { get; set; }
    internal Dictionary<string, string>? PrefixMap { get; set; }
}

internal sealed class XsdWildcardAst
{
    internal string NamespaceSpec { get; set; } = "##any";
    internal string TargetNamespace { get; set; } = string.Empty;
    internal XsdProcessContents ProcessContents { get; set; } = XsdProcessContents.Strict;
    internal uint MinOccurs { get; set; } = 1;
    internal uint MaxOccurs { get; set; } = 1;
}

internal sealed class XsdAttributeGroupAst
{
    internal string? Name { get; set; }
    internal string TargetNamespace { get; set; } = string.Empty;
    internal List<XsdAttributeAst> Attributes { get; } = [];
    internal List<XsdQName> AttributeGroupRefs { get; } = [];
    internal XsdWildcardAst? AnyAttribute { get; set; }
}

internal sealed class XsdGroupAst
{
    internal string? Name { get; set; }
    internal string TargetNamespace { get; set; } = string.Empty;
    internal XsdParticleAst? Particle { get; set; }
}

internal sealed class XsdParticleAst
{
    internal XsdParticleKind Kind { get; set; }
    internal uint MinOccurs { get; set; } = 1;
    internal uint MaxOccurs { get; set; } = 1;
    internal XsdElementAst? Element { get; set; }
    internal XsdWildcardAst? Wildcard { get; set; }
    internal XsdQName? GroupRef { get; set; }
    internal List<XsdParticleAst> Children { get; } = [];
}

internal sealed class XsdIdentityConstraintAst
{
    internal XsdIdentityConstraintKind Kind { get; init; }
    internal string Name { get; init; } = string.Empty;
    internal string TargetNamespace { get; init; } = string.Empty;
    internal XsdQName? Refer { get; init; }
    internal string SelectorXPath { get; set; } = string.Empty;
    internal IReadOnlyDictionary<string, string> SelectorPrefixes { get; set; } = FrozenDictionary<string, string>.Empty;
    internal List<(string XPath, IReadOnlyDictionary<string, string> Prefixes)> Fields { get; } = [];
}

internal sealed class XsdElementAst
{
    internal string? Name { get; set; }
    internal XsdQName? Ref { get; set; }
    internal XsdQName? Type { get; set; }
    internal XsdSimpleTypeAst? InlineSimpleType { get; set; }
    internal XsdComplexTypeAst? InlineComplexType { get; set; }
    internal uint MinOccurs { get; set; } = 1;
    internal uint MaxOccurs { get; set; } = 1;
    internal bool Nillable { get; set; }
    internal bool IsAbstract { get; set; }
    internal string? DefaultValue { get; set; }
    internal string? FixedValue { get; set; }
    internal XsdQName? SubstitutionGroup { get; set; }
    internal XsdDerivationFlags Block { get; set; }
    internal bool HasExplicitBlock { get; set; }
    internal bool? FormQualified { get; set; }
    internal string TargetNamespace { get; set; } = string.Empty;
    internal bool IsGlobal { get; set; }
    internal List<XsdIdentityConstraintAst> IdentityConstraints { get; } = [];
    internal Dictionary<string, string>? PrefixMap { get; set; }
}

internal sealed class XsdComplexTypeAst
{
    internal string? Name { get; set; }
    internal string TargetNamespace { get; set; } = string.Empty;
    internal bool IsAbstract { get; set; }
    internal bool Mixed { get; set; }
    internal bool HasExplicitMixed { get; set; }
    internal XsdDerivationFlags Block { get; set; }
    internal bool HasExplicitBlock { get; set; }
    internal XsdDerivationFlags Final { get; set; }

    // SimpleContent / ComplexContent derivation
    internal bool HasSimpleContent { get; set; }
    internal bool HasComplexContent { get; set; }
    internal XsdQName? BaseType { get; set; }
    internal bool IsExtension { get; set; }
    internal bool IsRestriction { get; set; }
    internal List<XsdFacetAst> SimpleContentFacets { get; } = [];
    internal XsdSimpleTypeAst? InlineSimpleRestrictionBase { get; set; }

    // Direct or derived model group & attributes
    internal XsdParticleAst? Particle { get; set; }
    internal List<XsdAttributeAst> Attributes { get; } = [];
    internal List<XsdQName> AttributeGroupRefs { get; } = [];
    internal XsdWildcardAst? AnyAttribute { get; set; }
}
