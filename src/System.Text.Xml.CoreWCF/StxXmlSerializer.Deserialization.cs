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
        private static object DeserializePart(XmlDictionaryReader reader, PartInfo part, XmlSerializerContext serializerContext, bool isRequest = false)
        {
            return DeserializePart(reader, part.Type, part.Name, part.DeserializeNamespace, serializerContext, isRequest);
        }

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        internal static object DeserializePart(XmlDictionaryReader reader, Type type, string name, string deserializeNamespace, XmlSerializerContext serializerContext = null, bool isRequest = false)
        {
            if (reader.NodeType == XmlNodeType.None)
            {
                reader.MoveToContent();
            }

            // Only the adapter's own nil and scalar conversions signal invalid
            // input with InvalidOperationException. Service constructors, setters
            // and converter bugs must retain their normal dispatcher semantics.
            bool nil = IsNilElement(reader);
            if (nil || IsScalarType(type))
            {
                try
                {
                    if (nil)
                    {
                        object nilValue = NilValue(type);
                        reader.Skip();
                        return nilValue;
                    }

                    // XmlDictionaryReader's whole-value overload observes
                    // MaxArrayLength and avoids a Base64 string for binary parts.
                    if (type == typeof(byte[])) return reader.ReadElementContentAsBase64();
                    if (type == typeof(Memory<byte>) || type == typeof(Memory<byte>?))
                        return new Memory<byte>(reader.ReadElementContentAsBase64());
                    if (type == typeof(ReadOnlyMemory<byte>) || type == typeof(ReadOnlyMemory<byte>?))
                        return new ReadOnlyMemory<byte>(reader.ReadElementContentAsBase64());
                    string text = reader.ReadElementContentAsString();
                    if (serializerContext is not null && text.Length > serializerContext.Options.MaxCharactersInDocument)
                        CoreWcfThrowHelper.ThrowXmlException("The SOAP value exceeds the character limit.");
                    return ConvertScalar(text, type);
                }
                catch (InvalidOperationException ex) when (isRequest)
                {
                    throw new XmlException("Invalid SOAP part value.", ex);
                }
            }

            if (IsCollectionType(type))
            {
                var typeInfo = GetCollectionTypeInfo(name, type, deserializeNamespace);
                var collectionOptions = serializerContext is not null
                    ? GetContextCollectionOptions(serializerContext)
                    : s_collectionPartOptions;
                XmlDictionaryCoreXmlReader colReader = RentCoreReader(reader, serializerContext, rootNameOverride: null, stripContractNamespace: null);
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
                XmlDictionaryCoreXmlReader coreReader = RentCoreReader(reader, serializerContext, plan.NativeRootName, stripContractNamespace: deserializeNamespace ?? string.Empty);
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
                XmlDictionaryCoreXmlReader coreReader = RentCoreReader(reader, serializerContext, rootNameOverride, stripContractNamespace: null);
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

            XmlDictionaryCoreXmlReader rebuildReader = RentCoreReader(reader, serializerContext, rootNameOverride: null, stripContractNamespace: null);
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
