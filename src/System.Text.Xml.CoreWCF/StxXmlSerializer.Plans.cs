// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.CoreWCF
{
    internal sealed partial class StxXmlSerializer
    {
        private static PartFastPlan GetPartFastPlan(Type rootType, string rootName, string namespaceUri, XmlSerializerContext serializerContext)
        {
            return _fastPlanCache.GetOrAdd((rootType, rootName, namespaceUri ?? string.Empty, serializerContext),
                static key => BuildPartFastPlan(key.Item1, key.Item2, key.Item3, key.Item4));
        }

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "CoreWCF reflection fallback resolver when no XmlSerializerContext is configured.")]
        [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "CoreWCF reflection fallback resolver when no XmlSerializerContext is configured.")]
        private static PartFastPlan BuildPartFastPlan(Type rootType, string rootName, string namespaceUri, XmlSerializerContext serializerContext)
        {
            IXmlTypeInfoResolver baseResolver = (IXmlTypeInfoResolver)serializerContext ?? ReflectionXmlTypeInfoResolver.Instance;
            XmlTypeInfo rootInfo;
            try
            {
                rootInfo = baseResolver.GetTypeInfo(rootType);
            }
            catch
            {
                return new PartFastPlan(PartFastMode.RebuildOptions, rootName, GetPartOptions(rootName, rootType, namespaceUri, serializerContext));
            }

            if (rootInfo is null || !rootType.IsClass || rootType == typeof(object) || rootType.IsAbstract)
            {
                return new PartFastPlan(PartFastMode.RebuildOptions, rootName, GetPartOptions(rootName, rootType, namespaceUri, serializerContext));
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
                return new PartFastPlan(PartFastMode.RebuildOptions, rootName, GetPartOptions(rootName, rootType, targetNs, serializerContext));
            }

            string expectedMemberNs = candidateMode == PartFastMode.ExactNamespaceMatch ? targetNs : string.Empty;
            var visiting = new HashSet<Type>();
            if (!IsGraphEligibleForDirectFastMode(rootInfo, baseResolver, expectedMemberNs, targetNs, candidateMode, visiting))
            {
                return new PartFastPlan(PartFastMode.RebuildOptions, rootName, GetPartOptions(rootName, rootType, targetNs, serializerContext));
            }

            return new PartFastPlan(candidateMode, rootInfo.RootName.Name, null);
        }

        private static bool IsGraphEligibleForDirectFastMode(
            XmlTypeInfo info,
            IXmlTypeInfoResolver baseResolver,
            string expectedMemberNs,
            string contractNs,
            PartFastMode mode,
            HashSet<Type> visiting)
        {
            if (info is null || (info.DerivedTypes is { Count: > 0 }))
            {
                return false;
            }

            if (!visiting.Add(info.Type))
            {
                return true;
            }

            foreach (XmlPropertyInfo p in info.Properties)
            {
                if (p.Kind == XmlMemberKind.Element)
                {
                    if (mode == PartFastMode.ExactNamespaceMatch)
                    {
                        // RebuildTypeInfo only rewrites element properties with an empty NamespaceUri
                        // to contractNs; explicit non-empty descendant namespaces are preserved verbatim.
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
                if (IsScalarType(memberType))
                {
                    continue;
                }

                if (memberType == typeof(object) || memberType.IsAbstract || memberType.IsInterface)
                {
                    return false;
                }

                if (IsCollectionType(memberType))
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
                    if (!IsScalarType(actualItem))
                    {
                        if (actualItem == typeof(object) || actualItem.IsAbstract || actualItem.IsInterface || IsCollectionType(actualItem))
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

        internal static XmlSerializerOptions GetPartOptions(string rootName, Type rootType, string namespaceUri, XmlSerializerContext serializerContext = null)
        {
            return _optionsCache.GetOrAdd((rootType, rootName, namespaceUri ?? string.Empty, serializerContext),
                static key => CreatePartOptions(key.Item2, key.Item1, key.Item3, key.Item4));
        }

        internal static XmlTypeInfo GetCollectionTypeInfo(string rootName, Type rootType, string namespaceUri)
        {
            return _collectionTypeInfoCache.GetOrAdd((rootType, rootName, namespaceUri),
                static key => new XmlTypeInfo(key.Item1, key.Item2, null, Array.Empty<XmlPropertyInfo>(), key.Item3));
        }

        // WCF emits object element members in the contract namespace, but the reflection metadata
        // leaves members with an empty namespace. Rebuild the metadata with the contract
        // namespace for element members that did not declare one explicitly (leaving unqualified
        // [XmlAttribute] and [XmlText] members in the empty namespace), and use the given root
        // name for the top-level type. The rebuild must preserve every other capability of
        // the resolved definition (lifecycle callbacks, unmapped-member policy, creator
        // plans), so it forwards them through the fullest public constructor each shape
        // supports; creator argument members are re-bound to the rebuilt instances because
        // the constructors validate against exact member identity.
        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "CoreWCF reflection fallback resolver when no XmlSerializerContext is configured.")]
        [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "CoreWCF reflection fallback resolver when no XmlSerializerContext is configured.")]
        internal static XmlSerializerOptions CreatePartOptions(string rootName, Type rootType, string namespaceUri, XmlSerializerContext serializerContext = null)
        {
            IXmlTypeInfoResolver baseResolver = (IXmlTypeInfoResolver)serializerContext ?? ReflectionXmlTypeInfoResolver.Instance;
            var resolver = XmlTypeInfoResolver.WithAddedModifier(baseResolver, info =>
            {
                bool isRoot = info.Type == rootType;
                return RebuildTypeInfo(info, isRoot ? rootName : info.RootName.Name, isRoot ? namespaceUri : info.RootName.Namespace, namespaceUri);
            });

            var options = new XmlSerializerOptions
            {
                TypeInfoResolver = resolver,
                UseXsiTypeDiscriminator = true,
                DefaultIgnoreCondition = serializerContext?.Options.DefaultIgnoreCondition ?? default,
                IgnoreNullValues = serializerContext?.Options.IgnoreNullValues ?? false,
            };
            ApplyReadLimits(options, serializerContext);
            options.MakeReadOnly();
            return options;
        }

        private static XmlTypeInfo RebuildTypeInfo(XmlTypeInfo info, string outRootName, string outNamespace, string memberNamespace)
        {
            var properties = info.Properties.Select(p =>
            {
                var rebuilt = new XmlPropertyInfo(
                    p.Name, p.PropertyType, p.Get, p.Set, p.Kind,
                    p.Kind == XmlMemberKind.Element && p.NamespaceUri.Length == 0 ? memberNamespace : p.NamespaceUri,
                    p.IsRequired, p.Order, p.ShouldSerialize,
                    p.IsGetNullable, p.IsSetNullable, p.IgnoreCondition, p.ObjectCreationHandling);
                if (p.IsUnwrappedCollection)
                {
                    rebuilt = rebuilt.WithUnwrappedCollection();
                }
                else if (p.CollectionItemName is not null || p.CollectionItemNamespace is not null)
                {
                    rebuilt = rebuilt.WithCollectionItem(p.CollectionItemName, p.CollectionItemNamespace);
                }
                // A namespace override changes the wrapper only. Preserve the
                // converter selected by the original member contract.
                return p.Converter is null ? rebuilt : rebuilt.WithConverter(p.Converter);
            }).ToList();

            // Map each original member instance to its rebuilt counterpart so creator
            // plans keep their exact-member identity across the rebuild.
            var rebound = new Dictionary<XmlPropertyInfo, XmlPropertyInfo>();
            for (int i = 0; i < info.Properties.Count; i++)
            {
                rebound[info.Properties[i]] = properties[i];
            }

            XmlTypeInfo rebuiltBase;
            if (info.CreateObjectWithArgs != null)
            {
                var constructorParameters = info.ConstructorParameters.Select(p => rebound[p]).ToArray();
                var defaults = info.ConstructorParameterDefaults.ToArray();
                if (info.RequiredConstructorParameters.Count > 0)
                {
                    rebuiltBase = new XmlTypeInfo(info.Type, outRootName, null, properties, outNamespace,
                        info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized, info.UnmappedMemberHandling,
                        info.CreateObjectWithArgs, constructorParameters, defaults,
                        info.RequiredConstructorParameters.Select(p => rebound[p]).ToArray());
                }
                else
                {
                    rebuiltBase = new XmlTypeInfo(info.Type, outRootName, null, properties, outNamespace,
                        info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized, info.UnmappedMemberHandling,
                        info.CreateObjectWithArgs, constructorParameters, defaults);
                }
            }
            else
            {
                rebuiltBase = new XmlTypeInfo(info.Type, outRootName, info.CreateObject, properties, outNamespace,
                    info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized, info.UnmappedMemberHandling);
            }

            if (info.Converter is not null)
            {
                rebuiltBase = rebuiltBase.WithConverter(info.Converter);
            }

            if (info.DerivedTypes is { Count: > 0 } derived)
            {
                var rebuiltDerived = derived.Select(kvp => new KeyValuePair<string, XmlTypeInfo>(
                    kvp.Key,
                    RebuildTypeInfo(kvp.Value, kvp.Value.RootName.Name, kvp.Value.RootName.Namespace, memberNamespace))).ToArray();
                return rebuiltBase.WithDerivedTypes(rebuiltDerived);
            }

            return rebuiltBase;
        }
    }
}
