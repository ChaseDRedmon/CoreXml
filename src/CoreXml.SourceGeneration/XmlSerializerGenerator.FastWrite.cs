using System.Text;
using CoreXml.Internal;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static bool IsByteArray(ITypeSymbol type) =>
        type is IArrayTypeSymbol array && array.IsSZArray && array.ElementType.SpecialType == SpecialType.System_Byte;

    private static bool CanEmitFastBase64Write(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitFastBase64Write", static asm =>
        {
            var buffer = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.FastUtf8Buffer");
            if (buffer is not INamedTypeSymbol bufferType) return false;
            return bufferType.GetMembers("WriteBase64").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 1 &&
                m.Parameters[0].Type is INamedTypeSymbol span &&
                string.Equals(span.OriginalDefinition.ToDisplayString(), "System.ReadOnlySpan<T>", StringComparison.Ordinal) &&
                span.TypeArguments[0].SpecialType == SpecialType.System_Byte);
        });

    private static List<INamedTypeSymbol> ComputeWriteSupportedModels(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models, bool contextInferClosed = false, bool contextPreserveInitOnly = false, int contextPropertyNamingPolicy = 0)
    {
        bool extendedWriteScalars = CanEmitExtendedWriteScalars(coreAssembly);
        bool fastBase64 = CanEmitFastBase64Write(coreAssembly);
        var modelSet = new HashSet<INamedTypeSymbol>(models, SymbolEqualityComparer.Default);
        var supported = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var inProgress = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var model in models)
        {
            if (supported.Contains(model)) continue;
            var reason = IsWriteSupportedModel(coreAssembly, module, modelSet, supported, inProgress, model, extendedWriteScalars, fastBase64, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy);
            if (reason is null)
                supported.Add(model);
        }
        var depthMemo = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        const int DefaultMaxDepth = 64;
        var bounded = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var model in supported)
        {
            if (ComputeStaticMaxWriteDepth(coreAssembly, module, model, supported, depthMemo) <= DefaultMaxDepth)
                bounded.Add(model);
        }
        return models.Where(m => bounded.Contains(m)).ToList();
    }

    private static HashSet<INamedTypeSymbol> ComputeModelsWithNonNullableImmutableArray(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels)
    {
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var result = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in writeModels)
        {
            foreach (var p in Properties(m))
            {
                if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                    continue;
                if (!IsNullableValueType(p.Type) &&
                    TryClassifyFastCollection(coreAssembly, module, p.Type, out var colKind, out _) &&
                    colKind == FastCollectionKind.ImmutableArray)
                {
                    result.Add(m);
                    break;
                }
            }
        }
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in writeModels)
            {
                if (result.Contains(m)) continue;
                foreach (var p in Properties(m))
                {
                    if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                        continue;
                    ITypeSymbol child = TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out var itemType)
                        ? UnwrapNullable(coreAssembly, itemType)
                        : UnwrapNullable(coreAssembly, p.Type);
                    if (child is INamedTypeSymbol childModel && writeSet.Contains(childModel) && result.Contains(childModel))
                    {
                        result.Add(m);
                        changed = true;
                        break;
                    }
                }
            }
        }
        return result;
    }

    private static int ComputeStaticMaxWriteDepth(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> supported,
        Dictionary<INamedTypeSymbol, int> memo)
    {
        if (memo.TryGetValue(model, out int cached))
            return cached;

        memo[model] = 65; // Guard against unexpected cycles.
        int maxChildDepth = 0;
        foreach (var p in Properties(model))
        {
            if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                continue;

            var t = UnwrapNullable(coreAssembly, p.Type);
            int propDepth;
            if (IsByteArray(t))
            {
                propDepth = 1;
            }
            else if (TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out var itemType))
            {
                var item = UnwrapNullable(coreAssembly, itemType);
                int itemDepth = item is INamedTypeSymbol itemModel && itemModel.TypeKind == TypeKind.Class && supported.Contains(itemModel)
                    ? ComputeStaticMaxWriteDepth(coreAssembly, module, itemModel, supported, memo)
                    : 1;
                propDepth = IsUnwrappedElement(coreAssembly, p) ? itemDepth : 1 + itemDepth;
            }
            else if (t is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Class && supported.Contains(nested))
            {
                propDepth = ComputeStaticMaxWriteDepth(coreAssembly, module, nested, supported, memo);
            }
            else
            {
                propDepth = 1;
            }

            if (propDepth > maxChildDepth)
                maxChildDepth = propDepth;
        }

        int totalDepth = 1 + maxChildDepth;
        memo[model] = totalDepth;
        return totalDepth;
    }

    private static string? IsWriteSupportedModel(IAssemblySymbol coreAssembly, IModuleSymbol module, HashSet<INamedTypeSymbol> modelSet,
        HashSet<INamedTypeSymbol> supported, HashSet<INamedTypeSymbol> inProgress, INamedTypeSymbol model, bool extendedWriteScalars, bool fastBase64, bool contextInferClosed = false, bool contextPreserveInitOnly = false, int contextPropertyNamingPolicy = 0)
    {
        if (IsCSharpUnion(module, model)) return "model is a C# union";
        if (IsPolymorphicCandidate(coreAssembly, module, model, contextInferClosed)) return "model is polymorphic";
        if (HasIncludedMembers(coreAssembly, model)) return "model has XmlIncludeMember";
        if (HasAnyP7FFeature(coreAssembly, module, model, contextPropertyNamingPolicy, allowExtendedNumerics: CoreAssemblyCache.Get(coreAssembly).CanEmitExtendedFastWriteScalars)) return "model uses P7F naming/ignore/converter/extension/numeric contracts";
        if (model.TypeKind != TypeKind.Class || model.IsAbstract ||
            IsOpenGeneric(model) || !IsPubliclyVisibleTypeTree(model) ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))
            return "model is not a publicly visible non-abstract concrete class";
        if (AllMappedFields(coreAssembly, model).Length != 0) return "model has mapped fields";
        if (UnmappedAttribute(model, coreAssembly) is not null) return "model has XmlUnmappedMemberHandling";
        var rootNs = GetRootNamespace(coreAssembly, model);
        if (IsUnsupportedFastNamespace(rootNs))
            return "model has an unsupported root namespace";
        if (HasXmlOnCallback(coreAssembly, model)) return "model implements an IXmlOn lifecycle callback";
        if (Find(coreAssembly, model, Include) is not null) return "model has XmlInclude";
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            if (Properties(model).Any(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)))
                return "a model with a text member cannot also have element members";
            if (GetNamespace(coreAssembly, textMember).Length != 0) return $"property '{textMember.Name}' has a namespace";
            if (textMember.GetMethod is null) return $"property '{textMember.Name}' has no getter";
            if (IsShadowedByDerivedMember(model, textMember) && !IsPubliclyVisibleTypeTree(textMember.ContainingType))
                return $"property '{textMember.Name}' declaring type is not publicly visible";
            if (IsObsolete(textMember) || (textMember.GetMethod is not null && IsObsolete(textMember.GetMethod)) || (textMember.SetMethod is not null && IsObsolete(textMember.SetMethod))) return $"property '{textMember.Name}' has an obsolete member";
            if (GetIgnoreCondition(coreAssembly, textMember) is not (null or 0)) return $"property '{textMember.Name}' has an ignore condition";
            if (GetArrayItemError(coreAssembly, module, textMember, "Text") is { } textArrayItemError) return textArrayItemError;
            if (GetUnwrappedCollectionError(coreAssembly, module, textMember, "Text") is { } textUnwrappedError) return textUnwrappedError;
            var tt = UnwrapNullable(coreAssembly, textMember.Type);
            bool textIsByteArray = fastBase64 && tt is IArrayTypeSymbol textArr && IsByteArray(textArr);
            if (!textIsByteArray && !(tt is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars)))
                return $"property '{textMember.Name}' type is unsupported: text members must be scalars";
        }
        foreach (var p in Properties(model))
        {
            var kind = GetKind(coreAssembly, p);
            if (kind is null) continue;
            if (string.Equals(kind, "Text", StringComparison.Ordinal)) continue;
            if (!string.Equals(kind, "Element", StringComparison.Ordinal) && !string.Equals(kind, "Attribute", StringComparison.Ordinal)) return $"property '{p.Name}' is not an element or attribute member";
            if (string.Equals(kind, "Element", StringComparison.Ordinal) && IsUnsupportedFastNamespace(GetNamespace(coreAssembly, p)))
                return $"property '{p.Name}' has an unsupported namespace";
            if (string.Equals(kind, "Attribute", StringComparison.Ordinal) && GetNamespace(coreAssembly, p).Length != 0 && !IsXmlLanguage(coreAssembly, p)) return $"property '{p.Name}' has a namespace";
            if (p.GetMethod is null) return $"property '{p.Name}' has no getter";
            if (IsShadowedByDerivedMember(model, p) && !IsPubliclyVisibleTypeTree(p.ContainingType))
                return $"property '{p.Name}' declaring type is not publicly visible";
            if (IsObsolete(p) || (p.GetMethod is not null && IsObsolete(p.GetMethod)) || (p.SetMethod is not null && IsObsolete(p.SetMethod))) return $"property '{p.Name}' has an obsolete member";
            if (!CanGenerateIgnoreCondition(coreAssembly, module, model, p, kind, contextPreserveInitOnly)) return $"property '{p.Name}' has an ignore condition";
            if (GetArrayItemError(coreAssembly, module, p, kind) is { } arrayItemError) return arrayItemError;
            if (GetUnwrappedCollectionError(coreAssembly, module, p, kind) is { } unwrappedError) return unwrappedError;
            if (kind is "Attribute")
            {
                var t = UnwrapNullable(coreAssembly, p.Type);
                if (!(t is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars)))
                    return $"property '{p.Name}' type is unsupported: attribute members must be scalars";
                continue;
            }
            if (IsWriteSupportedType(coreAssembly, module, modelSet, supported, inProgress, p.Type, extendedWriteScalars, fastBase64, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy) is not null) return $"property '{p.Name}' type is unsupported";
        }
        return null;
    }

    private static string? IsWriteSupportedType(IAssemblySymbol coreAssembly, IModuleSymbol module, HashSet<INamedTypeSymbol> modelSet,
        HashSet<INamedTypeSymbol> supported, HashSet<INamedTypeSymbol> inProgress, ITypeSymbol type, bool extendedWriteScalars, bool fastBase64, bool contextInferClosed = false, bool contextPreserveInitOnly = false, int contextPropertyNamingPolicy = 0)
    {
        if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var itemType))
            return IsWriteSupportedCollectionItem(coreAssembly, module, modelSet, supported, inProgress, itemType, extendedWriteScalars, fastBase64, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy);
        type = UnwrapNullable(coreAssembly, type);
        if (type is IArrayTypeSymbol array)
        {
            if (IsByteArray(array))
                return fastBase64 ? null : "byte[] is serialized as base64 by the reflection path; not supported by the fast path";
            return "array type '" + type.ToDisplayString() + "' is not a supported one-dimensional SZ array";
        }
        if (type is INamedTypeSymbol named)
        {
            if (IsWriteSupportedScalarOrEnum(coreAssembly, named, extendedWriteScalars)) return null;
            if (named.TypeKind == TypeKind.Class && modelSet.Contains(named))
            {
                if (inProgress.Contains(named)) return "reference cycle";
                if (supported.Contains(named)) return null;
                inProgress.Add(named);
                var r = IsWriteSupportedModel(coreAssembly, module, modelSet, supported, inProgress, named, extendedWriteScalars, fastBase64, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy);
                inProgress.Remove(named);
                if (r is null) supported.Add(named);
                return r;
            }
        }
        return "type '" + type.ToDisplayString() + "' is not a supported scalar, collection, or registered model";
    }

    private static void EmitRootOpenTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals, string ignoreDefaultExpr)
    {
        var rootName = GetFastRoot(coreAssembly, m);
        var rootNs = GetRootNamespace(coreAssembly, m);
        var nsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
        if (HasAttributeProperties(coreAssembly, m))
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName, supportsUtf8Literals)).Append(");");
            b.AppendLine();
            b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(ref sb, __v, ").Append(ignoreDefaultExpr).Append(");");
            b.AppendLine();
            if (nsSuffix.Length != 0)
            {
                b.Append("sb.Write(").Append(Utf8BytesExpr(nsSuffix + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
            }
            else
            {
                b.Append("sb.WriteByte((byte)'>');");
                b.AppendLine();
            }
        }
        else
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName + nsSuffix + ">", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitRootCloseTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals)
    {
        b.Append("sb.Write(").Append(Utf8BytesExpr("</" + GetFastRoot(coreAssembly, m) + ">", supportsUtf8Literals)).Append(");");
        b.AppendLine();
    }

    private static void EmitRootSelfCloseTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals, string ignoreDefaultExpr)
    {
        var rootName = GetFastRoot(coreAssembly, m);
        var rootNs = GetRootNamespace(coreAssembly, m);
        var nsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
        if (HasAttributeProperties(coreAssembly, m))
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName, supportsUtf8Literals)).Append(");");
            b.AppendLine();
            b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(ref sb, __v, ").Append(ignoreDefaultExpr).Append(");");
            b.AppendLine();
            b.Append("sb.Write(").Append(Utf8BytesExpr(nsSuffix + " />", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
        else
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName + nsSuffix + " />", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitNestedElementOpen(StringBuilder b, string xmlName, IAssemblySymbol coreAssembly, INamedTypeSymbol nested, string sourceExpr, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, string? childNs, string indent, bool supportsUtf8Literals)
    {
        b.Append(indent).Append("sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append(");");
        b.AppendLine();
        if (HasAttributeProperties(coreAssembly, nested))
        {
            b.Append(indent).Append("AppendAttributes").Append(FastMethodName(nested)).Append("(ref sb, ").Append(sourceExpr).Append(", ignoreDefault);");
            b.AppendLine();
        }
        if (nsModels.Contains(model))
        {
            b.Append(indent).Append("if (").Append(NamespaceCondition(childNs)).Append(") sb.Write(").Append(Utf8BytesExpr(" xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitIdentityGuard(StringBuilder b, string sourceExpr, INamedTypeSymbol model, string localName = "__ident")
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        b.Append("global::System.Object? ").Append(localName).Append(" = ").Append(sourceExpr).Append(';');
        b.AppendLine();
        b.Append("if (").Append(localName).Append(" is not null && ").Append(localName).Append(".GetType() != typeof(").Append(full).Append(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
        b.AppendLine();
    }

    private static void EmitWriteMethod(StringBuilder b, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, bool supportIndentation, bool supportsUtf8Literals, bool contextPreserveInitOnly)
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var simple = FastMethodName(model);
        b.Append("private void Serialize").Append(simple).Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(full).Append(" o");
        if (supportIndentation) b.Append(", int depth");
        if (nsModels.Contains(model)) b.Append(", string? parentNs");
        b.Append(", bool ignoreNull, bool ignoreDefault) {");
        b.AppendLine();
        EmitIdentityGuard(b, "o", model);
        bool hasTextMember = GetTextMember(coreAssembly, model) is not null;
        if (!hasTextMember && supportIndentation)
        {
            b.Append("bool __wrote = false;");
            b.AppendLine();
        }
        var props = Properties(model)
            .Where(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
            .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
            .ToArray();
        for (int i = 0; i < props.Length; i++)
            EmitWriteProperty(b, coreAssembly, module, props[i], writeModels, nsModels, model, i, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly);
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
            EmitWriteText(b, coreAssembly, module, model, textMember, supportsUtf8Literals, contextPreserveInitOnly);
        if (!hasTextMember && supportIndentation)
        {
            b.Append("if (Options.WriteIndented && __wrote) AppendLayout(ref sb, depth);");
            b.AppendLine();
        }
        b.Append('}');
        b.AppendLine();
    }

    private static void EmitWriteText(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model, IPropertySymbol p, bool supportsUtf8Literals, bool contextPreserveInitOnly)
    {
        var propAccess = FormatFastPropertyAccess(model, p, "o");
        var t = UnwrapNullable(coreAssembly, p.Type);
        var isNullable = MemberNullable(p, p.Type, output: true, model) || t.IsReferenceType;
        if (!isNullable)
        {
            if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                b.Append("AppendEscaped(ref sb, ").Append(propAccess).Append(");");
            else
                EmitWriteScalarValue(b, coreAssembly, p.Type, propAccess, supportsUtf8Literals);
            b.AppendLine();
        }
        else if (IsNullableValueType(p.Type))
        {
            string? emptyCond = TryGetEmptyValueScalarCondition(coreAssembly, t, "__tx.Value");
            bool emptyEnumCheck = t is INamedTypeSymbol nullableEnumText && nullableEnumText.TypeKind == TypeKind.Enum &&
                TryAnalyzeFastEnum(coreAssembly, nullableEnumText, out var enumTextPlan) && enumTextPlan is not null && enumTextPlan.CanFormatEmpty;
            string emptyMsg = Literal($"Empty nullable text '{GetMemberName(coreAssembly, p)}' would read as null; use an element member.");
            if (IsEffectivelyRequired(coreAssembly, module, model, p, contextPreserveInitOnly))
            {
                b.Append("var __tx = ").Append(propAccess).Append("; if (__tx is null) global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(p.Name)).Append(");");
                b.AppendLine();
                if (emptyCond is not null)
                {
                    b.Append("if (").Append(emptyCond).Append(") throw new global::CoreXml.XmlProcessingException(").Append(emptyMsg).Append(");");
                    b.AppendLine();
                }
                if (emptyEnumCheck)
                {
                    b.Append("int __txStart = sb.Length; ");
                    EmitWriteScalarValue(b, coreAssembly, p.Type, "__tx", supportsUtf8Literals);
                    b.Append(" if (sb.Length == __txStart) throw new global::CoreXml.XmlProcessingException(").Append(emptyMsg).Append(");");
                }
                else
                {
                    EmitWriteScalarValue(b, coreAssembly, p.Type, "__tx", supportsUtf8Literals);
                }
            }
            else if (emptyEnumCheck)
            {
                b.Append("var __tx = ").Append(propAccess).Append("; if (__tx is not null) { int __txStart = sb.Length; ");
                EmitWriteScalarValue(b, coreAssembly, p.Type, "__tx", supportsUtf8Literals);
                b.Append(" if (sb.Length == __txStart) throw new global::CoreXml.XmlProcessingException(").Append(emptyMsg).Append("); }");
            }
            else if (emptyCond is not null)
            {
                b.Append("var __tx = ").Append(propAccess).Append("; if (__tx is not null) { if (").Append(emptyCond)
                    .Append(") throw new global::CoreXml.XmlProcessingException(").Append(emptyMsg).Append("); ");
                EmitWriteScalarValue(b, coreAssembly, p.Type, "__tx", supportsUtf8Literals);
                b.Append(" }");
            }
            else
            {
                b.Append("var __tx = ").Append(propAccess).Append("; if (__tx is not null) ");
                EmitWriteScalarValue(b, coreAssembly, p.Type, "__tx", supportsUtf8Literals);
            }
            b.AppendLine();
        }
        else
        {
            b.Append("var __tx = ").Append(propAccess).Append("; if (__tx is null) global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(p.Name)).Append(");");
            b.AppendLine();
            if (t is IArrayTypeSymbol textArr && IsByteArray(textArr))
                b.Append("sb.WriteBase64((global::System.ReadOnlySpan<byte>)__tx);");
            else if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                b.Append("AppendEscaped(ref sb, __tx);");
            else
                EmitWriteScalarValue(b, coreAssembly, p.Type, "__tx", supportsUtf8Literals);
            b.AppendLine();
        }
    }

    private static bool HasAttributeProperties(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).HasAttributeProperties;

    private static bool HasReadableBoolOption(IAssemblySymbol coreAssembly, string propertyName) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("BoolOption:" + propertyName, asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers(propertyName).OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.Type.SpecialType == SpecialType.System_Boolean &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool CanEmitCollectionItemOptionGuard(IAssemblySymbol coreAssembly) =>
        HasReadableBoolOption(coreAssembly, "UseCollectionPropertyNameAsItemName");

    private static bool CanEmitXsiTypeDiscriminatorOptionGuard(IAssemblySymbol coreAssembly) =>
        HasReadableBoolOption(coreAssembly, "UseXsiTypeDiscriminator");

    private static bool CanEmitTypeDiscriminatorAttributeOptionGuard(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("Option:TypeDiscriminatorAttribute", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers("TypeDiscriminatorAttribute").OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool CanEmitNamespacesOptionGuard(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("Option:Namespaces", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers("Namespaces").OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool CanEmitReferenceHandlerOptionGuard(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("Option:ReferenceHandler", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers("ReferenceHandler").OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool CanEmitXopResolverOptionGuard(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("Option:XopResolver", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers("XopResolver").OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool CanEmitXmlVersionOptionGuard(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("Option:XmlVersion", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers("XmlVersion").OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool HasFastCollectionProperty(IAssemblySymbol coreAssembly, IModuleSymbol module, IEnumerable<INamedTypeSymbol> models)
    {
        foreach (var model in models)
        {
            foreach (var p in Properties(model))
            {
                if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) continue;
                if (TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out _))
                    return true;
            }
        }
        return false;
    }

    private static bool HasFastXsiTypeSensitiveModel(IAssemblySymbol coreAssembly, IModuleSymbol module, IEnumerable<INamedTypeSymbol> models)
    {
        foreach (var model in models)
        {
            if (HasAttributeProperties(coreAssembly, model))
                return true;
            foreach (var p in Properties(model))
            {
                if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) continue;
                if (TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out _))
                    return true;
                var unwrapped = UnwrapNullable(coreAssembly, p.Type);
                if (unwrapped is INamedTypeSymbol named &&
                    named.TypeKind == TypeKind.Class && named.SpecialType != SpecialType.System_String && !IsScalar(coreAssembly, named))
                    return true;
            }
        }
        return false;
    }

    private static bool CanEmitCollectionItemMetadata(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitCollectionItemMetadata", static asm =>
        {
            var propInfo = CoreAssemblyCache.Get(asm).GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
            if (propInfo is not INamedTypeSymbol propInfoType) return false;
            return propInfoType.GetMembers("WithCollectionItem").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic &&
                m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 2 &&
                m.Parameters[0].Type.SpecialType == SpecialType.System_String &&
                m.Parameters[1].Type.SpecialType == SpecialType.System_String);
        });

    private static bool GetArrayItem(IAssemblySymbol coreAssembly, IPropertySymbol property, out string? elementName, out string? namespaceUri)
    {
        var pf = PropertyFactsCache.Get(property, coreAssembly);
        elementName = pf.ArrayItemElementName;
        namespaceUri = pf.ArrayItemNamespace;
        return pf.HasArrayItem;
    }

    private static string? GetArrayItemError(IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p, string kind)
    {
        if (!GetArrayItem(coreAssembly, p, out var itemName, out var itemNs))
            return null;
        if (!CanEmitCollectionItemMetadata(coreAssembly))
            return $"property '{p.Name}' has XmlArrayItem on a core assembly without WithCollectionItem";
        if (!string.Equals(kind, "Element", StringComparison.Ordinal))
            return $"property '{p.Name}' has XmlArrayItem on a non-element member";
        if (!TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out _))
            return $"property '{p.Name}' has XmlArrayItem on a non-collection property";
        if (itemName is not null && !XmlNameCharacters.IsNCName(itemName))
            return $"property '{p.Name}' has an invalid XmlArrayItem ElementName";
        if (itemNs is not null && IsUnsupportedFastNamespace(itemNs))
            return $"property '{p.Name}' has an unsupported XmlArrayItem Namespace";
        return null;
    }

    private static bool IsUnsupportedFastNamespace(string ns) =>
        ns.Length != 0 && (
            string.Equals(ns, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
            string.Equals(ns, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) ||
            ns.Any(c => c < 0x20 || char.IsSurrogate(c) || c is '\uFFFE' or '\uFFFF'));

    private static bool CanEmitUnwrappedCollectionMetadata(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitUnwrappedCollectionMetadata", static asm =>
        {
            var propInfo = CoreAssemblyCache.Get(asm).GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
            if (propInfo is not INamedTypeSymbol propInfoType) return false;
            return propInfoType.GetMembers("WithUnwrappedCollection").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic &&
                m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 0);
        });

    private static bool IsUnwrappedElement(IAssemblySymbol coreAssembly, IPropertySymbol property) =>
        PropertyFactsCache.Get(property, coreAssembly).IsUnwrapped;

    private static string? GetUnwrappedCollectionError(IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p, string kind)
    {
        if (!IsUnwrappedElement(coreAssembly, p))
            return null;
        if (!CanEmitUnwrappedCollectionMetadata(coreAssembly))
            return $"property '{p.Name}' has IsUnwrapped on a core assembly without WithUnwrappedCollection";
        if (!string.Equals(kind, "Element", StringComparison.Ordinal))
            return $"property '{p.Name}' has IsUnwrapped on a non-element member";
        if (Find(coreAssembly, p, ArrayItem) is not null)
            return $"property '{p.Name}' cannot combine IsUnwrapped with XmlArrayItem";
        if (!TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out _))
            return $"property '{p.Name}' has IsUnwrapped on a non-collection property";
        return null;
    }

    private static bool CanEmitIndentation(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitIndentation", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            (string Name, SpecialType Type)[] shapes =
            [
                ("IndentCharacter", SpecialType.System_Char),
                ("IndentSize", SpecialType.System_Int32),
                ("NewLine", SpecialType.System_String),
            ];
            foreach (var (name, expected) in shapes)
            {
                var property = optionsType.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault();
                if (property is null || property.IsStatic || property.IsIndexer ||
                    property.Type.SpecialType != expected ||
                    property.DeclaredAccessibility != Accessibility.Public ||
                    property.GetMethod is null || property.GetMethod.IsStatic ||
                    property.GetMethod.DeclaredAccessibility != Accessibility.Public)
                    return false;
            }
            return true;
        });

    private static bool HasStringAttribute(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).HasStringAttribute;

    private static bool HasEscapedAttribute(IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        if (HasStringAttribute(coreAssembly, model))
            return true;
        var core = CoreAssemblyCache.Get(coreAssembly);
        foreach (var p in Properties(model))
        {
            if (string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal) &&
                UnwrapNullable(coreAssembly, p.Type) is INamedTypeSymbol named &&
                core.IsUriType(named))
            {
                return true;
            }
        }
        return false;
    }

    private static string? TryGetEmptyValueScalarCondition(IAssemblySymbol coreAssembly, ITypeSymbol unwrappedType, string valueExpr)
    {
        if (unwrappedType is not INamedTypeSymbol named) return null;
        var core = CoreAssemblyCache.Get(coreAssembly);
        if (core.IsXmlHexBinaryType(named)) return valueExpr + ".Bytes.IsEmpty";
        if (core.IsMemoryByteType(named) || core.IsReadOnlyMemoryByteType(named)) return valueExpr + ".IsEmpty";
        return null;
    }

    private static bool IsSelfClosingEmptyScalar(IAssemblySymbol coreAssembly, INamedTypeSymbol named) =>
        named.SpecialType == SpecialType.System_String ||
        CoreAssemblyCache.Get(coreAssembly).IsVariableLengthExtendedFastScalar(named) ||
        (named.TypeKind == TypeKind.Enum && TryAnalyzeFastEnum(coreAssembly, named, out var plan) && plan is not null && plan.CanFormatEmpty);

    private static void EmitWriteSelfClosingScalarBody(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol namedScalar,
        string valExpr,
        string xmlName,
        string teVar,
        bool supportsUtf8Literals,
        string indent)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        if (namedScalar.SpecialType == SpecialType.System_String)
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".Length > 0) { AppendEscaped(ref sb, ").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsUriType(namedScalar))
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".OriginalString.Length > 0) { AppendEscaped(ref sb, ").Append(valExpr).Append(".OriginalString); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsXmlHexBinaryType(namedScalar))
        {
            b.Append(indent).Append("if (!").Append(valExpr).Append(".Bytes.IsEmpty) { sb.WriteHex(").Append(valExpr).Append(".Bytes); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsMemoryByteType(namedScalar))
        {
            b.Append(indent).Append("if (!").Append(valExpr).Append(".IsEmpty) { sb.WriteBase64((global::System.ReadOnlyMemory<byte>)").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsReadOnlyMemoryByteType(namedScalar))
        {
            b.Append(indent).Append("if (!").Append(valExpr).Append(".IsEmpty) { sb.WriteBase64(").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (namedScalar.TypeKind == TypeKind.Enum)
        {
            b.Append(indent).Append("__WriteEnumUtf8_").Append(FastMethodName(namedScalar)).Append("(ref sb, ").Append(valExpr).Append(");");
            b.AppendLine();
            b.Append(indent).Append("if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else
        {
            throw new InvalidOperationException($"'{namedScalar.ToDisplayString()}' is not a self-closing empty scalar.");
        }
    }

    private static string NonDefaultCondition(string expr, INamedTypeSymbol named)
    {
        if (named.TypeKind == TypeKind.Enum)
            return expr + " != default(" + named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")";
        switch (named.SpecialType)
        {
            case SpecialType.System_Boolean:
                return expr;
            case SpecialType.System_Char:
                return expr + " != '\\0'";
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
                return expr + " != 0";
            case SpecialType.System_Single:
                return expr + " != 0f";
            case SpecialType.System_Double:
                return expr + " != 0d";
            case SpecialType.System_Decimal:
                return expr + " != 0m";
        }
        if (named.TypeArguments is [{ SpecialType: SpecialType.System_Byte }] &&
            named.OriginalDefinition.MetadataName is "Memory`1" or "ReadOnlyMemory`1" &&
            named.ContainingType is null &&
            named.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
        {
            return "!" + expr + ".Equals(default)";
        }
        string display = named.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
        return display switch
        {
            "System.DateTime" => expr + " != default(global::System.DateTime)",
            "System.DateTimeOffset" => expr + " != default(global::System.DateTimeOffset)",
            "System.TimeSpan" => expr + " != default(global::System.TimeSpan)",
            "System.Guid" => expr + " != default(global::System.Guid)",
            "System.Half" => expr + " != default(global::System.Half)",
            "System.Int128" => expr + " != default(global::System.Int128)",
            "System.UInt128" => expr + " != default(global::System.UInt128)",
            "System.DateOnly" => expr + " != default(global::System.DateOnly)",
            "System.TimeOnly" => expr + " != default(global::System.TimeOnly)",
            "CoreXml.XmlHexBinary" => "!" + expr + ".Bytes.IsEmpty",
            "System.Numerics.BFloat16" => expr + " != default(global::System.Numerics.BFloat16)",
            "System.Numerics.Decimal32" => expr + " != default(global::System.Numerics.Decimal32)",
            "System.Numerics.Decimal64" => expr + " != default(global::System.Numerics.Decimal64)",
            "System.Numerics.Decimal128" => expr + " != default(global::System.Numerics.Decimal128)",
            _ => throw new InvalidOperationException($"Unsupported default check for '{display}'.")
        };
    }

    private static void EmitWriteAttributes(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model, bool supportsUtf8Literals, bool contextPreserveInitOnly)
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var simple = FastMethodName(model);
        var attrs = Properties(model).Where(p => string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal))
            .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
            .ToArray();
        if (attrs.Length == 0) return;
        b.Append("private static void AppendAttributes").Append(simple).Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(full).Append(" o, bool ignoreDefault) {");
        b.AppendLine();
        for (int i = 0; i < attrs.Length; i++)
        {
            var p = attrs[i];
            var propAccess = FormatFastPropertyAccess(model, p, "o");
            var xmlName = FastAttributeName(coreAssembly, p);
            var t = UnwrapNullable(coreAssembly, p.Type);
            var isNullable = MemberNullable(p, p.Type, output: true, model) || t.IsReferenceType;
            var isRequired = IsEffectivelyRequired(coreAssembly, module, model, p, contextPreserveInitOnly);
            var neverIgnore = isRequired || GetIgnoreCondition(coreAssembly, p) == 0;
            var local = "__a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var body = new StringBuilder();
            body.Append("sb.Write(").Append(Utf8BytesExpr(" " + xmlName + "=\"", supportsUtf8Literals)).Append("); ");
            if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                body.Append("AppendEscapedAttr(ref sb, ").Append(local).Append(");");
            else if (t is INamedTypeSymbol uriScalar && CoreAssemblyCache.Get(coreAssembly).IsUriType(uriScalar))
                body.Append("AppendEscapedAttr(ref sb, ").Append(local).Append(".OriginalString);");
            else
                EmitWriteScalarValue(body, coreAssembly, p.Type, local, supportsUtf8Literals, isAttribute: true);
            body.Append(" sb.WriteByte((byte)'\"');");
            if (isNullable)
            {
                if (isRequired)
                    b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(local).Append(" is null) global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredAttributeNull(").Append(Literal(xmlName)).Append("); { ").Append(body).Append(" }");
                else
                    b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(local).Append(" is not null) { ").Append(body).Append(" }");
            }
            else if (neverIgnore)
            {
                b.Append("{ var ").Append(local).Append(" = ").Append(propAccess).Append("; ").Append(body).Append(" }");
            }
            else
            {
                b.Append("{ var ").Append(local).Append(" = ").Append(propAccess).Append("; if (!ignoreDefault || ").Append(NonDefaultCondition(local, (INamedTypeSymbol)t)).Append(") { ").Append(body).Append(" } }");
            }
            b.AppendLine();
        }
        b.Append('}');
        b.AppendLine();
    }

    private static void EmitNullElement(StringBuilder b, string xmlName, string? childNs, INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> nsModels, bool supportsUtf8Literals, bool supportIndentation, bool neverIgnore, bool omitNull)
    {
        if (omitNull) return;
        if (!neverIgnore)
        {
            b.Append("    if (!ignoreNull) {");
            b.AppendLine();
        }
        if (supportIndentation)
        {
            b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
            b.AppendLine();
        }
        EmitNilElement(b, xmlName, childNs, model, nsModels, supportsUtf8Literals);
        b.AppendLine();
        if (supportIndentation)
        {
            b.Append("    __wrote = true;");
            b.AppendLine();
        }
        if (!neverIgnore)
        {
            b.Append("    }");
            b.AppendLine();
        }
    }

    private static void EmitWriteProperty(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, int memberIndex, bool supportIndentation, bool supportsUtf8Literals, bool contextPreserveInitOnly)
    {
        var propAccess = FormatFastPropertyAccess(model, p, "o");
        var xmlName = GetMemberName(coreAssembly, p);
        var t = UnwrapNullable(coreAssembly, p.Type);
        var isNullable = MemberNullable(p, p.Type, output: true, model) || t.IsReferenceType;
        var condition = GetIgnoreCondition(coreAssembly, p);
        var isRequired = IsEffectivelyRequired(coreAssembly, module, model, p, contextPreserveInitOnly);
        var neverIgnore = isRequired || condition == 0;
        var omitNull = condition == 3 && !isRequired;
        var childNs = PropertyNamespace(coreAssembly, p);
        if (t is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true))
        {
            bool selfClosingEmpty = IsSelfClosingEmptyScalar(coreAssembly, namedScalar);
            var teVar = "__te" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (isNullable)
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(local).Append(" is null) {");
                b.AppendLine();
                EmitNullElement(b, xmlName, childNs, model, nsModels, supportsUtf8Literals, supportIndentation, neverIgnore, omitNull);
                b.Append("} else {");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                b.Append("    ");
                EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals, selfClosingEmpty ? teVar : null);
                if (selfClosingEmpty)
                {
                    string unwrappedLocal = IsNullableValueType(p.Type) ? local + ".Value" : local;
                    EmitWriteSelfClosingScalarBody(b, coreAssembly, namedScalar, unwrappedLocal, xmlName, teVar, supportsUtf8Literals, "    ");
                }
                else
                {
                    b.Append("    ");
                    EmitWriteScalarValue(b, coreAssembly, p.Type, local, supportsUtf8Literals);
                    b.AppendLine();
                    b.Append("    sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                }
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
            else if (neverIgnore)
            {
                if (supportIndentation)
                {
                    b.Append("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                if (selfClosingEmpty)
                {
                    var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append(';');
                    b.AppendLine();
                    EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals, teVar);
                    EmitWriteSelfClosingScalarBody(b, coreAssembly, namedScalar, local, xmlName, teVar, supportsUtf8Literals, "");
                    b.AppendLine();
                }
                else
                {
                    EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals);
                    EmitWriteScalarValue(b, coreAssembly, p.Type, propAccess, supportsUtf8Literals);
                    b.AppendLine();
                    b.Append("sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                }
                if (supportIndentation)
                {
                    b.Append("__wrote = true;");
                    b.AppendLine();
                }
            }
            else
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (!ignoreDefault || ").Append(NonDefaultCondition(local, namedScalar)).Append(") {");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals, selfClosingEmpty ? teVar : null);
                if (selfClosingEmpty)
                {
                    EmitWriteSelfClosingScalarBody(b, coreAssembly, namedScalar, local, xmlName, teVar, supportsUtf8Literals, "    ");
                    b.AppendLine();
                }
                else
                {
                    EmitWriteScalarValue(b, coreAssembly, p.Type, local, supportsUtf8Literals);
                    b.AppendLine();
                    b.Append("sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                }
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
        }
        else if (IsByteArray(t))
        {
            var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(local).Append(" is null) {");
            b.AppendLine();
            EmitNullElement(b, xmlName, childNs, model, nsModels, supportsUtf8Literals, supportIndentation, neverIgnore, omitNull);
            b.Append("} else {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                b.AppendLine();
            }
            b.Append("    ");
            var teVar = "__te" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals, teVar);
            b.Append("    if (").Append(local).Append(".Length > 0) { sb.WriteBase64((global::System.ReadOnlySpan<byte>)").Append(local).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append("    else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    __wrote = true;");
                b.AppendLine();
            }
            b.Append('}');
            b.AppendLine();
        }
        else if (t is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Class && writeModels.Contains(nested))
        {
            var childTextMember = GetTextMember(coreAssembly, nested);
            var childHasText = childTextMember is not null;
            if (childTextMember is not null && IsNullableValueType(childTextMember.Type) &&
                !IsEffectivelyRequired(coreAssembly, module, nested, childTextMember, contextPreserveInitOnly))
            {
                if (isNullable)
                {
                    var cnVar = "__cn" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    b.Append("var ").Append(cnVar).Append(" = ").Append(propAccess).Append("; if (").Append(cnVar).Append(" is null) {");
                    b.AppendLine();
                    EmitNullElement(b, xmlName, childNs, model, nsModels, supportsUtf8Literals, supportIndentation, neverIgnore, omitNull);
                    b.Append("} else {");
                    b.AppendLine();
                    EmitIdentityGuard(b, cnVar, nested, "__idT");
                    if (supportIndentation)
                    {
                        b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                        b.AppendLine();
                    }
                    b.Append("    if (").Append(FormatFastPropertyAccess(nested, childTextMember, cnVar)).Append(" is not null) {");
                    b.AppendLine();
                    EmitNestedElementOpen(b, xmlName, coreAssembly, nested, cnVar, nsModels, model, childNs, "    ", supportsUtf8Literals);
                    b.Append("    sb.WriteByte((byte)'>');");
                    b.AppendLine();
                    b.Append("    Serialize").Append(FastMethodName(nested)).Append("(ref sb, ").Append(cnVar).Append(supportIndentation ? ", depth + 1" : "").Append(nsModels.Contains(nested) ? ", " + NamespaceArgument(childNs) : "").Append(", ignoreNull, ignoreDefault);");
                    b.AppendLine();
                    b.Append("    sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                    b.Append("    } else {");
                    b.AppendLine();
                    EmitNestedElementOpen(b, xmlName, coreAssembly, nested, cnVar, nsModels, model, childNs, "    ", supportsUtf8Literals);
                    b.Append("    sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                    b.Append("    }");
                    b.AppendLine();
                    if (supportIndentation)
                    {
                        b.Append("    __wrote = true;");
                        b.AppendLine();
                    }
                    b.Append('}');
                    b.AppendLine();
                }
            }
            else if (isNullable)
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(local).Append(" is null) {");
                b.AppendLine();
                EmitNullElement(b, xmlName, childNs, model, nsModels, supportsUtf8Literals, supportIndentation, neverIgnore, omitNull);
                b.Append("} else {");
                b.AppendLine();
                EmitIdentityGuard(b, local, nested, "__idG");
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                b.Append("    sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append(");");
                b.AppendLine();
                if (HasAttributeProperties(coreAssembly, nested))
                {
                    b.Append("    AppendAttributes").Append(FastMethodName(nested)).Append("(ref sb, ").Append(local).Append(", ignoreDefault);");
                    b.AppendLine();
                }
                if (nsModels.Contains(model))
                {
                    b.Append("    if (").Append(NamespaceCondition(childNs)).Append(") sb.Write(").Append(Utf8BytesExpr(" xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                }
                if (!childHasText)
                {
                    b.Append("    int __te = sb.Length;");
                    b.AppendLine();
                }
                b.Append("    sb.WriteByte((byte)'>');");
                b.AppendLine();
                b.Append("    Serialize").Append(FastMethodName(nested)).Append("(ref sb, ").Append(local).Append(supportIndentation ? ", depth + 1" : "").Append(nsModels.Contains(nested) ? ", " + NamespaceArgument(childNs) : "").Append(", ignoreNull, ignoreDefault);");
                b.AppendLine();
                if (childHasText)
                    b.Append("    sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                else
                {
                    b.Append("    if (sb.Length > __te + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                    b.Append("    else { sb.Length = __te; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                }
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
        }
        else if (TryClassifyFastCollection(coreAssembly, module, p.Type, out var colKind, out _))
        {
            bool isImm = colKind == FastCollectionKind.ImmutableArray;
            bool isNullableImm = isImm && IsNullableValueType(p.Type);
            var cvVar = "__cv" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var immVar = "__imm" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (IsUnwrappedElement(coreAssembly, p))
            {
                if (isNullableImm)
                {
                    b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (").Append(cvVar).Append(".HasValue) {");
                    b.AppendLine();
                    b.Append("var ").Append(immVar).Append(" = ").Append(cvVar).Append(".Value; if (").Append(immVar).Append(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                    b.AppendLine();
                    EmitWriteUnwrappedCollection(b, coreAssembly, module, p, writeModels, nsModels, model, supportIndentation, immVar, supportsUtf8Literals);
                    b.Append('}');
                    if (isRequired)
                        b.Append(" else global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull(").Append(Literal(xmlName)).Append(");");
                    b.AppendLine();
                }
                else if (isImm)
                {
                    b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (").Append(cvVar).Append(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                    b.AppendLine();
                    EmitWriteUnwrappedCollection(b, coreAssembly, module, p, writeModels, nsModels, model, supportIndentation, cvVar, supportsUtf8Literals);
                }
                else
                {
                    b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (").Append(cvVar).Append(" is not null) {");
                    b.AppendLine();
                    EmitWriteUnwrappedCollection(b, coreAssembly, module, p, writeModels, nsModels, model, supportIndentation, cvVar, supportsUtf8Literals);
                    b.Append('}');
                    if (isRequired)
                        b.Append(" else global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull(").Append(Literal(xmlName)).Append(");");
                    b.AppendLine();
                }
                return;
            }
            var teVar = "__teC" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var itemWroteVar = "__itemWrote" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (isNullableImm)
            {
                b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (!").Append(cvVar).Append(".HasValue) {");
                b.AppendLine();
                EmitNullElement(b, xmlName, childNs, model, nsModels, supportsUtf8Literals, supportIndentation, neverIgnore, omitNull);
                b.Append("} else {");
                b.AppendLine();
                b.Append("    var ").Append(immVar).Append(" = ").Append(cvVar).Append(".Value; if (").Append(immVar).Append(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                b.Append("    ");
                EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(b, coreAssembly, module, p, writeModels, nsModels, model, supportIndentation, immVar, itemWroteVar, supportsUtf8Literals);
                b.Append("    if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("    else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
            else if (isImm)
            {
                b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (").Append(cvVar).Append(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(b, coreAssembly, module, p, writeModels, nsModels, model, supportIndentation, cvVar, itemWroteVar, supportsUtf8Literals);
                b.Append("if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("__wrote = true;");
                    b.AppendLine();
                }
            }
            else if (isNullable)
            {
                b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (").Append(cvVar).Append(" is null) {");
                b.AppendLine();
                EmitNullElement(b, xmlName, childNs, model, nsModels, supportsUtf8Literals, supportIndentation, neverIgnore, omitNull);
                b.Append("} else {");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                b.Append("    ");
                EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(b, coreAssembly, module, p, writeModels, nsModels, model, supportIndentation, cvVar, itemWroteVar, supportsUtf8Literals);
                b.Append("    if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("    else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
            else
            {
                if (supportIndentation)
                {
                    b.Append("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(b, coreAssembly, module, p, writeModels, nsModels, model, supportIndentation, propAccess, itemWroteVar, supportsUtf8Literals);
                b.Append("if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("__wrote = true;");
                    b.AppendLine();
                }
            }
        }
    }

    private static void EmitWriteCollection(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, bool supportIndentation, string sourceExpr, string itemWroteVar, bool supportsUtf8Literals)
    {
        TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out var itemType);
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var propNs = GetNamespace(coreAssembly, p);
        GetArrayItem(coreAssembly, p, out var rawItemName, out var rawItemNs);
        var itemName = rawItemName ?? "Item";
        var itemNsValue = rawItemNs ?? "";
        var itemNsOrNull = itemNsValue.Length == 0 ? null : itemNsValue;
        var emitItemNsAttr = !string.Equals(itemNsValue, propNs, StringComparison.Ordinal);
        var itemNsAttr = emitItemNsAttr ? " xmlns=\"" + EscapeXmlAttribute(itemNsValue) + "\"" : "";
        if (supportIndentation)
        {
            b.Append("bool ").Append(itemWroteVar).Append(" = false;");
            b.AppendLine();
        }
        if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true)))
        {
            b.Append("foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                b.AppendLine();
            }
            EmitWriteScalarCollectionItem(b, coreAssembly, itemType, itemNamed, itemName, itemNsAttr, itemNsOrNull: null, dynamicNs: false, supportsUtf8Literals, "    ");
            if (supportIndentation)
            {
                b.Append("    ").Append(itemWroteVar).Append(" = true;");
                b.AppendLine();
            }
            b.Append('}');
            b.AppendLine();
        }
        else if (itemNamed is INamedTypeSymbol nn && nn.TypeKind == TypeKind.Class && writeModels.Contains(nn))
        {
            var itemHasText = GetTextMember(coreAssembly, nn) is not null;
            b.Append("foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                b.AppendLine();
            }
            b.Append("    if (__it is null) {");
            b.AppendLine();
            b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />", supportsUtf8Literals)).Append(");");
            b.AppendLine();
            b.Append("    } else {");
            b.AppendLine();
            EmitIdentityGuard(b, "__it", nn, "__idI");
            b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append(");");
            b.AppendLine();
            if (HasAttributeProperties(coreAssembly, nn))
            {
                b.Append("        AppendAttributes").Append(FastMethodName(nn)).Append("(ref sb, __it, ignoreDefault);");
                b.AppendLine();
            }
            if (emitItemNsAttr)
            {
                b.Append("        sb.Write(").Append(Utf8BytesExpr(itemNsAttr, supportsUtf8Literals)).Append(");");
                b.AppendLine();
            }
            if (!itemHasText)
            {
                b.Append("        int __tei = sb.Length;");
                b.AppendLine();
            }
            b.Append("        sb.WriteByte((byte)'>');");
            b.AppendLine();
            b.Append("        Serialize").Append(FastMethodName(nn)).Append("(ref sb, __it").Append(supportIndentation ? ", depth + 2" : "").Append(nsModels.Contains(nn) ? ", " + NamespaceArgument(itemNsOrNull) : "").Append(", ignoreNull, ignoreDefault);");
            b.AppendLine();
            if (itemHasText)
                b.Append("        sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
            else
            {
                b.Append("        if (sb.Length > __tei + 1) sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("        else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
            }
            b.AppendLine();
            b.Append("    }");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    ").Append(itemWroteVar).Append(" = true;");
                b.AppendLine();
            }
            b.Append('}');
            b.AppendLine();
        }
        if (supportIndentation)
        {
            b.Append("if (Options.WriteIndented && ").Append(itemWroteVar).Append(") AppendLayout(ref sb, depth + 1);");
            b.AppendLine();
        }
    }

    private static void EmitWriteUnwrappedCollection(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, bool supportIndentation, string sourceExpr, bool supportsUtf8Literals)
    {
        TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out var itemType);
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var itemName = GetMemberName(coreAssembly, p);
        var itemNsOrNull = PropertyNamespace(coreAssembly, p);
        bool modelHasNs = nsModels.Contains(model);
        var nsAttrLiteral = " xmlns=\"" + (itemNsOrNull is null ? "" : EscapeXmlAttribute(itemNsOrNull)) + "\"";

        if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true)))
        {
            b.Append("    foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("        if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                b.AppendLine();
            }
            EmitWriteScalarCollectionItem(b, coreAssembly, itemType, itemNamed, itemName, modelHasNs ? nsAttrLiteral : "", itemNsOrNull, dynamicNs: modelHasNs, supportsUtf8Literals, "        ");
            if (supportIndentation)
            {
                b.Append("        __wrote = true;");
                b.AppendLine();
            }
            b.Append("    }");
            b.AppendLine();
        }
        else if (itemNamed is INamedTypeSymbol nn && nn.TypeKind == TypeKind.Class && writeModels.Contains(nn))
        {
            var itemHasText = GetTextMember(coreAssembly, nn) is not null;
            b.Append("    foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("        if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                b.AppendLine();
            }
            b.Append("        if (__it is null) {");
            b.AppendLine();
            if (modelHasNs)
                b.Append("            sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)).Append("); if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append(");");
            else
                b.Append("            sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).Append(");");
            b.AppendLine();
            b.Append("        } else {");
            b.AppendLine();
            EmitIdentityGuard(b, "__it", nn, "__idI");
            b.Append("            sb.Write(").Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append(");");
            b.AppendLine();
            if (HasAttributeProperties(coreAssembly, nn))
            {
                b.Append("            AppendAttributes").Append(FastMethodName(nn)).Append("(ref sb, __it, ignoreDefault);");
                b.AppendLine();
            }
            if (modelHasNs)
            {
                b.Append("            if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append(");");
                b.AppendLine();
            }
            if (!itemHasText)
            {
                b.Append("            int __tei = sb.Length;");
                b.AppendLine();
            }
            b.Append("            sb.WriteByte((byte)'>');");
            b.AppendLine();
            b.Append("            Serialize").Append(FastMethodName(nn)).Append("(ref sb, __it").Append(supportIndentation ? ", depth + 1" : "").Append(nsModels.Contains(nn) ? ", " + NamespaceArgument(itemNsOrNull) : "").Append(", ignoreNull, ignoreDefault);");
            b.AppendLine();
            if (itemHasText)
                b.Append("            sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
            else
            {
                b.Append("            if (sb.Length > __tei + 1) sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("            else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
            }
            b.AppendLine();
            b.Append("        }");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("        __wrote = true;");
                b.AppendLine();
            }
            b.Append("    }");
            b.AppendLine();
        }
    }

    private static void EmitWriteScalarCollectionItem(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        ITypeSymbol itemType,
        ITypeSymbol itemNamed,
        string itemName,
        string nsAttrLiteral,
        string? itemNsOrNull,
        bool dynamicNs,
        bool supportsUtf8Literals,
        string indent)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        void AppendOpenTag()
        {
            if (dynamicNs)
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append("); if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); sb.WriteByte((byte)'>'); ");
            else
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName + nsAttrLiteral + ">", supportsUtf8Literals)).Append("); ");
        }
        void AppendEmptyTag()
        {
            if (dynamicNs)
                b.Append("{ sb.Write(").Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append("); if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
            else
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName + nsAttrLiteral + " />", supportsUtf8Literals)).Append(");");
        }
        void AppendNilTag()
        {
            if (dynamicNs)
                b.Append("{ sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)).Append("); if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
            else
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttrLiteral + " />", supportsUtf8Literals)).Append(");");
        }

        if (IsByteArray(itemNamed))
        {
            b.Append(indent).Append("if (__it is { Length: > 0 }) { ");
            AppendOpenTag();
            b.Append("sb.WriteBase64((global::System.ReadOnlySpan<byte>)__it); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else if (__it is not null) ");
            AppendEmptyTag();
            b.AppendLine();
            b.Append(indent).Append("else ");
            AppendNilTag();
            b.AppendLine();
            return;
        }

        var named = (INamedTypeSymbol)itemNamed;
        if (named.SpecialType == SpecialType.System_String)
        {
            b.Append(indent).Append("if (__it is { Length: > 0 }) { ");
            AppendOpenTag();
            b.Append("AppendEscaped(ref sb, __it); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else if (__it is not null) ");
            AppendEmptyTag();
            b.AppendLine();
            b.Append(indent).Append("else ");
            AppendNilTag();
            b.AppendLine();
            return;
        }
        if (core.IsUriType(named))
        {
            b.Append(indent).Append("if (__it is not null && __it.OriginalString.Length > 0) { ");
            AppendOpenTag();
            b.Append("AppendEscaped(ref sb, __it.OriginalString); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else if (__it is not null) ");
            AppendEmptyTag();
            b.AppendLine();
            b.Append(indent).Append("else ");
            AppendNilTag();
            b.AppendLine();
            return;
        }
        if (core.IsVersionType(named))
        {
            b.Append(indent).Append("if (__it is not null) { ");
            AppendOpenTag();
            b.Append("sb.WriteFormat(__it); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else ");
            AppendNilTag();
            b.AppendLine();
            return;
        }

        bool isNullableVal = IsNullableValueType(itemType);
        string valExpr = isNullableVal ? "__itv" : "__it";
        string bodyIndent = isNullableVal ? indent + "    " : indent;
        if (isNullableVal)
        {
            b.Append(indent).Append("if (!__it.HasValue) ");
            AppendNilTag();
            b.AppendLine();
            b.Append(indent).Append("else { var __itv = __it.Value;");
            b.AppendLine();
        }

        if (core.IsXmlHexBinaryType(named))
        {
            b.Append(bodyIndent).Append("if (!").Append(valExpr).Append(".Bytes.IsEmpty) { ");
            AppendOpenTag();
            b.Append("sb.WriteHex(").Append(valExpr).Append(".Bytes); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(bodyIndent).Append("else ");
            AppendEmptyTag();
            b.AppendLine();
        }
        else if (core.IsMemoryByteType(named))
        {
            b.Append(bodyIndent).Append("if (!").Append(valExpr).Append(".IsEmpty) { ");
            AppendOpenTag();
            b.Append("sb.WriteBase64((global::System.ReadOnlyMemory<byte>)").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(bodyIndent).Append("else ");
            AppendEmptyTag();
            b.AppendLine();
        }
        else if (core.IsReadOnlyMemoryByteType(named))
        {
            b.Append(bodyIndent).Append("if (!").Append(valExpr).Append(".IsEmpty) { ");
            AppendOpenTag();
            b.Append("sb.WriteBase64(").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(bodyIndent).Append("else ");
            AppendEmptyTag();
            b.AppendLine();
        }
        else if (named.TypeKind == TypeKind.Enum &&
                 TryAnalyzeFastEnum(coreAssembly, named, out var itemEnumPlan) &&
                 itemEnumPlan is not null &&
                 itemEnumPlan.CanFormatEmpty)
        {
            b.Append(bodyIndent).Append("{ ");
            if (dynamicNs)
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append("); if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); ");
            else
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName + nsAttrLiteral, supportsUtf8Literals)).Append("); ");
            b.Append("int __teItem = sb.Length; sb.WriteByte((byte)'>'); __WriteEnumUtf8_").Append(FastMethodName(named)).Append("(ref sb, ").Append(valExpr).Append("); ");
            b.Append("if (sb.Length > __teItem + 1) sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); ");
            b.Append("else { sb.Length = __teItem; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); } }");
            b.AppendLine();
        }
        else
        {
            b.Append(bodyIndent);
            AppendOpenTag();
            EmitWriteScalarValue(b, coreAssembly, named, valExpr, supportsUtf8Literals);
            b.Append(" sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }

        if (isNullableVal)
        {
            b.Append(indent).Append('}');
            b.AppendLine();
        }
    }

    private static void EmitWriteScalarValue(StringBuilder b, IAssemblySymbol coreAssembly, ITypeSymbol type, string valueExpr, bool supportsUtf8Literals, bool isAttribute = false)
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (!(t is INamedTypeSymbol named)) throw new InvalidOperationException("Unsupported scalar type in fast serializer.");
        var expr = (!SymbolEqualityComparer.Default.Equals(t, type) && t.IsValueType) ? valueExpr + ".Value" : valueExpr;
        if (named.TypeKind == TypeKind.Enum)
        {
            bool useAttrHelper = isAttribute &&
                TryAnalyzeFastEnum(coreAssembly, named, out var attrPlan) &&
                attrPlan is not null &&
                attrPlan.HasAttrSpecificEscapes;
            b.Append(useAttrHelper ? "__WriteEnumAttrUtf8_" : "__WriteEnumUtf8_")
                .Append(FastMethodName(named)).Append("(ref sb, ").Append(expr).Append(");");
            return;
        }
        switch (named.SpecialType)
        {
            case SpecialType.System_Boolean:
                b.Append("sb.Write(").Append(expr).Append(" ? ").Append(Utf8BytesExpr("true", supportsUtf8Literals)).Append(" : ").Append(Utf8BytesExpr("false", supportsUtf8Literals)).Append(");");
                return;
            case SpecialType.System_Char:
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
                b.Append("sb.WriteFormat(").Append(expr).Append(");");
                return;
            default:
            {
                var core = CoreAssemblyCache.Get(coreAssembly);
                if (core.IsUriType(named))
                {
                    b.Append("AppendEscaped(ref sb, ").Append(expr).Append(".OriginalString);");
                    return;
                }
                if (core.IsXmlHexBinaryType(named))
                {
                    b.Append("sb.WriteHex(").Append(expr).Append(".Bytes);");
                    return;
                }
                if (core.IsMemoryByteType(named))
                {
                    b.Append("sb.WriteBase64((global::System.ReadOnlyMemory<byte>)").Append(expr).Append(");");
                    return;
                }
                if (core.IsReadOnlyMemoryByteType(named))
                {
                    b.Append("sb.WriteBase64(").Append(expr).Append(");");
                    return;
                }
                if (core.IsNet11ExtendedNumeric(named))
                {
                    b.Append("sb.WriteExtendedNumeric(").Append(expr).Append(");");
                    return;
                }
                if (core.IsVersionType(named))
                {
                    b.Append("sb.WriteFormat(").Append(expr).Append(");");
                    return;
                }
                if (named.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString() is "System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan" or "System.Guid"
                    or "System.Half" or "System.Int128" or "System.UInt128" or "System.DateOnly" or "System.TimeOnly")
                {
                    b.Append("sb.WriteFormat(").Append(expr).Append(");");
                    return;
                }
                throw new InvalidOperationException($"'{named.ToDisplayString()}' is not a fast-write scalar; it falls back to the reflection writer.");
            }
        }
    }

    private static string EmitScalarParse(IAssemblySymbol coreAssembly, ITypeSymbol type, string textExpr = "r.ReadText()")
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (!(t is INamedTypeSymbol named)) throw new InvalidOperationException("Unsupported scalar type in fast deserializer.");
        var text = textExpr;
        switch (named.SpecialType)
        {
            case SpecialType.System_String: return text;
            case SpecialType.System_Boolean: return "global::CoreXml.Internal.FastScalar.ParseBoolean(" + text + ")";
            case SpecialType.System_Char: return "global::CoreXml.Internal.FastScalar.ParseChar(" + text + ")";
            case SpecialType.System_Byte: return "global::CoreXml.Internal.FastScalar.ParseByte(" + text + ")";
            case SpecialType.System_SByte: return "global::CoreXml.Internal.FastScalar.ParseSByte(" + text + ")";
            case SpecialType.System_Int16: return "global::CoreXml.Internal.FastScalar.ParseInt16(" + text + ")";
            case SpecialType.System_UInt16: return "global::CoreXml.Internal.FastScalar.ParseUInt16(" + text + ")";
            case SpecialType.System_Int32: return "global::CoreXml.Internal.FastScalar.ParseInt32(" + text + ")";
            case SpecialType.System_UInt32: return "global::CoreXml.Internal.FastScalar.ParseUInt32(" + text + ")";
            case SpecialType.System_Int64: return "global::CoreXml.Internal.FastScalar.ParseInt64(" + text + ")";
            case SpecialType.System_UInt64: return "global::CoreXml.Internal.FastScalar.ParseUInt64(" + text + ")";
            case SpecialType.System_Single: return "global::CoreXml.Internal.FastScalar.ParseSingle(" + text + ")";
            case SpecialType.System_Double: return "global::CoreXml.Internal.FastScalar.ParseDouble(" + text + ")";
            case SpecialType.System_Decimal: return "global::CoreXml.Internal.FastScalar.ParseDecimal(" + text + ")";
            default: break;
        }
        var core = CoreAssemblyCache.Get(coreAssembly);
        if (core.IsXmlHexBinaryType(named))
            return "global::CoreXml.Internal.FastScalar.ParseHexBinary(" + text + ")";
        if (core.IsMemoryByteType(named))
            return "global::CoreXml.Internal.FastScalar.ParseMemoryByte(" + text + ")";
        if (core.IsReadOnlyMemoryByteType(named))
            return "global::CoreXml.Internal.FastScalar.ParseReadOnlyMemoryByte(" + text + ")";
        if (core.IsNet11ExtendedNumeric(named))
            return "global::CoreXml.Internal.FastScalar.ParseExtendedNumeric<" + named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">(" + text + ")";
        if (core.IsUriType(named))
            return "global::CoreXml.Internal.FastScalar.ParseUri(" + text + ")";
        if (core.IsVersionType(named))
            return "global::CoreXml.Internal.FastScalar.ParseVersion(" + text + ")";
        var name = named.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
        return name switch
        {
            "System.DateTime" => "global::CoreXml.Internal.FastScalar.ParseDateTime(" + text + ")",
            "System.DateTimeOffset" => "global::CoreXml.Internal.FastScalar.ParseDateTimeOffset(" + text + ")",
            "System.TimeSpan" => "global::CoreXml.Internal.FastScalar.ParseTimeSpan(" + text + ")",
            "System.Guid" => "global::CoreXml.Internal.FastScalar.ParseGuid(" + text + ")",
            "System.Half" => "global::CoreXml.Internal.FastScalar.ParseHalf(" + text + ")",
            "System.Int128" => "global::CoreXml.Internal.FastScalar.ParseInt128(" + text + ")",
            "System.UInt128" => "global::CoreXml.Internal.FastScalar.ParseUInt128(" + text + ")",
            "System.DateOnly" => "global::CoreXml.Internal.FastScalar.ParseDateOnly(" + text + ")",
            "System.TimeOnly" => "global::CoreXml.Internal.FastScalar.ParseTimeOnly(" + text + ")",
            _ => throw new InvalidOperationException("Unsupported scalar type in fast deserializer."),
        };
    }
}
