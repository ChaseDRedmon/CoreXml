using System.Globalization;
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
        plan = new DcFastEnumPlan(enumIndex, enumType, underlyingSpecial, clrDisplay, isFlags, [.. members], clampedMaxBytes);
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

    private static void EmitDcFastEnumWriteHelper(SourceWriter w, DcFastEnumPlan plan, bool supportsUtf8Literals)
    {
        string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string underlyingKw = FormatEnumUnderlyingKeyword(plan.UnderlyingSpecialType);
        string clrEscaped = EscapeForDoubleQuotedString(plan.ClrDisplayName);

        using (w.Method($"private static void __xmlDcWriteEnum_{plan.EnumIndex.ToString(CultureInfo.InvariantCulture)}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {full} __v)"))
        {
            w.WriteLine($"ulong __raw = {FormatDcEnumToUInt64Expr(plan.UnderlyingSpecialType, "__v")};");

            bool hasPrimary = false;
            for (int i = 0; i < plan.Members.Length; i++)
            {
                if (plan.Members[i].IsPrimaryValue) { hasPrimary = true; break; }
            }

            if (hasPrimary)
            {
                using (w.Switch("__raw"))
                {
                    for (int i = 0; i < plan.Members.Length; i++)
                    {
                        DcFastEnumMember mem = plan.Members[i];
                        if (!mem.IsPrimaryValue) continue;
                        string bits = mem.RawBits.ToString(CultureInfo.InvariantCulture) + "UL";
                        if (mem.WireName.Length == 0)
                            w.WriteLine($"case {bits}: return;");
                        else if (mem.IsSafeAscii)
                            w.WriteLine($"case {bits}: sb.Write({Utf8BytesExpr(mem.WireName, supportsUtf8Literals)}); return;");
                        else
                            w.WriteLine($"case {bits}: __xmlDcAppendEscaped(ref sb, {Literal(mem.WireName)}); return;");
                    }
                }
            }

            if (!plan.IsFlags)
            {
                w.WriteLine($"throw new global::CoreXml.XmlProcessingException(\"Enum value '\" + (({underlyingKw})__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid DataContract enum member of '{clrEscaped}'.\");");
                return;
            }

            w.WriteIf("__raw == 0UL", "return;");

            var nonZero = new List<DcFastEnumMember>();
            for (int i = 0; i < plan.Members.Length; i++)
            {
                if (plan.Members[i].RawBits != 0UL)
                    nonZero.Add(plan.Members[i]);
            }

            if (nonZero.Count == 0)
            {
                w.WriteLine($"throw new global::CoreXml.XmlProcessingException(\"Flags enum value '\" + (({underlyingKw})__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' cannot be represented using DataContract enum members of '{clrEscaped}'.\");");
                return;
            }

            int maskWords = (nonZero.Count + 63) / 64;
            w.WriteLine("ulong __rem = __raw;");
            for (int mw = 0; mw < maskWords; mw++)
                w.WriteLine($"ulong __mk{mw} = 0UL;");

            // Subtractive greedy from LAST member to FIRST, matching DataContractSerializer & DataContractEnumConverter.
            for (int k = nonZero.Count - 1; k >= 0; k--)
            {
                string bitsLit = nonZero[k].RawBits.ToString(CultureInfo.InvariantCulture) + "UL";
                int word = k >> 6;
                string bitLit = (1UL << (k & 63)).ToString(CultureInfo.InvariantCulture) + "UL";
                w.WriteLine($"if ((__rem & {bitsLit}) == {bitsLit}) {{ __mk{word} |= {bitLit}; __rem &= ~{bitsLit}; }}");
            }

            w.WriteLine($"if (__rem != 0UL) throw new global::CoreXml.XmlProcessingException(\"Flags enum value '\" + (({underlyingKw})__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' cannot be represented using DataContract enum members of '{clrEscaped}'.\");");

            // Emit matched wire names space-separated in ascending declaration order.
            w.WriteLine("bool __any = false;");
            for (int k = 0; k < nonZero.Count; k++)
            {
                DcFastEnumMember mem = nonZero[k];
                int word = k >> 6;
                string bitLit = (1UL << (k & 63)).ToString(CultureInfo.InvariantCulture) + "UL";
                w.WriteIndented($"if ((__mk{word} & {bitLit}) != 0UL) {{ if (__any) sb.WriteByte((byte)' '); ");
                if (mem.WireName.Length > 0)
                {
                    if (mem.IsSafeAscii)
                        w.Append($"sb.Write({Utf8BytesExpr(mem.WireName, supportsUtf8Literals)}); ");
                    else
                        w.Append($"__xmlDcAppendEscaped(ref sb, {Literal(mem.WireName)}); ");
                }
                w.AppendLine("__any = true; }");
            }
        }
    }

    private static void EmitDcFastEnumReadHelper(SourceWriter w, DcFastEnumPlan plan, bool supportsUtf8Literals)
    {
        string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        using (w.Method($"private static bool __xmlDcTryParseEnum_{plan.EnumIndex.ToString(CultureInfo.InvariantCulture)}(string __text, out {full} __v)"))
        {
            w.WriteLine("global::System.ReadOnlySpan<char> __s = __text.AsSpan().Trim();");
            w.WriteLine($"if (__s.IsEmpty) {{ __v = default; return {(plan.IsFlags ? "true" : "false")}; }}");

            if (!plan.IsFlags)
            {
                using (w.Switch(supportsUtf8Literals ? "__s" : "__s.Length == __text.Length ? __text : __s.ToString()"))
                {
                    for (int i = 0; i < plan.Members.Length; i++)
                    {
                        DcFastEnumMember mem = plan.Members[i];
                        if (!mem.IsPrimaryName || mem.WireName.Length == 0) continue;
                        string bits = mem.RawBits.ToString(CultureInfo.InvariantCulture) + "UL";
                        w.WriteLine($"case {Literal(mem.WireName)}: __v = {FormatDcEnumFromUInt64Expr(full, plan.UnderlyingSpecialType, bits)}; return true;");
                    }
                    w.WriteLine("default: __v = default; return false;");
                }
                return;
            }

            w.WriteLine("ulong __bits = 0UL;");
            w.WriteLine("int __pos = 0;");
            using (w.While("__pos < __s.Length"))
            {
                w.WriteLine("while (__pos < __s.Length && char.IsWhiteSpace(__s[__pos])) __pos++;");
                w.WriteIf("__pos >= __s.Length", "break;");
                w.WriteLine("int __start = __pos;");
                w.WriteLine("while (__pos < __s.Length && !char.IsWhiteSpace(__s[__pos])) __pos++;");
                w.WriteLine("global::System.ReadOnlySpan<char> __tok = __s.Slice(__start, __pos - __start);");
                using (w.Switch(supportsUtf8Literals ? "__tok" : "__tok.ToString()"))
                {
                    for (int i = 0; i < plan.Members.Length; i++)
                    {
                        DcFastEnumMember mem = plan.Members[i];
                        if (!mem.IsPrimaryName || mem.WireName.Length == 0 || HasWhiteSpace(mem.WireName))
                            continue;
                        w.WriteLine($"case {Literal(mem.WireName)}: __bits |= {mem.RawBits.ToString(CultureInfo.InvariantCulture)}UL; break;");
                    }
                    w.WriteLine("default: __v = default; return false;");
                }
            }
            w.WriteLine($"__v = {FormatDcEnumFromUInt64Expr(full, plan.UnderlyingSpecialType, "__bits")};");
            w.WriteReturn("true");
        }
    }

    private static bool HasWhiteSpace(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsWhiteSpace(value[i]))
                return true;
        }
        return false;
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
            ? []
            : ComputeDcFastWritePlans(coreAssembly, module, plans, planByType, requests, extendedWriteScalars, fastBase64, canDcDto, dcEnumPlans, out _, out _);
        var fastReadIndices = canResolveTag
            ? ComputeDcFastReadPlans(coreAssembly, module, plans, planByType, requests, canDcDto, dcEnumPlans, out _)
            : [];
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
        SourceWriter w,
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
            fastWriteIndices = [];
            cyclicWriteIndices = [];
            polyWriteDerived = [];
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
            fastReadIndices = [];
            polyReadDerived = [];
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
        w.WriteLine("private int __xmlDcConvCache;");
        using (w.Method("private int __xmlDcResolveConvCache()"))
        {
            w.WriteLine("var __opts = Options;");
            w.WriteLine("bool __safe = __xmlDcAreConvertersSafe(__opts.Converters, out bool __dto, out bool __enums, out bool __dicts);");
            w.WriteLine("int __state = 1 | (__safe ? 2 : 0) | (__dto ? 4 : 0) | (__enums ? 8 : 0) | (__dicts ? 16 : 0);");
            w.WriteLine("if (__opts.IsReadOnly) global::System.Threading.Volatile.Write(ref __xmlDcConvCache, __state);");
            w.WriteReturn("__state");
        }

        using (w.Method("private static bool __xmlDcAreConvertersSafe(global::System.Collections.Generic.IList<global::CoreXml.Serialization.XmlConverter> converters, out bool __hasDcDto, out bool __hasDcEnums, out bool __hasDcDicts)"))
        {
            w.WriteLine("int __count = converters.Count;");
            using (w.If("__count == 0"))
            {
                w.WriteLine("__hasDcDto = false;");
                w.WriteLine($"__hasDcEnums = {(allUsedEnumIndices.Count == 0 ? "true" : "false")};");
                w.WriteLine($"__hasDcDicts = {(allUsedDictIndices.Count == 0 ? "true" : "false")};");
                w.WriteReturn("true");
            }
            w.WriteLine("bool __sawDto = false;");
            w.WriteLine("bool __sawNullDto = false;");
            foreach (int eIdx in allUsedEnumIndices)
            {
                w.WriteLine($"bool __sawE{eIdx} = false; bool __sawNE{eIdx} = false;");
            }
            foreach (int dIdx in allUsedDictIndices)
            {
                w.WriteLine($"bool __sawD{dIdx} = false;");
            }
            using (w.For("int __i = 0; __i < __count; __i++"))
            {
                w.WriteLine("var __c = converters[__i];");
                w.WriteLine("if (object.ReferenceEquals(__c, global::CoreXml.Serialization.DataContractDateTimeOffsetConverter.Instance)) { __sawDto = true; continue; }");
                w.WriteLine("if (object.ReferenceEquals(__c, global::CoreXml.Serialization.DataContractNullableDateTimeOffsetConverter.Instance)) { __sawNullDto = true; continue; }");
                for (int e = 0; e < enums.Count; e++)
                {
                    if (allUsedEnumIndices.Contains(e))
                    {
                        w.WriteLine($"if (object.ReferenceEquals(__c, __xmlDcEnumConv_{e})) {{ __sawE{e} = true; continue; }}");
                        w.WriteLine($"if (object.ReferenceEquals(__c, __xmlDcNullEnumConv_{e})) {{ __sawNE{e} = true; continue; }}");
                    }
                    else
                    {
                        w.WriteLine($"if (object.ReferenceEquals(__c, __xmlDcEnumConv_{e}) || object.ReferenceEquals(__c, __xmlDcNullEnumConv_{e})) continue;");
                    }
                }
                for (int d = 0; d < dictionaries.Count; d++)
                {
                    if (allUsedDictIndices.Contains(d))
                    {
                        w.WriteLine($"if (object.ReferenceEquals(__c, __xmlDcDictConv_{d})) {{ __sawD{d} = true; continue; }}");
                    }
                    else
                    {
                        w.WriteLine($"if (object.ReferenceEquals(__c, __xmlDcDictConv_{d})) continue;");
                    }
                }
                w.WriteLine("__hasDcDto = false; __hasDcEnums = false; __hasDcDicts = false; return false;");
            }
            w.WriteLine("if (__sawDto != __sawNullDto) { __hasDcDto = false; __hasDcEnums = false; __hasDcDicts = false; return false; }");
            w.WriteLine("__hasDcDto = __sawDto;");
            if (allUsedEnumIndices.Count == 0)
            {
                w.WriteLine("__hasDcEnums = true;");
            }
            else
            {
                w.WriteIndented("__hasDcEnums = ");
                bool firstCond = true;
                foreach (int eIdx in allUsedEnumIndices)
                {
                    if (!firstCond) w.Append(" && ");
                    firstCond = false;
                    w.Append($"__sawE{eIdx} && __sawNE{eIdx}");
                }
                w.AppendLine(";");
            }
            if (allUsedDictIndices.Count == 0)
            {
                w.WriteLine("__hasDcDicts = true;");
            }
            else
            {
                w.WriteIndented("__hasDcDicts = ");
                bool firstDCond = true;
                foreach (int dIdx in allUsedDictIndices)
                {
                    if (!firstDCond) w.Append(" && ");
                    firstDCond = false;
                    w.Append($"__sawD{dIdx}");
                }
                w.AppendLine(";");
            }
            w.WriteReturn("true");
        }

        bool needsEditionGuard = HasDcFifthEditionOnlyNames(plans, fastWriteIndices, fastReadIndices);
        string editionCheck = needsEditionGuard
            ? "Options.XmlEdition == global::CoreXml.Xml10Edition.Fourth || "
            : "";

        if (fastReadIndices.Count > 0)
        {
            foreach (DcFastEnumPlan ep in readUsedEnums)
                EmitDcFastEnumReadHelper(w, ep, supportsUtf8Literals);

            EmitDcFastReadSection(w, coreAssembly, plans, planByType, fastReadIndices, polyReadDerived, dcEnumPlans, modelsUsingDto, modelsUsingEnums, modelsUsingDicts, editionCheck, supportsUtf8Literals, canSkipElement, canConsumeNilBody, canFastScalars, canPendingBuffer);
        }

        if (fastWriteIndices.Count > 0)
        {
            EmitDcFastWriteSection(w, coreAssembly, plans, planByType, fastWriteIndices, cyclicWriteIndices, polyWriteDerived, dcEnumPlans, writeUsedEnums, modelsUsingDto, modelsUsingEnums, modelsUsingDicts, editionCheck, supportsUtf8Literals);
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
                EmitDcTypedFastPathImpl(w, coreAssembly, full, idx, isNullable: false, inWrite, inRead);
                EmitDcTypedFastPathImpl(w, coreAssembly, full, idx, isNullable: true, inWrite, inRead);
            }
        }
    }

    private static void EmitDcTypedFastPathImpl(SourceWriter w, IAssemblySymbol coreAssembly, string full, int modelIdx, bool isNullable, bool inWrite, bool inRead)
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
            using (w.Method($"bool {iface}.TrySerialize(in {targetType} value, out byte[]? bytes)"))
            {
                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                using (w.Try())
                {
                    w.WriteLine($"if (!{writeCoreMethod}(in value, ref sb)) {{ bytes = null; return false; }}");
                    w.WriteLine("bytes = sb.ToArray(); return true;");
                }
                using (w.Finally())
                    w.WriteLine("sb.Dispose();");
            }

            using (w.Method($"bool {iface}.TrySerialize(in {targetType} value, global::System.Buffers.IBufferWriter<byte> destination)"))
            {
                w.WriteThrowIfNull("destination");
                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                using (w.Try())
                {
                    w.WriteIf($"!{writeCoreMethod}(in value, ref sb)", "return false;");
                    w.WriteLine("sb.CopyTo(destination); return true;");
                }
                using (w.Finally())
                    w.WriteLine("sb.Dispose();");
            }

            using (w.Method($"bool {iface}.TrySerialize(in {targetType} value, global::System.IO.Stream destination)"))
            {
                w.WriteThrowIfNull("destination");
                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                using (w.Try())
                {
                    w.WriteIf($"!{writeCoreMethod}(in value, ref sb)", "return false;");
                    w.WriteLine("destination.Write(sb.WrittenSpan); return true;");
                }
                using (w.Finally())
                    w.WriteLine("sb.Dispose();");
            }

            using (w.Method($"bool {iface}.TrySerializeToString(in {targetType} value, out string? xml)"))
            {
                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                using (w.Try())
                {
                    w.WriteLine($"if (!{writeCoreMethod}(in value, ref sb)) {{ xml = null; return false; }}");
                    w.WriteLine("xml = sb.ToUtf16String(); return true;");
                }
                using (w.Finally())
                    w.WriteLine("sb.Dispose();");
            }
        }
        else
        {
            w.WriteLine($"bool {iface}.TrySerialize(in {targetType} value, out byte[]? bytes) {{ bytes = null; return false; }}");
            w.WriteLine($"bool {iface}.TrySerialize(in {targetType} value, global::System.Buffers.IBufferWriter<byte> destination) => false;");
            w.WriteLine($"bool {iface}.TrySerialize(in {targetType} value, global::System.IO.Stream destination) => false;");
            w.WriteLine($"bool {iface}.TrySerializeToString(in {targetType} value, out string? xml) {{ xml = null; return false; }}");
        }

        w.WriteLine($"bool {iface}.TrySerialize(in {targetType} value, global::CoreXml.CoreXmlWriter writer) => false;");
        w.WriteLine($"bool {iface}.SupportsFastDeserialize => {(inRead ? "true;" : "false;")}");

        if (inRead)
            w.WriteLine($"bool {iface}.TryDeserialize(global::System.ReadOnlySpan<byte> xml, out {targetType} value) => {readMethod}(xml, out value);");
        else
            w.WriteLine($"bool {iface}.TryDeserialize(global::System.ReadOnlySpan<byte> xml, out {targetType} value) {{ value = default; return false; }}");

        w.WriteLine($"bool {iface}.TryDeserialize(global::CoreXml.CoreXmlReader reader, out {targetType} value) {{ value = default; return false; }}");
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
        modelsUsingDto = [];
        modelsUsingEnums = [];
        modelsUsingDicts = [];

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

    private static string? GetDcBaseModelIneligibilityReason(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        DcModelPlan plan,
        Dictionary<INamedTypeSymbol, int> requests,
        bool allowPolymorphic = false,
        bool hasConcreteDerived = false)
    {
        if (requests.TryGetValue(plan.Type, out int mode) && mode != 0)
            return "GenerationMode is Metadata";
        bool isPolyEligible = allowPolymorphic && hasConcreteDerived;
        if (isPolyEligible)
        {
            if (plan.Type.TypeKind is not (TypeKind.Class or TypeKind.Interface))
                return "polymorphic DataContract base is not a class or interface";
        }
        else if (plan.Type.TypeKind != TypeKind.Class &&
            (plan.Type.TypeKind != TypeKind.Struct || plan.Type.IsRefLikeType || IsScalar(coreAssembly, plan.Type) || IsExcludedBclStruct(module, plan.Type)))
        {
            return "DataContract model is not a supported class or struct";
        }
        if (!isPolyEligible && (plan.Type.IsAbstract || plan.DerivedTypes.Count != 0))
            return "DataContract type is polymorphic or abstract without fast-path derived plans";
        if (plan.IsReference)
            return "DataContract(IsReference = true) disables Tier-1 fast paths";
        if (plan.ImplementsExtensibleData)
            return "implements IExtensibleDataObject";
        if (plan.OnSerializing.Count != 0 || plan.OnSerialized.Count != 0 || plan.OnDeserializing.Count != 0 || plan.OnDeserialized.Count != 0)
            return "declares DataContract serialization lifecycle callbacks";
        if (IsUnsupportedFastNamespace(plan.NamespaceUri))
            return "DataContract has an unsupported namespace";

        foreach (INamedTypeSymbol iface in plan.Type.AllInterfaces)
        {
            if (iface.SpecialType == SpecialType.System_Collections_IEnumerable)
                return "implements IEnumerable";
            if (iface.IsGenericType &&
                string.Equals(iface.OriginalDefinition.ToDisplayString(), "System.Collections.Generic.IAsyncEnumerable<T>", StringComparison.Ordinal))
                return "implements IAsyncEnumerable<T>";
        }

        if (!IsAbstractOrInterface(plan.Type) && plan.Members.Count > 1)
        {
            var seenNames = new HashSet<(string, string)>();
            foreach (DcMemberPlan member in plan.Members)
            {
                if (!seenNames.Add((member.WireName, member.NamespaceUri)))
                    return $"duplicate DataMember wire name '{member.WireName}'";
            }
        }
        return null;
    }

    private static bool IsDcBaseModelEligible(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        DcModelPlan plan,
        Dictionary<INamedTypeSymbol, int> requests,
        bool allowPolymorphic = false,
        bool hasConcreteDerived = false) =>
        GetDcBaseModelIneligibilityReason(coreAssembly, module, plan, requests, allowPolymorphic, hasConcreteDerived) is null;

    private static void ReportDcTier1FastPathBailouts(
        Compilation compilation,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol contextType,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        AttributeData[] registrations,
        Dictionary<INamedTypeSymbol, int> userRequests,
        Dictionary<INamedTypeSymbol, int> fastPathRequests,
        Dictionary<INamedTypeSymbol, string>? genericExclusionReasons,
        List<INamedTypeSymbol> enums,
        bool preserveAllRefs,
        bool contextMetadataOnly,
        DiagnosticBag diagnostics,
        CancellationToken cancellationToken)
    {
        if (contextMetadataOnly || plans.Count == 0)
            return;

        var reported = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        if (preserveAllRefs)
        {
            for (int i = 0; i < registrations.Length; i++)
            {
                if (registrations[i].ConstructorArguments.FirstOrDefault().Value is not ITypeSymbol rawReg)
                    continue;
                if (NormalizeTupleType(compilation, rawReg) is not INamedTypeSymbol model)
                    continue;
                if (!reported.Add(model) || (userRequests.TryGetValue(model, out int mode) && mode != 0))
                    continue;
                if (!planByType.ContainsKey(model))
                    continue;
                Location? loc = registrations[i].ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation()
                    ?? contextType.Locations.FirstOrDefault();
                diagnostics.Report(
                    Tier1FastPathBailout,
                    loc,
                    model.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    "read & write: PreserveObjectReferences = true disables Tier-1 fast paths");
            }
            return;
        }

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

        HashSet<int> fastWriteSet = providerShadowed
            ? []
            : [.. ComputeDcFastWritePlans(coreAssembly, module, plans, planByType, fastPathRequests, extendedWriteScalars, fastBase64, canDcDto, dcEnumPlans, out _, out _)];
        HashSet<int> fastReadSet = canResolveTag
            ? [.. ComputeDcFastReadPlans(coreAssembly, module, plans, planByType, fastPathRequests, canDcDto, dcEnumPlans, out _)]
            : [];

        bool allowPolyWrite = CoreAssemblyCache.Get(coreAssembly).CanEmitPolymorphicFastWrite;
        bool allowPolyRead = CoreAssemblyCache.Get(coreAssembly).CanEmitPolymorphicFastRead;

        string DescribeDcReason(int idx, bool isWrite)
        {
            if (isWrite && providerShadowed)
                return "assembly defines System.Globalization.CultureInfo, shadowing the culture provider required by fast writers";
            if (!isWrite && !canResolveTag)
                return "target CoreXml runtime does not support fast-read tag resolution";
            DcModelPlan plan = plans[idx];
            if (genericExclusionReasons is not null && genericExclusionReasons.TryGetValue(plan.Type, out string? genericReason))
                return genericReason;
            bool allowPoly = isWrite ? allowPolyWrite : allowPolyRead;
            var derived = allowPoly ? GetDcConcreteDerived(plan, plans, planByType) : [];
            if (GetDcBaseModelIneligibilityReason(coreAssembly, module, plan, userRequests, allowPoly, derived.Count > 0) is { } baseReason)
                return baseReason;
            if (!IsAbstractOrInterface(plan.Type))
            {
                foreach (DcMemberPlan member in plan.Members)
                {
                    if (!isWrite && !member.HasSetter)
                        return $"member '{member.Symbol.Name}' has no setter";
                    if (IsUnsupportedFastNamespace(member.NamespaceUri) ||
                        (member.CollectionItemNamespace is { } ins && IsUnsupportedFastNamespace(ins)))
                        return $"member '{member.Symbol.Name}' has an unsupported namespace";
                    bool typeOk = isWrite
                        ? IsDcWriteTypeCandidate(coreAssembly, member.MemberType, member.CollectionItemName is not null, planByType, extendedWriteScalars, fastBase64, canDcDto, dcEnumPlans)
                        : IsDcReadTypeCandidate(coreAssembly, member.MemberType, member.CollectionItemName is not null, planByType, canDcDto, dcEnumPlans);
                    if (!typeOk)
                        return $"member '{member.Symbol.Name}' type '{member.MemberType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is unsupported on DataContract Tier-1 fast path";
                }
            }
            var eligibleSet = isWrite ? fastWriteSet : fastReadSet;
            foreach (var (_, dIdx) in derived)
            {
                if (!eligibleSet.Contains(dIdx))
                    return $"references ineligible derived type '{plans[dIdx].Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'";
            }
            if (!IsAbstractOrInterface(plan.Type))
            {
                foreach (DcMemberPlan member in plan.Members)
                {
                    bool hasRef = isWrite
                        ? TryGetDcWriteReferencedModel(member.MemberType, member.CollectionItemName is not null, planByType, out int refIdx)
                        : TryGetDcReadReferencedModel(member.MemberType, planByType, out refIdx);
                    if (hasRef && !eligibleSet.Contains(refIdx))
                    {
                        return $"references ineligible type '{plans[refIdx].Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'";
                    }
                }
            }
            return isWrite
                ? "DataContract graph has a non-polymorphic cycle or static write depth reaching the fast-write limit (60)"
                : "DataContract model is ineligible for Tier-1 fast read";
        }

        for (int i = 0; i < registrations.Length; i++)
        {
            if (registrations[i].ConstructorArguments.FirstOrDefault().Value is not ITypeSymbol rawReg)
                continue;
            if (NormalizeTupleType(compilation, rawReg) is not INamedTypeSymbol model)
                continue;
            if (!reported.Add(model) || (userRequests.TryGetValue(model, out int mode) && mode != 0))
                continue;
            if (!planByType.TryGetValue(model, out int planIdx))
                continue;
            bool hasWrite = fastWriteSet.Contains(planIdx);
            bool hasRead = fastReadSet.Contains(planIdx);
            if (hasWrite && hasRead)
                continue;
            Location? loc = registrations[i].ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation()
                ?? contextType.Locations.FirstOrDefault();
            string? writeReason = hasWrite ? null : DescribeDcReason(planIdx, isWrite: true);
            string? readReason = hasRead ? null : DescribeDcReason(planIdx, isWrite: false);
            diagnostics.Report(
                Tier1FastPathBailout,
                loc,
                model.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                FormatCombinedTier1Bailout(hasWrite, writeReason, hasRead, readReason));
        }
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

        cyclicWriteIndices = [];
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

        polyWriteDerived = [];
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

        polyReadDerived = [];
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

    private static void EmitDcPolyWriteScopeHelpers(SourceWriter w, bool supportsUtf8Literals)
    {
        string xsiNil = Utf8BytesExpr(" xsi:nil=\"true\"", supportsUtf8Literals);
        string xmlnsXsi = Utf8BytesExpr(" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals);
        string selfClose = Utf8BytesExpr(" />", supportsUtf8Literals);
        string closeOpen = Utf8BytesExpr("</", supportsUtf8Literals);

        using (w.TypeDeclaration("private struct __DcPolyScope"))
        {
            w.WriteLine("public bool XsiInScope;");
            w.WriteLine("private global::System.Collections.Generic.List<global::System.Collections.Generic.KeyValuePair<string, string>>? _syn;");
            w.WriteLine("private global::System.Collections.Generic.List<object>? _activeCycles;");
            w.WriteLine("public readonly bool HasSyntheticBindings => _syn is { Count: > 0 };");
            w.WriteLine("public readonly int Count => _syn?.Count ?? 0;");
            w.WriteLine("public readonly void Restore(int saved) { if (_syn is not null && _syn.Count > saved) _syn.RemoveRange(saved, _syn.Count - saved); }");
            w.WriteLine("public void Push(string pfx, string ns) { (_syn ??= new()).Add(new(pfx, ns)); }");
            using (w.Method("public void PushCycle(object inst)"))
            {
                using (w.If("_activeCycles is { } list"))
                {
                    w.WriteLine("for (int i = 0; i < list.Count; i++) if (object.ReferenceEquals(list[i], inst)) throw new global::CoreXml.XmlProcessingException(\"A reference cycle was detected.\");");
                }
                w.WriteLine("(_activeCycles ??= new()).Add(inst);");
            }
            w.WriteLine("public readonly void PopCycle() { if (_activeCycles is { Count: > 0 } list) list.RemoveAt(list.Count - 1); }");
            using (w.Method("public readonly string? TryLookup(string ns, string defaultNs)"))
            {
                w.WriteIf("ns.Length == 0", "return string.Empty;");
                using (w.If("_syn is { Count: > 0 } s"))
                {
                    using (w.For("int i = s.Count - 1; i >= 0; i--"))
                    {
                        using (w.If("string.Equals(s[i].Value, ns, global::System.StringComparison.Ordinal)"))
                        {
                            w.WriteLine("string cand = s[i].Key; bool shadowed = false;");
                            w.WriteLine("for (int j = s.Count - 1; j > i; j--) if (string.Equals(s[j].Key, cand, global::System.StringComparison.Ordinal)) { shadowed = true; break; }");
                            w.WriteIf("!shadowed", "return cand;");
                        }
                    }
                }
                w.WriteReturn("defaultNs.Length != 0 && string.Equals(ns, defaultNs, global::System.StringComparison.Ordinal) ? string.Empty : null");
            }
            using (w.Method("public readonly string? TryLookupNonEmpty(string ns)"))
            {
                w.WriteIf("ns.Length == 0", "return null;");
                using (w.If("_syn is { Count: > 0 } s"))
                {
                    using (w.For("int i = s.Count - 1; i >= 0; i--"))
                    {
                        using (w.If("s[i].Key.Length != 0 && string.Equals(s[i].Value, ns, global::System.StringComparison.Ordinal)"))
                        {
                            w.WriteLine("string cand = s[i].Key; bool shadowed = false;");
                            w.WriteLine("for (int j = s.Count - 1; j > i; j--) if (string.Equals(s[j].Key, cand, global::System.StringComparison.Ordinal)) { shadowed = true; break; }");
                            w.WriteIf("!shadowed", "return cand;");
                        }
                    }
                }
                w.WriteReturn("null");
            }
        }

        using (w.Method("private static void __xmlDcOpenTag(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nameUtf8, string childNs, global::System.ReadOnlySpan<byte> childNsAttrUtf8, string parentNs, in __DcPolyScope scope, out string? dynPfx)"))
        {
            w.WriteLine("dynPfx = childNs.Length != 0 && scope.HasSyntheticBindings ? scope.TryLookupNonEmpty(childNs) : null;");
            w.WriteLine("sb.WriteByte((byte)'<');");
            w.WriteLine("if (dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, dynPfx); sb.WriteByte((byte)':'); }");
            w.WriteLine("sb.Write(nameUtf8);");
            w.WriteIf("dynPfx is null && !string.Equals(parentNs, childNs, global::System.StringComparison.Ordinal)", "sb.Write(childNsAttrUtf8);");
        }

        using (w.Method("private static void __xmlDcCloseTag(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nameUtf8, string? dynPfx)"))
        {
            w.WriteLine($"sb.Write({closeOpen});");
            w.WriteLine("if (dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, dynPfx); sb.WriteByte((byte)':'); }");
            w.WriteLine("sb.Write(nameUtf8); sb.WriteByte((byte)'>');");
        }

        using (w.Method("private static void __xmlDcNilTag(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nameUtf8, string childNs, global::System.ReadOnlySpan<byte> childNsAttrUtf8, string parentNs, in __DcPolyScope scope)"))
        {
            w.WriteLine("string? __dp = childNs.Length != 0 && scope.HasSyntheticBindings ? scope.TryLookupNonEmpty(childNs) : null;");
            w.WriteLine("sb.WriteByte((byte)'<');");
            w.WriteLine("if (__dp is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dp); sb.WriteByte((byte)':'); }");
            w.WriteLine("sb.Write(nameUtf8);");
            w.WriteLine($"sb.Write({xsiNil});");
            w.WriteIf("!scope.XsiInScope", $"sb.Write({xmlnsXsi});");
            w.WriteIf("__dp is null && !string.Equals(parentNs, childNs, global::System.StringComparison.Ordinal)", "sb.Write(childNsAttrUtf8);");
            w.WriteLine($"sb.Write({selfClose});");
        }
    }

    private static void EmitDcPolyAllowlistCheck(
        SourceWriter w,
        int baseIdx,
        DcModelPlan basePlan,
        List<(string Disc, int Idx)> derivedList,
        List<DcModelPlan> plans,
        string valVar,
        string failStmt)
    {
        w.WriteLine($"var __rt = ((global::System.Object){valVar}).GetType();");
        w.WriteIndented("if (");
        bool first = true;
        if (!IsAbstractOrInterface(basePlan.Type))
        {
            w.Append($"__rt != typeof({basePlan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})");
            first = false;
        }
        for (int i = 0; i < derivedList.Count; i++)
        {
            if (!first) w.Append(" && ");
            first = false;
            w.Append($"__rt != typeof({plans[derivedList[i].Idx].Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})");
        }
        w.AppendLine($") {failStmt}");
    }

    private static void EmitDcPolyWriteMethod(
        SourceWriter w,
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

        using (w.Method($"private bool __xmlDcWritePoly_{baseIdx.ToString(CultureInfo.InvariantCulture)}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {baseFqn} o, global::System.ReadOnlySpan<byte> __nameUtf8, string __elemNs, string __parentNs, bool __isRoot, int __depth, ref __DcPolyScope __dcScope)"))
        {
            w.WriteLine("if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            w.WriteLine("var __rt = ((global::System.Object)o).GetType();");
            w.WriteLine("int __savedSyn = __dcScope.Count;");
            w.WriteLine("bool __savedXsi = __dcScope.XsiInScope;");
            using (w.Try())
            {
                w.WriteLine("string? __dynPfx = !__isRoot && __elemNs.Length != 0 && __dcScope.HasSyntheticBindings ? __dcScope.TryLookupNonEmpty(__elemNs) : null;");
                w.WriteLine("bool __includeNsDecl = __dynPfx is null && (__isRoot ? __elemNs.Length != 0 : !string.Equals(__elemNs, __parentNs, global::System.StringComparison.Ordinal));");
                w.WriteLine("string __elemDefaultNs = __dynPfx is not null ? __parentNs : __elemNs;");

                void EmitBranch(int targetIdx, string? disc, bool isFirst)
                {
                    DcModelPlan targetPlan = plans[targetIdx];
                    string targetFqn = targetPlan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    bool targetNeedsDepth = supportIndentation || cyclicWriteIndices.Contains(targetIdx);
                    using (isFirst ? w.If($"__rt == typeof({targetFqn})") : w.ElseIf($"__rt == typeof({targetFqn})"))
                    {
                        w.WriteLine($"var __dv = ({targetFqn})o;");
                        w.WriteLine("sb.WriteByte((byte)'<');");
                        w.WriteLine("if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
                        w.WriteLine("sb.Write(__nameUtf8);");
                        if (disc is not null)
                        {
                            string dNs = targetPlan.NamespaceUri;
                            string dNsEsc = EscapeXmlAttribute(dNs);
                            w.WriteLine("string? __vp = null;");
                            if (dNs.Length != 0)
                            {
                                w.WriteLine($"string? __ex = __dcScope.TryLookup({Literal(dNs)}, __elemDefaultNs);");
                                w.WriteLine("if (__ex is not null) { if (__ex.Length != 0) __vp = __ex; }");
                                using (w.ElseIf($"!string.Equals({Literal(dNs)}, __elemNs, global::System.StringComparison.Ordinal)"))
                                {
                                    w.WriteLine($"sb.Write({xmlnsD2p1}); sb.Write({Utf8BytesExpr(dNsEsc, supportsUtf8Literals)}); sb.WriteByte((byte)'\"');");
                                    w.WriteLine($"__dcScope.Push(\"d2p1\", {Literal(dNs)});");
                                    w.WriteLine("__vp = \"d2p1\";");
                                }
                            }
                            w.WriteLine($"sb.Write({xsiTypePfx});");
                            w.WriteLine("if (__vp is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __vp); sb.WriteByte((byte)':'); }");
                            w.WriteLine($"sb.Write({Utf8BytesExpr(disc, supportsUtf8Literals)}); sb.WriteByte((byte)'\"');");
                            w.WriteLine($"if (!__dcScope.XsiInScope) {{ sb.Write({xmlnsXsi}); __dcScope.XsiInScope = true; }}");
                        }
                        w.WriteLine($"if (__includeNsDecl) {{ sb.Write({xmlnsDef}); if (__elemNs.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __elemNs); sb.WriteByte((byte)'\"'); }}");
                        w.WriteLine("int __tagEnd = sb.Length;");
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        w.WriteLine($"if (!__xmlDcWrite_{targetIdx}(ref sb, __dv{(targetNeedsDepth ? ", __depth" : "")}, __elemDefaultNs, ref __dcScope)) return false;");
                        w.WriteLine("if (sb.Length > __tagEnd + 1) __xmlDcCloseTag(ref sb, __nameUtf8, __dynPfx);");
                        w.WriteLine($"else {{ sb.Length = __tagEnd; sb.Write({selfClose}); }}");
                        w.WriteReturn("true");
                    }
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
                w.WriteLine("throw new global::System.NotSupportedException(__isRoot ? \"Runtime root type is not explicitly registered.\" : \"Runtime type is not explicitly registered.\");");
            }
            using (w.Finally())
            {
                w.WriteLine("__dcScope.Restore(__savedSyn);");
                w.WriteLine("__dcScope.XsiInScope = __savedXsi;");
            }
        }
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
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        int idx,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> writeSet,
        Dictionary<int, List<(string Disc, int Idx)>> polyWriteDerived)
    {
        DcModelPlan plan = plans[idx];
        string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string paramMod = DcWriteUsesInParam(plan) ? "in " : "";

        if (!IsAbstractOrInterface(plan.Type))
        {
            using (w.Method($"private static bool __xmlDcIsSmallPipeConcrete_{idx.ToString(CultureInfo.InvariantCulture)}({paramMod}{full} o, ref int __rem, int __d)"))
            {
                w.WriteIf("__d > 32 || (__rem -= 64) <= 0", "return false;");
                int tmp = 0;
                for (int m = 0; m < plan.Members.Count; m++)
                {
                    DcMemberPlan member = plan.Members[m];
                    string getExpr = BuildDcMemberGetExpr(idx, m, plan, member, "o");
                    EmitDcPolyPipeValueCheck(w, coreAssembly, member.MemberType, getExpr, plans, planByType, writeSet, polyWriteDerived, ref tmp);
                }
                w.WriteReturn("true");
            }
        }

        if (polyWriteDerived.TryGetValue(idx, out var derivedList))
        {
            using (w.Method($"private static bool __xmlDcIsSmallPipePoly_{idx.ToString(CultureInfo.InvariantCulture)}({full} o, ref int __rem, int __d)"))
            {
                w.WriteIf("__d > 32 || (__rem -= 128) <= 0", "return false;");
                w.WriteLine("var __rt = ((global::System.Object)o).GetType();");
                bool first = true;
                if (!IsAbstractOrInterface(plan.Type))
                {
                    w.WriteLine($"if (__rt == typeof({full})) return __xmlDcIsSmallPipeConcrete_{idx}(o, ref __rem, __d);");
                    first = false;
                }
                for (int i = 0; i < derivedList.Count; i++)
                {
                    int dIdx = derivedList[i].Idx;
                    string dFqn = plans[dIdx].Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    w.WriteLine($"{(first ? "if (" : "else if (")}__rt == typeof({dFqn})) return __xmlDcIsSmallPipeConcrete_{dIdx}(({dFqn})o, ref __rem, __d);");
                    first = false;
                }
                w.WriteReturn("false");
            }
        }
    }

    private static void EmitDcPolyPipeValueCheck(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        ITypeSymbol memberType,
        string expr,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        HashSet<int> writeSet,
        Dictionary<int, List<(string Disc, int Idx)>> polyWriteDerived,
        ref int tmp)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        ITypeSymbol u = UnwrapDcNullable(memberType);
        bool isNullableVal = IsNullableValueType(memberType);
        string id = (tmp++).ToString(CultureInfo.InvariantCulture);

        if (u.SpecialType == SpecialType.System_String)
        {
            w.WriteLine($"if ({expr} is {{ }} __ds{id}) {{ if (__ds{id}.Length > 2048 || (__rem -= __ds{id}.Length) <= 0) return false; }}");
            return;
        }
        if (IsByteArray(u))
        {
            w.WriteLine($"if ({expr} is {{ Length: > 2048 }}) return false;");
            return;
        }
        if (u is INamedTypeSymbol nu && core.IsUriType(nu))
        {
            w.WriteLine($"if ({expr} is {{ }} __du{id} && __du{id}.OriginalString.Length > 2048) return false;");
            return;
        }
        if (u is INamedTypeSymbol nh && core.IsXmlHexBinaryType(nh))
        {
            w.WriteLine(isNullableVal ? $"if ({expr} is {{ }} __dh{id} && __dh{id}.Bytes.Length > 1024) return false;" : $"if ({expr}.Bytes.Length > 1024) return false;");
            return;
        }
        if (u is INamedTypeSymbol nm && (core.IsMemoryByteType(nm) || core.IsReadOnlyMemoryByteType(nm)))
        {
            w.WriteLine(isNullableVal ? $"if ({expr} is {{ }} __dm{id} && __dm{id}.Length > 2048) return false;" : $"if ({expr}.Length > 2048) return false;");
            return;
        }
        if (u is INamedTypeSymbol ns && core.IsArraySegmentByteType(ns))
        {
            w.WriteLine(isNullableVal ? $"if ({expr} is {{ }} __da{id} && __da{id}.Count > 2048) return false;" : $"if ({expr}.Count > 2048) return false;");
            return;
        }
        if (u is INamedTypeSymbol nb && core.IsBigIntegerType(nb))
        {
            w.WriteLine(isNullableVal ? $"if ({expr} is {{ }} __db{id} && __db{id}.GetBitLength() > 12000) return false;" : $"if ({expr}.GetBitLength() > 12000) return false;");
            return;
        }
        if (u is INamedTypeSymbol ntz && core.IsTimeZoneInfoType(ntz))
        {
            w.WriteLine($"if ({expr} is {{ }} __dt{id} && __dt{id}.Id.Length > 128) return false;");
            return;
        }
        if (u is INamedTypeSymbol nci && core.IsCultureInfoType(nci))
        {
            w.WriteLine($"if ({expr} is {{ }} __dc{id} && __dc{id}.Name.Length > 128) return false;");
            return;
        }
        if (u is INamedTypeSymbol nqn && core.IsQualifiedNameType(nqn))
        {
            w.WriteLine($"if ({expr} is {{ }} __dq{id} && (__dq{id}.Name.Length > 1024 || __dq{id}.Namespace.Length > 2048)) return false;");
            return;
        }
        if (u is INamedTypeSymbol nested && planByType.TryGetValue(nested, out int nIdx) && writeSet.Contains(nIdx))
        {
            string nv = "__dn" + id;
            if (polyWriteDerived.ContainsKey(nIdx))
            {
                w.WriteLine($"if ({expr} is {{ }} {nv} && !__xmlDcIsSmallPipePoly_{nIdx}({nv}, ref __rem, __d + 1)) return false;");
            }
            else if (nested.TypeKind == TypeKind.Struct)
            {
                string mod = DcWriteUsesInParam(plans[nIdx]) ? "in " : "";
                if (isNullableVal)
                    w.WriteLine($"if ({expr} is {{ }} {nv} && !__xmlDcIsSmallPipeConcrete_{nIdx}({mod}{nv}, ref __rem, __d + 1)) return false;");
                else
                    w.WriteLine($"{{ var {nv} = {expr}; if (!__xmlDcIsSmallPipeConcrete_{nIdx}({mod}{nv}, ref __rem, __d + 1)) return false; }}");
            }
            else
            {
                string nFqn = nested.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                w.WriteLine($"if ({expr} is {{ }} {nv}) {{ if (((global::System.Object){nv}).GetType() != typeof({nFqn}) || !__xmlDcIsSmallPipeConcrete_{nIdx}({nv}, ref __rem, __d + 1)) return false; }}");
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
                {
                    using (w.If($"{expr} is {{ }} {cv}"))
                    {
                        w.WriteIf($"{cv}.IsDefault || {cv}.Length > 32", "return false;");
                        using (w.ForEach($"var {iv} in {cv}"))
                            EmitDcPolyPipeValueCheck(w, coreAssembly, colItem!, iv, plans, planByType, writeSet, polyWriteDerived, ref tmp);
                    }
                }
                else
                {
                    using (w.Block())
                    {
                        w.WriteLine($"var {cv} = {expr};");
                        w.WriteIf($"{cv}.IsDefault || {cv}.Length > 32", "return false;");
                        using (w.ForEach($"var {iv} in {cv}"))
                            EmitDcPolyPipeValueCheck(w, coreAssembly, colItem!, iv, plans, planByType, writeSet, polyWriteDerived, ref tmp);
                    }
                }
            }
            else
            {
                using (w.If($"{expr} is {{ }} {cv}"))
                {
                    w.WriteLine($"int {cv}n = 0;");
                    using (w.ForEach($"var {iv} in {cv}"))
                    {
                        w.WriteIf($"++{cv}n > 32", "return false;");
                        EmitDcPolyPipeValueCheck(w, coreAssembly, colItem!, iv, plans, planByType, writeSet, polyWriteDerived, ref tmp);
                    }
                }
            }
            return;
        }
        if (TryGetDcFastDictionary(u, out _, out ITypeSymbol dk, out ITypeSymbol dv, out _))
        {
            string dd = "__ddict" + id;
            string kv = "__dkv" + id;
            using (w.If($"{expr} is {{ }} {dd}"))
            {
                w.WriteIf($"{dd}.Count > 32", "return false;");
                using (w.ForEach($"var {kv} in {dd}"))
                {
                    EmitDcPolyPipeValueCheck(w, coreAssembly, dk, kv + ".Key", plans, planByType, writeSet, polyWriteDerived, ref tmp);
                    EmitDcPolyPipeValueCheck(w, coreAssembly, dv, kv + ".Value", plans, planByType, writeSet, polyWriteDerived, ref tmp);
                }
            }
        }
    }

    private static void EmitDcFastWriteSection(
        SourceWriter w,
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

        using (w.Method("private static void __xmlDcAppendEscaped(ref global::CoreXml.Internal.FastUtf8Buffer sb, string? value)"))
        {
            w.WriteIf("value is null", "return;");
            if (fusedValidatedEscape)
                w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteValidatedText(ref sb, value);");
            else
            {
                w.WriteLine("global::CoreXml.Internal.FastWriteValidation.Validate(value);");
                w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, value);");
            }
        }

        foreach (DcFastEnumPlan ep in writeUsedEnums)
            EmitDcFastEnumWriteHelper(w, ep, supportsUtf8Literals);

        if (supportIndentation)
        {
            using (w.Method("private void __xmlDcAppendLayout(ref global::CoreXml.Internal.FastUtf8Buffer sb, int depth)"))
            {
                w.WriteLine("if (Options.IndentSize == 0 || depth == 0) { sb.WriteNewLine(Options.NewLine); return; }");
                w.WriteLine("sb.WriteNewLineAndIndent(Options.NewLine, Options.IndentCharacter, depth * Options.IndentSize);");
            }
        }

        if (hasDcPolyWrite)
            EmitDcPolyWriteScopeHelpers(w, supportsUtf8Literals);

        foreach (int idx in fastWriteIndices)
        {
            if (!IsAbstractOrInterface(plans[idx].Type))
                EmitDcWriteModelMethod(w, coreAssembly, idx, plans, planByType, writeSet, cyclicWriteIndices, polyWriteDerived, polyWriteScopeSet, dcEnumPlans, supportIndentation, supportsUtf8Literals);
            if (polyWriteDerived.TryGetValue(idx, out var derivedList))
                EmitDcPolyWriteMethod(w, idx, plans, derivedList, cyclicWriteIndices, supportIndentation, supportsUtf8Literals);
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

        string writeGuardTrimmed = writeGuardPrefix.EndsWith(" || ", StringComparison.Ordinal)
            ? writeGuardPrefix[..^4]
            : writeGuardPrefix;

        if (CoreAssemblyCache.Get(coreAssembly).CanEmitTypedFastPathInterface)
        {
            foreach (int idx in fastWriteIndices)
            {
                DcModelPlan plan = plans[idx];
                if (plan.Type.TypeKind != TypeKind.Struct) continue;
                string idxStr = idx.ToString(CultureInfo.InvariantCulture);
                string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                string nsAttr = plan.NamespaceUri.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(plan.NamespaceUri) + "\"";
                string vArg = DcWriteUsesInParam(plan) ? "in __v" : "__v";
                bool inScope = polyWriteScopeSet.Contains(idx);
                bool hasDepth = supportIndentation || cyclicWriteIndices.Contains(idx);

                using (w.Method($"private bool __xmlDcTrySerializeTypedCore_{idxStr}(in {full} __v, ref global::CoreXml.Internal.FastUtf8Buffer sb)"))
                {
                    w.WriteIf(writeGuardTrimmed, "return false;");
                    w.WriteLine("int __convState = global::System.Threading.Volatile.Read(ref __xmlDcConvCache);");
                    w.WriteLine("if (__convState == 0) __convState = __xmlDcResolveConvCache();");
                    w.WriteIf("(__convState & 2) == 0", "return false;");
                    if (inScope)
                        w.WriteIf("!Options.UseXsiTypeDiscriminator", "return false;");
                    if (modelsUsingDto.Contains(idx))
                        w.WriteIf("(__convState & 4) == 0", "return false;");
                    if (modelsUsingEnums.Contains(idx))
                        w.WriteIf("(__convState & 8) == 0", "return false;");
                    if (modelsUsingDicts.Contains(idx))
                        w.WriteIf("(__convState & 16) == 0 || Options.WriteIndented", "return false;");
                    if (inScope)
                        w.WriteLine("var __dcScope = new __DcPolyScope();");
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<" + plan.WireName + nsAttr + ">", supportsUtf8Literals)});");
                    w.WriteLine("int __bodyC = sb.Length;");
                    w.WriteIf($"!__xmlDcWrite_{idxStr}(ref sb, {vArg}{(hasDepth ? ", 0" : "")}, {Literal(plan.NamespaceUri)}{(inScope ? ", ref __dcScope" : "")})", "return false;");
                    w.WriteLine($"if (sb.Length > __bodyC) sb.Write({Utf8BytesExpr("</" + plan.WireName + ">", supportsUtf8Literals)});");
                    w.WriteLine($"else {{ sb.Length = __bodyC - 1; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    w.WriteReturn("true");
                }

                using (w.Method($"private bool __xmlDcTrySerializeTypedNullCore_{idxStr}(in {full}? __nv, ref global::CoreXml.Internal.FastUtf8Buffer sb)"))
                {
                    w.WriteIf(writeGuardTrimmed, "return false;");
                    w.WriteLine("int __convState = global::System.Threading.Volatile.Read(ref __xmlDcConvCache);");
                    w.WriteLine("if (__convState == 0) __convState = __xmlDcResolveConvCache();");
                    w.WriteIf("(__convState & 2) == 0", "return false;");
                    if (inScope)
                        w.WriteIf("!Options.UseXsiTypeDiscriminator", "return false;");
                    if (modelsUsingDto.Contains(idx))
                        w.WriteIf("(__convState & 4) == 0", "return false;");
                    if (modelsUsingEnums.Contains(idx))
                        w.WriteIf("(__convState & 8) == 0", "return false;");
                    if (modelsUsingDicts.Contains(idx))
                        w.WriteIf("(__convState & 16) == 0 || Options.WriteIndented", "return false;");
                    w.WriteLine($"if (!__nv.HasValue) {{ sb.Write({Utf8BytesExpr("<" + plan.WireName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttr + " />", supportsUtf8Literals)}); return true; }}");
                    w.WriteLine("var __v = __nv.Value;");
                    if (inScope)
                        w.WriteLine("var __dcScope = new __DcPolyScope();");
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<" + plan.WireName + nsAttr + ">", supportsUtf8Literals)});");
                    w.WriteLine("int __bodyC = sb.Length;");
                    w.WriteIf($"!__xmlDcWrite_{idxStr}(ref sb, {vArg}{(hasDepth ? ", 0" : "")}, {Literal(plan.NamespaceUri)}{(inScope ? ", ref __dcScope" : "")})", "return false;");
                    w.WriteLine($"if (sb.Length > __bodyC) sb.Write({Utf8BytesExpr("</" + plan.WireName + ">", supportsUtf8Literals)});");
                    w.WriteLine($"else {{ sb.Length = __bodyC - 1; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    w.WriteReturn("true");
                }
            }
        }

        using (w.Method("private bool __xmlDcTrySerializeCore(global::System.Type type, global::System.Object? value, ref global::CoreXml.Internal.FastUtf8Buffer sb)"))
        {
            w.WriteIf(writeGuardTrimmed, "return false;");
            w.WriteLine("int __convState = global::System.Threading.Volatile.Read(ref __xmlDcConvCache);");
            w.WriteLine("if (__convState == 0) __convState = __xmlDcResolveConvCache();");
            w.WriteIf("(__convState & 2) == 0", "return false;");
            if (anyWriteDto)
                w.WriteLine("bool __hasDcDto = (__convState & 4) != 0;");
            if (anyWriteEnum)
                w.WriteLine("bool __hasDcEnums = (__convState & 8) != 0;");
            if (anyWriteDict)
                w.WriteLine("bool __hasDcDicts = (__convState & 16) != 0;");
            foreach (int idx in fastWriteIndices)
            {
                DcModelPlan plan = plans[idx];
                string idxStr = idx.ToString(CultureInfo.InvariantCulture);
                string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                string nsAttr = plan.NamespaceUri.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(plan.NamespaceUri) + "\"";
                bool isModelStruct = plan.Type.TypeKind == TypeKind.Struct;
                bool inScope = polyWriteScopeSet.Contains(idx);
                bool hasDepth = supportIndentation || cyclicWriteIndices.Contains(idx);

                if (polyWriteDerived.TryGetValue(idx, out var derivedList))
                {
                    using (w.If($"type == typeof({full})"))
                    {
                        w.WriteIf("!Options.UseXsiTypeDiscriminator", "return false;");
                        if (modelsUsingDto.Contains(idx))
                            w.WriteIf("!__hasDcDto", "return false;");
                        if (modelsUsingEnums.Contains(idx))
                            w.WriteIf("!__hasDcEnums", "return false;");
                        if (modelsUsingDicts.Contains(idx))
                            w.WriteIf("!__hasDcDicts || Options.WriteIndented", "return false;");
                        w.WriteLine($"if (value is null) {{ sb.Write({Utf8BytesExpr("<" + plan.WireName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttr + " />", supportsUtf8Literals)}); return true; }}");
                        w.WriteIf($"value is not {full} __v", "return false;");
                        EmitDcPolyAllowlistCheck(w, idx, plan, derivedList, plans, "__v", "return false;");
                        w.WriteLine("var __dcScope = new __DcPolyScope();");
                        w.WriteReturn($"__xmlDcWritePoly_{idxStr}(ref sb, __v, {Utf8BytesExpr(plan.WireName, supportsUtf8Literals)}, {Literal(plan.NamespaceUri)}, string.Empty, true, 0, ref __dcScope)");
                    }
                    continue;
                }

                string vArg = DcWriteUsesInParam(plan) ? "in __v" : "__v";
                using (w.If($"type == typeof({full})"))
                {
                    if (inScope)
                        w.WriteIf("!Options.UseXsiTypeDiscriminator", "return false;");
                    if (modelsUsingDto.Contains(idx))
                        w.WriteIf("!__hasDcDto", "return false;");
                    if (modelsUsingEnums.Contains(idx))
                        w.WriteIf("!__hasDcEnums", "return false;");
                    if (modelsUsingDicts.Contains(idx))
                        w.WriteIf("!__hasDcDicts || Options.WriteIndented", "return false;");
                    if (isModelStruct)
                    {
                        w.WriteIf($"value is not {full} __v", "return false;");
                    }
                    else
                    {
                        w.WriteLine($"var __v = value as {full};");
                        w.WriteIf($"__v is null || ((global::System.Object)__v).GetType() != typeof({full})", "return false;");
                    }
                    if (inScope)
                        w.WriteLine("var __dcScope = new __DcPolyScope();");
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<" + plan.WireName + nsAttr + ">", supportsUtf8Literals)});");
                    w.WriteLine("int __bodyC = sb.Length;");
                    w.WriteIf($"!__xmlDcWrite_{idxStr}(ref sb, {vArg}{(hasDepth ? ", 0" : "")}, {Literal(plan.NamespaceUri)}{(inScope ? ", ref __dcScope" : "")})", "return false;");
                    w.WriteLine($"if (sb.Length > __bodyC) sb.Write({Utf8BytesExpr("</" + plan.WireName + ">", supportsUtf8Literals)});");
                    w.WriteLine($"else {{ sb.Length = __bodyC - 1; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    w.WriteReturn("true");
                }
                if (isModelStruct)
                {
                    using (w.If($"type == typeof({full}?)"))
                    {
                        if (inScope)
                            w.WriteIf("!Options.UseXsiTypeDiscriminator", "return false;");
                        if (modelsUsingDto.Contains(idx))
                            w.WriteIf("!__hasDcDto", "return false;");
                        if (modelsUsingEnums.Contains(idx))
                            w.WriteIf("!__hasDcEnums", "return false;");
                        if (modelsUsingDicts.Contains(idx))
                            w.WriteIf("!__hasDcDicts || Options.WriteIndented", "return false;");
                        w.WriteLine($"if (value is null) {{ sb.Write({Utf8BytesExpr("<" + plan.WireName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttr + " />", supportsUtf8Literals)}); return true; }}");
                        w.WriteIf($"value is not {full} __v", "return false;");
                        if (inScope)
                            w.WriteLine("var __dcScope = new __DcPolyScope();");
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + plan.WireName + nsAttr + ">", supportsUtf8Literals)});");
                        w.WriteLine("int __bodyC = sb.Length;");
                        w.WriteIf($"!__xmlDcWrite_{idxStr}(ref sb, {vArg}{(hasDepth ? ", 0" : "")}, {Literal(plan.NamespaceUri)}{(inScope ? ", ref __dcScope" : "")})", "return false;");
                        w.WriteLine($"if (sb.Length > __bodyC) sb.Write({Utf8BytesExpr("</" + plan.WireName + ">", supportsUtf8Literals)});");
                        w.WriteLine($"else {{ sb.Length = __bodyC - 1; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                        w.WriteReturn("true");
                    }
                }
            }
            w.WriteReturn("false");
        }

        using (w.Method("public override bool TrySerialize(global::System.Type type, global::System.Object? value, out byte[]? bytes)"))
        {
            w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
            w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
            using (w.Try())
            {
                w.WriteLine("if (!__xmlDcTrySerializeCore(type, value, ref sb)) { bytes = null; return false; }");
                w.WriteLine("bytes = sb.ToArray();");
                w.WriteReturn("true");
            }
            using (w.Finally())
                w.WriteLine("sb.Dispose();");
        }

        if (canBufferWriter)
        {
            using (w.Method("public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::System.Buffers.IBufferWriter<byte> destination)"))
            {
                w.WriteThrowIfNull("destination");
                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                using (w.Try())
                {
                    w.WriteIf("!__xmlDcTrySerializeCore(type, value, ref sb)", "return false;");
                    w.WriteLine("sb.CopyTo(destination);");
                    w.WriteReturn("true");
                }
                using (w.Finally())
                    w.WriteLine("sb.Dispose();");
            }
        }

        if (canStream)
        {
            using (w.Method("public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::System.IO.Stream destination)"))
            {
                w.WriteThrowIfNull("destination");
                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                using (w.Try())
                {
                    w.WriteIf("!__xmlDcTrySerializeCore(type, value, ref sb)", "return false;");
                    w.WriteLine("destination.Write(sb.WrittenSpan);");
                    w.WriteReturn("true");
                }
                using (w.Finally())
                    w.WriteLine("sb.Dispose();");
            }
        }

        if (canString)
        {
            using (w.Method("public override bool TrySerializeToString(global::System.Type type, global::System.Object? value, out string? xml)"))
            {
                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                using (w.Try())
                {
                    w.WriteLine("if (!__xmlDcTrySerializeCore(type, value, ref sb)) { xml = null; return false; }");
                    w.WriteLine("xml = sb.ToUtf16String();");
                    w.WriteReturn("true");
                }
                using (w.Finally())
                    w.WriteLine("sb.Dispose();");
            }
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
                    if (CanEmitDcPolySmallPipeCheck(coreAssembly, idx, plans, planByType, writeSet, polyWriteDerived, dcEnumPlans, []))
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
                        EmitDcPolySmallPipeHelpers(w, coreAssembly, idx, plans, planByType, writeSet, polyWriteDerived);
                }
            }
            bool anyPipeDto = pipeIndices.Exists(modelsUsingDto.Contains) || polyPipeIndices.Exists(modelsUsingDto.Contains);
            bool anyPipeEnum = pipeIndices.Exists(modelsUsingEnums.Contains) || polyPipeIndices.Exists(modelsUsingEnums.Contains);
            bool anyPipeDict = pipeIndices.Exists(modelsUsingDicts.Contains) || polyPipeIndices.Exists(modelsUsingDicts.Contains);
            string pipeConvCall = "__xmlDcAreConvertersSafe(Options.Converters, " +
                (anyPipeDto ? "out bool __hasDcDto" : "out _") + ", " +
                (anyPipeEnum ? "out bool __hasDcEnums" : "out _") + ", " +
                (anyPipeDict ? "out bool __hasDcDicts" : "out _") + ")";

            using (w.Method("public override bool TrySerializeAsync(global::System.Type type, global::System.Object? value, global::System.IO.Pipelines.PipeWriter destination, global::System.Threading.CancellationToken cancellationToken, out global::System.Threading.Tasks.Task? task)"))
            {
                w.WriteThrowIfNull("destination");
                if (polyPipeIndices.Count > 0)
                    w.WriteLine($"if (value is null || Options.WriteIndented || Options.DefaultBufferSize < 4096 || {writeGuardPrefix}!{pipeConvCall}) {{ task = null; return false; }}");
                else
                    w.WriteLine($"if (value is null || value.GetType() != type || Options.WriteIndented || Options.DefaultBufferSize < 4096 || {writeGuardPrefix}!{pipeConvCall}) {{ task = null; return false; }}");
                bool anyChecked = false;
                foreach (int idx in pipeIndices)
                {
                    DcModelPlan plan = plans[idx];
                    string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    using (anyChecked ? w.ElseIf($"type == typeof({full})") : w.If($"type == typeof({full})"))
                    {
                        anyChecked = true;
                        if (polyPipeIndices.Count > 0)
                            w.WriteLine($"if (value.GetType() != typeof({full})) {{ task = null; return false; }}");
                        if (modelsUsingDto.Contains(idx))
                            w.WriteLine("if (!__hasDcDto) { task = null; return false; }");
                        if (modelsUsingEnums.Contains(idx))
                            w.WriteLine("if (!__hasDcEnums) { task = null; return false; }");
                        if (modelsUsingDicts.Contains(idx))
                            w.WriteLine("if (!__hasDcDicts) { task = null; return false; }");
                        EmitDcPipeSmallBudgetCheck(w, coreAssembly, idx, plan, "((" + full + ")value)");
                        w.WriteLine("if (cancellationToken.IsCancellationRequested) { task = global::System.Threading.Tasks.Task.FromCanceled(cancellationToken); return true; }");
                        using (w.Try())
                        {
                            using (w.If("TrySerialize(type, value, destination)"))
                            {
                                w.WriteLine("task = global::CoreXml.Internal.PipeStreamingHelper.FlushFinalTask(destination, cancellationToken);");
                                w.WriteReturn("true");
                            }
                        }
                        using (w.Catch("global::System.OperationCanceledException __oce"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromCanceled(__oce.CancellationToken.IsCancellationRequested ? __oce.CancellationToken : (cancellationToken.IsCancellationRequested ? cancellationToken : new global::System.Threading.CancellationToken(true)));");
                            w.WriteReturn("true");
                        }
                        using (w.Catch("global::System.Exception __ex"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromException(__ex);");
                            w.WriteReturn("true");
                        }
                    }
                }
                foreach (int idx in polyPipeIndices)
                {
                    DcModelPlan plan = plans[idx];
                    string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    bool isPoly = polyWriteDerived.ContainsKey(idx);
                    using (anyChecked ? w.ElseIf($"type == typeof({full})") : w.If($"type == typeof({full})"))
                    {
                        anyChecked = true;
                        w.WriteLine("if (!Options.UseXsiTypeDiscriminator) { task = null; return false; }");
                        if (modelsUsingDto.Contains(idx))
                            w.WriteLine("if (!__hasDcDto) { task = null; return false; }");
                        if (modelsUsingEnums.Contains(idx))
                            w.WriteLine("if (!__hasDcEnums) { task = null; return false; }");
                        if (modelsUsingDicts.Contains(idx))
                            w.WriteLine("if (!__hasDcDicts) { task = null; return false; }");
                        if (isPoly)
                        {
                            w.WriteLine($"if (value is not {full} __pv) {{ task = null; return false; }}");
                        }
                        else
                        {
                            w.WriteLine($"if (value.GetType() != typeof({full})) {{ task = null; return false; }}");
                            w.WriteLine($"var __pv = ({full})value;");
                        }
                        w.WriteLine("int __rem = 16384;");
                        string callExpr = isPoly
                            ? string.Create(CultureInfo.InvariantCulture, $"__xmlDcIsSmallPipePoly_{idx}(__pv, ref __rem, 0)")
                            : string.Create(CultureInfo.InvariantCulture, $"__xmlDcIsSmallPipeConcrete_{idx}({(DcWriteUsesInParam(plan) ? "in " : "")}__pv, ref __rem, 0)");
                        w.WriteLine($"if (!{callExpr}) {{ task = null; return false; }}");
                        w.WriteLine("if (cancellationToken.IsCancellationRequested) { task = global::System.Threading.Tasks.Task.FromCanceled(cancellationToken); return true; }");
                        using (w.Try())
                        {
                            using (w.If("TrySerialize(type, value, destination)"))
                            {
                                w.WriteLine("task = global::CoreXml.Internal.PipeStreamingHelper.FlushFinalTask(destination, cancellationToken);");
                                w.WriteReturn("true");
                            }
                        }
                        using (w.Catch("global::System.OperationCanceledException __oce"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromCanceled(__oce.CancellationToken.IsCancellationRequested ? __oce.CancellationToken : (cancellationToken.IsCancellationRequested ? cancellationToken : new global::System.Threading.CancellationToken(true)));");
                            w.WriteReturn("true");
                        }
                        using (w.Catch("global::System.Exception __ex"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromException(__ex);");
                            w.WriteReturn("true");
                        }
                    }
                }
                w.WriteLine("task = null;");
                w.WriteReturn("false");
            }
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

    private static void EmitDcPipeSmallBudgetCheck(SourceWriter w, IAssemblySymbol coreAssembly, int modelIdx, DcModelPlan plan, string valueExpr)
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
        w.WriteLine($"var __pv = {valueExpr};");
        for (int m = 0; m < plan.Members.Count; m++)
        {
            DcMemberPlan member = plan.Members[m];
            ITypeSymbol u = UnwrapDcNullable(member.MemberType);
            bool isNullableVal = member.MemberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
            string getExpr = BuildDcMemberGetExpr(modelIdx, m, plan, member, "__pv");
            if (u.SpecialType == SpecialType.System_String)
            {
                w.WriteLine($"if ({getExpr} is {{ Length: > 2048 }}) {{ task = null; return false; }}");
            }
            else if (IsByteArray(u))
            {
                w.WriteLine($"if ({getExpr} is {{ Length: > 2048 }}) {{ task = null; return false; }}");
            }
            else if (u is INamedTypeSymbol namedUri && core.IsUriType(namedUri))
            {
                w.WriteLine($"if ({getExpr} is {{ }} __pu{m} && __pu{m}.OriginalString.Length > 2048) {{ task = null; return false; }}");
            }
            else if (u is INamedTypeSymbol namedHex && core.IsXmlHexBinaryType(namedHex))
            {
                if (isNullableVal)
                    w.WriteLine($"if ({getExpr} is {{ }} __ph{m} && __ph{m}.Bytes.Length > 1024) {{ task = null; return false; }}");
                else
                    w.WriteLine($"if ({getExpr}.Bytes.Length > 1024) {{ task = null; return false; }}");
            }
            else if (u is INamedTypeSymbol namedMem && (core.IsMemoryByteType(namedMem) || core.IsReadOnlyMemoryByteType(namedMem)))
            {
                if (isNullableVal)
                    w.WriteLine($"if ({getExpr} is {{ }} __pm{m} && __pm{m}.Length > 2048) {{ task = null; return false; }}");
                else
                    w.WriteLine($"if ({getExpr}.Length > 2048) {{ task = null; return false; }}");
            }
            else if (u is INamedTypeSymbol namedSeg && core.IsArraySegmentByteType(namedSeg))
            {
                if (isNullableVal)
                    w.WriteLine($"if ({getExpr} is {{ }} __pas{m} && __pas{m}.Count > 2048) {{ task = null; return false; }}");
                else
                    w.WriteLine($"if ({getExpr}.Count > 2048) {{ task = null; return false; }}");
            }
            else if (u is INamedTypeSymbol namedBigInt && core.IsBigIntegerType(namedBigInt))
            {
                if (isNullableVal)
                    w.WriteLine($"if ({getExpr} is {{ }} __pbi{m} && __pbi{m}.GetBitLength() > 12000) {{ task = null; return false; }}");
                else
                    w.WriteLine($"if ({getExpr}.GetBitLength() > 12000) {{ task = null; return false; }}");
            }
            else if (u is INamedTypeSymbol namedTz && core.IsTimeZoneInfoType(namedTz))
            {
                w.WriteLine($"if ({getExpr} is {{ }} __ptz{m} && __ptz{m}.Id.Length > 128) {{ task = null; return false; }}");
            }
            else if (u is INamedTypeSymbol namedCi && core.IsCultureInfoType(namedCi))
            {
                w.WriteLine($"if ({getExpr} is {{ }} __pci{m} && __pci{m}.Name.Length > 128) {{ task = null; return false; }}");
            }
            else if (u is INamedTypeSymbol namedQn && core.IsQualifiedNameType(namedQn))
            {
                w.WriteLine($"if ({getExpr} is {{ }} __pqn{m} && (__pqn{m}.Name.Length > 1024 || __pqn{m}.Namespace.Length > 2048)) {{ task = null; return false; }}");
            }
            else if (TryGetDcCollectionItemType(u, out ITypeSymbol? colItem))
            {
                int limit = IsDcDateTimeOffset(coreAssembly, colItem!) ? 16 : 32;
                if (u is IArrayTypeSymbol)
                {
                    w.WriteLine($"if ({getExpr} is {{ Length: > {limit} }}) {{ task = null; return false; }}");
                }
                else if (u is INamedTypeSymbol colNamed && colNamed.IsGenericType &&
                         string.Equals(colNamed.OriginalDefinition.ToDisplayString(), "System.Collections.Immutable.ImmutableArray<T>", StringComparison.Ordinal))
                {
                    // Must check IsDefault BEFORE accessing .Length (which throws NullReferenceException on default ImmutableArray<T>).
                    if (isNullableVal)
                        w.WriteLine($"if ({getExpr} is {{ }} __pia{m} && (__pia{m}.IsDefault || __pia{m}.Length > {limit})) {{ task = null; return false; }}");
                    else if (member.EmitDefaultValue || member.IsRequired)
                    {
                        w.WriteLine($"var __pia{m} = {getExpr};");
                        w.WriteLine($"if (__pia{m}.IsDefault || __pia{m}.Length > {limit}) {{ task = null; return false; }}");
                    }
                    else
                    {
                        w.WriteLine($"var __pia{m} = {getExpr};");
                        w.WriteLine($"if (!__pia{m}.IsDefault && __pia{m}.Length > {limit}) {{ task = null; return false; }}");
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
                    w.WriteLine($"if ({getExpr} is {{ Count: > {limit} }}) {{ task = null; return false; }}");
                }
                else
                {
                    w.WriteLine($"if ({getExpr} is global::System.Collections.ICollection {{ Count: > {limit} }} or (not null and not global::System.Collections.ICollection)) {{ task = null; return false; }}");
                }
            }
            else if (TryGetDcFastDictionary(u, out _, out _, out ITypeSymbol dValType, out _))
            {
                int limit = IsDcDateTimeOffset(coreAssembly, dValType) ? 16 : 32;
                w.WriteLine($"if ({getExpr} is {{ Count: > {limit} }}) {{ task = null; return false; }}");
            }
        }
    }

    private static void EmitDcWriteModelMethod(
        SourceWriter w,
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

        using (w.Method($"private bool __xmlDcWrite_{modelIdx.ToString(CultureInfo.InvariantCulture)}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {paramPrefix}{full} o{(hasDepth ? ", int depth" : "")}, string parentNs{(inPolyScope ? ", ref __DcPolyScope __dcScope" : "")})"))
        {
            if (isCyclic)
                w.WriteIf("depth >= 64", "throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            if (trackCycle)
                w.WriteLine("__dcScope.PushCycle(o);");
            using (w.ConditionalBlock(trackCycle, "try"))
            {
                if (supportIndentation)
                    w.WriteLine("bool __wrote = false;");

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

                    void EmitOpen()
                    {
                        if (inPolyScope)
                            w.WriteLine($"__xmlDcOpenTag(ref sb, {nameUtf8}, {Literal(childNs)}, {nsAttrUtf8}, parentNs, in __dcScope, out var {dpVar});");
                        else
                            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)}); if ({nsCond}) sb.Write({nsAttrUtf8});");
                    }
                    void EmitClose()
                    {
                        if (inPolyScope)
                            w.WriteLine($"__xmlDcCloseTag(ref sb, {nameUtf8}, {dpVar});");
                        else
                            w.WriteLine($"sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                    }

                    w.WriteLine($"var {local} = {getExpr};");

                    if (IsDcDateTimeOffset(coreAssembly, unwrapped))
                    {
                        if (isNullableVal)
                        {
                            using (w.If($"!{local}.HasValue"))
                            {
                                if (emitDefault)
                                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
                            }
                            using (w.Else())
                            {
                                if (inPolyScope)
                                    w.WriteIf("__dcScope.TryLookupNonEmpty(\"http://schemas.datacontract.org/2004/07/System\") is not null", "return false;");
                                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                EmitOpen();
                                w.WriteLine("sb.WriteByte((byte)'>');");
                                w.WriteLine($"global::CoreXml.Internal.DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, {local}.Value, {childDefaultNsExpr}, {(supportIndentation ? "Options.WriteIndented" : "false")}, Options, {(supportIndentation ? "depth + 1" : "0")});");
                                EmitClose();
                                if (supportIndentation) w.WriteLine("__wrote = true;");
                            }
                        }
                        else
                        {
                            using (w.ConditionalBlock(!emitDefault, $"if ({local} != default(global::System.DateTimeOffset))"))
                            {
                                if (inPolyScope)
                                    w.WriteIf("__dcScope.TryLookupNonEmpty(\"http://schemas.datacontract.org/2004/07/System\") is not null", "return false;");
                                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                EmitOpen();
                                w.WriteLine("sb.WriteByte((byte)'>');");
                                w.WriteLine($"global::CoreXml.Internal.DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, {local}, {childDefaultNsExpr}, {(supportIndentation ? "Options.WriteIndented" : "false")}, Options, {(supportIndentation ? "depth + 1" : "0")});");
                                EmitClose();
                                if (supportIndentation) w.WriteLine("__wrote = true;");
                            }
                        }
                    }
                    else if (unwrapped is INamedTypeSymbol enumSym && dcEnumPlans.TryGetValue(enumSym, out DcFastEnumPlan? enumPlan))
                    {
                        string teVar = "__teE" + m.ToString(CultureInfo.InvariantCulture);
                        if (isNullableVal)
                        {
                            using (w.If($"!{local}.HasValue"))
                            {
                                if (emitDefault)
                                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
                            }
                            using (w.Else())
                            {
                                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                EmitOpen();
                                w.WriteLine($"int {teVar} = sb.Length; sb.WriteByte((byte)'>');");
                                w.WriteLine($"__xmlDcWriteEnum_{enumPlan.EnumIndex}(ref sb, {local}.Value);");
                                using (w.If($"sb.Length > {teVar} + 1"))
                                    EmitClose();
                                using (w.Else())
                                    w.WriteLine($"sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                                if (supportIndentation) w.WriteLine("__wrote = true;");
                            }
                        }
                        else
                        {
                            using (w.ConditionalBlock(!emitDefault, $"if ({NonDefaultCondition(local, enumSym)})"))
                            {
                                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                EmitOpen();
                                w.WriteLine($"int {teVar} = sb.Length; sb.WriteByte((byte)'>');");
                                w.WriteLine($"__xmlDcWriteEnum_{enumPlan.EnumIndex}(ref sb, {local});");
                                using (w.If($"sb.Length > {teVar} + 1"))
                                    EmitClose();
                                using (w.Else())
                                    w.WriteLine($"sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                                if (supportIndentation) w.WriteLine("__wrote = true;");
                            }
                        }
                    }
                    else if (unwrapped is INamedTypeSymbol namedScalar && IsDcFastWriteScalar(coreAssembly, namedScalar, extendedWriteScalars: true))
                    {
                        EmitDcWriteScalarMember(w, coreAssembly, core, member.MemberType, namedScalar, local, xmlName, childNs, nsCond, nsAttrLiteral, isNullableVal, emitDefault, supportIndentation, supportsUtf8Literals, inPolyScope, dpVar);
                    }
                    else if (IsByteArray(unwrapped))
                    {
                        using (w.If($"{local} is null"))
                        {
                            if (emitDefault)
                                EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
                        }
                        using (w.ElseIf($"{local}.Length == 0"))
                        {
                            if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                            EmitOpen();
                            w.WriteLine($"sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                            if (supportIndentation) w.WriteLine("__wrote = true;");
                        }
                        using (w.Else())
                        {
                            if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                            EmitOpen();
                            w.WriteLine("sb.WriteByte((byte)'>');");
                            w.WriteLine($"sb.WriteBase64({local});");
                            EmitClose();
                            if (supportIndentation) w.WriteLine("__wrote = true;");
                        }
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
                            using (w.If($"{local} is null"))
                            {
                                if (emitDefault)
                                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
                            }
                            using (w.Else())
                            {
                                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                w.WriteIf($"!__xmlDcWritePoly_{nestedIdx.ToString(CultureInfo.InvariantCulture)}(ref sb, {local}, {nameUtf8}, {Literal(childNs)}, parentNs, false, {(hasDepth ? "depth + 1" : "1")}, ref __dcScope)", "return false;");
                                if (supportIndentation) w.WriteLine("__wrote = true;");
                            }
                        }
                        else if (nestedIsStruct && !isNullableVal)
                        {
                            string nestedArgPrefix = DcWriteUsesInParam(plans[nestedIdx]) ? "in " : "";
                            if (!member.EmitDefaultValue && member.IsRequired)
                                w.WriteIf($"global::System.Collections.Generic.EqualityComparer<{nestedFqn}>.Default.Equals({local}, default)", "return false;");
                            using (emitDefault
                                ? w.Block()
                                : w.If($"!global::System.Collections.Generic.EqualityComparer<{nestedFqn}>.Default.Equals({local}, default)"))
                            {
                                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                EmitOpen();
                                w.WriteLine("int __te = sb.Length;");
                                w.WriteLine("sb.WriteByte((byte)'>');");
                                w.WriteIf($"!__xmlDcWrite_{nestedIdx.ToString(CultureInfo.InvariantCulture)}(ref sb, {nestedArgPrefix}{local}{nestedDepthArg}, {childDefaultNsExpr}{nestedScopeArg})", "return false;");
                                using (w.If("sb.Length > __te + 1"))
                                    EmitClose();
                                using (w.Else())
                                    w.WriteLine($"sb.Length = __te; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                                if (supportIndentation) w.WriteLine("__wrote = true;");
                            }
                        }
                        else if (nestedIsStruct)
                        {
                            string nestedArgPrefix = DcWriteUsesInParam(plans[nestedIdx]) ? "in " : "";
                            using (w.If($"!{local}.HasValue"))
                            {
                                if (emitDefault)
                                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
                            }
                            using (w.Else())
                            {
                                w.WriteLine($"var {local}v = {local}.Value;");
                                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                EmitOpen();
                                w.WriteLine("int __te = sb.Length;");
                                w.WriteLine("sb.WriteByte((byte)'>');");
                                w.WriteIf($"!__xmlDcWrite_{nestedIdx.ToString(CultureInfo.InvariantCulture)}(ref sb, {nestedArgPrefix}{local}v{nestedDepthArg}, {childDefaultNsExpr}{nestedScopeArg})", "return false;");
                                using (w.If("sb.Length > __te + 1"))
                                    EmitClose();
                                using (w.Else())
                                    w.WriteLine($"sb.Length = __te; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                                if (supportIndentation) w.WriteLine("__wrote = true;");
                            }
                        }
                        else
                        {
                            using (w.If($"{local} is null"))
                            {
                                if (emitDefault)
                                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
                            }
                            using (w.Else())
                            {
                                w.WriteIf($"((global::System.Object){local}).GetType() != typeof({nestedFqn})", "return false;");
                                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                EmitOpen();
                                w.WriteLine("int __te = sb.Length;");
                                w.WriteLine("sb.WriteByte((byte)'>');");
                                w.WriteIf($"!__xmlDcWrite_{nestedIdx.ToString(CultureInfo.InvariantCulture)}(ref sb, {local}{nestedDepthArg}, {childDefaultNsExpr}{nestedScopeArg})", "return false;");
                                using (w.If("sb.Length > __te + 1"))
                                    EmitClose();
                                using (w.Else())
                                    w.WriteLine($"sb.Length = __te; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                                if (supportIndentation) w.WriteLine("__wrote = true;");
                            }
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
                                using (w.If($"!{local}.HasValue"))
                                {
                                    if (emitDefault)
                                        EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
                                }
                                using (w.Else())
                                {
                                    w.WriteLine($"var {immLocal} = {local}.Value;");
                                    w.WriteIf($"{immLocal}.IsDefault", "throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                                    EmitImmutableArrayBody();
                                }
                            }
                            else
                            {
                                using (w.If($"{immLocal}.IsDefault"))
                                {
                                    if (emitDefault)
                                        w.WriteLine("throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                                }
                                using (w.Else())
                                {
                                    EmitImmutableArrayBody();
                                }
                            }

                            void EmitImmutableArrayBody()
                            {
                                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                EmitOpen();
                                w.WriteLine($"if ({immLocal}.Length == 0) {{ sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                                using (w.Else())
                                {
                                    w.WriteLine("sb.WriteByte((byte)'>');");
                                    using (w.For($"int __ii = 0; __ii < {immLocal}.Length; __ii++"))
                                    {
                                        w.WriteLine($"var __it = {immLocal}[__ii];");
                                        if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 2);");
                                        EmitDcWriteCollectionItem(w, coreAssembly, core, itemType!, itemName, itemNs, itemNsAttr, plans, planByType, writeSet, cyclicWriteIndices, polyWriteDerived, polyWriteScopeSet, dcEnumPlans, supportIndentation, hasDepth, inPolyScope, childDefaultNsExpr, supportsUtf8Literals, depthOffset: 2);
                                    }
                                    if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                    EmitClose();
                                }
                                if (supportIndentation) w.WriteLine("__wrote = true;");
                            }
                        }
                        else
                        {
                            using (w.If($"{local} is null"))
                            {
                                if (emitDefault)
                                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
                            }
                            using (w.Else())
                            {
                                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                EmitOpen();
                                w.WriteLine("int __tec = sb.Length;");
                                w.WriteLine("sb.WriteByte((byte)'>');");
                                if (supportIndentation) w.WriteLine("bool __iw = false;");
                                string foreachExpr = isFastCol
                                    ? local
                                    : $"(global::System.Collections.Generic.IEnumerable<{itemType!.ToDisplayString(NullableFullyQualifiedFormat)}>){local}";
                                using (w.ForEach($"var __it in {foreachExpr}"))
                                {
                                    if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 2);");
                                    EmitDcWriteCollectionItem(w, coreAssembly, core, itemType!, itemName, itemNs, itemNsAttr, plans, planByType, writeSet, cyclicWriteIndices, polyWriteDerived, polyWriteScopeSet, dcEnumPlans, supportIndentation, hasDepth, inPolyScope, childDefaultNsExpr, supportsUtf8Literals, depthOffset: 2);
                                    if (supportIndentation) w.WriteLine("__iw = true;");
                                }
                                if (supportIndentation) w.WriteIf("Options.WriteIndented && __iw", "__xmlDcAppendLayout(ref sb, depth + 1);");
                                using (w.If("sb.Length > __tec + 1"))
                                    EmitClose();
                                using (w.Else())
                                    w.WriteLine($"sb.Length = __tec; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                                if (supportIndentation) w.WriteLine("__wrote = true;");
                            }
                        }
                    }
                    else if (TryGetDcFastDictionary(unwrapped, out _, out ITypeSymbol dKeyType, out ITypeSymbol dValType, out string entryName))
                    {
                        bool emitEntryNs = !string.Equals(DcArraysNs, childNs, StringComparison.Ordinal);
                        string entryOpen = emitEntryNs
                            ? "<" + entryName + " xmlns=\"" + EscapeXmlAttribute(DcArraysNs) + "\">"
                            : "<" + entryName + ">";
                        string entryClose = "</" + entryName + ">";
                        using (w.If($"{local} is null"))
                        {
                            if (emitDefault)
                                EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
                        }
                        using (w.Else())
                        {
                            if (inPolyScope)
                                w.WriteIf($"__dcScope.TryLookupNonEmpty({Literal(DcArraysNs)}) is not null", "return false;");
                            if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                            EmitOpen();
                            w.WriteLine("int __ted = sb.Length;");
                            w.WriteLine("sb.WriteByte((byte)'>');");
                            using (w.ForEach($"var __kv in {local}"))
                            {
                                if (inPolyScope)
                                {
                                    w.WriteLine($"sb.Write({Utf8BytesExpr("<" + entryName, supportsUtf8Literals)}); if (!string.Equals({childDefaultNsExpr}, {Literal(DcArraysNs)}, global::System.StringComparison.Ordinal)) sb.Write({Utf8BytesExpr(" xmlns=\"" + EscapeXmlAttribute(DcArraysNs) + "\"", supportsUtf8Literals)}); sb.WriteByte((byte)'>');");
                                }
                                else
                                {
                                    w.WriteLine($"sb.Write({Utf8BytesExpr(entryOpen, supportsUtf8Literals)});");
                                }
                                using (w.Block())
                                {
                                    w.WriteLine("var __it = __kv.Key;");
                                    EmitDcWriteCollectionItem(w, coreAssembly, core, dKeyType, "Key", DcArraysNs, "", plans, planByType, writeSet, cyclicWriteIndices, polyWriteDerived, polyWriteScopeSet, dcEnumPlans, supportIndentation, hasDepth, inPolyScope, Literal(DcArraysNs), supportsUtf8Literals, depthOffset: 3);
                                }
                                using (w.Block())
                                {
                                    w.WriteLine("var __it = __kv.Value;");
                                    EmitDcWriteCollectionItem(w, coreAssembly, core, dValType, "Value", DcArraysNs, "", plans, planByType, writeSet, cyclicWriteIndices, polyWriteDerived, polyWriteScopeSet, dcEnumPlans, supportIndentation, hasDepth, inPolyScope, Literal(DcArraysNs), supportsUtf8Literals, depthOffset: 3);
                                }
                                w.WriteLine($"sb.Write({Utf8BytesExpr(entryClose, supportsUtf8Literals)});");
                            }
                            using (w.If("sb.Length > __ted + 1"))
                                EmitClose();
                            using (w.Else())
                                w.WriteLine($"sb.Length = __ted; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                            if (supportIndentation) w.WriteLine("__wrote = true;");
                        }
                    }
                }

                if (supportIndentation)
                    w.WriteIf("Options.WriteIndented && __wrote", "__xmlDcAppendLayout(ref sb, depth);");
                w.WriteReturn("true");
            }
            if (trackCycle)
            {
                using (w.Finally())
                    w.WriteLine("__dcScope.PopCycle();");
            }
        }
    }

    private static void EmitDcWriteScalarMember(
        SourceWriter w,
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
        void EmitOpen()
        {
            if (inPolyScope)
                w.WriteLine($"__xmlDcOpenTag(ref sb, {nameUtf8}, {Literal(childNs)}, {nsAttrUtf8}, parentNs, in __dcScope, out var {dpVar});");
            else
                w.WriteLine($"sb.Write({Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)}); if ({nsCond}) sb.Write({nsAttrUtf8});");
        }
        void EmitClose()
        {
            if (inPolyScope)
                w.WriteLine($"__xmlDcCloseTag(ref sb, {nameUtf8}, {dpVar});");
            else
                w.WriteLine($"sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
        }

        if (namedScalar.SpecialType == SpecialType.System_String)
        {
            using (w.If($"{local} is null"))
            {
                if (emitDefault)
                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
            }
            using (w.ElseIf($"{local}.Length == 0"))
            {
                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen();
                w.WriteLine($"sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                if (supportIndentation) w.WriteLine("__wrote = true;");
            }
            using (w.Else())
            {
                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen();
                w.WriteLine("sb.WriteByte((byte)'>');");
                w.WriteLine($"__xmlDcAppendEscaped(ref sb, {local});");
                EmitClose();
                if (supportIndentation) w.WriteLine("__wrote = true;");
            }
        }
        else if (core.IsUriType(namedScalar))
        {
            using (w.If($"{local} is null"))
            {
                if (emitDefault)
                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
            }
            using (w.ElseIf($"{local}.OriginalString.Length == 0"))
            {
                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen();
                w.WriteLine($"sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                if (supportIndentation) w.WriteLine("__wrote = true;");
            }
            using (w.Else())
            {
                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen();
                w.WriteLine("sb.WriteByte((byte)'>');");
                w.WriteLine($"__xmlDcAppendEscaped(ref sb, {local}.OriginalString);");
                EmitClose();
                if (supportIndentation) w.WriteLine("__wrote = true;");
            }
        }
        else if (core.IsCultureInfoType(namedScalar) || core.IsTimeZoneInfoType(namedScalar))
        {
            string strProp = core.IsCultureInfoType(namedScalar) ? ".Name" : ".Id";
            using (w.If($"{local} is null"))
            {
                if (emitDefault)
                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
            }
            using (w.ElseIf($"{local}{strProp}.Length == 0"))
            {
                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen();
                w.WriteLine($"sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                if (supportIndentation) w.WriteLine("__wrote = true;");
            }
            using (w.Else())
            {
                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen();
                w.WriteLine("sb.WriteByte((byte)'>');");
                w.WriteLine($"sb.WriteFormat({local});");
                EmitClose();
                if (supportIndentation) w.WriteLine("__wrote = true;");
            }
        }
        else if (core.IsQualifiedNameType(namedScalar))
        {
            string writeMethod = core.IsXmlQualifiedNameType(namedScalar) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
            string openPrefix = Utf8BytesExpr("<" + xmlName, supportsUtf8Literals);
            string nsDeclExpr = "(" + nsCond + " ? " + nsAttrUtf8 + " : global::System.ReadOnlySpan<byte>.Empty)";
            string closeTag = Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals);
            string emptyTag = "(" + nsCond + " ? " + Utf8BytesExpr("<" + xmlName + nsAttrLiteral + " />", supportsUtf8Literals) + " : " + Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals) + ")";
            using (w.If($"{local} is null"))
            {
                if (emitDefault)
                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
            }
            using (w.Else())
            {
                if (inPolyScope)
                    w.WriteIf("__dcScope.HasSyntheticBindings", "return false;");
                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                w.WriteLine($"sb.{writeMethod}({openPrefix}, {nsDeclExpr}, {closeTag}, {emptyTag}, {local}, {Literal(childNs)}, null, Options.XmlEdition);");
                if (supportIndentation) w.WriteLine("__wrote = true;");
            }
        }
        else if (core.IsVersionType(namedScalar) || core.IsIPAddressType(namedScalar) || core.IsIPEndPointType(namedScalar))
        {
            using (w.If($"{local} is null"))
            {
                if (emitDefault)
                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
            }
            using (w.Else())
            {
                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen();
                w.WriteLine("sb.WriteByte((byte)'>');");
                w.WriteLine($"sb.WriteFormat({local});");
                EmitClose();
                if (supportIndentation) w.WriteLine("__wrote = true;");
            }
        }
        else if (core.IsXmlHexBinaryType(namedScalar) || core.IsMemoryByteType(namedScalar) || core.IsReadOnlyMemoryByteType(namedScalar) || core.IsArraySegmentByteType(namedScalar))
        {
            string emptyCond(string expr) => core.IsXmlHexBinaryType(namedScalar) ? expr + ".Bytes.IsEmpty" : core.IsArraySegmentByteType(namedScalar) ? expr + ".Count == 0" : expr + ".IsEmpty";
            void WritePayload(string expr)
            {
                if (core.IsXmlHexBinaryType(namedScalar))
                    w.WriteLine($"sb.WriteHex({expr}.Bytes);");
                else if (core.IsMemoryByteType(namedScalar))
                    w.WriteLine($"sb.WriteBase64((global::System.ReadOnlyMemory<byte>){expr});");
                else
                    w.WriteLine($"sb.WriteBase64({expr});");
            }

            if (isNullableVal)
            {
                string valExpr = local + ".Value";
                using (w.If($"!{local}.HasValue"))
                {
                    if (emitDefault)
                        EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
                }
                using (w.ElseIf(emptyCond(valExpr)))
                {
                    if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitOpen();
                    w.WriteLine($"sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                    if (supportIndentation) w.WriteLine("__wrote = true;");
                }
                using (w.Else())
                {
                    if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                    EmitOpen();
                    w.WriteLine("sb.WriteByte((byte)'>');");
                    WritePayload(valExpr);
                    EmitClose();
                    if (supportIndentation) w.WriteLine("__wrote = true;");
                }
            }
            else
            {
                using (w.ConditionalBlock(!emitDefault, $"if ({NonDefaultCondition(local, namedScalar)})"))
                {
                    using (w.If(emptyCond(local)))
                    {
                        if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                        EmitOpen();
                        w.WriteLine($"sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                    }
                    using (w.Else())
                    {
                        if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                        EmitOpen();
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        WritePayload(local);
                        EmitClose();
                    }
                    if (supportIndentation) w.WriteLine("__wrote = true;");
                }
            }
        }
        else if (isNullableVal)
        {
            using (w.If($"!{local}.HasValue"))
            {
                if (emitDefault)
                    EmitDcNilElement(w, xmlName, childNs, nsCond, nsAttrLiteral, supportIndentation, supportsUtf8Literals, inPolyScope);
            }
            using (w.Else())
            {
                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen();
                w.WriteLine("sb.WriteByte((byte)'>');");
                w.WriteIndented(string.Empty);
                EmitWriteScalarValue(w, coreAssembly, memberType, local, supportsUtf8Literals);
                w.AppendLine();
                EmitClose();
                if (supportIndentation) w.WriteLine("__wrote = true;");
            }
        }
        else
        {
            using (w.ConditionalBlock(!emitDefault, $"if ({NonDefaultCondition(local, namedScalar)})"))
            {
                if (supportIndentation) w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
                EmitOpen();
                w.WriteLine("sb.WriteByte((byte)'>');");
                w.WriteIndented(string.Empty);
                EmitWriteScalarValue(w, coreAssembly, memberType, local, supportsUtf8Literals);
                w.AppendLine();
                EmitClose();
                if (supportIndentation) w.WriteLine("__wrote = true;");
            }
        }
    }

    private static void EmitDcWriteCollectionItem(
        SourceWriter w,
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
        int depthOffset)
    {
        ITypeSymbol itemUnwrapped = UnwrapDcNullable(itemType);
        bool itemNullableVal = itemType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        string nilTag = "<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />";
        string emptyTag = "<" + itemName + itemNsAttr + " />";
        string closeTag = "</" + itemName + ">";
        string itemNameUtf8 = Utf8BytesExpr(itemName, supportsUtf8Literals);
        string itemNsAttrFullUtf8 = Utf8BytesExpr(" xmlns=\"" + EscapeXmlAttribute(itemNs) + "\"", supportsUtf8Literals);
        string itemDefaultNsExpr = inPolyScope ? "(__idp is not null ? " + parentNsExpr + " : " + Literal(itemNs) + ")" : Literal(itemNs);
        string depthExpr = callerHasDepth ? "depth + " + depthOffset.ToString(CultureInfo.InvariantCulture) : depthOffset.ToString(CultureInfo.InvariantCulture);

        void EmitItemNil()
        {
            if (inPolyScope)
                w.WriteLine($"__xmlDcNilTag(ref sb, {itemNameUtf8}, {Literal(itemNs)}, {itemNsAttrFullUtf8}, {parentNsExpr}, in __dcScope);");
            else
                w.WriteLine($"sb.Write({Utf8BytesExpr(nilTag, supportsUtf8Literals)});");
        }
        void EmitItemEmpty()
        {
            if (inPolyScope)
                w.WriteLine($"{{ __xmlDcOpenTag(ref sb, {itemNameUtf8}, {Literal(itemNs)}, {itemNsAttrFullUtf8}, {parentNsExpr}, in __dcScope, out _); sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
            else
                w.WriteLine($"sb.Write({Utf8BytesExpr(emptyTag, supportsUtf8Literals)});");
        }
        void EmitItemOpen()
        {
            if (inPolyScope)
                w.WriteLine($"__xmlDcOpenTag(ref sb, {itemNameUtf8}, {Literal(itemNs)}, {itemNsAttrFullUtf8}, {parentNsExpr}, in __dcScope, out var __idp);");
            else
                w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName + itemNsAttr, supportsUtf8Literals)});");
        }
        void EmitItemClose()
        {
            if (inPolyScope)
                w.WriteLine($"__xmlDcCloseTag(ref sb, {itemNameUtf8}, __idp);");
            else
                w.WriteLine($"sb.Write({Utf8BytesExpr(closeTag, supportsUtf8Literals)});");
        }

        if (IsDcDateTimeOffset(coreAssembly, itemUnwrapped))
        {
            if (itemNullableVal)
            {
                using (w.If("!__it.HasValue"))
                    EmitItemNil();
                using (w.Else())
                {
                    if (inPolyScope) w.WriteIf("__dcScope.TryLookupNonEmpty(\"http://schemas.datacontract.org/2004/07/System\") is not null", "return false;");
                    EmitItemOpen();
                    w.WriteLine("sb.WriteByte((byte)'>');");
                    w.WriteLine($"global::CoreXml.Internal.DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, __it.Value, {itemDefaultNsExpr}, {(supportIndentation ? "Options.WriteIndented" : "false")}, Options, {(supportIndentation ? "depth + 2" : "0")});");
                    EmitItemClose();
                }
            }
            else
            {
                using (w.Block())
                {
                    if (inPolyScope) w.WriteIf("__dcScope.TryLookupNonEmpty(\"http://schemas.datacontract.org/2004/07/System\") is not null", "return false;");
                    EmitItemOpen();
                    w.WriteLine("sb.WriteByte((byte)'>');");
                    w.WriteLine($"global::CoreXml.Internal.DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, __it, {itemDefaultNsExpr}, {(supportIndentation ? "Options.WriteIndented" : "false")}, Options, {(supportIndentation ? "depth + 2" : "0")});");
                    EmitItemClose();
                }
            }
        }
        else if (itemUnwrapped is INamedTypeSymbol itemEnum && dcEnumPlans.TryGetValue(itemEnum, out DcFastEnumPlan? itemEnumPlan))
        {
            if (itemNullableVal)
            {
                using (w.If("!__it.HasValue"))
                    EmitItemNil();
                using (w.Else())
                {
                    EmitItemOpen();
                    w.WriteLine($"int __tei = sb.Length; sb.WriteByte((byte)'>'); __xmlDcWriteEnum_{itemEnumPlan.EnumIndex}(ref sb, __it.Value);");
                    using (w.If("sb.Length > __tei + 1"))
                        EmitItemClose();
                    using (w.Else())
                        w.WriteLine($"sb.Length = __tei; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                }
            }
            else
            {
                using (w.Block())
                {
                    EmitItemOpen();
                    w.WriteLine($"int __tei = sb.Length; sb.WriteByte((byte)'>'); __xmlDcWriteEnum_{itemEnumPlan.EnumIndex}(ref sb, __it);");
                    using (w.If("sb.Length > __tei + 1"))
                        EmitItemClose();
                    using (w.Else())
                        w.WriteLine($"sb.Length = __tei; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                }
            }
        }
        else if (itemUnwrapped is INamedTypeSymbol itemScalar && IsDcFastWriteScalar(coreAssembly, itemScalar, extendedWriteScalars: true))
        {
            if (itemScalar.SpecialType == SpecialType.System_String)
            {
                using (w.If("__it is null")) EmitItemNil();
                using (w.ElseIf("__it.Length == 0")) EmitItemEmpty();
                using (w.Else()) { EmitItemOpen(); w.WriteLine("sb.WriteByte((byte)'>'); __xmlDcAppendEscaped(ref sb, __it);"); EmitItemClose(); }
            }
            else if (core.IsUriType(itemScalar))
            {
                using (w.If("__it is null")) EmitItemNil();
                using (w.ElseIf("__it.OriginalString.Length == 0")) EmitItemEmpty();
                using (w.Else()) { EmitItemOpen(); w.WriteLine("sb.WriteByte((byte)'>'); __xmlDcAppendEscaped(ref sb, __it.OriginalString);"); EmitItemClose(); }
            }
            else if (core.IsCultureInfoType(itemScalar) || core.IsTimeZoneInfoType(itemScalar))
            {
                string strProp = core.IsCultureInfoType(itemScalar) ? ".Name" : ".Id";
                using (w.If("__it is null")) EmitItemNil();
                using (w.ElseIf($"__it{strProp}.Length == 0")) EmitItemEmpty();
                using (w.Else()) { EmitItemOpen(); w.WriteLine("sb.WriteByte((byte)'>'); sb.WriteFormat(__it);"); EmitItemClose(); }
            }
            else if (core.IsQualifiedNameType(itemScalar))
            {
                string writeMethod = core.IsXmlQualifiedNameType(itemScalar) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
                string nsDeclExpr = itemNsAttr.Length == 0 ? "global::System.ReadOnlySpan<byte>.Empty" : Utf8BytesExpr(itemNsAttr, supportsUtf8Literals);
                using (w.If("__it is null")) EmitItemNil();
                using (w.Else())
                {
                    if (inPolyScope) w.WriteIf("__dcScope.HasSyntheticBindings", "return false;");
                    w.WriteLine($"sb.{writeMethod}({Utf8BytesExpr("<" + itemName, supportsUtf8Literals)}, {nsDeclExpr}, {Utf8BytesExpr(closeTag, supportsUtf8Literals)}, {Utf8BytesExpr(emptyTag, supportsUtf8Literals)}, __it, {Literal(itemNs)}, null, Options.XmlEdition);");
                }
            }
            else if (core.IsVersionType(itemScalar) || core.IsIPAddressType(itemScalar) || core.IsIPEndPointType(itemScalar))
            {
                using (w.If("__it is null")) EmitItemNil();
                using (w.Else()) { EmitItemOpen(); w.WriteLine("sb.WriteByte((byte)'>'); sb.WriteFormat(__it);"); EmitItemClose(); }
            }
            else if (core.IsArraySegmentByteType(itemScalar))
            {
                if (itemNullableVal)
                {
                    using (w.If("!__it.HasValue")) EmitItemNil();
                    using (w.ElseIf("__it.Value.Count == 0")) EmitItemEmpty();
                    using (w.Else()) { EmitItemOpen(); w.WriteLine("sb.WriteByte((byte)'>'); sb.WriteBase64(__it.Value);"); EmitItemClose(); }
                }
                else
                {
                    using (w.If("__it.Count == 0")) EmitItemEmpty();
                    using (w.Else()) { EmitItemOpen(); w.WriteLine("sb.WriteByte((byte)'>'); sb.WriteBase64(__it);"); EmitItemClose(); }
                }
            }
            else if (core.IsXmlHexBinaryType(itemScalar))
            {
                if (itemNullableVal)
                {
                    using (w.If("!__it.HasValue")) EmitItemNil();
                    using (w.ElseIf("__it.Value.Bytes.IsEmpty")) EmitItemEmpty();
                    using (w.Else()) { EmitItemOpen(); w.WriteLine("sb.WriteByte((byte)'>'); sb.WriteHex(__it.Value.Bytes);"); EmitItemClose(); }
                }
                else
                {
                    using (w.If("__it.Bytes.IsEmpty")) EmitItemEmpty();
                    using (w.Else()) { EmitItemOpen(); w.WriteLine("sb.WriteByte((byte)'>'); sb.WriteHex(__it.Bytes);"); EmitItemClose(); }
                }
            }
            else if (core.IsMemoryByteType(itemScalar) || core.IsReadOnlyMemoryByteType(itemScalar))
            {
                string castPrefix = core.IsMemoryByteType(itemScalar) ? "(global::System.ReadOnlyMemory<byte>)" : "";
                if (itemNullableVal)
                {
                    using (w.If("!__it.HasValue")) EmitItemNil();
                    using (w.ElseIf("__it.Value.IsEmpty")) EmitItemEmpty();
                    using (w.Else()) { EmitItemOpen(); w.WriteLine($"sb.WriteByte((byte)'>'); sb.WriteBase64({castPrefix}__it.Value);"); EmitItemClose(); }
                }
                else
                {
                    using (w.If("__it.IsEmpty")) EmitItemEmpty();
                    using (w.Else()) { EmitItemOpen(); w.WriteLine($"sb.WriteByte((byte)'>'); sb.WriteBase64({castPrefix}__it);"); EmitItemClose(); }
                }
            }
            else if (itemNullableVal)
            {
                using (w.If("!__it.HasValue")) EmitItemNil();
                using (w.Else())
                {
                    EmitItemOpen();
                    w.WriteIndented("sb.WriteByte((byte)'>'); ");
                    EmitWriteScalarValue(w, coreAssembly, itemType, "__it", supportsUtf8Literals);
                    w.AppendLine();
                    EmitItemClose();
                }
            }
            else
            {
                using (w.Block())
                {
                    EmitItemOpen();
                    w.WriteIndented("sb.WriteByte((byte)'>'); ");
                    EmitWriteScalarValue(w, coreAssembly, itemType, "__it", supportsUtf8Literals);
                    w.AppendLine();
                    EmitItemClose();
                }
            }
        }
        else if (IsByteArray(itemUnwrapped))
        {
            using (w.If("__it is null")) EmitItemNil();
            using (w.ElseIf("__it.Length == 0")) EmitItemEmpty();
            using (w.Else()) { EmitItemOpen(); w.WriteLine("sb.WriteByte((byte)'>'); sb.WriteBase64(__it);"); EmitItemClose(); }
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
                using (w.If("__it is null")) EmitItemNil();
                using (w.Else())
                    w.WriteIf($"!__xmlDcWritePoly_{itemNestedIdx.ToString(CultureInfo.InvariantCulture)}(ref sb, __it, {itemNameUtf8}, {Literal(itemNs)}, {parentNsExpr}, false, {depthExpr}, ref __dcScope)", "return false;");
            }
            else if (itemIsStruct && !itemNullableVal)
            {
                string itemArgPrefix = DcWriteUsesInParam(plans[itemNestedIdx]) ? "in " : "";
                using (w.Block())
                {
                    EmitItemOpen();
                    w.WriteLine("int __tei = sb.Length;");
                    w.WriteLine("sb.WriteByte((byte)'>');");
                    w.WriteIf($"!__xmlDcWrite_{itemNestedIdx.ToString(CultureInfo.InvariantCulture)}(ref sb, {itemArgPrefix}__it{itemDepthArg}, {itemDefaultNsExpr}{itemScopeArg})", "return false;");
                    using (w.If("sb.Length > __tei + 1"))
                        EmitItemClose();
                    using (w.Else())
                        w.WriteLine($"sb.Length = __tei; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                }
            }
            else if (itemIsStruct)
            {
                string itemArgPrefix = DcWriteUsesInParam(plans[itemNestedIdx]) ? "in " : "";
                using (w.If("!__it.HasValue")) EmitItemNil();
                using (w.Else())
                {
                    w.WriteLine("var __itv = __it.Value;");
                    EmitItemOpen();
                    w.WriteLine("int __tei = sb.Length;");
                    w.WriteLine("sb.WriteByte((byte)'>');");
                    w.WriteIf($"!__xmlDcWrite_{itemNestedIdx.ToString(CultureInfo.InvariantCulture)}(ref sb, {itemArgPrefix}__itv{itemDepthArg}, {itemDefaultNsExpr}{itemScopeArg})", "return false;");
                    using (w.If("sb.Length > __tei + 1"))
                        EmitItemClose();
                    using (w.Else())
                        w.WriteLine($"sb.Length = __tei; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                }
            }
            else
            {
                using (w.If("__it is null")) EmitItemNil();
                using (w.Else())
                {
                    w.WriteIf($"((global::System.Object)__it).GetType() != typeof({itemFqn})", "return false;");
                    EmitItemOpen();
                    w.WriteLine("int __tei = sb.Length;");
                    w.WriteLine("sb.WriteByte((byte)'>');");
                    w.WriteIf($"!__xmlDcWrite_{itemNestedIdx.ToString(CultureInfo.InvariantCulture)}(ref sb, __it{itemDepthArg}, {itemDefaultNsExpr}{itemScopeArg})", "return false;");
                    using (w.If("sb.Length > __tei + 1"))
                        EmitItemClose();
                    using (w.Else())
                        w.WriteLine($"sb.Length = __tei; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                }
            }
        }
    }

    private static void EmitDcNilElement(SourceWriter w, string xmlName, string childNs, string nsCond, string nsAttrLiteral, bool supportIndentation, bool supportsUtf8Literals, bool inPolyScope = false)
    {
        if (supportIndentation)
            w.WriteIf("Options.WriteIndented", "__xmlDcAppendLayout(ref sb, depth + 1);");
        if (inPolyScope)
        {
            w.WriteLine($"__xmlDcNilTag(ref sb, {Utf8BytesExpr(xmlName, supportsUtf8Literals)}, {Literal(childNs)}, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)}, parentNs, in __dcScope);");
        }
        else
        {
            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + xmlName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)}); if ({nsCond}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)}); sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
        }
        if (supportIndentation)
            w.WriteLine("__wrote = true;");
    }

    private static void EmitDcFastReadSection(
        SourceWriter w,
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
                EmitDcPendingType(w, idx, plans[idx], planByType, readSet, structModels, concreteHasBuffers, polyHasBuffers, structCollectionItems, polyReadDerived, canPendingBuffer);
                EmitDcReadMethod(w, coreAssembly, idx, plans, planByType, readSet, structModels, concreteHasBuffers, polyHasBuffers, polyReadDerived, dcEnumPlans, supportsUtf8Literals, canSkipElement, canConsumeNilBody, canFastScalars, canPendingBuffer, canHasOtherAttrs);
                EmitDcMaterializeMethod(w, idx, plans, planByType, readSet, structModels, polyReadDerived, canPendingBuffer);
            }
            if (polyReadDerived.TryGetValue(idx, out var derivedList))
            {
                EmitDcPolyPendingType(w, idx, plans, derivedList, structModels, concreteHasBuffers, polyHasBuffers);
                EmitDcPolyReadMethod(w, idx, plans, derivedList, structModels, concreteHasBuffers, supportsUtf8Literals);
                EmitDcPolyMaterializeMethod(w, idx, plans, derivedList, structModels);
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
            string idxStr = idx.ToString(CultureInfo.InvariantCulture);
            bool isPolyRoot = polyReadDerived.ContainsKey(idx);
            if (polyReadScopeSet.Contains(idx))
                w.WriteIf("!Options.UseXsiTypeDiscriminator", failStmt);

            if (isPolyRoot)
            {
                bool needsPolyDispose = polyHasBuffers.Contains(idx);
                w.WriteLine("var r = new global::CoreXml.Internal.FastXmlReader(xml);");
                w.WriteLine("var __root = r.SkipRootOpenTag();");
                string rootNsCond = plan.NamespaceUri.Length == 0
                    ? "__rootNs != null"
                    : "!string.Equals(__rootNs, " + Literal(plan.NamespaceUri) + ", global::System.StringComparison.Ordinal)";
                w.WriteIf($"!r.TryResolveElementTag(__root, out var __rootLocal, out var __rootNs) || !{TagEqualsExpr("__rootLocal", plan.WireName, supportsUtf8Literals)} || r.StructuralError || {rootNsCond}", failStmt);
                using (w.If("r.IsNilElement()"))
                {
                    w.WriteIf($"r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null) || {(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing")} || !r.AtDocumentEnd()", failStmt);
                    w.WriteLine("value = null; return true;");
                }
                w.WriteLine($"var __p = __xmlDcReadPoly_{idx}(ref r, 1);");
                w.WriteIf("__p is null", failStmt);
                if (needsPolyDispose)
                {
                    using (w.Try())
                    {
                        w.WriteIf("!r.AtDocumentEnd()", failStmt);
                        w.WriteLine($"value = __xmlDcMatPoly_{idx}(__p);");
                        w.WriteReturn("true");
                    }
                    using (w.Finally())
                        w.WriteLine("__p.Dispose();");
                }
                else
                {
                    w.WriteIf("!r.AtDocumentEnd()", failStmt);
                    w.WriteLine($"value = __xmlDcMatPoly_{idx}(__p);");
                    w.WriteReturn("true");
                }
                return;
            }

            bool isStructPending = structModels.Contains(idx);
            bool needsDispose = concreteHasBuffers.Contains(idx);
            bool hasRequired = plan.Members.Exists(m => m.IsRequired);

            if (isNullableRoot)
            {
                string nsAttr = plan.NamespaceUri.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(plan.NamespaceUri) + "\"";
                w.WriteLine($"if (global::System.MemoryExtensions.SequenceEqual<byte>(xml, {Utf8BytesExpr("<" + plan.WireName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttr + " />", supportsUtf8Literals)})) {{ value = null; return true; }}");
            }
            w.WriteLine("var r = new global::CoreXml.Internal.FastXmlReader(xml);");
            w.WriteLine("var __root = r.SkipRootOpenTag();");
            string rootNsFail = plan.NamespaceUri.Length == 0
                ? "__rootNs != null"
                : "!string.Equals(__rootNs, " + Literal(plan.NamespaceUri) + ", global::System.StringComparison.Ordinal)";
            w.WriteIf($"!r.TryResolveElementTag(__root, out var __rootLocal, out var __rootNs) || !{TagEqualsExpr("__rootLocal", plan.WireName, supportsUtf8Literals)} || r.StructuralError || {rootNsFail}", failStmt);

            if (isNullableRoot)
            {
                using (w.If("r.IsNilElement()"))
                {
                    if (canHasOtherAttrs)
                        w.WriteIf($"r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null) || {(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing")} || !r.AtDocumentEnd()", failStmt);
                    else
                        w.WriteIf($"Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null || Options.ReferenceHandler is not null || {(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing")} || !r.AtDocumentEnd()", failStmt);
                    w.WriteLine("value = null; return true;");
                }
            }
            else
            {
                w.WriteIf("r.IsNilElement()", failStmt);
            }
            w.WriteIf("r.HasAttributes", failStmt);

            if (!hasRequired)
            {
                w.WriteLine($"if (r.IsSelfClosing) {{ if (!r.AtDocumentEnd()) {failStmt} value = {BuildDcCreateInstanceExpr(idx, plan)}; return true; }}");
            }
            else
            {
                w.WriteIf("r.IsSelfClosing", failStmt);
            }

            if (isStructPending)
            {
                if (needsDispose)
                {
                    w.WriteLine($"__xmlDcPending_{idx} __p = default;");
                    using (w.Try())
                    {
                        w.WriteIf($"!__xmlDcRead_{idxStr}(ref r, out __p, 1)", failStmt);
                        w.WriteIf("!r.AtDocumentEnd()", failStmt);
                        w.WriteLine($"value = __xmlDcMat_{idx}(in __p);");
                        w.WriteReturn("true");
                    }
                    using (w.Finally())
                        w.WriteLine("__p.Dispose();");
                }
                else
                {
                    w.WriteIf($"!__xmlDcRead_{idxStr}(ref r, out var __p, 1)", failStmt);
                    w.WriteIf("!r.AtDocumentEnd()", failStmt);
                    w.WriteLine($"value = __xmlDcMat_{idx}(in __p);");
                    w.WriteReturn("true");
                }
            }
            else
            {
                w.WriteLine($"var __p = __xmlDcRead_{idx}(ref r, 1);");
                w.WriteIf("__p is null", failStmt);
                if (needsDispose)
                {
                    using (w.Try())
                    {
                        w.WriteIf("!r.AtDocumentEnd()", failStmt);
                        w.WriteLine($"value = __xmlDcMat_{idx}(__p);");
                        w.WriteReturn("true");
                    }
                    using (w.Finally())
                        w.WriteLine("__p.Dispose();");
                }
                else
                {
                    w.WriteIf("!r.AtDocumentEnd()", failStmt);
                    w.WriteLine($"value = __xmlDcMat_{idx}(__p);");
                    w.WriteReturn("true");
                }
            }
        }

        int nonStructDcReadCount = 0;
        foreach (int idx in fastReadIndices)
            if (plans[idx].Type.TypeKind != TypeKind.Struct) nonStructDcReadCount++;
        bool hasMultipleDcReadEntries = fastReadIndices.Count > 1;
        bool extractDcPerModelFrames = nonStructDcReadCount > 1;

        string dcReadGuardTrimmed = dcReadGuardPrefix.EndsWith(" || ", StringComparison.Ordinal)
            ? dcReadGuardPrefix[..^4]
            : dcReadGuardPrefix;

        foreach (int idx in fastReadIndices)
        {
            DcModelPlan plan = plans[idx];
            if (plan.Type.TypeKind != TypeKind.Struct) continue;
            string idxStr = idx.ToString(CultureInfo.InvariantCulture);
            string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

            if (hasMultipleDcReadEntries)
                w.WriteAttribute("global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)");
            using (w.Method($"private bool __xmlDcTryDeserializeTyped_{idxStr}(global::System.ReadOnlySpan<byte> xml, out {full} value)"))
            {
                w.WriteLine($"if ({dcReadGuardTrimmed}) {{ value = default; return false; }}");
                w.WriteLine("int __convState = global::System.Threading.Volatile.Read(ref __xmlDcConvCache);");
                w.WriteLine("if (__convState == 0) __convState = __xmlDcResolveConvCache();");
                w.WriteLine("if ((__convState & 2) == 0) { value = default; return false; }");
                if (modelsUsingDto.Contains(idx))
                    w.WriteLine("if ((__convState & 4) == 0) { value = default; return false; }");
                if (modelsUsingEnums.Contains(idx))
                    w.WriteLine("if ((__convState & 8) == 0) { value = default; return false; }");
                if (modelsUsingDicts.Contains(idx))
                    w.WriteLine("if ((__convState & 16) == 0) { value = default; return false; }");
                EmitDcRootReadBody(idx, isNullableRoot: false, "{ value = default; return false; }");
            }

            if (hasMultipleDcReadEntries)
                w.WriteAttribute("global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)");
            using (w.Method($"private bool __xmlDcTryDeserializeTypedNull_{idxStr}(global::System.ReadOnlySpan<byte> xml, out {full}? value)"))
            {
                w.WriteLine($"if ({dcReadGuardTrimmed}) {{ value = null; return false; }}");
                w.WriteLine("int __convState = global::System.Threading.Volatile.Read(ref __xmlDcConvCache);");
                w.WriteLine("if (__convState == 0) __convState = __xmlDcResolveConvCache();");
                w.WriteLine("if ((__convState & 2) == 0) { value = null; return false; }");
                if (modelsUsingDto.Contains(idx))
                    w.WriteLine("if ((__convState & 4) == 0) { value = null; return false; }");
                if (modelsUsingEnums.Contains(idx))
                    w.WriteLine("if ((__convState & 8) == 0) { value = null; return false; }");
                if (modelsUsingDicts.Contains(idx))
                    w.WriteLine("if ((__convState & 16) == 0) { value = null; return false; }");
                EmitDcRootReadBody(idx, isNullableRoot: true, "{ value = null; return false; }");
            }
        }

        if (extractDcPerModelFrames)
        {
            foreach (int idx in fastReadIndices)
            {
                DcModelPlan plan = plans[idx];
                if (plan.Type.TypeKind == TypeKind.Struct) continue;
                string idxStr = idx.ToString(CultureInfo.InvariantCulture);
                w.WriteAttribute("global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)");
                using (w.Method($"private bool __xmlDcTryDeserializeModel_{idxStr}(global::System.ReadOnlySpan<byte> xml, out object? value)"))
                    EmitDcRootReadBody(idx, isNullableRoot: false, "{ value = null; return false; }");
            }
        }

        if (CanEmitSupportsFastDeserialize(coreAssembly))
            w.WriteLine("protected override bool SupportsFastDeserialize() => true;");

        bool anyReadDto = fastReadIndices.Exists(i => plans[i].Type.TypeKind != TypeKind.Struct && modelsUsingDto.Contains(i));
        bool anyReadEnum = fastReadIndices.Exists(i => plans[i].Type.TypeKind != TypeKind.Struct && modelsUsingEnums.Contains(i));
        bool anyReadDict = fastReadIndices.Exists(i => plans[i].Type.TypeKind != TypeKind.Struct && modelsUsingDicts.Contains(i));

        using (w.Method("public override bool TryDeserialize(global::System.Type type, global::System.ReadOnlySpan<byte> xml, out object? value)"))
        {
            w.WriteLine($"if ({dcReadGuardTrimmed}) {{ value = null; return false; }}");
            w.WriteLine("int __convState = global::System.Threading.Volatile.Read(ref __xmlDcConvCache);");
            w.WriteLine("if (__convState == 0) __convState = __xmlDcResolveConvCache();");
            w.WriteLine("if ((__convState & 2) == 0) { value = null; return false; }");
            if (anyReadDto)
                w.WriteLine("bool __hasDcDto = (__convState & 4) != 0;");
            if (anyReadEnum)
                w.WriteLine("bool __hasDcEnums = (__convState & 8) != 0;");
            if (anyReadDict)
                w.WriteLine("bool __hasDcDicts = (__convState & 16) != 0;");

            foreach (int idx in fastReadIndices)
            {
                DcModelPlan plan = plans[idx];
                string full = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (plan.Type.TypeKind == TypeKind.Struct)
                {
                    w.WriteLine($"if (type == typeof({full})) {{ if (__xmlDcTryDeserializeTyped_{idx}(xml, out var __tv)) {{ value = __tv; return true; }} value = null; return false; }}");
                    w.WriteLine($"if (type == typeof({full}?)) {{ if (__xmlDcTryDeserializeTypedNull_{idx}(xml, out var __tv)) {{ value = __tv; return true; }} value = null; return false; }}");
                    continue;
                }
                using (w.If($"type == typeof({full})"))
                {
                    if (modelsUsingDto.Contains(idx))
                        w.WriteLine("if (!__hasDcDto) { value = null; return false; }");
                    if (modelsUsingEnums.Contains(idx))
                        w.WriteLine("if (!__hasDcEnums) { value = null; return false; }");
                    if (modelsUsingDicts.Contains(idx))
                        w.WriteLine("if (!__hasDcDicts) { value = null; return false; }");
                    if (extractDcPerModelFrames)
                        w.WriteLine($"return __xmlDcTryDeserializeModel_{idx.ToString(CultureInfo.InvariantCulture)}(xml, out value);");
                    else
                        EmitDcRootReadBody(idx, isNullableRoot: false, "{ value = null; return false; }");
                }
            }

            w.WriteLine("value = null;");
            w.WriteReturn("false");
        }
    }

    private static void EmitDcPolyPendingType(
        SourceWriter w,
        int baseIdx,
        List<DcModelPlan> plans,
        List<(string Disc, int Idx)> derivedList,
        HashSet<int> structModels,
        HashSet<int> concreteHasBuffers,
        HashSet<int> polyHasBuffers)
    {
        bool hasConcreteBase = !IsAbstractOrInterface(plans[baseIdx].Type);
        using (w.TypeDeclaration($"private sealed class __xmlDcPolyPending_{baseIdx.ToString(CultureInfo.InvariantCulture)}"))
        {
            w.WriteLine("public int Kind;");
            if (hasConcreteBase)
            {
                w.WriteLine($"public __xmlDcPending_{baseIdx}{(structModels.Contains(baseIdx) ? " P0;" : "? P0;")}");
            }
            for (int i = 0; i < derivedList.Count; i++)
            {
                int dIdx = derivedList[i].Idx;
                w.WriteLine($"public __xmlDcPending_{dIdx}{(structModels.Contains(dIdx) ? " P" : "? P")}{i + 1};");
            }
            if (polyHasBuffers.Contains(baseIdx))
            {
                using (w.Method("public void Dispose()"))
                {
                    using (w.Switch("Kind"))
                    {
                        if (hasConcreteBase && concreteHasBuffers.Contains(baseIdx))
                        {
                            w.WriteLine(structModels.Contains(baseIdx)
                                ? "case 0: P0.Dispose(); break;"
                                : "case 0: P0?.Dispose(); break;");
                        }
                        for (int i = 0; i < derivedList.Count; i++)
                        {
                            int dIdx = derivedList[i].Idx;
                            if (!concreteHasBuffers.Contains(dIdx)) continue;
                            int slot = i + 1;
                            w.WriteLine($"case {slot}: P{slot}{(structModels.Contains(dIdx) ? ".Dispose(); break;" : "?.Dispose(); break;")}");
                        }
                    }
                }
            }
        }
    }

    private static void EmitDcPolyReadMethod(
        SourceWriter w,
        int baseIdx,
        List<DcModelPlan> plans,
        List<(string Disc, int Idx)> derivedList,
        HashSet<int> structModels,
        HashSet<int> concreteHasBuffers,
        bool supportsUtf8Literals)
    {
        DcModelPlan basePlan = plans[baseIdx];
        bool hasConcreteBase = !IsAbstractOrInterface(basePlan.Type);
        string baseIdxStr = baseIdx.ToString(CultureInfo.InvariantCulture);
        string polyPending = string.Create(CultureInfo.InvariantCulture, $"__xmlDcPolyPending_{baseIdx}");

        using (w.Method($"private static {polyPending}? __xmlDcReadPoly_{baseIdxStr}(ref global::CoreXml.Internal.FastXmlReader r, int __depth)"))
        {
            w.WriteIf("__depth >= 64 || r.StructuralError", "return null;");
            w.WriteIf("!r.TryReadXsiTypeDiscriminator(out bool __found, out string? __loc, out string? __ns)", "return null;");
            w.WriteLine("int __kind = -1;");
            using (w.If("!__found"))
            {
                w.WriteLine(hasConcreteBase ? "__kind = 0;" : "return null;");
            }
            using (w.Else())
            {
                w.WriteLine("string __elemNs = r.CurrentElementNamespaceUri() ?? string.Empty;");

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

                using (w.Switch("__loc"))
                {
                    for (int g = 0; g < orderedDiscs.Count; g++)
                    {
                        string disc = orderedDiscs[g];
                        using (w.Case(Literal(disc)))
                        {
                            var entries = grouped[disc];
                            for (int e = 0; e < entries.Count; e++)
                            {
                                int slot = entries[e].Slot;
                                string dNs = plans[entries[e].Idx].NamespaceUri;
                                string cond = dNs.Length == 0
                                    ? "true"
                                    : "(__ns is null || string.Equals(__ns, " + Literal(dNs) + ", global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal))";
                                w.WriteLine($"{(e == 0 ? "if (" : "else if (")}{cond}) __kind = {slot};");
                            }
                            w.WriteLine("break;");
                        }
                    }
                }

                if (hasConcreteBase)
                {
                    string bNs = basePlan.NamespaceUri;
                    string bNsCond = bNs.Length == 0
                        ? ""
                        : " && (__ns is null || string.Equals(__ns, " + Literal(bNs) + ", global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal))";
                    w.WriteLine($"if (__kind < 0 && string.Equals(__loc, {Literal(basePlan.WireName)}, global::System.StringComparison.Ordinal){bNsCond}) __kind = 0;");
                }
                w.WriteIf("__kind < 0", "return null;");
            }
            w.WriteIf("r.HasOtherAttributes(false, __found, global::System.ReadOnlySpan<byte>.Empty, null)", "return null;");
            using (w.Switch("__kind"))
            {
                void EmitReadBranch(int slot, int targetIdx)
                {
                    bool allowEmpty = !plans[targetIdx].Members.Exists(cm => cm.IsRequired);
                    bool isTargetStruct = structModels.Contains(targetIdx);
                    bool targetHasBuffers = concreteHasBuffers.Contains(targetIdx);
                    using (w.Block($"case {slot.ToString(CultureInfo.InvariantCulture)}:"))
                    {
                        if (allowEmpty)
                        {
                            w.WriteLine($"if (r.IsSelfClosing) return new {polyPending} {{ Kind = {slot}, P{slot}{(isTargetStruct ? " = default };" : string.Create(CultureInfo.InvariantCulture, $" = new __xmlDcPending_{targetIdx}() }};"))}");
                        }
                        else
                        {
                            w.WriteIf("r.IsSelfClosing", "return null;");
                        }
                        if (isTargetStruct && targetHasBuffers)
                        {
                            w.WriteLine($"__xmlDcPending_{targetIdx} __bp = default;");
                            using (w.Try())
                            {
                                w.WriteIf($"!__xmlDcRead_{targetIdx.ToString(CultureInfo.InvariantCulture)}(ref r, out __bp, __depth)", "return null;");
                                w.WriteReturn($"new {polyPending} {{ Kind = {slot.ToString(CultureInfo.InvariantCulture)}, P{slot.ToString(CultureInfo.InvariantCulture)} = __bp }}");
                            }
                            using (w.Catch())
                                w.WriteLine("__bp.Dispose(); throw;");
                        }
                        else if (isTargetStruct)
                        {
                            w.WriteIf($"!__xmlDcRead_{targetIdx.ToString(CultureInfo.InvariantCulture)}(ref r, out var __bp, __depth)", "return null;");
                            w.WriteReturn($"new {polyPending} {{ Kind = {slot.ToString(CultureInfo.InvariantCulture)}, P{slot.ToString(CultureInfo.InvariantCulture)} = __bp }}");
                        }
                        else
                        {
                            w.WriteLine($"var __bp = __xmlDcRead_{targetIdx}(ref r, __depth);");
                            w.WriteIf("__bp is null", "return null;");
                            if (targetHasBuffers)
                            {
                                w.WriteLine($"try {{ return new {polyPending} {{ Kind = {slot}, P{slot} = __bp }}; }} catch {{ __bp.Dispose(); throw; }}");
                            }
                            else
                            {
                                w.WriteReturn($"new {polyPending} {{ Kind = {slot.ToString(CultureInfo.InvariantCulture)}, P{slot.ToString(CultureInfo.InvariantCulture)} = __bp }}");
                            }
                        }
                    }
                }

                if (hasConcreteBase)
                    EmitReadBranch(0, baseIdx);
                for (int i = 0; i < derivedList.Count; i++)
                    EmitReadBranch(i + 1, derivedList[i].Idx);

                w.WriteLine("default: return null;");
            }
        }
    }

    private static void EmitDcPolyMaterializeMethod(
        SourceWriter w,
        int baseIdx,
        List<DcModelPlan> plans,
        List<(string Disc, int Idx)> derivedList,
        HashSet<int> structModels)
    {
        DcModelPlan basePlan = plans[baseIdx];
        string baseFqn = basePlan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        bool hasConcreteBase = !IsAbstractOrInterface(basePlan.Type);
        string baseIdxStr = baseIdx.ToString(CultureInfo.InvariantCulture);

        using (w.Method($"private static {baseFqn} __xmlDcMatPoly_{baseIdxStr}(__xmlDcPolyPending_{baseIdxStr} p)"))
        {
            using (w.Switch("p.Kind"))
            {
                if (hasConcreteBase)
                {
                    w.WriteLine($"case 0: return __xmlDcMat_{baseIdx}{(structModels.Contains(baseIdx) ? "(in p.P0);" : "(p.P0!);")}");
                }
                for (int i = 0; i < derivedList.Count; i++)
                {
                    int slot = i + 1;
                    int dIdx = derivedList[i].Idx;
                    w.WriteLine($"case {slot}: return __xmlDcMat_{dIdx}{(structModels.Contains(dIdx) ? "(in p.P" : "(p.P")}{slot}{(structModels.Contains(dIdx) ? ");" : "!);")}");
                }
                w.WriteLine("default: throw new global::System.InvalidOperationException();");
            }
        }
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
        SourceWriter w,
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
        string idxStr = modelIdx.ToString(CultureInfo.InvariantCulture);
        using (w.TypeDeclaration($"{(isStruct ? "private struct __xmlDcPending_" : "private sealed class __xmlDcPending_")}{idxStr}"))
        {
            if (isStruct && structCollectionItems.Contains(modelIdx))
                w.WriteLine("public bool __IsNull;");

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

                w.WriteLine($"public {fieldType} B{m};");
                w.WriteLine($"public bool B{m}Seen;");
                if (needNullFlag)
                    w.WriteLine($"public bool B{m}Null;");
            }

            if (plan.Members.Count <= 16)
            {
                w.WriteLine("public ulong Ord;");
                w.WriteLine("public int OrdN;");
            }
            else
            {
                w.WriteLine($"public int[] Ord = new int[{plan.Members.Count}];");
                w.WriteLine("public int OrdN;");
            }

            if (needsDispose)
            {
                using (w.Method("public void Dispose()"))
                {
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
                                    w.WriteLine($"B{m}.Dispose();");
                                else
                                    w.WriteLine($"B{m}?.Dispose();");
                            }
                        }
                        else if (DcUsesPendingBuffer(member.MemberType, planByType, structModels, canPendingBuffer, out int itemIdx))
                        {
                            if (concreteHasBuffers.Contains(itemIdx))
                                w.WriteLine($"{{ var __sp = B{m}.MutableSpan; for (int __j = 0; __j < __sp.Length; __j++) __sp[__j].Dispose(); }}");
                            w.WriteLine($"B{m}.Dispose();");
                        }
                        else if (TryGetDcFastCollection(t, out ITypeSymbol? itemType, out _) &&
                                 UnwrapDcNullable(itemType!) is INamedTypeSymbol itemNested &&
                                 planByType.TryGetValue(itemNested, out int niIdx) && readSet.Contains(niIdx) &&
                                 (polyReadDerived.ContainsKey(niIdx) ? polyHasBuffers.Contains(niIdx) : concreteHasBuffers.Contains(niIdx)))
                        {
                            w.WriteLine($"if (B{m} is not null) {{ for (int __j = 0; __j < B{m}.Count; __j++) B{m}[__j]?.Dispose(); }}");
                        }
                        else if (TryGetDcFastDictionary(t, out _, out _, out ITypeSymbol dv, out _) &&
                                 UnwrapDcNullable(dv) is INamedTypeSymbol valNested &&
                                 planByType.TryGetValue(valNested, out int nvIdx) && readSet.Contains(nvIdx) &&
                                 (polyReadDerived.ContainsKey(nvIdx) ? polyHasBuffers.Contains(nvIdx) : concreteHasBuffers.Contains(nvIdx)))
                        {
                            if (!polyReadDerived.ContainsKey(nvIdx) && structModels.Contains(nvIdx))
                            {
                                w.WriteLine($"if (B{m} is not null) {{ foreach (var __kv in B{m}) if (__kv.Value.HasValue) {{ var __v = __kv.Value.Value; __v.Dispose(); }} }}");
                            }
                            else
                            {
                                w.WriteLine($"if (B{m} is not null) {{ foreach (var __kv in B{m}) __kv.Value?.Dispose(); }}");
                            }
                        }
                    }
                }
            }
        }
    }

    private static void EmitDcReadMethod(
        SourceWriter w,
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
        string idxStr = modelIdx.ToString(CultureInfo.InvariantCulture);
        string pending = string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{modelIdx}");
        string failStmt = needsDispose ? "goto __fail;" : (isStruct ? "return false;" : "return null;");
        string nilOtherAttrGuard = canHasOtherAttrs
            ? "r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null) || "
            : "";

        string header = isStruct
            ? $"private static bool __xmlDcRead_{idxStr}(ref global::CoreXml.Internal.FastXmlReader r, out {pending} p, int __depth)"
            : $"private static {pending}? __xmlDcRead_{idxStr}(ref global::CoreXml.Internal.FastXmlReader r, int __depth)";
        using (w.Method(header))
        {
            if (isStruct)
            {
                w.WriteLine("p = default;");
                w.WriteIf("__depth >= 64 || r.StructuralError", failStmt);
            }
            else
            {
                if (!needsDispose)
                    w.WriteIf("__depth >= 64 || r.StructuralError", "return null;");
                w.WriteLine($"var p = new {pending}();");
            }

            using (w.ConditionalBlock(!isStruct && needsDispose, "try"))
            {
                if (!isStruct && needsDispose)
                    w.WriteIf("__depth >= 64 || r.StructuralError", "goto __fail;");

                using (w.While("true"))
                {
                    using (w.If("!r.NextTag(out var __tag)"))
                    {
                        w.WriteIf("__tag.Length == 0 || r.StructuralError", failStmt);
                        for (int m = 0; m < plan.Members.Count; m++)
                        {
                            if (plan.Members[m].IsRequired)
                                w.WriteIf($"!p.B{m.ToString(CultureInfo.InvariantCulture)}Seen", failStmt);
                        }
                        w.WriteReturn(isStruct ? "true" : "p");
                    }
                    w.WriteIf("!r.TryResolveElementTag(__tag, out var __local, out var __ns)", failStmt);

                    void EmitDcMemberRead(int m)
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
                        int nIdx = -1;
                        bool isNestedModel = t is INamedTypeSymbol nestedSym && planByType.TryGetValue(nestedSym, out nIdx) && readSet.Contains(nIdx);
                        int nestedModelIdx = isNestedModel ? nIdx : -1;
                        bool isNestedPoly = isNestedModel && polyReadDerived.ContainsKey(nestedModelIdx);
                        bool isNestedStruct = isNestedModel && !isNestedPoly && structModels.Contains(nestedModelIdx);
                        bool isBufField = DcUsesPendingBuffer(member.MemberType, planByType, structModels, canPendingBuffer, out int bufItemIdx);
                        DcFastEnumPlan? enumPlan = t is INamedTypeSymbol enumSym && dcEnumPlans.TryGetValue(enumSym, out DcFastEnumPlan? ep) ? ep : null;

                        using (w.If($"{TagEqualsExpr("__local", member.WireName, supportsUtf8Literals)}{nsCheck}"))
                        {
                            if (canBeNull)
                            {
                                using (w.If("r.IsNilElement()"))
                                {
                                    w.WriteIf($"{nilOtherAttrGuard}{(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing || r.StructuralError")}", failStmt);
                                    w.WriteIf($"{bufVar}Seen", failStmt);
                                    if (isNestedStruct || isBufField)
                                        w.WriteLine($"{bufVar}Null = true;");
                                    else
                                        w.WriteLine($"{bufVar} = null;");
                                    w.WriteLine(ordPush);
                                    w.WriteLine($"{bufVar}Seen = true;");
                                    w.WriteLine("continue;");
                                }
                            }

                            if (isNestedPoly)
                            {
                                w.WriteIf($"{bufVar}Seen", failStmt);
                                w.WriteLine($"var __nv = __xmlDcReadPoly_{nestedModelIdx}(ref r, __depth + 1);");
                                w.WriteIf("__nv is null", failStmt);
                                w.WriteLine($"{bufVar} = __nv;");
                                w.WriteLine(ordPush);
                                w.WriteLine($"{bufVar}Seen = true;");
                                w.WriteLine("continue;");
                                return;
                            }

                            string? emptySelfCloseExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, member.MemberType);
                            if (emptySelfCloseExpr is not null)
                            {
                                using (w.If("!r.HasAttributes && r.IsSelfClosing"))
                                {
                                    w.WriteIf($"{bufVar}Seen", failStmt);
                                    w.WriteLine($"{bufVar} = {emptySelfCloseExpr};");
                                    w.WriteLine(ordPush);
                                    w.WriteLine($"{bufVar}Seen = true;");
                                    w.WriteLine("continue;");
                                }
                            }
                            else if (enumPlan is { IsFlags: true })
                            {
                                using (w.If("!r.HasAttributes && r.IsSelfClosing"))
                                {
                                    w.WriteIf($"{bufVar}Seen", failStmt);
                                    w.WriteLine($"{bufVar} = default({enumPlan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)});");
                                    w.WriteLine(ordPush);
                                    w.WriteLine($"{bufVar}Seen = true;");
                                    w.WriteLine("continue;");
                                }
                            }
                            else if (isNestedModel && !plans[nestedModelIdx].Members.Exists(cm => cm.IsRequired))
                            {
                                using (w.If("!r.HasAttributes && r.IsSelfClosing"))
                                {
                                    w.WriteIf($"{bufVar}Seen", failStmt);
                                    if (isNestedStruct)
                                        w.WriteLine($"{bufVar} = default;");
                                    else
                                        w.WriteLine($"{bufVar} = new __xmlDcPending_{nestedModelIdx}();");
                                    w.WriteLine(ordPush);
                                    w.WriteLine($"{bufVar}Seen = true;");
                                    w.WriteLine("continue;");
                                }
                            }
                            else if (TryGetDcFastCollection(t, out ITypeSymbol? emptyColItem, out _))
                            {
                                using (w.If("!r.HasAttributes && r.IsSelfClosing"))
                                {
                                    w.WriteIf($"{bufVar}Seen", failStmt);
                                    if (isBufField)
                                        w.WriteLine($"{bufVar} = default;");
                                    else
                                        w.WriteLine($"{bufVar} = new global::System.Collections.Generic.List<{DcCollectionItemPendingDisplay(emptyColItem!, planByType, readSet, structModels, polyReadDerived, member.SetterIsPublic)}>();");
                                    w.WriteLine(ordPush);
                                    w.WriteLine($"{bufVar}Seen = true;");
                                    w.WriteLine("continue;");
                                }
                            }
                            else if (TryGetDcFastDictionary(t, out _, out ITypeSymbol emptyDk, out ITypeSymbol emptyDv, out _))
                            {
                                string keyFqn = emptyDk.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                                string valPendingFqn = DcDictValuePendingDisplay(emptyDv, planByType, readSet, polyReadDerived, member.SetterIsPublic);
                                using (w.If("!r.HasAttributes && r.IsSelfClosing"))
                                {
                                    w.WriteIf($"{bufVar}Seen", failStmt);
                                    w.WriteLine($"{bufVar} = new global::System.Collections.Generic.Dictionary<{keyFqn}, {valPendingFqn}>();");
                                    w.WriteLine(ordPush);
                                    w.WriteLine($"{bufVar}Seen = true;");
                                    w.WriteLine("continue;");
                                }
                            }

                            w.WriteIf("r.HasAttributes || r.IsSelfClosing || r.StructuralError", failStmt);
                            w.WriteIf($"{bufVar}Seen", failStmt);

                            if (IsDcDateTimeOffset(coreAssembly, t))
                            {
                                w.WriteIf("!global::CoreXml.Internal.DataContractFastHelper.TryReadDataContractDateTimeOffset(ref r, out var __sv)", failStmt);
                                w.WriteLine($"{bufVar} = __sv;");
                            }
                            else if (enumPlan is not null)
                            {
                                w.WriteLine("var __txt = r.ReadText();");
                                w.WriteIf($"r.StructuralError || !__xmlDcTryParseEnum_{enumPlan.EnumIndex.ToString(CultureInfo.InvariantCulture)}(__txt, out var __sv)", failStmt);
                                w.WriteLine($"{bufVar} = __sv;");
                            }
                            else if (t is INamedTypeSymbol uriNamed && core.IsUriType(uriNamed))
                            {
                                w.WriteLine("var __txt = r.ReadText();");
                                w.WriteIf("r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__txt, out var __sv)", failStmt);
                                w.WriteLine($"{bufVar} = __sv;");
                            }
                            else if (t is INamedTypeSymbol namedScalar && IsDcFastReadScalar(coreAssembly, namedScalar))
                            {
                                string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, member.MemberType) : null;
                                if (fastRead is not null)
                                {
                                    w.WriteIf($"!r.{fastRead}(out var __sv)", failStmt);
                                    w.WriteLine($"{bufVar} = __sv;");
                                }
                                else
                                {
                                    w.WriteLine("var __txt = r.ReadText();");
                                    w.WriteIf("r.StructuralError", failStmt);
                                    w.WriteLine($"{bufVar} = {EmitScalarParse(coreAssembly, member.MemberType, "__txt")};");
                                }
                            }
                            else if (IsByteArray(t))
                            {
                                w.WriteIf("!r.TryReadBase64(out var __sv)", failStmt);
                                w.WriteLine($"{bufVar} = __sv;");
                            }
                            else if (isNestedModel)
                            {
                                if (isNestedStruct)
                                {
                                    w.WriteIf($"!__xmlDcRead_{nestedModelIdx.ToString(CultureInfo.InvariantCulture)}(ref r, out {bufVar}, __depth + 1)", failStmt);
                                }
                                else
                                {
                                    w.WriteLine($"var __nv = __xmlDcRead_{nestedModelIdx}(ref r, __depth + 1);");
                                    w.WriteIf("__nv is null", failStmt);
                                    w.WriteLine($"{bufVar} = __nv;");
                                }
                            }
                            else if (TryGetDcFastCollection(t, out ITypeSymbol? colItemType, out _) && member.CollectionItemName is { } itemName)
                            {
                                EmitDcReadCollection(w, coreAssembly, core, plans, planByType, readSet, structModels, polyReadDerived, dcEnumPlans, colItemType!, itemName, member.CollectionItemNamespace ?? string.Empty, bufVar, isBufField, bufItemIdx, member.SetterIsPublic, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canHasOtherAttrs, failStmt);
                            }
                            else if (TryGetDcFastDictionary(t, out _, out ITypeSymbol dKeyType, out ITypeSymbol dValType, out string dEntryName))
                            {
                                EmitDcReadDictionary(w, coreAssembly, core, plans, planByType, readSet, structModels, concreteHasBuffers, polyHasBuffers, polyReadDerived, dcEnumPlans, dKeyType, dValType, dEntryName, bufVar, member.SetterIsPublic, supportsUtf8Literals, canSkipElement, canConsumeNilBody, canFastScalars, canHasOtherAttrs, failStmt);
                            }

                            w.WriteLine(ordPush);
                            w.WriteLine($"{bufVar}Seen = true;");
                            w.WriteLine("continue;");
                        }
                    }

                    SortedDictionary<int, List<int>>? dcLenGroups = null;
                    if (plan.Members.Count >= 4)
                    {
                        dcLenGroups = [];
                        for (int m = 0; m < plan.Members.Count; m++)
                        {
                            int byteLen = global::System.Text.Encoding.UTF8.GetByteCount(plan.Members[m].WireName);
                            if (!dcLenGroups.TryGetValue(byteLen, out var bucket))
                            {
                                bucket = [];
                                dcLenGroups[byteLen] = bucket;
                            }
                            bucket.Add(m);
                        }
                    }

                    if (dcLenGroups is { Count: >= 2 })
                    {
                        using (w.Switch("__local.Length"))
                        {
                            foreach (var kv in dcLenGroups)
                            {
                                w.WriteLine($"case {kv.Key.ToString(CultureInfo.InvariantCulture)}:");
                                using (w.IndentScope())
                                {
                                    if (kv.Key > 0 && kv.Value.Count >= 2)
                                    {
                                        var byFirstByte = new SortedDictionary<byte, List<int>>();
                                        for (int bi = 0; bi < kv.Value.Count; bi++)
                                        {
                                            int mIdx = kv.Value[bi];
                                            byte b0 = global::System.Text.Encoding.UTF8.GetBytes(plan.Members[mIdx].WireName)[0];
                                            if (!byFirstByte.TryGetValue(b0, out var bList))
                                            {
                                                bList = [];
                                                byFirstByte[b0] = bList;
                                            }
                                            bList.Add(mIdx);
                                        }
                                        if (byFirstByte.Count >= 2)
                                        {
                                            using (w.Switch("__local[0]"))
                                            {
                                                foreach (var bkv in byFirstByte)
                                                {
                                                    w.WriteLine($"case {bkv.Key.ToString(CultureInfo.InvariantCulture)}:");
                                                    using (w.IndentScope())
                                                    {
                                                        for (int j = 0; j < bkv.Value.Count; j++)
                                                            EmitDcMemberRead(bkv.Value[j]);
                                                        w.WriteLine("break;");
                                                    }
                                                }
                                            }
                                            w.WriteLine("break;");
                                            continue;
                                        }
                                    }
                                    for (int bi = 0; bi < kv.Value.Count; bi++)
                                        EmitDcMemberRead(kv.Value[bi]);
                                    w.WriteLine("break;");
                                }
                            }
                        }
                    }
                    else
                    {
                        for (int m = 0; m < plan.Members.Count; m++)
                            EmitDcMemberRead(m);
                    }

                    if (canSkipElement)
                    {
                        w.WriteIf("!r.TrySkipElement(__tag)", failStmt);
                        w.WriteLine("continue;");
                    }
                    else
                    {
                        w.WriteLine(failStmt);
                    }
                }

                if (needsDispose)
                    w.WriteLine(isStruct ? "__fail: p.Dispose(); return false;" : "__fail: p.Dispose(); return null;");
            }
            if (!isStruct && needsDispose)
            {
                using (w.Catch())
                    w.WriteLine("p.Dispose(); throw;");
            }
        }
    }

    private static void EmitDcReadCollection(
        SourceWriter w,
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
            w.WriteLine($"var __list = new global::System.Collections.Generic.List<{itemDisplay}>();");
            w.WriteLine($"{bufVar} = __list;");
        }

        using (w.While("true"))
        {
            using (w.If("!r.NextTag(out var __it)"))
            {
                w.WriteIf("__it.Length == 0 || r.StructuralError", failStmt);
                w.WriteLine("break;");
            }
            w.WriteIf("__depth >= 63", failStmt);
            w.WriteIf("!r.TryResolveElementTag(__it, out var __itLocal, out var __itNs)", failStmt);
            string itemNsFail = itemNs.Length == 0
                ? " || __itNs != null"
                : " || !string.Equals(__itNs, " + Literal(itemNs) + ", global::System.StringComparison.Ordinal)";
            w.WriteIf($"!{TagEqualsExpr("__itLocal", itemName, supportsUtf8Literals)}{itemNsFail}", failStmt);

            if (itemCanBeNull)
            {
                using (w.If("r.IsNilElement()"))
                {
                    w.WriteIf($"{nilOtherAttrGuard}{(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing || r.StructuralError")}", failStmt);
                    if (isBufField)
                        w.WriteLine($"{bufVar}.AddSlot().__IsNull = true;");
                    else if (itemUnwrapped is INamedTypeSymbol nn && planByType.TryGetValue(nn, out int nIdx) && readSet.Contains(nIdx) && !polyReadDerived.ContainsKey(nIdx) && structModels.Contains(nIdx))
                        w.WriteLine($"__list.Add(new __xmlDcPending_{nIdx} {{ __IsNull = true }});");
                    else
                        w.WriteLine("__list.Add(default!);");
                    w.WriteLine("continue;");
                }
            }

            if (IsDcDateTimeOffset(coreAssembly, itemUnwrapped))
            {
                w.WriteIf("r.HasAttributes || r.IsSelfClosing || r.StructuralError", failStmt);
                w.WriteIf("!global::CoreXml.Internal.DataContractFastHelper.TryReadDataContractDateTimeOffset(ref r, out var __isv)", failStmt);
                w.WriteLine("__list.Add(__isv);");
            }
            else if (itemEnumPlan is not null)
            {
                if (itemEnumPlan.IsFlags)
                {
                    w.WriteIf("r.HasAttributes || r.StructuralError", failStmt);
                    w.WriteLine($"if (r.IsSelfClosing) {{ __list.Add(default({itemEnumPlan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})); continue; }}");
                }
                else
                {
                    w.WriteIf("r.HasAttributes || r.IsSelfClosing || r.StructuralError", failStmt);
                }
                w.WriteLine("var __itTxt = r.ReadText();");
                w.WriteIf($"r.StructuralError || !__xmlDcTryParseEnum_{itemEnumPlan.EnumIndex.ToString(CultureInfo.InvariantCulture)}(__itTxt, out var __isv)", failStmt);
                w.WriteLine("__list.Add(__isv);");
            }
            else if (itemUnwrapped.SpecialType == SpecialType.System_String)
            {
                w.WriteIf("r.HasAttributes || r.StructuralError", failStmt);
                w.WriteLine("if (r.IsSelfClosing) { __list.Add(string.Empty); continue; }");
                w.WriteLine("var __itTxt = r.ReadText();");
                w.WriteIf("r.StructuralError", failStmt);
                w.WriteLine("__list.Add(__itTxt);");
            }
            else if (itemUnwrapped is INamedTypeSymbol itemUri && core.IsUriType(itemUri))
            {
                w.WriteIf("r.HasAttributes || r.StructuralError", failStmt);
                w.WriteLine("if (r.IsSelfClosing) { __list.Add(new global::System.Uri(\"\", global::System.UriKind.Relative)); continue; }");
                w.WriteLine("var __itTxt = r.ReadText();");
                w.WriteIf("r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__itTxt, out var __iu)", failStmt);
                w.WriteLine("__list.Add(__iu);");
            }
            else if (IsByteArray(itemUnwrapped))
            {
                w.WriteIf("r.HasAttributes || r.StructuralError", failStmt);
                w.WriteLine("if (r.IsSelfClosing) { __list.Add(global::System.Array.Empty<byte>()); continue; }");
                w.WriteIf("!r.TryReadBase64(out var __ib)", failStmt);
                w.WriteLine("__list.Add(__ib);");
            }
            else if (itemUnwrapped is INamedTypeSymbol itemScalar && IsDcFastReadScalar(coreAssembly, itemScalar))
            {
                string? emptySelfClose = TryGetEmptySelfClosingScalarExpr(coreAssembly, itemType);
                if (emptySelfClose is not null)
                {
                    w.WriteIf("r.HasAttributes || r.StructuralError", failStmt);
                    w.WriteLine($"if (r.IsSelfClosing) {{ __list.Add({emptySelfClose}); continue; }}");
                }
                else
                {
                    w.WriteIf("r.HasAttributes || r.IsSelfClosing || r.StructuralError", failStmt);
                }
                string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, itemType) : null;
                if (fastRead is not null)
                {
                    w.WriteIf($"!r.{fastRead}(out var __isv)", failStmt);
                    w.WriteLine("__list.Add(__isv);");
                }
                else
                {
                    w.WriteLine("var __itTxt = r.ReadText();");
                    w.WriteIf("r.StructuralError", failStmt);
                    w.WriteLine($"__list.Add({EmitScalarParse(coreAssembly, itemType, "__itTxt")});");
                }
            }
            else if (itemUnwrapped is INamedTypeSymbol itemNested && planByType.TryGetValue(itemNested, out int niIdx) && readSet.Contains(niIdx))
            {
                if (polyReadDerived.ContainsKey(niIdx))
                {
                    w.WriteLine($"var __iv = __xmlDcReadPoly_{niIdx}(ref r, __depth + 2);");
                    w.WriteIf("__iv is null", failStmt);
                    w.WriteLine("__list.Add(__iv);");
                }
                else
                {
                    bool allowEmptyNested = !plans[niIdx].Members.Exists(cm => cm.IsRequired);
                    w.WriteIf($"r.HasAttributes || r.StructuralError{(allowEmptyNested ? "" : " || r.IsSelfClosing")}", failStmt);
                    if (allowEmptyNested)
                    {
                        if (isBufField)
                            w.WriteLine($"if (r.IsSelfClosing) {{ {bufVar}.AddSlot() = default; continue; }}");
                        else if (structModels.Contains(niIdx))
                            w.WriteLine("if (r.IsSelfClosing) { __list.Add(default); continue; }");
                        else
                            w.WriteLine($"if (r.IsSelfClosing) {{ __list.Add(new __xmlDcPending_{niIdx}()); continue; }}");
                    }
                    if (isBufField)
                    {
                        w.WriteIf($"!__xmlDcRead_{bufItemIdx.ToString(CultureInfo.InvariantCulture)}(ref r, out {bufVar}.AddSlot(), __depth + 2)", failStmt);
                    }
                    else if (structModels.Contains(niIdx))
                    {
                        w.WriteIf($"!__xmlDcRead_{niIdx.ToString(CultureInfo.InvariantCulture)}(ref r, out var __iv, __depth + 2)", failStmt);
                        w.WriteLine("__list.Add(__iv);");
                    }
                    else
                    {
                        w.WriteLine($"var __iv = __xmlDcRead_{niIdx}(ref r, __depth + 2);");
                        w.WriteIf("__iv is null", failStmt);
                        w.WriteLine("__list.Add(__iv);");
                    }
                }
            }
        }
        w.WriteIf("r.StructuralError", failStmt);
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
        SourceWriter w,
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
        string idxStr = modelIdx.ToString(CultureInfo.InvariantCulture);

        using (w.Method($"private static {full} __xmlDcMat_{idxStr}({(isStruct ? "in __xmlDcPending_" : "__xmlDcPending_")}{idxStr} p)"))
        {
            w.WriteLine($"var m = {BuildDcCreateInstanceExpr(modelIdx, plan)};");

            if (plan.Members.Count > 0)
            {
                using (w.For("int __k = 0; __k < p.OrdN; __k++"))
                {
                    w.WriteLine(packedOrd ? "int __slot = (int)((p.Ord >> (__k * 4)) & 0xFUL);" : "int __slot = p.Ord[__k];");
                    using (w.Switch("__slot"))
                    {
                        for (int m = 0; m < plan.Members.Count; m++)
                        {
                            DcMemberPlan member = plan.Members[m];
                            ITypeSymbol t = UnwrapDcNullable(member.MemberType);
                            bool isNullableVal = member.MemberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
                            bool canBeNull = !member.MemberType.IsValueType || isNullableVal;
                            using (w.Block($"case {m.ToString(CultureInfo.InvariantCulture)}:"))
                            {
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
                                    w.WriteIf($"p.B{m.ToString(CultureInfo.InvariantCulture)}Seen", BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", valExpr));
                                }
                                else if (DcUsesPendingBuffer(member.MemberType, planByType, structModels, canPendingBuffer, out int itemIdx))
                                {
                                    TryGetDcFastCollection(t, out ITypeSymbol? colItemType, out DcFastCollectionKind colKind);
                                    string itemFqn = colItemType!.ToDisplayString(member.SetterIsPublic ? NullableFullyQualifiedFormat : SymbolDisplayFormat.FullyQualifiedFormat);
                                    string spanMatExpr = FormatDcItemMatExpr(itemIdx, plans[itemIdx], colItemType!, "__sp[__j]", isStructPending: true);
                                    using (w.If($"p.B{m.ToString(CultureInfo.InvariantCulture)}Seen"))
                                    {
                                        if (canBeNull)
                                        {
                                            string nullExpr = isNullableVal ? "null" : "null!";
                                            w.WriteIf($"p.B{m.ToString(CultureInfo.InvariantCulture)}Null", BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", nullExpr));
                                        }
                                        using (w.ConditionalBlock(canBeNull, "else"))
                                        {
                                            w.WriteLine($"var __sp = p.B{m}.Span;");
                                            if (colKind == DcFastCollectionKind.Array)
                                            {
                                                w.WriteLine($"var __arr = __sp.Length == 0 ? global::System.Array.Empty<{itemFqn}>() : new {itemFqn}[__sp.Length];");
                                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = {spanMatExpr};");
                                                w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__arr"));
                                            }
                                            else if (colKind == DcFastCollectionKind.ImmutableArray)
                                            {
                                                w.WriteLine($"global::System.Collections.Immutable.ImmutableArray<{itemFqn}> __imm;");
                                                w.WriteLine($"if (__sp.Length == 0) __imm = global::System.Collections.Immutable.ImmutableArray<{itemFqn}>.Empty;");
                                                using (w.Else())
                                                {
                                                    w.WriteLine($"var __arr = new {itemFqn}[__sp.Length];");
                                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = {spanMatExpr};");
                                                    w.WriteLine("__imm = global::System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(__arr);");
                                                }
                                                w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__imm"));
                                            }
                                            else if (colKind == DcFastCollectionKind.HashSet)
                                            {
                                                w.WriteLine($"var __set = new global::System.Collections.Generic.HashSet<{itemFqn}>(__sp.Length);");
                                                w.WriteLine($"for (int __j = 0; __j < __sp.Length; __j++) __set.Add({spanMatExpr});");
                                                w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__set"));
                                            }
                                            else if (colKind == DcFastCollectionKind.ObjectModelCollection)
                                            {
                                                w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemFqn}>(__sp.Length);");
                                                w.WriteLine($"for (int __j = 0; __j < __sp.Length; __j++) __items.Add({spanMatExpr});");
                                                w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"new global::System.Collections.ObjectModel.Collection<{itemFqn}>(__items)"));
                                            }
                                            else if (colKind == DcFastCollectionKind.ReadOnlyCollection)
                                            {
                                                w.WriteLine($"if (__sp.Length == 0) {BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.ObjectModel.ReadOnlyCollection<{itemFqn}>.Empty")}");
                                                using (w.Else())
                                                {
                                                    w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemFqn}>(__sp.Length);");
                                                    w.WriteLine($"for (int __j = 0; __j < __sp.Length; __j++) __items.Add({spanMatExpr});");
                                                    w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"new global::System.Collections.ObjectModel.ReadOnlyCollection<{itemFqn}>(__items)"));
                                                }
                                            }
                                            else if (colKind == DcFastCollectionKind.FrozenSet)
                                            {
                                                w.WriteLine($"if (__sp.Length == 0) {BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.Frozen.FrozenSet<{itemFqn}>.Empty")}");
                                                using (w.Else())
                                                {
                                                    w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemFqn}>(__sp.Length);");
                                                    w.WriteLine($"for (int __j = 0; __j < __sp.Length; __j++) __items.Add({spanMatExpr});");
                                                    w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.Frozen.FrozenSet.ToFrozenSet(__items)"));
                                                }
                                            }
                                            else
                                            {
                                                w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemFqn}>(__sp.Length);");
                                                w.WriteLine($"for (int __j = 0; __j < __sp.Length; __j++) __items.Add({spanMatExpr});");
                                                w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__items"));
                                            }
                                        }
                                    }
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
                                        using (w.If($"p.B{m.ToString(CultureInfo.InvariantCulture)}Seen"))
                                        {
                                            if (canBeNull)
                                            {
                                                string nullExpr = isNullableVal ? "null" : "null!";
                                                w.WriteIf($"p.B{m.ToString(CultureInfo.InvariantCulture)} is null", BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", nullExpr));
                                            }
                                            using (w.ConditionalBlock(canBeNull, "else"))
                                            {
                                                string listRef = string.Create(CultureInfo.InvariantCulture, $"p.B{m}!");
                                                if (colKind == DcFastCollectionKind.Array)
                                                {
                                                    w.WriteLine($"var __arr = {listRef}.Count == 0 ? global::System.Array.Empty<{itemFqn}>() : new {itemFqn}[{listRef}.Count];");
                                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) {{ var __it = {listRef}[__j]; __arr[__j] = {itemMatExpr}; }}");
                                                    w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__arr"));
                                                }
                                                else if (colKind == DcFastCollectionKind.ImmutableArray)
                                                {
                                                    w.WriteLine($"global::System.Collections.Immutable.ImmutableArray<{itemFqn}> __imm;");
                                                    w.WriteLine($"if ({listRef}.Count == 0) __imm = global::System.Collections.Immutable.ImmutableArray<{itemFqn}>.Empty;");
                                                    using (w.Else())
                                                    {
                                                        w.WriteLine($"var __arr = new {itemFqn}[{listRef}.Count];");
                                                        w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) {{ var __it = {listRef}[__j]; __arr[__j] = {itemMatExpr}; }}");
                                                        w.WriteLine("__imm = global::System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(__arr);");
                                                    }
                                                    w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__imm"));
                                                }
                                                else if (colKind == DcFastCollectionKind.HashSet)
                                                {
                                                    w.WriteLine($"var __set = new global::System.Collections.Generic.HashSet<{itemFqn}>({listRef}.Count);");
                                                    w.WriteLine($"for (int __j = 0; __j < {listRef}.Count; __j++) {{ var __it = {listRef}[__j]; __set.Add({itemMatExpr}); }}");
                                                    w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__set"));
                                                }
                                                else if (colKind == DcFastCollectionKind.ObjectModelCollection)
                                                {
                                                    w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemFqn}>({listRef}.Count);");
                                                    w.WriteLine($"for (int __j = 0; __j < {listRef}.Count; __j++) {{ var __it = {listRef}[__j]; __items.Add({itemMatExpr}); }}");
                                                    w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"new global::System.Collections.ObjectModel.Collection<{itemFqn}>(__items)"));
                                                }
                                                else if (colKind == DcFastCollectionKind.ReadOnlyCollection)
                                                {
                                                    w.WriteLine($"if ({listRef}.Count == 0) {BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.ObjectModel.ReadOnlyCollection<{itemFqn}>.Empty")}");
                                                    using (w.Else())
                                                    {
                                                        w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemFqn}>({listRef}.Count);");
                                                        w.WriteLine($"for (int __j = 0; __j < {listRef}.Count; __j++) {{ var __it = {listRef}[__j]; __items.Add({itemMatExpr}); }}");
                                                        w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"new global::System.Collections.ObjectModel.ReadOnlyCollection<{itemFqn}>(__items)"));
                                                    }
                                                }
                                                else if (colKind == DcFastCollectionKind.FrozenSet)
                                                {
                                                    w.WriteLine($"if ({listRef}.Count == 0) {BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.Frozen.FrozenSet<{itemFqn}>.Empty")}");
                                                    using (w.Else())
                                                    {
                                                        w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemFqn}>({listRef}.Count);");
                                                        w.WriteLine($"for (int __j = 0; __j < {listRef}.Count; __j++) {{ var __it = {listRef}[__j]; __items.Add({itemMatExpr}); }}");
                                                        w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", $"global::System.Collections.Frozen.FrozenSet.ToFrozenSet(__items)"));
                                                    }
                                                }
                                                else
                                                {
                                                    w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemFqn}>({listRef}.Count);");
                                                    w.WriteLine($"for (int __j = 0; __j < {listRef}.Count; __j++) {{ var __it = {listRef}[__j]; __items.Add({itemMatExpr}); }}");
                                                    w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "__items"));
                                                }
                                            }
                                        }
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
                                        w.WriteIf($"p.B{m.ToString(CultureInfo.InvariantCulture)}Seen", BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", valExpr));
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
                                        using (w.If($"p.B{m.ToString(CultureInfo.InvariantCulture)}Seen"))
                                        {
                                            w.WriteIf($"p.B{m.ToString(CultureInfo.InvariantCulture)} is null", BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", "null!"));
                                            using (w.Else())
                                            {
                                                w.WriteLine($"var __md = new global::System.Collections.Generic.Dictionary<{keyFqn}, {valFqn}>(p.B{m}.Count);");
                                                using (w.ForEach($"var __kv in p.B{m.ToString(CultureInfo.InvariantCulture)}"))
                                                {
                                                    if (isPolyVal)
                                                        w.WriteLine($"__md.Add(__kv.Key, __kv.Value is null ? null! : __xmlDcMatPoly_{nvIdx}(__kv.Value));");
                                                    else if (isStructVal)
                                                    {
                                                        if (valIsStructType && !valIsNullableVal)
                                                            w.WriteLine($"{{ var __v = __kv.Value.GetValueOrDefault(); __md.Add(__kv.Key, __xmlDcMat_{nvIdx}(in __v)); }}");
                                                        else if (valIsStructType)
                                                            w.WriteLine($"if (!__kv.Value.HasValue) __md.Add(__kv.Key, null); else {{ var __v = __kv.Value.Value; __md.Add(__kv.Key, __xmlDcMat_{nvIdx}(in __v)); }}");
                                                        else
                                                            w.WriteLine($"if (!__kv.Value.HasValue) __md.Add(__kv.Key, null!); else {{ var __v = __kv.Value.Value; __md.Add(__kv.Key, __xmlDcMat_{nvIdx}(in __v)); }}");
                                                    }
                                                    else if (valIsStructType && !valIsNullableVal)
                                                        w.WriteLine($"__md.Add(__kv.Key, __xmlDcMat_{nvIdx}(__kv.Value!));");
                                                    else if (valIsStructType)
                                                        w.WriteLine($"__md.Add(__kv.Key, __kv.Value is null ? ({valModelFqn}?)null : ({valModelFqn}?)__xmlDcMat_{nvIdx}(__kv.Value));");
                                                    else
                                                        w.WriteLine($"__md.Add(__kv.Key, __kv.Value is null ? null! : __xmlDcMat_{nvIdx}(__kv.Value));");
                                                }
                                                string dictAssign = dKind switch
                                                {
                                                    DcFastDictionaryKind.FrozenDictionary => $"__md.Count == 0 ? global::System.Collections.Frozen.FrozenDictionary<{keyFqn}, {valFqn}>.Empty : global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(__md)",
                                                    DcFastDictionaryKind.ImmutableDictionary => $"__md.Count == 0 ? global::System.Collections.Immutable.ImmutableDictionary<{keyFqn}, {valFqn}>.Empty : global::System.Collections.Immutable.ImmutableDictionary.CreateRange(__md)",
                                                    _ => "__md"
                                                };
                                                w.WriteLine(BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", dictAssign));
                                            }
                                        }
                                    }
                                    else
                                    {
                                        string valExpr = dKind switch
                                        {
                                            DcFastDictionaryKind.FrozenDictionary => string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : (p.B{m}.Count == 0 ? global::System.Collections.Frozen.FrozenDictionary<{keyFqn}, {valFqn}>.Empty : global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(p.B{m}))"),
                                            DcFastDictionaryKind.ImmutableDictionary => string.Create(CultureInfo.InvariantCulture, $"p.B{m} is null ? null! : (p.B{m}.Count == 0 ? global::System.Collections.Immutable.ImmutableDictionary<{keyFqn}, {valFqn}>.Empty : global::System.Collections.Immutable.ImmutableDictionary.CreateRange(p.B{m}))"),
                                            _ => string.Create(CultureInfo.InvariantCulture, $"p.B{m}!")
                                        };
                                        w.WriteIf($"p.B{m.ToString(CultureInfo.InvariantCulture)}Seen", BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", valExpr));
                                    }
                                }
                                else
                                {
                                    string valExpr = !member.MemberType.IsValueType
                                        ? string.Create(CultureInfo.InvariantCulture, $"p.B{m}!")
                                        : string.Create(CultureInfo.InvariantCulture, $"p.B{m}");
                                    w.WriteIf($"p.B{m.ToString(CultureInfo.InvariantCulture)}Seen", BuildDcMemberSetStmt(modelIdx, m, plan, member, "m", valExpr));
                                }

                                w.WriteLine("break;");
                            }
                        }
                    }
                }
            }

            w.WriteReturn("m");
        }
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
        SourceWriter w,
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
        w.WriteLine($"var __dict = new global::System.Collections.Generic.Dictionary<{keyFqn}, {valPendingFqn}>();");
        w.WriteLine($"{bufVar} = __dict;");
        using (w.While("true"))
        {
            using (w.If("!r.NextTag(out var __et)"))
            {
                w.WriteIf("__et.Length == 0 || r.StructuralError", failStmt);
                w.WriteLine("break;");
            }
            w.WriteIf("__depth >= 62", failStmt);
            w.WriteIf("!r.TryResolveElementTag(__et, out var __etLocal, out var __etNs)", failStmt);
            using (w.If($"!{TagEqualsExpr("__etLocal", entryName, supportsUtf8Literals)} || !string.Equals(__etNs, {arraysNsLit}, global::System.StringComparison.Ordinal)"))
            {
                if (canSkipElement)
                {
                    w.WriteIf("!r.TrySkipElement(__et)", failStmt);
                    w.WriteLine("continue;");
                }
                else
                {
                    w.WriteLine(failStmt);
                }
            }
            w.WriteIf("r.HasAttributes || r.IsSelfClosing || r.StructuralError", failStmt);
            w.WriteLine("bool __hasK = false; bool __hasV = false;");
            w.WriteLine($"{keyFqn} __dk = default!;");
            w.WriteLine($"{valPendingFqn} __dv = default!;");
            using (w.While("true"))
            {
                using (w.If("!r.NextTag(out var __kt)"))
                {
                    w.WriteIf("__kt.Length == 0 || r.StructuralError", entryFailStmt);
                    w.WriteLine("break;");
                }
                w.WriteIf("!r.TryResolveElementTag(__kt, out var __ktLocal, out var __ktNs)", entryFailStmt);
                using (w.If($"string.Equals(__ktNs, {arraysNsLit}, global::System.StringComparison.Ordinal) && {TagEqualsExpr("__ktLocal", "Key", supportsUtf8Literals)}"))
                {
                    w.WriteIf("__hasK || r.IsNilElement()", entryFailStmt);
                    EmitDcReadSingleValue(w, coreAssembly, core, plans, planByType, readSet, structModels, concreteHasBuffers, polyReadDerived, dcEnumPlans, keyType, "__dk", allowNil: false, depthExpr: "__depth + 3", supportsUtf8Literals, canConsumeNilBody, canFastScalars, canHasOtherAttrs, entryFailStmt);
                    w.WriteLine("__hasK = true;");
                    w.WriteLine("continue;");
                }
                using (w.If($"string.Equals(__ktNs, {arraysNsLit}, global::System.StringComparison.Ordinal) && {TagEqualsExpr("__ktLocal", "Value", supportsUtf8Literals)}"))
                {
                    w.WriteIf("__hasV", entryFailStmt);
                    bool valCanBeNull = !valType.IsValueType || IsNullableValueType(valType);
                    EmitDcReadSingleValue(w, coreAssembly, core, plans, planByType, readSet, structModels, concreteHasBuffers, polyReadDerived, dcEnumPlans, valType, "__dv", allowNil: valCanBeNull, depthExpr: "__depth + 3", supportsUtf8Literals, canConsumeNilBody, canFastScalars, canHasOtherAttrs, entryFailStmt);
                    w.WriteLine("__hasV = true;");
                    w.WriteLine("continue;");
                }
                if (canSkipElement)
                {
                    w.WriteIf("!r.TrySkipElement(__kt)", entryFailStmt);
                    w.WriteLine("continue;");
                }
                else
                {
                    w.WriteLine(entryFailStmt);
                }
            }
            w.WriteIf("r.StructuralError || !__hasK || !__hasV", entryFailStmt);
            w.WriteIf("!__dict.TryAdd(__dk, __dv)", entryFailStmt);
        }
        w.WriteIf("r.StructuralError", failStmt);
    }

    private static void EmitDcReadSingleValue(
        SourceWriter w,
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
        string failStmt)
    {
        ITypeSymbol unwrapped = UnwrapDcNullable(targetType);
        DcFastEnumPlan? enumPlan = unwrapped is INamedTypeSymbol enumSym && dcEnumPlans.TryGetValue(enumSym, out DcFastEnumPlan? ep) ? ep : null;
        string nilOtherAttrGuard = canHasOtherAttrs
            ? "r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null) || "
            : "";
        if (allowNil)
        {
            using (w.If("r.IsNilElement()"))
            {
                w.WriteIf($"{nilOtherAttrGuard}{(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing || r.StructuralError")}", failStmt);
                w.WriteLine($"{targetVar} = default!;");
            }
        }
        using (w.ConditionalBlock(allowNil, "else"))
        {
            if (IsDcDateTimeOffset(coreAssembly, unwrapped))
            {
                w.WriteIf("r.HasAttributes || r.IsSelfClosing || r.StructuralError", failStmt);
                w.WriteIf("!global::CoreXml.Internal.DataContractFastHelper.TryReadDataContractDateTimeOffset(ref r, out var __sv)", failStmt);
                w.WriteLine($"{targetVar} = __sv;");
            }
            else if (enumPlan is not null)
            {
                if (enumPlan.IsFlags)
                {
                    w.WriteIf("r.HasAttributes || r.StructuralError", failStmt);
                    w.WriteIf("r.IsSelfClosing", $"{targetVar} = default({enumPlan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)});");
                    using (w.Else())
                    {
                        w.WriteLine("var __txt = r.ReadText();");
                        w.WriteIf($"r.StructuralError || !__xmlDcTryParseEnum_{enumPlan.EnumIndex.ToString(CultureInfo.InvariantCulture)}(__txt, out var __sv)", failStmt);
                        w.WriteLine($"{targetVar} = __sv;");
                    }
                }
                else
                {
                    w.WriteIf("r.HasAttributes || r.IsSelfClosing || r.StructuralError", failStmt);
                    w.WriteLine("var __txt = r.ReadText();");
                    w.WriteIf($"r.StructuralError || !__xmlDcTryParseEnum_{enumPlan.EnumIndex.ToString(CultureInfo.InvariantCulture)}(__txt, out var __sv)", failStmt);
                    w.WriteLine($"{targetVar} = __sv;");
                }
            }
            else if (unwrapped.SpecialType == SpecialType.System_String)
            {
                w.WriteIf("r.HasAttributes || r.StructuralError", failStmt);
                w.WriteIf("r.IsSelfClosing", $"{targetVar} = string.Empty;");
                using (w.Else())
                {
                    w.WriteLine("var __txt = r.ReadText();");
                    w.WriteIf("r.StructuralError", failStmt);
                    w.WriteLine($"{targetVar} = __txt;");
                }
            }
            else if (unwrapped is INamedTypeSymbol uriSym && core.IsUriType(uriSym))
            {
                w.WriteIf("r.HasAttributes || r.StructuralError", failStmt);
                w.WriteIf("r.IsSelfClosing", $"{targetVar} = new global::System.Uri(\"\", global::System.UriKind.Relative);");
                using (w.Else())
                {
                    w.WriteLine("var __txt = r.ReadText();");
                    w.WriteIf("r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__txt, out var __sv)", failStmt);
                    w.WriteLine($"{targetVar} = __sv;");
                }
            }
            else if (IsByteArray(unwrapped))
            {
                w.WriteIf("r.HasAttributes || r.StructuralError", failStmt);
                w.WriteIf("r.IsSelfClosing", $"{targetVar} = global::System.Array.Empty<byte>();");
                using (w.Else())
                {
                    w.WriteIf("!r.TryReadBase64(out var __sv)", failStmt);
                    w.WriteLine($"{targetVar} = __sv;");
                }
            }
            else if (unwrapped is INamedTypeSymbol scalarSym && IsDcFastReadScalar(coreAssembly, scalarSym))
            {
                string? emptySelfClose = TryGetEmptySelfClosingScalarExpr(coreAssembly, targetType);
                string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, targetType) : null;
                if (emptySelfClose is not null)
                {
                    w.WriteIf("r.HasAttributes || r.StructuralError", failStmt);
                    w.WriteIf("r.IsSelfClosing", $"{targetVar} = {emptySelfClose};");
                    using (w.Else())
                    {
                        if (fastRead is not null)
                        {
                            w.WriteIf($"!r.{fastRead}(out var __sv)", failStmt);
                            w.WriteLine($"{targetVar} = __sv;");
                        }
                        else
                        {
                            w.WriteLine("var __txt = r.ReadText();");
                            w.WriteIf("r.StructuralError", failStmt);
                            w.WriteLine($"{targetVar} = {EmitScalarParse(coreAssembly, targetType, "__txt")};");
                        }
                    }
                }
                else
                {
                    w.WriteIf("r.HasAttributes || r.IsSelfClosing || r.StructuralError", failStmt);
                    if (fastRead is not null)
                    {
                        w.WriteIf($"!r.{fastRead}(out var __sv)", failStmt);
                        w.WriteLine($"{targetVar} = __sv;");
                    }
                    else
                    {
                        w.WriteLine("var __txt = r.ReadText();");
                        w.WriteIf("r.StructuralError", failStmt);
                        w.WriteLine($"{targetVar} = {EmitScalarParse(coreAssembly, targetType, "__txt")};");
                    }
                }
            }
            else if (unwrapped is INamedTypeSymbol nestedSym && planByType.TryGetValue(nestedSym, out int nIdx) && readSet.Contains(nIdx))
            {
                if (polyReadDerived.ContainsKey(nIdx))
                {
                    w.WriteLine($"var __nv = __xmlDcReadPoly_{nIdx}(ref r, {depthExpr});");
                    w.WriteIf("__nv is null", failStmt);
                    w.WriteLine($"{targetVar} = __nv;");
                }
                else
                {
                    bool allowEmptyNested = !plans[nIdx].Members.Exists(cm => cm.IsRequired);
                    bool isStructVal = structModels.Contains(nIdx);
                    bool hasNestedBuffers = concreteHasBuffers.Contains(nIdx);
                    w.WriteIf($"r.HasAttributes || r.StructuralError{(allowEmptyNested ? "" : " || r.IsSelfClosing")}", failStmt);
                    if (allowEmptyNested)
                    {
                        if (isStructVal)
                            w.WriteIf("r.IsSelfClosing", $"{targetVar} = default(__xmlDcPending_{nIdx.ToString(CultureInfo.InvariantCulture)});");
                        else
                            w.WriteIf("r.IsSelfClosing", $"{targetVar} = new __xmlDcPending_{nIdx.ToString(CultureInfo.InvariantCulture)}();");
                        using (w.Else())
                        {
                            if (isStructVal && hasNestedBuffers)
                            {
                                w.WriteLine($"__xmlDcPending_{nIdx} __nv = default;");
                                using (w.Try())
                                {
                                    w.WriteIf($"!__xmlDcRead_{nIdx.ToString(CultureInfo.InvariantCulture)}(ref r, out __nv, {depthExpr})", failStmt);
                                    w.WriteLine($"{targetVar} = __nv;");
                                }
                                using (w.Catch())
                                    w.WriteLine("__nv.Dispose(); throw;");
                            }
                            else if (isStructVal)
                            {
                                w.WriteIf($"!__xmlDcRead_{nIdx.ToString(CultureInfo.InvariantCulture)}(ref r, out var __nv, {depthExpr})", failStmt);
                                w.WriteLine($"{targetVar} = __nv;");
                            }
                            else
                            {
                                w.WriteLine($"var __nv = __xmlDcRead_{nIdx}(ref r, {depthExpr});");
                                w.WriteIf("__nv is null", failStmt);
                                w.WriteLine($"{targetVar} = __nv;");
                            }
                        }
                    }
                    else if (isStructVal && hasNestedBuffers)
                    {
                        w.WriteLine($"__xmlDcPending_{nIdx} __nv = default;");
                        using (w.Try())
                        {
                            w.WriteIf($"!__xmlDcRead_{nIdx.ToString(CultureInfo.InvariantCulture)}(ref r, out __nv, {depthExpr})", failStmt);
                            w.WriteLine($"{targetVar} = __nv;");
                        }
                        using (w.Catch())
                            w.WriteLine("__nv.Dispose(); throw;");
                    }
                    else if (isStructVal)
                    {
                        w.WriteIf($"!__xmlDcRead_{nIdx.ToString(CultureInfo.InvariantCulture)}(ref r, out var __nv, {depthExpr})", failStmt);
                        w.WriteLine($"{targetVar} = __nv;");
                    }
                    else
                    {
                        w.WriteLine($"var __nv = __xmlDcRead_{nIdx}(ref r, {depthExpr});");
                        w.WriteIf("__nv is null", failStmt);
                        w.WriteLine($"{targetVar} = __nv;");
                    }
                }
            }
        }
    }
}
