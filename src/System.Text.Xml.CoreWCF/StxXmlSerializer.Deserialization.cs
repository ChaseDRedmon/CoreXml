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
        private static object DeserializePart(XmlDictionaryReader reader, PartInfo part, XmlSerializerContext serializerContext, bool isRequest = false, bool isDataContract = false, XmlSerializerOptions dataContractOptions = null)
        {
            return DeserializePart(reader, part.Type, part.Name, part.DeserializeNamespace, serializerContext, isRequest, isDataContract, dataContractOptions);
        }

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        internal static object DeserializePart(XmlDictionaryReader reader, Type type, string name, string deserializeNamespace, XmlSerializerContext serializerContext = null, bool isRequest = false, bool isDataContract = false, XmlSerializerOptions dataContractOptions = null)
        {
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

            if (serializerContext is not null && !isDataContract)
            {
                PartFastPlan plan = GetContextFastPlan(type, deserializeNamespace, serializerContext);
                if (plan.Mode != PartFastMode.UseRootOverride)
                {
                    string rootNameOverride = plan.Mode == PartFastMode.EmptyToContractNamespace
                        ? plan.NativeRootName
                        : (string.Equals(reader.LocalName, plan.NativeRootName, StringComparison.Ordinal) ? null : plan.NativeRootName);
                    string stripContractNs = plan.Mode == PartFastMode.EmptyToContractNamespace
                        ? (deserializeNamespace ?? string.Empty)
                        : null;
                    XmlDictionaryCoreXmlReader fastReader = RentCoreReader(reader, serializerContext, rootNameOverride, stripContractNs);
                    bool handled;
                    object fastResult;
                    try
                    {
                        handled = serializerContext.TryDeserialize(type, fastReader, out fastResult);
                    }
                    finally
                    {
                        ReturnCoreReader(fastReader);
                    }
                    if (handled)
                    {
                        return fastResult;
                    }
                }
            }

            var rootOverride = new XmlRootOverride(
                rootName: name,
                rootNamespace: deserializeNamespace ?? string.Empty,
                defaultElementNamespace: isDataContract ? null : (deserializeNamespace ?? string.Empty));
            XmlSerializerOptions options = dataContractOptions
                ?? (serializerContext is not null ? GetContextPartOptions(serializerContext) : s_partOptions);
            XmlDictionaryCoreXmlReader coreReader = RentCoreReader(reader, serializerContext, rootNameOverride: null, stripContractNamespace: null);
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
            string value = reader.GetAttribute("nil", XsiNamespace);
            if (value == null)
            {
                return false;
            }
            ReadOnlySpan<char> trimmed = value.AsSpan().Trim();
            return trimmed is "true" or "1";
        }
    }
}
