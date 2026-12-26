using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
    internal sealed class FastUnionReadCase
    {
        internal readonly XmlUnionCaseInfo CaseInfo;
        internal readonly Type CaseType;
        internal readonly Type ActualCaseType;
        internal readonly string Name;
        internal readonly byte[] NameUtf8;
        internal readonly string NamespaceUri;
        internal readonly bool IsNullable;
        internal readonly FastReadProp? TaggedValueProp;
        // Direct (DiscriminatorAttribute) case representation:
        internal readonly FastScalarKind DirectScalar;
        internal readonly FastReadPlan? DirectChildPlan;
        internal readonly FastReadProp? DirectLeafConverterProp;

        internal FastUnionReadCase(
            XmlUnionCaseInfo caseInfo,
            FastReadProp? taggedValueProp,
            FastScalarKind directScalar,
            FastReadPlan? directChildPlan,
            FastReadProp? directLeafConverterProp)
        {
            CaseInfo = caseInfo;
            CaseType = caseInfo.CaseType;
            ActualCaseType = Nullable.GetUnderlyingType(caseInfo.CaseType) ?? caseInfo.CaseType;
            Name = caseInfo.Name;
            NameUtf8 = Encoding.UTF8.GetBytes(caseInfo.Name);
            NamespaceUri = caseInfo.NamespaceUri;
            IsNullable = caseInfo.IsNullable;
            TaggedValueProp = taggedValueProp;
            DirectScalar = directScalar;
            DirectChildPlan = directChildPlan;
            DirectLeafConverterProp = directLeafConverterProp;
        }
    }

    internal sealed class FastFSharpUnionReadField
    {
        internal readonly int FieldIndex;
        internal readonly string XmlName;
        internal readonly byte[] XmlNameUtf8;
        internal readonly string NamespaceUri;
        internal readonly Type FieldType;
        internal readonly Type ActualType;
        internal readonly bool IsNullableValueType;
        internal readonly bool IsAttribute;
        internal readonly FastScalarKind AttrScalar;
        internal readonly FastReadProp? ElementProp;

        internal FastFSharpUnionReadField(
            int fieldIndex,
            string xmlName,
            string namespaceUri,
            Type fieldType,
            bool isAttribute,
            FastScalarKind attrScalar,
            FastReadProp? elementProp)
        {
            FieldIndex = fieldIndex;
            XmlName = xmlName;
            XmlNameUtf8 = Encoding.UTF8.GetBytes(xmlName);
            NamespaceUri = namespaceUri;
            FieldType = fieldType;
            ActualType = Nullable.GetUnderlyingType(fieldType) ?? fieldType;
            IsNullableValueType = ActualType != fieldType;
            IsAttribute = isAttribute;
            AttrScalar = attrScalar;
            ElementProp = elementProp;
        }
    }

    internal sealed class FastFSharpUnionReadCase
    {
        internal readonly string ClrName;
        internal readonly string XmlName;
        internal readonly byte[] XmlNameUtf8;
        internal readonly string NamespaceUri;
        internal readonly int TotalFieldCount;
        internal readonly Func<object?[], object> Construct;
        internal readonly FastFSharpUnionReadField[] AttrFields;
        internal readonly FastFSharpUnionReadField[] ElemFields;

        internal FastFSharpUnionReadCase(
            string clrName,
            string xmlName,
            string namespaceUri,
            int totalFieldCount,
            Func<object?[], object> construct,
            FastFSharpUnionReadField[] attrFields,
            FastFSharpUnionReadField[] elemFields)
        {
            ClrName = clrName;
            XmlName = xmlName;
            XmlNameUtf8 = Encoding.UTF8.GetBytes(xmlName);
            NamespaceUri = namespaceUri;
            TotalFieldCount = totalFieldCount;
            Construct = construct;
            AttrFields = attrFields;
            ElemFields = elemFields;
        }
    }

    internal sealed class FastUnionReadTable
    {
        internal readonly Type UnionType;
        internal readonly bool IsFSharp;
        internal readonly XmlUnionRepresentation Representation;
        internal readonly bool UseXsiType;
        internal readonly string DiscriminatorLocal;
        internal readonly byte[] DiscriminatorLocalUtf8;
        internal readonly string DiscriminatorNamespace;
        internal readonly Func<Type, object?, object>? CSharpConstructor;
        internal readonly Func<object>? DefaultValueFactory;
        internal readonly Type? FirstNullableCaseType;
        internal readonly FastUnionReadCase[] CSharpCases;
        internal readonly FastFSharpUnionReadCase[] FSharpCases;
        internal readonly Dictionary<string, FastUnionReadCase>? CSharpByToken;
        internal readonly Dictionary<string, FastUnionReadCase>? CSharpByTokenCI;
        internal readonly Dictionary<string, FastFSharpUnionReadCase>? FSharpByName;
        internal readonly Dictionary<string, FastFSharpUnionReadCase>? FSharpByNameCI;

        internal FastUnionReadTable(
            Type unionType,
            bool isFSharp,
            XmlUnionRepresentation representation,
            bool useXsiType,
            string discriminatorLocal,
            string discriminatorNamespace,
            Func<Type, object?, object>? csharpConstructor,
            Func<object>? defaultValueFactory,
            Type? firstNullableCaseType,
            FastUnionReadCase[] csharpCases,
            FastFSharpUnionReadCase[] fsharpCases)
        {
            UnionType = unionType;
            IsFSharp = isFSharp;
            Representation = representation;
            UseXsiType = useXsiType;
            DiscriminatorLocal = discriminatorLocal;
            DiscriminatorLocalUtf8 = Encoding.UTF8.GetBytes(discriminatorLocal);
            DiscriminatorNamespace = discriminatorNamespace;
            CSharpConstructor = csharpConstructor;
            DefaultValueFactory = defaultValueFactory;
            FirstNullableCaseType = firstNullableCaseType;
            CSharpCases = csharpCases;
            FSharpCases = fsharpCases;

            if (!isFSharp && csharpCases.Length > 8)
            {
                var map = new Dictionary<string, FastUnionReadCase>(csharpCases.Length, StringComparer.Ordinal);
                var mapCi = new Dictionary<string, FastUnionReadCase>(csharpCases.Length, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < csharpCases.Length; i++)
                {
                    map[csharpCases[i].Name] = csharpCases[i];
                    mapCi.TryAdd(csharpCases[i].Name, csharpCases[i]);
                }
                CSharpByToken = map;
                CSharpByTokenCI = mapCi;
            }
            if (isFSharp && fsharpCases.Length > 8)
            {
                var map = new Dictionary<string, FastFSharpUnionReadCase>(fsharpCases.Length, StringComparer.Ordinal);
                var mapCi = new Dictionary<string, FastFSharpUnionReadCase>(fsharpCases.Length, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < fsharpCases.Length; i++)
                {
                    map[fsharpCases[i].XmlName] = fsharpCases[i];
                    mapCi.TryAdd(fsharpCases[i].XmlName, fsharpCases[i]);
                }
                FSharpByName = map;
                FSharpByNameCI = mapCi;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastUnionReadCase? MatchCSharpTagged(ReadOnlySpan<byte> localName, string? ns, bool ignoreCase)
        {
            FastUnionReadCase[] cases = CSharpCases;
            for (int i = 0; i < cases.Length; i++)
            {
                FastUnionReadCase c = cases[i];
                if (SpanEqualsTag(localName, c.NameUtf8, ignoreCase) && NamespaceEquals(ns, c.NamespaceUri))
                    return c;
            }
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastUnionReadCase? MatchCSharpTagged(string localName, string ns, bool ignoreCase)
        {
            StringComparison comp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            FastUnionReadCase[] cases = CSharpCases;
            for (int i = 0; i < cases.Length; i++)
            {
                FastUnionReadCase c = cases[i];
                if (string.Equals(localName, c.Name, comp) &&
                    string.Equals(ns, c.NamespaceUri, StringComparison.Ordinal))
                {
                    return c;
                }
            }
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastUnionReadCase? MatchCSharpToken(string token, bool ignoreCase)
        {
            Dictionary<string, FastUnionReadCase>? map = ignoreCase ? CSharpByTokenCI : CSharpByToken;
            if (map is not null)
                return map.TryGetValue(token, out FastUnionReadCase? c) ? c : null;
            StringComparison comp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            FastUnionReadCase[] cases = CSharpCases;
            for (int i = 0; i < cases.Length; i++)
            {
                if (string.Equals(cases[i].Name, token, comp))
                    return cases[i];
            }
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastFSharpUnionReadCase? MatchFSharpTagged(ReadOnlySpan<byte> localName, string? ns, bool ignoreCase)
        {
            FastFSharpUnionReadCase[] cases = FSharpCases;
            for (int i = 0; i < cases.Length; i++)
            {
                FastFSharpUnionReadCase c = cases[i];
                if (SpanEqualsTag(localName, c.XmlNameUtf8, ignoreCase) && NamespaceEquals(ns, c.NamespaceUri))
                    return c;
            }
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastFSharpUnionReadCase? MatchFSharpTagged(string localName, string ns, bool ignoreCase)
        {
            StringComparison comp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            FastFSharpUnionReadCase[] cases = FSharpCases;
            for (int i = 0; i < cases.Length; i++)
            {
                FastFSharpUnionReadCase c = cases[i];
                if (string.Equals(localName, c.XmlName, comp) &&
                    string.Equals(ns, c.NamespaceUri, StringComparison.Ordinal))
                {
                    return c;
                }
            }
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastFSharpUnionReadCase? MatchFSharpToken(string token, bool ignoreCase)
        {
            Dictionary<string, FastFSharpUnionReadCase>? map = ignoreCase ? FSharpByNameCI : FSharpByName;
            if (map is not null)
                return map.TryGetValue(token, out FastFSharpUnionReadCase? c) ? c : null;
            StringComparison comp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            FastFSharpUnionReadCase[] cases = FSharpCases;
            for (int i = 0; i < cases.Length; i++)
            {
                if (string.Equals(cases[i].XmlName, token, comp))
                    return cases[i];
            }
            return null;
        }
    }

    private sealed class PendingUnion
    {
        internal readonly bool IsFSharp;
        internal readonly bool IsNilUnion;
        internal readonly FastUnionReadCase? CSharpCase;
        internal readonly PendingValue CSharpValue;
        internal readonly FastFSharpUnionReadCase? FSharpCase;
        internal readonly PendingValue[]? FSharpFieldValues;

        internal PendingUnion(FastUnionReadCase csharpCase, in PendingValue csharpValue)
        {
            IsFSharp = false;
            IsNilUnion = false;
            CSharpCase = csharpCase;
            CSharpValue = csharpValue;
        }

        internal PendingUnion(FastFSharpUnionReadCase fsharpCase, PendingValue[]? fsharpFieldValues)
        {
            IsFSharp = true;
            IsNilUnion = false;
            FSharpCase = fsharpCase;
            FSharpFieldValues = fsharpFieldValues;
        }

        private PendingUnion()
        {
            IsNilUnion = true;
        }

        internal static readonly PendingUnion NilSentinel = new();
    }

    // -------------------------------------------------------------------------
    // Shared Nil Semantics for Unions (Immediate, Deferred, CoreXmlReader)
    // -------------------------------------------------------------------------

    private static bool TryResolveNilForChildPlan(
        FastReadPlan? childPlan, Type declaredType, bool isNullableValueType, out object? nilValue)
    {
        nilValue = null;
        if (childPlan?.UnionTable is not { } table)
        {
            if (declaredType.IsValueType && !isNullableValueType)
                return false;
            return true;
        }

        // Reference-type unions (class C# unions and F# class DUs) and Nullable<TUnionStruct>
        // always deserialize xsi:nil="true" as null (matching XmlSerializer.Read.cs:376).
        if (!declaredType.IsValueType || isNullableValueType)
            return true;

        if (table.IsFSharp)
            return false;

        if (table.FirstNullableCaseType is { } nullableCaseType)
        {
            nilValue = table.CSharpConstructor!(nullableCaseType, null);
            return true;
        }

        if (table.DefaultValueFactory is not null)
        {
            nilValue = table.DefaultValueFactory();
            return true;
        }

        return true;
    }

    private static bool TryStageNilForChildPlan(
        FastReadPlan? childPlan, Type declaredType, bool isNullableValueType, out PendingObject? nilPending)
    {
        nilPending = null;
        if (childPlan?.UnionTable is not { } table)
        {
            if (declaredType.IsValueType && !isNullableValueType)
                return false;
            return true;
        }

        if (!declaredType.IsValueType || isNullableValueType)
            return true;

        if (table.IsFSharp)
            return false;

        if (table.FirstNullableCaseType is not null || table.DefaultValueFactory is not null)
        {
            nilPending = new PendingObject(childPlan, PendingUnion.NilSentinel);
            return true;
        }

        return true;
    }

    private static object? MaterializeNilUnion(FastReadPlan unionPlan)
    {
        FastUnionReadTable table = unionPlan.UnionTable!;
        if (table.FirstNullableCaseType is { } nullableCaseType)
            return table.CSharpConstructor!(nullableCaseType, null);
        if (table.DefaultValueFactory is not null)
            return table.DefaultValueFactory();
        return null;
    }

    private static object? ReadNilUnionFromCoreReader(
        FastReadPlan unionPlan, Type declaredType, CoreXmlReader reader, XmlSerializerOptions options)
    {
        ValidateCoreReaderNilDiscriminator(reader, options, isPolymorphicRoot: false);
        CoreXmlFastHelper.ConsumeNilElement(reader);

        if (!declaredType.IsValueType || Nullable.GetUnderlyingType(declaredType) is not null)
            return null;

        FastUnionReadTable table = unionPlan.UnionTable!;
        if (table.IsFSharp)
            CoreXmlFastHelper.ThrowNullCannotRepresent(reader, declaredType);

        if (table.FirstNullableCaseType is { } nullableCaseType)
            return table.CSharpConstructor!(nullableCaseType, null);

        if (table.DefaultValueFactory is not null)
            return table.DefaultValueFactory();

        return null;
    }

    // -------------------------------------------------------------------------
    // Union Read Plan Builder (C# [Union]/[XmlUnion] + F# Discriminated Unions)
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? BuildUnionReadPlan(
        XmlTypeInfo unionInfo,
        XmlSerializerOptions options,
        bool allowNested,
        PlanBuildSession session)
    {
        XmlUnionMetadata? meta = unionInfo.UnionMetadata;
        if (meta is null)
            return null;

        Type unionType = unionInfo.Type;
        if (unionType.ContainsGenericParameters)
            return null;
        if (!ReflectionFastCommon.TryHasNoRootConverter(unionType, options, unionInfo))
            return null;

        ResolvedUnionContract resolved;
        try { resolved = meta.Resolve(options); }
        catch { return null; }

        // Classifier / Unwrapped representation requires subtree capture + replay on Read -> general engine.
        if (resolved.ActiveClassifier is not null || resolved.Representation == XmlUnionRepresentation.Unwrapped)
            return null;

        string rootName = unionInfo.RootName.Name;
        string rootNs = unionInfo.RootName.Namespace;
        if (!ReflectionFastCommon.IsSafeName(rootName, out bool valid4e) || !ReflectionFastCommon.IsSafeNamespace(rootNs))
            return null;

        string discLocal = resolved.DiscriminatorAttributeName;
        string discNs = resolved.DiscriminatorNamespace;
        if (resolved.Representation == XmlUnionRepresentation.DiscriminatorAttribute)
        {
            if (!ReflectionFastCommon.IsSafeName(discLocal, out bool disc4e) || !ReflectionFastCommon.IsSafeNamespace(discNs))
                return null;
            valid4e &= disc4e;
        }

        if (session.UnionInProgress.TryGetValue(unionType, out FastReadPlan? activeCycle))
        {
            session.HasCycles = true;
            activeCycle.IsCyclicGraph = true;
            return activeCycle;
        }
        if (session.UnionCompleted.TryGetValue(unionType, out FastReadPlan? done))
            return done;

        bool aotInterpreted = !RuntimeFeature.IsDynamicCodeSupported || session.ForceDeferred;
        bool requiresDeferredMaterialization = aotInterpreted;
        bool hasXsiTypeUnion = resolved.Representation == XmlUnionRepresentation.DiscriminatorAttribute && resolved.UseXsiType;

        if (!meta.IsFSharpUnion)
        {
            if (meta.Constructor is null)
                return null;
            if (!aotInterpreted && !IsPureCSharpUnionConstructor(unionType, meta, resolved.Cases))
                requiresDeferredMaterialization = true;
        }

        var unionPlan = new FastReadPlan(
            unionType,
            rootName,
            rootNs,
            valid4e,
            session.UseDataContractDateTimeOffset,
            session.UseDataContractEnums,
            unionInfo.IsReference,
            unionInfo.UnmappedMemberHandling,
            hasDiscriminatorCaseInsensitiveCollision: false,
            isUnion: true);

        session.UnionInProgress.Add(unionType, unionPlan);
        try
        {
            int requiredMaxDepth = 1;
            bool hasNestedChildren = false;
            bool hasDateTimeOffset = false;
            bool hasEnums = false;
            bool hasIsReference = unionInfo.IsReference;
            bool hasDisallowInGraph = unionInfo.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow;
            bool hasLeafConverters = false;
            bool hasCaseInsensitiveCollision = false;
            bool hasPolymorphismInGraph = false;
            bool hasUnionInGraph = true;
            bool isCyclicGraph = false;
            bool hasDiscriminatorCiCollision = false;

            FastUnionReadTable? table;
            if (meta.FSharpPlan is { } fsPlan)
            {
                table = BuildFSharpUnionReadTable(
                    unionType, fsPlan, resolved, options, allowNested, session,
                    ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                    ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                    ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                    ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnion,
                    ref isCyclicGraph, ref hasDiscriminatorCiCollision);
            }
            else
            {
                table = BuildCSharpUnionReadTable(
                    unionType, meta, resolved, options, allowNested, session,
                    ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                    ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                    ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                    ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnion,
                    ref isCyclicGraph, ref hasDiscriminatorCiCollision);
            }

            if (table is null)
                return null;

            unionPlan.FinalizeUnionTable(
                table,
                valid4e,
                requiredMaxDepth,
                hasNestedChildren,
                hasDateTimeOffset,
                hasEnums,
                hasIsReference,
                hasDisallowInGraph,
                requiresDeferredMaterialization,
                hasLeafConverters,
                hasCaseInsensitiveCollision,
                hasPolymorphismInGraph,
                hasXsiTypeUnion,
                isCyclicGraph,
                hasDiscriminatorCiCollision);

            session.UnionCompleted[unionType] = unionPlan;
            session.AllPlans.Add(unionPlan);
            return unionPlan;
        }
        finally
        {
            session.UnionInProgress.Remove(unionType);
        }
    }

    [RequiresUnreferencedCode("Inspects C# union constructors to determine purity for immediate vs deferred deserialization.")]
    private static bool IsPureCSharpUnionConstructor(Type unionType, XmlUnionMetadata meta, IReadOnlyList<XmlUnionCaseInfo> cases)
    {
        Delegate? ctorDel = meta.Constructor;
        if (ctorDel is null)
            return false;
        Type? declaring = ctorDel.Method.DeclaringType;
        if (declaring != typeof(CSharpUnionMetadataBuilder) && declaring?.DeclaringType != typeof(CSharpUnionMetadataBuilder))
            return false;

        if (unionType.IsValueType)
        {
            ConstructorInfo? zeroCtor = unionType.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null);
            if (zeroCtor is not null && !IsPureConstructor(zeroCtor, new HashSet<MethodBase>()))
                return false;
        }

        for (int i = 0; i < cases.Count; i++)
        {
            ConstructorInfo? caseCtor = unionType.GetConstructor(BindingFlags.Public | BindingFlags.Instance, binder: null, [cases[i].CaseType], modifiers: null);
            if (caseCtor is null || !IsPureConstructor(caseCtor, new HashSet<MethodBase>(), allowParameters: true))
                return false;
        }

        return true;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastUnionReadTable? BuildCSharpUnionReadTable(
        Type unionType,
        XmlUnionMetadata meta,
        ResolvedUnionContract resolved,
        XmlSerializerOptions options,
        bool allowNested,
        PlanBuildSession session,
        ref bool valid4e,
        ref int requiredMaxDepth,
        ref bool hasNestedChildren,
        ref bool hasDateTimeOffset,
        ref bool hasEnums,
        ref bool hasIsReference,
        ref bool hasDisallowInGraph,
        ref bool requiresDeferredMaterialization,
        ref bool hasLeafConverters,
        ref bool hasCaseInsensitiveCollision,
        ref bool hasPolymorphismInGraph,
        ref bool hasUnionInGraph,
        ref bool hasXsiTypeUnionInGraph,
        ref bool isCyclicGraph,
        ref bool hasDiscriminatorCiCollision)
    {
        IReadOnlyList<XmlUnionCaseInfo> cases = resolved.Cases;
        if (cases.Count == 0)
            return null;

        var fastCases = new FastUnionReadCase[cases.Count];
        bool isTagged = resolved.Representation == XmlUnionRepresentation.Tagged;
        string discLocal = resolved.DiscriminatorAttributeName;
        string discNs = resolved.DiscriminatorNamespace;
        Dictionary<string, HashSet<string>>? caseNamesByNsCI = isTagged ? new Dictionary<string, HashSet<string>>(StringComparer.Ordinal) : null;
        HashSet<string>? discTokensCI = !isTagged ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;

        for (int i = 0; i < cases.Count; i++)
        {
            XmlUnionCaseInfo c = cases[i];
            if (!ReflectionFastCommon.IsSafeName(c.Name, out bool name4e) ||
                !ReflectionFastCommon.IsSafeNamespace(c.NamespaceUri))
            {
                return null;
            }
            valid4e &= name4e;

            if (isTagged)
            {
                if (!caseNamesByNsCI!.TryGetValue(c.NamespaceUri, out HashSet<string>? nsSet))
                {
                    nsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    caseNamesByNsCI[c.NamespaceUri] = nsSet;
                }
                if (!nsSet.Add(c.Name))
                    hasCaseInsensitiveCollision = true;
            }
            else if (!discTokensCI!.Add(c.Name))
            {
                hasCaseInsensitiveCollision = true;
                hasDiscriminatorCiCollision = true;
            }

            if (isTagged)
            {
                FastReadProp? taggedProp = TryBuildValueReadProp(
                    c.CaseType, c.Name, c.NamespaceUri, options, allowNested, session,
                    baseDepth: 2,
                    ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                    ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                    ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                    ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                    ref isCyclicGraph, ref hasDiscriminatorCiCollision);
                if (taggedProp is null)
                    return null;
                fastCases[i] = new FastUnionReadCase(c, taggedProp, FastScalarKind.None, null, null);
                continue;
            }

            // DiscriminatorAttribute representation: case lives directly on the union element.
            Type caseType = c.CaseType;
            Type actualCaseType = Nullable.GetUnderlyingType(caseType) ?? caseType;

            if (!ReflectionFastCommon.TryFindNonFastElementConverter(caseType, options, out bool hasConverter, allowNested))
                return null;
            if (hasConverter)
            {
                XmlConverter? conv;
                try { conv = options.FindConverter(caseType); }
                catch { return null; }
                if (conv is null || !ReflectionFastCommon.IsEligibleLeafConverter(conv))
                    return null;
                hasLeafConverters = true;
                requiresDeferredMaterialization = true;
                var leafProp = new FastReadProp(
                    FastPropKind.LeafConverter, FastScalarKind.None, actualCaseType != caseType,
                    c.Name, c.NamespaceUri, null, null, null, caseType, caseType, null, "Item", "", 0,
                    leafConverter: conv);
                fastCases[i] = new FastUnionReadCase(c, null, FastScalarKind.None, null, leafProp);
                continue;
            }

            FastScalarKind directScalar = ReflectionFastCommon.GetScalarKind(actualCaseType, session.UseDataContractEnums, session.UseDataContractDateTimeOffset);
            if (directScalar != FastScalarKind.None)
            {
                if (directScalar == FastScalarKind.DataContractDateTimeOffset)
                {
                    hasDateTimeOffset = true;
                    if (requiredMaxDepth < 2) requiredMaxDepth = 2;
                }
                else if (directScalar == FastScalarKind.DateTimeOffset)
                {
                    hasDateTimeOffset = true;
                }
                if (directScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum)
                    hasEnums = true;
                fastCases[i] = new FastUnionReadCase(c, null, directScalar, null, null);
                continue;
            }

            if (Scalar.IsSupported(caseType) || Scalar.IsSupported(actualCaseType))
                return null;
            if (!allowNested || !ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualCaseType, options))
                return null;

            FastReadPlan? casePlan = ResolveChildPlan(actualCaseType, options, session);
            if (casePlan is null)
                return null;

            // Nested unions and polymorphic base cases are not supported directly under DiscriminatorAttribute;
            // decline so the general engine enforces exact validation/dispatch semantics.
            if (casePlan.UnionTable is not null || casePlan.PolymorphicTable is not null)
                return null;

            // Check discriminator attribute conflict with case object's own attributes.
            if (discNs.Length == 0 && casePlan.HasAttributes)
            {
                FastReadAttr[] caseAttrs = casePlan.Attributes;
                for (int a = 0; a < caseAttrs.Length; a++)
                {
                    if (string.Equals(caseAttrs[a].Name, discLocal, StringComparison.Ordinal))
                        return null;
                    if (string.Equals(caseAttrs[a].Name, discLocal, StringComparison.OrdinalIgnoreCase))
                        hasDiscriminatorCiCollision = true;
                }
            }

            MergeChildPlanReadFlags(
                casePlan,
                ref valid4e, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                ref isCyclicGraph, ref hasDiscriminatorCiCollision);
            if (requiredMaxDepth < casePlan.RequiredMaxDepth) requiredMaxDepth = casePlan.RequiredMaxDepth;

            fastCases[i] = new FastUnionReadCase(c, null, FastScalarKind.None, casePlan, null);
        }

        return new FastUnionReadTable(
            unionType,
            isFSharp: false,
            resolved.Representation,
            resolved.UseXsiType,
            discLocal,
            discNs,
            meta.Constructor,
            meta.DefaultValueFactory,
            resolved.FirstNullableCase?.CaseType,
            fastCases,
            fsharpCases: []);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastUnionReadTable? BuildFSharpUnionReadTable(
        Type unionType,
        FSharpUnionPlan fsPlan,
        ResolvedUnionContract resolved,
        XmlSerializerOptions options,
        bool allowNested,
        PlanBuildSession session,
        ref bool valid4e,
        ref int requiredMaxDepth,
        ref bool hasNestedChildren,
        ref bool hasDateTimeOffset,
        ref bool hasEnums,
        ref bool hasIsReference,
        ref bool hasDisallowInGraph,
        ref bool requiresDeferredMaterialization,
        ref bool hasLeafConverters,
        ref bool hasCaseInsensitiveCollision,
        ref bool hasPolymorphismInGraph,
        ref bool hasUnionInGraph,
        ref bool hasXsiTypeUnionInGraph,
        ref bool isCyclicGraph,
        ref bool hasDiscriminatorCiCollision)
    {
        FSharpUnionCasePlan[] srcCases = fsPlan.Cases;
        if (srcCases.Length == 0)
            return null;

        bool isTagged = resolved.Representation == XmlUnionRepresentation.Tagged;
        string discLocal = resolved.DiscriminatorAttributeName;
        string discNs = resolved.DiscriminatorNamespace;
        var fastCases = new FastFSharpUnionReadCase[srcCases.Length];
        var fsCaseNamesCI = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int cIdx = 0; cIdx < srcCases.Length; cIdx++)
        {
            FSharpUnionCasePlan sc = srcCases[cIdx];
            if (sc.Fields.Length > 64)
                return null;
            if (!ReflectionFastCommon.IsSafeName(sc.XmlName, out bool case4e) ||
                !ReflectionFastCommon.IsSafeNamespace(sc.NamespaceUri))
            {
                return null;
            }
            valid4e &= case4e;
            if (!fsCaseNamesCI.Add(sc.XmlName))
            {
                hasCaseInsensitiveCollision = true;
                if (!isTagged)
                    hasDiscriminatorCiCollision = true;
            }
            if (isTagged && requiredMaxDepth < 2) requiredMaxDepth = 2;

            var attrFields = new List<FastFSharpUnionReadField>();
            var elemFields = new List<FastFSharpUnionReadField>();
            HashSet<string>? attrNamesCI = null;
            Dictionary<string, HashSet<string>>? elemNamesByNsCI = null;

            for (int f = 0; f < sc.Fields.Length; f++)
            {
                FSharpUnionFieldPlan sf = sc.Fields[f];
                if (!ReflectionFastCommon.IsSafeName(sf.XmlName, out bool f4e) ||
                    !ReflectionFastCommon.IsSafeNamespace(sf.NamespaceUri))
                {
                    return null;
                }
                valid4e &= f4e;

                if (sf.IsAttribute)
                {
                    if (sf.NamespaceUri.Length != 0)
                        return null;
                    if (!isTagged && discNs.Length == 0)
                    {
                        if (string.Equals(sf.XmlName, discLocal, StringComparison.Ordinal))
                            return null;
                        if (string.Equals(sf.XmlName, discLocal, StringComparison.OrdinalIgnoreCase))
                            hasDiscriminatorCiCollision = true;
                    }
                    if (!(attrNamesCI ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(sf.XmlName))
                        hasCaseInsensitiveCollision = true;

                    Type actualField = Nullable.GetUnderlyingType(sf.FieldType) ?? sf.FieldType;
                    FastScalarKind attrSk = ReflectionFastCommon.GetScalarKind(actualField, useDataContractEnums: false, useDataContractDateTimeOffset: false);
                    if (attrSk == FastScalarKind.None)
                        return null;
                    attrFields.Add(new FastFSharpUnionReadField(f, sf.XmlName, sf.NamespaceUri, sf.FieldType, isAttribute: true, attrSk, elementProp: null));
                }
                else
                {
                    elemNamesByNsCI ??= new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                    if (!elemNamesByNsCI.TryGetValue(sf.NamespaceUri, out HashSet<string>? nsSet))
                    {
                        nsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        elemNamesByNsCI[sf.NamespaceUri] = nsSet;
                    }
                    if (!nsSet.Add(sf.XmlName))
                        hasCaseInsensitiveCollision = true;

                    int fieldBaseDepth = isTagged ? 3 : 2;
                    FastReadProp? elemProp = TryBuildValueReadProp(
                        sf.FieldType, sf.XmlName, sf.NamespaceUri, options, allowNested, session,
                        baseDepth: fieldBaseDepth,
                        ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                        ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                        ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                        ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                        ref isCyclicGraph, ref hasDiscriminatorCiCollision);
                    if (elemProp is null)
                        return null;
                    elemFields.Add(new FastFSharpUnionReadField(f, sf.XmlName, sf.NamespaceUri, sf.FieldType, isAttribute: false, FastScalarKind.None, elemProp));
                }
            }

            fastCases[cIdx] = new FastFSharpUnionReadCase(
                sc.ClrName, sc.XmlName, sc.NamespaceUri, sc.Fields.Length, sc.Construct,
                attrFields.ToArray(), elemFields.ToArray());
        }

        return new FastUnionReadTable(
            unionType,
            isFSharp: true,
            resolved.Representation,
            resolved.UseXsiType,
            discLocal,
            discNs,
            csharpConstructor: null,
            defaultValueFactory: null,
            firstNullableCaseType: null,
            csharpCases: [],
            fsharpCases: fastCases);
    }

    // -------------------------------------------------------------------------
    // Immediate FastXmlReader Execution (C# & F# Unions)
    // -------------------------------------------------------------------------

    private static bool ReadUnionInterpreted(FastReadPlan unionPlan, ref FastXmlReader r, out object? result)
    {
        result = null;
        FastUnionReadTable table = unionPlan.UnionTable!;
        if (table.IsFSharp)
            return ReadFSharpUnionInterpreted(table, ref r, out result);

        if (table.Representation == XmlUnionRepresentation.Tagged)
        {
            if (r.HasDisallowedRoutineElementAttributes() || r.IsSelfClosing)
                return false;

            FastUnionReadCase? matchedCase = null;
            object? caseValue = null;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (matchedCase is not null)
                    return false; // Duplicate case child -> decline for exact diagnostic.
                if (!r.TryResolveElementTag(tagName, out ReadOnlySpan<byte> localName, out string? elemNs))
                    return false;
                matchedCase = table.MatchCSharpTagged(localName, elemNs, r.PropertyNameCaseInsensitive);
                if (matchedCase is null)
                    return false;
                if (!TryReadValuePropImmediate(matchedCase.TaggedValueProp!, matchedCase.IsNullable, ref r, out caseValue))
                    return false;
            }
            if (matchedCase is null)
                return false;
            result = table.CSharpConstructor!(matchedCase.CaseType, caseValue);
            return true;
        }

        // C# DiscriminatorAttribute
        if (!r.TryReadUnionDiscriminatorAttribute(table.UseXsiType, table.DiscriminatorLocalUtf8, table.DiscriminatorNamespace, out string? token))
            return false;
        FastUnionReadCase? discCase = table.MatchCSharpToken(token!, r.PropertyNameCaseInsensitive);
        if (discCase is null)
            return false;

        object? directVal;
        if (discCase.DirectLeafConverterProp is not null)
            return false;
        if (discCase.DirectScalar != FastScalarKind.None)
        {
            if (r.HasDisallowedRoutineElementAttributes())
                return false;
            if (!TryReadScalarElementBoxed(discCase.DirectScalar, discCase.ActualCaseType, ref r, out directVal))
                return false;
        }
        else
        {
            if (!ReadObjectDispatch(discCase.DirectChildPlan!, ref r, out directVal))
                return false;
        }
        result = table.CSharpConstructor!(discCase.CaseType, directVal);
        return true;
    }

    private static bool ReadFSharpUnionInterpreted(FastUnionReadTable table, ref FastXmlReader r, out object? result)
    {
        result = null;
        if (table.Representation == XmlUnionRepresentation.Tagged)
        {
            if (r.HasDisallowedRoutineElementAttributes() || r.IsSelfClosing)
                return false;

            FastFSharpUnionReadCase? matchedCase = null;
            object? constructed = null;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (matchedCase is not null)
                    return false;
                if (!r.TryResolveElementTag(tagName, out ReadOnlySpan<byte> localName, out string? elemNs))
                    return false;
                matchedCase = table.MatchFSharpTagged(localName, elemNs, r.PropertyNameCaseInsensitive);
                if (matchedCase is null)
                    return false;
                if (!ReadFSharpCaseInterpreted(matchedCase, ref r, out constructed))
                    return false;
            }
            if (matchedCase is null)
                return false;
            result = constructed;
            return true;
        }

        // F# DiscriminatorAttribute
        if (!r.TryReadUnionDiscriminatorAttribute(table.UseXsiType, table.DiscriminatorLocalUtf8, table.DiscriminatorNamespace, out string? token))
            return false;
        FastFSharpUnionReadCase? discCase = table.MatchFSharpToken(token!, r.PropertyNameCaseInsensitive);
        if (discCase is null)
            return false;
        return ReadFSharpCaseInterpreted(discCase, ref r, out result);
    }

    private static bool ReadFSharpCaseInterpreted(FastFSharpUnionReadCase caseEntry, ref FastXmlReader r, out object? result)
    {
        result = null;
        if (r.HasAttributes && r.IsNilElement())
            return false; // F# union case element cannot carry xsi:nil="true".
        if (r.StructuralError)
            return false;

        bool disallow = r.DisallowUnmappedOptions;
        bool ignoreCase = r.PropertyNameCaseInsensitive;
        if (caseEntry.AttrFields.Length == 0)
        {
            if (disallow && r.HasAttributes && r.HasDisallowedScalarAttribute())
                return false;
        }
        else if (r.HasAttributes && disallow && r.HasDisallowedPrefixedAttribute(allowXsiType: false))
        {
            return false;
        }

        object?[] fieldValues = caseEntry.TotalFieldCount == 0 ? [] : new object?[caseEntry.TotalFieldCount];
        ulong seenMask = 0;

        if (caseEntry.AttrFields.Length > 0 && r.HasAttributes)
        {
            FastFSharpUnionReadField[] attrFields = caseEntry.AttrFields;
            int attrCursor = r.AttributeStart;
            while (r.TryReadNextUnqualifiedAttribute(ref attrCursor, out ReadOnlySpan<byte> attrName, out ReadOnlySpan<byte> rawVal))
            {
                int matched = MatchFSharpFieldIndex(attrFields, attrName, elemNs: null, checkNs: false, ignoreCase);
                if (matched < 0)
                {
                    if (disallow) return false;
                    continue;
                }
                FastFSharpUnionReadField af = attrFields[matched];
                ulong bit = 1UL << af.FieldIndex;
                if ((seenMask & bit) != 0) return false;
                string raw = r.DecodeAttributeValue(rawVal);
                if (r.StructuralError || !TryParseScalarText(af.AttrScalar, af.ActualType, raw, ref r, out object? parsed))
                    return false;
                fieldValues[af.FieldIndex] = parsed;
                seenMask |= bit;
            }
            if (r.StructuralError) return false;
        }

        if (!r.IsSelfClosing)
        {
            FastFSharpUnionReadField[] elemFields = caseEntry.ElemFields;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (!r.TryResolveElementTag(tagName, out ReadOnlySpan<byte> localName, out string? elemNs))
                    return false;
                int matched = MatchFSharpFieldIndex(elemFields, localName, elemNs, checkNs: true, ignoreCase);
                if (matched < 0)
                {
                    if (disallow || !r.TrySkipElement(tagName)) return false;
                    continue;
                }
                FastFSharpUnionReadField ef = elemFields[matched];
                ulong bit = 1UL << ef.FieldIndex;
                if ((seenMask & bit) != 0) return false;
                seenMask |= bit;
                if (!TryReadValuePropImmediate(ef.ElementProp!, allowNil: true, ref r, out object? val))
                    return false;
                fieldValues[ef.FieldIndex] = val;
            }
        }

        result = caseEntry.Construct(fieldValues);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int MatchFSharpFieldIndex(
        FastFSharpUnionReadField[] fields, ReadOnlySpan<byte> localName, string? elemNs, bool checkNs, bool ignoreCase)
    {
        for (int i = 0; i < fields.Length; i++)
        {
            FastFSharpUnionReadField f = fields[i];
            if (SpanEqualsTag(localName, f.XmlNameUtf8, ignoreCase) &&
                (!checkNs || NamespaceEquals(elemNs, f.NamespaceUri)))
            {
                return i;
            }
        }
        return -1;
    }

    // -------------------------------------------------------------------------
    // Deferred / AOT-Safe FastXmlReader Execution (C# & F# Unions)
    // -------------------------------------------------------------------------

    private static bool ReadPendingUnion(FastReadPlan unionPlan, ref FastXmlReader r, out PendingObject? pending)
    {
        pending = null;
        FastUnionReadTable table = unionPlan.UnionTable!;
        if (table.IsFSharp)
            return ReadPendingFSharpUnion(unionPlan, table, ref r, out pending);

        if (table.Representation == XmlUnionRepresentation.Tagged)
        {
            if (r.HasDisallowedRoutineElementAttributes() || r.IsSelfClosing)
                return false;

            FastUnionReadCase? matchedCase = null;
            PendingValue stagedVal = default;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (matchedCase is not null)
                    return false;
                if (!r.TryResolveElementTag(tagName, out ReadOnlySpan<byte> localName, out string? elemNs))
                    return false;
                matchedCase = table.MatchCSharpTagged(localName, elemNs, r.PropertyNameCaseInsensitive);
                if (matchedCase is null)
                    return false;
                if (!TryReadPendingValueProp(matchedCase.TaggedValueProp!, matchedCase.IsNullable, ref r, out stagedVal))
                    return false;
            }
            if (matchedCase is null)
                return false;
            pending = new PendingObject(unionPlan, new PendingUnion(matchedCase, in stagedVal));
            return true;
        }

        // C# DiscriminatorAttribute
        if (!r.TryReadUnionDiscriminatorAttribute(table.UseXsiType, table.DiscriminatorLocalUtf8, table.DiscriminatorNamespace, out string? token))
            return false;
        FastUnionReadCase? discCase = table.MatchCSharpToken(token!, r.PropertyNameCaseInsensitive);
        if (discCase is null)
            return false;

        PendingValue directStaged;
        if (discCase.DirectLeafConverterProp is { } leafProp)
        {
            if (!r.TryCaptureCurrentElementSlice(out int sliceStart, out int sliceLength, out KeyValuePair<string, string>[]? ancestorNs, out int elemDepth))
                return false;
            directStaged = PendingValue.ForLeafConverter(leafProp, sliceStart, sliceLength, ancestorNs, elemDepth);
        }
        else if (discCase.DirectScalar != FastScalarKind.None)
        {
            if (r.HasDisallowedRoutineElementAttributes())
                return false;
            if (!TryReadScalarElementBoxed(discCase.DirectScalar, discCase.ActualCaseType, ref r, out object? scalarVal))
                return false;
            directStaged = PendingValue.Direct(scalarVal);
        }
        else
        {
            if (!ReadPendingObject(discCase.DirectChildPlan!, ref r, out PendingObject? childPending))
                return false;
            directStaged = PendingValue.ForObject(childPending!);
        }

        pending = new PendingObject(unionPlan, new PendingUnion(discCase, in directStaged));
        return true;
    }

    private static bool ReadPendingFSharpUnion(
        FastReadPlan unionPlan, FastUnionReadTable table, ref FastXmlReader r, out PendingObject? pending)
    {
        pending = null;
        if (table.Representation == XmlUnionRepresentation.Tagged)
        {
            if (r.HasDisallowedRoutineElementAttributes() || r.IsSelfClosing)
                return false;

            FastFSharpUnionReadCase? matchedCase = null;
            PendingValue[]? stagedFields = null;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (matchedCase is not null)
                    return false;
                if (!r.TryResolveElementTag(tagName, out ReadOnlySpan<byte> localName, out string? elemNs))
                    return false;
                matchedCase = table.MatchFSharpTagged(localName, elemNs, r.PropertyNameCaseInsensitive);
                if (matchedCase is null)
                    return false;
                if (!ReadPendingFSharpCase(matchedCase, ref r, out stagedFields))
                    return false;
            }
            if (matchedCase is null)
                return false;
            pending = new PendingObject(unionPlan, new PendingUnion(matchedCase, stagedFields));
            return true;
        }

        if (!r.TryReadUnionDiscriminatorAttribute(table.UseXsiType, table.DiscriminatorLocalUtf8, table.DiscriminatorNamespace, out string? token))
            return false;
        FastFSharpUnionReadCase? discCase = table.MatchFSharpToken(token!, r.PropertyNameCaseInsensitive);
        if (discCase is null)
            return false;
        if (!ReadPendingFSharpCase(discCase, ref r, out PendingValue[]? discFields))
            return false;
        pending = new PendingObject(unionPlan, new PendingUnion(discCase, discFields));
        return true;
    }

    private static bool ReadPendingFSharpCase(
        FastFSharpUnionReadCase caseEntry, ref FastXmlReader r, out PendingValue[]? stagedFields)
    {
        stagedFields = null;
        if (r.HasAttributes && r.IsNilElement())
            return false;
        if (r.StructuralError)
            return false;

        bool disallow = r.DisallowUnmappedOptions;
        bool ignoreCase = r.PropertyNameCaseInsensitive;
        if (caseEntry.AttrFields.Length == 0)
        {
            if (disallow && r.HasAttributes && r.HasDisallowedScalarAttribute())
                return false;
        }
        else if (r.HasAttributes && disallow && r.HasDisallowedPrefixedAttribute(allowXsiType: false))
        {
            return false;
        }

        PendingValue[]? values = caseEntry.TotalFieldCount == 0 ? null : new PendingValue[caseEntry.TotalFieldCount];
        ulong seenMask = 0;

        if (caseEntry.AttrFields.Length > 0 && r.HasAttributes)
        {
            FastFSharpUnionReadField[] attrFields = caseEntry.AttrFields;
            int attrCursor = r.AttributeStart;
            while (r.TryReadNextUnqualifiedAttribute(ref attrCursor, out ReadOnlySpan<byte> attrName, out ReadOnlySpan<byte> rawVal))
            {
                int matched = MatchFSharpFieldIndex(attrFields, attrName, elemNs: null, checkNs: false, ignoreCase);
                if (matched < 0)
                {
                    if (disallow) return false;
                    continue;
                }
                FastFSharpUnionReadField af = attrFields[matched];
                ulong bit = 1UL << af.FieldIndex;
                if ((seenMask & bit) != 0) return false;
                string raw = r.DecodeAttributeValue(rawVal);
                if (r.StructuralError || !TryParseScalarText(af.AttrScalar, af.ActualType, raw, ref r, out object? parsed))
                    return false;
                values![af.FieldIndex] = PendingValue.Direct(parsed);
                seenMask |= bit;
            }
            if (r.StructuralError) return false;
        }

        if (!r.IsSelfClosing)
        {
            FastFSharpUnionReadField[] elemFields = caseEntry.ElemFields;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (!r.TryResolveElementTag(tagName, out ReadOnlySpan<byte> localName, out string? elemNs))
                    return false;
                int matched = MatchFSharpFieldIndex(elemFields, localName, elemNs, checkNs: true, ignoreCase);
                if (matched < 0)
                {
                    if (disallow || !r.TrySkipElement(tagName)) return false;
                    continue;
                }
                FastFSharpUnionReadField ef = elemFields[matched];
                ulong bit = 1UL << ef.FieldIndex;
                if ((seenMask & bit) != 0) return false;
                seenMask |= bit;
                if (!TryReadPendingValueProp(ef.ElementProp!, allowNil: true, ref r, out PendingValue stagedField))
                    return false;
                values![ef.FieldIndex] = stagedField;
            }
        }

        stagedFields = values;
        return true;
    }

    private static object? MaterializePendingUnion(
        FastReadPlan unionPlan, PendingUnion pendingUnion, ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions options)
    {
        if (pendingUnion.IsNilUnion)
            return MaterializeNilUnion(unionPlan);

        if (pendingUnion.IsFSharp)
        {
            FastFSharpUnionReadCase fsCase = pendingUnion.FSharpCase!;
            PendingValue[]? stagedFields = pendingUnion.FSharpFieldValues;
            if (stagedFields is null || stagedFields.Length == 0)
                return fsCase.Construct([]);
            var materializedFields = new object?[stagedFields.Length];
            for (int i = 0; i < stagedFields.Length; i++)
                materializedFields[i] = MaterializePendingValue(in stagedFields[i], utf8Xml, options);
            return fsCase.Construct(materializedFields);
        }

        object? caseVal = MaterializePendingValue(in pendingUnion.CSharpValue, utf8Xml, options);
        return unionPlan.UnionTable!.CSharpConstructor!(pendingUnion.CSharpCase!.CaseType, caseVal);
    }

    // -------------------------------------------------------------------------
    // CoreXmlReader Execution (C# & F# Unions)
    // -------------------------------------------------------------------------

    private static object ReadUnionFromCoreReader(
        FastReadPlan unionPlan, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options)
    {
        if (currentDepth >= maxDepth)
            XmlSerializer.ThrowDepthExceeded(reader, maxDepth);

        FastUnionReadTable table = unionPlan.UnionTable!;
        if (table.IsFSharp)
            return ReadFSharpUnionFromCoreReader(table, reader, currentDepth, maxDepth, options);

        if (table.Representation == XmlUnionRepresentation.Tagged)
        {
            CoreXmlFastHelper.ValidateScalarAttributes(reader, allowNil: true);
            if (reader.IsEmptyElement)
            {
                reader.Read();
                CoreXmlFastHelper.ThrowError(reader, $"Union element '{unionPlan.RootName}' is missing a case child element.");
            }
            reader.ReadStartElement();

            FastUnionReadCase? matchedCase = null;
            object? caseValue = null;
            while (reader.NodeType != CoreXmlNodeType.EndElement)
            {
                if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
                if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
                {
                    if (!reader.Read()) CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
                    continue;
                }
                if (reader.NodeType != CoreXmlNodeType.Element)
                    CoreXmlFastHelper.ThrowError(reader, $"Unexpected content inside tagged union '{unionPlan.RootName}'.");
                if (matchedCase is not null)
                    CoreXmlFastHelper.ThrowError(reader, $"Tagged union '{unionPlan.RootName}' must contain exactly one case child element.");

                matchedCase = table.MatchCSharpTagged(reader.LocalName, reader.NamespaceURI, options.PropertyNameCaseInsensitive);
                if (matchedCase is null)
                    CoreXmlFastHelper.ThrowError(reader, $"Unknown union case element '{{{reader.NamespaceURI}}}{reader.LocalName}' for '{table.UnionType}'.");

                caseValue = ReadValuePropFromCoreReader(matchedCase.TaggedValueProp!, matchedCase.IsNullable, reader, currentDepth + 1, maxDepth, options);
            }
            if (matchedCase is null)
                CoreXmlFastHelper.ThrowError(reader, $"Union element '{unionPlan.RootName}' is missing a case child element.");
            reader.ReadEndElement();
            return table.CSharpConstructor!(matchedCase!.CaseType, caseValue);
        }

        // C# DiscriminatorAttribute
        string? token = table.DiscriminatorNamespace.Length > 0
            ? reader.GetAttribute(table.DiscriminatorLocal, table.DiscriminatorNamespace)
            : reader.GetAttribute(table.DiscriminatorLocal);
        if (string.IsNullOrEmpty(token))
            CoreXmlFastHelper.ThrowError(reader, $"Union '{table.UnionType}' requires discriminator attribute '{table.DiscriminatorLocal}'.");

        FastUnionReadCase? discCase = table.MatchCSharpToken(token!, options.PropertyNameCaseInsensitive);
        if (discCase is null)
            CoreXmlFastHelper.ThrowError(reader, $"Unknown union discriminator '{token}' for '{table.UnionType}'.");

        object? directVal;
        if (discCase!.DirectLeafConverterProp is { } leafProp)
        {
            directVal = ReadMatchedElementFromCoreReader(leafProp, reader, currentDepth, maxDepth, options);
        }
        else if (discCase.DirectScalar != FastScalarKind.None)
        {
            directVal = ReadScalarElementFromCoreReader(reader, discCase.DirectScalar, discCase.CaseType, options);
        }
        else
        {
            directVal = ReadObjectFromCoreReader(
                discCase.DirectChildPlan!, reader, currentDepth, maxDepth, options,
                skipXsiTypeCheck: table.UseXsiType);
        }
        return table.CSharpConstructor!(discCase.CaseType, directVal);
    }

    private static object ReadFSharpUnionFromCoreReader(
        FastUnionReadTable table, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options)
    {
        if (table.Representation == XmlUnionRepresentation.Tagged)
        {
            CoreXmlFastHelper.ValidateScalarAttributes(reader, allowNil: true);
            if (reader.IsEmptyElement)
            {
                reader.Read();
                CoreXmlFastHelper.ThrowError(reader, $"F# union element '{table.UnionType.Name}' is missing a case child element.");
            }
            reader.ReadStartElement();

            object? result = null;
            while (reader.NodeType != CoreXmlNodeType.EndElement)
            {
                if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
                if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
                {
                    if (!reader.Read()) CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
                    continue;
                }
                if (reader.NodeType != CoreXmlNodeType.Element)
                    CoreXmlFastHelper.ThrowError(reader, $"Unexpected content inside F# union '{table.UnionType.Name}'.");
                if (result is not null)
                    CoreXmlFastHelper.ThrowError(reader, $"F# union '{table.UnionType.Name}' must contain exactly one case child element.");

                FastFSharpUnionReadCase? matchedCase = table.MatchFSharpTagged(reader.LocalName, reader.NamespaceURI, options.PropertyNameCaseInsensitive);
                if (matchedCase is null)
                    CoreXmlFastHelper.ThrowError(reader, $"Unknown F# union case '{{{reader.NamespaceURI}}}{reader.LocalName}' for '{table.UnionType}'.");

                result = ReadFSharpCaseFromCoreReader(matchedCase!, reader, currentDepth + 1, maxDepth, options);
            }
            if (result is null)
                CoreXmlFastHelper.ThrowError(reader, $"F# union element '{table.UnionType.Name}' is missing a case child element.");
            reader.ReadEndElement();
            return result!;
        }

        string? token = table.DiscriminatorNamespace.Length > 0
            ? reader.GetAttribute(table.DiscriminatorLocal, table.DiscriminatorNamespace)
            : reader.GetAttribute(table.DiscriminatorLocal);
        if (string.IsNullOrEmpty(token))
            CoreXmlFastHelper.ThrowError(reader, $"F# union '{table.UnionType}' requires discriminator attribute '{table.DiscriminatorLocal}'.");
        FastFSharpUnionReadCase? discCase = table.MatchFSharpToken(token!, options.PropertyNameCaseInsensitive);
        if (discCase is null)
            CoreXmlFastHelper.ThrowError(reader, $"Unknown F# union case discriminator '{token}' for '{table.UnionType}'.");
        return ReadFSharpCaseFromCoreReader(discCase!, reader, currentDepth, maxDepth, options);
    }

    private static object ReadFSharpCaseFromCoreReader(
        FastFSharpUnionReadCase caseEntry, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options)
    {
        if (currentDepth >= maxDepth)
            XmlSerializer.ThrowDepthExceeded(reader, maxDepth);

        object?[] fieldValues = caseEntry.TotalFieldCount == 0 ? [] : new object?[caseEntry.TotalFieldCount];
        ulong seenMask = 0;
        StringComparison nameComp = options.PropertyNameCaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (reader.HasAttributes && reader.MoveToFirstAttribute())
        {
            FastFSharpUnionReadField[] attrFields = caseEntry.AttrFields;
            do
            {
                string attrNs = reader.NamespaceURI;
                if (string.Equals(attrNs, CoreXmlFastHelper.XmlnsNamespace, StringComparison.Ordinal))
                    continue;
                if (string.Equals(attrNs, CoreXmlFastHelper.XsiNamespace, StringComparison.Ordinal) &&
                    string.Equals(reader.LocalName, "nil", StringComparison.Ordinal))
                {
                    if (Scalar.ParseBoolean(reader.Value))
                        CoreXmlFastHelper.ThrowError(reader, $"F# union case '{caseEntry.ClrName}' cannot carry xsi:nil=\"true\"; apply xsi:nil to the union element.");
                    continue;
                }
                if (attrNs.Length == 0 && attrFields.Length > 0)
                {
                    string attrName = reader.LocalName;
                    for (int i = 0; i < attrFields.Length; i++)
                    {
                        FastFSharpUnionReadField af = attrFields[i];
                        if (string.Equals(attrName, af.XmlName, nameComp))
                        {
                            ulong bit = 1UL << af.FieldIndex;
                            if ((seenMask & bit) != 0)
                                CoreXmlFastHelper.ThrowError(reader, $"Duplicate field '{af.XmlName}' in F# union case '{caseEntry.ClrName}'.");
                            seenMask |= bit;
                            fieldValues[af.FieldIndex] = ParseScalarFromString(reader.Value, af.AttrScalar, af.FieldType, reader, options);
                            break;
                        }
                    }
                }
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }

        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (!empty)
        {
            FastFSharpUnionReadField[] elemFields = caseEntry.ElemFields;
            while (reader.NodeType != CoreXmlNodeType.EndElement)
            {
                if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");

                if (reader.NodeType == CoreXmlNodeType.Element)
                {
                    string local = reader.LocalName;
                    string ns = reader.NamespaceURI;
                    FastFSharpUnionReadField? matched = null;
                    for (int i = 0; i < elemFields.Length; i++)
                    {
                        FastFSharpUnionReadField cand = elemFields[i];
                        if (string.Equals(local, cand.XmlName, nameComp) &&
                            string.Equals(ns, cand.NamespaceUri, StringComparison.Ordinal))
                        {
                            matched = cand;
                            break;
                        }
                    }
                    if (matched is null)
                    {
                        XmlSerializer.SkipBounded(reader, currentDepth + 1, maxDepth);
                        continue;
                    }
                    ulong bit = 1UL << matched.FieldIndex;
                    if ((seenMask & bit) != 0)
                        CoreXmlFastHelper.ThrowError(reader, $"Duplicate field '{matched.XmlName}' in F# union case '{caseEntry.ClrName}'.");
                    seenMask |= bit;
                    fieldValues[matched.FieldIndex] = ReadValuePropFromCoreReader(
                        matched.ElementProp!, allowNil: true, reader, currentDepth + 1, maxDepth, options);
                    continue;
                }

                if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                {
                    if (!CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(reader.Value))
                        CoreXmlFastHelper.ThrowError(reader, $"Unexpected content inside F# union case '{caseEntry.ClrName}'.");
                }
                if (!reader.Read())
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
            }
            reader.ReadEndElement();
        }

        return caseEntry.Construct(fieldValues);
    }

    // -------------------------------------------------------------------------
    // Cycle Propagation & Precompilation for Unions
    // -------------------------------------------------------------------------

    private static bool PropagateUnionReadFlags(
        FastReadPlan parent, FastUnionReadTable table, Func<FastReadPlan, FastReadPlan, bool> propagateFn)
    {
        bool changed = false;
        if (table.IsFSharp)
        {
            FastFSharpUnionReadCase[] fsCases = table.FSharpCases;
            for (int i = 0; i < fsCases.Length; i++)
            {
                FastFSharpUnionReadField[] elems = fsCases[i].ElemFields;
                for (int f = 0; f < elems.Length; f++)
                {
                    if (elems[f].ElementProp is { } ep)
                        changed |= PropagatePropReadFlags(parent, ep, propagateFn);
                }
            }
        }
        else
        {
            FastUnionReadCase[] csCases = table.CSharpCases;
            for (int i = 0; i < csCases.Length; i++)
            {
                if (csCases[i].TaggedValueProp is { } tp)
                    changed |= PropagatePropReadFlags(parent, tp, propagateFn);
                if (csCases[i].DirectChildPlan is { } dp)
                    changed |= propagateFn(parent, dp);
            }
        }
        return changed;
    }

    private static void PrecompileUnionReadChildPlans(FastUnionReadTable table)
    {
        if (table.IsFSharp)
        {
            FastFSharpUnionReadCase[] fsCases = table.FSharpCases;
            for (int i = 0; i < fsCases.Length; i++)
            {
                FastFSharpUnionReadField[] elems = fsCases[i].ElemFields;
                for (int f = 0; f < elems.Length; f++)
                {
                    if (elems[f].ElementProp?.ChildPlan is { } cp)
                        PrecompileChildReadPlanTree(cp);
                }
            }
        }
        else
        {
            FastUnionReadCase[] csCases = table.CSharpCases;
            for (int i = 0; i < csCases.Length; i++)
            {
                if (csCases[i].TaggedValueProp?.ChildPlan is { } tp)
                    PrecompileChildReadPlanTree(tp);
                if (csCases[i].DirectChildPlan is { } dp)
                    PrecompileChildReadPlanTree(dp);
            }
        }
    }
}
