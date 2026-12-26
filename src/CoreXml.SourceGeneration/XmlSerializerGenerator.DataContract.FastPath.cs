using System.Globalization;
using System.Text;
using CoreXml.Internal;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const int MaxDcFastEnumMembers = 256;

    private static readonly System.Buffers.SearchValues<char> s_dcEnumSafeAsciiChars = System.Buffers.SearchValues.Create(
        " !#$%()*+,-./0123456789:;=?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~");

    private enum DcFastCollectionKind
    {
        None = 0,
        Array = 1,
        List = 2,
        HashSet = 3,
        ObjectModelCollection = 4,
        ImmutableArray = 5,
        ReadOnlyCollection = 6,
        FrozenSet = 7,
    }

    private enum DcFastDictionaryKind
    {
        None = 0,
        ExactDictionary = 1,
        DictionaryInterface = 2,
        ReadOnlyDictionaryInterface = 3,
        FrozenDictionary = 4,
        ImmutableDictionary = 5,
    }

    private static bool TryGetDcFastDictionary(
        ITypeSymbol type,
        out DcFastDictionaryKind kind,
        out ITypeSymbol keyType,
        out ITypeSymbol valueType,
        out string entryName)
    {
        kind = DcFastDictionaryKind.None;
        keyType = null!;
        valueType = null!;
        entryName = string.Empty;
        if (type is not INamedTypeSymbol named || !named.IsGenericType || named.TypeArguments.Length != 2)
            return false;
        if (FindAttribute(named, CollectionDcAttrName) is not null)
            return false;
        string orig = named.OriginalDefinition.ToDisplayString();
        kind = orig switch
        {
            "System.Collections.Generic.Dictionary<TKey, TValue>" => DcFastDictionaryKind.ExactDictionary,
            "System.Collections.Generic.IDictionary<TKey, TValue>" => DcFastDictionaryKind.DictionaryInterface,
            "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>" => DcFastDictionaryKind.ReadOnlyDictionaryInterface,
            "System.Collections.Frozen.FrozenDictionary<TKey, TValue>" => DcFastDictionaryKind.FrozenDictionary,
            "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>" => DcFastDictionaryKind.ImmutableDictionary,
            _ => DcFastDictionaryKind.None,
        };
        if (kind == DcFastDictionaryKind.None)
            return false;
        keyType = named.TypeArguments[0];
        valueType = named.TypeArguments[1];
        if (IsNullableValueType(keyType))
            return false;
        entryName = string.Concat("KeyValueOf", GetDcGenericToken(keyType), GetDcGenericToken(valueType));
        return true;
    }

    private static bool IsDcFastDictionaryKeyWriteEligible(
        IAssemblySymbol coreAssembly,
        ITypeSymbol keyType,
        bool extendedWriteScalars,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans)
    {
        if (IsNullableValueType(keyType) || IsByteArray(keyType))
            return false;
        if (keyType is not INamedTypeSymbol named)
            return false;
        if (CoreAssemblyCache.Get(coreAssembly).IsQualifiedNameType(named))
            return false;
        if (dcEnumPlans.ContainsKey(named))
            return true;
        return IsDcFastWriteScalar(coreAssembly, named, extendedWriteScalars);
    }

    private static bool IsDcFastDictionaryKeyReadEligible(
        IAssemblySymbol coreAssembly,
        ITypeSymbol keyType,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans)
    {
        if (IsNullableValueType(keyType) || IsByteArray(keyType))
            return false;
        if (keyType is not INamedTypeSymbol named)
            return false;
        if (CoreAssemblyCache.Get(coreAssembly).IsQualifiedNameType(named))
            return false;
        if (dcEnumPlans.ContainsKey(named))
            return true;
        return IsDcFastReadScalar(coreAssembly, named);
    }

    private sealed class DcFastEnumMember
    {
        public string WireName { get; }
        public ulong RawBits { get; }
        public bool IsPrimaryValue { get; }
        public bool IsPrimaryName { get; }
        public bool IsSafeAscii { get; }

        public DcFastEnumMember(string wireName, ulong rawBits, bool isPrimaryValue, bool isPrimaryName, bool isSafeAscii)
        {
            WireName = wireName;
            RawBits = rawBits;
            IsPrimaryValue = isPrimaryValue;
            IsPrimaryName = isPrimaryName;
            IsSafeAscii = isSafeAscii;
        }
    }

    private sealed class DcFastEnumPlan
    {
        public int EnumIndex { get; }
        public INamedTypeSymbol EnumType { get; }
        public SpecialType UnderlyingSpecialType { get; }
        public string ClrDisplayName { get; }
        public bool IsFlags { get; }
        public DcFastEnumMember[] Members { get; }
        public int MaxFormattedUtf8Bytes { get; }

        public DcFastEnumPlan(
            int enumIndex,
            INamedTypeSymbol enumType,
            SpecialType underlyingSpecialType,
            string clrDisplayName,
            bool isFlags,
            DcFastEnumMember[] members,
            int maxFormattedUtf8Bytes)
        {
            EnumIndex = enumIndex;
            EnumType = enumType;
            UnderlyingSpecialType = underlyingSpecialType;
            ClrDisplayName = clrDisplayName;
            IsFlags = isFlags;
            Members = members;
            MaxFormattedUtf8Bytes = maxFormattedUtf8Bytes;
        }
    }

    private static bool TryAnalyzeDcFastEnum(IAssemblySymbol coreAssembly, INamedTypeSymbol enumType, int enumIndex, out DcFastEnumPlan? plan)
    {
        plan = null;
        if (enumType.TypeKind != TypeKind.Enum || enumType.IsGenericType)
            return false;
        if (FindDirectAttributeOrSubclass(coreAssembly, enumType, ConverterAttr) is not null)
            return false;
        if (enumType.EnumUnderlyingType is not { } underlying)
            return false;

        SpecialType underlyingSpecial = underlying.SpecialType;
        if (underlyingSpecial is not (SpecialType.System_SByte or SpecialType.System_Byte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or
            SpecialType.System_Int64 or SpecialType.System_UInt64))
            return false;

        bool isDcEnum = HasAttribute(enumType, DcAttrName);
        bool isFlags = HasAttribute(enumType, "System.FlagsAttribute");

        var members = new List<DcFastEnumMember>();
        var seenBits = new HashSet<ulong>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (IFieldSymbol f in enumType.GetMembers().OfType<IFieldSymbol>())
        {
            if (!f.HasConstantValue || f.ConstantValue is null)
                continue;
            AttributeData? emAttr = FindAttribute(f, EnumMemberAttrName);
            if (isDcEnum && emAttr is null)
                continue;

            string wireName = GetNamedString(emAttr, "Value") ?? f.Name;
            ulong rawBits = underlyingSpecial switch
            {
                SpecialType.System_SByte => unchecked((ulong)(long)(sbyte)f.ConstantValue),
                SpecialType.System_Int16 => unchecked((ulong)(long)(short)f.ConstantValue),
                SpecialType.System_Int32 => unchecked((ulong)(long)(int)f.ConstantValue),
                SpecialType.System_Int64 => unchecked((ulong)(long)f.ConstantValue),
                SpecialType.System_Byte => (byte)f.ConstantValue,
                SpecialType.System_UInt16 => (ushort)f.ConstantValue,
                SpecialType.System_UInt32 => (uint)f.ConstantValue,
                SpecialType.System_UInt64 => (ulong)f.ConstantValue,
                _ => 0UL
            };

            bool isSafeAscii = !wireName.AsSpan().ContainsAnyExcept(s_dcEnumSafeAsciiChars);
            bool isPrimaryValue = seenBits.Add(rawBits);
            bool isPrimaryName = seenNames.Add(wireName);
            members.Add(new DcFastEnumMember(wireName, rawBits, isPrimaryValue, isPrimaryName, isSafeAscii));
            if (members.Count > MaxDcFastEnumMembers)
                return false;
        }

        long maxBytes = 0;
        for (int i = 0; i < members.Count; i++)
        {
            long bound = members[i].IsSafeAscii ? members[i].WireName.Length : (long)members[i].WireName.Length * 6;
            if (isFlags)
                maxBytes += bound + 1;
            else if (bound > maxBytes)
                maxBytes = bound;
        }

        int clampedMaxBytes = (int)Math.Min(maxBytes, int.MaxValue / 2);
        string clrDisplay = BuildClrEnumWriteDisplay(enumType);
        plan = new DcFastEnumPlan(enumIndex, enumType, underlyingSpecial, clrDisplay, isFlags, members.ToArray(), clampedMaxBytes);
        return true;
    }

    private static string FormatDcEnumToUInt64Expr(SpecialType underlying, string varName) => underlying switch
    {
        SpecialType.System_SByte => $"unchecked((ulong)(long)(sbyte){varName})",
        SpecialType.System_Int16 => $"unchecked((ulong)(long)(short){varName})",
        SpecialType.System_Int32 => $"unchecked((ulong)(long)(int){varName})",
        SpecialType.System_Int64 => $"unchecked((ulong)(long){varName})",
        SpecialType.System_Byte => $"(ulong)(byte){varName}",
        SpecialType.System_UInt16 => $"(ulong)(ushort){varName}",
        SpecialType.System_UInt32 => $"(ulong)(uint){varName}",
        SpecialType.System_UInt64 => $"(ulong){varName}",
        _ => $"(ulong){varName}"
    };

    private static string FormatDcEnumFromUInt64Expr(string enumFqn, SpecialType underlying, string bitsExpr) => underlying switch
    {
        SpecialType.System_SByte => $"unchecked(({enumFqn})(sbyte)(long){bitsExpr})",
        SpecialType.System_Int16 => $"unchecked(({enumFqn})(short)(long){bitsExpr})",
        SpecialType.System_Int32 => $"unchecked(({enumFqn})(int)(long){bitsExpr})",
        SpecialType.System_Int64 => $"unchecked(({enumFqn})(long){bitsExpr})",
        SpecialType.System_Byte => $"unchecked(({enumFqn})(byte){bitsExpr})",
        SpecialType.System_UInt16 => $"unchecked(({enumFqn})(ushort){bitsExpr})",
        SpecialType.System_UInt32 => $"unchecked(({enumFqn})(uint){bitsExpr})",
        SpecialType.System_UInt64 => $"({enumFqn}){bitsExpr}",
        _ => $"({enumFqn}){bitsExpr}"
    };

    private static void EmitDcFastEnumWriteHelper(StringBuilder b, DcFastEnumPlan plan, bool supportsUtf8Literals)
    {
        string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string underlyingKw = FormatEnumUnderlyingKeyword(plan.UnderlyingSpecialType);
        string clrEscaped = EscapeForDoubleQuotedString(plan.ClrDisplayName);

        b.Append("private static void __xmlDcWriteEnum_").Append(plan.EnumIndex)
            .Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(full).AppendLine(" __v) {");
        b.Append("    ulong __raw = ").Append(FormatDcEnumToUInt64Expr(plan.UnderlyingSpecialType, "__v")).AppendLine(";");

        bool hasPrimary = false;
        for (int i = 0; i < plan.Members.Length; i++)
        {
            if (plan.Members[i].IsPrimaryValue) { hasPrimary = true; break; }
        }

        if (hasPrimary)
        {
            b.AppendLine("    switch (__raw) {");
            for (int i = 0; i < plan.Members.Length; i++)
            {
                DcFastEnumMember mem = plan.Members[i];
                if (!mem.IsPrimaryValue) continue;
                b.Append("        case ").Append(mem.RawBits.ToString(CultureInfo.InvariantCulture)).Append("UL: ");
                if (mem.WireName.Length == 0)
                    b.AppendLine("return;");
                else if (mem.IsSafeAscii)
                    b.Append("sb.Write(").Append(Utf8BytesExpr(mem.WireName, supportsUtf8Literals)).AppendLine("); return;");
                else
                    b.Append("__xmlDcAppendEscaped(ref sb, ").Append(Literal(mem.WireName)).AppendLine("); return;");
            }
            b.AppendLine("    }");
        }

        if (!plan.IsFlags)
        {
            b.Append("    throw new global::CoreXml.XmlProcessingException(\"Enum value '\" + ((")
                .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid DataContract enum member of '")
                .Append(clrEscaped).AppendLine("'.\");");
            b.AppendLine("}");
            return;
        }

        b.AppendLine("    if (__raw == 0UL) return;");

        var nonZero = new List<DcFastEnumMember>();
        for (int i = 0; i < plan.Members.Length; i++)
        {
            if (plan.Members[i].RawBits != 0UL)
                nonZero.Add(plan.Members[i]);
        }

        if (nonZero.Count == 0)
        {
            b.Append("    throw new global::CoreXml.XmlProcessingException(\"Flags enum value '\" + ((")
                .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' cannot be represented using DataContract enum members of '")
                .Append(clrEscaped).AppendLine("'.\");");
            b.AppendLine("}");
            return;
        }

        int maskWords = (nonZero.Count + 63) / 64;
        b.AppendLine("    ulong __rem = __raw;");
        for (int w = 0; w < maskWords; w++)
            b.Append("    ulong __mk").Append(w).AppendLine(" = 0UL;");

        // Subtractive greedy from LAST member to FIRST, matching DataContractSerializer & DataContractEnumConverter.
        for (int k = nonZero.Count - 1; k >= 0; k--)
        {
            string bitsLit = nonZero[k].RawBits.ToString(CultureInfo.InvariantCulture) + "UL";
            int word = k >> 6;
            string bitLit = (1UL << (k & 63)).ToString(CultureInfo.InvariantCulture) + "UL";
            b.Append("    if ((__rem & ").Append(bitsLit).Append(") == ").Append(bitsLit)
                .Append(") { __mk").Append(word).Append(" |= ").Append(bitLit)
                .Append("; __rem &= ~").Append(bitsLit).AppendLine("; }");
        }

        b.Append("    if (__rem != 0UL) throw new global::CoreXml.XmlProcessingException(\"Flags enum value '\" + ((")
            .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' cannot be represented using DataContract enum members of '")
            .Append(clrEscaped).AppendLine("'.\");");

        // Emit matched wire names space-separated in ascending declaration order.
        b.AppendLine("    bool __any = false;");
        for (int k = 0; k < nonZero.Count; k++)
        {
            DcFastEnumMember mem = nonZero[k];
            int word = k >> 6;
            string bitLit = (1UL << (k & 63)).ToString(CultureInfo.InvariantCulture) + "UL";
            b.Append("    if ((__mk").Append(word).Append(" & ").Append(bitLit).Append(") != 0UL) { if (__any) sb.WriteByte((byte)' '); ");
            if (mem.WireName.Length > 0)
            {
                if (mem.IsSafeAscii)
                    b.Append("sb.Write(").Append(Utf8BytesExpr(mem.WireName, supportsUtf8Literals)).Append("); ");
                else
                    b.Append("__xmlDcAppendEscaped(ref sb, ").Append(Literal(mem.WireName)).Append("); ");
            }
            b.AppendLine("__any = true; }");
        }
        b.AppendLine("}");
    }

    private static void EmitDcFastEnumReadHelper(StringBuilder b, DcFastEnumPlan plan, bool supportsUtf8Literals)
    {
        string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        b.Append("private static bool __xmlDcTryParseEnum_").Append(plan.EnumIndex)
            .Append("(string __text, out ").Append(full).AppendLine(" __v) {");
        b.AppendLine("    global::System.ReadOnlySpan<char> __s = __text.AsSpan().Trim();");
        b.Append("    if (__s.IsEmpty) { __v = default; return ").Append(plan.IsFlags ? "true" : "false").AppendLine("; }");

        if (!plan.IsFlags)
        {
            b.AppendLine(supportsUtf8Literals
                ? "    switch (__s) {"
                : "    switch (__s.Length == __text.Length ? __text : __s.ToString()) {");
            for (int i = 0; i < plan.Members.Length; i++)
            {
                DcFastEnumMember mem = plan.Members[i];
                if (!mem.IsPrimaryName || mem.WireName.Length == 0) continue;
                b.Append("        case ").Append(Literal(mem.WireName)).Append(": __v = ")
                    .Append(FormatDcEnumFromUInt64Expr(full, plan.UnderlyingSpecialType, mem.RawBits.ToString(CultureInfo.InvariantCulture) + "UL"))
                    .AppendLine("; return true;");
            }
            b.AppendLine("        default: __v = default; return false;");
            b.AppendLine("    }");
            b.AppendLine("}");
            return;
        }

        b.AppendLine("    ulong __bits = 0UL;");
        b.AppendLine("    int __pos = 0;");
        b.AppendLine("    while (__pos < __s.Length) {");
        b.AppendLine("        while (__pos < __s.Length && char.IsWhiteSpace(__s[__pos])) __pos++;");
        b.AppendLine("        if (__pos >= __s.Length) break;");
        b.AppendLine("        int __start = __pos;");
        b.AppendLine("        while (__pos < __s.Length && !char.IsWhiteSpace(__s[__pos])) __pos++;");
        b.AppendLine("        global::System.ReadOnlySpan<char> __tok = __s.Slice(__start, __pos - __start);");
        b.AppendLine(supportsUtf8Literals ? "        switch (__tok) {" : "        switch (__tok.ToString()) {");
        for (int i = 0; i < plan.Members.Length; i++)
        {
            DcFastEnumMember mem = plan.Members[i];
            if (!mem.IsPrimaryName || mem.WireName.Length == 0 || mem.WireName.Any(char.IsWhiteSpace))
                continue;
            b.Append("            case ").Append(Literal(mem.WireName)).Append(": __bits |= ")
                .Append(mem.RawBits.ToString(CultureInfo.InvariantCulture)).AppendLine("UL; break;");
        }
        b.AppendLine("            default: __v = default; return false;");
        b.AppendLine("        }");
        b.AppendLine("    }");
        b.Append("    __v = ").Append(FormatDcEnumFromUInt64Expr(full, plan.UnderlyingSpecialType, "__bits")).AppendLine(";");
        b.AppendLine("    return true;");
        b.AppendLine("}");
    }

    private static List<int> ComputeDcTypedFastPathStructIndices(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        Dictionary<INamedTypeSymbol, int> requests,
        List<INamedTypeSymbol> enums,
        bool preserveAllRefs,
        bool contextMetadataOnly)
    {
        var result = new List<int>();
        if (preserveAllRefs || contextMetadataOnly || plans.Count == 0 || !CoreAssemblyCache.Get(coreAssembly).CanEmitTypedFastPathInterface)
            return result;
        bool providerShadowed = module.ContainingAssembly.GetTypeByMetadataName("System.Globalization.CultureInfo") is not null;
        bool extendedWriteScalars = CanEmitExtendedWriteScalars(coreAssembly);
        bool fastBase64 = CanEmitFastBase64Write(coreAssembly);
        bool canResolveTag = CanEmitResolveElementTag(coreAssembly);
        bool canDcDto = CoreAssemblyCache.Get(coreAssembly).CanEmitDataContractDateTimeOffset;
        var dcEnumPlans = new Dictionary<INamedTypeSymbol, DcFastEnumPlan>(SymbolEqualityComparer.Default);
        for (int e = 0; e < enums.Count; e++)
        {
            if (TryAnalyzeDcFastEnum(coreAssembly, enums[e], e, out DcFastEnumPlan? enumPlan) && enumPlan is not null)
                dcEnumPlans[enums[e]] = enumPlan;
        }
        var fastWriteIndices = providerShadowed
            ? new List<int>()
            : ComputeDcFastWritePlans(coreAssembly, module, plans, planByType, requests, extendedWriteScalars, fastBase64, canDcDto, dcEnumPlans, out _, out _);
        var fastReadIndices = canResolveTag
            ? ComputeDcFastReadPlans(coreAssembly, module, plans, planByType, requests, canDcDto, dcEnumPlans, out _)
            : new List<int>();
        var seen = new HashSet<int>();
        foreach (int idx in fastReadIndices)
            if (plans[idx].Type.TypeKind == TypeKind.Struct && seen.Add(idx)) result.Add(idx);
        foreach (int idx in fastWriteIndices)
            if (plans[idx].Type.TypeKind == TypeKind.Struct && seen.Add(idx)) result.Add(idx);
        result.Sort();
        return result;
    }

    private static bool DcWriteUsesInParam(DcModelPlan plan)
    {
        if (plan.Type.TypeKind != TypeKind.Struct)
            return false;
        for (int i = 0; i < plan.Members.Count; i++)
        {
            if (!plan.Members[i].GetterIsPublic)
                return false;
            if (!plan.Members[i].IsField && plan.Members[i].Symbol is IPropertySymbol prop && prop.GetMethod is { IsReadOnly: false })
                return false;
        }
        return true;
    }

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
        bool canDcDto = CoreAssemblyCache.Get(coreAssembly).CanEmitDataContractDateTimeOffset;

        var dcEnumPlans = new Dictionary<INamedTypeSymbol, DcFastEnumPlan>(SymbolEqualityComparer.Default);
        for (int e = 0; e < enums.Count; e++)
        {
            if (TryAnalyzeDcFastEnum(coreAssembly, enums[e], e, out DcFastEnumPlan? enumPlan) && enumPlan is not null)
                dcEnumPlans[enums[e]] = enumPlan;
        }

        List<int> fastWriteIndices;
        HashSet<int> cyclicWriteIndices;
        Dictionary<int, List<(string Disc, int Idx)>> polyWriteDerived;
        if (providerShadowed)
        {
            fastWriteIndices = new List<int>();
            cyclicWriteIndices = new HashSet<int>();
            polyWriteDerived = new Dictionary<int, List<(string Disc, int Idx)>>();
        }
        else
        {
            fastWriteIndices = ComputeDcFastWritePlans(coreAssembly, module, plans, planByType, requests, extendedWriteScalars, fastBase64, canDcDto, dcEnumPlans, out cyclicWriteIndices, out polyWriteDerived);
        }

        List<int> fastReadIndices;
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived;
        if (canResolveTag)
        {
            fastReadIndices = ComputeDcFastReadPlans(coreAssembly, module, plans, planByType, requests, canDcDto, dcEnumPlans, out polyReadDerived);
        }
        else
        {
            fastReadIndices = new List<int>();
            polyReadDerived = new Dictionary<int, List<(string Disc, int Idx)>>();
        }

        if (fastWriteIndices.Count == 0 && fastReadIndices.Count == 0)
            return;

        var writeUsedEnums = CollectDcUsedEnums(plans, fastWriteIndices, dcEnumPlans);
        var readUsedEnums = CollectDcUsedEnums(plans, fastReadIndices, dcEnumPlans);
        var allUsedEnumIndices = new SortedSet<int>();
        foreach (DcFastEnumPlan ep in writeUsedEnums) allUsedEnumIndices.Add(ep.EnumIndex);
        foreach (DcFastEnumPlan ep in readUsedEnums) allUsedEnumIndices.Add(ep.EnumIndex);

        var dictIndexMap = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        for (int d = 0; d < dictionaries.Count; d++)
            dictIndexMap[dictionaries[d].DictType] = d;
        var allUsedDictIndices = CollectDcUsedDictIndices(plans, fastWriteIndices, fastReadIndices, dictIndexMap);

        ComputeDcModelFeatureUsage(coreAssembly, plans, planByType, dcEnumPlans, dictIndexMap, out HashSet<int> modelsUsingDto, out HashSet<int> modelsUsingEnums, out HashSet<int> modelsUsingDicts);

        // Shared converter-compatibility guard: validates Options.Converters contains only known built-in
        // DataContract converters and reports whether DataContract DateTimeOffset, exact generated enum,
        // and exact generated dictionary converters are active so custom Options without them never diverge.
        b.AppendLine("private static bool __xmlDcAreConvertersSafe(global::System.Collections.Generic.IList<global::CoreXml.Serialization.XmlConverter> converters, out bool __hasDcDto, out bool __hasDcEnums, out bool __hasDcDicts) {");
        b.AppendLine("    bool __sawDto = false;");
        b.AppendLine("    bool __sawNullDto = false;");
        foreach (int eIdx in allUsedEnumIndices)
        {
            b.Append("    bool __sawE").Append(eIdx).Append(" = false; bool __sawNE").Append(eIdx).AppendLine(" = false;");
        }
        foreach (int dIdx in allUsedDictIndices)
        {
            b.Append("    bool __sawD").Append(dIdx).AppendLine(" = false;");
        }
        b.AppendLine("    for (int __i = 0; __i < converters.Count; __i++) {");
        b.AppendLine("        var __c = converters[__i];");
        b.AppendLine("        if (object.ReferenceEquals(__c, global::CoreXml.Serialization.DataContractDateTimeOffsetConverter.Instance)) { __sawDto = true; continue; }");
        b.AppendLine("        if (object.ReferenceEquals(__c, global::CoreXml.Serialization.DataContractNullableDateTimeOffsetConverter.Instance)) { __sawNullDto = true; continue; }");
        for (int e = 0; e < enums.Count; e++)
        {
            if (allUsedEnumIndices.Contains(e))
            {
                b.Append("        if (object.ReferenceEquals(__c, __xmlDcEnumConv_").Append(e).Append(")) { __sawE").Append(e).AppendLine(" = true; continue; }");
                b.Append("        if (object.ReferenceEquals(__c, __xmlDcNullEnumConv_").Append(e).Append(")) { __sawNE").Append(e).AppendLine(" = true; continue; }");
            }
            else
            {
                b.Append("        if (object.ReferenceEquals(__c, __xmlDcEnumConv_").Append(e).Append(") || object.ReferenceEquals(__c, __xmlDcNullEnumConv_").Append(e).AppendLine(")) continue;");
            }
        }
        for (int d = 0; d < dictionaries.Count; d++)
        {
            if (allUsedDictIndices.Contains(d))
            {
                b.Append("        if (object.ReferenceEquals(__c, __xmlDcDictConv_").Append(d).Append(")) { __sawD").Append(d).AppendLine(" = true; continue; }");
            }
            else
            {
                b.Append("        if (object.ReferenceEquals(__c, __xmlDcDictConv_").Append(d).AppendLine(")) continue;");
            }
        }
        b.AppendLine("        __hasDcDto = false; __hasDcEnums = false; __hasDcDicts = false; return false;");
        b.AppendLine("    }");
        b.AppendLine("    if (__sawDto != __sawNullDto) { __hasDcDto = false; __hasDcEnums = false; __hasDcDicts = false; return false; }");
        b.AppendLine("    __hasDcDto = __sawDto;");
        if (allUsedEnumIndices.Count == 0)
        {
            b.AppendLine("    __hasDcEnums = true;");
        }
        else
        {
            b.Append("    __hasDcEnums = ");
            bool firstCond = true;
            foreach (int eIdx in allUsedEnumIndices)
            {
                if (!firstCond) b.Append(" && ");
                firstCond = false;
                b.Append("__sawE").Append(eIdx).Append(" && __sawNE").Append(eIdx);
            }
            b.AppendLine(";");
        }
        if (allUsedDictIndices.Count == 0)
        {
            b.AppendLine("    __hasDcDicts = true;");
        }
        else
        {
            b.Append("    __hasDcDicts = ");
            bool firstDCond = true;
            foreach (int dIdx in allUsedDictIndices)
            {
                if (!firstDCond) b.Append(" && ");
                firstDCond = false;
                b.Append("__sawD").Append(dIdx);
            }
            b.AppendLine(";");
        }
        b.AppendLine("    return true;");
        b.AppendLine("}");

        bool needsEditionGuard = HasDcFifthEditionOnlyNames(plans, fastWriteIndices, fastReadIndices);
        string editionCheck = needsEditionGuard
            ? "Options.XmlEdition == global::CoreXml.Xml10Edition.Fourth || "
            : "";

        if (fastReadIndices.Count > 0)
        {
            foreach (DcFastEnumPlan ep in readUsedEnums)
                EmitDcFastEnumReadHelper(b, ep, supportsUtf8Literals);

            EmitDcFastReadSection(b, coreAssembly, plans, planByType, fastReadIndices, polyReadDerived, dcEnumPlans, modelsUsingDto, modelsUsingEnums, modelsUsingDicts, editionCheck, supportsUtf8Literals, canSkipElement, canConsumeNilBody, canFastScalars, canPendingBuffer);
        }

        if (fastWriteIndices.Count > 0)
        {
            EmitDcFastWriteSection(b, coreAssembly, plans, planByType, fastWriteIndices, cyclicWriteIndices, polyWriteDerived, dcEnumPlans, writeUsedEnums, modelsUsingDto, modelsUsingEnums, modelsUsingDicts, editionCheck, supportsUtf8Literals);
        }

        if (CoreAssemblyCache.Get(coreAssembly).CanEmitTypedFastPathInterface)
        {
            var writeSet = new HashSet<int>(fastWriteIndices);
            var readSet = new HashSet<int>(fastReadIndices);
            var structIndices = new SortedSet<int>();
            foreach (int idx in fastReadIndices)
                if (plans[idx].Type.TypeKind == TypeKind.Struct) structIndices.Add(idx);
            foreach (int idx in fastWriteIndices)
                if (plans[idx].Type.TypeKind == TypeKind.Struct) structIndices.Add(idx);
            foreach (int idx in structIndices)
            {
                string full = plans[idx].Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                bool inWrite = writeSet.Contains(idx);
                bool inRead = readSet.Contains(idx);
                EmitDcTypedFastPathImpl(b, full, idx, isNullable: false, inWrite, inRead);
                EmitDcTypedFastPathImpl(b, full, idx, isNullable: true, inWrite, inRead);
            }
        }
    }

    private static void EmitDcTypedFastPathImpl(StringBuilder b, string full, int modelIdx, bool isNullable, bool inWrite, bool inRead)
    {
        string targetType = isNullable ? full + "?" : full;
        string iface = "global::CoreXml.Internal.IXmlTypedFastPath<" + targetType + ">";
        string writeCoreMethod = isNullable
            ? string.Create(CultureInfo.InvariantCulture, $"__xmlDcTrySerializeTypedNullCore_{modelIdx}")
            : string.Create(CultureInfo.InvariantCulture, $"__xmlDcTrySerializeTypedCore_{modelIdx}");
        string readMethod = isNullable
            ? string.Create(CultureInfo.InvariantCulture, $"__xmlDcTryDeserializeTypedNull_{modelIdx}")
            : string.Create(CultureInfo.InvariantCulture, $"__xmlDcTryDeserializeTyped_{modelIdx}");

        if (inWrite)
        {
            b.Append("bool ").Append(iface).Append(".TrySerialize(in ").Append(targetType).AppendLine(" value, out byte[]? bytes) {");
            b.AppendLine("    global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
            b.AppendLine("    var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan());");
            b.AppendLine("    try {");
            b.Append("        if (!").Append(writeCoreMethod).AppendLine("(in value, ref sb)) { bytes = null; return false; }");
            b.AppendLine("        bytes = sb.ToArray(); return true;");
            b.AppendLine("    } finally { sb.Dispose(); }");
            b.AppendLine("}");

            b.Append("bool ").Append(iface).Append(".TrySerialize(in ").Append(targetType).AppendLine(" value, global::System.Buffers.IBufferWriter<byte> destination) {");
            b.AppendLine("    global::System.ArgumentNullException.ThrowIfNull(destination);");
            b.AppendLine("    global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
            b.AppendLine("    var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan());");
            b.AppendLine("    try {");
            b.Append("        if (!").Append(writeCoreMethod).AppendLine("(in value, ref sb)) return false;");
            b.AppendLine("        sb.CopyTo(destination); return true;");
            b.AppendLine("    } finally { sb.Dispose(); }");
            b.AppendLine("}");

            b.Append("bool ").Append(iface).Append(".TrySerialize(in ").Append(targetType).AppendLine(" value, global::System.IO.Stream destination) {");
            b.AppendLine("    global::System.ArgumentNullException.ThrowIfNull(destination);");
            b.AppendLine("    global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
            b.AppendLine("    var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan());");
            b.AppendLine("    try {");
            b.Append("        if (!").Append(writeCoreMethod).AppendLine("(in value, ref sb)) return false;");
            b.AppendLine("        destination.Write(sb.WrittenSpan); return true;");
            b.AppendLine("    } finally { sb.Dispose(); }");
            b.AppendLine("}");

            b.Append("bool ").Append(iface).Append(".TrySerializeToString(in ").Append(targetType).AppendLine(" value, out string? xml) {");
            b.AppendLine("    global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
            b.AppendLine("    var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan());");
            b.AppendLine("    try {");
            b.Append("        if (!").Append(writeCoreMethod).AppendLine("(in value, ref sb)) { xml = null; return false; }");
            b.AppendLine("        xml = sb.ToUtf16String(); return true;");
            b.AppendLine("    } finally { sb.Dispose(); }");
            b.AppendLine("}");
        }
        else
        {
            b.Append("bool ").Append(iface).Append(".TrySerialize(in ").Append(targetType).AppendLine(" value, out byte[]? bytes) { bytes = null; return false; }");
            b.Append("bool ").Append(iface).Append(".TrySerialize(in ").Append(targetType).AppendLine(" value, global::System.Buffers.IBufferWriter<byte> destination) => false;");
            b.Append("bool ").Append(iface).Append(".TrySerialize(in ").Append(targetType).AppendLine(" value, global::System.IO.Stream destination) => false;");
            b.Append("bool ").Append(iface).Append(".TrySerializeToString(in ").Append(targetType).AppendLine(" value, out string? xml) { xml = null; return false; }");
        }

        b.Append("bool ").Append(iface).Append(".TrySerialize(in ").Append(targetType).AppendLine(" value, global::CoreXml.CoreXmlWriter writer) => false;");

        b.Append("bool ").Append(iface).Append(".SupportsFastDeserialize => ").Append(inRead ? "true;" : "false;").AppendLine();

        if (inRead)
            b.Append("bool ").Append(iface).Append(".TryDeserialize(global::System.ReadOnlySpan<byte> xml, out ").Append(targetType).Append(" value) => ").Append(readMethod).AppendLine("(xml, out value);");
        else
            b.Append("bool ").Append(iface).Append(".TryDeserialize(global::System.ReadOnlySpan<byte> xml, out ").Append(targetType).AppendLine(" value) { value = default; return false; }");

        b.Append("bool ").Append(iface).Append(".TryDeserialize(global::CoreXml.CoreXmlReader reader, out ").Append(targetType).AppendLine(" value) { value = default; return false; }");
    }

    private static SortedSet<int> CollectDcUsedDictIndices(
        List<DcModelPlan> plans,
        List<int> fastWriteIndices,
        List<int> fastReadIndices,
        Dictionary<INamedTypeSymbol, int> dictIndexMap)
    {
        var seen = new SortedSet<int>();
        var visited = new HashSet<int>();
        foreach (int idx in fastWriteIndices)
            visited.Add(idx);
        foreach (int idx in fastReadIndices)
            visited.Add(idx);
        foreach (int idx in visited)
        {
            if (IsAbstractOrInterface(plans[idx].Type)) continue;
            foreach (DcMemberPlan member in plans[idx].Members)
            {
                if (member.MemberType is INamedTypeSymbol named &&
                    TryGetDcFastDictionary(named, out _, out _, out _, out _) &&
                    dictIndexMap.TryGetValue(named, out int dIdx))
                {
                    seen.Add(dIdx);
                }
            }
        }
        return seen;
    }

    private static List<DcFastEnumPlan> CollectDcUsedEnums(
        List<DcModelPlan> plans,
        List<int> modelIndices,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans)
    {
        var seen = new HashSet<int>();
        var result = new List<DcFastEnumPlan>();

        void TryAdd(ITypeSymbol type)
        {
            ITypeSymbol t = UnwrapDcNullable(type);
            if (t is INamedTypeSymbol en && dcEnumPlans.TryGetValue(en, out DcFastEnumPlan? ep) && seen.Add(ep.EnumIndex))
                result.Add(ep);
            else if (TryGetDcCollectionItemType(t, out ITypeSymbol? itemType) &&
                     UnwrapDcNullable(itemType!) is INamedTypeSymbol ien &&
                     dcEnumPlans.TryGetValue(ien, out DcFastEnumPlan? iep) &&
                     seen.Add(iep.EnumIndex))
                result.Add(iep);
            else if (TryGetDcFastDictionary(t, out _, out ITypeSymbol dk, out ITypeSymbol dv, out _))
            {
                if (UnwrapDcNullable(dk) is INamedTypeSymbol ken && dcEnumPlans.TryGetValue(ken, out DcFastEnumPlan? kep) && seen.Add(kep.EnumIndex))
                    result.Add(kep);
                if (UnwrapDcNullable(dv) is INamedTypeSymbol ven && dcEnumPlans.TryGetValue(ven, out DcFastEnumPlan? vep) && seen.Add(vep.EnumIndex))
                    result.Add(vep);
            }
        }

        foreach (int idx in modelIndices)
        {
            if (IsAbstractOrInterface(plans[idx].Type)) continue;
            foreach (DcMemberPlan member in plans[idx].Members)
                TryAdd(member.MemberType);
        }
        result.Sort(static (a, b) => a.EnumIndex.CompareTo(b.EnumIndex));
        return result;
    }

    private static void ComputeDcModelFeatureUsage(
        IAssemblySymbol coreAssembly,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
        Dictionary<INamedTypeSymbol, int> dictIndexMap,
        out HashSet<int> modelsUsingDto,
        out HashSet<int> modelsUsingEnums,
        out HashSet<int> modelsUsingDicts)
    {
        modelsUsingDto = new HashSet<int>();
        modelsUsingEnums = new HashSet<int>();
        modelsUsingDicts = new HashSet<int>();

        for (int i = 0; i < plans.Count; i++)
        {
            if (IsAbstractOrInterface(plans[i].Type)) continue;
            foreach (DcMemberPlan member in plans[i].Members)
            {
                ITypeSymbol t = UnwrapDcNullable(member.MemberType);
                if (IsDcDateTimeOffset(coreAssembly, t))
                    modelsUsingDto.Add(i);
                else if (t is INamedTypeSymbol en && dcEnumPlans.ContainsKey(en))
                    modelsUsingEnums.Add(i);
                else if (TryGetDcCollectionItemType(t, out ITypeSymbol? itemType))
                {
                    ITypeSymbol ia = UnwrapDcNullable(itemType!);
                    if (IsDcDateTimeOffset(coreAssembly, ia))
                        modelsUsingDto.Add(i);
                    else if (ia is INamedTypeSymbol ien && dcEnumPlans.ContainsKey(ien))
                        modelsUsingEnums.Add(i);
                }
                else if (t is INamedTypeSymbol dictNamed && TryGetDcFastDictionary(dictNamed, out _, out ITypeSymbol dk, out ITypeSymbol dv, out _))
                {
                    if (dictIndexMap.ContainsKey(dictNamed))
                        modelsUsingDicts.Add(i);
                    ITypeSymbol ka = UnwrapDcNullable(dk);
                    ITypeSymbol va = UnwrapDcNullable(dv);
                    if (IsDcDateTimeOffset(coreAssembly, va))
                        modelsUsingDto.Add(i);
                    if (ka is INamedTypeSymbol ken && dcEnumPlans.ContainsKey(ken))
                        modelsUsingEnums.Add(i);
                    if (va is INamedTypeSymbol ven && dcEnumPlans.ContainsKey(ven))
                        modelsUsingEnums.Add(i);
                }
            }
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < plans.Count; i++)
            {
                foreach (INamedTypeSymbol derived in plans[i].DerivedTypes)
                {
                    if (IsAbstractOrInterface(derived) || !planByType.TryGetValue(derived, out int dIdx))
                        continue;
                    if (modelsUsingDto.Contains(dIdx) && modelsUsingDto.Add(i))
                        changed = true;
                    if (modelsUsingEnums.Contains(dIdx) && modelsUsingEnums.Add(i))
                        changed = true;
                    if (modelsUsingDicts.Contains(dIdx) && modelsUsingDicts.Add(i))
                        changed = true;
                }
                if (IsAbstractOrInterface(plans[i].Type)) continue;
                foreach (DcMemberPlan member in plans[i].Members)
                {
                    ITypeSymbol t = UnwrapDcNullable(member.MemberType);
                    int childIdx = -1;
                    if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx))
                        childIdx = nIdx;
                    else if (TryGetDcCollectionItemType(t, out ITypeSymbol? itemType) &&
                             UnwrapDcNullable(itemType!) is INamedTypeSymbol itemNested &&
                             planByType.TryGetValue(itemNested, out int niIdx))
                        childIdx = niIdx;
                    else if (TryGetDcFastDictionary(t, out _, out _, out ITypeSymbol dv, out _) &&
                             UnwrapDcNullable(dv) is INamedTypeSymbol valNested &&
                             planByType.TryGetValue(valNested, out int nvIdx))
                        childIdx = nvIdx;

                    if (childIdx >= 0)
                    {
                        if (modelsUsingDto.Contains(childIdx) && modelsUsingDto.Add(i))
                            changed = true;
                        if (modelsUsingEnums.Contains(childIdx) && modelsUsingEnums.Add(i))
                            changed = true;
                        if (modelsUsingDicts.Contains(childIdx) && modelsUsingDicts.Add(i))
                            changed = true;
                    }
                }
            }
        }
    }

    private static bool IsDcDateTimeOffset(IAssemblySymbol coreAssembly, ITypeSymbol type) =>
        UnwrapDcNullable(type) is INamedTypeSymbol named && CoreAssemblyCache.Get(coreAssembly).IsDateTimeOffsetType(named);

    private static bool IsDcFastWriteScalar(IAssemblySymbol coreAssembly, ITypeSymbol type, bool extendedWriteScalars)
    {
        ITypeSymbol t = UnwrapDcNullable(type);
        if (t is not INamedTypeSymbol named || named.TypeKind == TypeKind.Enum)
            return false;
        if (CoreAssemblyCache.Get(coreAssembly).IsDateTimeOffsetType(named))
            return false;
        return IsWriteSupportedScalar(coreAssembly, named, extendedWriteScalars);
    }

    private static bool IsDcFastReadScalar(IAssemblySymbol coreAssembly, ITypeSymbol type)
    {
        ITypeSymbol t = UnwrapDcNullable(type);
        if (t is not INamedTypeSymbol named || named.TypeKind == TypeKind.Enum)
            return false;
        if (CoreAssemblyCache.Get(coreAssembly).IsDateTimeOffsetType(named))
            return false;
        return IsReadSupportedScalar(coreAssembly, named);
    }

    private static bool TryGetDcFastCollection(ITypeSymbol type, out ITypeSymbol? itemType, out DcFastCollectionKind kind)
    {
        ITypeSymbol actual = UnwrapDcNullable(type);
        if (actual is IArrayTypeSymbol arr)
        {
            if (arr.IsSZArray && arr.ElementType.SpecialType != SpecialType.System_Byte)
            {
                itemType = arr.ElementType;
                kind = DcFastCollectionKind.Array;
                return true;
            }
            itemType = null;
            kind = DcFastCollectionKind.None;
            return false;
        }
        if (actual is INamedTypeSymbol named && named.IsGenericType)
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
                kind = DcFastCollectionKind.List;
                return true;
            }
            if (orig is "System.Collections.Generic.HashSet<T>"
                or "System.Collections.Generic.ISet<T>"
                or "System.Collections.Generic.IReadOnlySet<T>")
            {
                itemType = named.TypeArguments[0];
                kind = DcFastCollectionKind.HashSet;
                return true;
            }
            if (orig is "System.Collections.ObjectModel.Collection<T>")
            {
                itemType = named.TypeArguments[0];
                kind = DcFastCollectionKind.ObjectModelCollection;
                return true;
            }
            if (orig is "System.Collections.Immutable.ImmutableArray<T>")
            {
                itemType = named.TypeArguments[0];
                kind = DcFastCollectionKind.ImmutableArray;
                return true;
            }
            if (orig is "System.Collections.ObjectModel.ReadOnlyCollection<T>")
            {
                itemType = named.TypeArguments[0];
                kind = DcFastCollectionKind.ReadOnlyCollection;
                return true;
            }
            if (orig is "System.Collections.Frozen.FrozenSet<T>")
            {
                itemType = named.TypeArguments[0];
                kind = DcFastCollectionKind.FrozenSet;
                return true;
            }
        }
        itemType = null;
        kind = DcFastCollectionKind.None;
        return false;
    }

    private static List<(string Disc, int Idx)> GetDcConcreteDerived(
        DcModelPlan plan,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType)
    {
        var concreteDerived = new List<(string Disc, int Idx)>();
        if (plan.DerivedTypes.Count == 0)
            return concreteDerived;
        var seenDisc = new HashSet<string>(StringComparer.Ordinal);
        foreach (INamedTypeSymbol derived in plan.DerivedTypes)
        {
            if (IsAbstractOrInterface(derived))
                continue;
            if (!planByType.TryGetValue(derived, out int derivedIdx))
                continue;
            string disc = plans[derivedIdx].WireName;
            if (seenDisc.Add(disc))
                concreteDerived.Add((disc, derivedIdx));
        }
        return concreteDerived;
    }

    private static bool IsDcBaseModelEligible(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        DcModelPlan plan,
        Dictionary<INamedTypeSymbol, int> requests,
        bool allowPolymorphic = false,
        bool hasConcreteDerived = false)
    {
        if (requests.TryGetValue(plan.Type, out int mode) && mode != 0)
            return false;
        bool isPolyEligible = allowPolymorphic && hasConcreteDerived;
        if (isPolyEligible)
        {
            if (plan.Type.TypeKind is not (TypeKind.Class or TypeKind.Interface))
                return false;
        }
        else if (plan.Type.TypeKind != TypeKind.Class &&
            (plan.Type.TypeKind != TypeKind.Struct || plan.Type.IsRefLikeType || IsScalar(coreAssembly, plan.Type) || IsExcludedBclStruct(module, plan.Type)))
        {
            return false;
        }
        if ((!isPolyEligible && (plan.Type.IsAbstract || plan.DerivedTypes.Count != 0)) ||
            plan.IsReference ||
            plan.ImplementsExtensibleData ||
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

        if (!IsAbstractOrInterface(plan.Type) && plan.Members.Count > 1)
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

    private static bool IsDcWriteTypeCandidate(
        IAssemblySymbol coreAssembly,
        ITypeSymbol type,
        bool hasCollectionItemName,
        Dictionary<INamedTypeSymbol, int> planByType,
        bool extendedWriteScalars,
        bool fastBase64,
        bool canDcDto,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans)
    {
        ITypeSymbol t = UnwrapDcNullable(type);
        if (IsDcDateTimeOffset(coreAssembly, t)) return canDcDto;
        if (t is INamedTypeSymbol enumSym && dcEnumPlans.ContainsKey(enumSym)) return true;
        if (IsDcFastWriteScalar(coreAssembly, t, extendedWriteScalars) || (fastBase64 && IsByteArray(t))) return true;
        if (t is INamedTypeSymbol nested && planByType.ContainsKey(nested)) return true;
        if (hasCollectionItemName && TryGetDcCollectionItemType(t, out ITypeSymbol? itemType))
        {
            ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
            if (IsDcDateTimeOffset(coreAssembly, itemActual)) return canDcDto;
            if (itemActual is INamedTypeSymbol itemEnum && dcEnumPlans.ContainsKey(itemEnum)) return true;
            if (IsDcFastWriteScalar(coreAssembly, itemActual, extendedWriteScalars) || (fastBase64 && IsByteArray(itemActual))) return true;
            if (itemActual is INamedTypeSymbol itemNested && planByType.ContainsKey(itemNested)) return true;
        }
        if (TryGetDcFastDictionary(t, out _, out ITypeSymbol dKeyType, out ITypeSymbol dValType, out _))
        {
            if (!IsDcFastDictionaryKeyWriteEligible(coreAssembly, dKeyType, extendedWriteScalars, dcEnumPlans))
                return false;
            ITypeSymbol valActual = UnwrapDcNullable(dValType);
            if (IsDcDateTimeOffset(coreAssembly, valActual)) return canDcDto;
            if (valActual is INamedTypeSymbol valEnum && dcEnumPlans.ContainsKey(valEnum)) return true;
            if (IsDcFastWriteScalar(coreAssembly, valActual, extendedWriteScalars) || (fastBase64 && IsByteArray(valActual))) return true;
            if (valActual is INamedTypeSymbol valNested && planByType.ContainsKey(valNested)) return true;
        }
        return false;
    }

    private static bool TryGetDcWriteReferencedModel(ITypeSymbol type, bool hasCollectionItemName, Dictionary<INamedTypeSymbol, int> planByType, out int refIdx)
    {
        ITypeSymbol t = UnwrapDcNullable(type);
        if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out refIdx))
            return true;
        if (hasCollectionItemName && TryGetDcCollectionItemType(t, out ITypeSymbol? itemType))
        {
            ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
            if (itemActual is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out refIdx))
                return true;
        }
        if (TryGetDcFastDictionary(t, out _, out _, out ITypeSymbol dValType, out _))
        {
            ITypeSymbol valActual = UnwrapDcNullable(dValType);
            if (valActual is INamedTypeSymbol valNested && planByType.TryGetValue(valNested, out refIdx))
                return true;
        }
        refIdx = -1;
        return false;
    }

    private static List<int> ComputeDcFastWritePlans(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        Dictionary<INamedTypeSymbol, int> requests,
        bool extendedWriteScalars,
        bool fastBase64,
        bool canDcDto,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
        out HashSet<int> cyclicWriteIndices,
        out Dictionary<int, List<(string Disc, int Idx)>> polyWriteDerived)
    {
        bool allowPolyWrite = CoreAssemblyCache.Get(coreAssembly).CanEmitPolymorphicFastWrite;
        var allDerived = new List<(string Disc, int Idx)>[plans.Count];
        for (int i = 0; i < plans.Count; i++)
            allDerived[i] = allowPolyWrite ? GetDcConcreteDerived(plans[i], plans, planByType) : [];

        // 1. Fixed-point structural eligibility
        var eligible = new HashSet<int>();
        for (int i = 0; i < plans.Count; i++)
        {
            DcModelPlan plan = plans[i];
            bool hasDerived = allDerived[i].Count > 0;
            if (!IsDcBaseModelEligible(coreAssembly, module, plan, requests, allowPolyWrite, hasDerived))
                continue;
            if (!IsAbstractOrInterface(plan.Type))
            {
                bool membersOk = true;
                foreach (DcMemberPlan member in plan.Members)
                {
                    if (IsUnsupportedFastNamespace(member.NamespaceUri) ||
                        (member.CollectionItemNamespace is { } ins && IsUnsupportedFastNamespace(ins)) ||
                        !IsDcWriteTypeCandidate(coreAssembly, member.MemberType, member.CollectionItemName is not null, planByType, extendedWriteScalars, fastBase64, canDcDto, dcEnumPlans))
                    {
                        membersOk = false;
                        break;
                    }
                }
                if (!membersOk) continue;
            }
            eligible.Add(i);
        }

        void PruneToFixpoint()
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (int idx in eligible.ToArray())
                {
                    bool keep = true;
                    foreach (var (_, dIdx) in allDerived[idx])
                    {
                        if (!eligible.Contains(dIdx)) { keep = false; break; }
                    }
                    if (keep && !IsAbstractOrInterface(plans[idx].Type))
                    {
                        foreach (DcMemberPlan member in plans[idx].Members)
                        {
                            if (TryGetDcWriteReferencedModel(member.MemberType, member.CollectionItemName is not null, planByType, out int refIdx) &&
                                !eligible.Contains(refIdx))
                            {
                                keep = false;
                                break;
                            }
                        }
                    }
                    if (!keep)
                    {
                        eligible.Remove(idx);
                        changed = true;
                    }
                }
            }
        }

        PruneToFixpoint();

        // 2. Prune pure non-polymorphic cycles (cycles that never pass through a polymorphic base)
        var nonPolyState = new Dictionary<int, int>();
        var inNonPolyCycle = new HashSet<int>();
        bool DfsNonPoly(int u)
        {
            if (nonPolyState.TryGetValue(u, out int st))
                return st == 1;
            nonPolyState[u] = 1;
            bool bad = false;
            if (!IsAbstractOrInterface(plans[u].Type))
            {
                foreach (DcMemberPlan member in plans[u].Members)
                {
                    if (TryGetDcWriteReferencedModel(member.MemberType, member.CollectionItemName is not null, planByType, out int v) &&
                        eligible.Contains(v) && allDerived[v].Count == 0)
                    {
                        if (DfsNonPoly(v)) bad = true;
                    }
                }
            }
            nonPolyState[u] = 2;
            if (bad) inNonPolyCycle.Add(u);
            return bad;
        }
        foreach (int idx in eligible)
        {
            if (allDerived[idx].Count == 0 && !nonPolyState.ContainsKey(idx))
                DfsNonPoly(idx);
        }
        if (inNonPolyCycle.Count > 0)
        {
            foreach (int bad in inNonPolyCycle)
                eligible.Remove(bad);
            PruneToFixpoint();
        }

        // 3. Identify remaining models that can reach any cycle (all pass through a polymorphic base)
        var fullEdges = new Dictionary<int, List<int>>();
        foreach (int idx in eligible)
        {
            var edges = new List<int>();
            foreach (var (_, dIdx) in allDerived[idx])
                if (eligible.Contains(dIdx)) edges.Add(dIdx);
            if (!IsAbstractOrInterface(plans[idx].Type))
            {
                foreach (DcMemberPlan member in plans[idx].Members)
                {
                    if (TryGetDcWriteReferencedModel(member.MemberType, member.CollectionItemName is not null, planByType, out int v) &&
                        eligible.Contains(v))
                        edges.Add(v);
                }
            }
            fullEdges[idx] = edges;
        }

        cyclicWriteIndices = new HashSet<int>();
        var fullState = new Dictionary<int, int>();
        bool DfsFull(int u, HashSet<int> cyclic)
        {
            if (fullState.TryGetValue(u, out int st))
                return st == 1 || cyclic.Contains(u);
            fullState[u] = 1;
            bool reaches = false;
            foreach (int v in fullEdges[u])
            {
                if (DfsFull(v, cyclic)) reaches = true;
            }
            fullState[u] = 2;
            if (reaches) cyclic.Add(u);
            return reaches;
        }
        foreach (int idx in eligible)
        {
            if (!fullState.ContainsKey(idx))
                DfsFull(idx, cyclicWriteIndices);
        }
        bool propCyclic = true;
        while (propCyclic)
        {
            propCyclic = false;
            foreach (int idx in eligible)
            {
                if (cyclicWriteIndices.Contains(idx)) continue;
                foreach (int v in fullEdges[idx])
                {
                    if (cyclicWriteIndices.Contains(v))
                    {
                        cyclicWriteIndices.Add(idx);
                        propCyclic = true;
                        break;
                    }
                }
            }
        }

        // 4. Depth check for acyclic models
        var depths = new Dictionary<int, int>();
        int GetAcyclicDepth(int idx)
        {
            if (depths.TryGetValue(idx, out int cached)) return cached;
            int childMax = 0;
            foreach (var (_, dIdx) in allDerived[idx])
            {
                int dDepth = GetAcyclicDepth(dIdx);
                if (dDepth - 1 > childMax) childMax = dDepth - 1;
            }
            if (!IsAbstractOrInterface(plans[idx].Type))
            {
                foreach (DcMemberPlan member in plans[idx].Members)
                {
                    ITypeSymbol t = UnwrapDcNullable(member.MemberType);
                    int mDepth = 1;
                    if (IsDcDateTimeOffset(coreAssembly, t)) mDepth = 2;
                    else if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && eligible.Contains(nIdx))
                        mDepth = GetAcyclicDepth(nIdx);
                    else if (member.CollectionItemName is not null && TryGetDcCollectionItemType(t, out ITypeSymbol? itemType))
                    {
                        ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
                        if (IsDcDateTimeOffset(coreAssembly, itemActual)) mDepth = 3;
                        else if (itemActual is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int niIdx) && eligible.Contains(niIdx))
                            mDepth = 1 + GetAcyclicDepth(niIdx);
                        else mDepth = 2;
                    }
                    else if (TryGetDcFastDictionary(t, out _, out _, out ITypeSymbol dValType, out _))
                    {
                        ITypeSymbol valActual = UnwrapDcNullable(dValType);
                        if (IsDcDateTimeOffset(coreAssembly, valActual)) mDepth = 4;
                        else if (valActual is INamedTypeSymbol valNested && planByType.TryGetValue(valNested, out int nvIdx) && eligible.Contains(nvIdx))
                            mDepth = 2 + GetAcyclicDepth(nvIdx);
                        else mDepth = 3;
                    }
                    if (mDepth > childMax) childMax = mDepth;
                }
            }
            int res = 1 + childMax;
            depths[idx] = res;
            return res;
        }
        bool removedDeep = false;
        foreach (int idx in eligible.ToArray())
        {
            if (!cyclicWriteIndices.Contains(idx) && GetAcyclicDepth(idx) >= 60)
            {
                eligible.Remove(idx);
                removedDeep = true;
            }
        }
        if (removedDeep)
        {
            PruneToFixpoint();
            cyclicWriteIndices.IntersectWith(eligible);
        }

        polyWriteDerived = new Dictionary<int, List<(string Disc, int Idx)>>();
        var result = new List<int>();
        for (int i = 0; i < plans.Count; i++)
        {
            if (eligible.Contains(i))
            {
                result.Add(i);
                if (allDerived[i].Count > 0)
                    polyWriteDerived[i] = allDerived[i];
            }
        }
        return result;
    }

    private static List<int> ComputeDcFastReadPlans(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        Dictionary<INamedTypeSymbol, int> requests,
        bool canDcDto,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
        out Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived)
    {
        bool allowPolyRead = CoreAssemblyCache.Get(coreAssembly).CanEmitPolymorphicFastRead;
        var allDerived = new List<(string Disc, int Idx)>[plans.Count];
        for (int i = 0; i < plans.Count; i++)
            allDerived[i] = allowPolyRead ? GetDcConcreteDerived(plans[i], plans, planByType) : [];

        // Fixed-point elimination: start with all structurally eligible models and remove any referencing an ineligible model.
        var eligible = new HashSet<int>();
        for (int i = 0; i < plans.Count; i++)
        {
            DcModelPlan plan = plans[i];
            bool hasDerived = allDerived[i].Count > 0;
            if (!IsDcBaseModelEligible(coreAssembly, module, plan, requests, allowPolyRead, hasDerived)) continue;
            if (!IsAbstractOrInterface(plan.Type))
            {
                bool membersBasicOk = true;
                foreach (DcMemberPlan member in plan.Members)
                {
                    if (!member.HasSetter ||
                        IsUnsupportedFastNamespace(member.NamespaceUri) ||
                        (member.CollectionItemNamespace is { } ins && IsUnsupportedFastNamespace(ins)))
                    {
                        membersBasicOk = false;
                        break;
                    }
                    if (!IsDcReadTypeCandidate(coreAssembly, member.MemberType, member.CollectionItemName is not null, planByType, canDcDto, dcEnumPlans))
                    {
                        membersBasicOk = false;
                        break;
                    }
                }
                if (!membersBasicOk) continue;
            }
            eligible.Add(i);
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (int idx in eligible.ToArray())
            {
                bool keep = true;
                foreach (var (_, dIdx) in allDerived[idx])
                {
                    if (!eligible.Contains(dIdx)) { keep = false; break; }
                }
                if (keep && !IsAbstractOrInterface(plans[idx].Type))
                {
                    foreach (DcMemberPlan member in plans[idx].Members)
                    {
                        if (TryGetDcReadReferencedModel(member.MemberType, planByType, out int refIdx) &&
                            !eligible.Contains(refIdx))
                        {
                            keep = false;
                            break;
                        }
                    }
                }
                if (!keep)
                {
                    eligible.Remove(idx);
                    changed = true;
                }
            }
        }

        polyReadDerived = new Dictionary<int, List<(string Disc, int Idx)>>();
        var result = new List<int>();
        for (int i = 0; i < plans.Count; i++)
        {
            if (eligible.Contains(i))
            {
                result.Add(i);
                if (allDerived[i].Count > 0)
                    polyReadDerived[i] = allDerived[i];
            }
        }
        return result;
    }

    private static bool IsDcReadTypeCandidate(
        IAssemblySymbol coreAssembly,
        ITypeSymbol type,
        bool hasCollectionItemName,
        Dictionary<INamedTypeSymbol, int> planByType,
        bool canDcDto,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans)
    {
        ITypeSymbol t = UnwrapDcNullable(type);
        if (IsDcDateTimeOffset(coreAssembly, t)) return canDcDto;
        if (t is INamedTypeSymbol enumSym && dcEnumPlans.ContainsKey(enumSym)) return true;
        if (IsDcFastReadScalar(coreAssembly, t) || IsByteArray(t)) return true;
        if (t is INamedTypeSymbol nested && planByType.ContainsKey(nested)) return true;
        if (hasCollectionItemName && TryGetDcFastCollection(t, out ITypeSymbol? itemType, out _))
        {
            ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
            if (IsDcDateTimeOffset(coreAssembly, itemActual)) return canDcDto;
            if (itemActual is INamedTypeSymbol itemEnum && dcEnumPlans.ContainsKey(itemEnum)) return true;
            if (IsDcFastReadScalar(coreAssembly, itemActual) || IsByteArray(itemActual)) return true;
            if (itemActual is INamedTypeSymbol itemNested && planByType.ContainsKey(itemNested)) return true;
        }
        if (TryGetDcFastDictionary(t, out _, out ITypeSymbol dKeyType, out ITypeSymbol dValType, out _))
        {
            if (!IsDcFastDictionaryKeyReadEligible(coreAssembly, dKeyType, dcEnumPlans))
                return false;
            ITypeSymbol valActual = UnwrapDcNullable(dValType);
            if (IsDcDateTimeOffset(coreAssembly, valActual)) return canDcDto;
            if (valActual is INamedTypeSymbol valEnum && dcEnumPlans.ContainsKey(valEnum)) return true;
            if (IsDcFastReadScalar(coreAssembly, valActual) || IsByteArray(valActual)) return true;
            if (valActual is INamedTypeSymbol valNested && planByType.ContainsKey(valNested)) return true;
        }
        return false;
    }

    private static bool TryGetDcReadReferencedModel(ITypeSymbol type, Dictionary<INamedTypeSymbol, int> planByType, out int refIdx)
    {
        ITypeSymbol t = UnwrapDcNullable(type);
        if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out refIdx))
            return true;
        if (TryGetDcFastCollection(t, out ITypeSymbol? itemType, out _))
        {
            ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
            if (itemActual is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out refIdx))
                return true;
        }
        if (TryGetDcFastDictionary(t, out _, out _, out ITypeSymbol dValType, out _))
        {
            ITypeSymbol valActual = UnwrapDcNullable(dValType);
            if (valActual is INamedTypeSymbol valNested && planByType.TryGetValue(valNested, out refIdx))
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
                if (TryGetDcFastDictionary(member.MemberType, out _, out _, out _, out string entryName) &&
                    !XmlNameCharacters.IsFourthEditionNCName(entryName)) return true;
            }
        }
        return false;
    }

    private static string BuildDcCreateInstanceExpr(int modelIdx, DcModelPlan plan)
    {
        string modelFqn = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (plan.Type.TypeKind == TypeKind.Struct)
            return $"default({modelFqn})";
        IMethodSymbol? paramless = plan.Type.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
        if (paramless is not null && !NeedsDcUnsafeConstructor(plan.Type, paramless))
            return $"new {modelFqn}()";
        if (paramless is not null && !plan.Type.IsGenericType)
            return string.Create(CultureInfo.InvariantCulture, $"__xmlDcCtor_{modelIdx}()");
        return $"({modelFqn})global::System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof({modelFqn}))";
    }

    private static string BuildDcMemberGetExpr(int modelIdx, int memberIdx, DcModelPlan ownerPlan, DcMemberPlan member, string targetVar)
    {
        string receiver = SymbolEqualityComparer.Default.Equals(member.DeclaringType, ownerPlan.Type)
            ? targetVar
            : $"(({member.DeclaringType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}){targetVar})";
        string unsafeReceiver = member.DeclaringType.TypeKind == TypeKind.Struct ? "ref " + receiver : receiver;
        if (member.IsField)
            return member.GetterIsPublic
                ? $"{receiver}.{Escape(member.Symbol.Name)}"
                : string.Create(CultureInfo.InvariantCulture, $"__xmlDcField_{modelIdx}_{memberIdx}({unsafeReceiver})");
        return member.GetterIsPublic
            ? $"{receiver}.{Escape(member.Symbol.Name)}"
            : string.Create(CultureInfo.InvariantCulture, $"__xmlDcGet_{modelIdx}_{memberIdx}({unsafeReceiver})");
    }

    private static string BuildDcMemberSetStmt(int modelIdx, int memberIdx, DcModelPlan ownerPlan, DcMemberPlan member, string targetVar, string valueExpr)
    {
        string receiver = SymbolEqualityComparer.Default.Equals(member.DeclaringType, ownerPlan.Type)
            ? targetVar
            : $"(({member.DeclaringType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}){targetVar})";
        string unsafeReceiver = member.DeclaringType.TypeKind == TypeKind.Struct ? "ref " + receiver : receiver;
        if (member.IsField)
            return member.SetterIsPublic
                ? $"{receiver}.{Escape(member.Symbol.Name)} = {valueExpr};"
                : string.Create(CultureInfo.InvariantCulture, $"__xmlDcField_{modelIdx}_{memberIdx}({unsafeReceiver}) = {valueExpr};");
        return member.SetterIsPublic
            ? $"{receiver}.{Escape(member.Symbol.Name)} = {valueExpr};"
            : string.Create(CultureInfo.InvariantCulture, $"__xmlDcSet_{modelIdx}_{memberIdx}({unsafeReceiver}, {valueExpr});");
    }

    private static bool DcHasNonScalarWriteMembers(
        DcModelPlan plan,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> writeSet)
    {
        if (IsAbstractOrInterface(plan.Type)) return false;
        foreach (DcMemberPlan member in plan.Members)
        {
            ITypeSymbol u = UnwrapDcNullable(member.MemberType);
            if (TryGetDcCollectionItemType(u, out _) || TryGetDcFastDictionary(u, out _, out _, out _, out _))
                return true;
            if (u is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && writeSet.Contains(nIdx))
                return true;
        }
        return false;
    }

    private static HashSet<int> ComputeDcPolyScopeSet(
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> activeIndices,
        Dictionary<int, List<(string Disc, int Idx)>> polyDerived,
        bool isRead)
    {
        var scope = new HashSet<int>();
        if (polyDerived.Count == 0) return scope;
        var activeSet = new HashSet<int>(activeIndices);
        foreach (int polyIdx in polyDerived.Keys)
            scope.Add(polyIdx);

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (int idx in activeIndices)
            {
                bool idxIn = scope.Contains(idx);
                if (polyDerived.TryGetValue(idx, out var derivedList))
                {
                    foreach (var (_, dIdx) in derivedList)
                    {
                        if (idxIn && activeSet.Contains(dIdx) && scope.Add(dIdx))
                            changed = true;
                    }
                }
                if (IsAbstractOrInterface(plans[idx].Type)) continue;
                foreach (DcMemberPlan member in plans[idx].Members)
                {
                    bool hasRef = isRead
                        ? TryGetDcReadReferencedModel(member.MemberType, planByType, out int childIdx)
                        : TryGetDcWriteReferencedModel(member.MemberType, member.CollectionItemName is not null, planByType, out childIdx);
                    if (!hasRef || !activeSet.Contains(childIdx)) continue;
                    if (idxIn)
                    {
                        if (scope.Add(childIdx)) changed = true;
                    }
                    else if (scope.Contains(childIdx))
                    {
                        if (scope.Add(idx)) changed = true;
                        idxIn = true;
                    }
                }
            }
        }
        return scope;
    }

    private static void EmitDcPolyWriteScopeHelpers(StringBuilder b, bool supportsUtf8Literals)
    {
        string xsiNil = Utf8BytesExpr(" xsi:nil=\"true\"", supportsUtf8Literals);
        string xmlnsXsi = Utf8BytesExpr(" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals);
        string selfClose = Utf8BytesExpr(" />", supportsUtf8Literals);
        string closeOpen = Utf8BytesExpr("</", supportsUtf8Literals);

        b.AppendLine("private struct __DcPolyScope {");
        b.AppendLine("    public bool XsiInScope;");
        b.AppendLine("    private global::System.Collections.Generic.List<global::System.Collections.Generic.KeyValuePair<string, string>>? _syn;");
        b.AppendLine("    private global::System.Collections.Generic.List<object>? _activeCycles;");
        b.AppendLine("    public readonly bool HasSyntheticBindings => _syn is { Count: > 0 };");
        b.AppendLine("    public readonly int Count => _syn?.Count ?? 0;");
        b.AppendLine("    public readonly void Restore(int saved) { if (_syn is not null && _syn.Count > saved) _syn.RemoveRange(saved, _syn.Count - saved); }");
        b.AppendLine("    public void Push(string pfx, string ns) { (_syn ??= new()).Add(new(pfx, ns)); }");
        b.AppendLine("    public void PushCycle(object inst) {");
        b.AppendLine("        if (_activeCycles is { } list) {");
        b.AppendLine("            for (int i = 0; i < list.Count; i++) if (object.ReferenceEquals(list[i], inst)) throw new global::CoreXml.XmlProcessingException(\"A reference cycle was detected.\");");
        b.AppendLine("        }");
        b.AppendLine("        (_activeCycles ??= new()).Add(inst);");
        b.AppendLine("    }");
        b.AppendLine("    public readonly void PopCycle() { if (_activeCycles is { Count: > 0 } list) list.RemoveAt(list.Count - 1); }");
        b.AppendLine("    public readonly string? TryLookup(string ns, string defaultNs) {");
        b.AppendLine("        if (ns.Length == 0) return string.Empty;");
        b.AppendLine("        if (_syn is { Count: > 0 } s) {");
        b.AppendLine("            for (int i = s.Count - 1; i >= 0; i--) {");
        b.AppendLine("                if (string.Equals(s[i].Value, ns, global::System.StringComparison.Ordinal)) {");
        b.AppendLine("                    string cand = s[i].Key; bool shadowed = false;");
        b.AppendLine("                    for (int j = s.Count - 1; j > i; j--) if (string.Equals(s[j].Key, cand, global::System.StringComparison.Ordinal)) { shadowed = true; break; }");
        b.AppendLine("                    if (!shadowed) return cand;");
        b.AppendLine("                }");
        b.AppendLine("            }");
        b.AppendLine("        }");
        b.AppendLine("        return defaultNs.Length != 0 && string.Equals(ns, defaultNs, global::System.StringComparison.Ordinal) ? string.Empty : null;");
        b.AppendLine("    }");
        b.AppendLine("    public readonly string? TryLookupNonEmpty(string ns) {");
        b.AppendLine("        if (ns.Length == 0) return null;");
        b.AppendLine("        if (_syn is { Count: > 0 } s) {");
        b.AppendLine("            for (int i = s.Count - 1; i >= 0; i--) {");
        b.AppendLine("                if (s[i].Key.Length != 0 && string.Equals(s[i].Value, ns, global::System.StringComparison.Ordinal)) {");
        b.AppendLine("                    string cand = s[i].Key; bool shadowed = false;");
        b.AppendLine("                    for (int j = s.Count - 1; j > i; j--) if (string.Equals(s[j].Key, cand, global::System.StringComparison.Ordinal)) { shadowed = true; break; }");
        b.AppendLine("                    if (!shadowed) return cand;");
        b.AppendLine("                }");
        b.AppendLine("            }");
        b.AppendLine("        }");
        b.AppendLine("        return null;");
        b.AppendLine("    }");
        b.AppendLine("}");

        b.AppendLine("private static void __xmlDcOpenTag(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nameUtf8, string childNs, global::System.ReadOnlySpan<byte> childNsAttrUtf8, string parentNs, in __DcPolyScope scope, out string? dynPfx) {");
        b.AppendLine("    dynPfx = childNs.Length != 0 && scope.HasSyntheticBindings ? scope.TryLookupNonEmpty(childNs) : null;");
        b.AppendLine("    sb.WriteByte((byte)'<');");
        b.AppendLine("    if (dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, dynPfx); sb.WriteByte((byte)':'); }");
        b.AppendLine("    sb.Write(nameUtf8);");
        b.AppendLine("    if (dynPfx is null && !string.Equals(parentNs, childNs, global::System.StringComparison.Ordinal)) sb.Write(childNsAttrUtf8);");
        b.AppendLine("}");

        b.AppendLine("private static void __xmlDcCloseTag(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nameUtf8, string? dynPfx) {");
        b.Append("    sb.Write(").Append(closeOpen).AppendLine(");");
        b.AppendLine("    if (dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, dynPfx); sb.WriteByte((byte)':'); }");
        b.AppendLine("    sb.Write(nameUtf8); sb.WriteByte((byte)'>');");
        b.AppendLine("}");

        b.AppendLine("private static void __xmlDcNilTag(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nameUtf8, string childNs, global::System.ReadOnlySpan<byte> childNsAttrUtf8, string parentNs, in __DcPolyScope scope) {");
        b.AppendLine("    string? __dp = childNs.Length != 0 && scope.HasSyntheticBindings ? scope.TryLookupNonEmpty(childNs) : null;");
        b.AppendLine("    sb.WriteByte((byte)'<');");
        b.AppendLine("    if (__dp is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dp); sb.WriteByte((byte)':'); }");
        b.AppendLine("    sb.Write(nameUtf8);");
        b.Append("    sb.Write(").Append(xsiNil).AppendLine(");");
        b.Append("    if (!scope.XsiInScope) sb.Write(").Append(xmlnsXsi).AppendLine(");");
        b.AppendLine("    if (__dp is null && !string.Equals(parentNs, childNs, global::System.StringComparison.Ordinal)) sb.Write(childNsAttrUtf8);");
        b.Append("    sb.Write(").Append(selfClose).AppendLine(");");
        b.AppendLine("}");
    }

    private static void EmitDcPolyAllowlistCheck(
        StringBuilder b,
        int baseIdx,
        DcModelPlan basePlan,
        List<(string Disc, int Idx)> derivedList,
        List<DcModelPlan> plans,
        string valVar,
        string failStmt,
        string indent)
    {
        b.Append(indent).Append("var __rt = ((global::System.Object)").Append(valVar).AppendLine(").GetType();");
        b.Append(indent).Append("if (");
        bool first = true;
        if (!IsAbstractOrInterface(basePlan.Type))
        {
            b.Append("__rt != typeof(").Append(basePlan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append(')');
            first = false;
        }
        for (int i = 0; i < derivedList.Count; i++)
        {
            if (!first) b.Append(" && ");
            first = false;
            b.Append("__rt != typeof(").Append(plans[derivedList[i].Idx].Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append(')');
        }
        b.Append(") ").AppendLine(failStmt);
    }

    private static void EmitDcPolyWriteMethod(
        StringBuilder b,
        int baseIdx,
        List<DcModelPlan> plans,
        List<(string Disc, int Idx)> derivedList,
        HashSet<int> cyclicWriteIndices,
        bool supportIndentation,
        bool supportsUtf8Literals)
    {
        DcModelPlan basePlan = plans[baseIdx];
        string baseFqn = basePlan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        bool hasConcreteBase = !IsAbstractOrInterface(basePlan.Type);
        string xmlnsD2p1 = Utf8BytesExpr(" xmlns:d2p1=\"", supportsUtf8Literals);
        string xsiTypePfx = Utf8BytesExpr(" xsi:type=\"", supportsUtf8Literals);
        string xmlnsXsi = Utf8BytesExpr(" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals);
        string xmlnsDef = Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals);
        string selfClose = Utf8BytesExpr(" />", supportsUtf8Literals);

        b.Append("private bool __xmlDcWritePoly_").Append(baseIdx)
            .Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(baseFqn)
            .AppendLine(" o, global::System.ReadOnlySpan<byte> __nameUtf8, string __elemNs, string __parentNs, bool __isRoot, int __depth, ref __DcPolyScope __dcScope) {");
        b.AppendLine("    if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
        b.AppendLine("    var __rt = ((global::System.Object)o).GetType();");
        b.AppendLine("    int __savedSyn = __dcScope.Count;");
        b.AppendLine("    bool __savedXsi = __dcScope.XsiInScope;");
        b.AppendLine("    try {");
        b.AppendLine("        string? __dynPfx = !__isRoot && __elemNs.Length != 0 && __dcScope.HasSyntheticBindings ? __dcScope.TryLookupNonEmpty(__elemNs) : null;");
        b.AppendLine("        bool __includeNsDecl = __dynPfx is null && (__isRoot ? __elemNs.Length != 0 : !string.Equals(__elemNs, __parentNs, global::System.StringComparison.Ordinal));");
        b.AppendLine("        string __elemDefaultNs = __dynPfx is not null ? __parentNs : __elemNs;");

        void EmitBranch(int targetIdx, string? disc, bool isFirst)
        {
            DcModelPlan targetPlan = plans[targetIdx];
            string targetFqn = targetPlan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            bool targetNeedsDepth = supportIndentation || cyclicWriteIndices.Contains(targetIdx);
            b.Append(isFirst ? "        if (" : "        else if (")
                .Append("__rt == typeof(").Append(targetFqn).AppendLine(")) {");
            b.Append("            var __dv = (").Append(targetFqn).AppendLine(")o;");
            b.AppendLine("            sb.WriteByte((byte)'<');");
            b.AppendLine("            if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
            b.AppendLine("            sb.Write(__nameUtf8);");
            if (disc is not null)
            {
                string dNs = targetPlan.NamespaceUri;
                string dNsEsc = EscapeXmlAttribute(dNs);
                b.AppendLine("            string? __vp = null;");
                if (dNs.Length != 0)
                {
                    b.Append("            string? __ex = __dcScope.TryLookup(").Append(Literal(dNs)).AppendLine(", __elemDefaultNs);");
                    b.AppendLine("            if (__ex is not null) { if (__ex.Length != 0) __vp = __ex; }");
                    b.Append("            else if (!string.Equals(").Append(Literal(dNs)).AppendLine(", __elemNs, global::System.StringComparison.Ordinal)) {");
                    b.Append("                sb.Write(").Append(xmlnsD2p1).Append("); sb.Write(").Append(Utf8BytesExpr(dNsEsc, supportsUtf8Literals)).AppendLine("); sb.WriteByte((byte)'\"');");
                    b.Append("                __dcScope.Push(\"d2p1\", ").Append(Literal(dNs)).AppendLine(");");
                    b.AppendLine("                __vp = \"d2p1\";");
                    b.AppendLine("            }");
                }
                b.Append("            sb.Write(").Append(xsiTypePfx).AppendLine(");");
                b.AppendLine("            if (__vp is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __vp); sb.WriteByte((byte)':'); }");
                b.Append("            sb.Write(").Append(Utf8BytesExpr(disc, supportsUtf8Literals)).AppendLine("); sb.WriteByte((byte)'\"');");
                b.Append("            if (!__dcScope.XsiInScope) { sb.Write(").Append(xmlnsXsi).AppendLine("); __dcScope.XsiInScope = true; }");
            }
            b.Append("            if (__includeNsDecl) { sb.Write(").Append(xmlnsDef).AppendLine("); if (__elemNs.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __elemNs); sb.WriteByte((byte)'\"'); }");
            b.AppendLine("            int __tagEnd = sb.Length;");
            b.AppendLine("            sb.WriteByte((byte)'>');");
            b.Append("            if (!__xmlDcWrite_").Append(targetIdx).Append("(ref sb, __dv")
                .Append(targetNeedsDepth ? ", __depth" : "")
                .AppendLine(", __elemDefaultNs, ref __dcScope)) return false;");
            b.AppendLine("            if (sb.Length > __tagEnd + 1) __xmlDcCloseTag(ref sb, __nameUtf8, __dynPfx);");
            b.Append("            else { sb.Length = __tagEnd; sb.Write(").Append(selfClose).AppendLine("); }");
            b.AppendLine("            return true;");
            b.AppendLine("        }");
        }

        bool firstBranch = true;
        if (hasConcreteBase)
        {
            EmitBranch(baseIdx, disc: null, isFirst: true);
            firstBranch = false;
        }
        for (int i = 0; i < derivedList.Count; i++)
        {
            EmitBranch(derivedList[i].Idx, derivedList[i].Disc, isFirst: firstBranch);
            firstBranch = false;
        }
        b.AppendLine("        throw new global::System.NotSupportedException(__isRoot ? \"Runtime root type is not explicitly registered.\" : \"Runtime type is not explicitly registered.\");");
        b.AppendLine("    } finally {");
        b.AppendLine("        __dcScope.Restore(__savedSyn);");
        b.AppendLine("        __dcScope.XsiInScope = __savedXsi;");
        b.AppendLine("    }");
        b.AppendLine("}");
    }

    private static bool CanEmitDcPolySmallPipeCheck(
        IAssemblySymbol coreAssembly,
        int idx,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> writeSet,
        Dictionary<int, List<(string Disc, int Idx)>> polyWriteDerived,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
        HashSet<int> visiting)
    {
        if (!visiting.Add(idx))
            return true;
        try
        {
            if (polyWriteDerived.TryGetValue(idx, out var derivedList))
            {
                for (int i = 0; i < derivedList.Count; i++)
                {
                    if (!CanEmitDcPolySmallPipeCheck(coreAssembly, derivedList[i].Idx, plans, planByType, writeSet, polyWriteDerived, dcEnumPlans, visiting))
                        return false;
                }
            }
            if (IsAbstractOrInterface(plans[idx].Type))
                return true;
            foreach (DcMemberPlan member in plans[idx].Members)
            {
                ITypeSymbol u = UnwrapDcNullable(member.MemberType);
                if (u is INamedTypeSymbol enumSym && dcEnumPlans.TryGetValue(enumSym, out var ep) && ep.MaxFormattedUtf8Bytes > 2048)
                    return false;
                if (u is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && writeSet.Contains(nIdx))
                {
                    if (!CanEmitDcPolySmallPipeCheck(coreAssembly, nIdx, plans, planByType, writeSet, polyWriteDerived, dcEnumPlans, visiting))
                        return false;
                }
                else if (TryGetDcCollectionItemType(u, out ITypeSymbol? itemType))
                {
                    ITypeSymbol ia = UnwrapDcNullable(itemType!);
                    if (IsDcPipeBinaryScalar(coreAssembly, ia)) return false;
                    if (ia is INamedTypeSymbol ien && dcEnumPlans.TryGetValue(ien, out var iep) && iep.MaxFormattedUtf8Bytes > 512) return false;
                    if (ia is INamedTypeSymbol inested && planByType.TryGetValue(inested, out int niIdx) && writeSet.Contains(niIdx))
                    {
                        if (!CanEmitDcPolySmallPipeCheck(coreAssembly, niIdx, plans, planByType, writeSet, polyWriteDerived, dcEnumPlans, visiting))
                            return false;
                    }
                }
                else if (TryGetDcFastDictionary(u, out _, out ITypeSymbol dk, out ITypeSymbol dv, out _))
                {
                    ITypeSymbol ka = UnwrapDcNullable(dk);
                    if (IsDcPipeBinaryScalar(coreAssembly, ka)) return false;
                    if (ka is INamedTypeSymbol ken && dcEnumPlans.TryGetValue(ken, out var kep) && kep.MaxFormattedUtf8Bytes > 512) return false;
                    ITypeSymbol va = UnwrapDcNullable(dv);
                    if (IsDcPipeBinaryScalar(coreAssembly, va)) return false;
                    if (va is INamedTypeSymbol ven && dcEnumPlans.TryGetValue(ven, out var vep) && vep.MaxFormattedUtf8Bytes > 512) return false;
                    if (va is INamedTypeSymbol vnested && planByType.TryGetValue(vnested, out int nvIdx) && writeSet.Contains(nvIdx))
                    {
                        if (!CanEmitDcPolySmallPipeCheck(coreAssembly, nvIdx, plans, planByType, writeSet, polyWriteDerived, dcEnumPlans, visiting))
                            return false;
                    }
                }
            }
            return true;
        }
        finally
        {
            visiting.Remove(idx);
        }
    }

    private static void EmitDcPolySmallPipeHelpers(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        int idx,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> writeSet,
        Dictionary<int, List<(string Disc, int Idx)>> polyWriteDerived)
    {
        DcModelPlan plan = plans[idx];
        string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        bool isStruct = plan.Type.TypeKind == TypeKind.Struct;
        string paramMod = DcWriteUsesInParam(plan) ? "in " : "";

        if (!IsAbstractOrInterface(plan.Type))
        {
            b.Append("private static bool __xmlDcIsSmallPipeConcrete_").Append(idx).Append('(').Append(paramMod).Append(full).AppendLine(" o, ref int __rem, int __d) {");
            b.AppendLine("    if (__d > 32 || (__rem -= 64) <= 0) return false;");
            int tmp = 0;
            for (int m = 0; m < plan.Members.Count; m++)
            {
                DcMemberPlan member = plan.Members[m];
                string getExpr = BuildDcMemberGetExpr(idx, m, plan, member, "o");
                EmitDcPolyPipeValueCheck(b, coreAssembly, member.MemberType, getExpr, plans, planByType, writeSet, polyWriteDerived, ref tmp, "    ");
            }
            b.AppendLine("    return true;");
            b.AppendLine("}");
        }

        if (polyWriteDerived.TryGetValue(idx, out var derivedList))
        {
            b.Append("private static bool __xmlDcIsSmallPipePoly_").Append(idx).Append('(').Append(full).AppendLine(" o, ref int __rem, int __d) {");
            b.AppendLine("    if (__d > 32 || (__rem -= 128) <= 0) return false;");
            b.AppendLine("    var __rt = ((global::System.Object)o).GetType();");
            bool first = true;
            if (!IsAbstractOrInterface(plan.Type))
            {
                b.Append("    if (__rt == typeof(").Append(full).Append(")) return __xmlDcIsSmallPipeConcrete_").Append(idx).AppendLine("(o, ref __rem, __d);");
                first = false;
            }
            for (int i = 0; i < derivedList.Count; i++)
            {
                int dIdx = derivedList[i].Idx;
                string dFqn = plans[dIdx].Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                b.Append(first ? "    if (" : "    else if (").Append("__rt == typeof(").Append(dFqn).Append(")) return __xmlDcIsSmallPipeConcrete_")
                    .Append(dIdx).Append("((").Append(dFqn).AppendLine(")o, ref __rem, __d);");
                first = false;
            }
            b.AppendLine("    return false;");
            b.AppendLine("}");
        }
    }

    private static void EmitDcPolyPipeValueCheck(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        ITypeSymbol memberType,
        string expr,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> writeSet,
        Dictionary<int, List<(string Disc, int Idx)>> polyWriteDerived,
        ref int tmp,
        string indent)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        ITypeSymbol u = UnwrapDcNullable(memberType);
        bool isNullableVal = IsNullableValueType(memberType);
        string id = (tmp++).ToString(CultureInfo.InvariantCulture);

        if (u.SpecialType == SpecialType.System_String)
        {
            b.Append(indent).Append("if (").Append(expr).Append(" is { } __ds").Append(id).Append(") { if (__ds").Append(id).Append(".Length > 2048 || (__rem -= __ds").Append(id).AppendLine(".Length) <= 0) return false; }");
            return;
        }
        if (IsByteArray(u))
        {
            b.Append(indent).Append("if (").Append(expr).AppendLine(" is { Length: > 2048 }) return false;");
            return;
        }
        if (u is INamedTypeSymbol nu && core.IsUriType(nu))
        {
            b.Append(indent).Append("if (").Append(expr).Append(" is { } __du").Append(id).Append(" && __du").Append(id).AppendLine(".OriginalString.Length > 2048) return false;");
            return;
        }
        if (u is INamedTypeSymbol nh && core.IsXmlHexBinaryType(nh))
        {
            b.Append(indent).Append(isNullableVal ? $"if ({expr} is {{ }} __dh{id} && __dh{id}.Bytes.Length > 1024) return false;" : $"if ({expr}.Bytes.Length > 1024) return false;").AppendLine();
            return;
        }
        if (u is INamedTypeSymbol nm && (core.IsMemoryByteType(nm) || core.IsReadOnlyMemoryByteType(nm)))
        {
            b.Append(indent).Append(isNullableVal ? $"if ({expr} is {{ }} __dm{id} && __dm{id}.Length > 2048) return false;" : $"if ({expr}.Length > 2048) return false;").AppendLine();
            return;
        }
        if (u is INamedTypeSymbol ns && core.IsArraySegmentByteType(ns))
        {
            b.Append(indent).Append(isNullableVal ? $"if ({expr} is {{ }} __da{id} && __da{id}.Count > 2048) return false;" : $"if ({expr}.Count > 2048) return false;").AppendLine();
            return;
        }
        if (u is INamedTypeSymbol nb && core.IsBigIntegerType(nb))
        {
            b.Append(indent).Append(isNullableVal ? $"if ({expr} is {{ }} __db{id} && __db{id}.GetBitLength() > 12000) return false;" : $"if ({expr}.GetBitLength() > 12000) return false;").AppendLine();
            return;
        }
        if (u is INamedTypeSymbol ntz && core.IsTimeZoneInfoType(ntz))
        {
            b.Append(indent).Append("if (").Append(expr).Append(" is { } __dt").Append(id).Append(" && __dt").Append(id).AppendLine(".Id.Length > 128) return false;");
            return;
        }
        if (u is INamedTypeSymbol nci && core.IsCultureInfoType(nci))
        {
            b.Append(indent).Append("if (").Append(expr).Append(" is { } __dc").Append(id).Append(" && __dc").Append(id).AppendLine(".Name.Length > 128) return false;");
            return;
        }
        if (u is INamedTypeSymbol nqn && core.IsQualifiedNameType(nqn))
        {
            b.Append(indent).Append("if (").Append(expr).Append(" is { } __dq").Append(id).Append(" && (__dq").Append(id).Append(".Name.Length > 1024 || __dq").Append(id).AppendLine(".Namespace.Length > 2048)) return false;");
            return;
        }
        if (u is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && writeSet.Contains(nIdx))
        {
            string nv = "__dn" + id;
            if (polyWriteDerived.ContainsKey(nIdx))
            {
                b.Append(indent).Append("if (").Append(expr).Append(" is { } ").Append(nv).Append(" && !__xmlDcIsSmallPipePoly_").Append(nIdx).Append('(').Append(nv).AppendLine(", ref __rem, __d + 1)) return false;");
            }
            else if (nested.TypeKind == TypeKind.Struct)
            {
                string mod = DcWriteUsesInParam(plans[nIdx]) ? "in " : "";
                if (isNullableVal)
                    b.Append(indent).Append("if (").Append(expr).Append(" is { } ").Append(nv).Append(" && !__xmlDcIsSmallPipeConcrete_").Append(nIdx).Append('(').Append(mod).Append(nv).AppendLine(", ref __rem, __d + 1)) return false;");
                else
                    b.Append(indent).Append("{ var ").Append(nv).Append(" = ").Append(expr).Append("; if (!__xmlDcIsSmallPipeConcrete_").Append(nIdx).Append('(').Append(mod).Append(nv).AppendLine(", ref __rem, __d + 1)) return false; }");
            }
            else
            {
                string nFqn = nested.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                b.Append(indent).Append("if (").Append(expr).Append(" is { } ").Append(nv).Append(") { if (((global::System.Object)").Append(nv).Append(").GetType() != typeof(").Append(nFqn).Append(") || !__xmlDcIsSmallPipeConcrete_").Append(nIdx).Append('(').Append(nv).AppendLine(", ref __rem, __d + 1)) return false; }");
            }
            return;
        }
        if (TryGetDcCollectionItemType(u, out ITypeSymbol? colItem))
        {
            string cv = "__dcol" + id;
            string iv = "__dit" + id;
            bool isImm = u is INamedTypeSymbol cn && cn.IsGenericType && string.Equals(cn.OriginalDefinition.ToDisplayString(), "System.Collections.Immutable.ImmutableArray<T>", StringComparison.Ordinal);
            if (isImm)
            {
                if (isNullableVal)
                    b.Append(indent).Append("if (").Append(expr).Append(" is { } ").Append(cv).Append(") { if (").Append(cv).Append(".IsDefault || ").Append(cv).Append(".Length > 32) return false; foreach (var ").Append(iv).Append(" in ").Append(cv).AppendLine(") {");
                else
                    b.Append(indent).Append("{ var ").Append(cv).Append(" = ").Append(expr).Append("; if (").Append(cv).Append(".IsDefault || ").Append(cv).Append(".Length > 32) return false; foreach (var ").Append(iv).Append(" in ").Append(cv).AppendLine(") {");
            }
            else
            {
                b.Append(indent).Append("if (").Append(expr).Append(" is { } ").Append(cv).Append(") { int ").Append(cv).Append("n = 0; foreach (var ").Append(iv).Append(" in ").Append(cv).Append(") { if (++").Append(cv).AppendLine("n > 32) return false;");
            }
            EmitDcPolyPipeValueCheck(b, coreAssembly, colItem!, iv, plans, planByType, writeSet, polyWriteDerived, ref tmp, indent + "    ");
            b.Append(indent).AppendLine("} }");
            return;
        }
        if (TryGetDcFastDictionary(u, out _, out ITypeSymbol dk, out ITypeSymbol dv, out _))
        {
            string dd = "__ddict" + id;
            string kv = "__dkv" + id;
            b.Append(indent).Append("if (").Append(expr).Append(" is { } ").Append(dd).Append(") { if (").Append(dd).Append(".Count > 32) return false; foreach (var ").Append(kv).Append(" in ").Append(dd).AppendLine(") {");
            EmitDcPolyPipeValueCheck(b, coreAssembly, dk, kv + ".Key", plans, planByType, writeSet, polyWriteDerived, ref tmp, indent + "    ");
            EmitDcPolyPipeValueCheck(b, coreAssembly, dv, kv + ".Value", plans, planByType, writeSet, polyWriteDerived, ref tmp, indent + "    ");
            b.Append(indent).AppendLine("} }");
        }
    }

    private static void EmitDcFastWriteSection(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> fastWriteIndices,
        HashSet<int> cyclicWriteIndices,
        Dictionary<int, List<(string Disc, int Idx)>> polyWriteDerived,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
        List<DcFastEnumPlan> writeUsedEnums,
        HashSet<int> modelsUsingDto,
        HashSet<int> modelsUsingEnums,
        HashSet<int> modelsUsingDicts,
        string editionCheck,
        bool supportsUtf8Literals)
    {
        var writeSet = new HashSet<int>(fastWriteIndices);
        bool hasDcPolyWrite = polyWriteDerived.Count > 0;
        var polyWriteScopeSet = ComputeDcPolyScopeSet(plans, planByType, fastWriteIndices, polyWriteDerived, isRead: false);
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

        foreach (DcFastEnumPlan ep in writeUsedEnums)
            EmitDcFastEnumWriteHelper(b, ep, supportsUtf8Literals);

        if (supportIndentation)
        {
            b.AppendLine("private void __xmlDcAppendLayout(ref global::CoreXml.Internal.FastUtf8Buffer sb, int depth) {");
            b.AppendLine("    if (Options.IndentSize == 0 || depth == 0) { sb.WriteNewLine(Options.NewLine); return; }");
            b.AppendLine("    sb.WriteNewLineAndIndent(Options.NewLine, Options.IndentCharacter, depth * Options.IndentSize);");
            b.AppendLine("}");
        }

        if (hasDcPolyWrite)
            EmitDcPolyWriteScopeHelpers(b, supportsUtf8Literals);

        foreach (int idx in fastWriteIndices)
        {
            if (!IsAbstractOrInterface(plans[idx].Type))
                EmitDcWriteModelMethod(b, coreAssembly, idx, plans, planByType, writeSet, cyclicWriteIndices, polyWriteDerived, polyWriteScopeSet, dcEnumPlans, supportIndentation, supportsUtf8Literals);
            if (polyWriteDerived.TryGetValue(idx, out var derivedList))
                EmitDcPolyWriteMethod(b, idx, plans, derivedList, cyclicWriteIndices, supportIndentation, supportsUtf8Literals);
        }

        string writeGuardPrefix = editionCheck +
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
            (supportIndentation ? "" : "Options.WriteIndented || ");

        bool anyWriteDto = fastWriteIndices.Exists(modelsUsingDto.Contains);
        bool anyWriteEnum = fastWriteIndices.Exists(modelsUsingEnums.Contains);
        bool anyWriteDict = fastWriteIndices.Exists(modelsUsingDicts.Contains);
        string convCall = "__xmlDcAreConvertersSafe(Options.Converters, " +
            (anyWriteDto ? "out bool __hasDcDto" : "out _") + ", " +
            (anyWriteEnum ? "out bool __hasDcEnums" : "out _") + ", " +
            (anyWriteDict ? "out bool __hasDcDicts" : "out _") + ")";

        if (CoreAssemblyCache.Get(coreAssembly).CanEmitTypedFastPathInterface)
        {
            foreach (int idx in fastWriteIndices)
            {
                DcModelPlan plan = plans[idx];
                if (plan.Type.TypeKind != TypeKind.Struct) continue;
                string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                string nsAttr = plan.NamespaceUri.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(plan.NamespaceUri) + "\"";
                string vArg = DcWriteUsesInParam(plan) ? "in __v" : "__v";
                bool inScope = polyWriteScopeSet.Contains(idx);
                bool hasDepth = supportIndentation || cyclicWriteIndices.Contains(idx);
                string localConvCall = "__xmlDcAreConvertersSafe(Options.Converters, " +
                    (modelsUsingDto.Contains(idx) ? "out bool __hasDcDto" : "out _") + ", " +
                    (modelsUsingEnums.Contains(idx) ? "out bool __hasDcEnums" : "out _") + ", " +
                    (modelsUsingDicts.Contains(idx) ? "out bool __hasDcDicts" : "out _") + ")";

                b.Append("private bool __xmlDcTrySerializeTypedCore_").Append(idx).Append("(in ").Append(full).AppendLine(" __v, ref global::CoreXml.Internal.FastUtf8Buffer sb) {");
                b.Append("    if (").Append(writeGuardPrefix).Append('!').Append(localConvCall).AppendLine(") return false;");
                if (inScope)
                    b.AppendLine("    if (!Options.UseXsiTypeDiscriminator) return false;");
                if (modelsUsingDto.Contains(idx))
                    b.AppendLine("    if (!__hasDcDto) return false;");
                if (modelsUsingEnums.Contains(idx))
                    b.AppendLine("    if (!__hasDcEnums) return false;");
                if (modelsUsingDicts.Contains(idx))
                    b.AppendLine("    if (!__hasDcDicts || Options.WriteIndented) return false;");
                if (inScope)
                    b.AppendLine("    var __dcScope = new __DcPolyScope();");
                b.Append("    sb.Write(").Append(Utf8BytesExpr("<" + plan.WireName + nsAttr + ">", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("    int __bodyC = sb.Length;");
                b.Append("    if (!__xmlDcWrite_").Append(idx).Append("(ref sb, ").Append(vArg).Append(hasDepth ? ", 0" : "")
                    .Append(", ").Append(Literal(plan.NamespaceUri)).Append(inScope ? ", ref __dcScope" : "").AppendLine(")) return false;");
                b.Append("    if (sb.Length > __bodyC) sb.Write(").Append(Utf8BytesExpr("</" + plan.WireName + ">", supportsUtf8Literals)).AppendLine(");");
                b.Append("    else { sb.Length = __bodyC - 1; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                b.AppendLine("    return true;");
                b.AppendLine("}");

                b.Append("private bool __xmlDcTrySerializeTypedNullCore_").Append(idx).Append("(in ").Append(full).AppendLine("? __nv, ref global::CoreXml.Internal.FastUtf8Buffer sb) {");
                b.Append("    if (").Append(writeGuardPrefix).Append('!').Append(localConvCall).AppendLine(") return false;");
                if (inScope)
                    b.AppendLine("    if (!Options.UseXsiTypeDiscriminator) return false;");
                if (modelsUsingDto.Contains(idx))
                    b.AppendLine("    if (!__hasDcDto) return false;");
                if (modelsUsingEnums.Contains(idx))
                    b.AppendLine("    if (!__hasDcEnums) return false;");
                if (modelsUsingDicts.Contains(idx))
                    b.AppendLine("    if (!__hasDcDicts || Options.WriteIndented) return false;");
                b.Append("    if (!__nv.HasValue) { sb.Write(").Append(Utf8BytesExpr("<" + plan.WireName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttr + " />", supportsUtf8Literals)).AppendLine("); return true; }");
                b.AppendLine("    var __v = __nv.Value;");
                if (inScope)
                    b.AppendLine("    var __dcScope = new __DcPolyScope();");
                b.Append("    sb.Write(").Append(Utf8BytesExpr("<" + plan.WireName + nsAttr + ">", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("    int __bodyC = sb.Length;");
                b.Append("    if (!__xmlDcWrite_").Append(idx).Append("(ref sb, ").Append(vArg).Append(hasDepth ? ", 0" : "")
                    .Append(", ").Append(Literal(plan.NamespaceUri)).Append(inScope ? ", ref __dcScope" : "").AppendLine(")) return false;");
                b.Append("    if (sb.Length > __bodyC) sb.Write(").Append(Utf8BytesExpr("</" + plan.WireName + ">", supportsUtf8Literals)).AppendLine(");");
                b.Append("    else { sb.Length = __bodyC - 1; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                b.AppendLine("    return true;");
                b.AppendLine("}");
            }
        }

        b.AppendLine("private bool __xmlDcTrySerializeCore(global::System.Type type, global::System.Object? value, ref global::CoreXml.Internal.FastUtf8Buffer sb) {");
        b.Append("    if (").Append(writeGuardPrefix).Append('!').Append(convCall).AppendLine(") return false;");
        foreach (int idx in fastWriteIndices)
        {
            DcModelPlan plan = plans[idx];
            string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string nsAttr = plan.NamespaceUri.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(plan.NamespaceUri) + "\"";
            bool isModelStruct = plan.Type.TypeKind == TypeKind.Struct;
            bool inScope = polyWriteScopeSet.Contains(idx);
            bool hasDepth = supportIndentation || cyclicWriteIndices.Contains(idx);

            if (polyWriteDerived.TryGetValue(idx, out var derivedList))
            {
                b.Append("    if (type == typeof(").Append(full).AppendLine(")) {");
                b.AppendLine("        if (!Options.UseXsiTypeDiscriminator) return false;");
                if (modelsUsingDto.Contains(idx))
                    b.AppendLine("        if (!__hasDcDto) return false;");
                if (modelsUsingEnums.Contains(idx))
                    b.AppendLine("        if (!__hasDcEnums) return false;");
                if (modelsUsingDicts.Contains(idx))
                    b.AppendLine("        if (!__hasDcDicts || Options.WriteIndented) return false;");
                b.Append("        if (value is null) { sb.Write(").Append(Utf8BytesExpr("<" + plan.WireName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttr + " />", supportsUtf8Literals)).AppendLine("); return true; }");
                b.Append("        if (value is not ").Append(full).AppendLine(" __v) return false;");
                EmitDcPolyAllowlistCheck(b, idx, plan, derivedList, plans, "__v", "return false;", "        ");
                b.AppendLine("        var __dcScope = new __DcPolyScope();");
                b.Append("        return __xmlDcWritePoly_").Append(idx).Append("(ref sb, __v, ")
                    .Append(Utf8BytesExpr(plan.WireName, supportsUtf8Literals)).Append(", ")
                    .Append(Literal(plan.NamespaceUri)).AppendLine(", string.Empty, true, 0, ref __dcScope);");
                b.AppendLine("    }");
                continue;
            }

            string vArg = DcWriteUsesInParam(plan) ? "in __v" : "__v";
            b.Append("    if (type == typeof(").Append(full).AppendLine(")) {");
            if (inScope)
                b.AppendLine("        if (!Options.UseXsiTypeDiscriminator) return false;");
            if (modelsUsingDto.Contains(idx))
                b.AppendLine("        if (!__hasDcDto) return false;");
            if (modelsUsingEnums.Contains(idx))
                b.AppendLine("        if (!__hasDcEnums) return false;");
            if (modelsUsingDicts.Contains(idx))
                b.AppendLine("        if (!__hasDcDicts || Options.WriteIndented) return false;");
            if (isModelStruct)
            {
                b.Append("        if (value is not ").Append(full).AppendLine(" __v) return false;");
            }
            else
            {
                b.Append("        var __v = value as ").Append(full).AppendLine(";");
                b.Append("        if (__v is null || ((global::System.Object)__v).GetType() != typeof(").Append(full).AppendLine(")) return false;");
            }
            if (inScope)
                b.AppendLine("        var __dcScope = new __DcPolyScope();");
            b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + plan.WireName + nsAttr + ">", supportsUtf8Literals)).AppendLine(");");
            b.AppendLine("        int __bodyC = sb.Length;");
            b.Append("        if (!__xmlDcWrite_").Append(idx).Append("(ref sb, ").Append(vArg).Append(hasDepth ? ", 0" : "")
                .Append(", ").Append(Literal(plan.NamespaceUri)).Append(inScope ? ", ref __dcScope" : "").AppendLine(")) return false;");
            b.Append("        if (sb.Length > __bodyC) sb.Write(").Append(Utf8BytesExpr("</" + plan.WireName + ">", supportsUtf8Literals)).AppendLine(");");
            b.Append("        else { sb.Length = __bodyC - 1; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            b.AppendLine("        return true;");
            b.AppendLine("    }");
            if (isModelStruct)
            {
                b.Append("    if (type == typeof(").Append(full).AppendLine("?)) {");
                if (inScope)
                    b.AppendLine("        if (!Options.UseXsiTypeDiscriminator) return false;");
                if (modelsUsingDto.Contains(idx))
                    b.AppendLine("        if (!__hasDcDto) return false;");
                if (modelsUsingEnums.Contains(idx))
                    b.AppendLine("        if (!__hasDcEnums) return false;");
                if (modelsUsingDicts.Contains(idx))
                    b.AppendLine("        if (!__hasDcDicts || Options.WriteIndented) return false;");
                b.Append("        if (value is null) { sb.Write(").Append(Utf8BytesExpr("<" + plan.WireName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttr + " />", supportsUtf8Literals)).AppendLine("); return true; }");
                b.Append("        if (value is not ").Append(full).AppendLine(" __v) return false;");
                if (inScope)
                    b.AppendLine("        var __dcScope = new __DcPolyScope();");
                b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + plan.WireName + nsAttr + ">", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("        int __bodyC = sb.Length;");
                b.Append("        if (!__xmlDcWrite_").Append(idx).Append("(ref sb, ").Append(vArg).Append(hasDepth ? ", 0" : "")
                    .Append(", ").Append(Literal(plan.NamespaceUri)).Append(inScope ? ", ref __dcScope" : "").AppendLine(")) return false;");
                b.Append("        if (sb.Length > __bodyC) sb.Write(").Append(Utf8BytesExpr("</" + plan.WireName + ">", supportsUtf8Literals)).AppendLine(");");
                b.Append("        else { sb.Length = __bodyC - 1; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                b.AppendLine("        return true;");
                b.AppendLine("    }");
            }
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
            var hasNestedCollectionsOrBytes = ComputeDcModelsWithCollectionsOrBytes(coreAssembly, plans, planByType, fastWriteIndices, writeSet, dcEnumPlans);
            var pipeIndices = new List<int>();
            var polyPipeIndices = new List<int>();
            foreach (int idx in fastWriteIndices)
            {
                if (polyWriteScopeSet.Contains(idx))
                {
                    if (CanEmitDcPolySmallPipeCheck(coreAssembly, idx, plans, planByType, writeSet, polyWriteDerived, dcEnumPlans, new HashSet<int>()))
                        polyPipeIndices.Add(idx);
                }
                else if (!DcPlanHasDeepCollectionsOrBytes(coreAssembly, plans[idx], planByType, hasNestedCollectionsOrBytes, dcEnumPlans))
                {
                    pipeIndices.Add(idx);
                }
            }
            if (polyPipeIndices.Count > 0)
            {
                var helperSet = new HashSet<int>();
                var queue = new Queue<int>();
                foreach (int pi in polyPipeIndices)
                    if (helperSet.Add(pi)) queue.Enqueue(pi);
                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    if (polyWriteDerived.TryGetValue(cur, out var dl))
                        foreach (var (_, dIdx) in dl)
                            if (writeSet.Contains(dIdx) && helperSet.Add(dIdx)) queue.Enqueue(dIdx);
                    if (!IsAbstractOrInterface(plans[cur].Type))
                    {
                        foreach (DcMemberPlan member in plans[cur].Members)
                        {
                            if (TryGetDcWriteReferencedModel(member.MemberType, member.CollectionItemName is not null, planByType, out int childIdx) &&
                                writeSet.Contains(childIdx) && helperSet.Add(childIdx))
                                queue.Enqueue(childIdx);
                        }
                    }
                }
                foreach (int idx in fastWriteIndices)
                {
                    if (helperSet.Contains(idx))
                        EmitDcPolySmallPipeHelpers(b, coreAssembly, idx, plans, planByType, writeSet, polyWriteDerived);
                }
            }
            bool anyPipeDto = pipeIndices.Exists(modelsUsingDto.Contains) || polyPipeIndices.Exists(modelsUsingDto.Contains);
            bool anyPipeEnum = pipeIndices.Exists(modelsUsingEnums.Contains) || polyPipeIndices.Exists(modelsUsingEnums.Contains);
            bool anyPipeDict = pipeIndices.Exists(modelsUsingDicts.Contains) || polyPipeIndices.Exists(modelsUsingDicts.Contains);
            string pipeConvCall = "__xmlDcAreConvertersSafe(Options.Converters, " +
                (anyPipeDto ? "out bool __hasDcDto" : "out _") + ", " +
                (anyPipeEnum ? "out bool __hasDcEnums" : "out _") + ", " +
                (anyPipeDict ? "out bool __hasDcDicts" : "out _") + ")";

            b.AppendLine("public override bool TrySerializeAsync(global::System.Type type, global::System.Object? value, global::System.IO.Pipelines.PipeWriter destination, global::System.Threading.CancellationToken cancellationToken, out global::System.Threading.Tasks.Task? task) {");
            b.AppendLine("    global::System.ArgumentNullException.ThrowIfNull(destination);");
            if (polyPipeIndices.Count > 0)
                b.Append("    if (value is null || Options.WriteIndented || Options.DefaultBufferSize < 4096 || ").Append(writeGuardPrefix).Append('!').Append(pipeConvCall).AppendLine(") { task = null; return false; }");
            else
                b.Append("    if (value is null || value.GetType() != type || Options.WriteIndented || Options.DefaultBufferSize < 4096 || ").Append(writeGuardPrefix).Append('!').Append(pipeConvCall).AppendLine(") { task = null; return false; }");
            bool anyChecked = false;
            foreach (int idx in pipeIndices)
            {
                DcModelPlan plan = plans[idx];
                string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                b.Append(anyChecked ? "    else if" : "    if").Append(" (type == typeof(").Append(full).AppendLine(")) {");
                anyChecked = true;
                if (polyPipeIndices.Count > 0)
                    b.Append("        if (value.GetType() != typeof(").Append(full).AppendLine(")) { task = null; return false; }");
                if (modelsUsingDto.Contains(idx))
                    b.AppendLine("        if (!__hasDcDto) { task = null; return false; }");
                if (modelsUsingEnums.Contains(idx))
                    b.AppendLine("        if (!__hasDcEnums) { task = null; return false; }");
                if (modelsUsingDicts.Contains(idx))
                    b.AppendLine("        if (!__hasDcDicts) { task = null; return false; }");
                EmitDcPipeSmallBudgetCheck(b, coreAssembly, idx, plan, "((" + full + ")value)");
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
            foreach (int idx in polyPipeIndices)
            {
                DcModelPlan plan = plans[idx];
                string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                bool isPoly = polyWriteDerived.ContainsKey(idx);
                b.Append(anyChecked ? "    else if" : "    if").Append(" (type == typeof(").Append(full).AppendLine(")) {");
                anyChecked = true;
                b.AppendLine("        if (!Options.UseXsiTypeDiscriminator) { task = null; return false; }");
                if (modelsUsingDto.Contains(idx))
                    b.AppendLine("        if (!__hasDcDto) { task = null; return false; }");
                if (modelsUsingEnums.Contains(idx))
                    b.AppendLine("        if (!__hasDcEnums) { task = null; return false; }");
                if (modelsUsingDicts.Contains(idx))
                    b.AppendLine("        if (!__hasDcDicts) { task = null; return false; }");
                if (isPoly)
                {
                    b.Append("        if (value is not ").Append(full).AppendLine(" __pv) { task = null; return false; }");
                }
                else
                {
                    b.Append("        if (value.GetType() != typeof(").Append(full).AppendLine(")) { task = null; return false; }");
                    b.Append("        var __pv = (").Append(full).AppendLine(")value;");
                }
                b.AppendLine("        int __rem = 16384;");
                string callExpr = isPoly
                    ? string.Create(CultureInfo.InvariantCulture, $"__xmlDcIsSmallPipePoly_{idx}(__pv, ref __rem, 0)")
                    : string.Create(CultureInfo.InvariantCulture, $"__xmlDcIsSmallPipeConcrete_{idx}({(DcWriteUsesInParam(plan) ? "in " : "")}__pv, ref __rem, 0)");
                b.Append("        if (!").Append(callExpr).AppendLine(") { task = null; return false; }");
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

    private static bool IsDcPipeBinaryScalar(IAssemblySymbol coreAssembly, ITypeSymbol unwrapped)
    {
        if (IsByteArray(unwrapped)) return true;
        if (unwrapped is not INamedTypeSymbol named) return false;
        var core = CoreAssemblyCache.Get(coreAssembly);
        return core.IsXmlHexBinaryType(named) || core.IsMemoryByteType(named) || core.IsReadOnlyMemoryByteType(named) || core.IsArraySegmentByteType(named);
    }

    private static bool IsDcPipeVariableLengthScalar(IAssemblySymbol coreAssembly, ITypeSymbol unwrapped)
    {
        if (unwrapped.SpecialType == SpecialType.System_String || IsByteArray(unwrapped))
            return true;
        if (unwrapped is not INamedTypeSymbol named) return false;
        var core = CoreAssemblyCache.Get(coreAssembly);
        return core.IsVariableLengthExtendedFastScalar(named) || core.IsVariableLengthModernOrQNameScalar(named);
    }

    private static HashSet<int> ComputeDcModelsWithCollectionsOrBytes(
        IAssemblySymbol coreAssembly,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> fastWriteIndices,
        HashSet<int> writeSet,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        var result = new HashSet<int>();
        foreach (int idx in fastWriteIndices)
        {
            if (IsAbstractOrInterface(plans[idx].Type)) continue;
            foreach (DcMemberPlan member in plans[idx].Members)
            {
                ITypeSymbol u = UnwrapDcNullable(member.MemberType);
                if (IsDcPipeBinaryScalar(coreAssembly, u) ||
                    (u is INamedTypeSymbol uriNamed && (core.IsUriType(uriNamed) || core.IsVariableLengthModernOrQNameScalar(uriNamed))) ||
                    (u is INamedTypeSymbol enumSym && dcEnumPlans.TryGetValue(enumSym, out DcFastEnumPlan? ep) && ep.MaxFormattedUtf8Bytes > 2048) ||
                    TryGetDcCollectionItemType(u, out _) ||
                    TryGetDcFastDictionary(u, out _, out _, out _, out _))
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
                if (result.Contains(idx) || IsAbstractOrInterface(plans[idx].Type)) continue;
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
        IAssemblySymbol coreAssembly,
        DcModelPlan plan,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> modelsWithCollectionsOrBytes,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans)
    {
        foreach (DcMemberPlan member in plan.Members)
        {
            ITypeSymbol u = UnwrapDcNullable(member.MemberType);
            if (u is INamedTypeSymbol enumSym && dcEnumPlans.TryGetValue(enumSym, out DcFastEnumPlan? ep) && ep.MaxFormattedUtf8Bytes > 2048)
                return true;
            if (u is INamedTypeSymbol n && planByType.TryGetValue(n, out int nIdx) && modelsWithCollectionsOrBytes.Contains(nIdx))
                return true;
            if (TryGetDcCollectionItemType(u, out ITypeSymbol? itemType))
            {
                ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
                if (IsDcPipeBinaryScalar(coreAssembly, itemActual))
                    return true;
                if (itemActual is INamedTypeSymbol itemEnum && dcEnumPlans.TryGetValue(itemEnum, out DcFastEnumPlan? iep) && iep.MaxFormattedUtf8Bytes > 512)
                    return true;
                if (itemActual is INamedTypeSymbol ni && planByType.TryGetValue(ni, out int niIdx) && modelsWithCollectionsOrBytes.Contains(niIdx))
                    return true;
            }
            if (TryGetDcFastDictionary(u, out _, out ITypeSymbol dictKeyType, out ITypeSymbol dictValType, out _))
            {
                ITypeSymbol keyActual = UnwrapDcNullable(dictKeyType);
                if (IsDcPipeBinaryScalar(coreAssembly, keyActual))
                    return true;
                if (keyActual is INamedTypeSymbol keyEnum && dcEnumPlans.TryGetValue(keyEnum, out DcFastEnumPlan? kep) && kep.MaxFormattedUtf8Bytes > 512)
                    return true;
                ITypeSymbol valActual = UnwrapDcNullable(dictValType);
                if (IsDcPipeBinaryScalar(coreAssembly, valActual))
                    return true;
                if (valActual is INamedTypeSymbol valEnum && dcEnumPlans.TryGetValue(valEnum, out DcFastEnumPlan? vep) && vep.MaxFormattedUtf8Bytes > 512)
                    return true;
                if (valActual is INamedTypeSymbol nv && planByType.TryGetValue(nv, out int nvIdx) && modelsWithCollectionsOrBytes.Contains(nvIdx))
                    return true;
            }
        }
        return false;
    }

    private static void EmitDcPipeSmallBudgetCheck(StringBuilder b, IAssemblySymbol coreAssembly, int modelIdx, DcModelPlan plan, string valueExpr)
    {
        bool needsCheck = false;
        foreach (DcMemberPlan member in plan.Members)
        {
            ITypeSymbol u = UnwrapDcNullable(member.MemberType);
            if (IsDcPipeVariableLengthScalar(coreAssembly, u) || TryGetDcCollectionItemType(u, out _) || TryGetDcFastDictionary(u, out _, out _, out _, out _))
            {
                needsCheck = true;
                break;
            }
        }
        if (!needsCheck) return;

        var core = CoreAssemblyCache.Get(coreAssembly);
        b.Append("        var __pv = ").Append(valueExpr).AppendLine(";");
        for (int m = 0; m < plan.Members.Count; m++)
        {
            DcMemberPlan member = plan.Members[m];
            ITypeSymbol u = UnwrapDcNullable(member.MemberType);
            bool isNullableVal = member.MemberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
            string getExpr = BuildDcMemberGetExpr(modelIdx, m, plan, member, "__pv");
            if (u.SpecialType == SpecialType.System_String)
            {
                b.Append("        if (").Append(getExpr).AppendLine(" is { Length: > 2048 }) { task = null; return false; }");
            }
            else if (IsByteArray(u))
            {
                b.Append("        if (").Append(getExpr).AppendLine(" is { Length: > 2048 }) { task = null; return false; }");
            }
            else if (u is INamedTypeSymbol namedUri && core.IsUriType(namedUri))
            {
                b.Append("        if (").Append(getExpr).Append(" is { } __pu").Append(m).Append(" && __pu").Append(m).AppendLine(".OriginalString.Length > 2048) { task = null; return false; }");
            }
            else if (u is INamedTypeSymbol namedHex && core.IsXmlHexBinaryType(namedHex))
            {
                if (isNullableVal)
                    b.Append("        if (").Append(getExpr).Append(" is { } __ph").Append(m).Append(" && __ph").Append(m).AppendLine(".Bytes.Length > 1024) { task = null; return false; }");
                else
                    b.Append("        if (").Append(getExpr).AppendLine(".Bytes.Length > 1024) { task = null; return false; }");
            }
            else if (u is INamedTypeSymbol namedMem && (core.IsMemoryByteType(namedMem) || core.IsReadOnlyMemoryByteType(namedMem)))
            {
                if (isNullableVal)
                    b.Append("        if (").Append(getExpr).Append(" is { } __pm").Append(m).Append(" && __pm").Append(m).AppendLine(".Length > 2048) { task = null; return false; }");
                else
                    b.Append("        if (").Append(getExpr).AppendLine(".Length > 2048) { task = null; return false; }");
            }
            else if (u is INamedTypeSymbol namedSeg && core.IsArraySegmentByteType(namedSeg))
            {
                if (isNullableVal)
                    b.Append("        if (").Append(getExpr).Append(" is { } __pas").Append(m).Append(" && __pas").Append(m).AppendLine(".Count > 2048) { task = null; return false; }");
                else
                    b.Append("        if (").Append(getExpr).AppendLine(".Count > 2048) { task = null; return false; }");
            }
            else if (u is INamedTypeSymbol namedBigInt && core.IsBigIntegerType(namedBigInt))
            {
                if (isNullableVal)
                    b.Append("        if (").Append(getExpr).Append(" is { } __pbi").Append(m).Append(" && __pbi").Append(m).AppendLine(".GetBitLength() > 12000) { task = null; return false; }");
                else
                    b.Append("        if (").Append(getExpr).AppendLine(".GetBitLength() > 12000) { task = null; return false; }");
            }
            else if (u is INamedTypeSymbol namedTz && core.IsTimeZoneInfoType(namedTz))
            {
                b.Append("        if (").Append(getExpr).Append(" is { } __ptz").Append(m).Append(" && __ptz").Append(m).AppendLine(".Id.Length > 128) { task = null; return false; }");
            }
            else if (u is INamedTypeSymbol namedCi && core.IsCultureInfoType(namedCi))
            {
                b.Append("        if (").Append(getExpr).Append(" is { } __pci").Append(m).Append(" && __pci").Append(m).AppendLine(".Name.Length > 128) { task = null; return false; }");
            }
            else if (u is INamedTypeSymbol namedQn && core.IsQualifiedNameType(namedQn))
            {
                b.Append("        if (").Append(getExpr).Append(" is { } __pqn").Append(m).Append(" && (__pqn").Append(m).Append(".Name.Length > 1024 || __pqn").Append(m).AppendLine(".Namespace.Length > 2048)) { task = null; return false; }");
            }
            else if (TryGetDcCollectionItemType(u, out ITypeSymbol? colItem))
            {
                int limit = IsDcDateTimeOffset(coreAssembly, colItem!) ? 16 : 32;
                string limitStr = limit.ToString(CultureInfo.InvariantCulture);
                if (u is IArrayTypeSymbol)
                {
                    b.Append("        if (").Append(getExpr).Append(" is { Length: > ").Append(limitStr).AppendLine(" }) { task = null; return false; }");
                }
                else if (u is INamedTypeSymbol colNamed && colNamed.IsGenericType &&
                         string.Equals(colNamed.OriginalDefinition.ToDisplayString(), "System.Collections.Immutable.ImmutableArray<T>", StringComparison.Ordinal))
                {
                    // Must check IsDefault BEFORE accessing .Length (which throws NullReferenceException on default ImmutableArray<T>).
                    if (isNullableVal)
                        b.Append("        if (").Append(getExpr).Append(" is { } __pia").Append(m).Append(" && (__pia").Append(m).Append(".IsDefault || __pia").Append(m).Append(".Length > ").Append(limitStr).AppendLine(")) { task = null; return false; }");
                    else if (member.EmitDefaultValue || member.IsRequired)
                    {
                        b.Append("        var __pia").Append(m).Append(" = ").Append(getExpr).AppendLine(";");
                        b.Append("        if (__pia").Append(m).Append(".IsDefault || __pia").Append(m).Append(".Length > ").Append(limitStr).AppendLine(") { task = null; return false; }");
                    }
                    else
                    {
                        b.Append("        var __pia").Append(m).Append(" = ").Append(getExpr).AppendLine(";");
                        b.Append("        if (!__pia").Append(m).Append(".IsDefault && __pia").Append(m).Append(".Length > ").Append(limitStr).AppendLine(") { task = null; return false; }");
                    }
                }
                else if (u is INamedTypeSymbol countable && countable.IsGenericType &&
                         countable.OriginalDefinition.ToDisplayString() is
                             "System.Collections.Generic.List<T>"
                             or "System.Collections.Generic.IList<T>"
                             or "System.Collections.Generic.ICollection<T>"
                             or "System.Collections.Generic.IReadOnlyList<T>"
                             or "System.Collections.Generic.IReadOnlyCollection<T>"
                             or "System.Collections.Generic.HashSet<T>"
                             or "System.Collections.Generic.ISet<T>"
                             or "System.Collections.Generic.IReadOnlySet<T>"
                             or "System.Collections.ObjectModel.Collection<T>"
                             or "System.Collections.ObjectModel.ReadOnlyCollection<T>"
                             or "System.Collections.Frozen.FrozenSet<T>"
                             or "System.Collections.Generic.Queue<T>"
                             or "System.Collections.Generic.Stack<T>")
                {
                    b.Append("        if (").Append(getExpr).Append(" is { Count: > ").Append(limitStr).AppendLine(" }) { task = null; return false; }");
                }
                else
                {
                    b.Append("        if (").Append(getExpr).Append(" is global::System.Collections.ICollection { Count: > ").Append(limitStr)
                        .AppendLine(" } or (not null and not global::System.Collections.ICollection)) { task = null; return false; }");
                }
            }
            else if (TryGetDcFastDictionary(u, out _, out _, out ITypeSymbol dValType, out _))
            {
                int limit = IsDcDateTimeOffset(coreAssembly, dValType) ? 16 : 32;
                b.Append("        if (").Append(getExpr).Append(" is { Count: > ").Append(limit.ToString(CultureInfo.InvariantCulture)).AppendLine(" }) { task = null; return false; }");
            }
        }
    }

    private static void EmitDcWriteModelMethod(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        int modelIdx,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> writeSet,
        HashSet<int> cyclicWriteIndices,
        Dictionary<int, List<(string Disc, int Idx)>> polyWriteDerived,
        HashSet<int> polyWriteScopeSet,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
        bool supportIndentation,
        bool supportsUtf8Literals)
    {
        DcModelPlan plan = plans[modelIdx];
        var core = CoreAssemblyCache.Get(coreAssembly);
        string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string paramPrefix = DcWriteUsesInParam(plan) ? "in " : "";
        bool inPolyScope = polyWriteScopeSet.Contains(modelIdx);
        bool hasDepth = supportIndentation || cyclicWriteIndices.Contains(modelIdx);
        bool isCyclic = cyclicWriteIndices.Contains(modelIdx);
        bool trackCycle = isCyclic && plan.Type.TypeKind == TypeKind.Class && DcHasNonScalarWriteMembers(plan, planByType, writeSet);

        b.Append("private bool __xmlDcWrite_").Append(modelIdx).Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(paramPrefix).Append(full)
            .Append(" o").Append(hasDepth ? ", int depth" : "").Append(", string parentNs").Append(inPolyScope ? ", ref __DcPolyScope __dcScope" : "").AppendLine(") {");
        if (isCyclic)
            b.AppendLine("    if (depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
        if (trackCycle)
        {
            b.AppendLine("    __dcScope.PushCycle(o);");
            b.AppendLine("    try {");
        }
        if (supportIndentation)
            b.AppendLine("    bool __wrote = false;");

        for (int m = 0; m < plan.Members.Count; m++)
        {
            DcMemberPlan member = plan.Members[m];
            string getExpr = BuildDcMemberGetExpr(modelIdx, m, plan, member, "o");
            string local = "__m" + m.ToString(CultureInfo.InvariantCulture);
            string dpVar = "__dp" + m.ToString(CultureInfo.InvariantCulture);
            string xmlName = member.WireName;
            string childNs = member.NamespaceUri;
            string nsCond = "!string.Equals(parentNs, " + Literal(childNs) + ", global::System.StringComparison.Ordinal)";
            string nsAttrLiteral = " xmlns=\"" + EscapeXmlAttribute(childNs) + "\"";
            string nameUtf8 = Utf8BytesExpr(xmlName, supportsUtf8Literals);
            string nsAttrUtf8 = Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals);
            string childDefaultNsExpr = inPolyScope ? "(" + dpVar + " is not null ? parentNs : " + Literal(childNs) + ")" : Literal(childNs);
            ITypeSymbol unwrapped = UnwrapDcNullable(member.MemberType);
            bool isNullableVal = member.MemberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
            bool emitDefault = member.EmitDefaultValue || member.IsRequired;

            void EmitOpen(string ind)
            {
                if (inPolyScope)
                    b.Append(ind).Append("__xmlDcOpenTag(ref sb, ").Append(nameUtf8).Append(", ").Append(Literal(childNs)).Append(", ").Append(nsAttrUtf8).Append(", parentNs, in __dcScope, out var ").Append(dpVar).AppendLine(");");
                else
                    b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append("); if (").Append(nsCond).Append(") sb.Write(").Append(nsAttrUtf8).AppendLine(");");
            }
            void EmitClose(string ind)
            {
                if (inPolyScope)
                    b.Append(ind).Append("__xmlDcCloseTag(ref sb, ").Append(nameUtf8).Append(", ").Append(dpVar).AppendLine(");");
                else
                    b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
            }

            b.Append("    var ").Append(local).Append(" = ").Append(getExpr).AppendLine(";");

            if (IsDcDateTimeOffset(coreAssembly, unwrapped))
            {
                if (isNullableVal)
                {
                    b.Append("    if (!").Append(local).AppendLine(".HasValue) {");
                    if (emitDefault)
                        EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
                    b.AppendLine("    } else {");
                    if (inPolyScope)
                        b.AppendLine("        if (__dcScope.TryLookupNonEmpty(\"http://schemas.datacontract.org/2004/07/System\") is not null) return false;");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitOpen("        ");
                    b.AppendLine("        sb.WriteByte((byte)'>');");
                    b.Append("        global::CoreXml.Internal.DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, ").Append(local)
                        .Append(".Value, ").Append(childDefaultNsExpr).Append(", ").Append(supportIndentation ? "Options.WriteIndented" : "false")
                        .Append(", Options, ").Append(supportIndentation ? "depth + 1" : "0").AppendLine(");");
                    EmitClose("        ");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    b.AppendLine("    }");
                }
                else
                {
                    if (!emitDefault)
                        b.Append("    if (").Append(local).AppendLine(" != default(global::System.DateTimeOffset)) {");
                    if (inPolyScope)
                        b.AppendLine("        if (__dcScope.TryLookupNonEmpty(\"http://schemas.datacontract.org/2004/07/System\") is not null) return false;");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitOpen("        ");
                    b.AppendLine("        sb.WriteByte((byte)'>');");
                    b.Append("        global::CoreXml.Internal.DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, ").Append(local)
                        .Append(", ").Append(childDefaultNsExpr).Append(", ").Append(supportIndentation ? "Options.WriteIndented" : "false")
                        .Append(", Options, ").Append(supportIndentation ? "depth + 1" : "0").AppendLine(");");
                    EmitClose("        ");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    if (!emitDefault)
                        b.AppendLine("    }");
                }
            }
            else if (unwrapped is INamedTypeSymbol enumSym && dcEnumPlans.TryGetValue(enumSym, out DcFastEnumPlan? enumPlan))
            {
                string teVar = "__teE" + m.ToString(CultureInfo.InvariantCulture);
                if (isNullableVal)
                {
                    b.Append("    if (!").Append(local).AppendLine(".HasValue) {");
                    if (emitDefault)
                        EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
                    b.AppendLine("    } else {");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitOpen("        ");
                    b.Append("        int ").Append(teVar).AppendLine(" = sb.Length; sb.WriteByte((byte)'>');");
                    b.Append("        __xmlDcWriteEnum_").Append(enumPlan.EnumIndex).Append("(ref sb, ").Append(local).AppendLine(".Value);");
                    b.Append("        if (sb.Length > ").Append(teVar).AppendLine(" + 1) {");
                    EmitClose("            ");
                    b.Append("        } else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    b.AppendLine("    }");
                }
                else
                {
                    if (!emitDefault)
                        b.Append("    if (").Append(NonDefaultCondition(local, enumSym)).AppendLine(") {");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitOpen("        ");
                    b.Append("        int ").Append(teVar).AppendLine(" = sb.Length; sb.WriteByte((byte)'>');");
                    b.Append("        __xmlDcWriteEnum_").Append(enumPlan.EnumIndex).Append("(ref sb, ").Append(local).AppendLine(");");
                    b.Append("        if (sb.Length > ").Append(teVar).AppendLine(" + 1) {");
                    EmitClose("            ");
                    b.Append("        } else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    if (!emitDefault)
                        b.AppendLine("    }");
                }
            }
            else if (unwrapped is INamedTypeSymbol namedScalar && IsDcFastWriteScalar(coreAssembly, namedScalar, extendedWriteScalars: true))
            {
                EmitDcWriteScalarMember(b, coreAssembly, core, member.MemberType, namedScalar, local, xmlName, childNs, nsCond, nsAttrLiteral, isNullableVal, emitDefault, supportIndentation, supportsUtf8Literals, inPolyScope, dpVar);
            }
            else if (IsByteArray(unwrapped))
            {
                b.Append("    if (").Append(local).AppendLine(" is null) {");
                if (emitDefault)
                    EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
                b.Append("    } else if (").Append(local).AppendLine(".Length == 0) {");
                if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen("        ");
                b.Append("        sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
                if (supportIndentation) b.AppendLine("        __wrote = true;");
                b.AppendLine("    } else {");
                if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen("        ");
                b.AppendLine("        sb.WriteByte((byte)'>');");
                b.Append("        sb.WriteBase64(").Append(local).AppendLine(");");
                EmitClose("        ");
                if (supportIndentation) b.AppendLine("        __wrote = true;");
                b.AppendLine("    }");
            }
            else if (unwrapped is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nestedIdx) && writeSet.Contains(nestedIdx))
            {
                string nestedFqn = nested.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                bool nestedIsStruct = nested.TypeKind == TypeKind.Struct;
                bool nestedHasDepth = supportIndentation || cyclicWriteIndices.Contains(nestedIdx);
                bool nestedInScope = polyWriteScopeSet.Contains(nestedIdx);
                string nestedDepthArg = nestedHasDepth ? (hasDepth ? ", depth + 1" : ", 1") : "";
                string nestedScopeArg = nestedInScope ? ", ref __dcScope" : "";
                if (polyWriteDerived.ContainsKey(nestedIdx))
                {
                    b.Append("    if (").Append(local).AppendLine(" is null) {");
                    if (emitDefault)
                        EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
                    b.AppendLine("    } else {");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    b.Append("        if (!__xmlDcWritePoly_").Append(nestedIdx).Append("(ref sb, ").Append(local).Append(", ")
                        .Append(nameUtf8).Append(", ").Append(Literal(childNs)).Append(", parentNs, false, ")
                        .Append(hasDepth ? "depth + 1" : "1").AppendLine(", ref __dcScope)) return false;");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    b.AppendLine("    }");
                }
                else if (nestedIsStruct && !isNullableVal)
                {
                    string nestedArgPrefix = DcWriteUsesInParam(plans[nestedIdx]) ? "in " : "";
                    if (!member.EmitDefaultValue && member.IsRequired)
                    {
                        b.Append("    if (global::System.Collections.Generic.EqualityComparer<").Append(nestedFqn).Append(">.Default.Equals(").Append(local).AppendLine(", default)) return false;");
                        b.AppendLine("    {");
                    }
                    else if (!emitDefault)
                        b.Append("    if (!global::System.Collections.Generic.EqualityComparer<").Append(nestedFqn).Append(">.Default.Equals(").Append(local).AppendLine(", default)) {");
                    else
                        b.AppendLine("    {");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitOpen("        ");
                    b.AppendLine("        int __te = sb.Length;");
                    b.AppendLine("        sb.WriteByte((byte)'>');");
                    b.Append("        if (!__xmlDcWrite_").Append(nestedIdx).Append("(ref sb, ").Append(nestedArgPrefix).Append(local)
                        .Append(nestedDepthArg).Append(", ").Append(childDefaultNsExpr).Append(nestedScopeArg).AppendLine(")) return false;");
                    b.AppendLine("        if (sb.Length > __te + 1) {");
                    EmitClose("            ");
                    b.Append("        } else { sb.Length = __te; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    b.AppendLine("    }");
                }
                else if (nestedIsStruct)
                {
                    string nestedArgPrefix = DcWriteUsesInParam(plans[nestedIdx]) ? "in " : "";
                    b.Append("    if (!").Append(local).AppendLine(".HasValue) {");
                    if (emitDefault)
                        EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
                    b.AppendLine("    } else {");
                    b.Append("        var ").Append(local).Append("v = ").Append(local).AppendLine(".Value;");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitOpen("        ");
                    b.AppendLine("        int __te = sb.Length;");
                    b.AppendLine("        sb.WriteByte((byte)'>');");
                    b.Append("        if (!__xmlDcWrite_").Append(nestedIdx).Append("(ref sb, ").Append(nestedArgPrefix).Append(local).Append('v')
                        .Append(nestedDepthArg).Append(", ").Append(childDefaultNsExpr).Append(nestedScopeArg).AppendLine(")) return false;");
                    b.AppendLine("        if (sb.Length > __te + 1) {");
                    EmitClose("            ");
                    b.Append("        } else { sb.Length = __te; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    b.AppendLine("    }");
                }
                else
                {
                    b.Append("    if (").Append(local).AppendLine(" is null) {");
                    if (emitDefault)
                        EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
                    b.AppendLine("    } else {");
                    b.Append("        if (((global::System.Object)").Append(local).Append(").GetType() != typeof(").Append(nestedFqn).AppendLine(")) return false;");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitOpen("        ");
                    b.AppendLine("        int __te = sb.Length;");
                    b.AppendLine("        sb.WriteByte((byte)'>');");
                    b.Append("        if (!__xmlDcWrite_").Append(nestedIdx).Append("(ref sb, ").Append(local)
                        .Append(nestedDepthArg).Append(", ").Append(childDefaultNsExpr).Append(nestedScopeArg).AppendLine(")) return false;");
                    b.AppendLine("        if (sb.Length > __te + 1) {");
                    EmitClose("            ");
                    b.Append("        } else { sb.Length = __te; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    b.AppendLine("    }");
                }
            }
            else if (TryGetDcCollectionItemType(unwrapped, out ITypeSymbol? itemType) && member.CollectionItemName is { } itemName)
            {
                string itemNs = member.CollectionItemNamespace ?? string.Empty;
                bool emitItemNs = !string.Equals(itemNs, childNs, StringComparison.Ordinal);
                string itemNsAttr = emitItemNs ? " xmlns=\"" + EscapeXmlAttribute(itemNs) + "\"" : "";
                bool isFastCol = TryGetDcFastCollection(unwrapped, out _, out DcFastCollectionKind colKind);
                bool isImmutableArray = isFastCol && colKind == DcFastCollectionKind.ImmutableArray;

                if (isImmutableArray)
                {
                    string immLocal = isNullableVal ? ("__imm" + m.ToString(CultureInfo.InvariantCulture)) : local;
                    if (isNullableVal)
                    {
                        b.Append("    if (!").Append(local).AppendLine(".HasValue) {");
                        if (emitDefault)
                            EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
                        b.AppendLine("    } else {");
                        b.Append("        var ").Append(immLocal).Append(" = ").Append(local).AppendLine(".Value;");
                        b.Append("        if (").Append(immLocal).AppendLine(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                    }
                    else
                    {
                        b.Append("    if (").Append(immLocal).AppendLine(".IsDefault) {");
                        if (emitDefault)
                            b.AppendLine("        throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                        b.AppendLine("    } else {");
                    }

                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitOpen("        ");
                    b.Append("        if (").Append(immLocal).Append(".Length == 0) { sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                    b.AppendLine("        else {");
                    b.AppendLine("            sb.WriteByte((byte)'>');");
                    b.Append("            for (int __ii = 0; __ii < ").Append(immLocal).AppendLine(".Length; __ii++) {");
                    b.Append("                var __it = ").Append(immLocal).AppendLine("[__ii];");
                    if (supportIndentation) b.AppendLine("                if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 2);");
                    EmitDcWriteCollectionItem(b, coreAssembly, core, itemType!, itemName, itemNs, itemNsAttr, plans, planByType, writeSet, cyclicWriteIndices, polyWriteDerived, polyWriteScopeSet, dcEnumPlans, supportIndentation, hasDepth, inPolyScope, childDefaultNsExpr, supportsUtf8Literals, "                ", depthOffset: 2);
                    b.AppendLine("            }");
                    if (supportIndentation) b.AppendLine("            if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitClose("            ");
                    b.AppendLine("        }");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    b.AppendLine("    }");
                }
                else
                {
                    b.Append("    if (").Append(local).AppendLine(" is null) {");
                    if (emitDefault)
                        EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
                    b.AppendLine("    } else {");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitOpen("        ");
                    b.AppendLine("        int __tec = sb.Length;");
                    b.AppendLine("        sb.WriteByte((byte)'>');");
                    if (supportIndentation) b.AppendLine("        bool __iw = false;");
                    string foreachExpr = isFastCol
                        ? local
                        : $"(global::System.Collections.Generic.IEnumerable<{itemType!.ToDisplayString(NullableFullyQualifiedFormat)}>){local}";
                    b.Append("        foreach (var __it in ").Append(foreachExpr).AppendLine(") {");
                    if (supportIndentation) b.AppendLine("            if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 2);");
                    EmitDcWriteCollectionItem(b, coreAssembly, core, itemType!, itemName, itemNs, itemNsAttr, plans, planByType, writeSet, cyclicWriteIndices, polyWriteDerived, polyWriteScopeSet, dcEnumPlans, supportIndentation, hasDepth, inPolyScope, childDefaultNsExpr, supportsUtf8Literals, "            ", depthOffset: 2);
                    if (supportIndentation) b.AppendLine("            __iw = true;");
                    b.AppendLine("        }");
                    if (supportIndentation) b.AppendLine("        if (Options.WriteIndented && __iw) __xmlDcAppendLayout(ref sb, depth + 1);");
                    b.AppendLine("        if (sb.Length > __tec + 1) {");
                    EmitClose("            ");
                    b.Append("        } else { sb.Length = __tec; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                    if (supportIndentation) b.AppendLine("        __wrote = true;");
                    b.AppendLine("    }");
                }
            }
            else if (TryGetDcFastDictionary(unwrapped, out _, out ITypeSymbol dKeyType, out ITypeSymbol dValType, out string entryName))
            {
                bool emitEntryNs = !string.Equals(DcArraysNs, childNs, StringComparison.Ordinal);
                string entryOpen = emitEntryNs
                    ? "<" + entryName + " xmlns=\"" + EscapeXmlAttribute(DcArraysNs) + "\">"
                    : "<" + entryName + ">";
                string entryClose = "</" + entryName + ">";
                b.Append("    if (").Append(local).AppendLine(" is null) {");
                if (emitDefault)
                    EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
                b.AppendLine("    } else {");
                if (inPolyScope)
                    b.Append("        if (__dcScope.TryLookupNonEmpty(").Append(Literal(DcArraysNs)).AppendLine(") is not null) return false;");
                if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen("        ");
                b.AppendLine("        int __ted = sb.Length;");
                b.AppendLine("        sb.WriteByte((byte)'>');");
                b.Append("        foreach (var __kv in ").Append(local).AppendLine(") {");
                if (inPolyScope)
                {
                    b.Append("            sb.Write(").Append(Utf8BytesExpr("<" + entryName, supportsUtf8Literals)).Append("); if (!string.Equals(").Append(childDefaultNsExpr).Append(", ").Append(Literal(DcArraysNs)).Append(", global::System.StringComparison.Ordinal)) sb.Write(").Append(Utf8BytesExpr(" xmlns=\"" + EscapeXmlAttribute(DcArraysNs) + "\"", supportsUtf8Literals)).AppendLine("); sb.WriteByte((byte)'>');");
                }
                else
                {
                    b.Append("            sb.Write(").Append(Utf8BytesExpr(entryOpen, supportsUtf8Literals)).AppendLine(");");
                }
                b.AppendLine("            { var __it = __kv.Key;");
                EmitDcWriteCollectionItem(b, coreAssembly, core, dKeyType, "Key", DcArraysNs, "", plans, planByType, writeSet, cyclicWriteIndices, polyWriteDerived, polyWriteScopeSet, dcEnumPlans, supportIndentation, hasDepth, inPolyScope, Literal(DcArraysNs), supportsUtf8Literals, "            ", depthOffset: 3);
                b.AppendLine("            }");
                b.AppendLine("            { var __it = __kv.Value;");
                EmitDcWriteCollectionItem(b, coreAssembly, core, dValType, "Value", DcArraysNs, "", plans, planByType, writeSet, cyclicWriteIndices, polyWriteDerived, polyWriteScopeSet, dcEnumPlans, supportIndentation, hasDepth, inPolyScope, Literal(DcArraysNs), supportsUtf8Literals, "            ", depthOffset: 3);
                b.AppendLine("            }");
                b.Append("            sb.Write(").Append(Utf8BytesExpr(entryClose, supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("        }");
                b.AppendLine("        if (sb.Length > __ted + 1) {");
                EmitClose("            ");
                b.Append("        } else { sb.Length = __ted; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                if (supportIndentation) b.AppendLine("        __wrote = true;");
                b.AppendLine("    }");
            }
        }

        if (supportIndentation)
            b.AppendLine("    if (Options.WriteIndented && __wrote) __xmlDcAppendLayout(ref sb, depth);");
        b.AppendLine("    return true;");
        if (trackCycle)
            b.AppendLine("    } finally { __dcScope.PopCycle(); }");
        b.AppendLine("}");
    }

    private static void EmitDcWriteScalarMember(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        CoreAssemblyCache core,
        ITypeSymbol memberType,
        INamedTypeSymbol namedScalar,
        string local,
        string xmlName,
        string childNs,
        string nsCond,
        string nsAttrLiteral,
        bool isNullableVal,
        bool emitDefault,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool inPolyScope,
        string dpVar)
    {
        string nameUtf8 = Utf8BytesExpr(xmlName, supportsUtf8Literals);
        string nsAttrUtf8 = Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals);
        void EmitOpen(string ind)
        {
            if (inPolyScope)
                b.Append(ind).Append("__xmlDcOpenTag(ref sb, ").Append(nameUtf8).Append(", ").Append(Literal(childNs)).Append(", ").Append(nsAttrUtf8).Append(", parentNs, in __dcScope, out var ").Append(dpVar).AppendLine(");");
            else
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append("); if (").Append(nsCond).Append(") sb.Write(").Append(nsAttrUtf8).AppendLine(");");
        }
        void EmitClose(string ind)
        {
            if (inPolyScope)
                b.Append(ind).Append("__xmlDcCloseTag(ref sb, ").Append(nameUtf8).Append(", ").Append(dpVar).AppendLine(");");
            else
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
        }

        if (namedScalar.SpecialType == SpecialType.System_String)
        {
            b.Append("    if (").Append(local).AppendLine(" is null) {");
            if (emitDefault)
                EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
            b.Append("    } else if (").Append(local).AppendLine(".Length == 0) {");
            if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
            EmitOpen("        ");
            b.Append("        sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
            if (supportIndentation) b.AppendLine("        __wrote = true;");
            b.AppendLine("    } else {");
            if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
            EmitOpen("        ");
            b.AppendLine("        sb.WriteByte((byte)'>');");
            b.Append("        __xmlDcAppendEscaped(ref sb, ").Append(local).AppendLine(");");
            EmitClose("        ");
            if (supportIndentation) b.AppendLine("        __wrote = true;");
            b.AppendLine("    }");
        }
        else if (core.IsUriType(namedScalar))
        {
            b.Append("    if (").Append(local).AppendLine(" is null) {");
            if (emitDefault)
                EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
            b.Append("    } else if (").Append(local).AppendLine(".OriginalString.Length == 0) {");
            if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
            EmitOpen("        ");
            b.Append("        sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
            if (supportIndentation) b.AppendLine("        __wrote = true;");
            b.AppendLine("    } else {");
            if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
            EmitOpen("        ");
            b.AppendLine("        sb.WriteByte((byte)'>');");
            b.Append("        __xmlDcAppendEscaped(ref sb, ").Append(local).AppendLine(".OriginalString);");
            EmitClose("        ");
            if (supportIndentation) b.AppendLine("        __wrote = true;");
            b.AppendLine("    }");
        }
        else if (core.IsCultureInfoType(namedScalar) || core.IsTimeZoneInfoType(namedScalar))
        {
            string strProp = core.IsCultureInfoType(namedScalar) ? ".Name" : ".Id";
            b.Append("    if (").Append(local).AppendLine(" is null) {");
            if (emitDefault)
                EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
            b.Append("    } else if (").Append(local).Append(strProp).AppendLine(".Length == 0) {");
            if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
            EmitOpen("        ");
            b.Append("        sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
            if (supportIndentation) b.AppendLine("        __wrote = true;");
            b.AppendLine("    } else {");
            if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
            EmitOpen("        ");
            b.AppendLine("        sb.WriteByte((byte)'>');");
            b.Append("        sb.WriteFormat(").Append(local).AppendLine(");");
            EmitClose("        ");
            if (supportIndentation) b.AppendLine("        __wrote = true;");
            b.AppendLine("    }");
        }
        else if (core.IsQualifiedNameType(namedScalar))
        {
            string writeMethod = core.IsXmlQualifiedNameType(namedScalar) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
            string openPrefix = Utf8BytesExpr("<" + xmlName, supportsUtf8Literals);
            string nsDeclExpr = "(" + nsCond + " ? " + nsAttrUtf8 + " : global::System.ReadOnlySpan<byte>.Empty)";
            string closeTag = Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals);
            string emptyTag = "(" + nsCond + " ? " + Utf8BytesExpr("<" + xmlName + nsAttrLiteral + " />", supportsUtf8Literals) + " : " + Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals) + ")";
            b.Append("    if (").Append(local).AppendLine(" is null) {");
            if (emitDefault)
                EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
            b.AppendLine("    } else {");
            if (inPolyScope)
                b.AppendLine("        if (__dcScope.HasSyntheticBindings) return false;");
            if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
            b.Append("        sb.").Append(writeMethod).Append('(').Append(openPrefix).Append(", ").Append(nsDeclExpr).Append(", ")
                .Append(closeTag).Append(", ").Append(emptyTag).Append(", ").Append(local).Append(", ")
                .Append(Literal(childNs)).AppendLine(", null, Options.XmlEdition);");
            if (supportIndentation) b.AppendLine("        __wrote = true;");
            b.AppendLine("    }");
        }
        else if (core.IsVersionType(namedScalar) || core.IsIPAddressType(namedScalar) || core.IsIPEndPointType(namedScalar))
        {
            b.Append("    if (").Append(local).AppendLine(" is null) {");
            if (emitDefault)
                EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
            b.AppendLine("    } else {");
            if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
            EmitOpen("        ");
            b.AppendLine("        sb.WriteByte((byte)'>');");
            b.Append("        sb.WriteFormat(").Append(local).AppendLine(");");
            EmitClose("        ");
            if (supportIndentation) b.AppendLine("        __wrote = true;");
            b.AppendLine("    }");
        }
        else if (core.IsXmlHexBinaryType(namedScalar) || core.IsMemoryByteType(namedScalar) || core.IsReadOnlyMemoryByteType(namedScalar) || core.IsArraySegmentByteType(namedScalar))
        {
            string emptyCond(string expr) => core.IsXmlHexBinaryType(namedScalar) ? expr + ".Bytes.IsEmpty" : core.IsArraySegmentByteType(namedScalar) ? expr + ".Count == 0" : expr + ".IsEmpty";
            void WritePayload(string expr)
            {
                if (core.IsXmlHexBinaryType(namedScalar))
                    b.Append("sb.WriteHex(").Append(expr).Append(".Bytes);");
                else if (core.IsMemoryByteType(namedScalar))
                    b.Append("sb.WriteBase64((global::System.ReadOnlyMemory<byte>)").Append(expr).Append(");");
                else
                    b.Append("sb.WriteBase64(").Append(expr).Append(");");
            }

            if (isNullableVal)
            {
                string valExpr = local + ".Value";
                b.Append("    if (!").Append(local).AppendLine(".HasValue) {");
                if (emitDefault)
                    EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
                b.Append("    } else if (").Append(emptyCond(valExpr)).AppendLine(") {");
                if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen("        ");
                b.Append("        sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
                if (supportIndentation) b.AppendLine("        __wrote = true;");
                b.AppendLine("    } else {");
                if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen("        ");
                b.AppendLine("        sb.WriteByte((byte)'>');");
                b.Append("        "); WritePayload(valExpr); b.AppendLine();
                EmitClose("        ");
                if (supportIndentation) b.AppendLine("        __wrote = true;");
                b.AppendLine("    }");
            }
            else
            {
                if (!emitDefault)
                    b.Append("    if (").Append(NonDefaultCondition(local, namedScalar)).AppendLine(") {");
                b.Append("        if (").Append(emptyCond(local)).AppendLine(") {");
                if (supportIndentation) b.AppendLine("            if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen("            ");
                b.Append("            sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("        } else {");
                if (supportIndentation) b.AppendLine("            if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen("            ");
                b.AppendLine("            sb.WriteByte((byte)'>');");
                b.Append("            "); WritePayload(local); b.AppendLine();
                EmitClose("            ");
                b.AppendLine("        }");
                if (supportIndentation) b.AppendLine("        __wrote = true;");
                if (!emitDefault)
                    b.AppendLine("    }");
            }
        }
        else if (isNullableVal)
        {
            b.Append("    if (!").Append(local).AppendLine(".HasValue) {");
            if (emitDefault)
                EmitDcNilElement(b, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, "        ", inPolyScope);
            b.AppendLine("    } else {");
            if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
            EmitOpen("        ");
            b.AppendLine("        sb.WriteByte((byte)'>');");
            b.Append("        ");
            EmitWriteScalarValue(b, coreAssembly, memberType, local, supportsUtf8Literals);
            b.AppendLine();
            EmitClose("        ");
            if (supportIndentation) b.AppendLine("        __wrote = true;");
            b.AppendLine("    }");
        }
        else
        {
            if (!emitDefault)
                b.Append("    if (").Append(NonDefaultCondition(local, namedScalar)).AppendLine(") {");
            if (supportIndentation) b.AppendLine("        if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
            EmitOpen("        ");
            b.AppendLine("        sb.WriteByte((byte)'>');");
            b.Append("        ");
            EmitWriteScalarValue(b, coreAssembly, memberType, local, supportsUtf8Literals);
            b.AppendLine();
            EmitClose("        ");
            if (supportIndentation) b.AppendLine("        __wrote = true;");
            if (!emitDefault)
                b.AppendLine("    }");
        }
    }

    private static void EmitDcWriteCollectionItem(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        CoreAssemblyCache core,
        ITypeSymbol itemType,
        string itemName,
        string itemNs,
        string itemNsAttr,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> writeSet,
        HashSet<int> cyclicWriteIndices,
        Dictionary<int, List<(string Disc, int Idx)>> polyWriteDerived,
        HashSet<int> polyWriteScopeSet,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
        bool supportIndentation,
        bool callerHasDepth,
        bool inPolyScope,
        string parentNsExpr,
        bool supportsUtf8Literals,
        string indent,
        int depthOffset)
    {
        ITypeSymbol itemUnwrapped = UnwrapDcNullable(itemType);
        bool itemNullableVal = itemType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        string nilTag = "<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />";
        string emptyTag = "<" + itemName + itemNsAttr + " />";
        string openTag = "<" + itemName + itemNsAttr + ">";
        string closeTag = "</" + itemName + ">";
        string itemNameUtf8 = Utf8BytesExpr(itemName, supportsUtf8Literals);
        string itemNsAttrFullUtf8 = Utf8BytesExpr(" xmlns=\"" + EscapeXmlAttribute(itemNs) + "\"", supportsUtf8Literals);
        string itemDefaultNsExpr = inPolyScope ? "(__idp is not null ? " + parentNsExpr + " : " + Literal(itemNs) + ")" : Literal(itemNs);
        string depthExpr = callerHasDepth ? "depth + " + depthOffset.ToString(CultureInfo.InvariantCulture) : depthOffset.ToString(CultureInfo.InvariantCulture);

        void EmitItemNil(string ind)
        {
            if (inPolyScope)
                b.Append(ind).Append("__xmlDcNilTag(ref sb, ").Append(itemNameUtf8).Append(", ").Append(Literal(itemNs)).Append(", ").Append(itemNsAttrFullUtf8).Append(", ").Append(parentNsExpr).AppendLine(", in __dcScope);");
            else
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr(nilTag, supportsUtf8Literals)).AppendLine(");");
        }
        void EmitItemEmpty(string ind)
        {
            if (inPolyScope)
                b.Append(ind).Append("{ __xmlDcOpenTag(ref sb, ").Append(itemNameUtf8).Append(", ").Append(Literal(itemNs)).Append(", ").Append(itemNsAttrFullUtf8).Append(", ").Append(parentNsExpr).Append(", in __dcScope, out _); sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            else
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr(emptyTag, supportsUtf8Literals)).AppendLine(");");
        }
        void EmitItemOpen(string ind)
        {
            if (inPolyScope)
                b.Append(ind).Append("__xmlDcOpenTag(ref sb, ").Append(itemNameUtf8).Append(", ").Append(Literal(itemNs)).Append(", ").Append(itemNsAttrFullUtf8).Append(", ").Append(parentNsExpr).AppendLine(", in __dcScope, out var __idp);");
            else
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName + itemNsAttr, supportsUtf8Literals)).AppendLine(");");
        }
        void EmitItemClose(string ind)
        {
            if (inPolyScope)
                b.Append(ind).Append("__xmlDcCloseTag(ref sb, ").Append(itemNameUtf8).AppendLine(", __idp);");
            else
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr(closeTag, supportsUtf8Literals)).AppendLine(");");
        }

        if (IsDcDateTimeOffset(coreAssembly, itemUnwrapped))
        {
            if (itemNullableVal)
            {
                b.Append(indent).AppendLine("if (!__it.HasValue) {");
                EmitItemNil(indent + "    ");
                b.Append(indent).AppendLine("} else {");
                if (inPolyScope) b.Append(indent).AppendLine("    if (__dcScope.TryLookupNonEmpty(\"http://schemas.datacontract.org/2004/07/System\") is not null) return false;");
                EmitItemOpen(indent + "    ");
                b.Append(indent).AppendLine("    sb.WriteByte((byte)'>');");
                b.Append(indent).Append("    global::CoreXml.Internal.DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, __it.Value, ")
                    .Append(itemDefaultNsExpr).Append(", ").Append(supportIndentation ? "Options.WriteIndented" : "false")
                    .Append(", Options, ").Append(supportIndentation ? "depth + 2" : "0").AppendLine(");");
                EmitItemClose(indent + "    ");
                b.Append(indent).AppendLine("}");
            }
            else
            {
                b.Append(indent).AppendLine("{");
                if (inPolyScope) b.Append(indent).AppendLine("    if (__dcScope.TryLookupNonEmpty(\"http://schemas.datacontract.org/2004/07/System\") is not null) return false;");
                EmitItemOpen(indent + "    ");
                b.Append(indent).AppendLine("    sb.WriteByte((byte)'>');");
                b.Append(indent).Append("    global::CoreXml.Internal.DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, __it, ")
                    .Append(itemDefaultNsExpr).Append(", ").Append(supportIndentation ? "Options.WriteIndented" : "false")
                    .Append(", Options, ").Append(supportIndentation ? "depth + 2" : "0").AppendLine(");");
                EmitItemClose(indent + "    ");
                b.Append(indent).AppendLine("}");
            }
        }
        else if (itemUnwrapped is INamedTypeSymbol itemEnum && dcEnumPlans.TryGetValue(itemEnum, out DcFastEnumPlan? itemEnumPlan))
        {
            if (itemNullableVal)
            {
                b.Append(indent).AppendLine("if (!__it.HasValue) {");
                EmitItemNil(indent + "    ");
                b.Append(indent).AppendLine("} else {");
                EmitItemOpen(indent + "    ");
                b.Append(indent).Append("    int __tei = sb.Length; sb.WriteByte((byte)'>'); __xmlDcWriteEnum_").Append(itemEnumPlan.EnumIndex).AppendLine("(ref sb, __it.Value);");
                b.Append(indent).AppendLine("    if (sb.Length > __tei + 1) {");
                EmitItemClose(indent + "        ");
                b.Append(indent).Append("    } else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                b.Append(indent).AppendLine("}");
            }
            else
            {
                b.Append(indent).AppendLine("{");
                EmitItemOpen(indent + "    ");
                b.Append(indent).Append("    int __tei = sb.Length; sb.WriteByte((byte)'>'); __xmlDcWriteEnum_").Append(itemEnumPlan.EnumIndex).AppendLine("(ref sb, __it);");
                b.Append(indent).AppendLine("    if (sb.Length > __tei + 1) {");
                EmitItemClose(indent + "        ");
                b.Append(indent).Append("    } else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                b.Append(indent).AppendLine("}");
            }
        }
        else if (itemUnwrapped is INamedTypeSymbol itemScalar && IsDcFastWriteScalar(coreAssembly, itemScalar, extendedWriteScalars: true))
        {
            if (itemScalar.SpecialType == SpecialType.System_String)
            {
                b.Append(indent).AppendLine("if (__it is null) {"); EmitItemNil(indent + "    ");
                b.Append(indent).AppendLine("} else if (__it.Length == 0) {"); EmitItemEmpty(indent + "    ");
                b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).AppendLine("    sb.WriteByte((byte)'>'); __xmlDcAppendEscaped(ref sb, __it);"); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
            }
            else if (core.IsUriType(itemScalar))
            {
                b.Append(indent).AppendLine("if (__it is null) {"); EmitItemNil(indent + "    ");
                b.Append(indent).AppendLine("} else if (__it.OriginalString.Length == 0) {"); EmitItemEmpty(indent + "    ");
                b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).AppendLine("    sb.WriteByte((byte)'>'); __xmlDcAppendEscaped(ref sb, __it.OriginalString);"); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
            }
            else if (core.IsCultureInfoType(itemScalar) || core.IsTimeZoneInfoType(itemScalar))
            {
                string strProp = core.IsCultureInfoType(itemScalar) ? ".Name" : ".Id";
                b.Append(indent).AppendLine("if (__it is null) {"); EmitItemNil(indent + "    ");
                b.Append(indent).Append("} else if (__it").Append(strProp).AppendLine(".Length == 0) {"); EmitItemEmpty(indent + "    ");
                b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).AppendLine("    sb.WriteByte((byte)'>'); sb.WriteFormat(__it);"); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
            }
            else if (core.IsQualifiedNameType(itemScalar))
            {
                string writeMethod = core.IsXmlQualifiedNameType(itemScalar) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
                string nsDeclExpr = itemNsAttr.Length == 0 ? "global::System.ReadOnlySpan<byte>.Empty" : Utf8BytesExpr(itemNsAttr, supportsUtf8Literals);
                b.Append(indent).AppendLine("if (__it is null) {"); EmitItemNil(indent + "    ");
                b.Append(indent).AppendLine("} else {");
                if (inPolyScope) b.Append(indent).AppendLine("    if (__dcScope.HasSyntheticBindings) return false;");
                b.Append(indent).Append("    sb.").Append(writeMethod).Append('(')
                    .Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append(", ").Append(nsDeclExpr).Append(", ")
                    .Append(Utf8BytesExpr(closeTag, supportsUtf8Literals)).Append(", ").Append(Utf8BytesExpr(emptyTag, supportsUtf8Literals))
                    .Append(", __it, ").Append(Literal(itemNs)).AppendLine(", null, Options.XmlEdition);");
                b.Append(indent).AppendLine("}");
            }
            else if (core.IsVersionType(itemScalar) || core.IsIPAddressType(itemScalar) || core.IsIPEndPointType(itemScalar))
            {
                b.Append(indent).AppendLine("if (__it is null) {"); EmitItemNil(indent + "    ");
                b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).AppendLine("    sb.WriteByte((byte)'>'); sb.WriteFormat(__it);"); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
            }
            else if (core.IsArraySegmentByteType(itemScalar))
            {
                if (itemNullableVal)
                {
                    b.Append(indent).AppendLine("if (!__it.HasValue) {"); EmitItemNil(indent + "    ");
                    b.Append(indent).AppendLine("} else if (__it.Value.Count == 0) {"); EmitItemEmpty(indent + "    ");
                    b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).AppendLine("    sb.WriteByte((byte)'>'); sb.WriteBase64(__it.Value);"); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
                }
                else
                {
                    b.Append(indent).AppendLine("if (__it.Count == 0) {"); EmitItemEmpty(indent + "    ");
                    b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).AppendLine("    sb.WriteByte((byte)'>'); sb.WriteBase64(__it);"); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
                }
            }
            else if (core.IsXmlHexBinaryType(itemScalar))
            {
                if (itemNullableVal)
                {
                    b.Append(indent).AppendLine("if (!__it.HasValue) {"); EmitItemNil(indent + "    ");
                    b.Append(indent).AppendLine("} else if (__it.Value.Bytes.IsEmpty) {"); EmitItemEmpty(indent + "    ");
                    b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).AppendLine("    sb.WriteByte((byte)'>'); sb.WriteHex(__it.Value.Bytes);"); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
                }
                else
                {
                    b.Append(indent).AppendLine("if (__it.Bytes.IsEmpty) {"); EmitItemEmpty(indent + "    ");
                    b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).AppendLine("    sb.WriteByte((byte)'>'); sb.WriteHex(__it.Bytes);"); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
                }
            }
            else if (core.IsMemoryByteType(itemScalar) || core.IsReadOnlyMemoryByteType(itemScalar))
            {
                string castPrefix = core.IsMemoryByteType(itemScalar) ? "(global::System.ReadOnlyMemory<byte>)" : "";
                if (itemNullableVal)
                {
                    b.Append(indent).AppendLine("if (!__it.HasValue) {"); EmitItemNil(indent + "    ");
                    b.Append(indent).AppendLine("} else if (__it.Value.IsEmpty) {"); EmitItemEmpty(indent + "    ");
                    b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).Append("    sb.WriteByte((byte)'>'); sb.WriteBase64(").Append(castPrefix).AppendLine("__it.Value);"); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
                }
                else
                {
                    b.Append(indent).AppendLine("if (__it.IsEmpty) {"); EmitItemEmpty(indent + "    ");
                    b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).Append("    sb.WriteByte((byte)'>'); sb.WriteBase64(").Append(castPrefix).AppendLine("__it);"); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
                }
            }
            else if (itemNullableVal)
            {
                b.Append(indent).AppendLine("if (!__it.HasValue) {"); EmitItemNil(indent + "    ");
                b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).Append("    sb.WriteByte((byte)'>'); "); EmitWriteScalarValue(b, coreAssembly, itemType, "__it", supportsUtf8Literals); b.AppendLine(); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
            }
            else
            {
                b.Append(indent).AppendLine("{"); EmitItemOpen(indent + "    "); b.Append(indent).Append("    sb.WriteByte((byte)'>'); "); EmitWriteScalarValue(b, coreAssembly, itemType, "__it", supportsUtf8Literals); b.AppendLine(); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
            }
        }
        else if (IsByteArray(itemUnwrapped))
        {
            b.Append(indent).AppendLine("if (__it is null) {"); EmitItemNil(indent + "    ");
            b.Append(indent).AppendLine("} else if (__it.Length == 0) {"); EmitItemEmpty(indent + "    ");
            b.Append(indent).AppendLine("} else {"); EmitItemOpen(indent + "    "); b.Append(indent).AppendLine("    sb.WriteByte((byte)'>'); sb.WriteBase64(__it);"); EmitItemClose(indent + "    "); b.Append(indent).AppendLine("}");
        }
        else if (itemUnwrapped is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int itemNestedIdx) && writeSet.Contains(itemNestedIdx))
        {
            string itemFqn = itemNested.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            bool itemIsStruct = itemNested.TypeKind == TypeKind.Struct;
            bool itemHasDepth = supportIndentation || cyclicWriteIndices.Contains(itemNestedIdx);
            bool itemInScope = polyWriteScopeSet.Contains(itemNestedIdx);
            string itemDepthArg = itemHasDepth ? ", " + depthExpr : "";
            string itemScopeArg = itemInScope ? ", ref __dcScope" : "";
            if (polyWriteDerived.ContainsKey(itemNestedIdx))
            {
                b.Append(indent).AppendLine("if (__it is null) {"); EmitItemNil(indent + "    ");
                b.Append(indent).AppendLine("} else {");
                b.Append(indent).Append("    if (!__xmlDcWritePoly_").Append(itemNestedIdx).Append("(ref sb, __it, ")
                    .Append(itemNameUtf8).Append(", ").Append(Literal(itemNs)).Append(", ").Append(parentNsExpr)
                    .Append(", false, ").Append(depthExpr).AppendLine(", ref __dcScope)) return false;");
                b.Append(indent).AppendLine("}");
            }
            else if (itemIsStruct && !itemNullableVal)
            {
                string itemArgPrefix = DcWriteUsesInParam(plans[itemNestedIdx]) ? "in " : "";
                b.Append(indent).AppendLine("{");
                EmitItemOpen(indent + "    ");
                b.Append(indent).AppendLine("    int __tei = sb.Length;");
                b.Append(indent).AppendLine("    sb.WriteByte((byte)'>');");
                b.Append(indent).Append("    if (!__xmlDcWrite_").Append(itemNestedIdx).Append("(ref sb, ").Append(itemArgPrefix).Append("__it")
                    .Append(itemDepthArg).Append(", ").Append(itemDefaultNsExpr).Append(itemScopeArg).AppendLine(")) return false;");
                b.Append(indent).AppendLine("    if (sb.Length > __tei + 1) {");
                EmitItemClose(indent + "        ");
                b.Append(indent).Append("    } else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                b.Append(indent).AppendLine("}");
            }
            else if (itemIsStruct)
            {
                string itemArgPrefix = DcWriteUsesInParam(plans[itemNestedIdx]) ? "in " : "";
                b.Append(indent).AppendLine("if (!__it.HasValue) {"); EmitItemNil(indent + "    ");
                b.Append(indent).AppendLine("} else {");
                b.Append(indent).AppendLine("    var __itv = __it.Value;");
                EmitItemOpen(indent + "    ");
                b.Append(indent).AppendLine("    int __tei = sb.Length;");
                b.Append(indent).AppendLine("    sb.WriteByte((byte)'>');");
                b.Append(indent).Append("    if (!__xmlDcWrite_").Append(itemNestedIdx).Append("(ref sb, ").Append(itemArgPrefix).Append("__itv")
                    .Append(itemDepthArg).Append(", ").Append(itemDefaultNsExpr).Append(itemScopeArg).AppendLine(")) return false;");
                b.Append(indent).AppendLine("    if (sb.Length > __tei + 1) {");
                EmitItemClose(indent + "        ");
                b.Append(indent).Append("    } else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                b.Append(indent).AppendLine("}");
            }
            else
            {
                b.Append(indent).AppendLine("if (__it is null) {"); EmitItemNil(indent + "    ");
                b.Append(indent).AppendLine("} else {");
                b.Append(indent).Append("    if (((global::System.Object)__it).GetType() != typeof(").Append(itemFqn).AppendLine(")) return false;");
                EmitItemOpen(indent + "    ");
                b.Append(indent).AppendLine("    int __tei = sb.Length;");
                b.Append(indent).AppendLine("    sb.WriteByte((byte)'>');");
                b.Append(indent).Append("    if (!__xmlDcWrite_").Append(itemNestedIdx).Append("(ref sb, __it")
                    .Append(itemDepthArg).Append(", ").Append(itemDefaultNsExpr).Append(itemScopeArg).AppendLine(")) return false;");
                b.Append(indent).AppendLine("    if (sb.Length > __tei + 1) {");
                EmitItemClose(indent + "        ");
                b.Append(indent).Append("    } else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                b.Append(indent).AppendLine("}");
            }
        }
    }

    private static void EmitDcNilElement(StringBuilder b, string xmlName, string childNs, string nsCond, string nsAttrLiteral, bool supportIndentation, bool supportsUtf8Literals, string indent, bool inPolyScope = false)
    {
        if (supportIndentation)
            b.Append(indent).AppendLine("if (Options.WriteIndented) __xmlDcAppendLayout(ref sb, depth + 1);");
        if (inPolyScope)
        {
            b.Append(indent).Append("__xmlDcNilTag(ref sb, ").Append(Utf8BytesExpr(xmlName, supportsUtf8Literals)).Append(", ")
                .Append(Literal(childNs)).Append(", ").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).AppendLine(", parentNs, in __dcScope);");
        }
        else
        {
            b.Append(indent).Append("sb.Write(").Append(Utf8BytesExpr("<" + xmlName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals))
                .Append("); if (").Append(nsCond).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals))
                .Append("); sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
        }
        if (supportIndentation)
            b.Append(indent).AppendLine("__wrote = true;");
    }

    private static void EmitDcFastReadSection(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> fastReadIndices,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
        HashSet<int> modelsUsingDto,
        HashSet<int> modelsUsingEnums,
        HashSet<int> modelsUsingDicts,
        string editionCheck,
        bool supportsUtf8Literals,
        bool canSkipElement,
        bool canConsumeNilBody,
        bool canFastScalars,
        bool canPendingBuffer)
    {
        var readSet = new HashSet<int>(fastReadIndices);
        bool canHasOtherAttrs = CoreAssemblyCache.Get(coreAssembly).CanEmitPolymorphicFastRead;
        var polyReadScopeSet = ComputeDcPolyScopeSet(plans, planByType, fastReadIndices, polyReadDerived, isRead: true);
        var structModels = ComputeDcStructPendingModels(plans, planByType, fastReadIndices, readSet, polyReadDerived, canPendingBuffer);
        ComputeDcModelsWithBuffers(plans, planByType, fastReadIndices, readSet, structModels, polyReadDerived, canPendingBuffer, out var concreteHasBuffers, out var polyHasBuffers);
        var structCollectionItems = ComputeDcStructCollectionItemModels(plans, planByType, fastReadIndices, structModels);

        foreach (int idx in fastReadIndices)
        {
            if (!IsAbstractOrInterface(plans[idx].Type))
            {
                EmitDcPendingType(b, idx, plans[idx], planByType, readSet, structModels, concreteHasBuffers, polyHasBuffers, structCollectionItems, polyReadDerived, canPendingBuffer);
                EmitDcReadMethod(b, coreAssembly, idx, plans, planByType, readSet, structModels, concreteHasBuffers, polyHasBuffers, polyReadDerived, dcEnumPlans, supportsUtf8Literals, canSkipElement, canConsumeNilBody, canFastScalars, canPendingBuffer, canHasOtherAttrs);
                EmitDcMaterializeMethod(b, idx, plans, planByType, readSet, structModels, polyReadDerived, canPendingBuffer);
            }
            if (polyReadDerived.TryGetValue(idx, out var derivedList))
            {
                EmitDcPolyPendingType(b, idx, plans, derivedList, structModels, concreteHasBuffers, polyHasBuffers);
                EmitDcPolyReadMethod(b, idx, plans, derivedList, structModels, concreteHasBuffers, supportsUtf8Literals);
                EmitDcPolyMaterializeMethod(b, idx, plans, derivedList, structModels);
            }
        }

        string dcReadGuardPrefix = editionCheck +
            "Options.XmlVersion != global::CoreXml.XmlVersion.Xml10 || " +
            "(Options.ReferenceHandler is not null && !object.ReferenceEquals(Options.ReferenceHandler, global::CoreXml.Serialization.XmlReferenceHandler.PreserveDataContractIsReference)) || " +
            "Options.XopResolver is not null || " +
            "Options.AllowDtd || " +
            "Options.ApplyDefaultValuesOnRead || " +
            "Options.UseCollectionPropertyNameAsItemName || " +
            "Options.TypeDiscriminatorAttribute is not null || " +
            "Options.PropertyNameCaseInsensitive || " +
            "Options.RespectRequiredConstructorParameters || " +
            "Options.RespectNullableAnnotations || " +
            "Options.UnmappedMemberHandling != default || " +
            "Options.MaxDepth != 64 || " +
            "xml.Length > Options.MaxCharactersInDocument || ";

        void EmitDcRootReadBody(int idx, bool isNullableRoot, string failStmt)
        {
            DcModelPlan plan = plans[idx];
            bool isPolyRoot = polyReadDerived.ContainsKey(idx);
            if (polyReadScopeSet.Contains(idx))
                b.Append("        if (!Options.UseXsiTypeDiscriminator) ").AppendLine(failStmt);

            if (isPolyRoot)
            {
                bool needsPolyDispose = polyHasBuffers.Contains(idx);
                b.AppendLine("        var r = new global::CoreXml.Internal.FastXmlReader(xml);");
                b.AppendLine("        var __root = r.SkipRootOpenTag();");
                b.Append("        if (!r.TryResolveElementTag(__root, out var __rootLocal, out var __rootNs) || !")
                    .Append(TagEqualsExpr("__rootLocal", plan.WireName, supportsUtf8Literals))
                    .Append(" || r.StructuralError || ")
                    .Append(plan.NamespaceUri.Length == 0
                        ? "__rootNs != null"
                        : "!string.Equals(__rootNs, " + Literal(plan.NamespaceUri) + ", global::System.StringComparison.Ordinal)")
                    .Append(") ").AppendLine(failStmt);
                b.AppendLine("        if (r.IsNilElement()) {");
                b.Append("            if (r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null) || ")
                    .Append(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing")
                    .Append(" || !r.AtDocumentEnd()) ").AppendLine(failStmt);
                b.AppendLine("            value = null; return true;");
                b.AppendLine("        }");
                b.Append("        var __p = __xmlDcReadPoly_").Append(idx).AppendLine("(ref r, 1);");
                b.Append("        if (__p is null) ").AppendLine(failStmt);
                if (needsPolyDispose)
                {
                    b.AppendLine("        try {");
                    b.Append("            if (!r.AtDocumentEnd()) ").AppendLine(failStmt);
                    b.Append("            value = __xmlDcMatPoly_").Append(idx).AppendLine("(__p);");
                    b.AppendLine("            return true;");
                    b.AppendLine("        } finally { __p.Dispose(); }");
                }
                else
                {
                    b.Append("        if (!r.AtDocumentEnd()) ").AppendLine(failStmt);
                    b.Append("        value = __xmlDcMatPoly_").Append(idx).AppendLine("(__p);");
                    b.AppendLine("        return true;");
                }
                return;
            }

            bool isStructPending = structModels.Contains(idx);
            bool needsDispose = concreteHasBuffers.Contains(idx);
            bool hasRequired = plan.Members.Exists(m => m.IsRequired);

            if (isNullableRoot)
            {
                string nsAttr = plan.NamespaceUri.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(plan.NamespaceUri) + "\"";
                b.Append("        if (global::System.MemoryExtensions.SequenceEqual<byte>(xml, ")
                    .Append(Utf8BytesExpr("<" + plan.WireName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttr + " />", supportsUtf8Literals))
                    .AppendLine(")) { value = null; return true; }");
            }
            b.AppendLine("        var r = new global::CoreXml.Internal.FastXmlReader(xml);");
            b.AppendLine("        var __root = r.SkipRootOpenTag();");
            b.Append("        if (!r.TryResolveElementTag(__root, out var __rootLocal, out var __rootNs) || !")
                .Append(TagEqualsExpr("__rootLocal", plan.WireName, supportsUtf8Literals))
                .Append(" || r.StructuralError || ")
                .Append(plan.NamespaceUri.Length == 0
                    ? "__rootNs != null"
                    : "!string.Equals(__rootNs, " + Literal(plan.NamespaceUri) + ", global::System.StringComparison.Ordinal)")
                .Append(") ").AppendLine(failStmt);

            if (isNullableRoot)
            {
                b.AppendLine("        if (r.IsNilElement()) {");
                if (canHasOtherAttrs)
                    b.Append("            if (r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null) || ").Append(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing").Append(" || !r.AtDocumentEnd()) ").AppendLine(failStmt);
                else
                    b.Append("            if (Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null || Options.ReferenceHandler is not null || ").Append(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing").Append(" || !r.AtDocumentEnd()) ").AppendLine(failStmt);
                b.AppendLine("            value = null; return true;");
                b.AppendLine("        }");
            }
            else
            {
                b.Append("        if (r.IsNilElement()) ").AppendLine(failStmt);
            }
            b.Append("        if (r.HasAttributes) ").AppendLine(failStmt);

            if (!hasRequired)
            {
                b.Append("        if (r.IsSelfClosing) { if (!r.AtDocumentEnd()) ").Append(failStmt).Append(" value = ")
                    .Append(BuildDcCreateInstanceExpr(idx, plan)).AppendLine("; return true; }");
            }
            else
            {
                b.Append("        if (r.IsSelfClosing) ").AppendLine(failStmt);
            }

            if (isStructPending)
            {
                if (needsDispose)
                {
                    b.Append("        __xmlDcPending_").Append(idx).AppendLine(" __p = default;");
                    b.AppendLine("        try {");
                    b.Append("            if (!__xmlDcRead_").Append(idx).Append("(ref r, out __p, 1)) ").AppendLine(failStmt);
                    b.Append("            if (!r.AtDocumentEnd()) ").AppendLine(failStmt);
                    b.Append("            value = __xmlDcMat_").Append(idx).AppendLine("(in __p);");
                    b.AppendLine("            return true;");
                    b.AppendLine("        } finally { __p.Dispose(); }");
                }
                else
                {
                    b.Append("        if (!__xmlDcRead_").Append(idx).Append("(ref r, out var __p, 1)) ").AppendLine(failStmt);
                    b.Append("        if (!r.AtDocumentEnd()) ").AppendLine(failStmt);
                    b.Append("        value = __xmlDcMat_").Append(idx).AppendLine("(in __p);");
                    b.AppendLine("        return true;");
                }
            }
            else
            {
                b.Append("        var __p = __xmlDcRead_").Append(idx).AppendLine("(ref r, 1);");
                b.Append("        if (__p is null) ").AppendLine(failStmt);
                if (needsDispose)
                {
                    b.AppendLine("        try {");
                    b.Append("            if (!r.AtDocumentEnd()) ").AppendLine(failStmt);
                    b.Append("            value = __xmlDcMat_").Append(idx).AppendLine("(__p);");
                    b.AppendLine("            return true;");
                    b.AppendLine("        } finally { __p.Dispose(); }");
                }
                else
                {
                    b.Append("        if (!r.AtDocumentEnd()) ").AppendLine(failStmt);
                    b.Append("        value = __xmlDcMat_").Append(idx).AppendLine("(__p);");
                    b.AppendLine("        return true;");
                }
            }
        }

        foreach (int idx in fastReadIndices)
        {
            DcModelPlan plan = plans[idx];
            if (plan.Type.TypeKind != TypeKind.Struct) continue;
            string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string localConvCall = "__xmlDcAreConvertersSafe(Options.Converters, " +
                (modelsUsingDto.Contains(idx) ? "out bool __hasDcDto" : "out _") + ", " +
                (modelsUsingEnums.Contains(idx) ? "out bool __hasDcEnums" : "out _") + ", " +
                (modelsUsingDicts.Contains(idx) ? "out bool __hasDcDicts" : "out _") + ")";

            b.Append("private bool __xmlDcTryDeserializeTyped_").Append(idx).Append("(global::System.ReadOnlySpan<byte> xml, out ").Append(full).AppendLine(" value) {");
            b.Append("    if (").Append(dcReadGuardPrefix).Append('!').Append(localConvCall).AppendLine(") { value = default; return false; }");
            if (modelsUsingDto.Contains(idx))
                b.AppendLine("    if (!__hasDcDto) { value = default; return false; }");
            if (modelsUsingEnums.Contains(idx))
                b.AppendLine("    if (!__hasDcEnums) { value = default; return false; }");
            if (modelsUsingDicts.Contains(idx))
                b.AppendLine("    if (!__hasDcDicts) { value = default; return false; }");
            EmitDcRootReadBody(idx, isNullableRoot: false, "{ value = default; return false; }");
            b.AppendLine("}");

            b.Append("private bool __xmlDcTryDeserializeTypedNull_").Append(idx).Append("(global::System.ReadOnlySpan<byte> xml, out ").Append(full).AppendLine("? value) {");
            b.Append("    if (").Append(dcReadGuardPrefix).Append('!').Append(localConvCall).AppendLine(") { value = null; return false; }");
            if (modelsUsingDto.Contains(idx))
                b.AppendLine("    if (!__hasDcDto) { value = null; return false; }");
            if (modelsUsingEnums.Contains(idx))
                b.AppendLine("    if (!__hasDcEnums) { value = null; return false; }");
            if (modelsUsingDicts.Contains(idx))
                b.AppendLine("    if (!__hasDcDicts) { value = null; return false; }");
            EmitDcRootReadBody(idx, isNullableRoot: true, "{ value = null; return false; }");
            b.AppendLine("}");
        }

        if (CanEmitSupportsFastDeserialize(coreAssembly))
            b.AppendLine("protected override bool SupportsFastDeserialize() => true;");

        bool anyReadDto = fastReadIndices.Exists(i => plans[i].Type.TypeKind != TypeKind.Struct && modelsUsingDto.Contains(i));
        bool anyReadEnum = fastReadIndices.Exists(i => plans[i].Type.TypeKind != TypeKind.Struct && modelsUsingEnums.Contains(i));
        bool anyReadDict = fastReadIndices.Exists(i => plans[i].Type.TypeKind != TypeKind.Struct && modelsUsingDicts.Contains(i));
        string convCall = "__xmlDcAreConvertersSafe(Options.Converters, " +
            (anyReadDto ? "out bool __hasDcDto" : "out _") + ", " +
            (anyReadEnum ? "out bool __hasDcEnums" : "out _") + ", " +
            (anyReadDict ? "out bool __hasDcDicts" : "out _") + ")";

        b.AppendLine("public override bool TryDeserialize(global::System.Type type, global::System.ReadOnlySpan<byte> xml, out object? value) {");
        b.Append("    if (").Append(dcReadGuardPrefix).Append('!').Append(convCall).AppendLine(") { value = null; return false; }");

        foreach (int idx in fastReadIndices)
        {
            DcModelPlan plan = plans[idx];
            string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (plan.Type.TypeKind == TypeKind.Struct)
            {
                b.Append("    if (type == typeof(").Append(full).Append(")) { if (__xmlDcTryDeserializeTyped_").Append(idx).AppendLine("(xml, out var __tv)) { value = __tv; return true; } value = null; return false; }");
                b.Append("    if (type == typeof(").Append(full).Append("?)) { if (__xmlDcTryDeserializeTypedNull_").Append(idx).AppendLine("(xml, out var __tv)) { value = __tv; return true; } value = null; return false; }");
                continue;
            }
            b.Append("    if (type == typeof(").Append(full).AppendLine(")) {");
            if (modelsUsingDto.Contains(idx))
                b.AppendLine("        if (!__hasDcDto) { value = null; return false; }");
            if (modelsUsingEnums.Contains(idx))
                b.AppendLine("        if (!__hasDcEnums) { value = null; return false; }");
            if (modelsUsingDicts.Contains(idx))
                b.AppendLine("        if (!__hasDcDicts) { value = null; return false; }");
            EmitDcRootReadBody(idx, isNullableRoot: false, "{ value = null; return false; }");
            b.AppendLine("    }");
        }

        b.AppendLine("    value = null;");
        b.AppendLine("    return false;");
        b.AppendLine("}");
    }

    private static void EmitDcPolyPendingType(
        StringBuilder b,
        int baseIdx,
        List<DcModelPlan> plans,
        List<(string Disc, int Idx)> derivedList,
        HashSet<int> structModels,
        HashSet<int> concreteHasBuffers,
        HashSet<int> polyHasBuffers)
    {
        bool hasConcreteBase = !IsAbstractOrInterface(plans[baseIdx].Type);
        b.Append("private sealed class __xmlDcPolyPending_").Append(baseIdx).AppendLine(" {");
        b.AppendLine("    public int Kind;");
        if (hasConcreteBase)
        {
            b.Append("    public __xmlDcPending_").Append(baseIdx)
                .Append(structModels.Contains(baseIdx) ? " P0;" : "? P0;").AppendLine();
        }
        for (int i = 0; i < derivedList.Count; i++)
        {
            int dIdx = derivedList[i].Idx;
            b.Append("    public __xmlDcPending_").Append(dIdx)
                .Append(structModels.Contains(dIdx) ? " P" : "? P").Append(i + 1).AppendLine(";");
        }
        if (polyHasBuffers.Contains(baseIdx))
        {
            b.AppendLine("    public void Dispose() {");
            b.AppendLine("        switch (Kind) {");
            if (hasConcreteBase && concreteHasBuffers.Contains(baseIdx))
            {
                b.AppendLine(structModels.Contains(baseIdx)
                    ? "            case 0: P0.Dispose(); break;"
                    : "            case 0: P0?.Dispose(); break;");
            }
            for (int i = 0; i < derivedList.Count; i++)
            {
                int dIdx = derivedList[i].Idx;
                if (!concreteHasBuffers.Contains(dIdx)) continue;
                int slot = i + 1;
                b.Append("            case ").Append(slot).Append(": P").Append(slot)
                    .AppendLine(structModels.Contains(dIdx) ? ".Dispose(); break;" : "?.Dispose(); break;");
            }
            b.AppendLine("        }");
            b.AppendLine("    }");
        }
        b.AppendLine("}");
    }

    private static void EmitDcPolyReadMethod(
        StringBuilder b,
        int baseIdx,
        List<DcModelPlan> plans,
        List<(string Disc, int Idx)> derivedList,
        HashSet<int> structModels,
        HashSet<int> concreteHasBuffers,
        bool supportsUtf8Literals)
    {
        DcModelPlan basePlan = plans[baseIdx];
        bool hasConcreteBase = !IsAbstractOrInterface(basePlan.Type);
        string polyPending = string.Create(CultureInfo.InvariantCulture, $"__xmlDcPolyPending_{baseIdx}");

        b.Append("private static ").Append(polyPending).Append("? __xmlDcReadPoly_").Append(baseIdx)
            .AppendLine("(ref global::CoreXml.Internal.FastXmlReader r, int __depth) {");
        b.AppendLine("    if (__depth >= 64 || r.StructuralError) return null;");
        b.AppendLine("    if (!r.TryReadXsiTypeDiscriminator(out bool __found, out string? __loc, out string? __ns)) return null;");
        b.AppendLine("    int __kind = -1;");
        b.AppendLine("    if (!__found) {");
        b.AppendLine(hasConcreteBase ? "        __kind = 0;" : "        return null;");
        b.AppendLine("    } else {");
        b.AppendLine("        string __elemNs = r.CurrentElementNamespaceUri() ?? string.Empty;");

        var grouped = new Dictionary<string, List<(int Slot, int Idx)>>(StringComparer.Ordinal);
        var orderedDiscs = new List<string>();
        for (int i = 0; i < derivedList.Count; i++)
        {
            string disc = derivedList[i].Disc;
            if (!grouped.TryGetValue(disc, out var list))
            {
                list = [];
                grouped[disc] = list;
                orderedDiscs.Add(disc);
            }
            list.Add((i + 1, derivedList[i].Idx));
        }

        b.AppendLine("        switch (__loc) {");
        for (int g = 0; g < orderedDiscs.Count; g++)
        {
            string disc = orderedDiscs[g];
            b.Append("            case ").Append(Literal(disc)).AppendLine(":");
            var entries = grouped[disc];
            for (int e = 0; e < entries.Count; e++)
            {
                int slot = entries[e].Slot;
                string dNs = plans[entries[e].Idx].NamespaceUri;
                string cond = dNs.Length == 0
                    ? "true"
                    : "(__ns is null || string.Equals(__ns, " + Literal(dNs) + ", global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal))";
                b.Append(e == 0 ? "                if (" : "                else if (").Append(cond).Append(") __kind = ").Append(slot).AppendLine(";");
            }
            b.AppendLine("                break;");
        }
        b.AppendLine("        }");

        if (hasConcreteBase)
        {
            string bNs = basePlan.NamespaceUri;
            string bNsCond = bNs.Length == 0
                ? ""
                : " && (__ns is null || string.Equals(__ns, " + Literal(bNs) + ", global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal))";
            b.Append("        if (__kind < 0 && string.Equals(__loc, ").Append(Literal(basePlan.WireName))
                .Append(", global::System.StringComparison.Ordinal)").Append(bNsCond).AppendLine(") __kind = 0;");
        }
        b.AppendLine("        if (__kind < 0) return null;");
        b.AppendLine("    }");
        b.AppendLine("    if (r.HasOtherAttributes(false, __found, global::System.ReadOnlySpan<byte>.Empty, null)) return null;");
        b.AppendLine("    switch (__kind) {");

        void EmitReadBranch(int slot, int targetIdx)
        {
            bool allowEmpty = !plans[targetIdx].Members.Exists(cm => cm.IsRequired);
            bool isTargetStruct = structModels.Contains(targetIdx);
            bool targetHasBuffers = concreteHasBuffers.Contains(targetIdx);
            b.Append("        case ").Append(slot).AppendLine(": {");
            if (allowEmpty)
            {
                b.Append("            if (r.IsSelfClosing) return new ").Append(polyPending).Append(" { Kind = ").Append(slot)
                    .Append(", P").Append(slot).Append(isTargetStruct ? " = default };" : string.Create(CultureInfo.InvariantCulture, $" = new __xmlDcPending_{targetIdx}() }};")).AppendLine();
            }
            else
            {
                b.AppendLine("            if (r.IsSelfClosing) return null;");
            }
            if (isTargetStruct && targetHasBuffers)
            {
                b.Append("            __xmlDcPending_").Append(targetIdx).AppendLine(" __bp = default;");
                b.AppendLine("            try {");
                b.Append("                if (!__xmlDcRead_").Append(targetIdx).AppendLine("(ref r, out __bp, __depth)) return null;");
                b.Append("                return new ").Append(polyPending).Append(" { Kind = ").Append(slot)
                    .Append(", P").Append(slot).AppendLine(" = __bp };");
                b.AppendLine("            } catch { __bp.Dispose(); throw; }");
            }
            else if (isTargetStruct)
            {
                b.Append("            if (!__xmlDcRead_").Append(targetIdx).AppendLine("(ref r, out var __bp, __depth)) return null;");
                b.Append("            return new ").Append(polyPending).Append(" { Kind = ").Append(slot)
                    .Append(", P").Append(slot).AppendLine(" = __bp };");
            }
            else
            {
                b.Append("            var __bp = __xmlDcRead_").Append(targetIdx).AppendLine("(ref r, __depth);");
                b.AppendLine("            if (__bp is null) return null;");
                if (targetHasBuffers)
                {
                    b.Append("            try { return new ").Append(polyPending).Append(" { Kind = ").Append(slot)
                        .Append(", P").Append(slot).AppendLine(" = __bp }; } catch { __bp.Dispose(); throw; }");
                }
                else
                {
                    b.Append("            return new ").Append(polyPending).Append(" { Kind = ").Append(slot)
                        .Append(", P").Append(slot).AppendLine(" = __bp };");
                }
            }
            b.AppendLine("        }");
        }

        if (hasConcreteBase)
            EmitReadBranch(0, baseIdx);
        for (int i = 0; i < derivedList.Count; i++)
            EmitReadBranch(i + 1, derivedList[i].Idx);

        b.AppendLine("        default: return null;");
        b.AppendLine("    }");
        b.AppendLine("}");
    }

    private static void EmitDcPolyMaterializeMethod(
        StringBuilder b,
        int baseIdx,
        List<DcModelPlan> plans,
        List<(string Disc, int Idx)> derivedList,
        HashSet<int> structModels)
    {
        DcModelPlan basePlan = plans[baseIdx];
        string baseFqn = basePlan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        bool hasConcreteBase = !IsAbstractOrInterface(basePlan.Type);

        b.Append("private static ").Append(baseFqn).Append(" __xmlDcMatPoly_").Append(baseIdx)
            .Append("(__xmlDcPolyPending_").Append(baseIdx).AppendLine(" p) {");
        b.AppendLine("    switch (p.Kind) {");
        if (hasConcreteBase)
        {
            b.Append("        case 0: return __xmlDcMat_").Append(baseIdx)
                .AppendLine(structModels.Contains(baseIdx) ? "(in p.P0);" : "(p.P0!);");
        }
        for (int i = 0; i < derivedList.Count; i++)
        {
            int slot = i + 1;
            int dIdx = derivedList[i].Idx;
            b.Append("        case ").Append(slot).Append(": return __xmlDcMat_").Append(dIdx)
                .Append(structModels.Contains(dIdx) ? "(in p.P" : "(p.P").Append(slot)
                .AppendLine(structModels.Contains(dIdx) ? ");" : "!);");
        }
        b.AppendLine("        default: throw new global::System.InvalidOperationException();");
        b.AppendLine("    }");
        b.AppendLine("}");
    }

    private static HashSet<int> ComputeDcStructPendingModels(
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> fastReadIndices,
        HashSet<int> readSet,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        bool canPendingBuffer)
    {
        var structModels = new HashSet<int>();
        foreach (int idx in fastReadIndices)
        {
            if (IsAbstractOrInterface(plans[idx].Type) || polyReadDerived.ContainsKey(idx)) continue;
            if (plans[idx].Members.Count > 16) continue;
            if (!CanDcReachSelfInStructLayout(plans, planByType, idx, readSet, polyReadDerived, canPendingBuffer))
                structModels.Add(idx);
        }
        return structModels;
    }

    private static bool CanDcReachSelfInStructLayout(
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        int startIdx,
        HashSet<int> readSet,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        bool canPendingBuffer)
    {
        var visited = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(startIdx);
        while (stack.Count > 0)
        {
            int cur = stack.Pop();
            if (polyReadDerived.TryGetValue(cur, out var dl))
            {
                for (int i = 0; i < dl.Count; i++)
                {
                    int dIdx = dl[i].Idx;
                    if (dIdx == startIdx) return true;
                    if (visited.Add(dIdx)) stack.Push(dIdx);
                }
            }
            if (IsAbstractOrInterface(plans[cur].Type)) continue;
            foreach (DcMemberPlan member in plans[cur].Members)
            {
                ITypeSymbol t = UnwrapDcNullable(member.MemberType);
                if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx))
                {
                    if (nIdx == startIdx) return true;
                    if (visited.Add(nIdx)) stack.Push(nIdx);
                }
                else if (canPendingBuffer && TryGetDcFastCollection(t, out ITypeSymbol? itemType, out _))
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

    private static void ComputeDcModelsWithBuffers(
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        List<int> fastReadIndices,
        HashSet<int> readSet,
        HashSet<int> structModels,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        bool canPendingBuffer,
        out HashSet<int> concreteHasBuffers,
        out HashSet<int> polyHasBuffers)
    {
        var concrete = new HashSet<int>();
        var poly = new HashSet<int>();
        concreteHasBuffers = concrete;
        polyHasBuffers = poly;
        if (!canPendingBuffer) return;

        bool ChildNeedsDispose(int childIdx) =>
            polyReadDerived.ContainsKey(childIdx) ? poly.Contains(childIdx) : concrete.Contains(childIdx);

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (int idx in fastReadIndices)
            {
                if (polyReadDerived.TryGetValue(idx, out var dl) && !poly.Contains(idx))
                {
                    bool polyNeeds = !IsAbstractOrInterface(plans[idx].Type) && concrete.Contains(idx);
                    if (!polyNeeds)
                    {
                        for (int i = 0; i < dl.Count; i++)
                        {
                            if (concrete.Contains(dl[i].Idx)) { polyNeeds = true; break; }
                        }
                    }
                    if (polyNeeds && poly.Add(idx))
                        changed = true;
                }
                if (IsAbstractOrInterface(plans[idx].Type) || concrete.Contains(idx)) continue;
                foreach (DcMemberPlan member in plans[idx].Members)
                {
                    ITypeSymbol t = UnwrapDcNullable(member.MemberType);
                    if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx) && ChildNeedsDispose(nIdx))
                    {
                        concrete.Add(idx);
                        changed = true;
                        break;
                    }
                    if (TryGetDcFastCollection(t, out ITypeSymbol? itemType, out _))
                    {
                        ITypeSymbol itemActual = UnwrapDcNullable(itemType!);
                        if (itemActual is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int niIdx) &&
                            readSet.Contains(niIdx) && (structModels.Contains(niIdx) || ChildNeedsDispose(niIdx)))
                        {
                            concrete.Add(idx);
                            changed = true;
                            break;
                        }
                    }
                    if (TryGetDcFastDictionary(t, out _, out _, out ITypeSymbol dValType, out _))
                    {
                        ITypeSymbol valActual = UnwrapDcNullable(dValType);
                        if (valActual is INamedTypeSymbol valNested && planByType.TryGetValue(valNested, out int nvIdx) &&
                            readSet.Contains(nvIdx) && ChildNeedsDispose(nvIdx))
                        {
                            concrete.Add(idx);
                            changed = true;
                            break;
                        }
                    }
                }
            }
        }
    }

    private static bool DcUsesPendingBuffer(ITypeSymbol memberType, Dictionary<INamedTypeSymbol, int> planByType, HashSet<int> structModels, bool canPendingBuffer, out int itemModelIdx)
    {
        itemModelIdx = -1;
        if (!canPendingBuffer) return false;
        if (TryGetDcFastCollection(UnwrapDcNullable(memberType), out ITypeSymbol? itemType, out _))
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

    private static string DcCollectionItemPendingDisplay(
        ITypeSymbol itemType,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> readSet,
        HashSet<int> structModels,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        bool preserveNullable)
    {
        ITypeSymbol itemActual = UnwrapDcNullable(itemType);
        if (itemActual is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx))
        {
            if (polyReadDerived.ContainsKey(nIdx))
                return string.Create(CultureInfo.InvariantCulture, $"__xmlDcPolyPending_{nIdx}?");
            return structModels.Contains(nIdx)
                ? string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{nIdx}")
                : string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{nIdx}?");
        }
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
            if (IsAbstractOrInterface(plans[idx].Type)) continue;
            foreach (DcMemberPlan member in plans[idx].Members)
            {
                if (TryGetDcFastCollection(UnwrapDcNullable(member.MemberType), out ITypeSymbol? itemType, out _) &&
                    (!itemType!.IsValueType || IsNullableValueType(itemType!)) &&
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
        HashSet<int> concreteHasBuffers,
        HashSet<int> polyHasBuffers,
        HashSet<int> structCollectionItems,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        bool canPendingBuffer)
    {
        bool isStruct = structModels.Contains(modelIdx);
        bool needsDispose = concreteHasBuffers.Contains(modelIdx);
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
                if (polyReadDerived.ContainsKey(nIdx))
                {
                    fieldType = string.Create(CultureInfo.InvariantCulture, $"__xmlDcPolyPending_{nIdx}?");
                }
                else
                {
                    fieldType = structModels.Contains(nIdx)
                        ? string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{nIdx}")
                        : string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{nIdx}?");
                    needNullFlag = structModels.Contains(nIdx) && (!member.MemberType.IsValueType || IsNullableValueType(member.MemberType));
                }
            }
            else if (DcUsesPendingBuffer(member.MemberType, planByType, structModels, canPendingBuffer, out int itemIdx))
            {
                fieldType = string.Create(CultureInfo.InvariantCulture, $"global::CoreXml.Internal.PendingBuffer<__xmlDcPending_{itemIdx}>");
                needNullFlag = !member.MemberType.IsValueType || member.MemberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
            }
            else if (TryGetDcFastCollection(t, out ITypeSymbol? itemType, out _))
            {
                fieldType = "global::System.Collections.Generic.List<" + DcCollectionItemPendingDisplay(itemType!, planByType, readSet, structModels, polyReadDerived, member.SetterIsPublic) + ">?";
            }
            else if (TryGetDcFastDictionary(t, out _, out ITypeSymbol dk, out ITypeSymbol dv, out _))
            {
                string keyFqn = dk.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                string valPendingFqn = DcDictValuePendingDisplay(dv, planByType, readSet, polyReadDerived, member.SetterIsPublic);
                fieldType = $"global::System.Collections.Generic.Dictionary<{keyFqn}, {valPendingFqn}>?";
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
                if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx))
                {
                    bool childHasBuf = polyReadDerived.ContainsKey(nIdx) ? polyHasBuffers.Contains(nIdx) : concreteHasBuffers.Contains(nIdx);
                    if (childHasBuf)
                    {
                        if (!polyReadDerived.ContainsKey(nIdx) && structModels.Contains(nIdx))
                            b.Append("        B").Append(m).AppendLine(".Dispose();");
                        else
                            b.Append("        B").Append(m).AppendLine("?.Dispose();");
                    }
                }
                else if (DcUsesPendingBuffer(member.MemberType, planByType, structModels, canPendingBuffer, out int itemIdx))
                {
                    if (concreteHasBuffers.Contains(itemIdx))
                        b.Append("        { var __sp = B").Append(m).Append(".MutableSpan; for (int __j = 0; __j < __sp.Length; __j++) __sp[__j].Dispose(); }").AppendLine();
                    b.Append("        B").Append(m).AppendLine(".Dispose();");
                }
                else if (TryGetDcFastCollection(t, out ITypeSymbol? itemType, out _) &&
                         UnwrapDcNullable(itemType!) is INamedTypeSymbol itemNested &&
                         planByType.TryGetValue(itemNested, out int niIdx) && readSet.Contains(niIdx) &&
                         (polyReadDerived.ContainsKey(niIdx) ? polyHasBuffers.Contains(niIdx) : concreteHasBuffers.Contains(niIdx)))
                {
                    b.Append("        if (B").Append(m).Append(" is not null) { for (int __j = 0; __j < B").Append(m).Append(".Count; __j++) B")
                        .Append(m).AppendLine("[__j]?.Dispose(); }");
                }
                else if (TryGetDcFastDictionary(t, out _, out _, out ITypeSymbol dv, out _) &&
                         UnwrapDcNullable(dv) is INamedTypeSymbol valNested &&
                         planByType.TryGetValue(valNested, out int nvIdx) && readSet.Contains(nvIdx) &&
                         (polyReadDerived.ContainsKey(nvIdx) ? polyHasBuffers.Contains(nvIdx) : concreteHasBuffers.Contains(nvIdx)))
                {
                    if (!polyReadDerived.ContainsKey(nvIdx) && structModels.Contains(nvIdx))
                    {
                        b.Append("        if (B").Append(m).Append(" is not null) { foreach (var __kv in B").Append(m).AppendLine(") if (__kv.Value.HasValue) { var __v = __kv.Value.Value; __v.Dispose(); } }");
                    }
                    else
                    {
                        b.Append("        if (B").Append(m).Append(" is not null) { foreach (var __kv in B").Append(m).AppendLine(") __kv.Value?.Dispose(); }");
                    }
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
        HashSet<int> concreteHasBuffers,
        HashSet<int> polyHasBuffers,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
        bool supportsUtf8Literals,
        bool canSkipElement,
        bool canConsumeNilBody,
        bool canFastScalars,
        bool canPendingBuffer,
        bool canHasOtherAttrs)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        DcModelPlan plan = plans[modelIdx];
        bool isStruct = structModels.Contains(modelIdx);
        bool needsDispose = concreteHasBuffers.Contains(modelIdx);
        bool packedOrd = plan.Members.Count <= 16;
        string pending = string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{modelIdx}");
        string failStmt = needsDispose ? "goto __fail;" : (isStruct ? "return false;" : "return null;");
        string nilOtherAttrGuard = canHasOtherAttrs
            ? "r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null) || "
            : "";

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
            bool isNestedPoly = isNestedModel && polyReadDerived.ContainsKey(nestedModelIdx);
            bool isNestedStruct = isNestedModel && !isNestedPoly && structModels.Contains(nestedModelIdx);
            bool isBufField = DcUsesPendingBuffer(member.MemberType, planByType, structModels, canPendingBuffer, out int bufItemIdx);
            DcFastEnumPlan? enumPlan = t is INamedTypeSymbol enumSym && dcEnumPlans.TryGetValue(enumSym, out DcFastEnumPlan? ep) ? ep : null;

            b.Append("        if (").Append(TagEqualsExpr("__local", member.WireName, supportsUtf8Literals)).Append(nsCheck).AppendLine(") {");

            if (canBeNull)
            {
                b.AppendLine("            if (r.IsNilElement()) {");
                b.Append("                if (").Append(nilOtherAttrGuard)
                    .Append(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing || r.StructuralError")
                    .Append(") ").AppendLine(failStmt);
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

            if (isNestedPoly)
            {
                b.Append("            if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);
                b.Append("            var __nv = __xmlDcReadPoly_").Append(nestedModelIdx).AppendLine("(ref r, __depth + 1);");
                b.Append("            if (__nv is null) ").AppendLine(failStmt);
                b.Append("            ").Append(bufVar).AppendLine(" = __nv;");
                b.Append("            ").AppendLine(ordPush);
                b.Append("            ").Append(bufVar).AppendLine("Seen = true;");
                b.AppendLine("            continue;");
                b.AppendLine("        }");
                continue;
            }

            string? emptySelfCloseExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, member.MemberType);
            if (emptySelfCloseExpr is not null)
            {
                b.AppendLine("            if (!r.HasAttributes && r.IsSelfClosing) {");
                b.Append("                if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);
                b.Append("                ").Append(bufVar).Append(" = ").Append(emptySelfCloseExpr).AppendLine(";");
                b.Append("                ").AppendLine(ordPush);
                b.Append("                ").Append(bufVar).AppendLine("Seen = true;");
                b.AppendLine("                continue;");
                b.AppendLine("            }");
            }
            else if (enumPlan is { IsFlags: true })
            {
                b.AppendLine("            if (!r.HasAttributes && r.IsSelfClosing) {");
                b.Append("                if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);
                b.Append("                ").Append(bufVar).Append(" = default(")
                    .Append(enumPlan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).AppendLine(");");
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
            else if (TryGetDcFastCollection(t, out ITypeSymbol? emptyColItem, out _))
            {
                b.AppendLine("            if (!r.HasAttributes && r.IsSelfClosing) {");
                b.Append("                if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);
                if (isBufField)
                    b.Append("                ").Append(bufVar).AppendLine(" = default;");
                else
                    b.Append("                ").Append(bufVar).Append(" = new global::System.Collections.Generic.List<")
                        .Append(DcCollectionItemPendingDisplay(emptyColItem!, planByType, readSet, structModels, polyReadDerived, member.SetterIsPublic)).AppendLine(">();");
                b.Append("                ").AppendLine(ordPush);
                b.Append("                ").Append(bufVar).AppendLine("Seen = true;");
                b.AppendLine("                continue;");
                b.AppendLine("            }");
            }
            else if (TryGetDcFastDictionary(t, out _, out ITypeSymbol emptyDk, out ITypeSymbol emptyDv, out _))
            {
                string keyFqn = emptyDk.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                string valPendingFqn = DcDictValuePendingDisplay(emptyDv, planByType, readSet, polyReadDerived, member.SetterIsPublic);
                b.AppendLine("            if (!r.HasAttributes && r.IsSelfClosing) {");
                b.Append("                if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);
                b.Append("                ").Append(bufVar).Append(" = new global::System.Collections.Generic.Dictionary<").Append(keyFqn).Append(", ").Append(valPendingFqn).AppendLine(">();");
                b.Append("                ").AppendLine(ordPush);
                b.Append("                ").Append(bufVar).AppendLine("Seen = true;");
                b.AppendLine("                continue;");
                b.AppendLine("            }");
            }

            b.Append("            if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
            b.Append("            if (").Append(bufVar).Append("Seen) ").AppendLine(failStmt);

            if (IsDcDateTimeOffset(coreAssembly, t))
            {
                b.Append("            if (!global::CoreXml.Internal.DataContractFastHelper.TryReadDataContractDateTimeOffset(ref r, out var __sv)) ").AppendLine(failStmt);
                b.Append("            ").Append(bufVar).AppendLine(" = __sv;");
            }
            else if (enumPlan is not null)
            {
                b.AppendLine("            var __txt = r.ReadText();");
                b.Append("            if (r.StructuralError || !__xmlDcTryParseEnum_").Append(enumPlan.EnumIndex).Append("(__txt, out var __sv)) ").AppendLine(failStmt);
                b.Append("            ").Append(bufVar).AppendLine(" = __sv;");
            }
            else if (t is INamedTypeSymbol uriNamed && core.IsUriType(uriNamed))
            {
                b.AppendLine("            var __txt = r.ReadText();");
                b.Append("            if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__txt, out var __sv)) ").AppendLine(failStmt);
                b.Append("            ").Append(bufVar).AppendLine(" = __sv;");
            }
            else if (t is INamedTypeSymbol namedScalar && IsDcFastReadScalar(coreAssembly, namedScalar))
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
            else if (TryGetDcFastCollection(t, out ITypeSymbol? colItemType, out _) && member.CollectionItemName is { } itemName)
            {
                EmitDcReadCollection(b, coreAssembly, core, plans, planByType, readSet, structModels, polyReadDerived, dcEnumPlans, colItemType!, itemName, member.CollectionItemNamespace ?? string.Empty, bufVar, isBufField, bufItemIdx, member.SetterIsPublic, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canHasOtherAttrs, failStmt);
            }
            else if (TryGetDcFastDictionary(t, out _, out ITypeSymbol dKeyType, out ITypeSymbol dValType, out string dEntryName))
            {
                EmitDcReadDictionary(b, coreAssembly, core, plans, planByType, readSet, structModels, concreteHasBuffers, polyHasBuffers, polyReadDerived, dcEnumPlans, dKeyType, dValType, dEntryName, bufVar, member.SetterIsPublic, supportsUtf8Literals, canSkipElement, canConsumeNilBody, canFastScalars, canHasOtherAttrs, failStmt);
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
        CoreAssemblyCache core,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> readSet,
        HashSet<int> structModels,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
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
        bool canHasOtherAttrs,
        string failStmt)
    {
        ITypeSymbol itemUnwrapped = UnwrapDcNullable(itemType);
        bool itemNullableVal = itemType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        bool itemCanBeNull = !itemType.IsValueType || itemNullableVal;
        DcFastEnumPlan? itemEnumPlan = itemUnwrapped is INamedTypeSymbol itemEnumSym && dcEnumPlans.TryGetValue(itemEnumSym, out DcFastEnumPlan? ep) ? ep : null;
        string nilOtherAttrGuard = canHasOtherAttrs
            ? "r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null) || "
            : "";

        if (!isBufField)
        {
            string itemDisplay = DcCollectionItemPendingDisplay(itemType, planByType, readSet, structModels, polyReadDerived, preserveNullable);
            b.Append("            var __list = new global::System.Collections.Generic.List<").Append(itemDisplay).AppendLine(">();");
            b.Append("            ").Append(bufVar).AppendLine(" = __list;");
        }

        b.AppendLine("            while (true) {");
        b.AppendLine("                if (!r.NextTag(out var __it)) {");
        b.Append("                    if (__it.Length == 0 || r.StructuralError) ").AppendLine(failStmt);
        b.AppendLine("                    break;");
        b.AppendLine("                }");
        b.Append("                if (__depth >= 63) ").AppendLine(failStmt);
        b.Append("                if (!r.TryResolveElementTag(__it, out var __itLocal, out var __itNs)) ").AppendLine(failStmt);
        string itemNsFail = itemNs.Length == 0
            ? " || __itNs != null"
            : " || !string.Equals(__itNs, " + Literal(itemNs) + ", global::System.StringComparison.Ordinal)";
        b.Append("                if (!").Append(TagEqualsExpr("__itLocal", itemName, supportsUtf8Literals)).Append(itemNsFail).Append(") ").AppendLine(failStmt);

        if (itemCanBeNull)
        {
            b.AppendLine("                if (r.IsNilElement()) {");
            b.Append("                    if (").Append(nilOtherAttrGuard)
                .Append(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing || r.StructuralError")
                .Append(") ").AppendLine(failStmt);
            if (isBufField)
                b.Append("                    ").Append(bufVar).AppendLine(".AddSlot().__IsNull = true;");
            else if (itemUnwrapped is INamedTypeSymbol nn && planByType.TryGetValue(nn, out int nIdx) && readSet.Contains(nIdx) && !polyReadDerived.ContainsKey(nIdx) && structModels.Contains(nIdx))
                b.Append("                    __list.Add(new __xmlDcPending_").Append(nIdx).AppendLine(" { __IsNull = true });");
            else
                b.AppendLine("                    __list.Add(default!);");
            b.AppendLine("                    continue;");
            b.AppendLine("                }");
        }

        if (IsDcDateTimeOffset(coreAssembly, itemUnwrapped))
        {
            b.Append("                if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
            b.Append("                if (!global::CoreXml.Internal.DataContractFastHelper.TryReadDataContractDateTimeOffset(ref r, out var __isv)) ").AppendLine(failStmt);
            b.AppendLine("                __list.Add(__isv);");
        }
        else if (itemEnumPlan is not null)
        {
            if (itemEnumPlan.IsFlags)
            {
                b.Append("                if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
                b.Append("                if (r.IsSelfClosing) { __list.Add(default(")
                    .Append(itemEnumPlan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).AppendLine(")); continue; }");
            }
            else
            {
                b.Append("                if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
            }
            b.AppendLine("                var __itTxt = r.ReadText();");
            b.Append("                if (r.StructuralError || !__xmlDcTryParseEnum_").Append(itemEnumPlan.EnumIndex).Append("(__itTxt, out var __isv)) ").AppendLine(failStmt);
            b.AppendLine("                __list.Add(__isv);");
        }
        else if (itemUnwrapped.SpecialType == SpecialType.System_String)
        {
            b.Append("                if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
            b.AppendLine("                if (r.IsSelfClosing) { __list.Add(string.Empty); continue; }");
            b.AppendLine("                var __itTxt = r.ReadText();");
            b.Append("                if (r.StructuralError) ").AppendLine(failStmt);
            b.AppendLine("                __list.Add(__itTxt);");
        }
        else if (itemUnwrapped is INamedTypeSymbol itemUri && core.IsUriType(itemUri))
        {
            b.Append("                if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
            b.AppendLine("                if (r.IsSelfClosing) { __list.Add(new global::System.Uri(\"\", global::System.UriKind.Relative)); continue; }");
            b.AppendLine("                var __itTxt = r.ReadText();");
            b.Append("                if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__itTxt, out var __iu)) ").AppendLine(failStmt);
            b.AppendLine("                __list.Add(__iu);");
        }
        else if (IsByteArray(itemUnwrapped))
        {
            b.Append("                if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
            b.AppendLine("                if (r.IsSelfClosing) { __list.Add(global::System.Array.Empty<byte>()); continue; }");
            b.Append("                if (!r.TryReadBase64(out var __ib)) ").AppendLine(failStmt);
            b.AppendLine("                __list.Add(__ib);");
        }
        else if (itemUnwrapped is INamedTypeSymbol itemScalar && IsDcFastReadScalar(coreAssembly, itemScalar))
        {
            string? emptySelfClose = TryGetEmptySelfClosingScalarExpr(coreAssembly, itemType);
            if (emptySelfClose is not null)
            {
                b.Append("                if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
                b.Append("                if (r.IsSelfClosing) { __list.Add(").Append(emptySelfClose).AppendLine("); continue; }");
            }
            else
            {
                b.Append("                if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
            }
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
            if (polyReadDerived.ContainsKey(niIdx))
            {
                b.Append("                var __iv = __xmlDcReadPoly_").Append(niIdx).AppendLine("(ref r, __depth + 2);");
                b.Append("                if (__iv is null) ").AppendLine(failStmt);
                b.AppendLine("                __list.Add(__iv);");
            }
            else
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
        }

        b.AppendLine("            }");
        b.Append("            if (r.StructuralError) ").AppendLine(failStmt);
    }

    private static string FormatDcItemMatExpr(int itemModelIdx, DcModelPlan itemPlan, ITypeSymbol colItemType, string itemVar, bool isStructPending, bool isPolyItem = false)
    {
        if (isPolyItem)
            return string.Create(CultureInfo.InvariantCulture, $"{itemVar} is null ? null! : __xmlDcMatPoly_{itemModelIdx}({itemVar})");
        bool itemIsStruct = itemPlan.Type.TypeKind == TypeKind.Struct;
        bool itemIsNullableVal = IsNullableValueType(colItemType);
        string matCall = isStructPending
            ? string.Create(CultureInfo.InvariantCulture, $"__xmlDcMat_{itemModelIdx}(in {itemVar})")
            : string.Create(CultureInfo.InvariantCulture, $"__xmlDcMat_{itemModelIdx}({itemVar})");
        if (itemIsStruct && !itemIsNullableVal)
            return isStructPending ? matCall : string.Create(CultureInfo.InvariantCulture, $"__xmlDcMat_{itemModelIdx}({itemVar}!)");
        if (itemIsStruct && itemIsNullableVal)
        {
            string itemModelFqn = itemPlan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return isStructPending
                ? $"{itemVar}.__IsNull ? ({itemModelFqn}?)null : ({itemModelFqn}?){matCall}"
                : $"{itemVar} is null ? ({itemModelFqn}?)null : ({itemModelFqn}?){matCall}";
        }
        return isStructPending
            ? $"{itemVar}.__IsNull ? null! : {matCall}"
            : $"{itemVar} is null ? null! : {matCall}";
    }

    private static void EmitDcMaterializeMethod(
        StringBuilder b,
        int modelIdx,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> readSet,
        HashSet<int> structModels,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        bool canPendingBuffer)
    {
        DcModelPlan plan = plans[modelIdx];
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
                bool isNullableVal = member.MemberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
                bool canBeNull = !member.MemberType.IsValueType || isNullableVal;
                b.Append("            case ").Append(m).AppendLine(": {");

                if (t is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx))
                {
                    bool nestedIsPoly = polyReadDerived.ContainsKey(nIdx);
                    bool nestedIsStruct = nested.TypeKind == TypeKind.Struct;
                    string valExpr;
                    if (nestedIsPoly)
                    {
                        valExpr = string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : __xmlDcMatPoly_{nIdx}(p.B{m})");
                    }
                    else if (nestedIsStruct && !isNullableVal)
                    {
                        valExpr = structModels.Contains(nIdx)
                            ? string.Create(CultureInfo.InvariantCulture, $"__xmlDcMat_{nIdx}(in p.B{m})")
                            : string.Create(CultureInfo.InvariantCulture, $"__xmlDcMat_{nIdx}(p.B{m}!)");
                    }
                    else if (nestedIsStruct)
                    {
                        string nestedFqn = nested.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        valExpr = structModels.Contains(nIdx)
                            ? string.Create(CultureInfo.InvariantCulture, $"p.B{m}Null ? ({nestedFqn}?)null : ({nestedFqn}?)__xmlDcMat_{nIdx}(in p.B{m})")
                            : string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? ({nestedFqn}?)null : ({nestedFqn}?)__xmlDcMat_{nIdx}(p.B{m})");
                    }
                    else
                    {
                        valExpr = structModels.Contains(nIdx)
                            ? string.Create(CultureInfo.InvariantCulture, $"p.B{m}Null ? null! : __xmlDcMat_{nIdx}(in p.B{m})")
                            : string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : __xmlDcMat_{nIdx}(p.B{m})");
                    }
                    b.Append("                if (p.B").Append(m).Append("Seen) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", valExpr));
                }
                else if (DcUsesPendingBuffer(member.MemberType, planByType, structModels, canPendingBuffer, out int itemIdx))
                {
                    TryGetDcFastCollection(t, out ITypeSymbol? colItemType, out DcFastCollectionKind colKind);
                    string itemFqn = colItemType!.ToDisplayString(member.SetterIsPublic ? NullableFullyQualifiedFormat : SymbolDisplayFormat.FullyQualifiedFormat);
                    string spanMatExpr = FormatDcItemMatExpr(itemIdx, plans[itemIdx], colItemType!, "__sp[__j]", isStructPending: true);
                    b.Append("                if (p.B").Append(m).AppendLine("Seen) {");
                    if (canBeNull)
                    {
                        string nullExpr = isNullableVal ? "null" : "null!";
                        b.Append("                    if (p.B").Append(m).Append("Null) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", nullExpr));
                        b.AppendLine("                    else {");
                    }
                    b.Append("                        var __sp = p.B").Append(m).AppendLine(".Span;");
                    if (colKind == DcFastCollectionKind.Array)
                    {
                        b.Append("                        var __arr = __sp.Length == 0 ? global::System.Array.Empty<").Append(itemFqn).Append(">() : new ").Append(itemFqn).AppendLine("[__sp.Length];");
                        b.Append("                        for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = ").Append(spanMatExpr).AppendLine(";");
                        b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__arr"));
                    }
                    else if (colKind == DcFastCollectionKind.ImmutableArray)
                    {
                        b.Append("                        global::System.Collections.Immutable.ImmutableArray<").Append(itemFqn).AppendLine("> __imm;");
                        b.Append("                        if (__sp.Length == 0) __imm = global::System.Collections.Immutable.ImmutableArray<").Append(itemFqn).AppendLine(">.Empty;");
                        b.AppendLine("                        else {");
                        b.Append("                            var __arr = new ").Append(itemFqn).AppendLine("[__sp.Length];");
                        b.Append("                            for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = ").Append(spanMatExpr).AppendLine(";");
                        b.AppendLine("                            __imm = global::System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(__arr);");
                        b.AppendLine("                        }");
                        b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__imm"));
                    }
                    else if (colKind == DcFastCollectionKind.HashSet)
                    {
                        b.Append("                        var __set = new global::System.Collections.Generic.HashSet<").Append(itemFqn).AppendLine(">(__sp.Length);");
                        b.Append("                        for (int __j = 0; __j < __sp.Length; __j++) __set.Add(").Append(spanMatExpr).AppendLine(");");
                        b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__set"));
                    }
                    else if (colKind == DcFastCollectionKind.ObjectModelCollection)
                    {
                        b.Append("                        var __items = new global::System.Collections.Generic.List<").Append(itemFqn).AppendLine(">(__sp.Length);");
                        b.Append("                        for (int __j = 0; __j < __sp.Length; __j++) __items.Add(").Append(spanMatExpr).AppendLine(");");
                        b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"new global::System.Collections.ObjectModel.Collection<{itemFqn}>(__items)"));
                    }
                    else if (colKind == DcFastCollectionKind.ReadOnlyCollection)
                    {
                        b.Append("                        if (__sp.Length == 0) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.ObjectModel.ReadOnlyCollection<{itemFqn}>.Empty"));
                        b.AppendLine("                        else {");
                        b.Append("                            var __items = new global::System.Collections.Generic.List<").Append(itemFqn).AppendLine(">(__sp.Length);");
                        b.Append("                            for (int __j = 0; __j < __sp.Length; __j++) __items.Add(").Append(spanMatExpr).AppendLine(");");
                        b.Append("                            ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"new global::System.Collections.ObjectModel.ReadOnlyCollection<{itemFqn}>(__items)"));
                        b.AppendLine("                        }");
                    }
                    else if (colKind == DcFastCollectionKind.FrozenSet)
                    {
                        b.Append("                        if (__sp.Length == 0) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.Frozen.FrozenSet<{itemFqn}>.Empty"));
                        b.AppendLine("                        else {");
                        b.Append("                            var __items = new global::System.Collections.Generic.List<").Append(itemFqn).AppendLine(">(__sp.Length);");
                        b.Append("                            for (int __j = 0; __j < __sp.Length; __j++) __items.Add(").Append(spanMatExpr).AppendLine(");");
                        b.Append("                            ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.Frozen.FrozenSet.ToFrozenSet(__items)"));
                        b.AppendLine("                        }");
                    }
                    else
                    {
                        b.Append("                        var __items = new global::System.Collections.Generic.List<").Append(itemFqn).AppendLine(">(__sp.Length);");
                        b.Append("                        for (int __j = 0; __j < __sp.Length; __j++) __items.Add(").Append(spanMatExpr).AppendLine(");");
                        b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__items"));
                    }
                    if (canBeNull)
                        b.AppendLine("                    }");
                    b.AppendLine("                }");
                }
                else if (TryGetDcFastCollection(t, out ITypeSymbol? colItemType, out DcFastCollectionKind colKind))
                {
                    ITypeSymbol itemActual = UnwrapDcNullable(colItemType!);
                    string itemFqn = colItemType!.ToDisplayString(member.SetterIsPublic ? NullableFullyQualifiedFormat : SymbolDisplayFormat.FullyQualifiedFormat);
                    if (itemActual is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int niIdx) && readSet.Contains(niIdx))
                    {
                        bool isPolyItem = polyReadDerived.ContainsKey(niIdx);
                        bool isStructItem = !isPolyItem && structModels.Contains(niIdx);
                        string itemMatExpr = FormatDcItemMatExpr(niIdx, plans[niIdx], colItemType!, "__it", isStructItem, isPolyItem);
                        b.Append("                if (p.B").Append(m).AppendLine("Seen) {");
                        if (canBeNull)
                        {
                            string nullExpr = isNullableVal ? "null" : "null!";
                            b.Append("                    if (p.B").Append(m).Append(" is null) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", nullExpr));
                            b.AppendLine("                    else {");
                        }
                        string listRef = string.Create(CultureInfo.InvariantCulture, $"p.B{m}!");
                        if (colKind == DcFastCollectionKind.Array)
                        {
                            b.Append("                        var __arr = ").Append(listRef).Append(".Count == 0 ? global::System.Array.Empty<").Append(itemFqn).Append(">() : new ").Append(itemFqn).Append('[').Append(listRef).AppendLine(".Count];");
                            b.Append("                        for (int __j = 0; __j < __arr.Length; __j++) { var __it = ").Append(listRef).Append("[__j]; __arr[__j] = ").Append(itemMatExpr).AppendLine("; }");
                            b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__arr"));
                        }
                        else if (colKind == DcFastCollectionKind.ImmutableArray)
                        {
                            b.Append("                        global::System.Collections.Immutable.ImmutableArray<").Append(itemFqn).AppendLine("> __imm;");
                            b.Append("                        if (").Append(listRef).Append(".Count == 0) __imm = global::System.Collections.Immutable.ImmutableArray<").Append(itemFqn).AppendLine(">.Empty;");
                            b.AppendLine("                        else {");
                            b.Append("                            var __arr = new ").Append(itemFqn).Append('[').Append(listRef).AppendLine(".Count];");
                            b.Append("                            for (int __j = 0; __j < __arr.Length; __j++) { var __it = ").Append(listRef).Append("[__j]; __arr[__j] = ").Append(itemMatExpr).AppendLine("; }");
                            b.AppendLine("                            __imm = global::System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(__arr);");
                            b.AppendLine("                        }");
                            b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__imm"));
                        }
                        else if (colKind == DcFastCollectionKind.HashSet)
                        {
                            b.Append("                        var __set = new global::System.Collections.Generic.HashSet<").Append(itemFqn).Append(">(").Append(listRef).AppendLine(".Count);");
                            b.Append("                        for (int __j = 0; __j < ").Append(listRef).Append(".Count; __j++) { var __it = ").Append(listRef).Append("[__j]; __set.Add(").Append(itemMatExpr).AppendLine("); }");
                            b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__set"));
                        }
                        else if (colKind == DcFastCollectionKind.ObjectModelCollection)
                        {
                            b.Append("                        var __items = new global::System.Collections.Generic.List<").Append(itemFqn).Append(">(").Append(listRef).AppendLine(".Count);");
                            b.Append("                        for (int __j = 0; __j < ").Append(listRef).Append(".Count; __j++) { var __it = ").Append(listRef).Append("[__j]; __items.Add(").Append(itemMatExpr).AppendLine("); }");
                            b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"new global::System.Collections.ObjectModel.Collection<{itemFqn}>(__items)"));
                        }
                        else if (colKind == DcFastCollectionKind.ReadOnlyCollection)
                        {
                            b.Append("                        if (").Append(listRef).Append(".Count == 0) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.ObjectModel.ReadOnlyCollection<{itemFqn}>.Empty"));
                            b.AppendLine("                        else {");
                            b.Append("                            var __items = new global::System.Collections.Generic.List<").Append(itemFqn).Append(">(").Append(listRef).AppendLine(".Count);");
                            b.Append("                            for (int __j = 0; __j < ").Append(listRef).Append(".Count; __j++) { var __it = ").Append(listRef).Append("[__j]; __items.Add(").Append(itemMatExpr).AppendLine("); }");
                            b.Append("                            ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"new global::System.Collections.ObjectModel.ReadOnlyCollection<{itemFqn}>(__items)"));
                            b.AppendLine("                        }");
                        }
                        else if (colKind == DcFastCollectionKind.FrozenSet)
                        {
                            b.Append("                        if (").Append(listRef).Append(".Count == 0) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.Frozen.FrozenSet<{itemFqn}>.Empty"));
                            b.AppendLine("                        else {");
                            b.Append("                            var __items = new global::System.Collections.Generic.List<").Append(itemFqn).Append(">(").Append(listRef).AppendLine(".Count);");
                            b.Append("                            for (int __j = 0; __j < ").Append(listRef).Append(".Count; __j++) { var __it = ").Append(listRef).Append("[__j]; __items.Add(").Append(itemMatExpr).AppendLine("); }");
                            b.Append("                            ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.Frozen.FrozenSet.ToFrozenSet(__items)"));
                            b.AppendLine("                        }");
                        }
                        else
                        {
                            b.Append("                        var __items = new global::System.Collections.Generic.List<").Append(itemFqn).Append(">(").Append(listRef).AppendLine(".Count);");
                            b.Append("                        for (int __j = 0; __j < ").Append(listRef).Append(".Count; __j++) { var __it = ").Append(listRef).Append("[__j]; __items.Add(").Append(itemMatExpr).AppendLine("); }");
                            b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__items"));
                        }
                        if (canBeNull)
                            b.AppendLine("                    }");
                        b.AppendLine("                }");
                    }
                    else
                    {
                        string valExpr = colKind switch
                        {
                            DcFastCollectionKind.Array => string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : (p.B{m}.Count == 0 ? global::System.Array.Empty<{itemFqn}>() : p.B{m}.ToArray())"),
                            DcFastCollectionKind.HashSet => string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : new global::System.Collections.Generic.HashSet<{itemFqn}>(p.B{m})"),
                            DcFastCollectionKind.ObjectModelCollection => string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : new global::System.Collections.ObjectModel.Collection<{itemFqn}>(p.B{m})"),
                            DcFastCollectionKind.ReadOnlyCollection => string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : (p.B{m}.Count == 0 ? global::System.Collections.ObjectModel.ReadOnlyCollection<{itemFqn}>.Empty : new global::System.Collections.ObjectModel.ReadOnlyCollection<{itemFqn}>(p.B{m}))"),
                            DcFastCollectionKind.FrozenSet => string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : (p.B{m}.Count == 0 ? global::System.Collections.Frozen.FrozenSet<{itemFqn}>.Empty : global::System.Collections.Frozen.FrozenSet.ToFrozenSet(p.B{m}))"),
                            DcFastCollectionKind.ImmutableArray => isNullableVal
                                ? string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? (global::System.Collections.Immutable.ImmutableArray<{itemFqn}>?)null : (p.B{m}.Count == 0 ? global::System.Collections.Immutable.ImmutableArray<{itemFqn}>.Empty : global::System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(p.B{m}.ToArray()))")
                                : string.Create(CultureInfo.InvariantCulture, $"p.B{m}!.Count == 0 ? global::System.Collections.Immutable.ImmutableArray<{itemFqn}>.Empty : global::System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(p.B{m}!.ToArray())"),
                            _ => string.Create(CultureInfo.InvariantCulture, $"p.B{m}!")
                        };
                        b.Append("                if (p.B").Append(m).Append("Seen) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", valExpr));
                    }
                }
                else if (TryGetDcFastDictionary(t, out DcFastDictionaryKind dKind, out ITypeSymbol dk, out ITypeSymbol dv, out _))
                {
                    string keyFqn = dk.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    string valFqn = dv.ToDisplayString(member.SetterIsPublic ? NullableFullyQualifiedFormat : SymbolDisplayFormat.FullyQualifiedFormat);
                    ITypeSymbol valActual = UnwrapDcNullable(dv);
                    if (valActual is INamedTypeSymbol valNested && planByType.TryGetValue(valNested, out int nvIdx) && readSet.Contains(nvIdx))
                    {
                        bool isPolyVal = polyReadDerived.ContainsKey(nvIdx);
                        bool isStructVal = !isPolyVal && structModels.Contains(nvIdx);
                        bool valIsStructType = valNested.TypeKind == TypeKind.Struct;
                        bool valIsNullableVal = IsNullableValueType(dv);
                        string valModelFqn = valNested.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        b.Append("                if (p.B").Append(m).AppendLine("Seen) {");
                        b.Append("                    if (p.B").Append(m).Append(" is null) ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "null!"));
                        b.AppendLine("                    else {");
                        b.Append("                        var __md = new global::System.Collections.Generic.Dictionary<").Append(keyFqn).Append(", ").Append(valFqn).Append(">(p.B").Append(m).AppendLine(".Count);");
                        b.Append("                        foreach (var __kv in p.B").Append(m).AppendLine(") {");
                        if (isPolyVal)
                            b.Append("                            __md.Add(__kv.Key, __kv.Value is null ? null! : __xmlDcMatPoly_").Append(nvIdx).AppendLine("(__kv.Value));");
                        else if (isStructVal)
                        {
                            if (valIsStructType && !valIsNullableVal)
                                b.Append("                            { var __v = __kv.Value.GetValueOrDefault(); __md.Add(__kv.Key, __xmlDcMat_").Append(nvIdx).AppendLine("(in __v)); }");
                            else if (valIsStructType)
                                b.Append("                            if (!__kv.Value.HasValue) __md.Add(__kv.Key, null); else { var __v = __kv.Value.Value; __md.Add(__kv.Key, __xmlDcMat_").Append(nvIdx).AppendLine("(in __v)); }");
                            else
                                b.Append("                            if (!__kv.Value.HasValue) __md.Add(__kv.Key, null!); else { var __v = __kv.Value.Value; __md.Add(__kv.Key, __xmlDcMat_").Append(nvIdx).AppendLine("(in __v)); }");
                        }
                        else if (valIsStructType && !valIsNullableVal)
                            b.Append("                            __md.Add(__kv.Key, __xmlDcMat_").Append(nvIdx).AppendLine("(__kv.Value!));");
                        else if (valIsStructType)
                            b.Append("                            __md.Add(__kv.Key, __kv.Value is null ? (").Append(valModelFqn).Append("?)null : (").Append(valModelFqn).Append("?)__xmlDcMat_").Append(nvIdx).AppendLine("(__kv.Value));");
                        else
                            b.Append("                            __md.Add(__kv.Key, __kv.Value is null ? null! : __xmlDcMat_").Append(nvIdx).AppendLine("(__kv.Value));");
                        b.AppendLine("                        }");
                        string dictAssign = dKind switch
                        {
                            DcFastDictionaryKind.FrozenDictionary => $"__md.Count == 0 ? global::System.Collections.Frozen.FrozenDictionary<{keyFqn}, {valFqn}>.Empty : global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(__md)",
                            DcFastDictionaryKind.ImmutableDictionary => $"__md.Count == 0 ? global::System.Collections.Immutable.ImmutableDictionary<{keyFqn}, {valFqn}>.Empty : global::System.Collections.Immutable.ImmutableDictionary.CreateRange(__md)",
                            _ => "__md"
                        };
                        b.Append("                        ").AppendLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", dictAssign));
                        b.AppendLine("                    }");
                        b.AppendLine("                }");
                    }
                    else
                    {
                        string valExpr = dKind switch
                        {
                            DcFastDictionaryKind.FrozenDictionary => string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : (p.B{m}.Count == 0 ? global::System.Collections.Frozen.FrozenDictionary<{keyFqn}, {valFqn}>.Empty : global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(p.B{m}))"),
                            DcFastDictionaryKind.ImmutableDictionary => string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : (p.B{m}.Count == 0 ? global::System.Collections.Immutable.ImmutableDictionary<{keyFqn}, {valFqn}>.Empty : global::System.Collections.Immutable.ImmutableDictionary.CreateRange(p.B{m}))"),
                            _ => string.Create(CultureInfo.InvariantCulture, $"p.B{m}!")
                        };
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

    private static string DcDictValuePendingDisplay(
        ITypeSymbol valType,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> readSet,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        bool preserveNullable)
    {
        ITypeSymbol valActual = UnwrapDcNullable(valType);
        if (valActual is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && readSet.Contains(nIdx))
        {
            return polyReadDerived.ContainsKey(nIdx)
                ? string.Create(CultureInfo.InvariantCulture, $"__xmlDcPolyPending_{nIdx}?")
                : string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{nIdx}?");
        }
        return valType.ToDisplayString(preserveNullable ? NullableFullyQualifiedFormat : SymbolDisplayFormat.FullyQualifiedFormat);
    }

    private static void EmitDcReadDictionary(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        CoreAssemblyCache core,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> readSet,
        HashSet<int> structModels,
        HashSet<int> concreteHasBuffers,
        HashSet<int> polyHasBuffers,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
        ITypeSymbol keyType,
        ITypeSymbol valType,
        string entryName,
        string bufVar,
        bool preserveNullable,
        bool supportsUtf8Literals,
        bool canSkipElement,
        bool canConsumeNilBody,
        bool canFastScalars,
        bool canHasOtherAttrs,
        string failStmt)
    {
        string keyFqn = keyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string valPendingFqn = DcDictValuePendingDisplay(valType, planByType, readSet, polyReadDerived, preserveNullable);
        string arraysNsLit = Literal(DcArraysNs);
        ITypeSymbol valActual = UnwrapDcNullable(valType);
        bool valIsNested = valActual is INamedTypeSymbol valNested && planByType.TryGetValue(valNested, out int nvIdx) && readSet.Contains(nvIdx);
        int valNestedIdx = valIsNested ? planByType[(INamedTypeSymbol)valActual] : -1;
        bool valIsPoly = valIsNested && polyReadDerived.ContainsKey(valNestedIdx);
        bool valNeedsDispose = valIsNested && (valIsPoly ? polyHasBuffers.Contains(valNestedIdx) : concreteHasBuffers.Contains(valNestedIdx));
        string disposeValStmt = valNeedsDispose
            ? (!valIsPoly && structModels.Contains(valNestedIdx) ? "if (__dv.HasValue) { var __tmpv = __dv.Value; __tmpv.Dispose(); } " : "__dv?.Dispose(); ")
            : "";
        string entryFailStmt = valNeedsDispose ? "{ " + disposeValStmt + failStmt + " }" : failStmt;
        b.Append("            var __dict = new global::System.Collections.Generic.Dictionary<").Append(keyFqn).Append(", ").Append(valPendingFqn).AppendLine(">();");
        b.Append("            ").Append(bufVar).AppendLine(" = __dict;");
        b.AppendLine("            while (true) {");
        b.AppendLine("                if (!r.NextTag(out var __et)) {");
        b.Append("                    if (__et.Length == 0 || r.StructuralError) ").AppendLine(failStmt);
        b.AppendLine("                    break;");
        b.AppendLine("                }");
        b.Append("                if (__depth >= 62) ").AppendLine(failStmt);
        b.Append("                if (!r.TryResolveElementTag(__et, out var __etLocal, out var __etNs)) ").AppendLine(failStmt);
        b.Append("                if (!").Append(TagEqualsExpr("__etLocal", entryName, supportsUtf8Literals))
            .Append(" || !string.Equals(__etNs, ").Append(arraysNsLit).AppendLine(", global::System.StringComparison.Ordinal)) {");
        if (canSkipElement)
            b.Append("                    if (!r.TrySkipElement(__et)) ").AppendLine(failStmt).AppendLine("                    continue;");
        else
            b.Append("                    ").AppendLine(failStmt);
        b.AppendLine("                }");
        b.Append("                if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
        b.AppendLine("                bool __hasK = false; bool __hasV = false;");
        b.Append("                ").Append(keyFqn).AppendLine(" __dk = default!;");
        b.Append("                ").Append(valPendingFqn).AppendLine(" __dv = default!;");
        b.AppendLine("                while (true) {");
        b.AppendLine("                    if (!r.NextTag(out var __kt)) {");
        b.Append("                        if (__kt.Length == 0 || r.StructuralError) ").AppendLine(entryFailStmt);
        b.AppendLine("                        break;");
        b.AppendLine("                    }");
        b.Append("                    if (!r.TryResolveElementTag(__kt, out var __ktLocal, out var __ktNs)) ").AppendLine(entryFailStmt);
        b.Append("                    if (string.Equals(__ktNs, ").Append(arraysNsLit).Append(", global::System.StringComparison.Ordinal) && ").Append(TagEqualsExpr("__ktLocal", "Key", supportsUtf8Literals)).AppendLine(") {");
        b.Append("                        if (__hasK || r.IsNilElement()) ").AppendLine(entryFailStmt);
        EmitDcReadSingleValue(b, coreAssembly, core, plans, planByType, readSet, structModels, concreteHasBuffers, polyReadDerived, dcEnumPlans, keyType, "__dk", allowNil: false, depthExpr: "__depth + 3", supportsUtf8Literals, canConsumeNilBody, canFastScalars, canHasOtherAttrs, entryFailStmt, "                        ");
        b.AppendLine("                        __hasK = true;");
        b.AppendLine("                        continue;");
        b.AppendLine("                    }");
        b.Append("                    if (string.Equals(__ktNs, ").Append(arraysNsLit).Append(", global::System.StringComparison.Ordinal) && ").Append(TagEqualsExpr("__ktLocal", "Value", supportsUtf8Literals)).AppendLine(") {");
        b.Append("                        if (__hasV) ").AppendLine(entryFailStmt);
        bool valCanBeNull = !valType.IsValueType || IsNullableValueType(valType);
        EmitDcReadSingleValue(b, coreAssembly, core, plans, planByType, readSet, structModels, concreteHasBuffers, polyReadDerived, dcEnumPlans, valType, "__dv", allowNil: valCanBeNull, depthExpr: "__depth + 3", supportsUtf8Literals, canConsumeNilBody, canFastScalars, canHasOtherAttrs, entryFailStmt, "                        ");
        b.AppendLine("                        __hasV = true;");
        b.AppendLine("                        continue;");
        b.AppendLine("                    }");
        if (canSkipElement)
            b.Append("                    if (!r.TrySkipElement(__kt)) ").AppendLine(entryFailStmt).AppendLine("                    continue;");
        else
            b.Append("                    ").AppendLine(entryFailStmt);
        b.AppendLine("                }");
        b.Append("                if (r.StructuralError || !__hasK || !__hasV) ").AppendLine(entryFailStmt);
        b.Append("                if (!__dict.TryAdd(__dk, __dv)) ").AppendLine(entryFailStmt);
        b.AppendLine("            }");
        b.Append("            if (r.StructuralError) ").AppendLine(failStmt);
    }

    private static void EmitDcReadSingleValue(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        CoreAssemblyCache core,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> readSet,
        HashSet<int> structModels,
        HashSet<int> concreteHasBuffers,
        Dictionary<int, List<(string Disc, int Idx)>> polyReadDerived,
        Dictionary<INamedTypeSymbol, DcFastEnumPlan> dcEnumPlans,
        ITypeSymbol targetType,
        string targetVar,
        bool allowNil,
        string depthExpr,
        bool supportsUtf8Literals,
        bool canConsumeNilBody,
        bool canFastScalars,
        bool canHasOtherAttrs,
        string failStmt,
        string indent)
    {
        ITypeSymbol unwrapped = UnwrapDcNullable(targetType);
        DcFastEnumPlan? enumPlan = unwrapped is INamedTypeSymbol enumSym && dcEnumPlans.TryGetValue(enumSym, out DcFastEnumPlan? ep) ? ep : null;
        string nilOtherAttrGuard = canHasOtherAttrs
            ? "r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null) || "
            : "";
        if (allowNil)
        {
            b.Append(indent).AppendLine("if (r.IsNilElement()) {");
            b.Append(indent).Append("    if (").Append(nilOtherAttrGuard)
                .Append(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing || r.StructuralError")
                .Append(") ").AppendLine(failStmt);
            b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = default!;");
            b.Append(indent).AppendLine("} else {");
            indent += "    ";
        }

        if (IsDcDateTimeOffset(coreAssembly, unwrapped))
        {
            b.Append(indent).Append("if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
            b.Append(indent).Append("if (!global::CoreXml.Internal.DataContractFastHelper.TryReadDataContractDateTimeOffset(ref r, out var __sv)) ").AppendLine(failStmt);
            b.Append(indent).Append(targetVar).AppendLine(" = __sv;");
        }
        else if (enumPlan is not null)
        {
            if (enumPlan.IsFlags)
            {
                b.Append(indent).Append("if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
                b.Append(indent).Append("if (r.IsSelfClosing) ").Append(targetVar).Append(" = default(").Append(enumPlan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).AppendLine(");");
                b.Append(indent).AppendLine("else {");
                b.Append(indent).AppendLine("    var __txt = r.ReadText();");
                b.Append(indent).Append("    if (r.StructuralError || !__xmlDcTryParseEnum_").Append(enumPlan.EnumIndex).Append("(__txt, out var __sv)) ").AppendLine(failStmt);
                b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = __sv;");
                b.Append(indent).AppendLine("}");
            }
            else
            {
                b.Append(indent).Append("if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
                b.Append(indent).AppendLine("var __txt = r.ReadText();");
                b.Append(indent).Append("if (r.StructuralError || !__xmlDcTryParseEnum_").Append(enumPlan.EnumIndex).Append("(__txt, out var __sv)) ").AppendLine(failStmt);
                b.Append(indent).Append(targetVar).AppendLine(" = __sv;");
            }
        }
        else if (unwrapped.SpecialType == SpecialType.System_String)
        {
            b.Append(indent).Append("if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
            b.Append(indent).Append("if (r.IsSelfClosing) ").Append(targetVar).AppendLine(" = string.Empty;");
            b.Append(indent).AppendLine("else {");
            b.Append(indent).AppendLine("    var __txt = r.ReadText();");
            b.Append(indent).Append("    if (r.StructuralError) ").AppendLine(failStmt);
            b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = __txt;");
            b.Append(indent).AppendLine("}");
        }
        else if (unwrapped is INamedTypeSymbol uriSym && core.IsUriType(uriSym))
        {
            b.Append(indent).Append("if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
            b.Append(indent).Append("if (r.IsSelfClosing) ").Append(targetVar).AppendLine(" = new global::System.Uri(\"\", global::System.UriKind.Relative);");
            b.Append(indent).AppendLine("else {");
            b.Append(indent).AppendLine("    var __txt = r.ReadText();");
            b.Append(indent).Append("    if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__txt, out var __sv)) ").AppendLine(failStmt);
            b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = __sv;");
            b.Append(indent).AppendLine("}");
        }
        else if (IsByteArray(unwrapped))
        {
            b.Append(indent).Append("if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
            b.Append(indent).Append("if (r.IsSelfClosing) ").Append(targetVar).AppendLine(" = global::System.Array.Empty<byte>();");
            b.Append(indent).AppendLine("else {");
            b.Append(indent).Append("    if (!r.TryReadBase64(out var __sv)) ").AppendLine(failStmt);
            b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = __sv;");
            b.Append(indent).AppendLine("}");
        }
        else if (unwrapped is INamedTypeSymbol scalarSym && IsDcFastReadScalar(coreAssembly, scalarSym))
        {
            string? emptySelfClose = TryGetEmptySelfClosingScalarExpr(coreAssembly, targetType);
            string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, targetType) : null;
            if (emptySelfClose is not null)
            {
                b.Append(indent).Append("if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
                b.Append(indent).Append("if (r.IsSelfClosing) ").Append(targetVar).Append(" = ").Append(emptySelfClose).AppendLine(";");
                b.Append(indent).AppendLine("else {");
                if (fastRead is not null)
                {
                    b.Append(indent).Append("    if (!r.").Append(fastRead).Append("(out var __sv)) ").AppendLine(failStmt);
                    b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = __sv;");
                }
                else
                {
                    b.Append(indent).AppendLine("    var __txt = r.ReadText();");
                    b.Append(indent).Append("    if (r.StructuralError) ").AppendLine(failStmt);
                    b.Append(indent).Append("    ").Append(targetVar).Append(" = ").Append(EmitScalarParse(coreAssembly, targetType, "__txt")).AppendLine(";");
                }
                b.Append(indent).AppendLine("}");
            }
            else
            {
                b.Append(indent).Append("if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
                if (fastRead is not null)
                {
                    b.Append(indent).Append("if (!r.").Append(fastRead).Append("(out var __sv)) ").AppendLine(failStmt);
                    b.Append(indent).Append(targetVar).AppendLine(" = __sv;");
                }
                else
                {
                    b.Append(indent).AppendLine("var __txt = r.ReadText();");
                    b.Append(indent).Append("if (r.StructuralError) ").AppendLine(failStmt);
                    b.Append(indent).Append(targetVar).Append(" = ").Append(EmitScalarParse(coreAssembly, targetType, "__txt")).AppendLine(";");
                }
            }
        }
        else if (unwrapped is INamedTypeSymbol nestedSym && planByType.TryGetValue(nestedSym, out int nIdx) && readSet.Contains(nIdx))
        {
            if (polyReadDerived.ContainsKey(nIdx))
            {
                b.Append(indent).Append("var __nv = __xmlDcReadPoly_").Append(nIdx).Append("(ref r, ").Append(depthExpr).AppendLine(");");
                b.Append(indent).Append("if (__nv is null) ").AppendLine(failStmt);
                b.Append(indent).Append(targetVar).AppendLine(" = __nv;");
            }
            else
            {
                bool allowEmptyNested = !plans[nIdx].Members.Exists(cm => cm.IsRequired);
                bool isStructVal = structModels.Contains(nIdx);
                bool hasNestedBuffers = concreteHasBuffers.Contains(nIdx);
                b.Append(indent).Append("if (r.HasAttributes || r.StructuralError").Append(allowEmptyNested ? "" : " || r.IsSelfClosing").Append(") ").AppendLine(failStmt);
                if (allowEmptyNested)
                {
                    if (isStructVal)
                        b.Append(indent).Append("if (r.IsSelfClosing) ").Append(targetVar).Append(" = default(__xmlDcPending_").Append(nIdx).AppendLine(");");
                    else
                        b.Append(indent).Append("if (r.IsSelfClosing) ").Append(targetVar).Append(" = new __xmlDcPending_").Append(nIdx).AppendLine("();");
                    b.Append(indent).AppendLine("else {");
                    if (isStructVal && hasNestedBuffers)
                    {
                        b.Append(indent).Append("    __xmlDcPending_").Append(nIdx).AppendLine(" __nv = default;");
                        b.Append(indent).AppendLine("    try {");
                        b.Append(indent).Append("        if (!__xmlDcRead_").Append(nIdx).Append("(ref r, out __nv, ").Append(depthExpr).Append(")) ").AppendLine(failStmt);
                        b.Append(indent).Append("        ").Append(targetVar).AppendLine(" = __nv;");
                        b.Append(indent).AppendLine("    } catch { __nv.Dispose(); throw; }");
                    }
                    else if (isStructVal)
                    {
                        b.Append(indent).Append("    if (!__xmlDcRead_").Append(nIdx).Append("(ref r, out var __nv, ").Append(depthExpr).Append(")) ").AppendLine(failStmt);
                        b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = __nv;");
                    }
                    else
                    {
                        b.Append(indent).Append("    var __nv = __xmlDcRead_").Append(nIdx).Append("(ref r, ").Append(depthExpr).AppendLine(");");
                        b.Append(indent).Append("    if (__nv is null) ").AppendLine(failStmt);
                        b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = __nv;");
                    }
                    b.Append(indent).AppendLine("}");
                }
                else if (isStructVal && hasNestedBuffers)
                {
                    b.Append(indent).Append("__xmlDcPending_").Append(nIdx).AppendLine(" __nv = default;");
                    b.Append(indent).AppendLine("try {");
                    b.Append(indent).Append("    if (!__xmlDcRead_").Append(nIdx).Append("(ref r, out __nv, ").Append(depthExpr).Append(")) ").AppendLine(failStmt);
                    b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = __nv;");
                    b.Append(indent).AppendLine("} catch { __nv.Dispose(); throw; }");
                }
                else if (isStructVal)
                {
                    b.Append(indent).Append("if (!__xmlDcRead_").Append(nIdx).Append("(ref r, out var __nv, ").Append(depthExpr).Append(")) ").AppendLine(failStmt);
                    b.Append(indent).Append(targetVar).AppendLine(" = __nv;");
                }
                else
                {
                    b.Append(indent).Append("var __nv = __xmlDcRead_").Append(nIdx).Append("(ref r, ").Append(depthExpr).AppendLine(");");
                    b.Append(indent).Append("if (__nv is null) ").AppendLine(failStmt);
                    b.Append(indent).Append(targetVar).AppendLine(" = __nv;");
                }
            }
        }

        if (allowNil)
        {
            b.Append(indent, 0, indent.Length - 4).AppendLine("}");
        }
    }
}
