using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;

namespace System.Text.Xml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static readonly SymbolDisplayFormat s_fullyQualifiedNullableFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static bool CanEmitTryDeserializeCoreReader(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTryDeserializeCoreReader", static asm =>
        {
            var core = CoreAssemblyCache.Get(asm);
            if (core.GetType("System.Text.Xml.Internal.CoreXmlFastHelper") is null)
                return false;
            var ctx = core.GetType("System.Text.Xml.Serialization.XmlSerializerContext");
            var reader = core.GetType("System.Text.Xml.CoreXmlReader");
            if (ctx is not INamedTypeSymbol ctxType || reader is null) return false;
            return ctxType.GetMembers("TryDeserialize").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.IsVirtual &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 3 &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[1].Type, reader));
        });

    private static void EmitCoreReaderDeserializer(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        string editionCheck,
        string readInteropCheck)
    {
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        foreach (var m in readModels)
        {
            EmitCoreReadModelMethod(b, coreAssembly, module, m, readSet);
        }

        var w = new SourceWriter(b);
        using (w.Method("public override bool TryDeserialize(global::System.Type type, global::System.Text.Xml.CoreXmlReader reader, out object? value)"))
        {
            w.WriteThrowIfNull("reader");
            w.WriteIndented("if (")
                .Append(editionCheck).Append(readInteropCheck)
                .Append(CanEmitXopResolverOptionGuard(coreAssembly) ? "reader.XopResolver is not null || " : "")
                .AppendLine("Options.Converters.Count != 0 || Options.PropertyNameCaseInsensitive || Options.RespectRequiredConstructorParameters || Options.RespectNullableAnnotations || Options.UnmappedMemberHandling != default || Options.MaxDepth != 64 || reader.NodeType != global::System.Text.Xml.CoreXmlNodeType.Element) { value = null; return false; }");

            foreach (var m in readModels)
            {
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var rootName = GetRoot(coreAssembly, m);
                var rootNs = GetRootNamespace(coreAssembly, m);
                using (w.If($"type == typeof({full})"))
                {
                    w.WriteIndented("if (!string.Equals(reader.LocalName, ")
                        .AppendLiteral(rootName).Append(", global::System.StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, ")
                        .AppendLiteral(rootNs).AppendLine(", global::System.StringComparison.Ordinal)) { value = null; return false; }");
                    w.WriteLine("if (global::System.Text.Xml.Internal.CoreXmlFastHelper.IsNilElement(reader)) { global::System.Text.Xml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader); value = null; return true; }");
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
        HashSet<INamedTypeSymbol> readSet)
    {
        var full = ModelSymbolCache.Get(m).FullyQualifiedName;
        b.Append("private static ").Append(full).Append(" __ReadCore_").Append(FastMethodName(m))
            .AppendLine("(global::System.Text.Xml.CoreXmlReader r, int __depth) {");
        b.AppendLine("if (__depth >= 64) global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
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
            if (!IsUnwrappedElement(coreAssembly, elemProps[i]) || Find(coreAssembly, elemProps[i], Required) is not null)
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
            if (Find(coreAssembly, attrProps[i], Required) is not null)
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
            bool isRequired = Find(coreAssembly, elemProps[i], Required) is not null;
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
                string propExpr = "__res." + Escape(p.Name);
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
                b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).AppendLine(") != 0) global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                EmitCoreReadAttributeAssignment(b, coreAssembly, p, propExpr);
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
            string propExpr = "__res." + Escape(textProp.Name);
            var tt = UnwrapNullable(coreAssembly, textProp.Type);
            bool nullableVal = IsNullableValueType(textProp.Type);

            if (tt is IArrayTypeSymbol textArr && IsByteArray(textArr))
            {
                b.Append(propExpr).AppendLine(" = global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadTextElementBase64(r);");
            }
            else if (tt.SpecialType == SpecialType.System_String)
            {
                b.Append(propExpr).AppendLine(" = global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadTextElementString(r);");
            }
            else
            {
                if (nullableVal)
                {
                    b.AppendLine("string __tx = global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadTextElementString(r);");
                    b.Append(propExpr).Append(" = __tx.Length == 0 ? null : ");
                    EmitCoreParseScalarExpr(b, coreAssembly, tt, "__tx");
                    b.AppendLine(";");
                }
                else
                {
                    b.Append(propExpr).Append(" = ");
                    EmitCoreParseScalarExpr(b, coreAssembly, tt, "global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadTextElementString(r)");
                    b.AppendLine(";");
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

        b.AppendLine("while (r.NodeType != global::System.Text.Xml.CoreXmlNodeType.EndElement) {");
        b.AppendLine("if (r.EOF || r.NodeType == global::System.Text.Xml.CoreXmlNodeType.None) global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
        b.AppendLine("if (r.NodeType == global::System.Text.Xml.CoreXmlNodeType.Element) {");
        b.AppendLine("string __ln = r.LocalName;");
        b.AppendLine("string __ns = r.NamespaceURI;");

        bool firstBranch = true;
        for (int i = 0; i < elemProps.Count; i++)
        {
            var p = elemProps[i];
            string elemName = GetMemberName(coreAssembly, p);
            string elemNs = GetNamespace(coreAssembly, p);
            string propExpr = "__res." + Escape(p.Name);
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
                b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).AppendLine(") != 0) global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");

                EmitCoreReadElementProperty(b, coreAssembly, module, p, propExpr, readSet, suffix);
            }

            b.AppendLine("}");
        }

        if (!firstBranch)
        {
            b.AppendLine("else { r.Skip(); }");
        }
        else
        {
            b.AppendLine("r.Skip();");
        }

        b.AppendLine("continue;");
        b.AppendLine("}");
        b.AppendLine("if (r.NodeType is global::System.Text.Xml.CoreXmlNodeType.Text or global::System.Text.Xml.CoreXmlNodeType.CDATA or global::System.Text.Xml.CoreXmlNodeType.Whitespace or global::System.Text.Xml.CoreXmlNodeType.SignificantWhitespace) {");
        b.AppendLine("if (!global::System.Text.Xml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in an object element.\");");
        b.AppendLine("}");
        b.AppendLine("if (!r.Read()) global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
        b.AppendLine("}");
        b.AppendLine("r.ReadEndElement();");

        foreach (var (elemIndex, prop, _, isArray) in unwrappedIndices)
        {
            string uVar = "__u" + elemIndex.ToString(CultureInfo.InvariantCulture);
            string propExpr = "__res." + Escape(prop.Name);
            b.Append("if (").Append(uVar).Append(" is not null) ").Append(propExpr).Append(" = ").Append(uVar).AppendLine(isArray ? ".ToArray();" : ";");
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
                .Append(") == 0) global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowError(r, ")
                .Append(Literal($"Required member '{xmlName}' is missing.")).AppendLine(");");
        }
    }

    private static void EmitCoreReadAttributeAssignment(StringBuilder b, IAssemblySymbol coreAssembly, IPropertySymbol p, string propExpr)
    {
        var t = UnwrapNullable(coreAssembly, p.Type);
        if (t.SpecialType == SpecialType.System_String)
        {
            b.Append(propExpr).AppendLine(" = r.Value;");
            return;
        }
        b.Append(propExpr).Append(" = ");
        EmitCoreParseScalarExpr(b, coreAssembly, t, "r.Value");
        b.AppendLine(";");
    }

    private static void EmitCoreParseScalarExpr(StringBuilder b, IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string textExpr)
    {
        switch (scalarType.SpecialType)
        {
            case SpecialType.System_Boolean:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseBoolean(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Char:
                b.Append("(char)global::System.Text.Xml.Internal.FastScalar.ParseUInt16(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Byte:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseByte(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_SByte:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseSByte(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Int16:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseInt16(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_UInt16:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseUInt16(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Int32:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseInt32(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_UInt32:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseUInt32(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Int64:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseInt64(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_UInt64:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseUInt64(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Single:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseSingle(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Double:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseDouble(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Decimal:
                b.Append("global::System.Text.Xml.Internal.FastScalar.ParseDecimal(").Append(textExpr).Append(')');
                return;
        }

        if (scalarType is INamedTypeSymbol named && CoreAssemblyCache.Get(coreAssembly).IsExtendedFastScalar(named))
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
                b.Append("global::System.Text.Xml.Internal.FastScalar.").Append(methodName).Append('(').Append(textExpr).Append(')');
                return;
            }
        }

        var actualFull = scalarType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        b.Append('(').Append(actualFull)
            .Append(")global::System.Text.Xml.Internal.CoreXmlFastHelper.ParseScalar(").Append(textExpr).Append(", typeof(").Append(actualFull).Append("))");
    }

    private static void EmitCoreReadElementProperty(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        IPropertySymbol p,
        string propExpr,
        HashSet<INamedTypeSymbol> readSet,
        string suffix)
    {
        var type = p.Type;
        var unwrapped = UnwrapNullable(coreAssembly, type);
        bool nullableVal = IsNullableValueType(type);
        bool canBeNull = nullableVal || !type.IsValueType;

        b.AppendLine("if (global::System.Text.Xml.Internal.CoreXmlFastHelper.IsNilElement(r)) {");
        b.AppendLine("global::System.Text.Xml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
        if (canBeNull)
        {
            b.Append(propExpr).AppendLine(" = null!;");
        }
        else
        {
            var typeFull = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof(").Append(typeFull).AppendLine("));");
        }
        b.AppendLine("} else {");

        // Scalar element
        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            b.Append(propExpr).AppendLine(" = global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadElementString(r);");
        }
        else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            b.Append(propExpr).AppendLine(" = global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadElementBase64(r);");
        }
        else if (unwrapped is INamedTypeSymbol namedScalar && IsReadSupportedScalar(coreAssembly, namedScalar))
        {
            b.Append(propExpr).Append(" = ");
            EmitCoreReadDirectScalarExpr(b, namedScalar);
            b.AppendLine(";");
        }
        else if (unwrapped is INamedTypeSymbol namedModel && readSet.Contains(namedModel))
        {
            b.Append(propExpr).Append(" = __ReadCore_").Append(FastMethodName(namedModel)).AppendLine("(r, __depth + 1);");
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

                b.AppendLine("if (__depth + 1 >= 64) global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
                b.AppendLine("global::System.Text.Xml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
                b.Append("var __col").Append(suffix).Append(" = new global::System.Collections.Generic.List<").Append(itemFull).AppendLine(">();");
                b.Append("bool __cEmpty").Append(suffix).AppendLine(" = r.IsEmptyElement;");
                b.AppendLine("r.ReadStartElement();");
                b.Append("if (!__cEmpty").Append(suffix).AppendLine(") {");
                b.AppendLine("while (r.NodeType != global::System.Text.Xml.CoreXmlNodeType.EndElement) {");
                b.AppendLine("if (r.EOF || r.NodeType == global::System.Text.Xml.CoreXmlNodeType.None) global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                b.AppendLine("if (r.NodeType == global::System.Text.Xml.CoreXmlNodeType.Element) {");
                b.Append("if (!string.Equals(r.LocalName, ").Append(itemName).Append(", global::System.StringComparison.Ordinal) || !string.Equals(r.NamespaceURI, ").Append(itemNs)
                    .AppendLine(", global::System.StringComparison.Ordinal)) { r.Skip(); continue; }");
                b.Append("__col").Append(suffix).AppendLine(".Add(");
                EmitCoreReadItemExpression(b, coreAssembly, itemType, readSet, "__depth + 2");
                b.AppendLine(");");
                b.AppendLine("continue;");
                b.AppendLine("}");
                b.AppendLine("if (r.NodeType is global::System.Text.Xml.CoreXmlNodeType.Text or global::System.Text.Xml.CoreXmlNodeType.CDATA or global::System.Text.Xml.CoreXmlNodeType.Whitespace or global::System.Text.Xml.CoreXmlNodeType.SignificantWhitespace) {");
                b.AppendLine("if (!global::System.Text.Xml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in a collection element.\");");
                b.AppendLine("}");
                b.AppendLine("if (!r.Read()) global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                b.AppendLine("}");
                b.AppendLine("r.ReadEndElement();");
                b.AppendLine("}");
                b.Append(propExpr).Append(" = __col").Append(suffix).AppendLine(isArray ? ".ToArray();" : ";");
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
            b.Append("global::System.Text.Xml.Internal.CoreXmlFastHelper.IsNilElement(r) ? ((global::System.Func<global::System.Text.Xml.CoreXmlReader, ").Append(itemFull)
                .Append(">)(static __r => { global::System.Text.Xml.Internal.CoreXmlFastHelper.ConsumeNilElement(__r); return default!; }))(r) : ");
        }
        else
        {
            b.Append("global::System.Text.Xml.Internal.CoreXmlFastHelper.IsNilElement(r) ? ((global::System.Func<global::System.Text.Xml.CoreXmlReader, ").Append(itemFull)
                .Append(">)(static __r => { global::System.Text.Xml.Internal.CoreXmlFastHelper.ConsumeNilElement(__r); global::System.Text.Xml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(__r, typeof(")
                .Append(itemFull).Append(")); return default!; }))(r) : ");
        }

        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            b.Append("global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadElementString(r)");
        }
        else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            b.Append("global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadElementBase64(r)");
        }
        else if (unwrapped is INamedTypeSymbol namedScalar && IsReadSupportedScalar(coreAssembly, namedScalar))
        {
            EmitCoreReadDirectScalarExpr(b, namedScalar);
        }
        else if (unwrapped is INamedTypeSymbol namedModel && readSet.Contains(namedModel))
        {
            b.Append("__ReadCore_").Append(FastMethodName(namedModel)).Append("(r, ").Append(depthExpr).Append(')');
        }
    }

    private static void EmitCoreReadDirectScalarExpr(StringBuilder b, INamedTypeSymbol namedScalar)
    {
        switch (namedScalar.SpecialType)
        {
            case SpecialType.System_Int32:
                b.Append("global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadElementInt32(r)");
                break;
            case SpecialType.System_Int64:
                b.Append("global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadElementInt64(r)");
                break;
            case SpecialType.System_Boolean:
                b.Append("global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadElementBoolean(r)");
                break;
            case SpecialType.System_Decimal:
                b.Append("global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadElementDecimal(r)");
                break;
            default:
                var full = namedScalar.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                b.Append('(').Append(full).Append(")global::System.Text.Xml.Internal.CoreXmlFastHelper.ReadElementScalar(r, typeof(").Append(full).Append("))");
                break;
        }
    }
}
