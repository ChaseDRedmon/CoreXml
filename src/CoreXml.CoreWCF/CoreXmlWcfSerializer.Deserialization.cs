// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics.CodeAnalysis;
using System.Xml;
using CoreXml.Serialization;

namespace CoreXml.CoreWCF
{
    internal sealed partial class CoreXmlWcfSerializer
    {
        private static object? DeserializePart(XmlDictionaryReader reader, PartInfo part, XmlSerializerContext? serializerContext, bool isRequest = false, bool isDataContract = false, XmlSerializerOptions? dataContractOptions = null)
        {
            return DeserializePart(reader, part.Type, part.Name, part.DeserializeNamespace, serializerContext, isRequest, isDataContract, dataContractOptions);
        }

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        internal static object? DeserializePart(XmlDictionaryReader reader, Type type, string name, string deserializeNamespace, XmlSerializerContext? serializerContext = null, bool isRequest = false, bool isDataContract = false, XmlSerializerOptions? dataContractOptions = null)
        {
            if (dataContractOptions is not null && (dataContractOptions.AllowDtd || dataContractOptions.ExternalDtdResolver is not null))
            {
                throw new NotSupportedException("DTD processing and external DTD resolvers are prohibited for SOAP deserialization.");
            }

            if (reader.NodeType == XmlNodeType.None)
            {
                reader.MoveToContent();
            }

            // Preserve stock BCL XmlSerializer nil semantics: nil into a non-nullable value
            // type throws InvalidOperationException (wrapped as XmlException on SOAP requests).
            if (IsNilElement(reader))
            {
                try
                {
                    if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
                    {
                        CoreWcfThrowHelper.ThrowNullCannotRepresent(type);
                    }
                    reader.Skip();
                    return null;
                }
                catch (InvalidOperationException ex) when (isRequest)
                {
                    throw new XmlException("Invalid SOAP part value.", ex);
                }
            }

            var rootOverride = new XmlRootOverride(
                rootName: name,
                rootNamespace: deserializeNamespace ?? string.Empty,
                defaultElementNamespace: isDataContract ? null : (deserializeNamespace ?? string.Empty));
            XmlSerializerOptions options = dataContractOptions
                ?? (serializerContext is not null ? GetContextPartOptions(serializerContext) : s_partOptions);
            XmlDictionaryCoreXmlReader coreReader = RentCoreReader(reader, options);
            try
            {
                return XmlSerializer.Deserialize(coreReader, type, rootOverride, options);
            }
            finally
            {
                ReturnCoreReader(coreReader);
            }
        }

        private static bool IsNilElement(XmlDictionaryReader reader)
        {
            string? value = reader.GetAttribute("nil", XsiNamespace);
            if (value == null)
            {
                return false;
            }
            ReadOnlySpan<char> trimmed = value.AsSpan().Trim();
            return trimmed is "true" or "1";
        }
    }
}
