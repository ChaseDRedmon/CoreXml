// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.CoreWCF
{
    internal sealed partial class StxXmlSerializer
    {
        private static PartFastPlan GetContextFastPlan(Type rootType, string namespaceUri, XmlSerializerContext serializerContext)
        {
            return _fastPlanCache.GetOrAdd((rootType, namespaceUri ?? string.Empty, serializerContext),
                static key => BuildContextFastPlan(key.Item1, key.Item2, key.Item3));
        }

        private static PartFastPlan BuildContextFastPlan(Type rootType, string namespaceUri, XmlSerializerContext serializerContext)
        {
            if (serializerContext.Options.Namespaces is { Count: > 0 } ||
                IsScalarOrCollectionForPlan(rootType) || !rootType.IsClass || rootType == typeof(object) || rootType.IsAbstract)
            {
                return PartFastPlan.UseRootOverride;
            }

            XmlTypeInfo rootInfo;
            try
            {
                rootInfo = serializerContext.GetTypeInfo(rootType);
            }
            catch
            {
                return PartFastPlan.UseRootOverride;
            }

            if (rootInfo is null)
            {
                return PartFastPlan.UseRootOverride;
            }

            string targetNs = namespaceUri ?? string.Empty;
            string nativeRootNs = rootInfo.RootName.Namespace ?? string.Empty;
            PartFastMode candidateMode;
            if (string.Equals(nativeRootNs, targetNs, StringComparison.Ordinal))
            {
                candidateMode = PartFastMode.ExactNamespaceMatch;
            }
            else if (nativeRootNs.Length == 0)
            {
                candidateMode = PartFastMode.EmptyToContractNamespace;
            }
            else
            {
                return PartFastPlan.UseRootOverride;
            }

            string expectedMemberNs = candidateMode == PartFastMode.ExactNamespaceMatch ? targetNs : string.Empty;
            var visiting = new HashSet<Type>();
            if (!IsGraphEligibleForDirectFastMode(rootInfo, serializerContext, expectedMemberNs, targetNs, candidateMode, visiting))
            {
                return PartFastPlan.UseRootOverride;
            }

            return new PartFastPlan(candidateMode, rootInfo.RootName.Name);
        }

        private static bool IsGraphEligibleForDirectFastMode(
            XmlTypeInfo info,
            IXmlTypeInfoResolver baseResolver,
            string expectedMemberNs,
            string contractNs,
            PartFastMode mode,
            HashSet<Type> visiting)
        {
            if (info is null || info.DerivedTypes is { Count: > 0 } || info.Converter is not null || info.MixedContent is not null)
            {
                return false;
            }

            if (!visiting.Add(info.Type))
            {
                return true;
            }

            foreach (XmlPropertyInfo p in info.Properties)
            {
                if (p.HasDefaultValue || !p.IsCollectionNullable || !string.IsNullOrEmpty(p.CollectionItemNamespace) || p.ChoiceBranches is { Count: > 0 })
                {
                    return false;
                }
                if (p.Kind == XmlMemberKind.Element)
                {
                    if (mode == PartFastMode.ExactNamespaceMatch)
                    {
                        if (contractNs.Length != 0 && p.NamespaceUri.Length == 0)
                        {
                            return false;
                        }
                    }
                    else if (!string.Equals(p.NamespaceUri, expectedMemberNs, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                Type memberType = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                if (memberType == typeof(System.Xml.XmlQualifiedName) || memberType == typeof(XmlExpandedName))
                {
                    return false;
                }
                if (IsScalarTypeForPlan(memberType))
                {
                    continue;
                }

                if (memberType == typeof(object) || memberType.IsAbstract || memberType.IsInterface)
                {
                    return false;
                }

                if (typeof(IEnumerable).IsAssignableFrom(memberType))
                {
                    if (mode == PartFastMode.EmptyToContractNamespace && contractNs.Length != 0)
                    {
                        return false;
                    }

                    Type itemType = TryGetCollectionElementType(memberType);
                    if (itemType is null)
                    {
                        return false;
                    }

                    Type actualItem = Nullable.GetUnderlyingType(itemType) ?? itemType;
                    if (!IsScalarTypeForPlan(actualItem))
                    {
                        if (actualItem == typeof(object) || actualItem.IsAbstract || actualItem.IsInterface || typeof(IEnumerable).IsAssignableFrom(actualItem))
                        {
                            return false;
                        }

                        XmlTypeInfo itemInfo;
                        try
                        {
                            itemInfo = baseResolver.GetTypeInfo(actualItem);
                        }
                        catch
                        {
                            return false;
                        }

                        if (!IsGraphEligibleForDirectFastMode(itemInfo, baseResolver, expectedMemberNs, contractNs, mode, visiting))
                        {
                            return false;
                        }
                    }
                    continue;
                }

                XmlTypeInfo childInfo;
                try
                {
                    childInfo = baseResolver.GetTypeInfo(memberType);
                }
                catch
                {
                    return false;
                }

                if (!IsGraphEligibleForDirectFastMode(childInfo, baseResolver, expectedMemberNs, contractNs, mode, visiting))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsScalarTypeForPlan(Type t) =>
            t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal)
            || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeSpan)
            || t == typeof(Guid) || t == typeof(byte[]) || t == typeof(Uri) || t == typeof(XmlHexBinary)
            || t == typeof(Memory<byte>) || t == typeof(ReadOnlyMemory<byte>)
            || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(Version)
            || t == typeof(Half) || t == typeof(Int128) || t == typeof(UInt128);

        private static bool IsScalarOrCollectionForPlan(Type type)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            return IsScalarTypeForPlan(t) || t == typeof(System.Xml.XmlQualifiedName) || t == typeof(XmlExpandedName) || typeof(IEnumerable).IsAssignableFrom(t);
        }

        private static Type TryGetCollectionElementType(Type collectionType)
        {
            if (collectionType.IsArray)
            {
                return collectionType.GetArrayRank() == 1 ? collectionType.GetElementType() : null;
            }

            if (collectionType.IsGenericType)
            {
                Type def = collectionType.GetGenericTypeDefinition();
                if (def == typeof(List<>) || def == typeof(IList<>) || def == typeof(ICollection<>) || def == typeof(IEnumerable<>))
                {
                    return collectionType.GetGenericArguments()[0];
                }
            }

            return null;
        }
    }
}
