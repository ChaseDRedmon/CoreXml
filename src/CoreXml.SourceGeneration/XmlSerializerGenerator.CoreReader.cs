using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static readonly SymbolDisplayFormat s_fullyQualifiedNullableFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static bool CanEmitTryDeserializeCoreReader(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTryDeserializeCoreReader", static asm =>
        {
            var core = CoreAssemblyCache.Get(asm);
            if (core.GetType("CoreXml.Internal.CoreXmlFastHelper") is null)
                return false;
            var ctx = core.GetType("CoreXml.Serialization.XmlSerializerContext");
            var reader = core.GetType("CoreXml.CoreXmlReader");
            if (ctx is not INamedTypeSymbol ctxType || reader is null) return false;
            return ctxType.GetMembers("TryDeserialize").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.IsVirtual &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 3 &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[1].Type, reader));
        });

    private static bool CanEmitCoreReaderSkipBounded(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitCoreReaderSkipBounded", static asm =>
        {
            var helper = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.CoreXmlFastHelper");
            if (helper is not INamedTypeSymbol helperType) return false;
            return helperType.GetMembers("SkipBounded").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 3);
        });

    private static bool CanEmitCoreReaderBoundedText(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitCoreReaderBoundedText", static asm =>
        {
            var helper = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.CoreXmlFastHelper");
            if (helper is not INamedTypeSymbol helperType) return false;
            return helperType.GetMembers("ReadTextElementString").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 3) &&
                helperType.GetMembers("ReadTextElementBase64").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 3);
        });

    private static List<INamedTypeSymbol> ComputeCoreReaderEligibleModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        bool contextPreserveInitOnly)
    {
        var eligible = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in readModels)
        {
            var plan = AnalyzeFastReadConstruction(coreAssembly, module, m, contextPreserveInitOnly);
            if (plan.Kind is FastReadConstructionKind.DirectParameterless or FastReadConstructionKind.PreserveInitOnlyUnsafe)
                eligible.Add(m);
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in eligible.ToArray())
            {
                bool ok = true;
                foreach (var p in Properties(m))
                {
                    if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                        continue;
                    var unwrapped = UnwrapNullable(coreAssembly, p.Type);
                    ITypeSymbol? childType = null;
                    if (unwrapped is IArrayTypeSymbol arr && !IsByteArray(arr))
                        childType = UnwrapNullable(coreAssembly, arr.ElementType);
                    else if (unwrapped is INamedTypeSymbol col && IsSupportedCollectionType(module, col))
                        childType = UnwrapNullable(coreAssembly, col.TypeArguments[0]);
                    else if (unwrapped is INamedTypeSymbol nm && nm.TypeKind == TypeKind.Class && !IsReadSupportedScalarOrEnum(coreAssembly, nm))
                        childType = nm;

                    if (childType is INamedTypeSymbol childNamed && childNamed.TypeKind == TypeKind.Class &&
                        !IsReadSupportedScalarOrEnum(coreAssembly, childNamed) && !eligible.Contains(childNamed))
                    {
                        ok = false;
                        break;
                    }
                }
                if (!ok)
                {
                    eligible.Remove(m);
                    changed = true;
                }
            }
        }
        return readModels.Where(m => eligible.Contains(m)).ToList();
    }

    private static (string Prefix, string Suffix) FormatCoreAssignWrap(
        INamedTypeSymbol m,
        IPropertySymbol p,
        int modelIndex,
        FastReadConstructionPlan plan,
        IPropertySymbol[] metaProps)
    {
        if (plan.Kind == FastReadConstructionKind.PreserveInitOnlyUnsafe && p.SetMethod?.IsInitOnly == true)
        {
            int metaIdx = Array.FindIndex(metaProps, q => SymbolEqualityComparer.Default.Equals(q, p));
            return (FormatUnsafeAccessorCallTarget(modelIndex, "Set", metaIdx, p.ContainingType) + "(__res, ", ");");
        }
        return (FormatFastPropertyAccess(m, p, "__res") + " = ", ";");
    }

    private static void EmitCoreReaderDeserializer(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> allModels,
        List<INamedTypeSymbol> readModels,
        string editionCheck,
        string readInteropCheck,
        bool contextPreserveInitOnly)
    {
        var coreReadModels = ComputeCoreReaderEligibleModels(coreAssembly, module, readModels, contextPreserveInitOnly);
        if (coreReadModels.Count == 0)
            return;

        var modelIndexMap = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        for (int mi = 0; mi < allModels.Count; mi++)
            modelIndexMap[allModels[mi]] = mi;

        var readSet = new HashSet<INamedTypeSymbol>(coreReadModels, SymbolEqualityComparer.Default);
        var coreReadEnums = CollectFastEnums(coreAssembly, module, coreReadModels);
        EmitCoreReadEnumHelpers(b, coreReadEnums);
        foreach (var m in coreReadModels)
        {
            EmitCoreReadModelMethod(b, coreAssembly, module, m, modelIndexMap[m], readSet, contextPreserveInitOnly);
        }

        var w = new SourceWriter(b);
        bool hasXsiGuard = readInteropCheck.Contains("Options.UseXsiTypeDiscriminator", StringComparison.Ordinal);
        bool hasCustomDiscGuard = readInteropCheck.Contains("Options.TypeDiscriminatorAttribute", StringComparison.Ordinal);
        string coreReaderDiscriminatorGuard =
            (!hasXsiGuard && CanEmitXsiTypeDiscriminatorOptionGuard(coreAssembly) ? "Options.UseXsiTypeDiscriminator || " : "") +
            (!hasCustomDiscGuard && CanEmitTypeDiscriminatorAttributeOptionGuard(coreAssembly) ? "Options.TypeDiscriminatorAttribute is not null || " : "");
        using (w.Method("public override bool TryDeserialize(global::System.Type type, global::CoreXml.CoreXmlReader reader, out object? value)"))
        {
            w.WriteThrowIfNull("reader");
            w.WriteIndented("if (")
                .Append(editionCheck).Append(readInteropCheck).Append(coreReaderDiscriminatorGuard)
                .Append(CanEmitXopResolverOptionGuard(coreAssembly) ? "reader.XopResolver is not null || " : "")
                .AppendLine("Options.Converters.Count != 0 || Options.PropertyNameCaseInsensitive || Options.RespectRequiredConstructorParameters || Options.RespectNullableAnnotations || Options.UnmappedMemberHandling != default || Options.MaxDepth != 64 || reader.NodeType != global::CoreXml.CoreXmlNodeType.Element) { value = null; return false; }");

            foreach (var m in coreReadModels)
            {
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var rootName = GetFastRoot(coreAssembly, m);
                var rootNs = GetRootNamespace(coreAssembly, m);
                using (w.If($"type == typeof({full})"))
                {
                    w.WriteIndented("if (!string.Equals(reader.LocalName, ")
                        .AppendLiteral(rootName).Append(", global::System.StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, ")
                        .AppendLiteral(rootNs).AppendLine(", global::System.StringComparison.Ordinal)) { value = null; return false; }");
                    w.WriteLine("if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) { global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader); value = null; return true; }");
                    w.WriteLine($"value = __ReadCore_{FastMethodName(m)}(reader, 0);");
                    w.WriteReturn("true");
                }
            }

            w.WriteLine("value = null;");
            w.WriteReturn("false");
        }
    }

    private static void EmitCoreReadModelMethod(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        int modelIndex,
        HashSet<INamedTypeSymbol> readSet,
        bool contextPreserveInitOnly)
    {
        var full = ModelSymbolCache.Get(m).FullyQualifiedName;
        var plan = AnalyzeFastReadConstruction(coreAssembly, module, m, contextPreserveInitOnly);
        var metaProps = plan.Kind == FastReadConstructionKind.PreserveInitOnlyUnsafe
            ? ReadableProperties(coreAssembly, m).Where(p => GetKind(coreAssembly, p) is not null).ToArray()
            : [];
        b.Append("private static ").Append(full).Append(" __ReadCore_").Append(FastMethodName(m))
            .AppendLine("(global::CoreXml.CoreXmlReader r, int __depth) {");
        b.AppendLine("if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
        if (plan.UsesUnsafeConstructor)
            b.Append("var __res = ").Append(FormatUnsafeCtorCallName(modelIndex, m)).AppendLine("();");
        else
            b.Append("var __res = new ").Append(full).AppendLine("();");

        var attrProps = new List<IPropertySymbol>();
        var elemProps = new List<IPropertySymbol>();
        IPropertySymbol? textProp = null;

        foreach (var p in Properties(m))
        {
            var kind = GetKind(coreAssembly, p);
            if (string.Equals(kind, "Attribute", StringComparison.Ordinal)) attrProps.Add(p);
            else if (string.Equals(kind, "Element", StringComparison.Ordinal)) elemProps.Add(p);
            else if (string.Equals(kind, "Text", StringComparison.Ordinal)) textProp = p;
        }

        int totalTracked = attrProps.Count;
        for (int i = 0; i < elemProps.Count; i++)
        {
            if (!IsUnwrappedElement(coreAssembly, elemProps[i]) || IsEffectivelyRequired(coreAssembly, module, m, elemProps[i], contextPreserveInitOnly))
                totalTracked++;
        }
        int seenWords = (totalTracked + 63) / 64;
        for (int w = 0; w < seenWords; w++)
        {
            b.Append("ulong __seen").Append(w.ToString(CultureInfo.InvariantCulture)).AppendLine(" = 0;");
        }

        var requiredChecks = new List<(string WordVar, string BitLit, string XmlName)>();
        for (int i = 0; i < attrProps.Count; i++)
        {
            if (IsEffectivelyRequired(coreAssembly, module, m, attrProps[i], contextPreserveInitOnly))
            {
                string wordVar = "__seen" + (i / 64).ToString(CultureInfo.InvariantCulture);
                string bitLit = "(1UL << " + (i % 64).ToString(CultureInfo.InvariantCulture) + ")";
                requiredChecks.Add((wordVar, bitLit, GetMemberName(coreAssembly, attrProps[i])));
            }
        }
        var elemTrackIndex = new int[elemProps.Count];
        int nextTrack = attrProps.Count;
        for (int i = 0; i < elemProps.Count; i++)
        {
            bool isUnwrapped = IsUnwrappedElement(coreAssembly, elemProps[i]);
            bool isRequired = IsEffectivelyRequired(coreAssembly, module, m, elemProps[i], contextPreserveInitOnly);
            if (!isUnwrapped || isRequired)
            {
                int trackIdx = nextTrack++;
                elemTrackIndex[i] = trackIdx;
                if (isRequired)
                {
                    string wordVar = "__seen" + (trackIdx / 64).ToString(CultureInfo.InvariantCulture);
                    string bitLit = "(1UL << " + (trackIdx % 64).ToString(CultureInfo.InvariantCulture) + ")";
                    requiredChecks.Add((wordVar, bitLit, GetMemberName(coreAssembly, elemProps[i])));
                }
            }
            else
            {
                elemTrackIndex[i] = -1;
            }
        }

        // 1. Attributes
        if (attrProps.Count > 0)
        {
            b.AppendLine("if (r.HasAttributes && r.MoveToFirstAttribute()) {");
            b.AppendLine("do {");
            b.AppendLine("string __ans = r.NamespaceURI;");
            bool hasLanguage = attrProps.Exists(p => IsXmlLanguage(coreAssembly, p));
            if (!hasLanguage) b.AppendLine("if (__ans.Length == 0) {");
            b.AppendLine("switch (r.LocalName) {");
            for (int i = 0; i < attrProps.Count; i++)
            {
                var p = attrProps[i];
                string attrName = GetMemberName(coreAssembly, p);
                var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, p, modelIndex, plan, metaProps);
                int word = i / 64;
                int bit = i % 64;
                string wordVar = "__seen" + word.ToString(CultureInfo.InvariantCulture);
                string bitLit = "(1UL << " + bit.ToString(CultureInfo.InvariantCulture) + ")";

                b.Append("case ").Append(Literal(attrName));
                if (hasLanguage)
                {
                    // A model may contain both lang and xml:lang.
                    if (IsXmlLanguage(coreAssembly, p))
                        b.Append(" when string.Equals(__ans, ").Append(Literal(ReservedXmlNamespace)).Append(", global::System.StringComparison.Ordinal)");
                    else
                        b.Append(" when __ans.Length == 0");
                }
                b.AppendLine(":");
                b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).AppendLine(") != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                EmitCoreReadAttributeAssignment(b, coreAssembly, p, assignPrefix, assignSuffix);
                b.AppendLine("break;");
            }
            b.AppendLine("}");
            if (!hasLanguage) b.AppendLine("}");
            b.AppendLine("} while (r.MoveToNextAttribute());");
            b.AppendLine("r.MoveToElement();");
            b.AppendLine("}");
        }

        // 2. [XmlText]
        if (textProp is not null)
        {
            var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, textProp, modelIndex, plan, metaProps);
            var tt = UnwrapNullable(coreAssembly, textProp.Type);
            bool nullableVal = IsNullableValueType(textProp.Type);
            bool canBoundedText = CanEmitCoreReaderBoundedText(coreAssembly);
            string textArgs = canBoundedText ? "(r, __depth, 64)" : "(r)";

            var textCache = CoreAssemblyCache.Get(coreAssembly);
            if (tt is IArrayTypeSymbol textArr && IsByteArray(textArr))
            {
                b.Append(assignPrefix).Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementBase64").Append(textArgs).AppendLine(assignSuffix);
            }
            else if (!nullableVal && tt is INamedTypeSymbol memTextNamed && textCache.IsMemoryByteType(memTextNamed))
            {
                b.Append(assignPrefix).Append("new global::System.Memory<byte>(global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementBase64").Append(textArgs).Append(')').AppendLine(assignSuffix);
            }
            else if (!nullableVal && tt is INamedTypeSymbol romTextNamed && textCache.IsReadOnlyMemoryByteType(romTextNamed))
            {
                b.Append(assignPrefix).Append("new global::System.ReadOnlyMemory<byte>(global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementBase64").Append(textArgs).Append(')').AppendLine(assignSuffix);
            }
            else if (tt.SpecialType == SpecialType.System_String)
            {
                b.Append(assignPrefix).Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementString").Append(textArgs).AppendLine(assignSuffix);
            }
            else
            {
                if (nullableVal)
                {
                    b.Append("string __tx = global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementString").Append(textArgs).AppendLine(";");
                    b.Append("if (__tx.Length == 0) ").Append(assignPrefix).Append("null").AppendLine(assignSuffix);
                    b.Append("else ").Append(assignPrefix);
                    EmitCoreParseScalarExpr(b, coreAssembly, tt, "__tx");
                    b.AppendLine(assignSuffix);
                }
                else
                {
                    b.Append(assignPrefix);
                    EmitCoreParseScalarExpr(b, coreAssembly, tt, "global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementString" + textArgs);
                    b.AppendLine(assignSuffix);
                }
            }
            EmitCoreReadRequiredChecks(b, requiredChecks);
            b.AppendLine("return __res;");
            b.AppendLine("}");
            return;
        }

        // 3. Elements
        b.AppendLine("bool __empty = r.IsEmptyElement;");
        b.AppendLine("r.ReadStartElement();");
        if (requiredChecks.Count == 0)
        {
            b.AppendLine("if (__empty) return __res;");
        }
        else
        {
            b.AppendLine("if (__empty) {");
            EmitCoreReadRequiredChecks(b, requiredChecks);
            b.AppendLine("return __res;");
            b.AppendLine("}");
        }

        // Declare accumulators for unwrapped collections
        var unwrappedIndices = new List<(int ElemIndex, IPropertySymbol Prop, ITypeSymbol ItemType, bool IsArray)>();
        for (int i = 0; i < elemProps.Count; i++)
        {
            var p = elemProps[i];
            if (!IsUnwrappedElement(coreAssembly, p)) continue;
            ITypeSymbol? itemType = null;
            bool isArray = false;
            if (p.Type is IArrayTypeSymbol arr) { itemType = arr.ElementType; isArray = true; }
            else if (p.Type is INamedTypeSymbol colNamed && IsSupportedCollectionType(module, colNamed)) itemType = colNamed.TypeArguments[0];
            if (itemType is null) continue;
            unwrappedIndices.Add((i, p, itemType, isArray));
            var itemFull = itemType.ToDisplayString(s_fullyQualifiedNullableFormat);
            b.Append("global::System.Collections.Generic.List<").Append(itemFull).Append(">? __u").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(" = null;");
        }

        b.AppendLine("while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
        b.AppendLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
        b.AppendLine("if (r.NodeType == global::CoreXml.CoreXmlNodeType.Element) {");
        b.AppendLine("string __ln = r.LocalName;");
        b.AppendLine("string __ns = r.NamespaceURI;");

        bool firstBranch = true;
        for (int i = 0; i < elemProps.Count; i++)
        {
            var p = elemProps[i];
            string elemName = GetMemberName(coreAssembly, p);
            string elemNs = GetNamespace(coreAssembly, p);
            var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, p, modelIndex, plan, metaProps);
            string suffix = i.ToString(CultureInfo.InvariantCulture);

            b.Append(firstBranch ? "if (" : "else if (");
            firstBranch = false;
            b.Append("string.Equals(__ln, ").Append(Literal(elemName)).Append(", global::System.StringComparison.Ordinal) && string.Equals(__ns, ")
                .Append(Literal(elemNs)).AppendLine(", global::System.StringComparison.Ordinal)) {");

            if (IsUnwrappedElement(coreAssembly, p))
            {
                if (elemTrackIndex[i] >= 0)
                {
                    int trackIdx = elemTrackIndex[i];
                    string wordVar = "__seen" + (trackIdx / 64).ToString(CultureInfo.InvariantCulture);
                    string bitLit = "(1UL << " + (trackIdx % 64).ToString(CultureInfo.InvariantCulture) + ")";
                    b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                }
                ITypeSymbol? itemType = p.Type is IArrayTypeSymbol arr ? arr.ElementType : ((INamedTypeSymbol)p.Type).TypeArguments[0];
                var itemFull = itemType.ToDisplayString(s_fullyQualifiedNullableFormat);
                b.Append("(__u").Append(suffix).Append(" ??= new global::System.Collections.Generic.List<").Append(itemFull).AppendLine(">()).Add(");
                EmitCoreReadItemExpression(b, coreAssembly, itemType, readSet, "__depth + 1");
                b.AppendLine(");");
            }
            else
            {
                int trackIdx = elemTrackIndex[i];
                int word = trackIdx / 64;
                int bit = trackIdx % 64;
                string wordVar = "__seen" + word.ToString(CultureInfo.InvariantCulture);
                string bitLit = "(1UL << " + bit.ToString(CultureInfo.InvariantCulture) + ")";
                b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).AppendLine(") != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");

                EmitCoreReadElementProperty(b, coreAssembly, module, p, assignPrefix, assignSuffix, readSet, suffix);
            }

            b.AppendLine("}");
        }

        string skipChildStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
            ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 1, 64);"
            : "r.Skip();";
        if (!firstBranch)
        {
            b.Append("else { ").Append(skipChildStmt).AppendLine(" }");
        }
        else
        {
            b.AppendLine(skipChildStmt);
        }

        b.AppendLine("continue;");
        b.AppendLine("}");
        b.AppendLine("if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) {");
        b.AppendLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in an object element.\");");
        b.AppendLine("}");
        b.AppendLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
        b.AppendLine("}");
        b.AppendLine("r.ReadEndElement();");

        foreach (var (elemIndex, prop, _, isArray) in unwrappedIndices)
        {
            string uVar = "__u" + elemIndex.ToString(CultureInfo.InvariantCulture);
            var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, prop, modelIndex, plan, metaProps);
            b.Append("if (").Append(uVar).Append(" is not null) ").Append(assignPrefix).Append(uVar).Append(isArray ? ".ToArray()" : "").AppendLine(assignSuffix);
        }

        EmitCoreReadRequiredChecks(b, requiredChecks);
        b.AppendLine("return __res;");
        b.AppendLine("}");
    }

    private static void EmitCoreReadRequiredChecks(StringBuilder b, List<(string WordVar, string BitLit, string XmlName)> requiredChecks)
    {
        foreach (var (wordVar, bitLit, xmlName) in requiredChecks)
        {
            b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit)
                .Append(") == 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, ")
                .Append(Literal($"Required member '{xmlName}' is missing.")).AppendLine(");");
        }
    }

    private static void EmitCoreReadAttributeAssignment(StringBuilder b, IAssemblySymbol coreAssembly, IPropertySymbol p, string assignPrefix, string assignSuffix)
    {
        var t = UnwrapNullable(coreAssembly, p.Type);
        if (t.SpecialType == SpecialType.System_String)
        {
            b.Append(assignPrefix).Append("r.Value").AppendLine(assignSuffix);
            return;
        }
        b.Append(assignPrefix);
        EmitCoreParseScalarExpr(b, coreAssembly, t, "r.Value");
        b.AppendLine(assignSuffix);
    }

    private static void EmitCoreParseScalarExpr(StringBuilder b, IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string textExpr)
    {
        if (scalarType is INamedTypeSymbol enumNamed && enumNamed.TypeKind == TypeKind.Enum)
        {
            b.Append("__ParseEnum_").Append(FastMethodName(enumNamed)).Append('(').Append(textExpr).Append(')');
            return;
        }
        switch (scalarType.SpecialType)
        {
            case SpecialType.System_Boolean:
                b.Append("global::CoreXml.Internal.FastScalar.ParseBoolean(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Char:
                if (CoreAssemblyCache.Get(coreAssembly).CanEmitExtendedFastReadScalars)
                    b.Append("global::CoreXml.Internal.FastScalar.ParseChar(").Append(textExpr).Append(')');
                else
                    b.Append("(char)global::CoreXml.Internal.FastScalar.ParseUInt16(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Byte:
                b.Append("global::CoreXml.Internal.FastScalar.ParseByte(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_SByte:
                b.Append("global::CoreXml.Internal.FastScalar.ParseSByte(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Int16:
                b.Append("global::CoreXml.Internal.FastScalar.ParseInt16(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_UInt16:
                b.Append("global::CoreXml.Internal.FastScalar.ParseUInt16(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Int32:
                b.Append("global::CoreXml.Internal.FastScalar.ParseInt32(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_UInt32:
                b.Append("global::CoreXml.Internal.FastScalar.ParseUInt32(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Int64:
                b.Append("global::CoreXml.Internal.FastScalar.ParseInt64(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_UInt64:
                b.Append("global::CoreXml.Internal.FastScalar.ParseUInt64(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Single:
                b.Append("global::CoreXml.Internal.FastScalar.ParseSingle(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Double:
                b.Append("global::CoreXml.Internal.FastScalar.ParseDouble(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Decimal:
                b.Append("global::CoreXml.Internal.FastScalar.ParseDecimal(").Append(textExpr).Append(')');
                return;
        }

        if (scalarType is INamedTypeSymbol named)
        {
            var cache = CoreAssemblyCache.Get(coreAssembly);
            if (cache.IsBaseExtendedFastScalar(named))
            {
                string? methodName = named.MetadataName switch
                {
                    "DateTime" => "ParseDateTime",
                    "DateTimeOffset" => "ParseDateTimeOffset",
                    "TimeSpan" => "ParseTimeSpan",
                    "Guid" => "ParseGuid",
                    _ => null,
                };
                if (methodName is not null)
                {
                    b.Append("global::CoreXml.Internal.FastScalar.").Append(methodName).Append('(').Append(textExpr).Append(')');
                    return;
                }
            }
            if (cache.CanEmitExtendedFastReadScalars && cache.IsExtendedFastScalar(named))
            {
                if (cache.IsXmlHexBinaryType(named))
                {
                    b.Append("global::CoreXml.Internal.FastScalar.ParseHexBinary(").Append(textExpr).Append(')');
                    return;
                }
                if (cache.IsMemoryByteType(named))
                {
                    b.Append("global::CoreXml.Internal.FastScalar.ParseMemoryByte(").Append(textExpr).Append(')');
                    return;
                }
                if (cache.IsReadOnlyMemoryByteType(named))
                {
                    b.Append("global::CoreXml.Internal.FastScalar.ParseReadOnlyMemoryByte(").Append(textExpr).Append(')');
                    return;
                }
                if (cache.IsNet11ExtendedNumeric(named))
                {
                    b.Append("global::CoreXml.Internal.FastScalar.ParseExtendedNumeric<")
                        .Append(named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                        .Append(">(").Append(textExpr).Append(')');
                    return;
                }
                string? extMethodName = named.MetadataName switch
                {
                    "Half" => "ParseHalf",
                    "Int128" => "ParseInt128",
                    "UInt128" => "ParseUInt128",
                    "DateOnly" => "ParseDateOnly",
                    "TimeOnly" => "ParseTimeOnly",
                    "Uri" => "ParseUri",
                    "Version" => "ParseVersion",
                    _ => null,
                };
                if (extMethodName is not null)
                {
                    b.Append("global::CoreXml.Internal.FastScalar.").Append(extMethodName).Append('(').Append(textExpr).Append(')');
                    return;
                }
            }
        }

        var actualFull = scalarType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        b.Append('(').Append(actualFull)
            .Append(")global::CoreXml.Internal.CoreXmlFastHelper.ParseScalar(").Append(textExpr).Append(", typeof(").Append(actualFull).Append("))");
    }

    private static void EmitCoreReadElementProperty(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        IPropertySymbol p,
        string assignPrefix,
        string assignSuffix,
        HashSet<INamedTypeSymbol> readSet,
        string suffix)
    {
        var type = p.Type;
        var unwrapped = UnwrapNullable(coreAssembly, type);
        bool nullableVal = IsNullableValueType(type);
        bool canBeNull = nullableVal || !type.IsValueType;

        b.AppendLine("if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(r)) {");
        b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
        if (canBeNull)
        {
            b.Append(assignPrefix).Append("null!").AppendLine(assignSuffix);
        }
        else
        {
            var typeFull = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof(").Append(typeFull).AppendLine("));");
        }
        b.AppendLine("} else {");

        // Scalar element
        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            b.Append(assignPrefix).Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(r)").AppendLine(assignSuffix);
        }
        else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            b.Append(assignPrefix).Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(r)").AppendLine(assignSuffix);
        }
        else if (unwrapped is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar))
        {
            b.Append(assignPrefix);
            EmitCoreReadDirectScalarExpr(b, coreAssembly, namedScalar);
            b.AppendLine(assignSuffix);
        }
        else if (unwrapped is INamedTypeSymbol namedModel && readSet.Contains(namedModel))
        {
            b.Append(assignPrefix).Append("__ReadCore_").Append(FastMethodName(namedModel)).Append("(r, __depth + 1)").AppendLine(assignSuffix);
        }
        else
        {
            // Wrapped collection
            ITypeSymbol? itemType = null;
            bool isArray = false;
            if (unwrapped is IArrayTypeSymbol colArr) { itemType = colArr.ElementType; isArray = true; }
            else if (unwrapped is INamedTypeSymbol colNamed && IsSupportedCollectionType(module, colNamed)) itemType = colNamed.TypeArguments[0];

            if (itemType is not null)
            {
                GetArrayItem(coreAssembly, p, out string? customItemName, out string? customItemNs);
                string itemName = Literal(customItemName ?? "Item");
                string itemNs = Literal(customItemNs ?? string.Empty);
                var itemFull = itemType.ToDisplayString(s_fullyQualifiedNullableFormat);

                b.AppendLine("if (__depth + 1 >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
                b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
                b.Append("var __col").Append(suffix).Append(" = new global::System.Collections.Generic.List<").Append(itemFull).AppendLine(">();");
                b.Append("bool __cEmpty").Append(suffix).AppendLine(" = r.IsEmptyElement;");
                b.AppendLine("r.ReadStartElement();");
                b.Append("if (!__cEmpty").Append(suffix).AppendLine(") {");
                b.AppendLine("while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
                b.AppendLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                b.AppendLine("if (r.NodeType == global::CoreXml.CoreXmlNodeType.Element) {");
                string skipItemStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                    ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 2, 64);"
                    : "r.Skip();";
                b.Append("if (!string.Equals(r.LocalName, ").Append(itemName).Append(", global::System.StringComparison.Ordinal) || !string.Equals(r.NamespaceURI, ").Append(itemNs)
                    .Append(", global::System.StringComparison.Ordinal)) { ").Append(skipItemStmt).AppendLine(" continue; }");
                b.Append("__col").Append(suffix).AppendLine(".Add(");
                EmitCoreReadItemExpression(b, coreAssembly, itemType, readSet, "__depth + 2");
                b.AppendLine(");");
                b.AppendLine("continue;");
                b.AppendLine("}");
                b.AppendLine("if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) {");
                b.AppendLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in a collection element.\");");
                b.AppendLine("}");
                b.AppendLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                b.AppendLine("}");
                b.AppendLine("r.ReadEndElement();");
                b.AppendLine("}");
                b.Append(assignPrefix).Append("__col").Append(suffix).Append(isArray ? ".ToArray()" : "").AppendLine(assignSuffix);
            }
        }

        b.AppendLine("}");
    }

    private static void EmitCoreReadItemExpression(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        ITypeSymbol itemType,
        HashSet<INamedTypeSymbol> readSet,
        string depthExpr)
    {
        var unwrapped = UnwrapNullable(coreAssembly, itemType);
        bool canBeNull = IsNullableValueType(itemType) || !itemType.IsValueType;
        var itemFull = itemType.ToDisplayString(s_fullyQualifiedNullableFormat);

        if (canBeNull)
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(r) ? ((global::System.Func<global::CoreXml.CoreXmlReader, ").Append(itemFull)
                .Append(">)(static __r => { global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(__r); return default!; }))(r) : ");
        }
        else
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(r) ? ((global::System.Func<global::CoreXml.CoreXmlReader, ").Append(itemFull)
                .Append(">)(static __r => { global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(__r); global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(__r, typeof(")
                .Append(itemFull).Append(")); return default!; }))(r) : ");
        }

        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(r)");
        }
        else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(r)");
        }
        else if (unwrapped is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar))
        {
            EmitCoreReadDirectScalarExpr(b, coreAssembly, namedScalar);
        }
        else if (unwrapped is INamedTypeSymbol namedModel && readSet.Contains(namedModel))
        {
            b.Append("__ReadCore_").Append(FastMethodName(namedModel)).Append("(r, ").Append(depthExpr).Append(')');
        }
    }

    private static void EmitCoreReadDirectScalarExpr(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol namedScalar)
    {
        if (namedScalar.TypeKind == TypeKind.Enum)
        {
            b.Append("__ParseEnum_").Append(FastMethodName(namedScalar)).Append("(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(r))");
            return;
        }
        switch (namedScalar.SpecialType)
        {
            case SpecialType.System_Int32:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementInt32(r)");
                return;
            case SpecialType.System_Int64:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementInt64(r)");
                return;
            case SpecialType.System_Boolean:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBoolean(r)");
                return;
            case SpecialType.System_Decimal:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementDecimal(r)");
                return;
        }
        var cache = CoreAssemblyCache.Get(coreAssembly);
        if (cache.IsMemoryByteType(namedScalar))
        {
            b.Append("new global::System.Memory<byte>(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(r))");
            return;
        }
        if (cache.IsReadOnlyMemoryByteType(namedScalar))
        {
            b.Append("new global::System.ReadOnlyMemory<byte>(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(r))");
            return;
        }
        EmitCoreParseScalarExpr(b, coreAssembly, namedScalar, "global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(r)");
    }
}
