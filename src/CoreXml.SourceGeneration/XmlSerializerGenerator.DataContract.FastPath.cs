using System.Globalization;
using System.Text;
using CoreXml.Internal;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static void EmitDcFastPaths(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        Dictionary<INamedTypeSymbol, int> requests,
        List<INamedTypeSymbol> enums,
        List<(INamedTypeSymbol DictType, ITypeSymbol KeyType, ITypeSymbol ValueType)> dictionaries,
        bool preserveAllRefs,
        bool contextMetadataOnly,
        bool supportsUtf8Literals)
    {
        if (preserveAllRefs || contextMetadataOnly || plans.Count == 0)
            return;

        bool providerShadowed = module.ContainingAssembly.GetTypeByMetadataName("System.Globalization.CultureInfo") is not null;
        bool extendedWriteScalars = CanEmitExtendedWriteScalars(coreAssembly);
        bool fastBase64 = CanEmitFastBase64Write(coreAssembly);
        bool canResolveTag = CanEmitResolveElementTag(coreAssembly);
        bool canSkipElement = CanEmitTrySkipElement(coreAssembly);
        bool canConsumeNilBody = CanEmitTryConsumeNilElementBody(coreAssembly);
        bool canFastScalars = CanEmitFastScalarReads(coreAssembly);
        bool canPendingBuffer = CanEmitPendingBuffer(coreAssembly);

        var fastWriteIndices = providerShadowed
            ? new List<int>()
            : ComputeDcFastWritePlans(plans, planByType, requests, extendedWriteScalars, fastBase64);
        var fastReadIndices = canResolveTag
            ? ComputeDcFastReadPlans(plans, planByType, requests)
            : new List<int>();

        if (fastWriteIndices.Count == 0 && fastReadIndices.Count == 0)
            return;

        // Shared converter-compatibility guard: allows built-in DataContract converters that cannot
        // target any type inside our eligible fast models (which exclude DateTimeOffset, enums, and dictionaries).
        b.AppendLine("private static bool __xmlDcAreConvertersSafe(global::System.Collections.Generic.IList<global::CoreXml.Serialization.XmlConverter> converters) {");
        b.AppendLine("    for (int __i = 0; __i < converters.Count; __i++) {");
        b.AppendLine("        var __c = converters[__i];");
        b.AppendLine("        if (object.ReferenceEquals(__c, global::CoreXml.Serialization.DataContractDateTimeOffsetConverter.Instance) || object.ReferenceEquals(__c, global::CoreXml.Serialization.DataContractNullableDateTimeOffsetConverter.Instance)) continue;");
        for (int e = 0; e < enums.Count; e++)
        {
            string enumFqn = enums[e].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("        if (__c is global::CoreXml.Serialization.DataContractEnumConverter<").Append(enumFqn)
                .Append("> or global::CoreXml.Serialization.DataContractNullableEnumConverter<").Append(enumFqn).AppendLine(">) continue;");
        }
        for (int d = 0; d < dictionaries.Count; d++)
        {
            string dictFqn = dictionaries[d].DictType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string keyFqn = dictionaries[d].KeyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string valFqn = dictionaries[d].ValueType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("        if (__c is global::CoreXml.Serialization.DataContractDictionaryConverter<")
                .Append(dictFqn).Append(", ").Append(keyFqn).Append(", ").Append(valFqn).AppendLine(">) continue;");
        }
        b.AppendLine("        return false;");
        b.AppendLine("    }");
        b.AppendLine("    return true;");
        b.AppendLine("}");

        bool needsEditionGuard = HasDcFifthEditionOnlyNames(plans, fastWriteIndices, fastReadIndices);
        string editionCheck = needsEditionGuard
            ? "Options.XmlEdition == global::CoreXml.Xml10Edition.Fourth || "
            : "";

        if (fastReadIndices.Count > 0)
        {
            EmitDcFastReadSection(b, coreAssembly, plans, planByType, fastReadIndices, editionCheck, supportsUtf8Literals, canSkipElement, canConsumeNilBody, canFastScalars, canPendingBuffer);
        }

        if (fastWriteIndices.Count > 0)
        {
            EmitDcFastWriteSection(b, coreAssembly, plans, planByType, fastWriteIndices, editionCheck, supportsUtf8Literals);
        }
    }

    private static bool IsDcFastScalar(ITypeSymbol type, bool requireExtended = false, bool extendedAvailable = true)
    {
        ITypeSymbol t = UnwrapDcNullable(type);
        if (t is not INamedTypeSymbol named) return false;
        switch (named.SpecialType)
        {
            case SpecialType.System_String:
            case SpecialType.System_Boolean:
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_UInt64:
            case SpecialType.System_Double:
                return true;
            case SpecialType.System_Int64:
            case SpecialType.System_Single:
            case SpecialType.System_Decimal:
                return !requireExtended || extendedAvailable;
        }
        if (requireExtended && !extendedAvailable) return false;
        string display = named.ToDisplayString();
        // Exclude DateTimeOffset: DataContract serializes it via DataContractDateTimeOffsetConverter (<DateTime>+<OffsetMinutes>).
        return display is "System.DateTime" or "System.TimeSpan" or "System.Guid";
    }

    private static bool TryGetDcFastReadCollection(ITypeSymbol type, out ITypeSymbol? itemType, out bool isArray)
    {
        if (type is IArrayTypeSymbol arr)
        {
            if (arr.IsSZArray && arr.ElementType.SpecialType != SpecialType.System_Byte)
            {
                itemType = arr.ElementType;
                isArray = true;
                return true;
            }
            itemType = null;
            isArray = false;
            return false;
        }
        if (type is INamedTypeSymbol named && named.IsGenericType)
        {
            string orig = named.OriginalDefinition.ToDisplayString();
            if (orig is "System.Collections.Generic.List<T>"
                or "System.Collections.Generic.IList<T>"
                or "System.Collections.Generic.ICollection<T>"
                or "System.Collections.Generic.IEnumerable<T>"
                or "System.Collections.Generic.IReadOnlyList<T>"
                or "System.Collections.Generic.IReadOnlyCollection<T>")
            {
                itemType = named.TypeArguments[0];
                isArray = false;
                return true;
            }
        }
        itemType = null;
        isArray = false;
        return false;
    }

    private static bool IsDcBaseModelEligible(DcModelPlan plan, Dictionary<INamedTypeSymbol, int> requests)
    {
        if (requests.TryGetValue(plan.Type, out int mode) && mode != 0)
            return false;
        if (plan.Type.TypeKind != TypeKind.Class ||
            plan.Type.IsAbstract ||
            plan.IsReference ||
            plan.ImplementsExtensibleData ||
            plan.DerivedTypes.Count != 0 ||
            plan.OnSerializing.Count != 0 ||
            plan.OnSerialized.Count != 0 ||
            plan.OnDeserializing.Count != 0 ||
            plan.OnDeserialized.Count != 0 ||
            IsUnsupportedFastNamespace(plan.NamespaceUri))
            return false;

        foreach (INamedTypeSymbol iface in plan.Type.AllInterfaces)
        {
            if (iface.SpecialType == SpecialType.System_Collections_IEnumerable)
                return false;
            if (iface.IsGenericType &&
                string.Equals(iface.OriginalDefinition.ToDisplayString(), "System.Collections.Generic.IAsyncEnumerable<T>", StringComparison.Ordinal))
                return false;
        }

        if (plan.Members.Count > 1)
        {
            var seenNames = new HashSet<(string, string)>();
            foreach (DcMemberPlan member in plan.Members)
            {
                if (!seenNames.Add((member.WireName, member.NamespaceUri)))
                    return false;
            }
        }
        return true;
    }

    private static List<int> ComputeDcFastWritePlans(
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        Dictionary<INamedTypeSymbol, int> requests,
        bool extendedWriteScalars,
        bool fastBase64)
    {
        var depths = new Dictionary<int, int>();
        var ineligible = new HashSet<int>();
        var inProgress = new HashSet<int>();

        bool CheckModel(int idx, out int maxDepth)
        {
            if (depths.TryGetValue(idx, out maxDepth))
                return true;
            maxDepth = 1;
            if (ineligible.Contains(idx) || !inProgress.Add(idx))
                return false;

            DcModelPlan plan = plans[idx];
            bool ok = IsDcBaseModelEligible(plan, requests);
            int childMaxDepth = 0;

            if (ok)
            {
                foreach (DcMemberPlan member in plan.Members)
                {
                    if (IsUnsupportedFastNamespace(member.NamespaceUri) ||
                        (member.CollectionItemNamespace is { } ins && IsUnsupportedFastNamespace(ins)))
                    {
                        ok = false;
                        break;
                    }
                    if (!CheckMemberType(member.MemberType, member.CollectionItemName is not null, out int memberDepth))
                    {
                        ok = false;
                        break;
                    }
                    if (memberDepth > childMaxDepth)
                        childMaxDepth = memberDepth;
                }
            }

            inProgress.Remove(idx);
            maxDepth = 1 + childMaxDepth;
            if (ok && maxDepth < 60)
            {
                depths[idx] = maxDepth;
                return true;
            }
            ineligible.Add(idx);
            return false;
        }

        bool CheckMemberType(ITypeSymbol type, bool hasCollectionItemName, out int depth)
        {
            depth = 1;
            ITypeSymbol t = UnwrapDcNullable(type);
            if (IsDcFastScalar(t, requireExtended: true, extendedAvailable: extendedWriteScalars))
                return true;
            if (fastBase64 && IsByteArray(t))
                return true;
            if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx))
                return CheckModel(nIdx, out depth);
            if (hasCollectionItemName && TryGetDcCollectionItemType(t, out ITypeSymbol? itemType))
            {
                ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
                if (IsDcFastScalar(itemActual, requireExtended: true, extendedAvailable: extendedWriteScalars) ||
                    (fastBase64 && IsByteArray(itemActual)))
                {
                    depth = 2;
                    return true;
                }
                if (itemActual is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int niIdx))
                {
                    if (!CheckModel(niIdx, out int innerDepth)) return false;
                    depth = 1 + innerDepth;
                    return true;
                }
            }
            return false;
        }

        var result = new List<int>();
        for (int i = 0; i < plans.Count; i++)
        {
            if (CheckModel(i, out _))
                result.Add(i);
        }
        return result;
    }

    private static List<int> ComputeDcFastReadPlans(
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        Dictionary<INamedTypeSymbol, int> requests)
    {
        // Fixed-point elimination: start with all structurally eligible models and remove any referencing an ineligible model.
        var eligible = new HashSet<int>();
        for (int i = 0; i < plans.Count; i++)
        {
            DcModelPlan plan = plans[i];
            if (!IsDcBaseModelEligible(plan, requests)) continue;
            bool membersBasicOk = true;
            foreach (DcMemberPlan member in plan.Members)
            {
                if (!member.HasSetter ||
                    member.Symbol is IPropertySymbol { SetMethod.IsInitOnly: true } ||
                    IsUnsupportedFastNamespace(member.NamespaceUri) ||
                    (member.CollectionItemNamespace is { } ins && IsUnsupportedFastNamespace(ins)))
                {
                    membersBasicOk = false;
                    break;
                }
                if (!IsDcReadTypeCandidate(member.MemberType, member.CollectionItemName is not null, planByType))
                {
                    membersBasicOk = false;
                    break;
                }
            }
            if (membersBasicOk)
                eligible.Add(i);
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (int idx in eligible.ToArray())
            {
                foreach (DcMemberPlan member in plans[idx].Members)
                {
                    if (TryGetDcReadReferencedModel(member.MemberType, planByType, out int refIdx) &&
                        !eligible.Contains(refIdx))
                    {
                        eligible.Remove(idx);
                        changed = true;
                        break;
                    }
                }
            }
        }

        var result = new List<int>();
        for (int i = 0; i < plans.Count; i++)
        {
            if (eligible.Contains(i))
                result.Add(i);
        }
        return result;
    }

    private static bool IsDcReadTypeCandidate(ITypeSymbol type, bool hasCollectionItemName, Dictionary<INamedTypeSymbol, int> planByType)
    {
        ITypeSymbol t = UnwrapDcNullable(type);
        if (IsDcFastScalar(t) || IsByteArray(t)) return true;
        if (t is INamedTypeSymbol nested && planByType.ContainsKey(nested)) return true;
        if (hasCollectionItemName && TryGetDcFastReadCollection(t, out ITypeSymbol? itemType, out _))
        {
            ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
            if (IsDcFastScalar(itemActual) || IsByteArray(itemActual)) return true;
            if (itemActual is INamedTypeSymbol itemNested && planByType.ContainsKey(itemNested)) return true;
        }
        return false;
    }

    private static bool TryGetDcReadReferencedModel(ITypeSymbol type, Dictionary<INamedTypeSymbol, int> planByType, out int refIdx)
    {
        ITypeSymbol t = UnwrapDcNullable(type);
        if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out refIdx))
            return true;
        if (TryGetDcFastReadCollection(t, out ITypeSymbol? itemType, out _))
        {
            ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
            if (itemActual is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out refIdx))
                return true;
        }
        refIdx = -1;
        return false;
    }

    private static bool HasDcFifthEditionOnlyNames(List<DcModelPlan> plans, List<int> writeIndices, List<int> readIndices)
    {
        var seen = new HashSet<int>(writeIndices);
        foreach (int r in readIndices) seen.Add(r);
        foreach (int idx in seen)
        {
            DcModelPlan plan = plans[idx];
            if (!XmlNameCharacters.IsFourthEditionNCName(plan.WireName)) return true;
            foreach (DcMemberPlan member in plan.Members)
            {
                if (!XmlNameCharacters.IsFourthEditionNCName(member.WireName)) return true;
                if (member.CollectionItemName is { } item && !XmlNameCharacters.IsFourthEditionNCName(item)) return true;
            }
        }
        return false;
    }

    private static string BuildDcCreateInstanceExpr(int modelIdx, DcModelPlan plan)
    {
        string modelFqn = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        IMethodSymbol? paramless = plan.Type.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
        if (paramless is { DeclaredAccessibility: Accessibility.Public })
            return $"new {modelFqn}()";
        if (paramless is not null)
            return string.Create(CultureInfo.InvariantCulture, $"__xmlDcCtor_{modelIdx}()");
        return $"({modelFqn})global::System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof({modelFqn}))";
    }

    private static string BuildDcMemberGetExpr(int modelIdx, int memberIdx, DcModelPlan ownerPlan, DcMemberPlan member, string targetVar)
    {
        string receiver = SymbolEqualityComparer.Default.Equals(member.DeclaringType, ownerPlan.Type)
            ? targetVar
            : $"(({member.DeclaringType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}){targetVar})";
        if (member.IsField)
            return member.GetterIsPublic
                ? $"{receiver}.{Escape(member.Symbol.Name)}"
                : string.Create(CultureInfo.InvariantCulture, $"__xmlDcField_{modelIdx}_{memberIdx}({receiver})");
        return member.GetterIsPublic
            ? $"{receiver}.{Escape(member.Symbol.Name)}"
            : string.Create(CultureInfo.InvariantCulture, $"__xmlDcGet_{modelIdx}_{memberIdx}({receiver})");
    }

    private static string BuildDcMemberSetStmt(int modelIdx, int memberIdx, DcModelPlan ownerPlan, DcMemberPlan member, string targetVar, string valueExpr)
    {
        string receiver = SymbolEqualityComparer.Default.Equals(member.DeclaringType, ownerPlan.Type)
            ? targetVar
            : $"(({member.DeclaringType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}){targetVar})";
        if (member.IsField)
            return member.SetterIsPublic
                ? $"{receiver}.{Escape(member.Symbol.Name)} = {valueExpr};"
                : string.Create(CultureInfo.InvariantCulture, $"__xmlDcField_{modelIdx}_{memberIdx}({receiver}) = {valueExpr};");
        return member.SetterIsPublic
            ? $"{receiver}.{Escape(member.Symbol.Name)} = {valueExpr};"
            : string.Create(CultureInfo.InvariantCulture, $"__xmlDcSet_{modelIdx}_{memberIdx}({receiver}, {valueExpr});");
    }

    private static void EmitDcFastWriteSection(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> fastWriteIndices,
        string editionCheck,
        bool supportsUtf8Literals)
    {
        var writeSet = new HashSet<int>(fastWriteIndices);
        bool supportIndentation = CanEmitIndentation(coreAssembly);
        bool fusedValidatedEscape = CanEmitFusedValidatedEscape(coreAssembly);
        bool canBufferWriter = CanEmitTrySerializeBufferWriter(coreAssembly);
        bool canStream = CanEmitTrySerializeStream(coreAssembly);
        bool canString = CanEmitTrySerializeToString(coreAssembly);
        bool canAsyncPipe = CanEmitTrySerializeAsyncPipe(coreAssembly);

        b.AppendLine("private static void __xmlDcAppendEscaped(ref global::CoreXml.Internal.FastUtf8Buffer sb, string? value) {");
        b.AppendLine("    if (value is null) return;");
        if (fusedValidatedEscape)
            b.AppendLine("    global::CoreXml.Internal.FastXmlEscape.WriteValidatedText(ref sb, value);");
        else
        {
            b.AppendLine("    global::CoreXml.Internal.FastWriteValidation.Validate(value);");
            b.AppendLine("    global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, value);");
        }
        b.AppendLine("}");

        if (supportIndentation)
        {
            b.AppendLine("private void __xmlDcAppendLayout(ref global::CoreXml.Internal.FastUtf8Buffer sb, int depth) {");
            b.AppendLine("    if (Options.IndentSize == 0 || depth == 0) { sb.WriteNewLine(Options.NewLine); return; }");
            b.AppendLine("    sb.WriteNewLineAndIndent(Options.NewLine, Options.IndentCharacter, depth * Options.IndentSize);");
            b.AppendLine("}");
        }

        foreach (int idx in fastWriteIndices)
            EmitDcWriteModelMethod(b, coreAssembly, idx, plans[idx], planByType, writeSet, supportIndentation, supportsUtf8Literals);

        string writeGuard = editionCheck +
            "Options.XmlVersion != global::CoreXml.XmlVersion.Xml10 || " +
            "(Options.ReferenceHandler is not null && !object.ReferenceEquals(Options.ReferenceHandler, global::CoreXml.Serialization.XmlReferenceHandler.PreserveDataContractIsReference)) || " +
            "Options.XopResolver is not null || " +
            "Options.Namespaces is { Count: > 0 } || " +
            "Options.IgnoreReferenceCycles || " +
            "Options.IgnoreNullValues || " +
            "Options.DefaultIgnoreCondition != global::CoreXml.Serialization.XmlIgnoreCondition.Never || " +
            "Options.UseCollectionPropertyNameAsItemName || " +
            "Options.TypeDiscriminatorAttribute is not null || " +
            "Options.PropertyNameCaseInsensitive || " +
            "Options.RespectRequiredConstructorParameters || " +
            "Options.RespectNullableAnnotations || " +
            "Options.DictionaryKeyPolicy is not null || " +
            "Options.MaxDepth != 64 || " +
            (supportIndentation ? "" : "Options.WriteIndented || ") +
            "!__xmlDcAreConvertersSafe(Options.Converters)";

        b.AppendLine("private bool __xmlDcTrySerializeCore(global::System.Type type, global::System.Object? value, ref global::CoreXml.Internal.FastUtf8Buffer sb) {");
        b.Append("    if (").Append(writeGuard).AppendLine(") return false;");
        foreach (int idx in fastWriteIndices)
        {
            DcModelPlan plan = plans[idx];
            string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string nsAttr = plan.NamespaceUri.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(plan.NamespaceUri) + "\"";
            b.Append("    if (type == typeof(").Append(full).AppendLine(")) {");
            b.Append("        var __v = value as ").Append(full).AppendLine(";");
            b.Append("        if (__v is null || ((global::System.Object)__v).GetType() != typeof(").Append(full).AppendLine(")) return false;");
            b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + plan.WireName + nsAttr + ">", supportsUtf8Literals)).AppendLine(");");
            b.AppendLine("        int __bodyC = sb.Length;");
            b.Append("        if (!__xmlDcWrite_").Append(idx).Append("(ref sb, __v").Append(supportIndentation ? ", 0" : "")
                .Append(", ").Append(Literal(plan.NamespaceUri)).AppendLine(")) return false;");
            b.Append("        if (sb.Length > __bodyC) sb.Write(").Append(Utf8BytesExpr("</" + plan.WireName + ">", supportsUtf8Literals)).AppendLine(");");
            b.Append("        else { sb.Length = __bodyC - 1; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            b.AppendLine("        return true;");
            b.AppendLine("    }");
        }
        b.AppendLine("    return false;");
        b.AppendLine("}");

        b.AppendLine("public override bool TrySerialize(global::System.Type type, global::System.Object? value, out byte[]? bytes) {");
        b.AppendLine("    global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
        b.AppendLine("    var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan());");
        b.AppendLine("    try {");
        b.AppendLine("        if (!__xmlDcTrySerializeCore(type, value, ref sb)) { bytes = null; return false; }");
        b.AppendLine("        bytes = sb.ToArray();");
        b.AppendLine("        return true;");
        b.AppendLine("    } finally { sb.Dispose(); }");
        b.AppendLine("}");

        if (canBufferWriter)
        {
            b.AppendLine("public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::System.Buffers.IBufferWriter<byte> destination) {");
            b.AppendLine("    global::System.ArgumentNullException.ThrowIfNull(destination);");
            b.AppendLine("    global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
            b.AppendLine("    var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan());");
            b.AppendLine("    try {");
            b.AppendLine("        if (!__xmlDcTrySerializeCore(type, value, ref sb)) return false;");
            b.AppendLine("        sb.CopyTo(destination);");
            b.AppendLine("        return true;");
            b.AppendLine("    } finally { sb.Dispose(); }");
            b.AppendLine("}");
        }

        if (canStream)
        {
            b.AppendLine("public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::System.IO.Stream destination) {");
            b.AppendLine("    global::System.ArgumentNullException.ThrowIfNull(destination);");
            b.AppendLine("    global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
            b.AppendLine("    var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan());");
            b.AppendLine("    try {");
            b.AppendLine("        if (!__xmlDcTrySerializeCore(type, value, ref sb)) return false;");
            b.AppendLine("        destination.Write(sb.WrittenSpan);");
            b.AppendLine("        return true;");
            b.AppendLine("    } finally { sb.Dispose(); }");
            b.AppendLine("}");
        }

        if (canString)
        {
            b.AppendLine("public override bool TrySerializeToString(global::System.Type type, global::System.Object? value, out string? xml) {");
            b.AppendLine("    global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
            b.AppendLine("    var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan());");
            b.AppendLine("    try {");
            b.AppendLine("        if (!__xmlDcTrySerializeCore(type, value, ref sb)) { xml = null; return false; }");
            b.AppendLine("        xml = sb.ToUtf16String();");
            b.AppendLine("        return true;");
            b.AppendLine("    } finally { sb.Dispose(); }");
            b.AppendLine("}");
        }

        if (canAsyncPipe && canBufferWriter)
        {
            var hasNestedCollectionsOrBytes = ComputeDcModelsWithCollectionsOrBytes(plans, planByType, fastWriteIndices, writeSet);
            b.AppendLine("public override bool TrySerializeAsync(global::System.Type type, global::System.Object? value, global::System.IO.Pipelines.PipeWriter destination, global::System.Threading.CancellationToken cancellationToken, out global::System.Threading.Tasks.Task? task) {");
            b.AppendLine("    global::System.ArgumentNullException.ThrowIfNull(destination);");
            b.Append("    if (value is null || value.GetType() != type || Options.WriteIndented || Options.DefaultBufferSize < 4096 || ").Append(writeGuard).AppendLine(") { task = null; return false; }");
            bool anyChecked = false;
            foreach (int idx in fastWriteIndices)
            {
                DcModelPlan plan = plans[idx];
                if (DcPlanHasDeepCollectionsOrBytes(plan, planByType, hasNestedCollectionsOrBytes))
                    continue;
                string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                b.Append(anyChecked ? "    else if" : "    if").Append(" (type == typeof(").Append(full).AppendLine(")) {");
                anyChecked = true;
                EmitDcPipeSmallBudgetCheck(b, idx, plan, "((" + full + ")value)");
                b.AppendLine("        if (cancellationToken.IsCancellationRequested) { task = global::System.Threading.Tasks.Task.FromCanceled(cancellationToken); return true; }");
                b.AppendLine("        try {");
                b.AppendLine("            if (TrySerialize(type, value, destination)) {");
                b.AppendLine("                task = global::CoreXml.Internal.PipeStreamingHelper.FlushFinalTask(destination, cancellationToken);");
                b.AppendLine("                return true;");
                b.AppendLine("            }");
                b.AppendLine("        } catch (global::System.Exception __ex) {");
                b.AppendLine("            task = global::System.Threading.Tasks.Task.FromException(__ex);");
                b.AppendLine("            return true;");
                b.AppendLine("        }");
                b.AppendLine("    }");
            }
            b.AppendLine("    task = null;");
            b.AppendLine("    return false;");
            b.AppendLine("}");
        }
    }

    private static HashSet<int> ComputeDcModelsWithCollectionsOrBytes(
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> fastWriteIndices,
        HashSet<int> writeSet)
    {
        var result = new HashSet<int>();
        foreach (int idx in fastWriteIndices)
        {
            foreach (DcMemberPlan member in plans[idx].Members)
            {
                ITypeSymbol u = UnwrapDcNullable(member.MemberType);
                if (IsByteArray(u) || TryGetDcCollectionItemType(u, out _))
                {
                    result.Add(idx);
                    break;
                }
            }
        }
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (int idx in fastWriteIndices)
            {
                if (result.Contains(idx)) continue;
                foreach (DcMemberPlan member in plans[idx].Members)
                {
                    ITypeSymbol u = UnwrapDcNullable(member.MemberType);
                    if (u is INamedTypeSymbol n && planByType.TryGetValue(n, out int nIdx) && writeSet.Contains(nIdx) && result.Contains(nIdx))
                    {
                        result.Add(idx);
                        changed = true;
                        break;
                    }
                }
            }
        }
        return result;
    }

    private static bool DcPlanHasDeepCollectionsOrBytes(
        DcModelPlan plan,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> modelsWithCollectionsOrBytes)
    {
        foreach (DcMemberPlan member in plan.Members)
        {
            ITypeSymbol u = UnwrapDcNullable(member.MemberType);
            if (u is INamedTypeSymbol n && planByType.TryGetValue(n, out int nIdx) && modelsWithCollectionsOrBytes.Contains(nIdx))
                return true;
            if (TryGetDcCollectionItemType(u, out ITypeSymbol? itemType))
            {
                ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
                if (IsByteArray(itemActual))
                    return true;
                if (itemActual is INamedTypeSymbol ni && planByType.TryGetValue(ni, out int niIdx) && modelsWithCollectionsOrBytes.Contains(niIdx))
                    return true;
            }
        }
        return false;
    }

    private static void EmitDcPipeSmallBudgetCheck(StringBuilder b, int modelIdx, DcModelPlan plan, string valueExpr)
    {
        bool needsCheck = false;
        foreach (DcMemberPlan member in plan.Members)
        {
            ITypeSymbol u = UnwrapDcNullable(member.MemberType);
            if (u.SpecialType == SpecialType.System_String || IsByteArray(u) || TryGetDcCollectionItemType(u, out _))
            {
                needsCheck = true;
                break;
            }
        }
        if (!needsCheck) return;
        b.Append("        var __pv = ").Append(valueExpr).AppendLine(";");
        for (int m = 0; m < plan.Members.Count; m++)
        {
            DcMemberPlan member = plan.Members[m];
            ITypeSymbol u = UnwrapDcNullable(member.MemberType);
            string getExpr = BuildDcMemberGetExpr(modelIdx, m, plan, member, "__pv");
            if (u.SpecialType == SpecialType.System_String)
            {
                b.Append("        if (").Append(getExpr).AppendLine(" is { Length: > 2048 }) { task = null; return false; }");
            }
            else if (IsByteArray(u))
            {
                b.Append("        if (").Append(getExpr).AppendLine(" is { Length: > 2048 }) { task = null; return false; }");
            }
            else if (TryGetDcCollectionItemType(u, out _))
            {
                b.Append("        if (").Append(getExpr).AppendLine(" is global::System.Collections.ICollection { Count: > 32 } or (not null and not global::System.Collections.ICollection)) { task = null; return false; }");
            }
        }
    }

    private static void EmitDcWriteModelMethod(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        int modelIdx,
        DcModelPlan plan,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> writeSet,
        bool supportIndentation,
        bool supportsUtf8Literals)
    {
        string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        b.Append("private bool __xmlDcWrite_").Append(modelIdx).Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(full)
            .Append(" o").Append(supportIndentation ? ", int depth" : "").AppendLine(", string parentNs) {");
        if (supportIndentation)
            b.AppendLine("    bool __wrote = false;");

        for (int m = 0; m < plan.Members.Count; m++)
        {
            DcMemberPlan member = plan.Members[m];
            string getExpr = BuildDcMemberGetExpr(modelIdx, m, plan, member, "o");
            string local = "__m" + m.ToString(CultureInfo.InvariantCulture);
            string xmlName = member.WireName;
            string childNs = member.NamespaceUri;
            string nsCond = "!string.Equals(parentNs, " + Literal(childNs) + ", global::System.StringComparison.Ordinal)";
            string nsAttrLiteral = " xmlns=\"" + EscapeXmlAttribute(childNs) + "\"";
            ITypeSymbol unwrapped = UnwrapDcNullable(member.MemberType);
            bool isNullableVal = member.MemberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
            bool canBeNull = !member.MemberType.IsValueType || isNullableVal;
            bool emitDefault = member.EmitDefaultValue || member.IsRequired;

            b.Append("    var ").Append(local).Append(" = ").Append(getExpr).AppendLine(";");

            if (unwrapped is INamedTypeSymbol namedScalar && IsDcFastScalar(namedScalar))
            {
                if (namedScalar.SpecialType == SpecialType.System_String)
                {
                    b.Append("    if (").Append(local).AppendLine(" is null) {");
                    if (emitDefault)
                        EmitDcNilElement(b, xmlName, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ");
                    b.Append("    } else if (").Append(local).AppendLine(".Length == 0) {");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append("); if (").Append(nsCond)
                        .Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); sb.Write(")
                        .Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    b.AppendLine("    } else {");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append("); if (").Append(nsCond)
                        .Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).AppendLine("); sb.WriteByte((byte)'>');");
                    b.Append("        __xmlDcAppendEscaped(ref sb, ").Append(local).AppendLine(");");
                    b.Append("        sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    b.AppendLine("    }");
                }
                else if (isNullableVal)
                {
                    b.Append("    if (!").Append(local).AppendLine(".HasValue) {");
                    if (emitDefault)
                        EmitDcNilElement(b, xmlName, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ");
                    b.AppendLine("    } else {");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append("); if (").Append(nsCond)
                        .Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).AppendLine("); sb.WriteByte((byte)'>');");
                    b.Append("        ");
                    EmitWriteScalarValue(b, coreAssembly, member.MemberType, local, supportsUtf8Literals);
                    b.AppendLine();
                    b.Append("        sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    b.AppendLine("    }");
                }
                else
                {
                    if (!emitDefault)
                        b.Append("    if (").Append(NonDefaultCondition(local, namedScalar)).AppendLine(") {");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append("); if (").Append(nsCond)
                        .Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).AppendLine("); sb.WriteByte((byte)'>');");
                    b.Append("        ");
                    EmitWriteScalarValue(b, coreAssembly, member.MemberType, local, supportsUtf8Literals);
                    b.AppendLine();
                    b.Append("        sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    if (!emitDefault)
                        b.AppendLine("    }");
                }
            }
            else if (IsByteArray(unwrapped))
            {
                b.Append("    if (").Append(local).AppendLine(" is null) {");
                if (emitDefault)
                    EmitDcNilElement(b, xmlName, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ");
                b.Append("    } else if (").Append(local).AppendLine(".Length == 0) {");
                if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append("); if (").Append(nsCond)
                    .Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); sb.Write(")
                    .Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
                if (supportIndentation) b.AppendLine("        __wrote = true;");
                b.AppendLine("    } else {");
                if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append("); if (").Append(nsCond)
                    .Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).AppendLine("); sb.WriteByte((byte)'>');");
                b.Append("        sb.WriteBase64(").Append(local).AppendLine(");");
                b.Append("        sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
                if (supportIndentation) b.AppendLine("        __wrote = true;");
                b.AppendLine("    }");
            }
            else if (unwrapped is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nestedIdx) && writeSet.Contains(nestedIdx))
            {
                string nestedFqn = nested.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                b.Append("    if (").Append(local).AppendLine(" is null) {");
                if (emitDefault)
                    EmitDcNilElement(b, xmlName, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ");
                b.AppendLine("    } else {");
                b.Append("        if (((global::System.Object)").Append(local).Append(").GetType() != typeof(").Append(nestedFqn).AppendLine(")) return false;");
                if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append("); if (").Append(nsCond)
                    .Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("        int __te = sb.Length;");
                b.AppendLine("        sb.WriteByte((byte)'>');");
                b.Append("        if (!__xmlDcWrite_").Append(nestedIdx).Append("(ref sb, ").Append(local)
                    .Append(supportIndentation ? ", depth + 1" : "").Append(", ").Append(Literal(childNs)).AppendLine(")) return false;");
                b.Append("        if (sb.Length > __te + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
                b.Append("        else { sb.Length = __te; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                if (supportIndentation) b.AppendLine("        __wrote = true;");
                b.AppendLine("    }");
            }
            else if (TryGetDcCollectionItemType(unwrapped, out ITypeSymbol? itemType) && member.CollectionItemName is { } itemName)
            {
                string itemNs = member.CollectionItemNamespace ?? string.Empty;
                bool emitItemNs = !string.Equals(itemNs, childNs, StringComparison.Ordinal);
                string itemNsAttr = emitItemNs ? " xmlns=\"" + EscapeXmlAttribute(itemNs) + "\"" : "";
                ITypeSymbol itemUnwrapped = UnwrapDcNullable(itemType!);
                bool itemNullableVal = itemType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };

                b.Append("    if (").Append(local).AppendLine(" is null) {");
                if (emitDefault)
                    EmitDcNilElement(b, xmlName, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ");
                b.AppendLine("    } else {");
                if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append("); if (").Append(nsCond)
                    .Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("        int __tec = sb.Length;");
                b.AppendLine("        sb.WriteByte((byte)'>');");
                if (supportIndentation) b.AppendLine("        bool __iw = false;");
                bool isDirectEnumerable = TryGetDcFastReadCollection(unwrapped, out _, out _);
                string foreachExpr = isDirectEnumerable
                    ? local
                    : $"(global::System.Collections.Generic.IEnumerable<{itemType!.ToDisplayString(NullableFullyQualifiedFormat)}>){local}";
                b.Append("        foreach (var __it in ").Append(foreachExpr).AppendLine(") {");
                if (supportIndentation) b.AppendLine("            if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 2);");

                if (itemUnwrapped is INamedTypeSymbol itemScalar && IsDcFastScalar(itemScalar))
                {
                    if (itemScalar.SpecialType == SpecialType.System_String)
                    {
                        b.Append("            if (__it is null) sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />", supportsUtf8Literals)).AppendLine(");");
                        b.Append("            else if (__it.Length == 0) sb.Write(").Append(Utf8BytesExpr("<" + itemName + itemNsAttr + " />", supportsUtf8Literals)).AppendLine(");");
                        b.Append("            else { sb.Write(").Append(Utf8BytesExpr("<" + itemName + itemNsAttr + ">", supportsUtf8Literals)).Append("); __xmlDcAppendEscaped(ref sb, __it); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).AppendLine("); }");
                    }
                    else if (itemNullableVal)
                    {
                        b.Append("            if (!__it.HasValue) sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />", supportsUtf8Literals)).AppendLine(");");
                        b.Append("            else { sb.Write(").Append(Utf8BytesExpr("<" + itemName + itemNsAttr + ">", supportsUtf8Literals)).Append("); ");
                        EmitWriteScalarValue(b, coreAssembly, itemType!, "__it", supportsUtf8Literals);
                        b.Append(" sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).AppendLine("); }");
                    }
                    else
                    {
                        b.Append("            sb.Write(").Append(Utf8BytesExpr("<" + itemName + itemNsAttr + ">", supportsUtf8Literals)).Append("); ");
                        EmitWriteScalarValue(b, coreAssembly, itemType!, "__it", supportsUtf8Literals);
                        b.Append(" sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).AppendLine(");");
                    }
                }
                else if (IsByteArray(itemUnwrapped))
                {
                    b.Append("            if (__it is null) sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />", supportsUtf8Literals)).AppendLine(");");
                    b.Append("            else if (__it.Length == 0) sb.Write(").Append(Utf8BytesExpr("<" + itemName + itemNsAttr + " />", supportsUtf8Literals)).AppendLine(");");
                    b.Append("            else { sb.Write(").Append(Utf8BytesExpr("<" + itemName + itemNsAttr + ">", supportsUtf8Literals)).Append("); sb.WriteBase64(__it); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).AppendLine("); }");
                }
                else if (itemUnwrapped is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int itemNestedIdx) && writeSet.Contains(itemNestedIdx))
                {
                    string itemFqn = itemNested.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    b.Append("            if (__it is null) sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />", supportsUtf8Literals)).AppendLine(");");
                    b.AppendLine("            else {");
                    b.Append("                if (((global::System.Object)__it).GetType() != typeof(").Append(itemFqn).AppendLine(")) return false;");
                    b.Append("                sb.Write(").Append(Utf8BytesExpr("<" + itemName + itemNsAttr, supportsUtf8Literals)).AppendLine(");");
                    b.AppendLine("                int __tei = sb.Length;");
                    b.AppendLine("                sb.WriteByte((byte)'>');");
                    b.Append("                if (!__xmlDcWrite_").Append(itemNestedIdx).Append("(ref sb, __it")
                        .Append(supportIndentation ? ", depth + 2" : "").Append(", ").Append(Literal(itemNs)).AppendLine(")) return false;");
                    b.Append("                if (sb.Length > __tei + 1) sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).AppendLine(");");
                    b.Append("                else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                    b.AppendLine("            }");
                }

                if (supportIndentation) b.AppendLine("            __iw = true;");
                b.AppendLine("        }");
                if (supportIndentation) b.AppendLine("        if (Options.WriteIndented && __iw) __xmlDcAppendLayout(ref sb, depth + 1);");
                b.Append("        if (sb.Length > __tec + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
                b.Append("        else { sb.Length = __tec; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                if (supportIndentation) b.AppendLine("        __wrote = true;");
                b.AppendLine("    }");
            }
            else if (canBeNull)
            {
                // Unreachable due to eligibility filter
            }
        }

        if (supportIndentation)
            b.AppendLine("    if (Options.WriteIndented && __wrote) __xmlDcAppendLayout(ref sb, depth);");
        b.AppendLine("    return true;");
        b.AppendLine("}");
    }

    private static void EmitDcNilElement(StringBuilder b, string xmlName, string nsCond, string nsAttrLiteral, bool supportIndentation, bool supportsUtf8Literals, string indent)
    {
        if (supportIndentation)
            b.Append(indent).AppendLine("if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
        b.Append(indent).Append("sb.Write(").Append(Utf8BytesExpr("<" + xmlName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals))
            .Append("); if (").Append(nsCond).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals))
            .Append("); sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
        if (supportIndentation)
            b.Append(indent).AppendLine("__wrote = true;");
    }

    private static void EmitDcFastReadSection(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> fastReadIndices,
        string editionCheck,
        bool supportsUtf8Literals,
        bool canSkipElement,
        bool canConsumeNilBody,
        bool canFastScalars,
        bool canPendingBuffer)
    {
        var readSet = new HashSet<int>(fastReadIndices);
        var structModels = ComputeDcStructPendingModels(plans, planByType, fastReadIndices, readSet, canPendingBuffer);
        var hasBuffers = ComputeDcModelsWithBuffers(plans, planByType, fastReadIndices, readSet, structModels, canPendingBuffer);
        var structCollectionItems = ComputeDcStructCollectionItemModels(plans, planByType, fastReadIndices, structModels);

        foreach (int idx in fastReadIndices)
        {
            EmitDcPendingType(b, idx, plans[idx], planByType, readSet, structModels, hasBuffers, structCollectionItems, canPendingBuffer);
            EmitDcReadMethod(b, coreAssembly, idx, plans, planByType, readSet, structModels, hasBuffers, supportsUtf8Literals, canSkipElement, canConsumeNilBody, canFastScalars, canPendingBuffer);
            EmitDcMaterializeMethod(b, idx, plans[idx], planByType, readSet, structModels, canPendingBuffer);
        }

        if (CanEmitSupportsFastDeserialize(coreAssembly))
            b.AppendLine("protected override bool SupportsFastDeserialize() => true;");

        b.AppendLine("public override bool TryDeserialize(global::System.Type type, global::System.ReadOnlySpan<byte> xml, out object? value) {");
        b.Append("    if (").Append(editionCheck)
            .Append("Options.XmlVersion != global::CoreXml.XmlVersion.Xml10 || ")
            .Append("(Options.ReferenceHandler is not null && !object.ReferenceEquals(Options.ReferenceHandler, global::CoreXml.Serialization.XmlReferenceHandler.PreserveDataContractIsReference)) || ")
            .Append("Options.XopResolver is not null || ")
            .Append("Options.AllowDtd || ")
            .Append("Options.ApplyDefaultValuesOnRead || ")
            .Append("Options.UseCollectionPropertyNameAsItemName || ")
            .Append("Options.TypeDiscriminatorAttribute is not null || ")
            .Append("Options.PropertyNameCaseInsensitive || ")
            .Append("Options.RespectRequiredConstructorParameters || ")
            .Append("Options.RespectNullableAnnotations || ")
            .Append("Options.UnmappedMemberHandling != default || ")
            .Append("Options.MaxDepth != 64 || ")
            .Append("xml.Length > Options.MaxCharactersInDocument || ")
            .AppendLine("!__xmlDcAreConvertersSafe(Options.Converters)) { value = null; return false; }");

        foreach (int idx in fastReadIndices)
        {
            DcModelPlan plan = plans[idx];
            string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            bool isStruct = structModels.Contains(idx);
            bool needsDispose = hasBuffers.Contains(idx);
            bool hasRequired = plan.Members.Exists(m => m.IsRequired);

            b.Append("    if (type == typeof(").Append(full).AppendLine(")) {");
            b.AppendLine("        var r = new global::CoreXml.Internal.FastXmlReader(xml);");
            b.AppendLine("        var __root = r.SkipRootOpenTag();");
            b.Append("        if (!r.TryResolveElementTag(__root, out var __rootLocal, out var __rootNs) || !")
                .Append(TagEqualsExpr("__rootLocal", plan.WireName, supportsUtf8Literals))
                .Append(" || r.IsNilElement() || r.StructuralError || r.HasAttributes || ")
                .Append(plan.NamespaceUri.Length == 0
                    ? "__rootNs != null"
                    : "!string.Equals(__rootNs, " + Literal(plan.NamespaceUri) + ", global::System.StringComparison.Ordinal)")
                .AppendLine(") { value = null; return false; }");

            if (!hasRequired)
            {
                b.Append("        if (r.IsSelfClosing) { if (!r.AtDocumentEnd()) { value = null; return false; } value = ")
                    .Append(BuildDcCreateInstanceExpr(idx, plan)).AppendLine("; return true; }");
            }
            else
            {
                b.AppendLine("        if (r.IsSelfClosing) { value = null; return false; }");
            }

            if (isStruct)
            {
                if (needsDispose)
                {
                    b.Append("        __xmlDcPending_").Append(idx).AppendLine(" __p = default;");
                    b.AppendLine("        try {");
                    b.Append("            if (!__xmlDcRead_").Append(idx).AppendLine("(ref r, out __p, 1)) { value = null; return false; }");
                    b.AppendLine("            if (!r.AtDocumentEnd()) { value = null; return false; }");
                    b.Append("            value = __xmlDcMat_").Append(idx).AppendLine("(in __p);");
                    b.AppendLine("            return true;");
                    b.AppendLine("        } finally { __p.Dispose(); }");
                }
                else
                {
                    b.Append("        if (!__xmlDcRead_").Append(idx).AppendLine("(ref r, out var __p, 1)) { value = null; return false; }");
                    b.AppendLine("        if (!r.AtDocumentEnd()) { value = null; return false; }");
                    b.Append("        value = __xmlDcMat_").Append(idx).AppendLine("(in __p);");
                    b.AppendLine("        return true;");
                }
            }
            else
            {
                b.Append("        var __p = __xmlDcRead_").Append(idx).AppendLine("(ref r, 1);");
                b.AppendLine("        if (__p is null) { value = null; return false; }");
                if (needsDispose)
                {
                    b.AppendLine("        try {");
                    b.AppendLine("            if (!r.AtDocumentEnd()) { value = null; return false; }");
                    b.Append("            value = __xmlDcMat_").Append(idx).AppendLine("(__p);");
                    b.AppendLine("            return true;");
                    b.AppendLine("        } finally { __p.Dispose(); }");
                }
                else
                {
                    b.AppendLine("        if (!r.AtDocumentEnd()) { value = null; return false; }");
                    b.Append("        value = __xmlDcMat_").Append(idx).AppendLine("(__p);");
                    b.AppendLine("        return true;");
                }
            }
            b.AppendLine("    }");
        }

        b.AppendLine("    value = null;");
        b.AppendLine("    return false;");
        b.AppendLine("}");
    }

    private static HashSet<int> ComputeDcStructPendingModels(
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> fastReadIndices,
        HashSet<int> readSet,
        bool canPendingBuffer)
    {
        var structModels = new HashSet<int>();
        foreach (int idx in fastReadIndices)
        {
            if (plans[idx].Members.Count > 16) continue;
            if (!CanDcReachSelfInStructLayout(plans, planByType, idx, readSet, canPendingBuffer))
                structModels.Add(idx);
        }
        return structModels;
    }

    private static bool CanDcReachSelfInStructLayout(
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        int startIdx,
        HashSet<int> readSet,
        bool canPendingBuffer)
    {
        var visited = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(startIdx);
        while (stack.Count > 0)
        {
            int cur = stack.Pop();
            foreach (DcMemberPlan member in plans[cur].Members)
            {
                ITypeSymbol t = UnwrapDcNullable(member.MemberType);
                if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx))
                {
                    if (nIdx == startIdx) return true;
                    if (visited.Add(nIdx)) stack.Push(nIdx);
                }
                else if (canPendingBuffer && TryGetDcFastReadCollection(t, out ITypeSymbol? itemType, out _))
                {
                    ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
                    if (itemActual is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int niIdx) && readSet.Contains(niIdx))
                    {
                        if (niIdx == startIdx) return true;
                        if (visited.Add(niIdx)) stack.Push(niIdx);
                    }
                }
            }
        }
        return false;
    }

    private static HashSet<int> ComputeDcModelsWithBuffers(
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> fastReadIndices,
        HashSet<int> readSet,
        HashSet<int> structModels,
        bool canPendingBuffer)
    {
        var hasBuffers = new HashSet<int>();
        if (!canPendingBuffer) return hasBuffers;
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (int idx in fastReadIndices)
            {
                if (hasBuffers.Contains(idx)) continue;
                foreach (DcMemberPlan member in plans[idx].Members)
                {
                    ITypeSymbol t = UnwrapDcNullable(member.MemberType);
                    if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx) && hasBuffers.Contains(nIdx))
                    {
                        hasBuffers.Add(idx);
                        changed = true;
                        break;
                    }
                    if (TryGetDcFastReadCollection(t, out ITypeSymbol? itemType, out _))
                    {
                        ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
                        if (itemActual is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int niIdx) &&
                            readSet.Contains(niIdx) && (structModels.Contains(niIdx) || hasBuffers.Contains(niIdx)))
                        {
                            hasBuffers.Add(idx);
                            changed = true;
                            break;
                        }
                    }
                }
            }
        }
        return hasBuffers;
    }

    private static bool DcUsesPendingBuffer(ITypeSymbol memberType, Dictionary<INamedTypeSymbol, int> planByType, HashSet<int> structModels, bool canPendingBuffer, out int itemModelIdx)
    {
        itemModelIdx = -1;
        if (!canPendingBuffer) return false;
        if (TryGetDcFastReadCollection(UnwrapDcNullable(memberType), out ITypeSymbol? itemType, out _))
        {
            ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
            if (itemActual is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int niIdx) && structModels.Contains(niIdx))
            {
                itemModelIdx = niIdx;
                return true;
            }
        }
        return false;
    }

    private static string DcCollectionItemPendingDisplay(ITypeSymbol itemType, Dictionary<INamedTypeSymbol, int> planByType, HashSet<int> readSet, HashSet<int> structModels, bool preserveNullable)
    {
        ITypeSymbol itemActual = UnwrapDcNullable(itemType);
        if (itemActual is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx))
            return structModels.Contains(nIdx)
                ? string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{nIdx}")
                : string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{nIdx}?");
        return itemType.ToDisplayString(preserveNullable ? NullableFullyQualifiedFormat : SymbolDisplayFormat.FullyQualifiedFormat);
    }

    private static HashSet<int> ComputeDcStructCollectionItemModels(
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> fastReadIndices,
        HashSet<int> structModels)
    {
        var result = new HashSet<int>();
        foreach (int idx in fastReadIndices)
        {
            foreach (DcMemberPlan member in plans[idx].Members)
            {
                if (TryGetDcFastReadCollection(UnwrapDcNullable(member.MemberType), out ITypeSymbol? itemType, out _) &&
                    UnwrapDcNullable(itemType!) is INamedTypeSymbol itemNested &&
                    planByType.TryGetValue(itemNested, out int niIdx) &&
                    structModels.Contains(niIdx))
                {
                    result.Add(niIdx);
                }
            }
        }
        return result;
    }

    private static void EmitDcPendingType(
        StringBuilder b,
        int modelIdx,
        DcModelPlan plan,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> readSet,
        HashSet<int> structModels,
        HashSet<int> hasBuffers,
        HashSet<int> structCollectionItems,
        bool canPendingBuffer)
    {
        bool isStruct = structModels.Contains(modelIdx);
        bool needsDispose = hasBuffers.Contains(modelIdx);
        b.Append(isStruct ? "private struct __xmlDcPending_" : "private sealed class __xmlDcPending_").Append(modelIdx).AppendLine(" {");
        if (isStruct && structCollectionItems.Contains(modelIdx))
            b.AppendLine("    public bool __IsNull;");

        for (int m = 0; m < plan.Members.Count; m++)
        {
            DcMemberPlan member = plan.Members[m];
            ITypeSymbol t = UnwrapDcNullable(member.MemberType);
            string fieldType;
            bool needNullFlag = false;
            if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx))
            {
                fieldType = structModels.Contains(nIdx)
                    ? string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{nIdx}")
                    : string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{nIdx}?");
                needNullFlag = structModels.Contains(nIdx);
            }
            else if (DcUsesPendingBuffer(member.MemberType, planByType, structModels, canPendingBuffer, out int itemIdx))
            {
                fieldType = string.Create(CultureInfo.InvariantCulture, $"global::CoreXml.Internal.PendingBuffer<__xmlDcPending_{itemIdx}>");
                needNullFlag = true;
            }
            else if (TryGetDcFastReadCollection(t, out ITypeSymbol? itemType, out _))
            {
                fieldType = "global::System.Collections.Generic.List<" + DcCollectionItemPendingDisplay(itemType!, planByType, readSet, structModels, member.SetterIsPublic) + ">?";
            }
            else
            {
                fieldType = member.MemberType.ToDisplayString(NullableFullyQualifiedFormat);
                if (!member.MemberType.IsValueType && !fieldType.EndsWith('?'))
                    fieldType += "?";
            }

            b.Append("    public ").Append(fieldType).Append(" B").Append(m).AppendLine(";");
            b.Append("    public bool B").Append(m).AppendLine("Seen;");
            if (needNullFlag)
                b.Append("    public bool B").Append(m).AppendLine("Null;");
        }

        if (plan.Members.Count <= 16)
        {
            b.AppendLine("    public ulong Ord;");
            b.AppendLine("    public int OrdN;");
        }
        else
        {
            b.Append("    public int[] Ord = new int[").Append(plan.Members.Count).AppendLine("];");
            b.AppendLine("    public int OrdN;");
        }

        if (needsDispose)
        {
            b.AppendLine("    public void Dispose() {");
            for (int m = 0; m < plan.Members.Count; m++)
            {
                DcMemberPlan member = plan.Members[m];
                ITypeSymbol t = UnwrapDcNullable(member.MemberType);
                if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx) && hasBuffers.Contains(nIdx))
                {
                    if (structModels.Contains(nIdx))
                        b.Append("        B").Append(m).AppendLine(".Dispose();");
                    else
                        b.Append("        B").Append(m).AppendLine("?.Dispose();");
                }
                else if (DcUsesPendingBuffer(member.MemberType, planByType, structModels, canPendingBuffer, out int itemIdx))
                {
                    if (hasBuffers.Contains(itemIdx))
                        b.Append("        { var __sp = B").Append(m).Append(".MutableSpan; for (int __j = 0; __j < __sp.Length; __j++) __sp[__j].Dispose(); }").AppendLine();
                    b.Append("        B").Append(m).AppendLine(".Dispose();");
                }
                else if (TryGetDcFastReadCollection(t, out ITypeSymbol? itemType, out _) &&
                         UnwrapDcNullable(itemType!) is INamedTypeSymbol itemNested &&
                         planByType.TryGetValue(itemNested, out int niIdx) && readSet.Contains(niIdx) && hasBuffers.Contains(niIdx))
                {
                    b.Append("        if (B").Append(m).Append(" is not null) { for (int __j = 0; __j < B").Append(m).Append(".Count; __j++) B")
                        .Append(m).AppendLine("[__j]?.Dispose(); }");
                }
            }
            b.AppendLine("    }");
        }

        b.AppendLine("}");
    }

    private static void EmitDcReadMethod(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        int modelIdx,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> readSet,
        HashSet<int> structModels,
        HashSet<int> hasBuffers,
        bool supportsUtf8Literals,
        bool canSkipElement,
        bool canConsumeNilBody,
        bool canFastScalars,
        bool canPendingBuffer)
    {
        DcModelPlan plan = plans[modelIdx];
        bool isStruct = structModels.Contains(modelIdx);
        bool needsDispose = hasBuffers.Contains(modelIdx);
        bool packedOrd = plan.Members.Count <= 16;
        string pending = string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{modelIdx}");
        string failStmt = needsDispose ? "goto __fail;" : (isStruct ? "return false;" : "return null;");

        if (isStruct)
        {
            b.Append("private static bool __xmlDcRead_").Append(modelIdx).Append("(ref global::CoreXml.Internal.FastXmlReader r, out ").Append(pending).AppendLine(" p, int __depth) {");
            b.AppendLine("    p = default;");
            b.Append("    if (__depth >= 64 || r.StructuralError) ").AppendLine(failStmt);
        }
        else
        {
            b.Append("private static ").Append(pending).Append("? __xmlDcRead_").Append(modelIdx).AppendLine("(ref global::CoreXml.Internal.FastXmlReader r, int __depth) {");
            if (!needsDispose)
                b.AppendLine("    if (__depth >= 64 || r.StructuralError) return null;");
            b.Append("    var p = new ").Append(pending).AppendLine("();");
            if (needsDispose)
            {
                b.AppendLine("    try {");
                b.AppendLine("    if (__depth >= 64 || r.StructuralError) goto __fail;");
            }
        }

        b.AppendLine("    while (true) {");
        b.AppendLine("        if (!r.NextTag(out var __tag)) {");
        b.Append("            if (__tag.Length == 0 || r.StructuralError) ").AppendLine(failStmt);
        for (int m = 0; m < plan.Members.Count; m++)
        {
            if (plan.Members[m].IsRequired)
                b.Append("            if (!p.B").Append(m).Append("Seen) ").AppendLine(failStmt);
        }
        b.Append("            return ").AppendLine(isStruct ? "true;" : "p;");
        b.AppendLine("        }");
        b.Append("        if (!r.TryResolveElementTag(__tag, out var __local, out var __ns)) ").AppendLine(failStmt);

        for (int m = 0; m < plan.Members.Count; m++)
        {
            DcMemberPlan member = plan.Members[m];
            string bufVar = string.Create(CultureInfo.InvariantCulture, $"p.B{m}");
            string ordPush = packedOrd
                ? string.Create(CultureInfo.InvariantCulture, $"p.Ord |= ((ulong){m} << (p.OrdN * 4)); p.OrdN++;")
                : string.Create(CultureInfo.InvariantCulture, $"p.Ord[p.OrdN] = {m}; p.OrdN++;");
            string nsCheck = member.NamespaceUri.Length == 0
                ? " && __ns is null"
                : " && string.Equals(__ns, " + Literal(member.NamespaceUri) + ", global::System.StringComparison.Ordinal)";

            ITypeSymbol t = UnwrapDcNullable(member.MemberType);
            bool isNullableVal = member.MemberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
            bool canBeNull = !member.MemberType.IsValueType || isNullableVal;
            bool isNestedModel = t is INamedTypeSymbol nestedSym && planByType.TryGetValue(nestedSym, out int nIdx) && readSet.Contains(nIdx);
            int nestedModelIdx = isNestedModel ? planByType[(INamedTypeSymbol)t] : -1;
            bool isNestedStruct = isNestedModel && structModels.Contains(nestedModelIdx);
            bool isBufField = DcUsesPendingBuffer(member.MemberType, planByType, structModels, canPendingBuffer, out int bufItemIdx);

            b.Append("        if (").Append(TagEqualsExpr("__local", member.WireName, supportsUtf8Literals)).Append(nsCheck).AppendLine(") {");

            if (canBeNull)
            {
                b.AppendLine("            if (r.IsNilElement()) {");
                b.Append(canConsumeNilBody ? "                if (!r.TryConsumeNilElementBody()) " : "                if (!r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
                b.Append("                if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);
                if (isNestedStruct || isBufField)
                    b.Append("                ").Append(bufVar).AppendLine("Null = true;");
                else
                    b.Append("                ").Append(bufVar).AppendLine(" = null;");
                b.Append("                ").AppendLine(ordPush);
                b.Append("                ").Append(bufVar).AppendLine("Seen = true;");
                b.AppendLine("                continue;");
                b.AppendLine("            }");
            }

            if (t.SpecialType == SpecialType.System_String)
            {
                b.AppendLine("            if (!r.HasAttributes && r.IsSelfClosing) {");
                b.Append("                if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);
                b.Append("                ").Append(bufVar).AppendLine(" = string.Empty;");
                b.Append("                ").AppendLine(ordPush);
                b.Append("                ").Append(bufVar).AppendLine("Seen = true;");
                b.AppendLine("                continue;");
                b.AppendLine("            }");
            }
            else if (IsByteArray(t))
            {
                b.AppendLine("            if (!r.HasAttributes && r.IsSelfClosing) {");
                b.Append("                if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);
                b.Append("                ").Append(bufVar).AppendLine(" = global::System.Array.Empty<byte>();");
                b.Append("                ").AppendLine(ordPush);
                b.Append("                ").Append(bufVar).AppendLine("Seen = true;");
                b.AppendLine("                continue;");
                b.AppendLine("            }");
            }
            else if (isNestedModel && !plans[nestedModelIdx].Members.Exists(cm => cm.IsRequired))
            {
                b.AppendLine("            if (!r.HasAttributes && r.IsSelfClosing) {");
                b.Append("                if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);
                if (isNestedStruct)
                    b.Append("                ").Append(bufVar).AppendLine(" = default;");
                else
                    b.Append("                ").Append(bufVar).Append(" = new __xmlDcPending_").Append(nestedModelIdx).AppendLine("();");
                b.Append("                ").AppendLine(ordPush);
                b.Append("                ").Append(bufVar).AppendLine("Seen = true;");
                b.AppendLine("                continue;");
                b.AppendLine("            }");
            }
            else if (TryGetDcFastReadCollection(t, out ITypeSymbol? emptyColItem, out _))
            {
                b.AppendLine("            if (!r.HasAttributes && r.IsSelfClosing) {");
                b.Append("                if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);
                if (isBufField)
                    b.Append("                ").Append(bufVar).AppendLine(" = default;");
                else
                    b.Append("                ").Append(bufVar).Append(" = new global::System.Collections.Generic.List<")
                        .Append(DcCollectionItemPendingDisplay(emptyColItem!, planByType, readSet, structModels, member.SetterIsPublic)).AppendLine(">();");
                b.Append("                ").AppendLine(ordPush);
                b.Append("                ").Append(bufVar).AppendLine("Seen = true;");
                b.AppendLine("                continue;");
                b.AppendLine("            }");
            }

            b.Append("            if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
            b.Append("            if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);

            if (t is INamedTypeSymbol namedScalar && IsDcFastScalar(namedScalar))
            {
                string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, member.MemberType) : null;
                if (fastRead is not null)
                {
                    b.Append("            if (!r.").Append(fastRead).Append("(out var __sv)) ").AppendLine(failStmt);
                    b.Append("            ").Append(bufVar).AppendLine(" = __sv;");
                }
                else
                {
                    b.AppendLine("            var __txt = r.ReadText();");
                    b.Append("            if (r.StructuralError) ").AppendLine(failStmt);
                    b.Append("            ").Append(bufVar).Append(" = ").Append(EmitScalarParse(coreAssembly, member.MemberType, "__txt")).AppendLine(";");
                }
            }
            else if (IsByteArray(t))
            {
                b.Append("            if (!r.TryReadBase64(out var __sv)) ").AppendLine(failStmt);
                b.Append("            ").Append(bufVar).AppendLine(" = __sv;");
            }
            else if (isNestedModel)
            {
                if (isNestedStruct)
                {
                    b.Append("            if (!__xmlDcRead_").Append(nestedModelIdx).Append("(ref r, out ").Append(bufVar).Append(", __depth + 1)) ").AppendLine(failStmt);
                }
                else
                {
                    b.Append("            var __nv = __xmlDcRead_").Append(nestedModelIdx).AppendLine("(ref r, __depth + 1);");
                    b.Append("            if (__nv is null) ").AppendLine(failStmt);
                    b.Append("            ").Append(bufVar).AppendLine(" = __nv;");
                }
            }
            else if (TryGetDcFastReadCollection(t, out ITypeSymbol? colItemType, out _) && member.CollectionItemName is { } itemName)
            {
                EmitDcReadCollection(b, coreAssembly, plans, planByType, readSet, structModels, colItemType!, itemName, member.CollectionItemNamespace ?? string.Empty, bufVar, isBufField, bufItemIdx, member.SetterIsPublic, supportsUtf8Literals, canConsumeNilBody, canFastScalars, failStmt);
            }

            b.Append("            ").AppendLine(ordPush);
            b.Append("            ").Append(bufVar).AppendLine("Seen = true;");
            b.AppendLine("            continue;");
            b.AppendLine("        }");
        }

        if (canSkipElement)
        {
            b.Append("        if (!r.TrySkipElement(__tag)) ").AppendLine(failStmt);
            b.AppendLine("        continue;");
        }
        else
        {
            b.Append("        ").AppendLine(failStmt);
        }
        b.AppendLine("    }");

        if (needsDispose)
        {
            if (isStruct)
                b.AppendLine("__fail: p.Dispose(); return false;");
            else
            {
                b.AppendLine("__fail: p.Dispose(); return null;");
                b.AppendLine("    } catch { p.Dispose(); throw; }");
            }
        }
        b.AppendLine("}");
    }

    private static void EmitDcReadCollection(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> readSet,
        HashSet<int> structModels,
        ITypeSymbol itemType,
        string itemName,
        string itemNs,
        string bufVar,
        bool isBufField,
        int bufItemIdx,
        bool preserveNullable,
        bool supportsUtf8Literals,
        bool canConsumeNilBody,
        bool canFastScalars,
        string failStmt)
    {
        ITypeSymbol itemUnwrapped = UnwrapDcNullable(itemType);
        bool itemNullableVal = itemType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        bool itemCanBeNull = !itemType.IsValueType || itemNullableVal;

        if (!isBufField)
        {
            string itemDisplay = DcCollectionItemPendingDisplay(itemType, planByType, readSet, structModels, preserveNullable);
            b.Append("            var __list = new global::System.Collections.Generic.List<").Append(itemDisplay).AppendLine(">();");
            b.Append("            ").Append(bufVar).AppendLine(" = __list;");
        }

        b.AppendLine("            while (r.NextTag(out var __it)) {");
        b.Append("                if (__depth >= 63) ").AppendLine(failStmt);
        b.Append("                if (!r.TryResolveElementTag(__it, out var __itLocal, out var __itNs)) ").AppendLine(failStmt);
        string itemNsFail = itemNs.Length == 0
            ? " || __itNs != null"
            : " || !string.Equals(__itNs, " + Literal(itemNs) + ", global::System.StringComparison.Ordinal)";
        b.Append("                if (!").Append(TagEqualsExpr("__itLocal", itemName, supportsUtf8Literals)).Append(itemNsFail).Append(") ").AppendLine(failStmt);

        if (itemCanBeNull)
        {
            b.AppendLine("                if (r.IsNilElement()) {");
            b.Append(canConsumeNilBody ? "                    if (!r.TryConsumeNilElementBody()) " : "                    if (!r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
            if (isBufField)
                b.Append("                    ").Append(bufVar).AppendLine(".AddSlot().__IsNull = true;");
            else if (itemUnwrapped is INamedTypeSymbol nn && planByType.TryGetValue(nn, out int nIdx) && readSet.Contains(nIdx) && structModels.Contains(nIdx))
                b.Append("                    __list.Add(new __xmlDcPending_").Append(nIdx).AppendLine(" { __IsNull = true });");
            else
                b.AppendLine("                    __list.Add(default!);");
            b.AppendLine("                    continue;");
            b.AppendLine("                }");
        }

        if (itemUnwrapped.SpecialType == SpecialType.System_String)
        {
            b.Append("                if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
            b.AppendLine("                if (r.IsSelfClosing) { __list.Add(string.Empty); continue; }");
            b.AppendLine("                var __itTxt = r.ReadText();");
            b.Append("                if (r.StructuralError) ").AppendLine(failStmt);
            b.AppendLine("                __list.Add(__itTxt);");
        }
        else if (IsByteArray(itemUnwrapped))
        {
            b.Append("                if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
            b.AppendLine("                if (r.IsSelfClosing) { __list.Add(global::System.Array.Empty<byte>()); continue; }");
            b.Append("                if (!r.TryReadBase64(out var __ib)) ").AppendLine(failStmt);
            b.AppendLine("                __list.Add(__ib);");
        }
        else if (itemUnwrapped is INamedTypeSymbol itemScalar && IsDcFastScalar(itemScalar))
        {
            b.Append("                if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
            string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, itemType) : null;
            if (fastRead is not null)
            {
                b.Append("                if (!r.").Append(fastRead).Append("(out var __isv)) ").AppendLine(failStmt);
                b.AppendLine("                __list.Add(__isv);");
            }
            else
            {
                b.AppendLine("                var __itTxt = r.ReadText();");
                b.Append("                if (r.StructuralError) ").AppendLine(failStmt);
                b.Append("                __list.Add(").Append(EmitScalarParse(coreAssembly, itemType, "__itTxt")).AppendLine(");");
            }
        }
        else if (itemUnwrapped is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int niIdx) && readSet.Contains(niIdx))
        {
            bool allowEmptyNested = !plans[niIdx].Members.Exists(cm => cm.IsRequired);
            b.Append("                if (r.HasAttributes || r.StructuralError").Append(allowEmptyNested ? "" : " || r.IsSelfClosing").Append(") ").AppendLine(failStmt);
            if (allowEmptyNested)
            {
                if (isBufField)
                    b.Append("                if (r.IsSelfClosing) { ").Append(bufVar).AppendLine(".AddSlot() = default; continue; }");
                else if (structModels.Contains(niIdx))
                    b.AppendLine("                if (r.IsSelfClosing) { __list.Add(default); continue; }");
                else
                    b.Append("                if (r.IsSelfClosing) { __list.Add(new __xmlDcPending_").Append(niIdx).AppendLine("()); continue; }");
            }
            if (isBufField)
            {
                b.Append("                if (!__xmlDcRead_").Append(bufItemIdx).Append("(ref r, out ").Append(bufVar).Append(".AddSlot(), __depth + 2)) ").AppendLine(failStmt);
            }
            else if (structModels.Contains(niIdx))
            {
                b.Append("                if (!__xmlDcRead_").Append(niIdx).Append("(ref r, out var __iv, __depth + 2)) ").AppendLine(failStmt);
                b.AppendLine("                __list.Add(__iv);");
            }
            else
            {
                b.Append("                var __iv = __xmlDcRead_").Append(niIdx).AppendLine("(ref r, __depth + 2);");
                b.Append("                if (__iv is null) ").AppendLine(failStmt);
                b.AppendLine("                __list.Add(__iv);");
            }
        }

        b.AppendLine("            }");
        b.Append("            if (r.StructuralError) ").AppendLine(failStmt);
    }

    private static void EmitDcMaterializeMethod(
        StringBuilder b,
        int modelIdx,
        DcModelPlan plan,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> readSet,
        HashSet<int> structModels,
        bool canPendingBuffer)
    {
        string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        bool isStruct = structModels.Contains(modelIdx);
        bool packedOrd = plan.Members.Count <= 16;

        b.Append("private static ").Append(full).Append(" __xmlDcMat_").Append(modelIdx)
            .Append(isStruct ? "(in __xmlDcPending_" : "(__xmlDcPending_").Append(modelIdx).AppendLine(" p) {");
        b.Append("    var m = ").Append(BuildDcCreateInstanceExpr(modelIdx, plan)).AppendLine(";");

        if (plan.Members.Count > 0)
        {
            b.AppendLine("    for (int __k = 0; __k < p.OrdN; __k++) {");
            b.AppendLine(packedOrd ? "        int __slot = (int)((p.Ord >> (__k * 4)) & 0xFUL);" : "        int __slot = p.Ord[__k];");
            b.AppendLine("        switch (__slot) {");

            for (int m = 0; m < plan.Members.Count; m++)
            {
                DcMemberPlan member = plan.Members[m];
                ITypeSymbol t = UnwrapDcNullable(member.MemberType);
                b.Append("            case ").Append(m).AppendLine(": {");

                if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx))
                {
                    string valExpr = structModels.Contains(nIdx)
                        ? string.Create(CultureInfo.InvariantCulture, $"p.B{m}Null ? null! : __xmlDcMat_{nIdx}(in p.B{m})")
                        : string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : __xmlDcMat_{nIdx}(p.B{m})");
                    b.Append("                if (p.B").Append(m).Append("Seen) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", valExpr));
                }
                else if (DcUsesPendingBuffer(member.MemberType, planByType, structModels, canPendingBuffer, out int itemIdx))
                {
                    TryGetDcFastReadCollection(t, out ITypeSymbol? colItemType, out bool isArray);
                    string itemFqn = colItemType!.ToDisplayString(member.SetterIsPublic ? NullableFullyQualifiedFormat : SymbolDisplayFormat.FullyQualifiedFormat);
                    b.Append("                if (p.B").Append(m).AppendLine("Seen) {");
                    b.Append("                    if (p.B").Append(m).Append("Null) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "null!"));
                    b.AppendLine("                    else {");
                    b.Append("                        var __sp = p.B").Append(m).AppendLine(".Span;");
                    if (isArray)
                    {
                        b.Append("                        var __arr = __sp.Length == 0 ? global::System.Array.Empty<").Append(itemFqn).Append(">() : new ").Append(itemFqn).AppendLine("[__sp.Length];");
                        b.Append("                        for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = __sp[__j].__IsNull ? null! : __xmlDcMat_").Append(itemIdx).AppendLine("(in __sp[__j]);");
                        b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__arr"));
                    }
                    else
                    {
                        b.Append("                        var __items = new global::System.Collections.Generic.List<").Append(itemFqn).AppendLine(">(__sp.Length);");
                        b.Append("                        for (int __j = 0; __j < __sp.Length; __j++) __items.Add(__sp[__j].__IsNull ? null! : __xmlDcMat_").Append(itemIdx).AppendLine("(in __sp[__j]));");
                        b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__items"));
                    }
                    b.AppendLine("                    }");
                    b.AppendLine("                }");
                }
                else if (TryGetDcFastReadCollection(t, out ITypeSymbol? colItemType, out bool isArray))
                {
                    ITypeSymbol itemActual = UnwrapDcNullable(colItemType!);
                    if (itemActual is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int niIdx) && readSet.Contains(niIdx))
                    {
                        string itemFqn = colItemType!.ToDisplayString(member.SetterIsPublic ? NullableFullyQualifiedFormat : SymbolDisplayFormat.FullyQualifiedFormat);
                        bool isStructItem = structModels.Contains(niIdx);
                        b.Append("                if (p.B").Append(m).AppendLine("Seen) {");
                        b.Append("                    if (p.B").Append(m).Append(" is null) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "null!"));
                        b.AppendLine("                    else {");
                        if (isArray)
                        {
                            b.Append("                        var __arr = p.B").Append(m).Append(".Count == 0 ? global::System.Array.Empty<").Append(itemFqn).Append(">() : new ").Append(itemFqn).Append("[p.B").Append(m).AppendLine(".Count];");
                            if (isStructItem)
                                b.Append("                        for (int __j = 0; __j < __arr.Length; __j++) { var __it = p.B").Append(m).Append("[__j]; __arr[__j] = __it.__IsNull ? null! : __xmlDcMat_").Append(niIdx).AppendLine("(in __it); }");
                            else
                                b.Append("                        for (int __j = 0; __j < __arr.Length; __j++) { var __it = p.B").Append(m).Append("[__j]; __arr[__j] = __it is null ? null! : __xmlDcMat_").Append(niIdx).AppendLine("(__it); }");
                            b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__arr"));
                        }
                        else
                        {
                            b.Append("                        var __items = new global::System.Collections.Generic.List<").Append(itemFqn).Append(">(p.B").Append(m).AppendLine(".Count);");
                            if (isStructItem)
                                b.Append("                        for (int __j = 0; __j < p.B").Append(m).Append(".Count; __j++) { var __it = p.B").Append(m).Append("[__j]; __items.Add(__it.__IsNull ? null! : __xmlDcMat_").Append(niIdx).AppendLine("(in __it)); }");
                            else
                                b.Append("                        for (int __j = 0; __j < p.B").Append(m).Append(".Count; __j++) { var __it = p.B").Append(m).Append("[__j]; __items.Add(__it is null ? null! : __xmlDcMat_").Append(niIdx).AppendLine("(__it)); }");
                            b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__items"));
                        }
                        b.AppendLine("                    }");
                        b.AppendLine("                }");
                    }
                    else
                    {
                        string valExpr = isArray
                            ? string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : p.B{m}.ToArray()")
                            : string.Create(CultureInfo.InvariantCulture, $"p.B{m}!");
                        b.Append("                if (p.B").Append(m).Append("Seen) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", valExpr));
                    }
                }
                else
                {
                    string valExpr = !member.MemberType.IsValueType
                        ? string.Create(CultureInfo.InvariantCulture, $"p.B{m}!")
                        : string.Create(CultureInfo.InvariantCulture, $"p.B{m}");
                    b.Append("                if (p.B").Append(m).Append("Seen) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", valExpr));
                }

                b.AppendLine("                break;");
                b.AppendLine("            }");
            }

            b.AppendLine("        }");
            b.AppendLine("    }");
        }

        b.AppendLine("    return m;");
        b.AppendLine("}");
    }
}
