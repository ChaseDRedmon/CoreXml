using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static bool CanEmitTrySerializeCoreWriter(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTrySerializeCoreWriter", static asm =>
        {
            var core = CoreAssemblyCache.Get(asm);
            if (core.GetType("CoreXml.Internal.CoreXmlFastHelper") is null)
                return false;
            var ctx = core.GetType("CoreXml.Serialization.XmlSerializerContext");
            var writer = core.GetType("CoreXml.CoreXmlWriter");
            if (ctx is not INamedTypeSymbol ctxType || writer is null) return false;
            return ctxType.GetMembers("TrySerialize").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.IsVirtual &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 3 &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[2].Type, writer));
        });

    private static void EmitCoreWriterSerializer(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> modelsWithNonNullableImmutableArray,
        string editionCheck,
        string writeInteropCheck,
        bool contextPreserveInitOnly)
    {
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var coreWriteEnums = CollectFastEnums(coreAssembly, module, writeModels);
        EmitCoreWriteEnumHelpers(b, coreWriteEnums);
        EmitCoreWriteScalarFormatHelpers(b, coreAssembly, module, writeModels);
        foreach (var m in writeModels)
        {
            EmitCoreWriteModelMethod(b, coreAssembly, module, m, writeSet, contextPreserveInitOnly);
        }

        var w = new SourceWriter(b);
        using (w.Method("public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::CoreXml.CoreXmlWriter writer)"))
        {
            w.WriteThrowIfNull("writer");
            w.WriteIndented("if (")
                .Append(editionCheck).Append(writeInteropCheck)
                .Append(CanEmitXopResolverOptionGuard(coreAssembly) ? "writer.XopResolver is not null || " : "")
                .AppendLine("Options.WriteIndented || Options.Converters.Count != 0 || ((int)Options.DefaultIgnoreCondition != 0 && (int)Options.DefaultIgnoreCondition != 2 && (int)Options.DefaultIgnoreCondition != 3) || Options.PropertyNameCaseInsensitive || Options.RespectRequiredConstructorParameters || Options.RespectNullableAnnotations || Options.DictionaryKeyPolicy is not null || Options.MaxDepth != 64) return false;");
            w.WriteLine("bool __ignoreNull = Options.IgnoreNullValues || (int)Options.DefaultIgnoreCondition != 0;");
            w.WriteLine("bool __ignoreDefault = (int)Options.DefaultIgnoreCondition == 2;");

            foreach (var m in writeModels)
            {
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var rootName = GetFastRoot(coreAssembly, m);
                var rootNs = GetRootNamespace(coreAssembly, m);
                using (w.If($"type == typeof({full})"))
                {
                    if (modelsWithNonNullableImmutableArray.Contains(m))
                        w.WriteLine("if (__ignoreDefault) return false;");
                    w.WriteLine($"var __v = value as {full};");
                    w.WriteLine($"if (__v is null || ((global::System.Object)__v).GetType() != typeof({full})) return false;");
                    w.WriteCall("writer.WriteStartElement", SourceWriter.Literal(rootName), SourceWriter.Literal(rootNs));
                    w.WriteCall($"__WriteCore_{FastMethodName(m)}", "writer", "__v", "__ignoreNull", "__ignoreDefault");
                    w.WriteCall("writer.WriteEndElement");
                    w.WriteReturn("true");
                }
            }

            w.WriteReturn("false");
        }
    }

    private static void EmitCoreWriteModelMethod(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        HashSet<INamedTypeSymbol> writeSet,
        bool contextPreserveInitOnly)
    {
        var full = ModelSymbolCache.Get(m).FullyQualifiedName;
        b.Append("private static void __WriteCore_").Append(FastMethodName(m))
            .Append("(global::CoreXml.CoreXmlWriter w, ").Append(full).AppendLine(" v, bool ignoreNull, bool ignoreDefault) {");

        // 1. Attributes first (ordered by [XmlPropertyOrder], preserving declaration order on ties)
        var attrProps = Properties(m)
            .Where(p => string.Equals(PropertyFactsCache.Get(p, coreAssembly).Kind, "Attribute", StringComparison.Ordinal))
            .OrderBy(p => PropertyFactsCache.Get(p, coreAssembly).Order);
        foreach (var p in attrProps)
        {
            var pf = PropertyFactsCache.Get(p, coreAssembly);
            var propExpr = FormatFastPropertyAccess(m, p, "v");
            var xmlName = pf.MemberName;
            var attrName = Literal(xmlName);
            var t = UnwrapNullable(coreAssembly, p.Type);
            bool nullableVal = IsNullableValueType(p.Type);
            bool isRequired = IsEffectivelyRequired(coreAssembly, module, m, p, contextPreserveInitOnly);
            bool neverIgnore = isRequired || pf.IgnoreCondition == 0;

            var coreCache = CoreAssemblyCache.Get(coreAssembly);
            if (t.SpecialType == SpecialType.System_String)
            {
                b.Append("if (").Append(propExpr).Append(" is { } __a_").Append(p.Name).Append(") ");
                if (IsXmlLanguage(coreAssembly, p))
                {
                    b.Append("{ global::CoreXml.Internal.FastWriteValidation.Validate(__a_").Append(p.Name).Append("); ");
                    b.Append("w.WriteAttributeString(\"xml\", \"lang\", ").Append(Literal(ReservedXmlNamespace))
                        .Append(", __a_").Append(p.Name).AppendLine("); }");
                }
                else
                {
                    b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringAttribute(w, ")
                        .Append(attrName).Append(", __a_").Append(p.Name).AppendLine(");");
                }
                if (isRequired)
                {
                    b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredAttributeNull(").Append(attrName).AppendLine(");");
                }
            }
            else if (t is INamedTypeSymbol uriAttr && coreCache.IsUriType(uriAttr))
            {
                b.Append("if (").Append(propExpr).Append(" is { } __a_").Append(p.Name)
                    .Append(") global::CoreXml.Internal.CoreXmlFastHelper.WriteStringAttribute(w, ")
                    .Append(attrName).Append(", __a_").Append(p.Name).AppendLine(".OriginalString);");
                if (isRequired)
                {
                    b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredAttributeNull(").Append(attrName).AppendLine(");");
                }
            }
            else if (nullableVal || !t.IsValueType)
            {
                b.Append("if (").Append(propExpr).Append(" is { } __a_").Append(p.Name).Append(") ");
                EmitCoreWriteFormattedAttribute(b, coreAssembly, t, attrName, "__a_" + p.Name);
                b.AppendLine();
                if (isRequired)
                {
                    b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredAttributeNull(").Append(attrName).AppendLine(");");
                }
            }
            else
            {
                if (neverIgnore)
                {
                    EmitCoreWriteFormattedAttribute(b, coreAssembly, t, attrName, propExpr);
                    b.AppendLine();
                }
                else
                {
                    string attrLocal = "__a_" + p.Name;
                    b.Append("var ").Append(attrLocal).Append(" = ").Append(propExpr).AppendLine(";");
                    b.Append("if (!ignoreDefault || ").Append(NonDefaultCondition(attrLocal, (INamedTypeSymbol)t)).Append(") ");
                    EmitCoreWriteFormattedAttribute(b, coreAssembly, t, attrName, attrLocal);
                    b.AppendLine();
                }
            }
        }

        // 2. [XmlText] member (mutually exclusive with elements)
        var textMember = GetTextMember(coreAssembly, m);
        if (textMember is not null)
        {
            var propExpr = FormatFastPropertyAccess(m, textMember, "v");
            var tt = UnwrapNullable(coreAssembly, textMember.Type);
            bool nullableVal = IsNullableValueType(textMember.Type);
            var textCache = CoreAssemblyCache.Get(coreAssembly);
            string textMemberName = GetMemberName(coreAssembly, textMember);
            if (tt.SpecialType == SpecialType.System_String)
            {
                b.Append("if (").Append(propExpr).AppendLine(" is { } __tx) global::CoreXml.Internal.CoreXmlFastHelper.WriteTextString(w, __tx);");
                b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(textMemberName)).AppendLine(");");
            }
            else if (tt is INamedTypeSymbol textUri && textCache.IsUriType(textUri))
            {
                b.Append("if (").Append(propExpr).AppendLine(" is { } __tx) global::CoreXml.Internal.CoreXmlFastHelper.WriteTextString(w, __tx.OriginalString);");
                b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(textMemberName)).AppendLine(");");
            }
            else if (tt is IArrayTypeSymbol textArr && IsByteArray(textArr))
            {
                b.Append("if (").Append(propExpr).AppendLine(" is { } __tx) global::CoreXml.Internal.CoreXmlFastHelper.WriteTextBase64(w, __tx);");
                b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(textMemberName)).AppendLine(");");
            }
            else if (nullableVal)
            {
                if (tt is INamedTypeSymbol nullableEnumText && nullableEnumText.TypeKind == TypeKind.Enum &&
                    TryAnalyzeFastEnum(coreAssembly, nullableEnumText, out var enumTextPlan) &&
                    enumTextPlan is not null && enumTextPlan.CanFormatEmpty)
                {
                    string emptyMsg = Literal($"Empty nullable text '{textMemberName}' would read as null; use an element member.");
                    b.Append("if (").Append(propExpr).Append(" is { } __tx) { string __txs = __FormatEnum_")
                        .Append(FastMethodName(nullableEnumText)).Append("(__tx); if (__txs.Length == 0) throw new global::CoreXml.XmlProcessingException(")
                        .Append(emptyMsg).AppendLine("); w.WriteString(__txs); }");
                }
                else
                {
                    string? emptyCond = TryGetEmptyValueScalarCondition(coreAssembly, tt, "__tx");
                    if (emptyCond is not null)
                    {
                        string emptyMsg = Literal($"Empty nullable text '{textMemberName}' would read as null; use an element member.");
                        b.Append("if (").Append(propExpr).Append(" is { } __tx) { if (").Append(emptyCond)
                            .Append(") throw new global::CoreXml.XmlProcessingException(").Append(emptyMsg).Append("); ");
                        EmitCoreWriteTextFormatted(b, coreAssembly, tt, "__tx");
                        b.AppendLine(" }");
                    }
                    else
                    {
                        b.Append("if (").Append(propExpr).Append(" is { } __tx) ");
                        EmitCoreWriteTextFormatted(b, coreAssembly, tt, "__tx");
                        b.AppendLine();
                    }
                }
                if (IsEffectivelyRequired(coreAssembly, module, m, textMember, contextPreserveInitOnly))
                    b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(textMemberName)).AppendLine(");");
            }
            else if (!tt.IsValueType)
            {
                b.Append("if (").Append(propExpr).Append(" is { } __tx) ");
                EmitCoreWriteTextFormatted(b, coreAssembly, tt, "__tx");
                b.AppendLine();
                b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(textMemberName)).AppendLine(");");
            }
            else if (tt is INamedTypeSymbol memText && (textCache.IsMemoryByteType(memText) || textCache.IsReadOnlyMemoryByteType(memText)))
            {
                b.Append("{ var __tx = ").Append(propExpr).AppendLine("; w.WriteString(__tx.IsEmpty ? string.Empty : __FormatCore_Base64Memory(__tx)); }");
            }
            else
            {
                EmitCoreWriteTextFormatted(b, coreAssembly, tt, propExpr);
                b.AppendLine();
            }
            b.AppendLine("}");
            return;
        }

        // 3. Elements (ordered by [XmlPropertyOrder], preserving declaration order on ties)
        int idx = 0;
        var elemProps = Properties(m)
            .Where(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
            .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0);
        foreach (var p in elemProps)
        {
            idx++;
            string propExpr = FormatFastPropertyAccess(m, p, "v");
            string xmlName = GetMemberName(coreAssembly, p);
            string elemName = Literal(xmlName);
            string elemNs = Literal(GetNamespace(coreAssembly, p));
            bool isUnwrapped = IsUnwrappedElement(coreAssembly, p);
            bool isRequired = IsEffectivelyRequired(coreAssembly, module, m, p, contextPreserveInitOnly);
            bool neverIgnore = isRequired || GetIgnoreCondition(coreAssembly, p) == 0;
            string suffix = idx.ToString(CultureInfo.InvariantCulture);

            EmitCoreWriteElementProperty(b, coreAssembly, module, p, propExpr, xmlName, elemName, elemNs, isUnwrapped, isRequired, neverIgnore, writeSet, suffix);
        }

        b.AppendLine("}");
    }

    private static void EmitCoreWriteElementProperty(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        IPropertySymbol p,
        string propExpr,
        string xmlName,
        string elemName,
        string elemNs,
        bool isUnwrapped,
        bool isRequired,
        bool neverIgnore,
        HashSet<INamedTypeSymbol> writeSet,
        string suffix)
    {
        var type = p.Type;
        var unwrapped = UnwrapNullable(coreAssembly, type);
        bool nullableVal = IsNullableValueType(type);
        bool omitNull = GetIgnoreCondition(coreAssembly, p) == 3 && !isRequired;
        string ignoreNullArg = neverIgnore ? "false" : omitNull ? "true" : "ignoreNull";

        // Scalar element
        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(propExpr).Append(", ").Append(ignoreNullArg).AppendLine(");");
            return;
        }
        if (unwrapped is INamedTypeSymbol uriElem && CoreAssemblyCache.Get(coreAssembly).IsUriType(uriElem))
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(propExpr).Append("?.OriginalString, ").Append(ignoreNullArg).AppendLine(");");
            return;
        }
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(propExpr).Append(", ").Append(ignoreNullArg).AppendLine(");");
            return;
        }
        if (unwrapped is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true))
        {
            EmitCoreWriteScalarValue(b, coreAssembly, namedScalar, nullableVal, propExpr, elemName, elemNs, suffix, emitNilWhenNull: !omitNull, checkIgnoreDefault: !neverIgnore && !nullableVal && namedScalar.IsValueType, alwaysEmitNil: neverIgnore);
            return;
        }

        // Nested registered model
        if (unwrapped is INamedTypeSymbol namedModel && writeSet.Contains(namedModel))
        {
            var full = namedModel.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("if (").Append(propExpr).Append(" is { } __m").Append(suffix).AppendLine(") {");
            b.Append("if (((global::System.Object)__m").Append(suffix).Append(").GetType() != typeof(").Append(full).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
            b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
            b.Append("__WriteCore_").Append(FastMethodName(namedModel)).Append("(w, __m").Append(suffix).AppendLine(", ignoreNull, ignoreDefault);");
            b.AppendLine("w.WriteEndElement();");
            if (omitNull)
            {
                b.AppendLine("}");
                return;
            }
            b.Append(neverIgnore ? "} else global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, " : "} else if (!ignoreNull) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, ")
                .Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
            return;
        }

        // Collection (SZArray, List<T>, interfaces, Collection<T>, HashSet/ISet/IReadOnlySet, ImmutableArray<T>/ImmutableArray<T>?)
        if (!TryClassifyFastCollection(coreAssembly, module, type, out var colKind, out var itemType)) return;

        string itemName;
        string itemNs;
        if (isUnwrapped)
        {
            itemName = elemName;
            itemNs = elemNs;
        }
        else
        {
            GetArrayItem(coreAssembly, p, out string? customItemName, out string? customItemNs);
            itemName = Literal(customItemName ?? "Item");
            itemNs = Literal(customItemNs ?? string.Empty);
        }

        if (colKind == FastCollectionKind.ImmutableArray && !nullableVal)
        {
            b.Append("{ var __c").Append(suffix).Append(" = ").Append(propExpr).AppendLine(";");
            b.Append("if (__c").Append(suffix).AppendLine(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
            if (!isUnwrapped)
                b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
            b.Append("for (int __i").Append(suffix).Append(" = 0; __i").Append(suffix).Append(" < __c").Append(suffix).Append(".Length; __i").Append(suffix).AppendLine("++) {");
            b.Append("var __it").Append(suffix).Append(" = __c").Append(suffix).Append("[__i").Append(suffix).AppendLine("];");
            EmitCoreWriteCollectionItem(b, coreAssembly, itemType, "__it" + suffix, itemName, itemNs, writeSet, suffix);
            b.AppendLine("}");
            if (!isUnwrapped)
                b.AppendLine("w.WriteEndElement();");
            b.AppendLine("}");
            return;
        }

        b.Append("if (").Append(propExpr).Append(" is { } __c").Append(suffix).AppendLine(") {");
        if (colKind == FastCollectionKind.ImmutableArray)
            b.Append("if (__c").Append(suffix).AppendLine(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
        if (!isUnwrapped)
        {
            b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
        }

        if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray)
        {
            b.Append("for (int __i").Append(suffix).Append(" = 0; __i").Append(suffix).Append(" < __c").Append(suffix).Append(".Length; __i").Append(suffix).AppendLine("++) {");
            b.Append("var __it").Append(suffix).Append(" = __c").Append(suffix).Append("[__i").Append(suffix).AppendLine("];");
        }
        else if (colKind == FastCollectionKind.ExactList)
        {
            b.Append("for (int __i").Append(suffix).Append(" = 0; __i").Append(suffix).Append(" < __c").Append(suffix).Append(".Count; __i").Append(suffix).AppendLine("++) {");
            b.Append("var __it").Append(suffix).Append(" = __c").Append(suffix).Append("[__i").Append(suffix).AppendLine("];");
        }
        else
        {
            b.Append("foreach (var __it").Append(suffix).Append(" in __c").Append(suffix).AppendLine(") {");
        }

        EmitCoreWriteCollectionItem(b, coreAssembly, itemType, "__it" + suffix, itemName, itemNs, writeSet, suffix);
        b.AppendLine("}");

        if (!isUnwrapped)
        {
            b.AppendLine("w.WriteEndElement();");
        }
        if (isUnwrapped)
        {
            if (isRequired)
            {
                b.Append("} else global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull(").Append(Literal(xmlName)).AppendLine(");");
            }
            else
            {
                b.AppendLine("}");
            }
        }
        else
        {
            if (omitNull)
            {
                b.AppendLine("}");
                return;
            }
            b.Append(neverIgnore ? "} else global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, " : "} else if (!ignoreNull) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, ")
                .Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
        }
    }

    private static void EmitCoreWriteCollectionItem(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        ITypeSymbol itemType,
        string itemExpr,
        string itemName,
        string itemNs,
        HashSet<INamedTypeSymbol> writeSet,
        string suffix)
    {
        var unwrapped = UnwrapNullable(coreAssembly, itemType);
        bool nullableVal = IsNullableValueType(itemType);

        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, ").Append(itemName).Append(", ").Append(itemNs).Append(", ").Append(itemExpr).AppendLine(", ignoreNull: false);");
            return;
        }
        if (unwrapped is INamedTypeSymbol uriItem && CoreAssemblyCache.Get(coreAssembly).IsUriType(uriItem))
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, ").Append(itemName).Append(", ").Append(itemNs).Append(", ").Append(itemExpr).AppendLine("?.OriginalString, ignoreNull: false);");
            return;
        }
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element(w, ").Append(itemName).Append(", ").Append(itemNs).Append(", ").Append(itemExpr).AppendLine(", ignoreNull: false);");
            return;
        }
        if (unwrapped is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true))
        {
            EmitCoreWriteScalarValue(b, coreAssembly, namedScalar, nullableVal, itemExpr, itemName, itemNs, suffix + "i", emitNilWhenNull: true, checkIgnoreDefault: false, alwaysEmitNil: true);
            return;
        }
        if (unwrapped is INamedTypeSymbol namedModel && writeSet.Contains(namedModel))
        {
            var full = namedModel.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("if (").Append(itemExpr).Append(" is null) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, ").Append(itemName).Append(", ").Append(itemNs).AppendLine(");");
            b.AppendLine("else {");
            b.Append("if (((global::System.Object)").Append(itemExpr).Append(").GetType() != typeof(").Append(full).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
            b.Append("w.WriteStartElement(").Append(itemName).Append(", ").Append(itemNs).AppendLine(");");
            b.Append("__WriteCore_").Append(FastMethodName(namedModel)).Append("(w, ").Append(itemExpr).AppendLine(", ignoreNull, ignoreDefault);");
            b.AppendLine("w.WriteEndElement();");
            b.AppendLine("}");
        }
    }

    private static void EmitCoreWriteScalarValue(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol namedScalar,
        bool nullableVal,
        string expr,
        string elemName,
        string elemNs,
        string suffix,
        bool emitNilWhenNull,
        bool checkIgnoreDefault,
        bool alwaysEmitNil = false)
    {
        var full = namedScalar.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string nilGuard = alwaysEmitNil ? "else " : "else if (!ignoreNull) ";

        if (nullableVal || !namedScalar.IsValueType)
        {
            b.Append("if (").Append(expr).Append(" is { } __s").Append(suffix).AppendLine(") {");
            EmitCoreWriteDirectScalar(b, coreAssembly, namedScalar, "__s" + suffix, elemName, elemNs, full);
            if (emitNilWhenNull)
            {
                b.Append("} ").Append(nilGuard).Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, ").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
            }
            else
            {
                b.AppendLine("}");
            }
            return;
        }

        if (checkIgnoreDefault)
        {
            string local = "__s" + suffix;
            b.Append("var ").Append(local).Append(" = ").Append(expr).AppendLine(";");
            b.Append("if (!ignoreDefault || ").Append(NonDefaultCondition(local, namedScalar)).AppendLine(") {");
            EmitCoreWriteDirectScalar(b, coreAssembly, namedScalar, local, elemName, elemNs, full);
            b.AppendLine("}");
        }
        else
        {
            EmitCoreWriteDirectScalar(b, coreAssembly, namedScalar, expr, elemName, elemNs, full);
        }
    }

    private static void EmitCoreWriteScalarFormatHelpers(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels)
    {
        var cache = CoreAssemblyCache.Get(coreAssembly);
        bool needSingle = false, needDouble = false, needDateTime = false, needDateTimeOffset = false,
             needTimeSpan = false, needHalf = false, needHexBinary = false, needBase64Mem = false, needExtNumeric = false;

        void ScanType(ITypeSymbol raw)
        {
            var t = UnwrapNullable(coreAssembly, raw);
            if (TryClassifyFastCollection(coreAssembly, module, raw, out _, out var itemType))
                t = UnwrapNullable(coreAssembly, itemType);

            if (t.SpecialType == SpecialType.System_Single) { needSingle = true; return; }
            if (t.SpecialType == SpecialType.System_Double) { needDouble = true; return; }
            if (t is not INamedTypeSymbol named) return;
            if (cache.IsXmlHexBinaryType(named)) { needHexBinary = true; return; }
            if (cache.IsMemoryByteType(named) || cache.IsReadOnlyMemoryByteType(named)) { needBase64Mem = true; return; }
            if (cache.IsNet11ExtendedNumeric(named)) { needExtNumeric = true; return; }
            if (named.ContainingType is null &&
                named.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
            {
                switch (named.MetadataName)
                {
                    case "DateTime": needDateTime = true; break;
                    case "DateTimeOffset": needDateTimeOffset = true; break;
                    case "TimeSpan": needTimeSpan = true; break;
                    case "Half": needHalf = true; break;
                }
            }
        }

        foreach (var m in writeModels)
        {
            foreach (var p in Properties(m))
            {
                if (GetKind(coreAssembly, p) is not null)
                    ScanType(p.Type);
            }
        }

        static void EmitBufHelper(StringBuilder sb, string helperName, string paramType)
        {
            sb.Append("private static string ").Append(helperName).Append('(').Append(paramType).AppendLine(" v) {");
            sb.AppendLine("global::CoreXml.Internal.StackBuffer64<byte> __buf = default;");
            sb.AppendLine("var __sb = new global::CoreXml.Internal.FastUtf8Buffer(__buf.AsSpan());");
            sb.AppendLine("try { __sb.WriteFormat(v); return __sb.ToUtf16String(); } finally { __sb.Dispose(); }");
            sb.AppendLine("}");
        }

        bool canExtWrite = CanEmitExtendedWriteScalars(coreAssembly);
        bool canExtFastWrite = cache.CanEmitExtendedFastWriteScalars;
        if (needSingle && canExtWrite) EmitBufHelper(b, "__FormatCore_Single", "float");
        if (needDouble) EmitBufHelper(b, "__FormatCore_Double", "double");
        if (needDateTime && canExtWrite) EmitBufHelper(b, "__FormatCore_DateTime", "global::System.DateTime");
        if (needDateTimeOffset && canExtWrite) EmitBufHelper(b, "__FormatCore_DateTimeOffset", "global::System.DateTimeOffset");
        if (needTimeSpan && canExtWrite) EmitBufHelper(b, "__FormatCore_TimeSpan", "global::System.TimeSpan");
        if (needHalf && canExtFastWrite) EmitBufHelper(b, "__FormatCore_Half", "global::System.Half");
        if (needHexBinary)
        {
            b.AppendLine("private static string __FormatCore_HexBinary(global::CoreXml.XmlHexBinary v) {");
            b.AppendLine("string s = global::System.Convert.ToHexString(v.Bytes.Span);");
            b.AppendLine("if (global::System.Runtime.InteropServices.MemoryMarshal.TryGetMemoryManager<byte, global::System.Buffers.MemoryManager<byte>>(v.Bytes, out var __mgr)) global::System.GC.KeepAlive(__mgr);");
            b.AppendLine("return s;");
            b.AppendLine("}");
        }
        if (needBase64Mem)
        {
            b.AppendLine("private static string __FormatCore_Base64Memory(global::System.ReadOnlyMemory<byte> v) {");
            b.AppendLine("string s = global::System.Convert.ToBase64String(v.Span);");
            b.AppendLine("if (global::System.Runtime.InteropServices.MemoryMarshal.TryGetMemoryManager<byte, global::System.Buffers.MemoryManager<byte>>(v, out var __mgr)) global::System.GC.KeepAlive(__mgr);");
            b.AppendLine("return s;");
            b.AppendLine("}");
        }
        if (needExtNumeric && canExtFastWrite)
        {
            b.AppendLine("private static string __FormatCore_ExtendedNumeric<T>(T v) where T : struct {");
            b.AppendLine("global::CoreXml.Internal.StackBuffer64<byte> __buf = default;");
            b.AppendLine("var __sb = new global::CoreXml.Internal.FastUtf8Buffer(__buf.AsSpan());");
            b.AppendLine("try { __sb.WriteExtendedNumeric(v); return __sb.ToUtf16String(); } finally { __sb.Dispose(); }");
            b.AppendLine("}");
        }
    }

    private static void EmitCoreWriteDirectScalar(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol namedScalar, string valExpr, string elemName, string elemNs, string full)
    {
        if (namedScalar.TypeKind == TypeKind.Enum)
        {
            b.Append("{ string __es = __FormatEnum_").Append(FastMethodName(namedScalar)).Append('(').Append(valExpr)
                .Append("); w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs)
                .AppendLine("); if (__es.Length > 0) w.WriteString(__es); w.WriteEndElement(); }");
            return;
        }
        switch (namedScalar.SpecialType)
        {
            case SpecialType.System_Int32:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteInt32Element(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                return;
            case SpecialType.System_Int64:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteInt64Element(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                return;
            case SpecialType.System_Boolean:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteBooleanElement(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                return;
            case SpecialType.System_Decimal:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteDecimalElement(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                return;
        }
        var cache = CoreAssemblyCache.Get(coreAssembly);
        if (cache.IsXmlHexBinaryType(namedScalar))
        {
            b.Append("{ var __hx = ").Append(valExpr).Append("; w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs)
                .AppendLine("); if (!__hx.Bytes.IsEmpty) w.WriteString(__FormatCore_HexBinary(__hx)); w.WriteEndElement(); }");
            return;
        }
        if (cache.IsMemoryByteType(namedScalar) || cache.IsReadOnlyMemoryByteType(namedScalar))
        {
            b.Append("{ var __bm = ").Append(valExpr).Append("; w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs)
                .AppendLine("); if (!__bm.IsEmpty) w.WriteString(__FormatCore_Base64Memory(__bm)); w.WriteEndElement(); }");
            return;
        }
        if (TryDirectFormattedExpr(coreAssembly, namedScalar, valExpr) is { } directExpr)
        {
            b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs)
                .Append("); w.WriteString(").Append(directExpr).AppendLine("); w.WriteEndElement();");
            return;
        }
        b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteFormattedElement(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).Append(", typeof(").Append(full).AppendLine("));");
    }

    private static string? TryDirectFormattedExpr(IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string valExpr)
    {
        bool canExtWrite = CanEmitExtendedWriteScalars(coreAssembly);
        var cache = CoreAssemblyCache.Get(coreAssembly);
        bool canExtFastWrite = cache.CanEmitExtendedFastWriteScalars;
        switch (scalarType.SpecialType)
        {
            case SpecialType.System_Boolean:
                return valExpr + " ? \"true\" : \"false\"";
            case SpecialType.System_Char:
                return "((int)" + valExpr + ").ToString(global::System.Globalization.CultureInfo.InvariantCulture)";
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
                return valExpr + ".ToString(global::System.Globalization.CultureInfo.InvariantCulture)";
            case SpecialType.System_Single:
                return canExtWrite ? "__FormatCore_Single(" + valExpr + ")" : null;
            case SpecialType.System_Double:
                return "__FormatCore_Double(" + valExpr + ")";
            case SpecialType.System_Decimal:
                return valExpr + ".ToString(global::System.Globalization.NumberFormatInfo.InvariantInfo)";
        }
        if (scalarType is not INamedTypeSymbol named)
            return null;
        if (cache.IsXmlHexBinaryType(named))
            return "__FormatCore_HexBinary(" + valExpr + ")";
        if (cache.IsMemoryByteType(named) || cache.IsReadOnlyMemoryByteType(named))
            return "__FormatCore_Base64Memory(" + valExpr + ")";
        if (cache.IsNet11ExtendedNumeric(named))
            return canExtFastWrite ? "__FormatCore_ExtendedNumeric(" + valExpr + ")" : null;
        if (named.ContainingType is null &&
            named.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
        {
            return named.MetadataName switch
            {
                "Guid" => valExpr + ".ToString()",
                "DateTime" when canExtWrite => "__FormatCore_DateTime(" + valExpr + ")",
                "DateTimeOffset" when canExtWrite => "__FormatCore_DateTimeOffset(" + valExpr + ")",
                "TimeSpan" when canExtWrite => "__FormatCore_TimeSpan(" + valExpr + ")",
                "Half" when canExtFastWrite => "__FormatCore_Half(" + valExpr + ")",
                "Int128" or "UInt128" => valExpr + ".ToString(global::System.Globalization.CultureInfo.InvariantCulture)",
                "DateOnly" => valExpr + ".ToString(\"yyyy-MM-dd\", global::System.Globalization.CultureInfo.InvariantCulture)",
                "TimeOnly" => valExpr + ".ToString(\"HH:mm:ss.fffffff\", global::System.Globalization.CultureInfo.InvariantCulture)",
                "Version" => valExpr + ".ToString()",
                _ => null,
            };
        }
        return null;
    }

    private static void EmitCoreWriteFormattedAttribute(StringBuilder b, IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string attrName, string valExpr)
    {
        if (scalarType is INamedTypeSymbol enumAttr && enumAttr.TypeKind == TypeKind.Enum)
        {
            b.Append("w.WriteAttributeString(null, ").Append(attrName).Append(", string.Empty, __FormatEnum_")
                .Append(FastMethodName(enumAttr)).Append('(').Append(valExpr).Append("));");
        }
        else if (TryDirectFormattedExpr(coreAssembly, scalarType, valExpr) is { } formattedExpr)
        {
            b.Append("w.WriteAttributeString(null, ").Append(attrName).Append(", string.Empty, ").Append(formattedExpr).Append(");");
        }
        else
        {
            var actualFull = scalarType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteFormattedAttribute(w, ")
                .Append(attrName).Append(", ").Append(valExpr).Append(", typeof(").Append(actualFull).Append("));");
        }
    }

    private static void EmitCoreWriteTextFormatted(StringBuilder b, IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string valExpr)
    {
        if (scalarType is INamedTypeSymbol enumText && enumText.TypeKind == TypeKind.Enum)
        {
            b.Append("w.WriteString(__FormatEnum_").Append(FastMethodName(enumText)).Append('(').Append(valExpr).Append("));");
        }
        else if (TryDirectFormattedExpr(coreAssembly, scalarType, valExpr) is { } formattedExpr)
        {
            b.Append("w.WriteString(").Append(formattedExpr).Append(");");
        }
        else
        {
            var actualFull = scalarType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteTextFormatted(w, ")
                .Append(valExpr).Append(", typeof(").Append(actualFull).Append("));");
        }
    }
}
