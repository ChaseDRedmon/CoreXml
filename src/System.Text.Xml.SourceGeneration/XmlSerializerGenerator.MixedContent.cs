using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using System.Text.Xml.Internal;

namespace System.Text.Xml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private readonly struct GeneratedMixedBranch(string name, string ns, ITypeSymbol branchType)
    {
        public readonly string Name = name;
        public readonly string Namespace = ns;
        public readonly ITypeSymbol BranchType = branchType;
    }

    private sealed class GeneratedMixedContentPlan(
        ISymbol member,
        ITypeSymbol memberType,
        bool isNodeList,
        GeneratedMixedBranch[] branches,
        bool allowsAnyElement)
    {
        public ISymbol Member { get; } = member;
        public ITypeSymbol MemberType { get; } = memberType;
        public bool IsNodeList { get; } = isNodeList;
        public GeneratedMixedBranch[] Branches { get; } = branches;
        public bool AllowsAnyElement { get; } = allowsAnyElement;
    }

    private static bool SupportsWithMixedContent(IAssemblySymbol coreAssembly)
    {
        var typeInfo = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo");
        return typeInfo is not null && typeInfo.GetMembers("WithMixedContent").OfType<IMethodSymbol>().Any(m => !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public);
    }

    private static bool IsXmlNodeTypeSymbol(ITypeSymbol t) =>
        t is INamedTypeSymbol nt &&
        string.Equals(nt.MetadataName, "XmlNode", StringComparison.Ordinal) &&
        string.Equals(nt.ContainingNamespace?.ToDisplayString(), "System.Text.Xml.Nodes", StringComparison.Ordinal);

    private static bool IsNodeListMixedMemberType(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol arr && arr.Rank == 1 && IsXmlNodeTypeSymbol(arr.ElementType))
            return true;
        if (type is INamedTypeSymbol named && named.IsGenericType && named.TypeArguments.Length == 1 &&
            IsXmlNodeTypeSymbol(named.TypeArguments[0]))
        {
            string ns = named.ContainingNamespace?.ToDisplayString() ?? "";
            return string.Equals(ns, "System.Collections.Generic", StringComparison.Ordinal) &&
                   named.MetadataName is "List`1" or "IList`1" or "ICollection`1" or "IReadOnlyList`1" or "IReadOnlyCollection`1" or "IEnumerable`1";
        }
        return false;
    }

    private static bool TryExtractMixedContentBranches(
        IAssemblySymbol coreAssembly,
        ISymbol member,
        out GeneratedMixedBranch[] branches,
        out bool allowsAnyElement,
        out string? error)
    {
        branches = [];
        allowsAnyElement = false;
        error = null;
        var core = CoreAssemblyCache.Get(coreAssembly);
        var stxElem = core.GetType("System.Text.Xml.Serialization.XmlElementAttribute");
        var stxAny = core.GetType("System.Text.Xml.Serialization.XmlAnyElementAttribute");
        var list = new List<GeneratedMixedBranch>();
        bool hasStx = false;

        foreach (var a in member.GetAttributes())
        {
            var ac = a.AttributeClass;
            if (ac is null) continue;
            if ((stxAny is not null && SymbolEqualityComparer.Default.Equals(ac, stxAny)) || IsBclXmlAttr(ac, "XmlAnyElementAttribute"))
                allowsAnyElement = true;
            if (stxElem is not null && SymbolEqualityComparer.Default.Equals(ac, stxElem))
                hasStx = true;
        }

        foreach (var a in member.GetAttributes())
        {
            var ac = a.AttributeClass;
            if (ac is null) continue;
            bool matchStx = stxElem is not null && SymbolEqualityComparer.Default.Equals(ac, stxElem);
            bool matchBcl = !hasStx && IsBclXmlAttr(ac, "XmlElementAttribute");
            if (!matchStx && !matchBcl) continue;

            string? name = null;
            string ns = "";
            ITypeSymbol? branchType = null;

            if (a.ConstructorArguments.Length == 1)
            {
                if (a.ConstructorArguments[0].Value is string s) name = s;
                else if (a.ConstructorArguments[0].Value is ITypeSymbol t) branchType = t;
            }
            else if (a.ConstructorArguments.Length == 2)
            {
                if (a.ConstructorArguments[0].Value is string s) name = s;
                if (a.ConstructorArguments[1].Value is ITypeSymbol t) branchType = t;
            }
            foreach (var na in a.NamedArguments)
            {
                if (na.Key is "ElementName" or "Name" && na.Value.Value is string s) name = s;
                else if (string.Equals(na.Key, "Namespace", StringComparison.Ordinal) && na.Value.Value is string sNs) ns = sNs ?? "";
                else if (string.Equals(na.Key, "Type", StringComparison.Ordinal) && na.Value.Value is ITypeSymbol t) branchType = t;
            }
            if (branchType is null)
            {
                error = $"mixed-content [XmlElement] on '{member.Name}' requires an explicit Type argument";
                return false;
            }
            if (branchType.SpecialType == SpecialType.System_String)
            {
                error = $"mixed-content [XmlElement] branch on '{member.Name}' cannot use string because plain text is represented as string";
                return false;
            }
            string resolvedName = string.IsNullOrEmpty(name)
                ? XmlNameCharacters.EncodeLocalName(branchType.Name)
                : name!;
            list.Add(new GeneratedMixedBranch(resolvedName, ns, branchType));
        }

        branches = list.Count == 0 ? [] : list.ToArray();
        return true;
    }

    private static string? ValidateMixedContentMember(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        (SemanticModel Model, int Position) binding,
        INamedTypeSymbol model,
        out GeneratedMixedContentPlan? plan)
    {
        plan = null;
        ISymbol[] mixedMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).MixedContentMembers;
        if (mixedMembers.Length == 0) return null;
        if (!SupportsWithMixedContent(coreAssembly))
            return $"type '{model.Name}' uses mixed content on a core assembly without WithMixedContent";
        if (model.TypeKind != TypeKind.Class)
            return $"mixed content on '{model.Name}' is only supported on reference types";
        if (mixedMembers.Length > 1)
            return $"type '{model.Name}' cannot declare more than one mixed-content member";

        var modelFacts = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly);
        if (modelFacts.ExtensionDataMembers.Length > 0)
            return $"mixed-content type '{model.Name}' cannot also declare [XmlExtensionData]";
        if (modelFacts.TextMember is not null)
            return $"mixed-content type '{model.Name}' cannot also declare a scalar [XmlText] member";
        foreach (var rp in modelFacts.ReadableProperties)
        {
            if (GetIgnoreCondition(coreAssembly, rp) == 1) continue;
            if (string.Equals(GetKind(coreAssembly, rp), "Element", StringComparison.Ordinal))
                return $"mixed-content type '{model.Name}' cannot declare separate element property '{rp.Name}'";
        }
        foreach (var mf in modelFacts.MappedFields)
            return $"mixed-content type '{model.Name}' cannot declare separate element field '{mf.Name}'";
        var core = CoreAssemblyCache.Get(coreAssembly);
        var ignoreAttrType = core.GetType("System.Text.Xml.Serialization.XmlIgnoreAttribute");
        var attrAttrType = core.GetType("System.Text.Xml.Serialization.XmlAttributeAttribute");
        foreach (var incf in modelFacts.IncludedFields)
        {
            bool fieldIgnored = false;
            bool fieldIsAttr = false;
            foreach (var fa in incf.GetAttributes())
            {
                var fac = fa.AttributeClass;
                if (fac is null) continue;
                if (IsBclXmlAttr(fac, "XmlIgnoreAttribute"))
                {
                    fieldIgnored = true;
                }
                else if (ignoreAttrType is not null && SymbolEqualityComparer.Default.Equals(fac, ignoreAttrType))
                {
                    int cond = 1;
                    foreach (var na in fa.NamedArguments)
                        if (string.Equals(na.Key, "Condition", StringComparison.Ordinal) && na.Value.Value is int v) cond = v;
                    if (cond == 1) fieldIgnored = true;
                }
                else if ((attrAttrType is not null && SymbolEqualityComparer.Default.Equals(fac, attrAttrType)) || IsBclXmlAttr(fac, "XmlAttributeAttribute"))
                {
                    fieldIsAttr = true;
                }
            }
            if (fieldIgnored) continue;
            if (!fieldIsAttr)
                return $"mixed-content type '{model.Name}' cannot declare separate element or text field '{incf.Name}'";
        }
        var anyElemAttr = core.GetType("System.Text.Xml.Serialization.XmlAnyElementAttribute");
        if (anyElemAttr is not null)
        {
            foreach (var wm in modelFacts.WildcardMembers)
            {
                if (wm.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, anyElemAttr)))
                    return $"mixed-content type '{model.Name}' cannot declare separate [XmlAnyElement] member '{wm.Name}'";
            }
        }

        ISymbol member = mixedMembers[0];
        foreach (var a in member.GetAttributes())
        {
            var ac = a.AttributeClass;
            if (ac is null) continue;
            if ((SymbolEqualityComparer.Default.Equals(ac, core.GetType("System.Text.Xml.Serialization.XmlTextAttribute")) ||
                 IsBclXmlAttr(ac, "XmlTextAttribute")) &&
                a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is ITypeSymbol textType &&
                textType.SpecialType != SpecialType.System_String)
            {
                return $"mixed-content [XmlText] member '{member.Name}' on '{model.Name}' only supports string text";
            }
            if (SymbolEqualityComparer.Default.Equals(ac, core.GetType("System.Text.Xml.Serialization.XmlAttributeAttribute")) ||
                IsBclXmlAttr(ac, "XmlAttributeAttribute") ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("System.Text.Xml.Serialization.XmlArrayAttribute")) ||
                IsBclXmlAttr(ac, "XmlArrayAttribute") ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("System.Text.Xml.Serialization.XmlArrayItemAttribute")) ||
                IsBclXmlAttr(ac, "XmlArrayItemAttribute") ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("System.Text.Xml.Serialization.XmlAnyAttributeAttribute")) ||
                IsBclXmlAttr(ac, "XmlAnyAttributeAttribute") ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("System.Text.Xml.Serialization.XmlChoiceIdentifierAttribute")) ||
                IsBclXmlAttr(ac, "XmlChoiceIdentifierAttribute") ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("System.Text.Xml.Serialization.XmlConverterAttribute")))
            {
                return $"mixed-content member '{member.Name}' on '{model.Name}' has conflicting XML mapping attributes";
            }
        }

        ITypeSymbol memberType;
        if (member is IPropertySymbol prop)
        {
            if (prop.IsStatic || prop.IsIndexer || IsErrorObsolete(prop) || prop.GetMethod is null || IsErrorObsolete(prop.GetMethod))
                return $"mixed-content property '{prop.Name}' must be a non-static non-indexed readable instance property";
            memberType = prop.Type;
            bool needUnsafeGet = prop.GetMethod.DeclaredAccessibility != Accessibility.Public;
            bool needUnsafeSet = prop.SetMethod is not null && !IsErrorObsolete(prop.SetMethod) &&
                (prop.SetMethod.DeclaredAccessibility != Accessibility.Public || prop.SetMethod.IsInitOnly);
            if ((needUnsafeGet || needUnsafeSet) && !CanEmitUnsafeAccessors(module, binding))
                return $"non-public or init-only mixed-content property '{prop.Name}' requires UnsafeAccessorAttribute";
        }
        else if (member is IFieldSymbol field)
        {
            if (field.IsStatic || field.IsConst || field.IsVolatile || IsErrorObsolete(field))
                return $"mixed-content field '{field.Name}' must be a non-static non-const instance field";
            memberType = field.Type;
            if (field.DeclaredAccessibility != Accessibility.Public && !CanEmitUnsafeAccessors(module, binding))
                return $"non-public mixed-content field '{field.Name}' requires UnsafeAccessorAttribute";
        }
        else
        {
            return $"mixed-content member '{member.Name}' is unsupported";
        }

        if (!CanEmitType(binding, memberType))
            return $"mixed-content member '{member.Name}' type cannot be emitted";

        bool isNodeList = IsNodeListMixedMemberType(memberType);
        if (isNodeList)
        {
            if (TryExtractMixedContentBranches(coreAssembly, member, out var nodeBranches, out bool nodeAny, out _) &&
                (nodeBranches.Length > 0 || nodeAny))
            {
                return $"XmlNode mixed-content member '{member.Name}' on '{model.Name}' cannot combine [XmlElement] or [XmlAnyElement]";
            }
            plan = new GeneratedMixedContentPlan(member, memberType, isNodeList: true, [], allowsAnyElement: false);
            return null;
        }

        if (!TryExtractMixedContentBranches(coreAssembly, member, out GeneratedMixedBranch[] branches, out bool allowsAny, out string? branchErr))
            return branchErr;

        if (branches.Length == 0 && !allowsAny)
            return $"mixed-content member '{member.Name}' on '{model.Name}' requires at least one [XmlElement] branch or [XmlAnyElement]";

        var xmlElementNodeType = core.GetType("System.Text.Xml.Nodes.XmlElementNode");
        var seenNames = new HashSet<(string, string)>();
        var seenTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        for (int i = 0; i < branches.Length; i++)
        {
            if (allowsAny && xmlElementNodeType is not null && SymbolEqualityComparer.Default.Equals(branches[i].BranchType, xmlElementNodeType))
                return $"mixed-content branch on '{model.Name}' cannot declare XmlElementNode when [XmlAnyElement] is also enabled";
            if (!CanEmitType(binding, branches[i].BranchType))
                return $"mixed-content branch type '{branches[i].BranchType.ToDisplayString()}' cannot be emitted";
            if (!seenNames.Add((branches[i].Name, branches[i].Namespace)))
                return $"duplicate mixed-content branch '{{{branches[i].Namespace}}}{branches[i].Name}' on '{model.Name}'";
            if (!seenTypes.Add(branches[i].BranchType))
                return $"duplicate mixed-content branch type '{branches[i].BranchType.ToDisplayString()}' on '{model.Name}'";
        }

        plan = new GeneratedMixedContentPlan(member, memberType, isNodeList: false, branches, allowsAny);
        return null;
    }

    private static void CollectMixedContentUnsafeMemberNames(ISymbol member, int modelIndex, List<string> reserved)
    {
        if (member is IPropertySymbol prop)
        {
            if (prop.GetMethod is { DeclaredAccessibility: not Accessibility.Public })
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}MixedGet"));
            if (prop.SetMethod is { } sm && (sm.DeclaredAccessibility != Accessibility.Public || sm.IsInitOnly))
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}MixedSet"));
        }
        else if (member is IFieldSymbol field && field.DeclaredAccessibility != Accessibility.Public)
        {
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}MixedField"));
        }
    }

    private static void EmitMixedContentUnsafeAccessors(StringBuilder b, int modelIndex, ISymbol member)
    {
        var typeFormat = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        if (member is IPropertySymbol prop)
        {
            string ownerType = prop.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string memberType = prop.Type.ToDisplayString(typeFormat);
            if (prop.GetMethod is { DeclaredAccessibility: not Accessibility.Public } gm)
            {
                string methodName = string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}MixedGet");
                b.Append('[').Append(UnsafeAccessorAttributeRef).Append('(').Append(UnsafeAccessorKindRef).Append(".Method, Name = ").Append(Literal(gm.Name)).AppendLine(")]");
                b.Append("private static extern ").Append(memberType).Append(' ').Append(methodName).Append('(').Append(ownerType).AppendLine(" instance);");
            }
            if (prop.SetMethod is { } sm && (sm.DeclaredAccessibility != Accessibility.Public || sm.IsInitOnly))
            {
                string methodName = string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}MixedSet");
                b.Append('[').Append(UnsafeAccessorAttributeRef).Append('(').Append(UnsafeAccessorKindRef).Append(".Method, Name = ").Append(Literal(sm.Name)).AppendLine(")]");
                b.Append("private static extern void ").Append(methodName).Append('(').Append(ownerType).Append(" instance, ").Append(memberType).AppendLine(" value);");
            }
        }
        else if (member is IFieldSymbol field && field.DeclaredAccessibility != Accessibility.Public)
        {
            string ownerType = field.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string memberType = field.Type.ToDisplayString(typeFormat);
            string methodName = string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}MixedField");
            b.Append('[').Append(UnsafeAccessorAttributeRef).Append('(').Append(UnsafeAccessorKindRef).Append(".Field, Name = ").Append(Literal(field.Name)).AppendLine(")]");
            b.Append("private static extern ref ").Append(memberType).Append(' ').Append(methodName).Append('(').Append(ownerType).AppendLine(" instance);");
        }
    }

    private static void AppendWithMixedContent(StringBuilder b, IAssemblySymbol coreAssembly, int modelIndex, ISymbol member)
    {
        var format = SymbolDisplayFormat.FullyQualifiedFormat;
        string ownerType;
        ITypeSymbol memberType;
        string getExpr;
        string setExpr;

        if (member is IPropertySymbol prop)
        {
            ownerType = prop.ContainingType.ToDisplayString(format);
            memberType = prop.Type;
            string memberTypeStr = memberType.ToDisplayString(format);
            getExpr = prop.GetMethod!.DeclaredAccessibility != Accessibility.Public
                ? string.Create(CultureInfo.InvariantCulture, $"static o => __xmlInfo{modelIndex}MixedGet(({ownerType})o)")
                : $"static o => (({ownerType})o).{Escape(prop.Name)}";
            if (prop.SetMethod is null || IsErrorObsolete(prop.SetMethod))
                setExpr = "null";
            else if (prop.SetMethod.DeclaredAccessibility != Accessibility.Public || prop.SetMethod.IsInitOnly)
                setExpr = string.Create(CultureInfo.InvariantCulture, $"static (o, v) => __xmlInfo{modelIndex}MixedSet(({ownerType})o, ({memberTypeStr})v!)");
            else
                setExpr = $"static (o, v) => (({ownerType})o).{Escape(prop.Name)} = ({memberTypeStr})v!";
        }
        else
        {
            var field = (IFieldSymbol)member;
            ownerType = field.ContainingType.ToDisplayString(format);
            memberType = field.Type;
            string memberTypeStr = memberType.ToDisplayString(format);
            if (field.DeclaredAccessibility != Accessibility.Public)
            {
                getExpr = string.Create(CultureInfo.InvariantCulture, $"static o => __xmlInfo{modelIndex}MixedField(({ownerType})o)");
                setExpr = field.IsReadOnly
                    ? "null"
                    : string.Create(CultureInfo.InvariantCulture, $"static (o, v) => __xmlInfo{modelIndex}MixedField(({ownerType})o) = ({memberTypeStr})v!");
            }
            else
            {
                getExpr = $"static o => (({ownerType})o).{Escape(field.Name)}";
                setExpr = field.IsReadOnly
                    ? "null"
                    : $"static (o, v) => (({ownerType})o).{Escape(field.Name)} = ({memberTypeStr})v!";
            }
        }

        string mtDisplay = memberType.ToDisplayString(format);
        if (IsNodeListMixedMemberType(memberType))
        {
            b.Append(".WithMixedContent(global::System.Text.Xml.Serialization.Metadata.XmlMixedContentInfo.CreateNodeList(typeof(")
                .Append(mtDisplay).Append("), ").Append(getExpr).Append(", ").Append(setExpr).Append("))");
            return;
        }

        TryExtractMixedContentBranches(coreAssembly, member, out GeneratedMixedBranch[] branches, out bool allowsAny, out _);
        b.Append(".WithMixedContent(global::System.Text.Xml.Serialization.Metadata.XmlMixedContentInfo.CreateTypedChoice(typeof(")
            .Append(mtDisplay).Append("), ").Append(getExpr).Append(", ").Append(setExpr)
            .Append(", new global::System.Text.Xml.Serialization.Metadata.XmlChoiceBranch[] { ");
        for (int i = 0; i < branches.Length; i++)
        {
            if (i > 0) b.Append(", ");
            b.Append("new global::System.Text.Xml.Serialization.Metadata.XmlChoiceBranch(")
                .Append(Literal(branches[i].Name)).Append(", typeof(")
                .Append(branches[i].BranchType.ToDisplayString(format)).Append("), ")
                .Append(Literal(branches[i].Namespace)).Append(')');
        }
        b.Append(" }, ").Append(allowsAny ? "true" : "false").Append("))");
    }
}
