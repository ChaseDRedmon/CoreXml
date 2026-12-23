using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const int MaxClosedGenericNestingDepth = 16;
    private const int MaxFastEnumMembers = 256;

    private static readonly System.Buffers.SearchValues<char> s_enumSafeAsciiChars = System.Buffers.SearchValues.Create(
        " !#$%()*+,-./0123456789:;=?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~");

    private enum FastReadConstructionKind
    {
        Unsupported = 0,
        DirectParameterless = 1,
        PreserveInitOnlyUnsafe = 2,
        ScalarCtorOrInitializer = 3,
    }

    private readonly struct FastReadConstructionPlan
    {
        public FastReadConstructionKind Kind { get; }
        public IMethodSymbol? Constructor { get; }
        public IPropertySymbol[] Initializers { get; }
        public bool UsesUnsafeConstructor { get; }

        public FastReadConstructionPlan(
            FastReadConstructionKind kind,
            IMethodSymbol? constructor,
            IPropertySymbol[] initializers,
            bool usesUnsafeConstructor)
        {
            Kind = kind;
            Constructor = constructor;
            Initializers = initializers;
            UsesUnsafeConstructor = usesUnsafeConstructor;
        }
    }

    private sealed class FastEnumMember
    {
        public string WireName { get; }
        public long RawValue { get; }
        public bool IsPrimaryValue { get; }

        public FastEnumMember(string wireName, long rawValue, bool isPrimaryValue)
        {
            WireName = wireName;
            RawValue = rawValue;
            IsPrimaryValue = isPrimaryValue;
        }
    }

    private sealed class FastEnumPlan
    {
        public INamedTypeSymbol EnumType { get; }
        public SpecialType UnderlyingSpecialType { get; }
        public string WriteDisplay { get; }
        public string ShortName { get; }
        public FastEnumMember[] Members { get; }

        public FastEnumPlan(
            INamedTypeSymbol enumType,
            SpecialType underlyingSpecialType,
            string writeDisplay,
            string shortName,
            FastEnumMember[] members)
        {
            EnumType = enumType;
            UnderlyingSpecialType = underlyingSpecialType;
            WriteDisplay = writeDisplay;
            ShortName = shortName;
            Members = members;
        }
    }

    private static string GetFastRoot(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        GetPolymorphicOrGenericRoot(coreAssembly, model);

    private static bool IsPubliclyVisibleTypeTree(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
            return IsPubliclyVisibleTypeTree(array.ElementType);
        if (type is not INamedTypeSymbol named)
            return false;
        for (INamedTypeSymbol? cur = named; cur is not null; cur = cur.ContainingType)
        {
            if (cur.DeclaredAccessibility != Accessibility.Public)
                return false;
            var args = cur.TypeArguments;
            for (int i = 0; i < args.Length; i++)
            {
                if (!IsPubliclyVisibleTypeTree(args[i]))
                    return false;
            }
        }
        return true;
    }

    private static int GenericNestingDepth(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
            return 1 + GenericNestingDepth(array.ElementType);
        if (type is not INamedTypeSymbol named)
            return 0;
        var allArgs = CollectAllTypeArguments(named);
        if (allArgs.Count == 0)
            return 0;
        int maxChild = 0;
        for (int i = 0; i < allArgs.Count; i++)
        {
            int d = GenericNestingDepth(allArgs[i]);
            if (d > maxChild)
                maxChild = d;
        }
        return 1 + maxChild;
    }

    /// <summary>
    /// Detects non-regular / potentially infinitely growing generic definitions (for example
    /// <c>Growing&lt;T&gt; -&gt; Growing&lt;List&lt;T&gt;&gt;</c> or <c>Outer&lt;T&gt;.Nested -&gt; Outer&lt;List&lt;T&gt;&gt;.Nested</c>
    /// or mutual cycles <c>A&lt;T&gt; -&gt; B&lt;List&lt;T&gt;&gt; -&gt; A&lt;U&gt;</c>) without expanding closed instantiations.
    /// </summary>
    private static bool IsNonRegularGeneric(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model)
    {
        if (!model.IsGenericType)
            return false;
        if (GenericNestingDepth(model) > MaxClosedGenericNestingDepth)
            return true;

        var rootDef = model.OriginalDefinition;
        var edges = new Dictionary<INamedTypeSymbol, List<(INamedTypeSymbol Target, bool IsGrowing)>>(SymbolEqualityComparer.Default);
        var queue = new Queue<INamedTypeSymbol>();
        var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        visited.Add(rootDef);
        queue.Enqueue(rootDef);

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            var list = new List<(INamedTypeSymbol Target, bool IsGrowing)>();
            edges[cur] = list;

            foreach (var p in ReadableProperties(coreAssembly, cur))
            {
                if (GetKind(coreAssembly, p) is null)
                    continue;
                CollectGenericEdges(module, p.Type, list, visited, queue);
                var pf = PropertyFactsCache.Get(p, coreAssembly);
                for (int r = 0; r < pf.ArrayItemRules.Length; r++)
                {
                    if (pf.ArrayItemRules[r].ItemType is { } ruleType)
                        CollectGenericEdges(module, ruleType, list, visited, queue);
                }
                if (TryAnalyzeChoice(coreAssembly, module, cur, p, p.Type, out GeneratedChoicePlan? choicePlan, out _) && choicePlan is not null)
                {
                    for (int bIdx = 0; bIdx < choicePlan.Branches.Length; bIdx++)
                        CollectGenericEdges(module, choicePlan.Branches[bIdx].BranchType, list, visited, queue);
                }
            }
            foreach (var f in AllMappedFields(coreAssembly, cur))
            {
                CollectGenericEdges(module, f.Type, list, visited, queue);
                foreach (var rule in GetMemberArrayItemRules(coreAssembly, f))
                {
                    if (rule.ItemType is { } ruleType)
                        CollectGenericEdges(module, ruleType, list, visited, queue);
                }
                if (IsExplicitlyIncludedField(coreAssembly, f) &&
                    TryAnalyzeChoice(coreAssembly, module, cur, f, f.Type, out GeneratedChoicePlan? fChoicePlan, out _) && fChoicePlan is not null)
                {
                    for (int bIdx = 0; bIdx < fChoicePlan.Branches.Length; bIdx++)
                        CollectGenericEdges(module, fChoicePlan.Branches[bIdx].BranchType, list, visited, queue);
                }
            }
            var mixedMembers = ModelSymbolCache.Get(cur).GetCoreFacts(coreAssembly).MixedContentMembers;
            for (int mIdx = 0; mIdx < mixedMembers.Length; mIdx++)
            {
                if (TryExtractMixedContentBranches(coreAssembly, mixedMembers[mIdx], out var mixedBranches, out _, out _))
                {
                    for (int bIdx = 0; bIdx < mixedBranches.Length; bIdx++)
                        CollectGenericEdges(module, mixedBranches[bIdx].BranchType, list, visited, queue);
                }
            }

            // Traverse polymorphic derived types ([XmlDerivedType], [XmlInclude], closed hierarchies) so
            // growing cycles routed through an abstract/polymorphic generic base cannot escape detection.
            var coreCache = CoreAssemblyCache.Get(coreAssembly);
            var derivedAttr = coreCache.GetType(DerivedTypeAttributeName);
            var includeAttr = coreCache.GetType(Include);
            var curAttrs = cur.GetAttributes();
            for (int aIdx = 0; aIdx < curAttrs.Length; aIdx++)
            {
                var ac = curAttrs[aIdx].AttributeClass;
                if (ac is null) continue;
                bool isPolyAttr = (derivedAttr is not null && SymbolEqualityComparer.Default.Equals(ac, derivedAttr)) ||
                                  (includeAttr is not null && SymbolEqualityComparer.Default.Equals(ac, includeAttr));
                if (!isPolyAttr || curAttrs[aIdx].ConstructorArguments.Length == 0 ||
                    curAttrs[aIdx].ConstructorArguments[0].Value is not INamedTypeSymbol rawDerived)
                    continue;

                if (rawDerived.IsUnboundGenericType)
                {
                    var targetDef = rawDerived.OriginalDefinition;
                    list.Add((targetDef, false));
                    if (visited.Add(targetDef))
                        queue.Enqueue(targetDef);
                }
                else if (rawDerived.IsGenericType)
                {
                    CollectGenericEdges(module, rawDerived, list, visited, queue);
                }
            }
            if (TryGetClosedDerivedSymbols(module, cur, out INamedTypeSymbol[]? closedDerived) && closedDerived is not null)
            {
                for (int dIdx = 0; dIdx < closedDerived.Length; dIdx++)
                {
                    var cd = closedDerived[dIdx];
                    if (cd.IsGenericType)
                    {
                        var targetDef = cd.OriginalDefinition;
                        list.Add((targetDef, false));
                        if (visited.Add(targetDef))
                            queue.Enqueue(targetDef);
                    }
                }
            }

            // Traverse generic C# [Union] single-parameter case constructors.
            if (IsCSharpUnion(module, cur))
            {
                var ctors = cur.InstanceConstructors;
                for (int cIdx = 0; cIdx < ctors.Length; cIdx++)
                {
                    var ctor = ctors[cIdx];
                    if (ctor.DeclaredAccessibility == Accessibility.Public && ctor.Parameters.Length == 1)
                        CollectGenericEdges(module, ctor.Parameters[0].Type, list, visited, queue);
                }
            }
        }

        // A growing edge (u -> v) causes unbounded expansion iff v can reach u in the generic definition graph.
        foreach (var kvp in edges)
        {
            var u = kvp.Key;
            var targets = kvp.Value;
            for (int i = 0; i < targets.Count; i++)
            {
                if (!targets[i].IsGrowing)
                    continue;
                if (CanReachGenericDef(targets[i].Target, u, edges))
                    return true;
            }
        }
        return false;

        static void CollectGenericEdges(
            IModuleSymbol module,
            ITypeSymbol type,
            List<(INamedTypeSymbol Target, bool IsGrowing)> list,
            HashSet<INamedTypeSymbol> visited,
            Queue<INamedTypeSymbol> queue)
        {
            if (type is IArrayTypeSymbol arr)
            {
                CollectGenericEdges(module, arr.ElementType, list, visited, queue);
                return;
            }
            if (type is not INamedTypeSymbol nt)
                return;

            var allArgs = CollectAllTypeArguments(nt);
            if (nt.IsGenericType && IsOpenGeneric(nt))
            {
                bool isFrameworkWrapper =
                    nt.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
                    TryCollection(module, nt, out _, out _) ||
                    TryAsyncEnumerable(module, nt, out _);
                if (!isFrameworkWrapper)
                {
                    bool isGrowing = false;
                    for (int i = 0; i < allArgs.Count; i++)
                    {
                        ITypeSymbol arg = allArgs[i];
                        if (arg is not ITypeParameterSymbol && IsOpenGeneric(arg))
                            isGrowing = true;
                    }
                    var targetDef = nt.OriginalDefinition;
                    list.Add((targetDef, isGrowing));
                    if (visited.Add(targetDef))
                        queue.Enqueue(targetDef);
                }
            }

            for (int i = 0; i < allArgs.Count; i++)
                CollectGenericEdges(module, allArgs[i], list, visited, queue);
        }

        static bool CanReachGenericDef(
            INamedTypeSymbol start,
            INamedTypeSymbol goal,
            Dictionary<INamedTypeSymbol, List<(INamedTypeSymbol Target, bool IsGrowing)>> edges)
        {
            if (SymbolEqualityComparer.Default.Equals(start, goal))
                return true;
            var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default) { start };
            var stack = new Stack<INamedTypeSymbol>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (!edges.TryGetValue(node, out var next))
                    continue;
                for (int i = 0; i < next.Count; i++)
                {
                    var target = next[i].Target;
                    if (SymbolEqualityComparer.Default.Equals(target, goal))
                        return true;
                    if (seen.Add(target))
                        stack.Push(target);
                }
            }
            return false;
        }
    }

    private static bool IsShadowedByDerivedMember(INamedTypeSymbol model, IPropertySymbol property)
    {
        if (SymbolEqualityComparer.Default.Equals(property.ContainingType, model))
            return false;
        for (INamedTypeSymbol? cur = model;
             cur is not null && !SymbolEqualityComparer.Default.Equals(cur, property.ContainingType);
             cur = cur.BaseType)
        {
            if (cur.GetMembers(property.Name).Length > 0)
                return true;
        }
        return false;
    }

    private static string FormatFastPropertyAccess(INamedTypeSymbol model, IPropertySymbol property, string receiverExpr)
    {
        string escaped = Escape(property.Name);
        if (!IsShadowedByDerivedMember(model, property))
            return receiverExpr + "." + escaped;
        string declaring = property.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return "((" + declaring + ")" + receiverExpr + ")." + escaped;
    }

    private static bool IsEffectivelyRequired(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        IPropertySymbol property,
        bool contextPreserveInitOnly)
    {
        if (Find(coreAssembly, property, Required) is not null)
            return true;
        if (!property.IsRequired)
            return false;
        if (contextPreserveInitOnly)
            return true;
        var ctor = ScalarConstructor(coreAssembly, module, model, out _, contextPreserveInitOnly);
        return ctor is not null && !SetsRequiredMembers(ctor);
    }

    private static bool HasEffectiveRequiredMember(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly)
    {
        foreach (var pr in Properties(model))
        {
            if (GetKind(coreAssembly, pr) is null)
                continue;
            if (IsEffectivelyRequired(coreAssembly, module, model, pr, contextPreserveInitOnly))
                return true;
        }
        return false;
    }

    private static FastReadConstructionPlan AnalyzeFastReadConstruction(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly)
    {
        if (AllFields(model).Any(f => f.IsRequired))
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);

        var scalarCtor = ScalarConstructor(coreAssembly, module, model, out _, contextPreserveInitOnly);
        if (scalarCtor is not null)
        {
            if (contextPreserveInitOnly)
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);
            if (scalarCtor.DeclaredAccessibility != Accessibility.Public || scalarCtor.IsVararg || IsObsolete(scalarCtor))
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);
            if (scalarCtor.Parameters.Any(IsByRefParameter))
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);
            if (NeedsUnsafeConstructorAccessor(model, scalarCtor, preserveInitOnly: false))
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);

            var initializers = Initializers(coreAssembly, model, scalarCtor, preserveInitOnly: false);
            for (int i = 0; i < initializers.Length; i++)
            {
                if (NeedsUnsafeInitializerSetter(initializers[i]) || IsShadowedByDerivedMember(model, initializers[i]))
                    return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);
            }
            return new FastReadConstructionPlan(FastReadConstructionKind.ScalarCtorOrInitializer, scalarCtor, initializers, false);
        }

        if (model.InstanceConstructors.Any(c => Find(coreAssembly, c, Constructor) is not null))
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);

        var zero = model.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0 &&
            c.DeclaredAccessibility == Accessibility.Public && !c.IsVararg && !IsObsolete(c));
        if (zero is null)
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);

        bool hasRequired = AllProperties(model).Any(p => p.IsRequired);
        bool hasInitOnly = Properties(model).Any(p => GetKind(coreAssembly, p) is not null && p.SetMethod?.IsInitOnly == true);

        if (!hasRequired && !hasInitOnly)
            return new FastReadConstructionPlan(FastReadConstructionKind.DirectParameterless, zero, [], false);

        if (!contextPreserveInitOnly)
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);

        bool useUnsafeCtor = NeedsUnsafeConstructorAccessor(model, zero, preserveInitOnly: true);
        // Verify every required property is a mapped readable property with a public setter (init or set).
        var mappedSet = new HashSet<IPropertySymbol>(
            Properties(model).Where(p => GetKind(coreAssembly, p) is not null),
            SymbolEqualityComparer.Default);
        foreach (var p in AllProperties(model))
        {
            if (p.IsRequired && (!mappedSet.Contains(p) || p.SetMethod is not { DeclaredAccessibility: Accessibility.Public }))
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);
        }
        return new FastReadConstructionPlan(FastReadConstructionKind.PreserveInitOnlyUnsafe, zero, [], useUnsafeCtor);
    }

    private static bool TryAnalyzeFastEnum(IAssemblySymbol coreAssembly, INamedTypeSymbol enumType, out FastEnumPlan? plan)
    {
        plan = null;
        if (enumType.TypeKind != TypeKind.Enum || enumType.IsGenericType || !IsPubliclyVisibleTypeTree(enumType))
            return false;
        if (FindDirectAttributeOrSubclass(coreAssembly, enumType, ConverterAttr) is not null)
            return false;
        foreach (var attr in enumType.GetAttributes())
        {
            if (BindingCache.HasMetadataName(attr.AttributeClass, "System", "FlagsAttribute"))
                return false;
        }
        if (enumType.EnumUnderlyingType is not { } underlying)
            return false;
        SpecialType underlyingSpecial = underlying.SpecialType;
        if (underlyingSpecial is not (SpecialType.System_SByte or SpecialType.System_Byte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or
            SpecialType.System_Int64 or SpecialType.System_UInt64))
            return false;

        if (ValidateEnumType(coreAssembly, enumType) is not null)
            return false;

        var stxEnumAttr = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.XmlEnumAttribute");
        var members = new List<FastEnumMember>();
        var seenValues = new HashSet<long>();

        foreach (var member in enumType.GetMembers())
        {
            if (member is not IFieldSymbol field || !field.IsStatic || !field.HasConstantValue ||
                field.DeclaredAccessibility != Accessibility.Public)
                continue;

            object? rawObj = field.ConstantValue;
            if (rawObj is null)
                return false;

            long rawInt64;
            if (underlyingSpecial == SpecialType.System_UInt64)
            {
                ulong ul = Convert.ToUInt64(rawObj, CultureInfo.InvariantCulture);
                if (ul > long.MaxValue)
                    return false;
                rawInt64 = (long)ul;
            }
            else
            {
                rawInt64 = Convert.ToInt64(rawObj, CultureInfo.InvariantCulture);
            }

            string wireName = field.Name;
            AttributeData? active = null;
            foreach (var attr in field.GetAttributes())
            {
                var ac = attr.AttributeClass;
                if (ac is null) continue;
                if ((stxEnumAttr is not null && SymbolEqualityComparer.Default.Equals(ac, stxEnumAttr)) ||
                    IsBclXmlAttr(ac, "XmlEnumAttribute"))
                {
                    active = attr;
                    break;
                }
            }
            if (active is not null)
            {
                string? overrideName = null;
                if (active.ConstructorArguments.Length == 1 && active.ConstructorArguments[0].Value is string ctorName)
                    overrideName = ctorName;
                foreach (var arg in active.NamedArguments)
                {
                    if (string.Equals(arg.Key, "Name", StringComparison.Ordinal))
                    {
                        overrideName = arg.Value.Value as string;
                        break;
                    }
                }
                if (overrideName is not null)
                    wireName = overrideName;
            }

            if (wireName.Length is 0 or > 64 || wireName.AsSpan().ContainsAnyExcept(s_enumSafeAsciiChars))
                return false;

            bool isPrimary = seenValues.Add(rawInt64);
            members.Add(new FastEnumMember(wireName, rawInt64, isPrimary));
            if (members.Count > MaxFastEnumMembers)
                return false;
        }

        if (members.Count == 0)
            return false;

        string writeDisplay = BuildClrEnumWriteDisplay(enumType);
        plan = new FastEnumPlan(enumType, underlyingSpecial, writeDisplay, enumType.MetadataName, members.ToArray());
        return true;
    }

    private static string BuildClrEnumWriteDisplay(INamedTypeSymbol enumType)
    {
        var parts = new List<string>();
        for (INamedTypeSymbol? cur = enumType; cur is not null; cur = cur.ContainingType)
            parts.Add(cur.MetadataName);
        for (INamespaceSymbol? ns = enumType.ContainingNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
            parts.Add(ns.MetadataName);
        parts.Reverse();
        return string.Join('.', parts);
    }

    private static string FormatEnumUnderlyingKeyword(SpecialType underlying) => underlying switch
    {
        SpecialType.System_SByte => "sbyte",
        SpecialType.System_Byte => "byte",
        SpecialType.System_Int16 => "short",
        SpecialType.System_UInt16 => "ushort",
        SpecialType.System_Int32 => "int",
        SpecialType.System_UInt32 => "uint",
        SpecialType.System_Int64 => "long",
        SpecialType.System_UInt64 => "ulong",
        _ => "long"
    };

    private static string FormatEnumCaseConstant(INamedTypeSymbol enumType, SpecialType underlying, long rawValue)
    {
        string full = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string num = underlying switch
        {
            SpecialType.System_SByte => rawValue.ToString(CultureInfo.InvariantCulture),
            SpecialType.System_Byte => rawValue.ToString(CultureInfo.InvariantCulture),
            SpecialType.System_Int16 => rawValue.ToString(CultureInfo.InvariantCulture),
            SpecialType.System_UInt16 => rawValue.ToString(CultureInfo.InvariantCulture),
            SpecialType.System_Int32 => rawValue.ToString(CultureInfo.InvariantCulture),
            SpecialType.System_UInt32 => ((uint)rawValue).ToString(CultureInfo.InvariantCulture) + "U",
            SpecialType.System_Int64 => rawValue == long.MinValue ? "long.MinValue" : rawValue.ToString(CultureInfo.InvariantCulture) + "L",
            SpecialType.System_UInt64 => ((ulong)rawValue).ToString(CultureInfo.InvariantCulture) + "UL",
            _ => rawValue.ToString(CultureInfo.InvariantCulture)
        };
        return "(" + full + ")(" + num + ")";
    }

    private static List<FastEnumPlan> CollectFastEnums(IAssemblySymbol coreAssembly, IModuleSymbol module, IEnumerable<INamedTypeSymbol> models)
    {
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var result = new List<FastEnumPlan>();

        void TryAdd(ITypeSymbol type)
        {
            var t = UnwrapNullable(coreAssembly, type);
            if (t is IArrayTypeSymbol arr && !IsByteArray(arr))
                t = UnwrapNullable(coreAssembly, arr.ElementType);
            else if (t is INamedTypeSymbol listed && IsSupportedCollectionType(module, listed))
                t = UnwrapNullable(coreAssembly, listed.TypeArguments[0]);

            if (t is INamedTypeSymbol named && named.TypeKind == TypeKind.Enum && seen.Add(named) &&
                TryAnalyzeFastEnum(coreAssembly, named, out var plan) && plan is not null)
            {
                result.Add(plan);
            }
        }

        foreach (var m in models)
        {
            foreach (var p in Properties(m))
            {
                if (GetKind(coreAssembly, p) is null)
                    continue;
                TryAdd(p.Type);
            }
        }
        return result;
    }

    private static void EmitFastWriteEnumHelpers(StringBuilder b, IReadOnlyList<FastEnumPlan> enums, bool supportsUtf8Literals)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            string underlyingKw = FormatEnumUnderlyingKeyword(plan.UnderlyingSpecialType);
            b.Append("private static void __WriteEnumUtf8_").Append(simple)
                .Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(full).AppendLine(" __v) {");
            b.AppendLine("switch (__v) {");
            for (int m = 0; m < plan.Members.Length; m++)
            {
                var mem = plan.Members[m];
                if (!mem.IsPrimaryValue)
                    continue;
                b.Append("case ").Append(FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue))
                    .Append(": sb.Write(").Append(Utf8BytesExpr(mem.WireName, supportsUtf8Literals)).AppendLine("); return;");
            }
            if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
            {
                b.Append("default: if ((ulong)__v > (ulong)long.MaxValue) throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\"); throw new global::System.InvalidOperationException(\"Instance validation error: '\" + ((ulong)__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for ")
                    .Append(EscapeForDoubleQuotedString(plan.WriteDisplay)).AppendLine(".\");");
            }
            else
                b.Append("default: throw new global::System.InvalidOperationException(\"Instance validation error: '\" + ((")
                    .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for ")
                    .Append(EscapeForDoubleQuotedString(plan.WriteDisplay)).AppendLine(".\");");
            b.AppendLine("}");
            b.AppendLine("}");
        }
    }

    private static void EmitCoreWriteEnumHelpers(StringBuilder b, IReadOnlyList<FastEnumPlan> enums)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            string underlyingKw = FormatEnumUnderlyingKeyword(plan.UnderlyingSpecialType);
            b.Append("private static string __FormatEnum_").Append(simple).Append('(').Append(full).AppendLine(" __v) => __v switch {");
            for (int m = 0; m < plan.Members.Length; m++)
            {
                var mem = plan.Members[m];
                if (!mem.IsPrimaryValue)
                    continue;
                b.Append(FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue))
                    .Append(" => ").Append(Literal(mem.WireName)).AppendLine(",");
            }
            if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
                b.AppendLine("_ when (ulong)__v > (ulong)long.MaxValue => throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\"),");
            b.Append("_ => throw new global::System.InvalidOperationException(\"Instance validation error: '\" + ((")
                .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for ")
                .Append(EscapeForDoubleQuotedString(plan.WriteDisplay)).AppendLine(".\")");
            b.AppendLine("};");
        }
    }

    private static void EmitFastReadEnumHelpers(StringBuilder b, IReadOnlyList<FastEnumPlan> enums)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            b.Append("private static bool __TryParseEnum_").Append(simple)
                .Append("(string __s, out ").Append(full).AppendLine(" __v) {");
            b.AppendLine("switch (__s) {");
            for (int m = 0; m < plan.Members.Length; m++)
            {
                var mem = plan.Members[m];
                b.Append("case ").Append(Literal(mem.WireName)).Append(": __v = ")
                    .Append(FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue))
                    .AppendLine("; return true;");
            }
            b.AppendLine("default: __v = default; return false;");
            b.AppendLine("}");
            b.AppendLine("}");
        }
    }

    private static void EmitCoreReadEnumHelpers(StringBuilder b, IReadOnlyList<FastEnumPlan> enums)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            b.Append("private static ").Append(full).Append(" __ParseEnum_").Append(simple).AppendLine("(string __s) => __s switch {");
            for (int m = 0; m < plan.Members.Length; m++)
            {
                var mem = plan.Members[m];
                b.Append(Literal(mem.WireName)).Append(" => ")
                    .Append(FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue))
                    .AppendLine(",");
            }
            b.Append("_ => throw new global::System.InvalidOperationException(\"Instance validation error: '\" + __s + \"' is not a valid value for ")
                .Append(EscapeForDoubleQuotedString(plan.ShortName))
                .AppendLine(".\", new global::CoreXml.XmlProcessingException(\"Invalid XML enumeration value.\"))");
            b.AppendLine("};");
        }
    }

    private static string EscapeForDoubleQuotedString(string s) =>
        s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static bool IsFastEligibleEnum(IAssemblySymbol coreAssembly, INamedTypeSymbol named) =>
        named.TypeKind == TypeKind.Enum && TryAnalyzeFastEnum(coreAssembly, named, out _);

    private static bool IsWriteSupportedScalarOrEnum(IAssemblySymbol coreAssembly, INamedTypeSymbol named, bool extendedWriteScalars) =>
        IsWriteSupportedScalar(coreAssembly, named, extendedWriteScalars) || IsFastEligibleEnum(coreAssembly, named);

    private static bool IsReadSupportedScalarOrEnum(IAssemblySymbol coreAssembly, INamedTypeSymbol named) =>
        IsReadSupportedScalar(coreAssembly, named) || IsFastEligibleEnum(coreAssembly, named);
}
