// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics.CodeAnalysis;
using System.Xml;
using System.Text.Xml.Serialization;

namespace System.Text.Xml.CoreWCF
{
    internal sealed partial class StxXmlSerializer
    {
        private static object DeserializePart(XmlDictionaryReader reader, PartInfo part, XmlSerializerContext serializerContext)
        {
            return DeserializePart(reader, part.Type, part.Name, part.DeserializeNamespace, serializerContext);
        }

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        internal static object DeserializePart(XmlDictionaryReader reader, Type type, string name, string deserializeNamespace, XmlSerializerContext serializerContext = null)
        {
            if (reader.NodeType == XmlNodeType.None)
            {
                reader.MoveToContent();
            }

            // xsi:nil unbinds to null before any type-specific conversion (body and
            // header parts share this path).
            if (IsNilElement(reader))
            {
                object nilValue = NilValue(type);
                reader.Skip();
                return nilValue;
            }

            if (IsScalarType(type))
            {
                return ConvertScalar(reader.ReadElementContentAsString(), type);
            }

            if (IsCollectionType(type))
            {
                var typeInfo = GetCollectionTypeInfo(name, type, deserializeNamespace);
                var collectionOptions = serializerContext is not null
                    ? GetContextCollectionOptions(serializerContext)
                    : s_collectionPartOptions;
                XmlDictionaryCoreXmlReader colReader = RentCoreReader(reader, rootNameOverride: null, stripContractNamespace: null);
                try
                {
                    return XmlSerializer.Deserialize(colReader, collectionOptions, typeInfo);
                }
                finally
                {
                    ReturnCoreReader(colReader);
                }
            }

            PartFastPlan plan = GetPartFastPlan(type, name, deserializeNamespace, serializerContext);
            if (plan.Mode == PartFastMode.EmptyToContractNamespace)
            {
                XmlDictionaryCoreXmlReader coreReader = RentCoreReader(reader, plan.NativeRootName, stripContractNamespace: deserializeNamespace ?? string.Empty);
                try
                {
                    if (serializerContext is not null)
                    {
                        if (serializerContext.TryDeserialize(type, coreReader, out object fastResult))
                        {
                            return fastResult;
                        }
                        return XmlSerializer.Deserialize(coreReader, type, serializerContext);
                    }
                    return XmlSerializer.Deserialize(coreReader, type, s_plainReflectionOptions);
                }
                finally
                {
                    ReturnCoreReader(coreReader);
                }
            }

            if (plan.Mode == PartFastMode.ExactNamespaceMatch)
            {
                string rootNameOverride = string.Equals(reader.LocalName, plan.NativeRootName, StringComparison.Ordinal)
                    ? null
                    : plan.NativeRootName;
                XmlDictionaryCoreXmlReader coreReader = RentCoreReader(reader, rootNameOverride, stripContractNamespace: null);
                try
                {
                    if (serializerContext is not null)
                    {
                        if (serializerContext.TryDeserialize(type, coreReader, out object fastResult))
                        {
                            return fastResult;
                        }
                        return XmlSerializer.Deserialize(coreReader, type, serializerContext);
                    }
                    return XmlSerializer.Deserialize(coreReader, type, s_plainReflectionOptions);
                }
                finally
                {
                    ReturnCoreReader(coreReader);
                }
            }

            XmlDictionaryCoreXmlReader rebuildReader = RentCoreReader(reader, rootNameOverride: null, stripContractNamespace: null);
            try
            {
                return XmlSerializer.Deserialize(rebuildReader, type, plan.RebuildOptions);
            }
            finally
            {
                ReturnCoreReader(rebuildReader);
            }
        }
    }
}
