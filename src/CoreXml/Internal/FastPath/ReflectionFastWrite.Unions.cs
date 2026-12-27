using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Internal.Platform;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    internal sealed class FastUnionWriteCase
    {
        internal readonly XmlUnionCaseInfo CaseInfo;
        internal readonly Type CaseType;
        internal readonly Type ActualCaseType;
        internal readonly string Name;
        internal readonly byte[] NameUtf8;
        internal readonly bool IsNullable;
        internal readonly FastWriteProp? TaggedElementProp;
        // Used for Direct (DiscriminatorAttribute / Unwrapped) representations:
        internal readonly FastScalarKind DirectScalar;
        internal readonly FastWritePlan? DirectChildPlan;

        internal FastUnionWriteCase(
            XmlUnionCaseInfo caseInfo,
            FastWriteProp? taggedElementProp,
            FastScalarKind directScalar,
            FastWritePlan? directChildPlan)
        {
            CaseInfo = caseInfo;
            CaseType = caseInfo.CaseType;
            ActualCaseType = Nullable.GetUnderlyingType(caseInfo.CaseType) ?? caseInfo.CaseType;
            Name = caseInfo.Name;
            NameUtf8 = Encoding.UTF8.GetBytes(caseInfo.Name);
            IsNullable = caseInfo.IsNullable;
            TaggedElementProp = taggedElementProp;
            DirectScalar = directScalar;
            DirectChildPlan = directChildPlan;
        }
    }

    internal sealed class FastFSharpUnionWriteField
    {
        internal readonly int FieldIndex;
        internal readonly string XmlName;
        internal readonly Type FieldType;
        internal readonly Type ActualType;
        internal readonly bool IsAttribute;
        internal readonly FastScalarKind AttrScalar;
        internal readonly byte[] AttrPrefix;
        internal readonly FastWriteProp? ElementProp;

        internal FastFSharpUnionWriteField(
            int fieldIndex,
            string xmlName,
            Type fieldType,
            bool isAttribute,
            FastScalarKind attrScalar,
            FastWriteProp? elementProp)
        {
            FieldIndex = fieldIndex;
            XmlName = xmlName;
            FieldType = fieldType;
            ActualType = Nullable.GetUnderlyingType(fieldType) ?? fieldType;
            IsAttribute = isAttribute;
            AttrScalar = attrScalar;
            AttrPrefix = isAttribute ? Encoding.UTF8.GetBytes(" " + xmlName + "=\"") : [];
            ElementProp = elementProp;
        }
    }

    internal sealed class FastFSharpUnionWriteCase
    {
        internal readonly int Tag;
        internal readonly string XmlName;
        internal readonly byte[] XmlNameUtf8;
        internal readonly string NamespaceUri;
        internal readonly string CasePrefix;
        internal readonly bool HasPrefix;
        internal readonly byte[] OpenPrefix;
        internal readonly byte[] NsDecl;
        internal readonly byte[] CloseTag;
        internal readonly int TotalFieldCount;
        internal readonly Func<object, object?[]> ReadFields;
        internal readonly FastFSharpUnionWriteField[] AttrFields;
        internal readonly FastFSharpUnionWriteField[] ElemFields;

        internal FastFSharpUnionWriteCase(
            int tag,
            string xmlName,
            string namespaceUri,
            string casePrefix,
            int totalFieldCount,
            Func<object, object?[]> readFields,
            FastFSharpUnionWriteField[] attrFields,
            FastFSharpUnionWriteField[] elemFields)
        {
            Tag = tag;
            XmlName = xmlName;
            XmlNameUtf8 = Encoding.UTF8.GetBytes(xmlName);
            NamespaceUri = namespaceUri;
            CasePrefix = casePrefix;
            HasPrefix = casePrefix.Length != 0;
            string qName = HasPrefix ? casePrefix + ":" + xmlName : xmlName;
            OpenPrefix = Encoding.UTF8.GetBytes("<" + qName);
            NsDecl = Encoding.UTF8.GetBytes(" xmlns=\"" + EscapeAttr(namespaceUri) + "\"");
            CloseTag = Encoding.UTF8.GetBytes("</" + qName + ">");
            TotalFieldCount = totalFieldCount;
            ReadFields = readFields;
            AttrFields = attrFields;
            ElemFields = elemFields;
        }
    }

    internal sealed class FastUnionWriteTable
    {
        internal readonly Type UnionType;
        internal readonly bool IsFSharp;
        internal readonly XmlUnionRepresentation Representation;
        internal readonly bool UseXsiType;
        internal readonly string DiscriminatorLocal;
        internal readonly byte[] DiscriminatorLocalUtf8;
        internal readonly string DiscriminatorNamespace;
        internal readonly byte[] DiscriminatorNamespaceEscapedUtf8;

        // C# union dispatch
        internal readonly Func<object, (Type? CaseType, object? CaseValue)>? CSharpDeconstructor;
        internal readonly FastUnionWriteCase[] CSharpCases;
        internal readonly Dictionary<Type, FastUnionWriteCase>? CSharpByCaseType;

        // F# DU dispatch
        internal readonly Func<object, int>? FSharpReadTag;
        internal readonly FastFSharpUnionWriteCase[] FSharpCases;
        internal readonly Dictionary<int, FastFSharpUnionWriteCase>? FSharpByTag;

        internal FastUnionWriteTable(
            Type unionType,
            XmlUnionRepresentation representation,
            bool useXsiType,
            string discriminatorLocal,
            string discriminatorNamespace,
            Func<object, (Type? CaseType, object? CaseValue)> csharpDeconstructor,
            FastUnionWriteCase[] csharpCases)
        {
            UnionType = unionType;
            IsFSharp = false;
            Representation = representation;
            UseXsiType = useXsiType;
            DiscriminatorLocal = discriminatorLocal;
            DiscriminatorLocalUtf8 = Encoding.UTF8.GetBytes(discriminatorLocal);
            DiscriminatorNamespace = discriminatorNamespace;
            DiscriminatorNamespaceEscapedUtf8 = discriminatorNamespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(EscapeAttr(discriminatorNamespace));
            CSharpDeconstructor = csharpDeconstructor;
            CSharpCases = csharpCases;
            if (csharpCases.Length > 6)
            {
                var map = new Dictionary<Type, FastUnionWriteCase>(csharpCases.Length);
                for (int i = 0; i < csharpCases.Length; i++)
                    map[csharpCases[i].CaseType] = csharpCases[i];
                CSharpByCaseType = map;
            }
            FSharpCases = [];
        }

        internal FastUnionWriteTable(
            Type unionType,
            XmlUnionRepresentation representation,
            bool useXsiType,
            string discriminatorLocal,
            string discriminatorNamespace,
            Func<object, int> fsharpReadTag,
            FastFSharpUnionWriteCase[] fsharpCases)
        {
            UnionType = unionType;
            IsFSharp = true;
            Representation = representation;
            UseXsiType = useXsiType;
            DiscriminatorLocal = discriminatorLocal;
            DiscriminatorLocalUtf8 = Encoding.UTF8.GetBytes(discriminatorLocal);
            DiscriminatorNamespace = discriminatorNamespace;
            DiscriminatorNamespaceEscapedUtf8 = discriminatorNamespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(EscapeAttr(discriminatorNamespace));
            CSharpCases = [];
            FSharpReadTag = fsharpReadTag;
            FSharpCases = fsharpCases;
            if (fsharpCases.Length > 6)
            {
                var map = new Dictionary<int, FastFSharpUnionWriteCase>(fsharpCases.Length);
                for (int i = 0; i < fsharpCases.Length; i++)
                    map[fsharpCases[i].Tag] = fsharpCases[i];
                FSharpByTag = map;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastUnionWriteCase? FindCSharpCase(Type caseType)
        {
            if (CSharpByCaseType is not null)
                return CSharpByCaseType.TryGetValue(caseType, out FastUnionWriteCase? c) ? c : null;
            FastUnionWriteCase[] cases = CSharpCases;
            for (int i = 0; i < cases.Length; i++)
            {
                if (cases[i].CaseType == caseType)
                    return cases[i];
            }
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastFSharpUnionWriteCase? FindFSharpCase(int tag)
        {
            if (FSharpByTag is not null)
                return FSharpByTag.TryGetValue(tag, out FastFSharpUnionWriteCase? c) ? c : null;
            FastFSharpUnionWriteCase[] cases = FSharpCases;
            for (int i = 0; i < cases.Length; i++)
            {
                if (cases[i].Tag == tag)
                    return cases[i];
            }
            return null;
        }
    }

    // -------------------------------------------------------------------------
    // Union Write Plan Builder (C# [Union]/[XmlUnion] + Manual + F# DU)
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWritePlan? BuildUnionWritePlan(
        XmlTypeInfo unionInfo,
        XmlSerializerOptions options,
        bool allowNested,
        PlanWriteBuildSession session,
        string bodyDefaultNs,
        bool isDocumentRoot,
        bool xsiPrebound)
    {
        XmlUnionMetadata? meta = unionInfo.UnionMetadata;
        if (meta is null)
            return null;

        Type unionType = unionInfo.Type;
        if (unionType == typeof(object) || unionType.ContainsGenericParameters)
            return null;
        if (!ReflectionFastCommon.IsEligibleFastTypeInfoCore(unionInfo, checkSerializeHandler: true, checkCallbacks: true, allowPolymorphic: false, allowUnion: true))
            return null;
        if (!ReflectionFastCommon.TryHasNoRootConverter(unionType, options, unionInfo))
            return null;

        ResolvedUnionContract resolved;
        try { resolved = meta.Resolve(options); }
        catch { return null; }

        string rootName = unionInfo.RootName.Name;
        string rootNs = unionInfo.RootName.Namespace;
        if (!ReflectionFastCommon.IsSafeName(rootName, out bool valid4e) || !ReflectionFastCommon.IsSafeNamespace(rootNs))
            return null;
        if (session.Prefixes is not null)
            valid4e &= session.Prefixes.ValidForFourthEdition;

        string discLocal = resolved.DiscriminatorAttributeName;
        string discNs = resolved.DiscriminatorNamespace;
        if (resolved.Representation == XmlUnionRepresentation.DiscriminatorAttribute)
        {
            if (!ReflectionFastCommon.IsSafeName(discLocal, out bool disc4e) || !ReflectionFastCommon.IsSafeNamespace(discNs))
                return null;
            valid4e &= disc4e;
        }

        var unionKey = (unionType, bodyDefaultNs, xsiPrebound);
        if (session.UnionInProgress.TryGetValue(unionKey, out FastWritePlan? existingCycle))
        {
            session.HasCycles = true;
            existingCycle.IsCyclicGraph = true;
            return existingCycle;
        }
        if (session.UnionCompleted.TryGetValue(unionKey, out FastWritePlan? done))
            return done;
        if (xsiPrebound && session.UnionInProgress.TryGetValue((unionType, bodyDefaultNs, false), out FastWritePlan? outerFalseCycle))
        {
            session.HasCycles = true;
            outerFalseCycle.IsCyclicGraph = true;
            return outerFalseCycle;
        }

        bool effectiveXsiPrebound = xsiPrebound || (session.Prefixes is not null && session.Prefixes.XsiPrebound);
        var unionPlan = new FastWritePlan(
            unionType,
            rootName,
            rootNs,
            bodyDefaultNs,
            valid4e,
            requiredMaxDepth: 1,
            hasNamespaces: rootNs.Length != 0 || session.Prefixes is not null || (resolved.Representation == XmlUnionRepresentation.DiscriminatorAttribute && discNs.Length != 0),
            hasNestedChildren: false,
            hasCollections: false,
            hasDictionaries: false,
            hasTextProp: false,
            allAutoProperties: false,
            hasRequiredAttributes: false,
            hasExplicitNeverIgnoreCondition: false,
            hasDateTimeOffset: false,
            useDataContractDateTimeOffset: session.UseDataContractDateTimeOffset,
            hasEnums: false,
            useDataContractEnums: session.UseDataContractEnums,
            hasIsReference: unionInfo.IsReference,
            hasImmutableArray: false,
            hasNonNullableStructProperty: false,
            hasLeafConverters: false,
            hasDefaultValues: false,
            hasQNameAttributes: false,
            hasNonEmptyChildElementNamespaces: false,
            options,
            textProp: null,
            attributes: [],
            elements: [],
            stringElements: [],
            literals: [],
            childPlans: [],
            rootPrefixes: isDocumentRoot ? session.Prefixes : null,
            activeRootPrefixes: session.Prefixes,
            xsiPrebound: effectiveXsiPrebound,
            hasPolymorphismInGraph: false,
            hasUnionInGraph: true);

        session.UnionInProgress.Add(unionKey, unionPlan);
        session.UnionDepth++;
        try
        {
            bool hasNamespaces = unionPlan.HasNamespaces;
            bool hasNestedChildren = false;
            bool hasCollections = false;
            bool hasDictionaries = false;
            bool hasTextProp = false;
            bool allAutoProps = unionPlan.AllAutoProperties;
            bool hasRequiredAttributes = false;
            bool hasExplicitNeverIgnoreCondition = false;
            bool hasDateTimeOffset = false;
            bool hasEnums = false;
            bool hasIsReference = unionInfo.IsReference;
            bool hasImmutableArray = false;
            bool hasNonNullableStructProp = false;
            bool hasLeafConverters = false;
            bool hasDefaultValues = false;
            bool hasQNameAttributes = false;
            bool hasNonEmptyChildElementNamespaces = false;
            bool hasPolymorphismInGraph = false;
            bool hasUnionInGraph = true;
            bool isCyclicGraph = false;
            bool hasDiscriminatorCiCollision = false;
            int requiredMaxDepth = 1;

            bool caseXsiPrebound = effectiveXsiPrebound ||
                (resolved.Representation == XmlUnionRepresentation.DiscriminatorAttribute && resolved.UseXsiType);

            FastUnionWriteTable? table;
            if (meta.FSharpPlan is { } fsPlan)
            {
                table = BuildFSharpUnionWriteTable(
                    unionType, fsPlan, resolved, bodyDefaultNs, caseXsiPrebound,
                    options, allowNested, session,
                    ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                    ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                    ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                    ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                    ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
            }
            else
            {
                if (meta.Deconstructor is null)
                    return null;
                table = BuildCSharpUnionWriteTable(
                    unionType, meta.Deconstructor, resolved, bodyDefaultNs, caseXsiPrebound,
                    options, allowNested, session,
                    ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                    ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                    ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                    ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                    ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
            }

            if (table is null)
                return null;

            unionPlan.FinalizeUnionTable(
                table, valid4e, requiredMaxDepth, hasNamespaces, hasNestedChildren, hasCollections, hasDictionaries,
                hasTextProp, allAutoProps, hasRequiredAttributes, hasExplicitNeverIgnoreCondition, hasDateTimeOffset,
                hasEnums, hasIsReference, hasImmutableArray, hasNonNullableStructProp, hasLeafConverters, hasDefaultValues,
                hasQNameAttributes, hasNonEmptyChildElementNamespaces, hasPolymorphismInGraph, isCyclicGraph, hasDiscriminatorCiCollision);

            session.UnionCompleted[unionKey] = unionPlan;
            session.AllPlans.Add(unionPlan);
            return unionPlan;
        }
        finally
        {
            session.UnionDepth--;
            session.UnionInProgress.Remove(unionKey);
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastUnionWriteTable? BuildCSharpUnionWriteTable(
        Type unionType,
        Func<object, (Type? CaseType, object? CaseValue)> deconstructor,
        ResolvedUnionContract resolved,
        string bodyDefaultNs,
        bool caseXsiPrebound,
        XmlSerializerOptions options,
        bool allowNested,
        PlanWriteBuildSession session,
        ref bool valid4e,
        ref bool hasNamespaces,
        ref bool hasNestedChildren,
        ref bool hasCollections,
        ref bool hasDictionaries,
        ref bool hasTextProp,
        ref bool allAutoProps,
        ref bool hasRequiredAttributes,
        ref bool hasExplicitNeverIgnoreCondition,
        ref bool hasDateTimeOffset,
        ref bool hasEnums,
        ref bool hasIsReference,
        ref bool hasImmutableArray,
        ref bool hasNonNullableStructProp,
        ref bool hasLeafConverters,
        ref bool hasDefaultValues,
        ref bool hasQNameAttributes,
        ref bool hasNonEmptyChildElementNamespaces,
        ref bool hasPolymorphismInGraph,
        ref bool hasUnionInGraph,
        ref bool isCyclicGraph,
        ref bool hasDiscriminatorCiCollision,
        ref int requiredMaxDepth)
    {
        IReadOnlyList<XmlUnionCaseInfo> srcCases = resolved.Cases;
        if (srcCases.Count == 0)
            return null;

        bool isTagged = resolved.Representation == XmlUnionRepresentation.Tagged;
        var builtCases = new FastUnionWriteCase[srcCases.Count];
        Dictionary<string, HashSet<string>>? caseNamesByNsCI = isTagged
            ? [with(StringComparer.Ordinal)]
            : null;
        HashSet<string>? caseTokensCI = !isTagged ? [with(StringComparer.OrdinalIgnoreCase)] : null;

        for (int i = 0; i < srcCases.Count; i++)
        {
            XmlUnionCaseInfo c = srcCases[i];
            if (!ReflectionFastCommon.IsSafeName(c.Name, out bool case4e) || !ReflectionFastCommon.IsSafeNamespace(c.NamespaceUri))
                return null;
            valid4e &= case4e;
            if (isTagged)
            {
                if (!caseNamesByNsCI!.TryGetValue(c.NamespaceUri, out HashSet<string>? nsSet))
                {
                    nsSet = [with(StringComparer.OrdinalIgnoreCase)];
                    caseNamesByNsCI[c.NamespaceUri] = nsSet;
                }
                if (!nsSet.Add(c.Name))
                    hasDiscriminatorCiCollision = true;
            }
            else if (!caseTokensCI!.Add(c.Name))
            {
                hasDiscriminatorCiCollision = true;
            }

            if (isTagged)
            {
                FastWriteProp? taggedProp = TryBuildValueWriteProp(
                    c.Name, c.NamespaceUri, c.CaseType, bodyDefaultNs, caseXsiPrebound,
                    options, allowNested, session, baseDepth: 2,
                    ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                    ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                    ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                    ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                    ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
                if (taggedProp is null)
                    return null;
                builtCases[i] = new FastUnionWriteCase(c, taggedProp, FastScalarKind.None, directChildPlan: null);
            }
            else
            {
                // DiscriminatorAttribute or Unwrapped: direct body inside the union element.
                Type actualCaseType = Nullable.GetUnderlyingType(c.CaseType) ?? c.CaseType;
                if (!ReflectionFastCommon.TryFindNonFastElementConverter(c.CaseType, options, out bool hasCaseConv, allowNested) || hasCaseConv)
                    return null;

                FastScalarKind directScalar = ReflectionFastCommon.GetScalarKind(actualCaseType, session.UseDataContractEnums, session.UseDataContractDateTimeOffset);
                if (directScalar != FastScalarKind.None)
                {
                    if (directScalar == FastScalarKind.DataContractDateTimeOffset)
                    {
                        if (session.Prefixes is not null && session.Prefixes.ResolveElementPrefix(DataContractFastHelper.SystemDataContractNamespace, bodyDefaultNs).Length != 0)
                            return null;
                        hasDateTimeOffset = true;
                        hasNamespaces = true;
                        hasNonEmptyChildElementNamespaces = true;
                        if (requiredMaxDepth < 2) requiredMaxDepth = 2;
                    }
                    else if (directScalar == FastScalarKind.DateTimeOffset)
                    {
                        hasDateTimeOffset = true;
                    }
                    if (directScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum)
                        hasEnums = true;
                    builtCases[i] = new FastUnionWriteCase(c, taggedElementProp: null, directScalar, directChildPlan: null);
                    continue;
                }

                if (Scalar.IsSupported(c.CaseType) || Scalar.IsSupported(actualCaseType))
                    return null;
                if (ReflectionFastCommon.TryClassifyCollectionType(actualCaseType, out _, out _) ||
                    ReflectionFastCommon.TryClassifyDictionaryType(actualCaseType, out _, out _))
                    return null; // Collection union cases require Tagged; let general engine throw NotSupportedException.

                if (!allowNested || !ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualCaseType, options))
                    return null;

                XmlTypeInfo? caseInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualCaseType, options);
                if (caseInfo is null || caseInfo.IsUnion || caseInfo.PolymorphicBase is not null)
                    return null; // Nested union requires Tagged; let general engine throw NotSupportedException.

                // Reject attribute name collision with the union's own discriminator attribute.
                if (resolved.Representation == XmlUnionRepresentation.DiscriminatorAttribute &&
                    resolved.DiscriminatorNamespace.Length == 0)
                {
                    XmlPropertyInfo[] caseProps = caseInfo.PropertyArray;
                    for (int pIdx = 0; pIdx < caseProps.Length; pIdx++)
                    {
                        if (caseProps[pIdx].Kind == XmlMemberKind.Attribute &&
                            caseProps[pIdx].NamespaceUri.Length == 0)
                        {
                            if (string.Equals(caseProps[pIdx].Name, resolved.DiscriminatorAttributeName, StringComparison.Ordinal))
                                return null;
                            if (string.Equals(caseProps[pIdx].Name, resolved.DiscriminatorAttributeName, StringComparison.OrdinalIgnoreCase))
                                hasDiscriminatorCiCollision = true;
                        }
                    }
                }

                FastWritePlan? directPlan = BuildConcretePlanCore(
                    caseInfo, options, allowNested: true, session, bodyDefaultNs, isRoot: false, caseXsiPrebound, registerInSession: true);
                if (directPlan is null)
                    return null;

                MergeChildWriteFlags(directPlan, directPlan.RequiredMaxDepth,
                    ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                    ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                    ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                    ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                    ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
                builtCases[i] = new FastUnionWriteCase(c, taggedElementProp: null, FastScalarKind.None, directPlan);
            }
        }

        if (isTagged && requiredMaxDepth < 2)
            requiredMaxDepth = 2;

        return new FastUnionWriteTable(
            unionType, resolved.Representation, resolved.UseXsiType,
            resolved.DiscriminatorAttributeName, resolved.DiscriminatorNamespace,
            deconstructor, builtCases);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastUnionWriteTable? BuildFSharpUnionWriteTable(
        Type unionType,
        FSharpUnionPlan fsPlan,
        ResolvedUnionContract resolved,
        string bodyDefaultNs,
        bool caseXsiPrebound,
        XmlSerializerOptions options,
        bool allowNested,
        PlanWriteBuildSession session,
        ref bool valid4e,
        ref bool hasNamespaces,
        ref bool hasNestedChildren,
        ref bool hasCollections,
        ref bool hasDictionaries,
        ref bool hasTextProp,
        ref bool allAutoProps,
        ref bool hasRequiredAttributes,
        ref bool hasExplicitNeverIgnoreCondition,
        ref bool hasDateTimeOffset,
        ref bool hasEnums,
        ref bool hasIsReference,
        ref bool hasImmutableArray,
        ref bool hasNonNullableStructProp,
        ref bool hasLeafConverters,
        ref bool hasDefaultValues,
        ref bool hasQNameAttributes,
        ref bool hasNonEmptyChildElementNamespaces,
        ref bool hasPolymorphismInGraph,
        ref bool hasUnionInGraph,
        ref bool isCyclicGraph,
        ref bool hasDiscriminatorCiCollision,
        ref int requiredMaxDepth)
    {
        if (resolved.Representation == XmlUnionRepresentation.Unwrapped)
            return null;

        bool isTagged = resolved.Representation == XmlUnionRepresentation.Tagged;
        FSharpUnionCasePlan[] srcCases = fsPlan.Cases;
        if (srcCases.Length == 0)
            return null;

        var builtCases = new FastFSharpUnionWriteCase[srcCases.Length];
        var fsharpNamesCI = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < srcCases.Length; i++)
        {
            FSharpUnionCasePlan c = srcCases[i];
            if (!ReflectionFastCommon.IsSafeName(c.XmlName, out bool case4e) || !ReflectionFastCommon.IsSafeNamespace(c.NamespaceUri))
                return null;
            valid4e &= case4e;
            if (!fsharpNamesCI.Add(c.XmlName))
                hasDiscriminatorCiCollision = true;
            if (isTagged && c.NamespaceUri.Length != 0)
            {
                hasNamespaces = true;
                hasNonEmptyChildElementNamespaces = true;
            }

            string casePrefix = isTagged ? (session.Prefixes?.ResolveElementPrefix(c.NamespaceUri, bodyDefaultNs) ?? string.Empty) : string.Empty;
            string fieldParentDefaultNs = isTagged ? (casePrefix.Length != 0 ? bodyDefaultNs : c.NamespaceUri) : bodyDefaultNs;
            int fieldBaseDepth = isTagged ? 3 : 2;

            var attrFields = new List<FastFSharpUnionWriteField>();
            var elemFields = new List<FastFSharpUnionWriteField>();

            for (int f = 0; f < c.Fields.Length; f++)
            {
                FSharpUnionFieldPlan field = c.Fields[f];
                if (!ReflectionFastCommon.IsSafeName(field.XmlName, out bool field4e) || !ReflectionFastCommon.IsSafeNamespace(field.NamespaceUri))
                    return null;
                valid4e &= field4e;

                if (field.IsAttribute)
                {
                    if (field.NamespaceUri.Length != 0)
                        return null;
                    if (!isTagged && resolved.DiscriminatorNamespace.Length == 0)
                    {
                        if (string.Equals(field.XmlName, resolved.DiscriminatorAttributeName, StringComparison.Ordinal))
                            return null;
                        if (string.Equals(field.XmlName, resolved.DiscriminatorAttributeName, StringComparison.OrdinalIgnoreCase))
                            hasDiscriminatorCiCollision = true;
                    }
                    Type attrActual = Nullable.GetUnderlyingType(field.FieldType) ?? field.FieldType;
                    FastScalarKind attrScalar = ReflectionFastCommon.GetScalarKind(attrActual, useDataContractEnums: false, useDataContractDateTimeOffset: false);
                    if (attrScalar == FastScalarKind.None || ReflectionFastCommon.IsQualifiedNameScalar(attrScalar))
                        return null;
                    attrFields.Add(new FastFSharpUnionWriteField(f, field.XmlName, field.FieldType, isAttribute: true, attrScalar, elementProp: null));
                    continue;
                }

                FastWriteProp? fieldElem = TryBuildValueWriteProp(
                    field.XmlName, field.NamespaceUri, field.FieldType, fieldParentDefaultNs, caseXsiPrebound,
                    options, allowNested, session, fieldBaseDepth,
                    ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                    ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                    ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                    ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                    ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
                if (fieldElem is null)
                    return null;

                elemFields.Add(new FastFSharpUnionWriteField(f, field.XmlName, field.FieldType, isAttribute: false, FastScalarKind.None, fieldElem));
            }

            builtCases[i] = new FastFSharpUnionWriteCase(
                c.Tag, c.XmlName, c.NamespaceUri, casePrefix, c.Fields.Length, c.ReadFields,
                attrFields.Count == 0 ? [] : [.. attrFields],
                elemFields.Count == 0 ? [] : [.. elemFields]);
        }

        if (isTagged && requiredMaxDepth < 2)
            requiredMaxDepth = 2;

        return new FastUnionWriteTable(
            unionType, resolved.Representation, resolved.UseXsiType,
            resolved.DiscriminatorAttributeName, resolved.DiscriminatorNamespace,
            fsPlan.ReadTag, builtCases);
    }

    // -------------------------------------------------------------------------
    // Direct UTF-8 Buffer Union Writer
    // -------------------------------------------------------------------------

    private static bool TryWriteUnionRoot(FastWritePlan unionPlan, object value, XmlSerializerOptions options, ref FastUtf8Buffer sb)
    {
        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        bool indented = options.WriteIndented;
        var scope = new QNameWriteScope(
            unionPlan.ActiveRootPrefixes,
            options.XmlEdition,
            xsiInScope: unionPlan.XsiPrebound,
            historyCount: unionPlan.ActiveRootPrefixes?.History.Length ?? 1);

        WriteUnionElementToBuffer(
            unionPlan,
            value,
            openPrefix: unionPlan.RootOpenPrefix,
            hoistedNsPrefix: unionPlan.RootHoistedNsPrefix,
            nsDecl: unionPlan.RootNsSuffix,
            closeTag: unionPlan.RootCloseTag,
            elemDefaultNs: unionPlan.BodyDefaultNamespace,
            includeNsDecl: unionPlan.RootNsSuffix.Length != 0,
            isRoot: true,
            depth: 0,
            options: options,
            indented: indented,
            ignoreNull: ignoreNull,
            ignoreDefault: ignoreDefault,
            ref sb,
            ref scope);
        return !scope.DeclinedCollision && !sb.Declined;
    }

    private static void WriteUnionElementToBuffer(
        FastWritePlan unionPlan,
        object value,
        byte[] openPrefix,
        byte[] hoistedNsPrefix,
        byte[] nsDecl,
        byte[] closeTag,
        string elemDefaultNs,
        bool includeNsDecl,
        bool isRoot,
        int depth,
        XmlSerializerOptions? options,
        bool indented,
        bool ignoreNull,
        bool ignoreDefault,
        ref FastUtf8Buffer sb,
        ref QNameWriteScope scope)
    {
        if (options is not null && depth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        if (!unionPlan.Type.IsInstanceOfType(value))
            ThrowHelper.ThrowValueNotAssignable(unionPlan.Type, nameof(value));

        FastUnionWriteTable table = unionPlan.UnionTable!;
        bool trackCycle = unionPlan.IsCyclicGraph && !unionPlan.Type.IsValueType;
        if (trackCycle)
            scope.PushActiveCycleRef(value);

        int savedSyn = scope.SyntheticCount;
        bool savedXsi = scope.XsiInScope;
        int savedHistory = scope.HistoryCount;
        if (!isRoot)
            scope.HistoryCount++;

        try
        {
            if (table.IsFSharp)
            {
                WriteFSharpUnionElementToBuffer(
                    table, value, openPrefix, hoistedNsPrefix, nsDecl, closeTag, elemDefaultNs,
                    includeNsDecl, depth, options, indented, ignoreNull, ignoreDefault, ref sb, ref scope);
                return;
            }

            (Type? caseType, object? caseValue) = table.CSharpDeconstructor!(value);
            if (caseType is null)
            {
                WriteUnionNilSelfClose(ref sb, openPrefix, hoistedNsPrefix, nsDecl, includeNsDecl, scope.XsiInScope);
                return;
            }

            FastUnionWriteCase? caseEntry = table.FindCSharpCase(caseType);
            if (caseEntry is null)
                ThrowHelper.ThrowNotSupportedException($"Union '{table.UnionType}' returned undeclared case type '{caseType}'.");

            if (caseValue is null)
            {
                if (!caseEntry.IsNullable)
                    ThrowHelper.ThrowInvalidOperationException($"Null cannot represent non-nullable union case '{caseType}' on '{table.UnionType}'.");
                WriteUnionNilSelfClose(ref sb, openPrefix, hoistedNsPrefix, nsDecl, includeNsDecl, scope.XsiInScope);
                return;
            }

            if (table.Representation == XmlUnionRepresentation.Tagged)
            {
                sb.WriteBytes(openPrefix);
                if (hoistedNsPrefix.Length != 0) sb.WriteBytes(hoistedNsPrefix);
                if (includeNsDecl) sb.WriteBytes(nsDecl);
                sb.WriteByte((byte)'>');
                WriteSingleElementInterpreted(caseEntry.TaggedElementProp!, value, caseValue, ref sb, elemDefaultNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
                if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return; }
                if (indented) AppendLayout(ref sb, options, depth);
                sb.WriteBytes(closeTag);
                return;
            }

            // DiscriminatorAttribute or Unwrapped
            bool emitDeferredXsi = false;
            string? deferredDiscPrefix = null;
            sb.WriteBytes(openPrefix);
            if (hoistedNsPrefix.Length != 0) sb.WriteBytes(hoistedNsPrefix);
            if (table.Representation == XmlUnionRepresentation.DiscriminatorAttribute)
            {
                WriteUnionDiscriminatorAttr(table, caseEntry.NameUtf8, ref sb, ref scope, out emitDeferredXsi, out deferredDiscPrefix);
            }

            if (caseEntry.DirectScalar != FastScalarKind.None)
            {
                WriteDirectUnionScalarBody(
                    caseEntry.DirectScalar, caseValue, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8,
                    nsDecl, closeTag, includeNsDecl, elemDefaultNs, depth, options, indented, ref sb, ref scope);
                return;
            }

            FastWritePlan child = caseEntry.DirectChildPlan!;
            bool bodyWillTrackCycle = child.Elements.Length > 0 && child.IsCyclicGraph && !child.Type.IsValueType && child.HasNonScalarMembers;
            bool trackCaseCycle = !bodyWillTrackCycle && (unionPlan.IsCyclicGraph || child.IsCyclicGraph) && !child.Type.IsValueType;
            if (trackCaseCycle)
                scope.PushActiveCycleRef(caseValue);
            try
            {
                int attrSynIdx = 0;
                bool respectNullable = options is not null && options.RespectNullableAnnotations;
                if (child.HasAttributes)
                {
                    WriteAttributes(child, caseValue, ref sb, elemDefaultNs, ignoreDefault, respectNullable, ref scope, ref attrSynIdx);
                    if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return; }
                }
                if (child.TextProp is { } tp)
                {
                    if (ReflectionFastCommon.IsQualifiedNameScalar(tp.Scalar))
                    {
                        if (WriteQualifiedNameTextPropWithDeferredDeclsOrSelfClose(
                                tp, caseValue, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8,
                                nsDecl, includeNsDecl, elemDefaultNs, ref sb, respectNullable, ref scope, ref attrSynIdx))
                        {
                            sb.WriteBytes(closeTag);
                        }
                        return;
                    }
                    WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8, nsDecl, includeNsDecl);
                    if (WriteTextPropOrSelfClose(tp, caseValue, ref sb, respectNullable))
                        sb.WriteBytes(closeTag);
                    return;
                }
                WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8, nsDecl, includeNsDecl);
                if (child.Elements.Length == 0)
                {
                    sb.Write(" />"u8);
                    return;
                }
                int tagEnd = sb.Length;
                sb.WriteByte((byte)'>');
                WriteBodyDispatch(child, caseValue, ref sb, elemDefaultNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
                if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return; }
                if (sb.Length > tagEnd + 1) sb.WriteBytes(closeTag);
                else { sb.Length = tagEnd; sb.Write(" />"u8); }
            }
            finally
            {
                if (trackCaseCycle)
                    scope.PopActiveCycleRef();
            }
        }
        finally
        {
            scope.RestoreSyntheticCount(savedSyn);
            scope.XsiInScope = savedXsi;
            scope.HistoryCount = savedHistory;
            if (trackCycle)
                scope.PopActiveCycleRef();
        }
    }

    private static void WriteFSharpUnionElementToBuffer(
        FastUnionWriteTable table,
        object value,
        byte[] openPrefix,
        byte[] hoistedNsPrefix,
        byte[] nsDecl,
        byte[] closeTag,
        string elemDefaultNs,
        bool includeNsDecl,
        int depth,
        XmlSerializerOptions? options,
        bool indented,
        bool ignoreNull,
        bool ignoreDefault,
        ref FastUtf8Buffer sb,
        ref QNameWriteScope scope)
    {
        int tag = table.FSharpReadTag!(value);
        FastFSharpUnionWriteCase? caseEntry = table.FindFSharpCase(tag);
        if (caseEntry is null)
            ThrowHelper.ThrowInvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Unknown F# union tag {tag} on '{table.UnionType}'."));

        object?[] fieldValues = caseEntry.TotalFieldCount == 0 ? [] : caseEntry.ReadFields(value);
        bool legacyIgnoreNull = options is not null && options.IgnoreNullValues;

        if (table.Representation == XmlUnionRepresentation.Tagged)
        {
            if (options is not null && depth + 1 >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

            sb.WriteBytes(openPrefix);
            if (hoistedNsPrefix.Length != 0) sb.WriteBytes(hoistedNsPrefix);
            if (includeNsDecl) sb.WriteBytes(nsDecl);
            sb.WriteByte((byte)'>');
            if (indented) AppendLayout(ref sb, options, depth + 1);

            if (scope.HasSyntheticBindings && caseEntry.HasPrefix && scope.IsPrefixShadowed(caseEntry.CasePrefix, caseEntry.NamespaceUri))
            {
                scope.DeclinedCollision = true;
                sb.Declined = true;
                return;
            }
            string? dynPfx = scope.HasSyntheticBindings && !caseEntry.HasPrefix && caseEntry.NamespaceUri.Length != 0
                ? scope.TryLookupNonEmptyPrefix(caseEntry.NamespaceUri)
                : null;
            bool caseSameNs = dynPfx is not null || caseEntry.HasPrefix || string.Equals(caseEntry.NamespaceUri, elemDefaultNs, StringComparison.Ordinal);
            string caseDefaultNs = dynPfx is not null || caseEntry.HasPrefix ? elemDefaultNs : caseEntry.NamespaceUri;
            byte[] caseOpenPrefix = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + caseEntry.XmlName) : caseEntry.OpenPrefix;
            byte[] caseCloseTag = dynPfx is not null ? Encoding.UTF8.GetBytes("</" + dynPfx + ":" + caseEntry.XmlName + ">") : caseEntry.CloseTag;

            int savedCaseHistory = scope.HistoryCount;
            scope.HistoryCount++;
            try
            {
                sb.WriteBytes(caseOpenPrefix);
                WriteFSharpAttrFieldsToBuffer(caseEntry.AttrFields, fieldValues, ref sb);
                if (!caseSameNs) sb.WriteBytes(caseEntry.NsDecl);

                if (caseEntry.ElemFields.Length == 0)
                {
                    sb.Write(" />"u8);
                }
                else
                {
                    int caseTagEnd = sb.Length;
                    sb.WriteByte((byte)'>');
                    bool caseWrote = false;
                    FastFSharpUnionWriteField[] elemFields = caseEntry.ElemFields;
                    for (int i = 0; i < elemFields.Length; i++)
                    {
                        FastFSharpUnionWriteField f = elemFields[i];
                        object? fieldVal = fieldValues[f.FieldIndex];
                        if (fieldVal is null && legacyIgnoreNull)
                            continue;
                        WriteSingleElementInterpreted(f.ElementProp!, value, fieldVal, ref sb, caseDefaultNs, depth + 1, options, indented, ignoreNull, ignoreDefault, ref scope);
                        if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return; }
                        caseWrote = true;
                    }
                    if (caseWrote)
                    {
                        if (indented) AppendLayout(ref sb, options, depth + 1);
                        sb.WriteBytes(caseCloseTag);
                    }
                    else
                    {
                        sb.Length = caseTagEnd;
                        sb.Write(" />"u8);
                    }
                }
            }
            finally
            {
                scope.HistoryCount = savedCaseHistory;
            }

            if (indented) AppendLayout(ref sb, options, depth);
            sb.WriteBytes(closeTag);
            return;
        }

        // F# DiscriminatorAttribute
        sb.WriteBytes(openPrefix);
        if (hoistedNsPrefix.Length != 0) sb.WriteBytes(hoistedNsPrefix);
        WriteUnionDiscriminatorAttr(table, caseEntry.XmlNameUtf8, ref sb, ref scope, out bool emitDeferredXsi, out string? deferredDiscPrefix);
        WriteFSharpAttrFieldsToBuffer(caseEntry.AttrFields, fieldValues, ref sb);
        WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8, nsDecl, includeNsDecl);

        if (caseEntry.ElemFields.Length == 0)
        {
            sb.Write(" />"u8);
            return;
        }

        int tagEnd = sb.Length;
        sb.WriteByte((byte)'>');
        bool wrote = false;
        FastFSharpUnionWriteField[] discElemFields = caseEntry.ElemFields;
        for (int i = 0; i < discElemFields.Length; i++)
        {
            FastFSharpUnionWriteField f = discElemFields[i];
            object? fieldVal = fieldValues[f.FieldIndex];
            if (fieldVal is null && legacyIgnoreNull)
                continue;
            WriteSingleElementInterpreted(f.ElementProp!, value, fieldVal, ref sb, elemDefaultNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
            if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return; }
            wrote = true;
        }
        if (wrote)
        {
            if (indented) AppendLayout(ref sb, options, depth);
            sb.WriteBytes(closeTag);
        }
        else
        {
            sb.Length = tagEnd;
            sb.Write(" />"u8);
        }
    }

    private static void WriteFSharpAttrFieldsToBuffer(FastFSharpUnionWriteField[] attrFields, object?[] fieldValues, ref FastUtf8Buffer sb)
    {
        for (int i = 0; i < attrFields.Length; i++)
        {
            FastFSharpUnionWriteField f = attrFields[i];
            object? val = fieldValues[f.FieldIndex];
            if (val is null) continue;
            sb.WriteBytes(f.AttrPrefix);
            WriteScalarValue(f.AttrScalar, val, ref sb, isAttribute: true);
            sb.WriteByte((byte)'"');
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteUnionNilSelfClose(
        ref FastUtf8Buffer sb, byte[] openPrefix, byte[] hoistedNsPrefix, byte[] nsDecl, bool includeNsDecl, bool xsiInScope)
    {
        sb.WriteBytes(openPrefix);
        if (hoistedNsPrefix.Length != 0) sb.WriteBytes(hoistedNsPrefix);
        sb.WriteBytes(s_xsiNilAttr);
        if (!xsiInScope) sb.WriteBytes(s_xmlnsXsiDecl);
        if (includeNsDecl) sb.WriteBytes(nsDecl);
        sb.Write(" />"u8);
    }

    private static void WriteUnionDiscriminatorAttr(
        FastUnionWriteTable table,
        byte[] caseTokenUtf8,
        ref FastUtf8Buffer sb,
        ref QNameWriteScope scope,
        out bool emitDeferredXsi,
        out string? deferredDiscPrefix)
    {
        emitDeferredXsi = false;
        deferredDiscPrefix = null;

        if (table.UseXsiType)
        {
            sb.WriteBytes(s_xsiTypeAttrPrefix);
            sb.WriteBytes(caseTokenUtf8);
            sb.WriteByte((byte)'"');
            if (!scope.XsiInScope)
            {
                emitDeferredXsi = true;
                scope.XsiInScope = true;
                scope.HistoryCount++;
            }
            return;
        }

        if (table.DiscriminatorNamespace.Length == 0)
        {
            sb.WriteByte((byte)' ');
            sb.WriteBytes(table.DiscriminatorLocalUtf8);
            sb.Write("=\""u8);
            sb.WriteBytes(caseTokenUtf8);
            sb.WriteByte((byte)'"');
            return;
        }

        string? discPrefix = scope.TryLookupNonEmptyPrefix(table.DiscriminatorNamespace);
        if (discPrefix is null)
        {
            discPrefix = scope.AllocateNativePrefix();
            scope.PushSyntheticBinding(discPrefix, table.DiscriminatorNamespace);
            deferredDiscPrefix = discPrefix;
        }
        sb.WriteByte((byte)' ');
        sb.WriteUtf8Name(discPrefix);
        sb.WriteByte((byte)':');
        sb.WriteBytes(table.DiscriminatorLocalUtf8);
        sb.Write("=\""u8);
        sb.WriteBytes(caseTokenUtf8);
        sb.WriteByte((byte)'"');
    }

    private static void WriteDirectUnionScalarBody(
        FastScalarKind scalar,
        object caseValue,
        bool emitDeferredXsi,
        string? deferredDiscPrefix,
        byte[] discNsEscapedUtf8,
        byte[] nsDecl,
        byte[] closeTag,
        bool includeNsDecl,
        string elemDefaultNs,
        int depth,
        XmlSerializerOptions? options,
        bool indented,
        ref FastUtf8Buffer sb,
        ref QNameWriteScope scope)
    {
        if (ReflectionFastCommon.IsQualifiedNameScalar(scalar))
        {
            UnpackQualifiedName(caseValue, out string localName, out string ns, out bool isEmpty);
            if (isEmpty)
            {
                WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, discNsEscapedUtf8, nsDecl, includeNsDecl);
                sb.Write(" />"u8);
                return;
            }
            FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, ns, scope.Edition);
            string? pfx = scope.TryLookupPrefix(ns, elemDefaultNs);
            if (pfx is null)
            {
                int synIdx = 0;
                pfx = scope.AllocateSyntheticPrefix(ref synIdx);
                sb.Write(" xmlns:"u8);
                sb.WriteUtf8Name(pfx);
                sb.Write("=\""u8);
                FastXmlEscape.WriteAttribute(ref sb, ns);
                sb.WriteByte((byte)'"');
            }
            WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, discNsEscapedUtf8, nsDecl, includeNsDecl);
            sb.WriteByte((byte)'>');
            if (pfx.Length != 0)
            {
                sb.WriteUtf8Name(pfx);
                sb.WriteByte((byte)':');
            }
            sb.WriteUtf8Name(localName);
            sb.WriteBytes(closeTag);
            return;
        }

        WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, discNsEscapedUtf8, nsDecl, includeNsDecl);
        if (scalar == FastScalarKind.DataContractDateTimeOffset)
        {
            sb.WriteByte((byte)'>');
            DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, (DateTimeOffset)caseValue, elemDefaultNs, indented, options, depth);
            sb.WriteBytes(closeTag);
            return;
        }
        int tagEnd = sb.Length;
        sb.WriteByte((byte)'>');
        int bodyPos = sb.Length;
        WriteScalarValue(scalar, caseValue, ref sb);
        if (sb.Length > bodyPos)
        {
            sb.WriteBytes(closeTag);
        }
        else
        {
            sb.Length = tagEnd;
            sb.Write(" />"u8);
        }
    }

    // -------------------------------------------------------------------------
    // Zero-Boxing JIT Compiled Writer for Custom [Union] Structs (TryGetValue / HasValue)
    // -------------------------------------------------------------------------

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2090", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledTypedRootWriter<T>? TryEnsureCompiledStructUnionWriter<T>(FastWritePlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported || !typeof(T).IsValueType || typeof(T) != plan.Type)
            return null;
        if (Volatile.Read(ref plan.StructCompilationState) == CompilationCompleted)
            return (CompiledTypedRootWriter<T>?)plan.CompiledStructRoot;

        lock (s_compileLock)
        {
            if (plan.StructCompilationState != CompilationUncompiled)
                return (CompiledTypedRootWriter<T>?)plan.CompiledStructRoot;

            int nextState = CompilationUncompiled;
            plan.StructCompilationState = CompilationInProgress;
            try
            {
                CompiledTypedRootWriter<T>? compiled = TryCompileStructUnionWriterCore<T>(plan);
                if (compiled is not null)
                    plan.CompiledStructRoot = compiled;
                nextState = CompilationCompleted;
                return compiled;
            }
            finally
            {
                Volatile.Write(ref plan.StructCompilationState, nextState);
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2090", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledTypedRootWriter<T>? TryCompileStructUnionWriterCore<T>(FastWritePlan plan)
    {
        FastUnionWriteTable? table = plan.UnionTable;
        if (table is null || table.IsFSharp || table.Representation != XmlUnionRepresentation.Tagged ||
            plan.IsCyclicGraph || plan.HasDeclinableCollisionRisk || plan.HasQNameAttributes ||
            UnionCompat.ImplementsIUnion(typeof(T)))
            return null;

        // Inspect custom boxing-free [Union] struct: optional bool HasValue + bool TryGetValue(out TCase) per case.
        bool structIsReadOnly = typeof(T).IsDefined(typeof(IsReadOnlyAttribute), inherit: false);
        PropertyInfo? hasValueProp = typeof(T).GetProperty("HasValue", BindingFlags.Public | BindingFlags.Instance);
        MethodInfo? hasValueGetter = hasValueProp is not null && hasValueProp.PropertyType == typeof(bool) ? hasValueProp.GetMethod : null;
        bool needsDefensiveCopy = !structIsReadOnly &&
            hasValueGetter is not null &&
            !hasValueGetter.IsDefined(typeof(IsReadOnlyAttribute), inherit: false);

        FastUnionWriteCase[] cases = table.CSharpCases;
        var tryGetMethods = new MethodInfo[cases.Length];
        MethodInfo[] allMethods = typeof(T).GetMethods(BindingFlags.Public | BindingFlags.Instance);
        for (int i = 0; i < cases.Length; i++)
        {
            FastWriteProp? ep = cases[i].TaggedElementProp;
            if (ep is null) return null;
            // Only emit zero-boxing IL for scalar or nested-element cases.
            if (ep.Kind is not (FastPropKind.ScalarElement or FastPropKind.NestedElement))
                return null;
            if (ep.Kind == FastPropKind.ScalarElement &&
                (ep.IsNullableValueType ||
                 ep.Scalar is FastScalarKind.None or FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum
                     or FastScalarKind.DataContractDateTimeOffset or FastScalarKind.ExtendedNumeric
                     or FastScalarKind.XmlQualifiedName or FastScalarKind.XmlExpandedName ||
                 GetCompiledScalarHelper(ep.Scalar) is null))
                return null;
            if (ep.Kind == FastPropKind.NestedElement && (ep.IsNullableValueType || ep.ChildPlan is null))
                return null;

            Type outParamType = cases[i].CaseType.MakeByRefType();
            MethodInfo? match = null;
            for (int m = 0; m < allMethods.Length; m++)
            {
                MethodInfo cand = allMethods[m];
                if (!string.Equals(cand.Name, "TryGetValue", StringComparison.Ordinal) || cand.ReturnType != typeof(bool))
                    continue;
                ParameterInfo[] pars = cand.GetParameters();
                if (pars.Length == 1 && pars[0].IsOut && pars[0].ParameterType == outParamType)
                {
                    match = cand;
                    break;
                }
            }
            if (match is null)
                return null;
            if (!structIsReadOnly && !match.IsDefined(typeof(IsReadOnlyAttribute), inherit: false))
                needsDefensiveCopy = true;
            tryGetMethods[i] = match;
        }

        // Precompile child plans
        for (int i = 0; i < cases.Length; i++)
        {
            if (cases[i].TaggedElementProp?.ChildPlan is { } cp)
                PrecompileChildWritePlanTree(cp);
        }

        var dm = new DynamicMethod(
            "StxStructUnionRoot_" + typeof(T).Name,
            typeof(bool),
            [typeof(FastWritePlan), typeof(T).MakeByRefType(), typeof(XmlSerializerOptions), typeof(FastUtf8Buffer).MakeByRefType()],
            typeof(ReflectionFastWrite).Module,
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        MethodInfo writeBytes = typeof(FastUtf8Buffer).GetMethod(
            nameof(FastUtf8Buffer.WriteBytes),
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(byte[])],
            modifiers: null)!;
        FieldInfo rootOpenTagField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.RootOpenTag), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo rootCloseTagField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.RootCloseTag), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo rootNilTagField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.RootNilTag), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo unionTableField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.UnionTable), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo csharpCasesField = typeof(FastUnionWriteTable).GetField(nameof(FastUnionWriteTable.CSharpCases), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo taggedPropField = typeof(FastUnionWriteCase).GetField(nameof(FastUnionWriteCase.TaggedElementProp), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo openTagField = typeof(FastWriteProp).GetField(nameof(FastWriteProp.OpenTag), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo openWithNsTagField = typeof(FastWriteProp).GetField(nameof(FastWriteProp.OpenWithNsTag), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo closeTagField = typeof(FastWriteProp).GetField(nameof(FastWriteProp.CloseTag), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo emptyTagField = typeof(FastWriteProp).GetField(nameof(FastWriteProp.EmptyTag), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo emptyWithNsTagField = typeof(FastWriteProp).GetField(nameof(FastWriteProp.EmptyWithNsTag), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo nilTagField = typeof(FastWriteProp).GetField(nameof(FastWriteProp.NilTag), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo nilWithNsTagField = typeof(FastWriteProp).GetField(nameof(FastWriteProp.NilWithNsTag), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo childPlanField = typeof(FastWriteProp).GetField(nameof(FastWriteProp.ChildPlan), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo bodyDefaultNsField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.BodyDefaultNamespace), BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo declinedField = typeof(FastUtf8Buffer).GetField(nameof(FastUtf8Buffer.Declined), BindingFlags.NonPublic | BindingFlags.Instance)!;
        MethodInfo throwNullCase = typeof(ReflectionFastWrite).GetMethod(nameof(ThrowNonNullableUnionCaseHelper), BindingFlags.NonPublic | BindingFlags.Static)!;

        Label writeNilRoot = il.DefineLabel();
        Label retTrue = il.DefineLabel();

        LocalBuilder? copyLocal = null;
        if (needsDefensiveCopy)
        {
            // Defensively copy non-readonly structs so mutating HasValue/TryGetValue cannot modify caller's `in T`.
            copyLocal = il.DeclareLocal(typeof(T));
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldobj, typeof(T));
            il.Emit(OpCodes.Stloc, copyLocal);
        }

        if (hasValueGetter is not null)
        {
            if (copyLocal is not null)
                il.Emit(OpCodes.Ldloca, copyLocal);
            else
                il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, hasValueGetter);
            il.Emit(OpCodes.Brfalse, writeNilRoot);
        }

        LocalBuilder casesLocal = il.DeclareLocal(typeof(FastUnionWriteCase[]));
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, unionTableField);
        il.Emit(OpCodes.Ldfld, csharpCasesField);
        il.Emit(OpCodes.Stloc, casesLocal);

        for (int i = 0; i < cases.Length; i++)
        {
            FastUnionWriteCase c = cases[i];
            FastWriteProp ep = c.TaggedElementProp!;
            bool sameNs = ep.HasPrefix || string.Equals(ep.NamespaceUri, plan.BodyDefaultNamespace, StringComparison.Ordinal);

            LocalBuilder caseValLocal = il.DeclareLocal(c.CaseType);
            Label nextCase = il.DefineLabel();

            if (copyLocal is not null)
                il.Emit(OpCodes.Ldloca, copyLocal);
            else
                il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloca, caseValLocal);
            il.Emit(OpCodes.Call, tryGetMethods[i]);
            il.Emit(OpCodes.Brfalse, nextCase);

            if (!c.CaseType.IsValueType)
            {
                Label nonNullCase = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, caseValLocal);
                il.Emit(OpCodes.Brtrue, nonNullCase);
                if (c.IsNullable)
                {
                    il.Emit(OpCodes.Br, writeNilRoot);
                }
                else
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Call, throwNullCase);
                }
                il.MarkLabel(nonNullCase);
            }

            // Write <UnionRoot>
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, rootOpenTagField);
            il.Emit(OpCodes.Call, writeBytes);

            // Load ep = cases[i].TaggedElementProp
            LocalBuilder epLocal = il.DeclareLocal(typeof(FastWriteProp));
            il.Emit(OpCodes.Ldloc, casesLocal);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Ldfld, taggedPropField);
            il.Emit(OpCodes.Stloc, epLocal);

            if (ep.Kind == FastPropKind.ScalarElement)
            {
                MethodInfo helper = GetCompiledScalarHelper(ep.Scalar)!;
                bool isRefScalar = ReflectionFastCommon.IsReferenceScalar(ep.Scalar);
                il.Emit(OpCodes.Ldarg_3); // ref sb
                il.Emit(OpCodes.Ldloc, caseValLocal);
                il.Emit(OpCodes.Ldloc, epLocal);
                il.Emit(OpCodes.Ldfld, sameNs ? openTagField : openWithNsTagField);
                il.Emit(OpCodes.Ldloc, epLocal);
                il.Emit(OpCodes.Ldfld, closeTagField);
                if (isRefScalar)
                {
                    il.Emit(OpCodes.Ldloc, epLocal);
                    il.Emit(OpCodes.Ldfld, sameNs ? emptyTagField : emptyWithNsTagField);
                    il.Emit(OpCodes.Ldloc, epLocal);
                    il.Emit(OpCodes.Ldfld, sameNs ? nilTagField : nilWithNsTagField);
                    il.Emit(OpCodes.Ldc_I4_0); // ignoreNull = false (already non-null)
                }
                else if (ep.Scalar is FastScalarKind.MemoryByte or FastScalarKind.ReadOnlyMemoryByte or FastScalarKind.XmlHexBinary or FastScalarKind.ArraySegmentByte)
                {
                    il.Emit(OpCodes.Ldloc, epLocal);
                    il.Emit(OpCodes.Ldfld, sameNs ? emptyTagField : emptyWithNsTagField);
                    il.Emit(OpCodes.Ldc_I4_0); // ignoreDefault = false (never omit union case!)
                }
                else
                {
                    il.Emit(OpCodes.Ldc_I4_0); // ignoreDefault = false (never omit union case!)
                }
                il.Emit(OpCodes.Call, helper);
            }
            else
            {
                // NestedElement (class or struct)
                il.Emit(OpCodes.Ldarg_3); // ref sb
                if (c.CaseType.IsValueType)
                    il.Emit(OpCodes.Ldloca, caseValLocal);
                else
                    il.Emit(OpCodes.Ldloc, caseValLocal);
                il.Emit(OpCodes.Ldloc, epLocal);
                il.Emit(OpCodes.Ldloc, epLocal);
                il.Emit(OpCodes.Ldfld, childPlanField);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, bodyDefaultNsField);
                il.Emit(OpCodes.Ldc_I4_0); // depth = 0 (helper uses depth + 1)
                il.Emit(OpCodes.Ldarg_2);  // options
                // ignoreNull / ignoreDefault for child's own properties
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Call, typeof(ReflectionFastWrite).GetMethod(nameof(GetOptIgnoreNullHelper), BindingFlags.NonPublic | BindingFlags.Static)!);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Call, typeof(ReflectionFastWrite).GetMethod(nameof(GetOptIgnoreDefaultHelper), BindingFlags.NonPublic | BindingFlags.Static)!);
                if (c.CaseType.IsValueType)
                    il.Emit(OpCodes.Call, s_writeNestedStructElem.MakeGenericMethod(c.CaseType));
                else
                    il.Emit(OpCodes.Call, s_writeNestedElem);
            }

            // Write </UnionRoot>
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, rootCloseTagField);
            il.Emit(OpCodes.Call, writeBytes);

            il.Emit(OpCodes.Br, retTrue);
            il.MarkLabel(nextCase);
        }

        il.MarkLabel(writeNilRoot);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, rootNilTagField);
        il.Emit(OpCodes.Call, writeBytes);

        il.MarkLabel(retTrue);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldfld, declinedField);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);

        return dm.CreateDelegate<CompiledTypedRootWriter<T>>();
    }

    [DoesNotReturn]
    private static void ThrowNonNullableUnionCaseHelper(FastWritePlan plan, int caseIndex)
    {
        FastUnionWriteTable table = plan.UnionTable!;
        ThrowHelper.ThrowInvalidOperationException($"Null cannot represent non-nullable union case '{table.CSharpCases[caseIndex].CaseType}' on '{table.UnionType}'.");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool GetOptIgnoreNullHelper(XmlSerializerOptions options) =>
        options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool GetOptIgnoreDefaultHelper(XmlSerializerOptions options) =>
        options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;

    // -------------------------------------------------------------------------
    // CoreXmlWriter Union Support
    // -------------------------------------------------------------------------

    private static void WriteUnionToCoreWriter(
        FastWritePlan unionPlan, string elemName, string elemNs, object value,
        CoreXmlWriter writer, int depth, XmlSerializerOptions? options,
        bool ignoreNull, bool ignoreDefault, bool legacyIgnoreNull,
        ref List<object>? activeCycles)
    {
        if (options is not null && depth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        if (!unionPlan.Type.IsInstanceOfType(value))
            ThrowHelper.ThrowValueNotAssignable(unionPlan.Type, nameof(value));

        FastUnionWriteTable table = unionPlan.UnionTable!;
        bool trackCycle = unionPlan.IsCyclicGraph && !unionPlan.Type.IsValueType;
        if (trackCycle)
        {
            if (activeCycles is not null)
            {
                for (int i = 0; i < activeCycles.Count; i++)
                {
                    if (ReferenceEquals(activeCycles[i], value))
                        ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                }
            }
            (activeCycles ??= []).Add(value);
        }

        try
        {
            bool indented = options is { WriteIndented: true };
            writer.WriteStartElement(elemName, elemNs);

            if (table.IsFSharp)
            {
                bool wroteFs = WriteFSharpUnionToCoreWriter(table, value, writer, depth, options, indented, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
                if (indented && wroteFs) XmlSerializer.WriteLayoutForSlot(writer, depth, options!);
                writer.WriteEndElement();
                return;
            }

            (Type? caseType, object? caseValue) = table.CSharpDeconstructor!(value);
            if (caseType is null)
            {
                writer.WriteAttributeString("xsi", "nil", XsiNamespace, "true");
                writer.WriteEndElement();
                return;
            }
            FastUnionWriteCase? caseEntry = table.FindCSharpCase(caseType);
            if (caseEntry is null)
                ThrowHelper.ThrowNotSupportedException($"Union '{table.UnionType}' returned undeclared case type '{caseType}'.");
            if (caseValue is null)
            {
                if (!caseEntry.IsNullable)
                    ThrowHelper.ThrowInvalidOperationException($"Null cannot represent non-nullable union case '{caseType}' on '{table.UnionType}'.");
                writer.WriteAttributeString("xsi", "nil", XsiNamespace, "true");
                writer.WriteEndElement();
                return;
            }

            if (table.Representation == XmlUnionRepresentation.Tagged)
            {
                bool wroteTagged = WriteSingleElementToCoreWriter(caseEntry.TaggedElementProp!, value, caseValue, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
                if (indented && wroteTagged) XmlSerializer.WriteLayoutForSlot(writer, depth, options!);
                writer.WriteEndElement();
                return;
            }

            if (table.Representation == XmlUnionRepresentation.DiscriminatorAttribute)
                WriteUnionDiscriminatorToCoreWriter(writer, table, caseEntry.Name);

            bool wroteCaseChild = false;
            if (caseEntry.DirectScalar != FastScalarKind.None)
            {
                WriteDirectUnionScalarToCoreWriter(writer, caseEntry.DirectScalar, caseEntry.ActualCaseType, caseValue, options);
            }
            else
            {
                FastWritePlan child = caseEntry.DirectChildPlan!;
                bool trackCaseCycle = (unionPlan.IsCyclicGraph || child.IsCyclicGraph) && !child.Type.IsValueType;
                if (trackCaseCycle)
                {
                    if (activeCycles is not null)
                    {
                        for (int i = 0; i < activeCycles.Count; i++)
                        {
                            if (ReferenceEquals(activeCycles[i], caseValue))
                                ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                        }
                    }
                    (activeCycles ??= []).Add(caseValue);
                }
                try
                {
                    wroteCaseChild = WriteBodyToCoreWriterInterpreted(child, caseValue, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
                }
                finally
                {
                    if (trackCaseCycle)
                        activeCycles!.RemoveAt(activeCycles.Count - 1);
                }
            }
            if (indented && wroteCaseChild) XmlSerializer.WriteLayoutForSlot(writer, depth, options!);
            writer.WriteEndElement();
        }
        finally
        {
            if (trackCycle)
                activeCycles!.RemoveAt(activeCycles.Count - 1);
        }
    }

    private static bool WriteFSharpUnionToCoreWriter(
        FastUnionWriteTable table, object value, CoreXmlWriter writer, int depth,
        XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, bool legacyIgnoreNull,
        ref List<object>? activeCycles)
    {
        int tag = table.FSharpReadTag!(value);
        FastFSharpUnionWriteCase? caseEntry = table.FindFSharpCase(tag);
        if (caseEntry is null)
            ThrowHelper.ThrowInvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Unknown F# union tag {tag} on '{table.UnionType}'."));

        object?[] fieldValues = caseEntry.TotalFieldCount == 0 ? [] : caseEntry.ReadFields(value);

        if (table.Representation == XmlUnionRepresentation.Tagged)
        {
            if (options is not null && depth + 1 >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
            if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
            writer.WriteStartElement(caseEntry.XmlName, caseEntry.NamespaceUri);
            WriteFSharpAttrFieldsToCoreWriter(caseEntry.AttrFields, fieldValues, writer);
            bool wroteField = false;
            for (int i = 0; i < caseEntry.ElemFields.Length; i++)
            {
                FastFSharpUnionWriteField f = caseEntry.ElemFields[i];
                object? val = fieldValues[f.FieldIndex];
                if (val is null && legacyIgnoreNull) continue;
                if (WriteSingleElementToCoreWriter(f.ElementProp!, value, val, writer, depth + 1, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles))
                    wroteField = true;
            }
            if (indented && wroteField) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
            writer.WriteEndElement();
            return true;
        }

        WriteUnionDiscriminatorToCoreWriter(writer, table, caseEntry.XmlName);
        WriteFSharpAttrFieldsToCoreWriter(caseEntry.AttrFields, fieldValues, writer);
        bool wroteDiscField = false;
        for (int i = 0; i < caseEntry.ElemFields.Length; i++)
        {
            FastFSharpUnionWriteField f = caseEntry.ElemFields[i];
            object? val = fieldValues[f.FieldIndex];
            if (val is null && legacyIgnoreNull) continue;
            if (WriteSingleElementToCoreWriter(f.ElementProp!, value, val, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles))
                wroteDiscField = true;
        }
        return wroteDiscField;
    }

    private static void WriteFSharpAttrFieldsToCoreWriter(FastFSharpUnionWriteField[] attrFields, object?[] fieldValues, CoreXmlWriter writer)
    {
        for (int i = 0; i < attrFields.Length; i++)
        {
            FastFSharpUnionWriteField f = attrFields[i];
            object? val = fieldValues[f.FieldIndex];
            if (val is null) continue;
            writer.WriteAttributeString(f.XmlName, Scalar.FormatDeclared(val, f.FieldType));
        }
    }

    private static void WriteUnionDiscriminatorToCoreWriter(CoreXmlWriter writer, FastUnionWriteTable table, string caseToken)
    {
        if (table.UseXsiType)
            writer.WriteAttributeString("xsi", "type", XsiNamespace, caseToken);
        else if (table.DiscriminatorNamespace.Length > 0)
            writer.WriteAttributeString(table.DiscriminatorLocal, table.DiscriminatorNamespace, caseToken);
        else
            writer.WriteAttributeString(table.DiscriminatorLocal, caseToken);
    }

    private static void WriteDirectUnionScalarToCoreWriter(CoreXmlWriter writer, FastScalarKind scalar, Type actualType, object value, XmlSerializerOptions? options)
    {
        switch (scalar)
        {
            case FastScalarKind.String:
                string s = (string)value;
                if (s.Length > 0) writer.WriteString(s);
                break;
            case FastScalarKind.ByteArray:
                byte[] b = (byte[])value;
                if (b.Length > 0) writer.WriteBase64(b, 0, b.Length);
                break;
            case FastScalarKind.MemoryByte:
                XmlSerializer.WriteBase64Memory(writer, (Memory<byte>)value);
                break;
            case FastScalarKind.ReadOnlyMemoryByte:
                XmlSerializer.WriteBase64Memory(writer, (ReadOnlyMemory<byte>)value);
                break;
            case FastScalarKind.ArraySegmentByte:
                ArraySegment<byte> seg = (ArraySegment<byte>)value;
                if (seg.Count > 0) writer.WriteBase64(seg.Array!, seg.Offset, seg.Count);
                break;
            case FastScalarKind.XmlQualifiedName:
            case FastScalarKind.XmlExpandedName:
                int synIdx = 0;
                WriteQualifiedNameTextToCoreWriter(writer, value, options, ref synIdx);
                break;
            case FastScalarKind.DataContractEnum:
                string dcText = FormatDataContractEnumToString(actualType, value);
                if (dcText.Length > 0) writer.WriteString(dcText);
                break;
            case FastScalarKind.DataContractDateTimeOffset:
                DataContractDateTimeOffsetConverter.WriteCoreDateTimeOffset(writer, (DateTimeOffset)value);
                break;
            default:
                string formatted = Scalar.Format(value, actualType);
                if (formatted.Length > 0) writer.WriteString(formatted);
                break;
        }
    }

    // -------------------------------------------------------------------------
    // Chunked Streaming Async Union Support
    // -------------------------------------------------------------------------

    private static async ValueTask WriteUnionStreamingRootAsync(
        FastWritePlan unionPlan, object value, XmlSerializerOptions options,
        XmlSerializer.StreamingBufferSink sink, CancellationToken cancellationToken)
    {
        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        bool indented = options.WriteIndented;

        using var stage = new StreamingStage(sink, options.DefaultBufferSize);
        var scope = new QNameWriteScope(
            unionPlan.ActiveRootPrefixes,
            options.XmlEdition,
            xsiInScope: unionPlan.XsiPrebound,
            historyCount: unionPlan.ActiveRootPrefixes?.History.Length ?? 1);

        await WriteUnionElementStreamingAsync(
            stage, unionPlan, value,
            openPrefix: unionPlan.RootOpenPrefix,
            hoistedNsPrefix: unionPlan.RootHoistedNsPrefix,
            nsDecl: unionPlan.RootNsSuffix,
            closeTag: unionPlan.RootCloseTag,
            elemDefaultNs: unionPlan.BodyDefaultNamespace,
            includeNsDecl: unionPlan.RootNsSuffix.Length != 0,
            isRoot: true,
            depth: 0,
            options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);

        if (stage.Sink.IsCompleted) return;
        cancellationToken.ThrowIfCancellationRequested();
        await stage.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static async ValueTask WriteUnionElementStreamingAsync(
        StreamingStage stage, FastWritePlan unionPlan, object value,
        byte[] openPrefix, byte[] hoistedNsPrefix, byte[] nsDecl, byte[] closeTag,
        string elemDefaultNs, bool includeNsDecl, bool isRoot,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        if (depth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        if (!unionPlan.Type.IsInstanceOfType(value))
            ThrowHelper.ThrowValueNotAssignable(unionPlan.Type, nameof(value));

        FastUnionWriteTable table = unionPlan.UnionTable!;
        bool trackCycle = unionPlan.IsCyclicGraph && !unionPlan.Type.IsValueType;
        if (trackCycle)
            scope.PushActiveCycleRef(value);

        int savedSyn = scope.SyntheticCount;
        bool savedXsi = scope.XsiInScope;
        int savedHistory = scope.HistoryCount;
        if (!isRoot)
            scope.HistoryCount++;

        try
        {
            if (table.IsFSharp)
            {
                await WriteFSharpUnionStreamingAsync(
                    stage, table, value, openPrefix, hoistedNsPrefix, nsDecl, closeTag, elemDefaultNs,
                    includeNsDecl, depth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                return;
            }

            (Type? caseType, object? caseValue) = table.CSharpDeconstructor!(value);
            if (caseType is null)
            {
                WriteUnionNilToStage(stage, openPrefix, hoistedNsPrefix, nsDecl, includeNsDecl, scope.XsiInScope);
                return;
            }
            FastUnionWriteCase? caseEntry = table.FindCSharpCase(caseType);
            if (caseEntry is null)
                ThrowHelper.ThrowNotSupportedException($"Union '{table.UnionType}' returned undeclared case type '{caseType}'.");
            if (caseValue is null)
            {
                if (!caseEntry.IsNullable)
                    ThrowHelper.ThrowInvalidOperationException($"Null cannot represent non-nullable union case '{caseType}' on '{table.UnionType}'.");
                WriteUnionNilToStage(stage, openPrefix, hoistedNsPrefix, nsDecl, includeNsDecl, scope.XsiInScope);
                return;
            }

            if (table.Representation == XmlUnionRepresentation.Tagged)
            {
                stage.WriteBytes(openPrefix);
                if (hoistedNsPrefix.Length != 0) stage.WriteBytes(hoistedNsPrefix);
                if (includeNsDecl) stage.WriteBytes(nsDecl);
                stage.WriteByte((byte)'>');
                await WriteSingleElementStreamingAsync(
                    stage, caseEntry.TaggedElementProp!, value, caseValue, elemDefaultNs, depth, options, indented, ignoreNull, ignoreDefault, true, scope, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
                if (indented) WriteLayoutToStage(stage, options, depth);
                stage.WriteBytes(closeTag);
                return;
            }

            // DiscriminatorAttribute or Unwrapped
            if (caseEntry.DirectScalar != FastScalarKind.None)
            {
                WriteDirectUnionScalarToStage(
                    stage, table, caseEntry, caseValue, openPrefix, hoistedNsPrefix, nsDecl, closeTag,
                    includeNsDecl, elemDefaultNs, depth, options, indented, ref scope);
                return;
            }

            FastWritePlan child = caseEntry.DirectChildPlan!;
            bool bodyWillTrackCycle = child.IsCyclicGraph && !child.Type.IsValueType && child.HasNonScalarMembers;
            bool trackCaseCycle = !bodyWillTrackCycle && (unionPlan.IsCyclicGraph || child.IsCyclicGraph) && !child.Type.IsValueType;
            if (trackCaseCycle)
                scope.PushActiveCycleRef(caseValue);
            try
            {
                WriteDirectUnionObjectStartToStage(
                    stage, table, caseEntry.NameUtf8, child, caseValue,
                    openPrefix, hoistedNsPrefix, nsDecl, includeNsDecl, elemDefaultNs,
                    ignoreDefault, options.RespectNullableAnnotations, ref scope);
                bool wrote = await WriteBodyStreamingAsync(
                    stage, child, caseValue, elemDefaultNs, depth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
                if (wrote)
                {
                    if (indented) WriteLayoutToStage(stage, options, depth);
                    stage.WriteBytes(closeTag);
                }
                else
                {
                    stage.WriteSpan(" />"u8);
                }
            }
            finally
            {
                if (trackCaseCycle)
                    scope.PopActiveCycleRef();
            }
        }
        finally
        {
            scope.RestoreSyntheticCount(savedSyn);
            scope.XsiInScope = savedXsi;
            scope.HistoryCount = savedHistory;
            if (trackCycle)
                scope.PopActiveCycleRef();
        }
    }

    private static async ValueTask WriteFSharpUnionStreamingAsync(
        StreamingStage stage, FastUnionWriteTable table, object value,
        byte[] openPrefix, byte[] hoistedNsPrefix, byte[] nsDecl, byte[] closeTag,
        string elemDefaultNs, bool includeNsDecl,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        int tag = table.FSharpReadTag!(value);
        FastFSharpUnionWriteCase? caseEntry = table.FindFSharpCase(tag);
        if (caseEntry is null)
            ThrowHelper.ThrowInvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Unknown F# union tag {tag} on '{table.UnionType}'."));

        object?[] fieldValues = caseEntry.TotalFieldCount == 0 ? [] : caseEntry.ReadFields(value);
        bool legacyIgnoreNull = options.IgnoreNullValues;

        if (table.Representation == XmlUnionRepresentation.Tagged)
        {
            if (depth + 1 >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

            stage.WriteBytes(openPrefix);
            if (hoistedNsPrefix.Length != 0) stage.WriteBytes(hoistedNsPrefix);
            if (includeNsDecl) stage.WriteBytes(nsDecl);
            stage.WriteByte((byte)'>');
            if (indented) WriteLayoutToStage(stage, options, depth + 1);

            string? dynPfx = scope.HasSyntheticBindings && !caseEntry.HasPrefix && caseEntry.NamespaceUri.Length != 0
                ? scope.TryLookupNonEmptyPrefix(caseEntry.NamespaceUri)
                : null;
            bool caseSameNs = dynPfx is not null || caseEntry.HasPrefix || string.Equals(caseEntry.NamespaceUri, elemDefaultNs, StringComparison.Ordinal);
            string caseDefaultNs = dynPfx is not null || caseEntry.HasPrefix ? elemDefaultNs : caseEntry.NamespaceUri;
            byte[] caseOpenPrefix = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + caseEntry.XmlName) : caseEntry.OpenPrefix;
            byte[] caseCloseTag = dynPfx is not null ? Encoding.UTF8.GetBytes("</" + dynPfx + ":" + caseEntry.XmlName + ">") : caseEntry.CloseTag;

            int savedCaseHistory = scope.HistoryCount;
            scope.HistoryCount++;
            try
            {
                WriteFSharpCaseStartToStage(stage, caseOpenPrefix, caseEntry.AttrFields, fieldValues, caseEntry.NsDecl, includeNsDecl: !caseSameNs);
                bool caseWrote = false;
                for (int i = 0; i < caseEntry.ElemFields.Length; i++)
                {
                    if (stage.Sink.IsCompleted) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    FastFSharpUnionWriteField f = caseEntry.ElemFields[i];
                    object? val = fieldValues[f.FieldIndex];
                    if (val is null && legacyIgnoreNull) continue;
                    caseWrote = await WriteSingleElementStreamingAsync(
                        stage, f.ElementProp!, value, val, caseDefaultNs, depth + 1, options, indented, ignoreNull, ignoreDefault, caseWrote, scope, cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return;
                }
                if (caseWrote)
                {
                    if (indented) WriteLayoutToStage(stage, options, depth + 1);
                    stage.WriteBytes(caseCloseTag);
                }
                else
                {
                    stage.WriteSpan(" />"u8);
                }
            }
            finally
            {
                scope.HistoryCount = savedCaseHistory;
            }

            if (indented) WriteLayoutToStage(stage, options, depth);
            stage.WriteBytes(closeTag);
            return;
        }

        // F# DiscriminatorAttribute
        WriteFSharpDiscStartToStage(stage, table, caseEntry, fieldValues, openPrefix, hoistedNsPrefix, nsDecl, includeNsDecl, ref scope);
        bool wrote = false;
        for (int i = 0; i < caseEntry.ElemFields.Length; i++)
        {
            if (stage.Sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();
            FastFSharpUnionWriteField f = caseEntry.ElemFields[i];
            object? val = fieldValues[f.FieldIndex];
            if (val is null && legacyIgnoreNull) continue;
            wrote = await WriteSingleElementStreamingAsync(
                stage, f.ElementProp!, value, val, elemDefaultNs, depth, options, indented, ignoreNull, ignoreDefault, wrote, scope, cancellationToken).ConfigureAwait(false);
            if (stage.Sink.IsCompleted) return;
        }
        if (wrote)
        {
            if (indented) WriteLayoutToStage(stage, options, depth);
            stage.WriteBytes(closeTag);
        }
        else
        {
            stage.WriteSpan(" />"u8);
        }
    }

    private static void WriteUnionNilToStage(
        StreamingStage stage, byte[] openPrefix, byte[] hoistedNsPrefix, byte[] nsDecl, bool includeNsDecl, bool xsiInScope)
    {
        stage.WriteBytes(openPrefix);
        if (hoistedNsPrefix.Length != 0) stage.WriteBytes(hoistedNsPrefix);
        stage.WriteBytes(s_xsiNilAttr);
        if (!xsiInScope) stage.WriteBytes(s_xmlnsXsiDecl);
        if (includeNsDecl) stage.WriteBytes(nsDecl);
        stage.WriteSpan(" />"u8);
    }

    private static void WriteDirectUnionScalarToStage(
        StreamingStage stage, FastUnionWriteTable table, FastUnionWriteCase caseEntry, object caseValue,
        byte[] openPrefix, byte[] hoistedNsPrefix, byte[] nsDecl, byte[] closeTag,
        bool includeNsDecl, string elemDefaultNs, int depth, XmlSerializerOptions options, bool indented, ref QNameWriteScope scope)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            bool emitDeferredXsi = false;
            string? deferredDiscPrefix = null;
            sb.WriteBytes(openPrefix);
            if (hoistedNsPrefix.Length != 0) sb.WriteBytes(hoistedNsPrefix);
            if (table.Representation == XmlUnionRepresentation.DiscriminatorAttribute)
                WriteUnionDiscriminatorAttr(table, caseEntry.NameUtf8, ref sb, ref scope, out emitDeferredXsi, out deferredDiscPrefix);
            WriteDirectUnionScalarBody(
                caseEntry.DirectScalar, caseValue, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8,
                nsDecl, closeTag, includeNsDecl, elemDefaultNs, depth, options, indented, ref sb, ref scope);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteDirectUnionObjectStartToStage(
        StreamingStage stage, FastUnionWriteTable table, byte[] caseTokenUtf8, FastWritePlan child, object caseValue,
        byte[] openPrefix, byte[] hoistedNsPrefix, byte[] nsDecl, bool includeNsDecl, string elemDefaultNs,
        bool ignoreDefault, bool respectNullable, ref QNameWriteScope scope)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            bool emitDeferredXsi = false;
            string? deferredDiscPrefix = null;
            sb.WriteBytes(openPrefix);
            if (hoistedNsPrefix.Length != 0) sb.WriteBytes(hoistedNsPrefix);
            if (table.Representation == XmlUnionRepresentation.DiscriminatorAttribute)
                WriteUnionDiscriminatorAttr(table, caseTokenUtf8, ref sb, ref scope, out emitDeferredXsi, out deferredDiscPrefix);
            int attrSynIdx = 0;
            if (child.HasAttributes)
                WriteAttributes(child, caseValue, ref sb, elemDefaultNs, ignoreDefault, respectNullable, ref scope, ref attrSynIdx);
            WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8, nsDecl, includeNsDecl);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteFSharpCaseStartToStage(
        StreamingStage stage, byte[] caseOpenPrefix, FastFSharpUnionWriteField[] attrFields, object?[] fieldValues,
        byte[] caseNsDecl, bool includeNsDecl)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            sb.WriteBytes(caseOpenPrefix);
            WriteFSharpAttrFieldsToBuffer(attrFields, fieldValues, ref sb);
            if (includeNsDecl) sb.WriteBytes(caseNsDecl);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteFSharpDiscStartToStage(
        StreamingStage stage, FastUnionWriteTable table, FastFSharpUnionWriteCase caseEntry, object?[] fieldValues,
        byte[] openPrefix, byte[] hoistedNsPrefix, byte[] nsDecl, bool includeNsDecl, ref QNameWriteScope scope)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            sb.WriteBytes(openPrefix);
            if (hoistedNsPrefix.Length != 0) sb.WriteBytes(hoistedNsPrefix);
            WriteUnionDiscriminatorAttr(table, caseEntry.XmlNameUtf8, ref sb, ref scope, out bool emitDeferredXsi, out string? deferredDiscPrefix);
            WriteFSharpAttrFieldsToBuffer(caseEntry.AttrFields, fieldValues, ref sb);
            WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8, nsDecl, includeNsDecl);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    // -------------------------------------------------------------------------
    // Budget, Cycle & Collision Helpers for Unions
    // -------------------------------------------------------------------------

    private static bool EstimateUnionWithinBudget(FastWritePlan unionPlan, object instance, ref int remaining, int budgetDepth)
    {
        if (budgetDepth > 64 || !unionPlan.Type.IsInstanceOfType(instance))
            return false;
        FastUnionWriteTable table = unionPlan.UnionTable!;
        int rootOverhead = Math.Max(unionPlan.RootOpenTag.Length + unionPlan.RootCloseTag.Length, unionPlan.RootNilTag.Length) + 128;
        if (rootOverhead > remaining) return false;
        remaining -= rootOverhead;

        if (table.IsFSharp)
        {
            int tag = table.FSharpReadTag!(instance);
            FastFSharpUnionWriteCase? c = table.FindFSharpCase(tag);
            if (c is null) return false;
            int caseOverhead = c.OpenPrefix.Length + c.NsDecl.Length + c.CloseTag.Length + 64;
            if (caseOverhead > remaining) return false;
            remaining -= caseOverhead;
            object?[] vals = c.TotalFieldCount == 0 ? [] : c.ReadFields(instance);
            for (int i = 0; i < c.AttrFields.Length; i++)
            {
                FastFSharpUnionWriteField af = c.AttrFields[i];
                if (!TryEstimateScalarMaxBytes(af.AttrScalar, af.ActualType, vals[af.FieldIndex], isAttribute: true, ref remaining))
                    return false;
            }
            for (int i = 0; i < c.ElemFields.Length; i++)
            {
                FastFSharpUnionWriteField ef = c.ElemFields[i];
                if (!EstimateSinglePropValueWithinBudget(ef.ElementProp!, vals[ef.FieldIndex], ref remaining, budgetDepth + 1))
                    return false;
            }
            return true;
        }

        (Type? caseType, object? caseValue) deconstructed;
        try { deconstructed = table.CSharpDeconstructor!(instance); }
        catch (NotSupportedException) { return false; }
        (Type? caseType, object? caseValue) = deconstructed;
        if (caseType is null) return true;
        FastUnionWriteCase? caseEntry = table.FindCSharpCase(caseType);
        if (caseEntry is null) return false;
        if (caseValue is null) return caseEntry.IsNullable;

        if (table.Representation == XmlUnionRepresentation.Tagged)
            return EstimateSinglePropValueWithinBudget(caseEntry.TaggedElementProp!, caseValue, ref remaining, budgetDepth + 1);
        if (caseEntry.DirectScalar != FastScalarKind.None)
            return TryEstimateScalarMaxBytes(caseEntry.DirectScalar, caseEntry.ActualCaseType, caseValue, isAttribute: false, ref remaining);
        return caseEntry.DirectChildPlan is not null && EstimateWithinBudget(caseEntry.DirectChildPlan, caseValue, ref remaining, budgetDepth + 1);
    }

    private static bool PropagateUnionWriteFlags(FastWritePlan parent, FastUnionWriteTable table, Func<FastWritePlan, FastWritePlan, bool> propagateFn)
    {
        bool changed = false;
        if (table.IsFSharp)
        {
            FastFSharpUnionWriteCase[] fsCases = table.FSharpCases;
            for (int i = 0; i < fsCases.Length; i++)
            {
                FastFSharpUnionWriteField[] elems = fsCases[i].ElemFields;
                for (int f = 0; f < elems.Length; f++)
                {
                    if (elems[f].ElementProp is { } ep)
                        changed |= PropagateFromPropWriteFlags(parent, ep, propagateFn);
                }
            }
        }
        else
        {
            FastUnionWriteCase[] csCases = table.CSharpCases;
            for (int i = 0; i < csCases.Length; i++)
            {
                if (csCases[i].TaggedElementProp is { } tp)
                    changed |= PropagateFromPropWriteFlags(parent, tp, propagateFn);
                if (csCases[i].DirectChildPlan is { } dp)
                    changed |= propagateFn(parent, dp);
            }
        }
        return changed;
    }

    private static void PrecompileUnionChildPlans(FastUnionWriteTable table)
    {
        if (table.IsFSharp)
        {
            FastFSharpUnionWriteCase[] fsCases = table.FSharpCases;
            for (int i = 0; i < fsCases.Length; i++)
            {
                FastFSharpUnionWriteField[] elems = fsCases[i].ElemFields;
                for (int f = 0; f < elems.Length; f++)
                {
                    if (elems[f].ElementProp?.ChildPlan is { } cp)
                        PrecompileChildWritePlanTree(cp);
                }
            }
        }
        else
        {
            FastUnionWriteCase[] csCases = table.CSharpCases;
            for (int i = 0; i < csCases.Length; i++)
            {
                if (csCases[i].TaggedElementProp?.ChildPlan is { } tp)
                    PrecompileChildWritePlanTree(tp);
                if (csCases[i].DirectChildPlan is { } dp)
                    PrecompileChildWritePlanTree(dp);
            }
        }
    }
}
