using System.Text;
using System.Text.Xml.Internal;
using Microsoft.CodeAnalysis;

namespace System.Text.Xml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const string AnyElementAttr = "System.Text.Xml.Serialization.XmlAnyElementAttribute";
    private const string AnyAttributeAttr = "System.Text.Xml.Serialization.XmlAnyAttributeAttribute";

    private static string? ValidateWildcardMembers(IAssemblySymbol coreAssembly, IModuleSymbol module,
        INamedTypeSymbol model, int contextPropertyNamingPolicy)
    {
        var facts = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly);
        if (facts.WildcardMembers.Length == 0) return null;
        if (model.TypeKind != TypeKind.Class || model.SpecialType == SpecialType.System_Object ||
            IsScalar(coreAssembly, model) ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
            facts.ExtensionDataMembers.Length != 0 ||
            FindDirectAttributeOrSubclass(coreAssembly, model, ConverterAttr) is not null)
            return $"type '{model.Name}' cannot combine XML wildcards with collections, scalars, [XmlExtensionData], or a custom converter";
        if (facts.UnmappedAttribute is { ConstructorArguments.Length: > 0 } u && u.ConstructorArguments[0].Value is 1)
            return $"type '{model.Name}' cannot combine XML wildcards with Disallow";

        bool hasCatchAllElements = false, hasAttributes = false;
        HashSet<(string Name, string Ns)>? seenFilters = null;
        foreach (var property in facts.WildcardMembers)
        {
            List<AttributeData>? elementAttrs = null;
            bool hasAttrAttr = false;
            foreach (AttributeData attr in property.GetAttributes())
            {
                if (attr.AttributeClass is not { } attrType) continue;
                if (SymbolEqualityComparer.Default.Equals(attrType.ContainingAssembly, coreAssembly))
                {
                    string display = attrType.ToDisplayString();
                    if (string.Equals(display, AnyElementAttr, StringComparison.Ordinal))
                        (elementAttrs ??= []).Add(attr);
                    else if (string.Equals(display, AnyAttributeAttr, StringComparison.Ordinal))
                        hasAttrAttr = true;
                    else
                        return $"wildcard '{property.Name}' cannot have another XML member mapping";
                }
            }

            bool elements = elementAttrs is { Count: > 0 };
            if (elements == hasAttrAttr || (hasAttrAttr && hasAttributes))
                return $"type '{model.Name}' allows one distinct attribute wildcard and cannot mix element and attribute wildcards on '{property.Name}'";
            hasAttributes |= hasAttrAttr;

            string node = elements ? "XmlElementNode" : "XmlAttributeNode";
            if (property.IsStatic || property.IsIndexer || property.IsRequired ||
                property.GetMethod is not { DeclaredAccessibility: Accessibility.Public } getter ||
                property.SetMethod is not { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false } setter ||
                IsErrorObsolete(property) || IsErrorObsolete(getter) || IsErrorObsolete(setter) ||
                property.Type is not INamedTypeSymbol { TypeArguments.Length: 1 } list ||
                !IsFrameworkType(module, list.OriginalDefinition, "System.Collections.Generic.List`1") ||
                list.TypeArguments[0].NullableAnnotation == NullableAnnotation.Annotated ||
                !SymbolEqualityComparer.Default.Equals(list.TypeArguments[0], CoreAssemblyCache.Get(coreAssembly).GetType("System.Text.Xml.Nodes." + node)))
                return $"wildcard '{property.Name}' requires a public read-write List<{node}> property";

            if (elements)
            {
                bool propUnfiltered = false;
                bool propFiltered = false;
                foreach (AttributeData ea in elementAttrs!)
                {
                    if (!TryExtractAnyElementFilter(ea, out string? filterName, out string? filterNs, out string? filterError))
                        return filterError!;
                    if (filterName is null)
                    {
                        if (propUnfiltered || hasCatchAllElements)
                            return $"type '{model.Name}' allows only one catch-all XML element wildcard";
                        propUnfiltered = true;
                        hasCatchAllElements = true;
                    }
                    else
                    {
                        propFiltered = true;
                        if (!(seenFilters ??= []).Add((filterName, filterNs!)))
                            return $"type '{model.Name}' has duplicate wildcard element filter '{{{filterNs}}}{filterName}'";
                    }
                }
                if (propUnfiltered && propFiltered)
                    return $"wildcard '{property.Name}' cannot mix filtered and unfiltered [XmlAnyElement] attributes";
            }
        }
        if (seenFilters is { Count: > 0 })
        {
            foreach (var p in ReadableProperties(coreAssembly, model))
            {
                var pf = PropertyFactsCache.Get(p, coreAssembly);
                if (!string.Equals(pf.Kind, "Element", StringComparison.Ordinal)) continue;
                if (TryAnalyzeChoice(coreAssembly, module, model, p, p.Type, out GeneratedChoicePlan? cPlan, out _) && cPlan is not null)
                {
                    for (int bIdx = 0; bIdx < cPlan.Branches.Length; bIdx++)
                    {
                        var br = cPlan.Branches[bIdx];
                        if (seenFilters.Contains((br.Name, br.NamespaceUri)))
                            return $"wildcard element filter '{{{br.NamespaceUri}}}{br.Name}' duplicates a declared choice branch on '{model.Name}'";
                    }
                    continue;
                }
                string name = ResolveGeneratedPropertyName(coreAssembly, model, p, contextPropertyNamingPolicy);
                if (seenFilters.Contains((name, pf.Namespace)))
                    return $"wildcard element filter '{{{pf.Namespace}}}{name}' duplicates a declared element member on '{model.Name}'";
            }
            foreach (var field in MappedFields(coreAssembly, model))
            {
                if (GetFieldIgnoreCondition(coreAssembly, field, null, out _) == 1) continue;
                string name = ResolveGeneratedFieldName(coreAssembly, model, field, isIncluded: false, contextPropertyNamingPolicy);
                string ns = FieldNamespace(coreAssembly, field);
                if (seenFilters.Contains((name, ns)))
                    return $"wildcard element filter '{{{ns}}}{name}' duplicates a declared element member on '{model.Name}'";
            }
            foreach (var field in IncludedFields(coreAssembly, model))
            {
                if (GetFieldIgnoreCondition(coreAssembly, field, null, out _) == 1) continue;
                string name = ResolveGeneratedFieldName(coreAssembly, model, field, isIncluded: true, contextPropertyNamingPolicy);
                string ns = IncludedFieldNamespace(coreAssembly, field);
                if (seenFilters.Contains((name, ns)))
                    return $"wildcard element filter '{{{ns}}}{name}' duplicates a declared element member on '{model.Name}'";
            }
        }
        return null;
    }

    private static bool TryExtractAnyElementFilter(AttributeData attribute, out string? name, out string? ns, out string? error)
    {
        name = null;
        ns = null;
        error = null;
        if (attribute.ConstructorArguments.Length == 0)
            return true;
        if (attribute.ConstructorArguments[0].Value is not string filterName || filterName.Length == 0)
        {
            error = "[XmlAnyElement(name)] requires a non-empty XML local name";
            return false;
        }
        if (!XmlNameCharacters.IsNCName(filterName))
        {
            error = $"[XmlAnyElement(\"{filterName}\")] requires a valid XML local name without colons";
            return false;
        }
        string filterNs = string.Empty;
        if (attribute.ConstructorArguments.Length >= 2)
        {
            object? nsArg = attribute.ConstructorArguments[1].Value;
            if (nsArg is string s) filterNs = s;
            else if (nsArg is not null)
            {
                error = "[XmlAnyElement(name, ns)] namespace must be a string or null";
                return false;
            }
        }
        if (!AreValidXmlCharacters(filterNs))
        {
            error = $"[XmlAnyElement(\"{filterName}\", ...)] contains invalid XML characters in its namespace";
            return false;
        }
        name = filterName;
        ns = filterNs;
        return true;
    }

    private static bool AreValidXmlCharacters(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1])) return false;
                i++;
                continue;
            }
            if (char.IsLowSurrogate(c)) return false;
            if (c < 0x20 && c is not ('\t' or '\n' or '\r')) return false;
            if (c is '\uFFFE' or '\uFFFF') return false;
        }
        return true;
    }

    private static void AppendWildcardMembers(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        string modelType = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        foreach (var property in ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).WildcardMembers)
        {
            string member = "((" + modelType + ")o)." + Escape(property.Name);
            List<AttributeData>? elementAttrs = null;
            foreach (AttributeData attr in property.GetAttributes())
            {
                if (attr.AttributeClass is { } attrType &&
                    SymbolEqualityComparer.Default.Equals(attrType.ContainingAssembly, coreAssembly) &&
                    string.Equals(attrType.ToDisplayString(), AnyElementAttr, StringComparison.Ordinal))
                    (elementAttrs ??= []).Add(attr);
            }

            if (elementAttrs is { Count: > 0 })
            {
                if (elementAttrs.Count == 1 && elementAttrs[0].ConstructorArguments.Length == 0)
                {
                    b.Append(".WithAnyElements(static o => ").Append(member)
                        .Append(", static (o,v) => ").Append(member).Append(" = v)");
                }
                else if (elementAttrs.Count == 1)
                {
                    string filterName = (string)elementAttrs[0].ConstructorArguments[0].Value!;
                    string filterNs = elementAttrs[0].ConstructorArguments.Length >= 2 && elementAttrs[0].ConstructorArguments[1].Value is string s ? s : string.Empty;
                    b.Append(".WithAnyElements(").Append(Literal(filterName)).Append(", ").Append(Literal(filterNs))
                        .Append(", static o => ").Append(member)
                        .Append(", static (o,v) => ").Append(member).Append(" = v)");
                }
                else
                {
                    b.Append(".WithAnyElements(new global::System.Text.Xml.XmlExpandedName[] { ");
                    for (int i = 0; i < elementAttrs.Count; i++)
                    {
                        if (i > 0) b.Append(", ");
                        string filterName = (string)elementAttrs[i].ConstructorArguments[0].Value!;
                        string filterNs = elementAttrs[i].ConstructorArguments.Length >= 2 && elementAttrs[i].ConstructorArguments[1].Value is string s ? s : string.Empty;
                        b.Append("new global::System.Text.Xml.XmlExpandedName(").Append(Literal(filterName)).Append(", ").Append(Literal(filterNs)).Append(')');
                    }
                    b.Append(" }, static o => ").Append(member)
                        .Append(", static (o,v) => ").Append(member).Append(" = v)");
                }
            }
            else
            {
                b.Append(".WithAnyAttributes(static o => ").Append(member)
                    .Append(", static (o,v) => ").Append(member).Append(" = v)");
            }
        }
    }
}
