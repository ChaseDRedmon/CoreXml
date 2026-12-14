using System.Text;
using Microsoft.CodeAnalysis;

namespace System.Text.Xml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const string AnyElementAttr = "System.Text.Xml.Serialization.XmlAnyElementAttribute";
    private const string AnyAttributeAttr = "System.Text.Xml.Serialization.XmlAnyAttributeAttribute";

    private static string? ValidateWildcardMembers(IAssemblySymbol coreAssembly, IModuleSymbol module,
        INamedTypeSymbol model)
    {
        var facts = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly);
        if (facts.WildcardMembers.Length == 0) return null;
        if (model.TypeKind != TypeKind.Class || facts.ExtensionDataMembers.Length != 0 ||
            FindDirectAttributeOrSubclass(coreAssembly, model, ConverterAttr) is not null)
            return $"type '{model.Name}' cannot combine XML wildcards with [XmlExtensionData] or a custom converter";
        if (facts.UnmappedAttribute is { ConstructorArguments.Length: > 0 } u && u.ConstructorArguments[0].Value is 1)
            return $"type '{model.Name}' cannot combine XML wildcards with Disallow";

        bool hasElements = false, hasAttributes = false;
        foreach (var property in facts.WildcardMembers)
        {
            bool elements = FindDirectAttributeOrSubclass(coreAssembly, property, AnyElementAttr) is not null;
            bool attributes = FindDirectAttributeOrSubclass(coreAssembly, property, AnyAttributeAttr) is not null;
            if (elements == attributes || (elements && hasElements) || (attributes && hasAttributes))
                return $"type '{model.Name}' allows one distinct wildcard property of each kind";
            hasElements |= elements;
            hasAttributes |= attributes;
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
            foreach (AttributeData attribute in property.GetAttributes())
                if (attribute.AttributeClass is { } type && SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, coreAssembly) &&
                    type.ToDisplayString() is not (AnyElementAttr or AnyAttributeAttr))
                    return $"wildcard '{property.Name}' cannot have another XML member mapping";
        }
        return null;
    }

    private static void AppendWildcardMembers(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        foreach (var property in ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).WildcardMembers)
        {
            string member = "((" + property.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) +
                ")o)." + Escape(property.Name);
            bool elements = FindDirectAttributeOrSubclass(coreAssembly, property, AnyElementAttr) is not null;
            b.Append(elements ? ".WithAnyElements(" : ".WithAnyAttributes(")
                .Append("static o => ").Append(member).Append(", static (o,v) => ").Append(member).Append(" = v)");
        }
    }
}
