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
        string editionCheck,
        string writeInteropCheck,
        bool contextPreserveInitOnly)
    {
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var coreWriteEnums = CollectFastEnums(coreAssembly, module, writeModels);
        EmitCoreWriteEnumHelpers(b, coreWriteEnums);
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
                .AppendLine("Options.WriteIndented || Options.Converters.Count != 0 || (Options.DefaultIgnoreCondition != global::CoreXml.Serialization.XmlIgnoreCondition.Never && Options.DefaultIgnoreCondition != global::CoreXml.Serialization.XmlIgnoreCondition.WhenWritingNull && Options.DefaultIgnoreCondition != global::CoreXml.Serialization.XmlIgnoreCondition.WhenWritingDefault) || Options.PropertyNameCaseInsensitive || Options.RespectRequiredConstructorParameters || Options.RespectNullableAnnotations || Options.DictionaryKeyPolicy is not null || Options.MaxDepth != 64) return false;");
            w.WriteLine("bool __ignoreNull = Options.IgnoreNullValues || Options.DefaultIgnoreCondition != global::CoreXml.Serialization.XmlIgnoreCondition.Never;");
            w.WriteLine("bool __ignoreDefault = Options.DefaultIgnoreCondition == global::CoreXml.Serialization.XmlIgnoreCondition.WhenWritingDefault;");

            foreach (var m in writeModels)
            {
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var rootName = GetFastRoot(coreAssembly, m);
                var rootNs = GetRootNamespace(coreAssembly, m);
                using (w.If($"type == typeof({full})"))
                {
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
            else if (nullableVal || !t.IsValueType)
            {
                b.Append("if (").Append(propExpr).Append(" is { } __a_").Append(p.Name).Append(") ");
                EmitCoreWriteFormattedAttribute(b, t, attrName, "__a_" + p.Name);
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
                    EmitCoreWriteFormattedAttribute(b, t, attrName, propExpr);
                    b.AppendLine();
                }
                else
                {
                    var actualFull = t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    b.Append("if (!ignoreDefault || !global::System.Collections.Generic.EqualityComparer<").Append(actualFull).Append(">.Default.Equals(").Append(propExpr).Append(", default)) ");
                    EmitCoreWriteFormattedAttribute(b, t, attrName, propExpr);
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
            if (tt.SpecialType == SpecialType.System_String)
            {
                b.Append("if (").Append(propExpr).AppendLine(" is { } __tx) global::CoreXml.Internal.CoreXmlFastHelper.WriteTextString(w, __tx);");
                b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(GetMemberName(coreAssembly, textMember))).AppendLine(");");
            }
            else if (tt is IArrayTypeSymbol textArr && IsByteArray(textArr))
            {
                b.Append("if (").Append(propExpr).AppendLine(" is { } __tx) global::CoreXml.Internal.CoreXmlFastHelper.WriteTextBase64(w, __tx);");
                b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(GetMemberName(coreAssembly, textMember))).AppendLine(");");
            }
            else if (nullableVal)
            {
                b.Append("if (").Append(propExpr).Append(" is { } __tx) ");
                EmitCoreWriteTextFormatted(b, tt, "__tx");
                b.AppendLine();
                if (IsEffectivelyRequired(coreAssembly, module, m, textMember, contextPreserveInitOnly))
                    b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(GetMemberName(coreAssembly, textMember))).AppendLine(");");
            }
            else if (!tt.IsValueType)
            {
                b.Append("if (").Append(propExpr).Append(" is { } __tx) ");
                EmitCoreWriteTextFormatted(b, tt, "__tx");
                b.AppendLine();
                b.Append("else global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(GetMemberName(coreAssembly, textMember))).AppendLine(");");
            }
            else
            {
                EmitCoreWriteTextFormatted(b, tt, propExpr);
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
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(propExpr).Append(", ").Append(ignoreNullArg).AppendLine(");");
            return;
        }
        if (unwrapped is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true))
        {
            EmitCoreWriteScalarValue(b, namedScalar, nullableVal, propExpr, elemName, elemNs, suffix, emitNilWhenNull: true, checkIgnoreDefault: !neverIgnore && !nullableVal && namedScalar.IsValueType, alwaysEmitNil: neverIgnore);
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

        // Collection (SZArray or List<T> / IList<T> / ICollection<T> / IEnumerable<T>)
        ITypeSymbol? itemType = null;
        bool isArray = false;
        bool isList = false;
        if (unwrapped is IArrayTypeSymbol colArr)
        {
            itemType = colArr.ElementType;
            isArray = true;
        }
        else if (unwrapped is INamedTypeSymbol colNamed && IsSupportedCollectionType(module, colNamed))
        {
            itemType = colNamed.TypeArguments[0];
            isList = string.Equals(colNamed.OriginalDefinition.ToDisplayString(), "System.Collections.Generic.List<T>", StringComparison.Ordinal);
        }

        if (itemType is null) return;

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

        b.Append("if (").Append(propExpr).Append(" is { } __c").Append(suffix).AppendLine(") {");
        if (!isUnwrapped)
        {
            b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
        }

        if (isArray)
        {
            b.Append("for (int __i").Append(suffix).Append(" = 0; __i").Append(suffix).Append(" < __c").Append(suffix).Append(".Length; __i").Append(suffix).AppendLine("++) {");
            b.Append("var __it").Append(suffix).Append(" = __c").Append(suffix).Append("[__i").Append(suffix).AppendLine("];");
        }
        else if (isList)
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
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element(w, ").Append(itemName).Append(", ").Append(itemNs).Append(", ").Append(itemExpr).AppendLine(", ignoreNull: false);");
            return;
        }
        if (unwrapped is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true))
        {
            EmitCoreWriteScalarValue(b, namedScalar, nullableVal, itemExpr, itemName, itemNs, suffix + "i", emitNilWhenNull: true, checkIgnoreDefault: false, alwaysEmitNil: true);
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
            EmitCoreWriteDirectScalar(b, namedScalar, "__s" + suffix, elemName, elemNs, full);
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
            b.Append("if (!ignoreDefault || !global::System.Collections.Generic.EqualityComparer<").Append(full).Append(">.Default.Equals(").Append(expr).AppendLine(", default)) {");
            EmitCoreWriteDirectScalar(b, namedScalar, expr, elemName, elemNs, full);
            b.AppendLine("}");
        }
        else
        {
            EmitCoreWriteDirectScalar(b, namedScalar, expr, elemName, elemNs, full);
        }
    }

    private static void EmitCoreWriteDirectScalar(StringBuilder b, INamedTypeSymbol namedScalar, string valExpr, string elemName, string elemNs, string full)
    {
        if (namedScalar.TypeKind == TypeKind.Enum)
        {
            b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).Append("); w.WriteString(__FormatEnum_")
                .Append(FastMethodName(namedScalar)).Append('(').Append(valExpr).AppendLine(")); w.WriteEndElement();");
            return;
        }
        switch (namedScalar.SpecialType)
        {
            case SpecialType.System_Int32:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteInt32Element(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                break;
            case SpecialType.System_Int64:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteInt64Element(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                break;
            case SpecialType.System_Boolean:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteBooleanElement(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                break;
            case SpecialType.System_Decimal:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteDecimalElement(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                break;
            default:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteFormattedElement(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).Append(", typeof(").Append(full).AppendLine("));");
                break;
        }
    }

    private static string? TryDirectFormattedExpr(ITypeSymbol scalarType, string valExpr)
    {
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
            case SpecialType.System_Decimal:
                return valExpr + ".ToString(global::System.Globalization.NumberFormatInfo.InvariantInfo)";
            default:
                if (scalarType is INamedTypeSymbol
                    {
                        Name: "Guid",
                        Arity: 0,
                        ContainingType: null,
                        ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
                    })
                {
                    return valExpr + ".ToString()";
                }
                return null;
        }
    }

    private static void EmitCoreWriteFormattedAttribute(StringBuilder b, ITypeSymbol scalarType, string attrName, string valExpr)
    {
        if (scalarType is INamedTypeSymbol enumAttr && enumAttr.TypeKind == TypeKind.Enum)
        {
            b.Append("w.WriteAttributeString(null, ").Append(attrName).Append(", string.Empty, __FormatEnum_")
                .Append(FastMethodName(enumAttr)).Append('(').Append(valExpr).Append("));");
        }
        else if (TryDirectFormattedExpr(scalarType, valExpr) is { } formattedExpr)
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

    private static void EmitCoreWriteTextFormatted(StringBuilder b, ITypeSymbol scalarType, string valExpr)
    {
        if (scalarType is INamedTypeSymbol enumText && enumText.TypeKind == TypeKind.Enum)
        {
            b.Append("w.WriteString(__FormatEnum_").Append(FastMethodName(enumText)).Append('(').Append(valExpr).Append("));");
        }
        else if (TryDirectFormattedExpr(scalarType, valExpr) is { } formattedExpr)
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
