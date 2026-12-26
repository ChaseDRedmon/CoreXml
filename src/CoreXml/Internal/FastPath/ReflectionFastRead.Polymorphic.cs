using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
    internal sealed class FastPolymorphicReadEntry
    {
        internal readonly string Token;
        internal readonly string DerivedNamespace;
        internal readonly FastReadPlan DerivedPlan;

        internal FastPolymorphicReadEntry(string token, string derivedNamespace, FastReadPlan derivedPlan)
        {
            Token = token;
            DerivedNamespace = derivedNamespace;
            DerivedPlan = derivedPlan;
        }
    }

    internal sealed class FastPolymorphicReadTable
    {
        internal readonly Type BaseType;
        internal readonly FastReadPlan? BasePlan;
        internal readonly string BaseRootName;
        internal readonly string BaseRootNamespace;
        internal readonly FastDiscriminatorMode Mode;
        internal readonly string DiscriminatorLocal;
        internal readonly byte[] DiscriminatorLocalUtf8;
        internal readonly string DiscriminatorNamespace;
        internal readonly FastPolymorphicReadEntry[] Entries;
        internal readonly Dictionary<string, FastPolymorphicReadEntry>? TokenMap;

        internal FastPolymorphicReadTable(
            Type baseType,
            FastReadPlan? basePlan,
            string baseRootName,
            string baseRootNamespace,
            FastDiscriminatorMode mode,
            string discriminatorLocal,
            string discriminatorNamespace,
            FastPolymorphicReadEntry[] entries)
        {
            BaseType = baseType;
            BasePlan = basePlan;
            BaseRootName = baseRootName;
            BaseRootNamespace = baseRootNamespace;
            Mode = mode;
            DiscriminatorLocal = discriminatorLocal;
            DiscriminatorLocalUtf8 = Encoding.UTF8.GetBytes(discriminatorLocal);
            DiscriminatorNamespace = discriminatorNamespace;
            Entries = entries;
            if (entries.Length > 8)
            {
                var map = new Dictionary<string, FastPolymorphicReadEntry>(entries.Length, StringComparer.Ordinal);
                for (int i = 0; i < entries.Length; i++)
                    map[entries[i].Token] = entries[i];
                TokenMap = map;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private FastPolymorphicReadEntry? FindByToken(string token)
        {
            if (TokenMap is not null)
                return TokenMap.TryGetValue(token, out FastPolymorphicReadEntry? e) ? e : null;
            FastPolymorphicReadEntry[] entries = Entries;
            for (int i = 0; i < entries.Length; i++)
            {
                if (string.Equals(entries[i].Token, token, StringComparison.Ordinal))
                    return entries[i];
            }
            return null;
        }

        internal FastReadPlan? ResolveXsiType(string localName, string? resolvedNs, string? currentElementNs)
        {
            string elemNs = currentElementNs ?? string.Empty;
            if (FindByToken(localName) is { } entry &&
                (resolvedNs is null ||
                 entry.DerivedNamespace.Length == 0 ||
                 string.Equals(resolvedNs, entry.DerivedNamespace, StringComparison.Ordinal) ||
                 string.Equals(resolvedNs, elemNs, StringComparison.Ordinal)))
            {
                return entry.DerivedPlan;
            }

            if (BasePlan is not null &&
                string.Equals(localName, BaseRootName, StringComparison.Ordinal) &&
                (resolvedNs is null ||
                 BaseRootNamespace.Length == 0 ||
                 string.Equals(resolvedNs, BaseRootNamespace, StringComparison.Ordinal) ||
                 string.Equals(resolvedNs, elemNs, StringComparison.Ordinal)))
            {
                return BasePlan;
            }

            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastReadPlan? ResolveCustomToken(string token) =>
            FindByToken(token)?.DerivedPlan;
    }

    // -------------------------------------------------------------------------
    // Polymorphic Read Plan Builder
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? BuildPolymorphicReadPlan(
        XmlTypeInfo polyInfo,
        XmlSerializerOptions options,
        bool allowNested,
        PlanBuildSession session)
    {
        XmlTypeInfo? baseInfo = polyInfo.PolymorphicBase;
        IReadOnlyDictionary<string, XmlTypeInfo>? derivedMap = polyInfo.DerivedTypes;
        if (baseInfo is null || derivedMap is null || derivedMap.Count == 0)
            return null;

        Type baseType = baseInfo.Type;
        if (baseType == typeof(object) || baseType.ContainsGenericParameters)
            return null;
        if (!ReflectionFastCommon.IsEligibleFastTypeInfoCore(baseInfo, checkCallbacks: true, allowPolymorphic: false))
            return null;
        if (!ReflectionFastCommon.TryHasNoRootConverter(baseType, options, baseInfo))
            return null;
        if (baseInfo.UnmappedMemberHandling is not (null or XmlUnmappedMemberHandling.Skip or XmlUnmappedMemberHandling.Disallow))
            return null;

        string rootName = baseInfo.RootName.Name;
        string rootNs = baseInfo.RootName.Namespace;
        if (!ReflectionFastCommon.IsSafeName(rootName, out bool valid4e) || !ReflectionFastCommon.IsSafeNamespace(rootNs))
            return null;

        FastDiscriminatorMode mode = ReflectionFastCommon.GetDiscriminatorMode(options);
        string discLocal = ReflectionFastCommon.GetDiscriminatorLocalName(options);
        string discNs = ReflectionFastCommon.GetDiscriminatorNamespace(options);
        if (!ReflectionFastCommon.IsSafeName(discLocal, out bool discLocal4e) || !ReflectionFastCommon.IsSafeNamespace(discNs))
            return null;
        valid4e &= discLocal4e;

        bool hasCiDiscCollision = false;
        if (ReflectionFastCommon.HasPolymorphicContractConflict(baseInfo, options, out bool baseCiConflict))
            return null;
        hasCiDiscCollision |= baseCiConflict;

        foreach (KeyValuePair<string, XmlTypeInfo> kvp in derivedMap)
        {
            if (ReflectionFastCommon.HasPolymorphicContractConflict(kvp.Value, options, out bool derivedCiConflict))
                return null;
            hasCiDiscCollision |= derivedCiConflict;
            if (!ReflectionFastCommon.IsSafeName(kvp.Key, out bool tok4e) || !ReflectionFastCommon.IsSafeNamespace(kvp.Value.RootName.Namespace))
                return null;
            valid4e &= tok4e;
        }

        if (session.PolyInProgress.TryGetValue(baseType, out FastReadPlan? activeCycle))
        {
            session.HasCycles = true;
            activeCycle.IsCyclicGraph = true;
            return activeCycle;
        }
        if (session.PolyCompleted.TryGetValue(baseType, out FastReadPlan? done))
            return done;

        var polyPlan = new FastReadPlan(
            baseType,
            rootName,
            rootNs,
            valid4e,
            session.UseDataContractDateTimeOffset,
            session.UseDataContractEnums,
            baseInfo.IsReference,
            baseInfo.UnmappedMemberHandling,
            hasDiscriminatorCaseInsensitiveCollision: hasCiDiscCollision);

        session.PolyInProgress.Add(baseType, polyPlan);
        try
        {
            FastReadPlan? basePlan = null;
            if (!baseType.IsAbstract && !baseType.IsInterface)
            {
                basePlan = BuildConcretePlanCore(baseInfo, options, allowNested, session, isRootOfSession: false, registerInSession: false);
                if (basePlan is null)
                    return null;
                session.AllPlans.Add(basePlan);
            }

            var entries = new FastPolymorphicReadEntry[derivedMap.Count];
            int entryIdx = 0;
            foreach (KeyValuePair<string, XmlTypeInfo> kvp in derivedMap)
            {
                XmlTypeInfo derivedInfo = kvp.Value;
                FastReadPlan? derivedPlan = BuildConcretePlanCore(
                    derivedInfo, options, allowNested, session, isRootOfSession: false, registerInSession: true);
                if (derivedPlan is null)
                    return null;
                entries[entryIdx++] = new FastPolymorphicReadEntry(kvp.Key, derivedInfo.RootName.Namespace, derivedPlan);
            }

            var table = new FastPolymorphicReadTable(
                baseType, basePlan, rootName, rootNs, mode, discLocal, discNs, entries);
            polyPlan.FinalizePolymorphicTable(table, valid4e, hasCiDiscCollision);

            session.PolyCompleted[baseType] = polyPlan;
            session.AllPlans.Add(polyPlan);
            return polyPlan;
        }
        finally
        {
            session.PolyInProgress.Remove(baseType);
        }
    }

    // -------------------------------------------------------------------------
    // FastXmlReader Polymorphic Resolution (Single-Pass UTF-8, Fail-Closed)
    // -------------------------------------------------------------------------

    private static bool TryResolvePolymorphicReadPlan(FastReadPlan polyPlan, ref FastXmlReader r, out FastReadPlan? selected)
    {
        selected = null;
        FastPolymorphicReadTable table = polyPlan.PolymorphicTable!;
        if (table.Mode == FastDiscriminatorMode.XsiType)
        {
            if (!r.TryReadXsiTypeDiscriminator(out bool found, out string? localName, out string? ns))
                return false;
            if (!found)
            {
                if (table.BasePlan is { } bp)
                {
                    selected = bp;
                    return true;
                }
                return false;
            }
            selected = table.ResolveXsiType(localName!, ns, r.CurrentElementNamespaceUri());
            if (selected is null)
                return false;
            r.MarkConsumedDiscriminator(FastDiscriminatorMode.XsiType);
            return true;
        }

        bool rejectAlt = table.Mode == FastDiscriminatorMode.Custom;
        if (!r.TryReadCustomDiscriminator(table.DiscriminatorLocalUtf8, table.DiscriminatorNamespace, rejectAlt, out bool customFound, out string? token))
            return false;
        if (!customFound)
        {
            if (table.BasePlan is { } bp)
            {
                selected = bp;
                return true;
            }
            return false;
        }
        selected = table.ResolveCustomToken(token!);
        if (selected is null)
            return false;
        r.MarkConsumedDiscriminator(table.Mode, table.DiscriminatorLocalUtf8, table.DiscriminatorNamespace);
        return true;
    }

    // -------------------------------------------------------------------------
    // CoreXmlReader Polymorphic Resolution & Nil Validation
    // -------------------------------------------------------------------------

    private static void ValidateCoreReaderNilDiscriminator(CoreXmlReader reader, XmlSerializerOptions options, bool isPolymorphicRoot)
    {
        if (options.TypeDiscriminatorAttribute is { } custom)
        {
            if (reader.GetAttribute("type", CoreXmlFastHelper.XsiNamespace) is not null ||
                (custom is not { Name: "type", Namespace: XmlTypeInfo.DiscriminatorNamespace } &&
                 reader.GetAttribute("type", XmlTypeInfo.DiscriminatorNamespace) is not null))
            {
                CoreXmlFastHelper.ThrowError(reader, "The element carries a different discriminator than the configured attribute.");
            }
        }
        if (isPolymorphicRoot)
        {
            string discLocal = ReflectionFastCommon.GetDiscriminatorLocalName(options);
            string discNs = ReflectionFastCommon.GetDiscriminatorNamespace(options);
            if (reader.GetAttribute(discLocal, discNs) is not null)
                CoreXmlFastHelper.ThrowError(reader, "A nil root cannot carry a discriminator.");
        }
        else if (options.UsesNestedDiscriminator)
        {
            string discLocal = ReflectionFastCommon.GetDiscriminatorLocalName(options);
            string discNs = ReflectionFastCommon.GetDiscriminatorNamespace(options);
            if (reader.GetAttribute(discLocal, discNs) is not null)
                CoreXmlFastHelper.ThrowError(reader, "A nil element cannot carry a discriminator.");
        }
    }

    private static FastReadPlan ResolvePolymorphicCoreReaderPlan(
        FastReadPlan polyPlan, CoreXmlReader reader, XmlSerializerOptions options, bool isRoot)
    {
        FastPolymorphicReadTable table = polyPlan.PolymorphicTable!;
        if (options.TypeDiscriminatorAttribute is { } custom)
        {
            if (reader.GetAttribute("type", CoreXmlFastHelper.XsiNamespace) is not null ||
                (custom is not { Name: "type", Namespace: XmlTypeInfo.DiscriminatorNamespace } &&
                 reader.GetAttribute("type", XmlTypeInfo.DiscriminatorNamespace) is not null))
            {
                CoreXmlFastHelper.ThrowError(reader, "The element carries a different discriminator than the configured attribute.");
            }
        }

        string? token = reader.GetAttribute(table.DiscriminatorLocal, table.DiscriminatorNamespace);
        if (token is null)
        {
            if (table.BasePlan is { } bp)
                return bp;
            CoreXmlFastHelper.ThrowError(reader, isRoot ? "An abstract root requires a discriminator." : "An abstract element requires a discriminator.");
        }
        if (token!.Length == 0)
            CoreXmlFastHelper.ThrowError(reader, "Unknown root discriminator.");

        if (table.Mode != FastDiscriminatorMode.XsiType)
        {
            XmlNameValidation.VerifyFourthEditionNCName(token);
            FastReadPlan? customSelected = table.ResolveCustomToken(token);
            if (customSelected is null)
                CoreXmlFastHelper.ThrowError(reader, "Unknown root discriminator.");
            return customSelected!;
        }

        string local = token;
        string? ns = null;
        int colon = token.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            if (colon == 0 || colon == token.Length - 1)
                CoreXmlFastHelper.ThrowError(reader, "Unknown root discriminator.");
            string prefix = token[..colon];
            local = token[(colon + 1)..];
            XmlNameValidation.VerifyFourthEditionNCName(prefix);
            XmlNameValidation.VerifyFourthEditionNCName(local);
            ns = reader.LookupNamespace(prefix);
            if (ns is null)
                CoreXmlFastHelper.ThrowError(reader, "Unknown root discriminator.");
        }
        else
        {
            XmlNameValidation.VerifyFourthEditionNCName(local);
        }

        FastReadPlan? selected = table.ResolveXsiType(local, ns, reader.NamespaceURI);
        if (selected is null)
            CoreXmlFastHelper.ThrowError(reader, "Unknown root discriminator.");
        return selected!;
    }
}
