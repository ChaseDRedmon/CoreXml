// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Text;
using System.Threading;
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
                using var colBuf = new PooledByteBufferWriter(4096);
                CopyReaderElementViaDictionaryWriteNode(reader, colBuf, rootNameOverride: null);
                var typeInfo = GetCollectionTypeInfo(name, type, deserializeNamespace);
                var collectionOptions = serializerContext is not null
                    ? GetContextCollectionOptions(serializerContext)
                    : s_collectionPartOptions;
                return XmlSerializer.Deserialize(colBuf.WrittenSpan, collectionOptions, typeInfo);
            }

            PartFastPlan plan = GetPartFastPlan(type, name, deserializeNamespace, serializerContext);
            int readHint = Math.Clamp(Volatile.Read(ref plan.ReadSizeHint), 4096, MaxSizeHint);
            using var buffer = new PooledByteBufferWriter(readHint);
            if (plan.Mode == PartFastMode.EmptyToContractNamespace)
            {
                CopyReaderElementToUtf8Buffer(reader, buffer, plan.NativeRootName, deserializeNamespace ?? string.Empty);
                reader.Read();
                ReadOnlySpan<byte> utf8 = buffer.WrittenSpan;
                if (utf8.Length > readHint)
                {
                    Volatile.Write(ref plan.ReadSizeHint, (int)Math.Min((long)utf8.Length + (utf8.Length >> 3), MaxSizeHint));
                }
                if (serializerContext is not null)
                {
                    if (serializerContext.TryDeserialize(type, utf8, out object fastResult))
                    {
                        return fastResult;
                    }
                    return XmlSerializer.Deserialize(utf8, type, serializerContext);
                }
                return XmlSerializer.Deserialize(utf8, type, s_plainReflectionOptions);
            }

            if (plan.Mode == PartFastMode.ExactNamespaceMatch)
            {
                string rootNameOverride = string.IsNullOrEmpty(reader.Prefix)
                    && string.Equals(reader.LocalName, plan.NativeRootName, StringComparison.Ordinal)
                    ? null
                    : plan.NativeRootName;
                CopyReaderElementViaDictionaryWriteNode(reader, buffer, rootNameOverride);
                ReadOnlySpan<byte> utf8 = buffer.WrittenSpan;
                if (utf8.Length > readHint)
                {
                    Volatile.Write(ref plan.ReadSizeHint, (int)Math.Min((long)utf8.Length + (utf8.Length >> 3), MaxSizeHint));
                }
                if (serializerContext is not null)
                {
                    if (serializerContext.TryDeserialize(type, utf8, out object fastResult))
                    {
                        return fastResult;
                    }
                    return XmlSerializer.Deserialize(utf8, type, serializerContext);
                }
                return XmlSerializer.Deserialize(utf8, type, s_plainReflectionOptions);
            }

            CopyReaderElementViaDictionaryWriteNode(reader, buffer, rootNameOverride: null);
            ReadOnlySpan<byte> rebuildUtf8 = buffer.WrittenSpan;
            if (rebuildUtf8.Length > readHint)
            {
                Volatile.Write(ref plan.ReadSizeHint, (int)Math.Min((long)rebuildUtf8.Length + (rebuildUtf8.Length >> 3), MaxSizeHint));
            }
            return XmlSerializer.Deserialize(rebuildUtf8, type, plan.RebuildOptions);
        }

        private static XmlDictionaryWriter RentTextWriter(Stream stream)
        {
            if (s_textWriterPool.TryDequeue(out XmlDictionaryWriter writer))
            {
                Interlocked.Decrement(ref s_textWriterPoolCount);
                if (writer is IXmlTextWriterInitializer initializer)
                {
                    initializer.SetOutput(stream, Encoding.UTF8, ownsStream: false);
                    return writer;
                }
            }
            return XmlDictionaryWriter.CreateTextWriter(stream, Encoding.UTF8, ownsStream: false);
        }

        private static void ReturnTextWriter(XmlDictionaryWriter writer)
        {
            if (writer is IXmlTextWriterInitializer initializer)
            {
                initializer.SetOutput(Stream.Null, Encoding.UTF8, ownsStream: false);
                if (Interlocked.Increment(ref s_textWriterPoolCount) <= MaxPooledHelpers)
                {
                    s_textWriterPool.Enqueue(writer);
                    return;
                }
                Interlocked.Decrement(ref s_textWriterPoolCount);
            }
        }

        private static void CopyReaderElementViaDictionaryWriteNode(
            XmlDictionaryReader reader,
            PooledByteBufferWriter destination,
            string rootNameOverride)
        {
            using var stream = new PooledBufferStream(destination);
            XmlDictionaryWriter writer = RentTextWriter(stream);
            try
            {
                if (rootNameOverride is null)
                {
                    writer.WriteNode(reader, defattr: false);
                    writer.Flush();
                    return;
                }

                string rootNs = reader.NamespaceURI ?? string.Empty;
                bool isEmpty = reader.IsEmptyElement;
                writer.WriteStartElement(string.Empty, rootNameOverride, rootNs);
                if (reader.AttributeCount > 0)
                {
                    while (reader.MoveToNextAttribute())
                    {
                        string attrNs = reader.NamespaceURI ?? string.Empty;
                        if (string.Equals(attrNs, XmlnsNamespace, StringComparison.Ordinal))
                        {
                            continue;
                        }
                        if (string.Equals(attrNs, XmlNamespace, StringComparison.Ordinal))
                        {
                            writer.WriteAttributeString("xml", reader.LocalName, null, reader.Value);
                        }
                        else
                        {
                            writer.WriteAttributeString(reader.LocalName, attrNs, reader.Value);
                        }
                    }
                    reader.MoveToElement();
                }

                if (!isEmpty)
                {
                    reader.Read();
                    while (reader.NodeType != XmlNodeType.EndElement && reader.NodeType != XmlNodeType.None)
                    {
                        writer.WriteNode(reader, defattr: false);
                    }
                }

                writer.WriteEndElement();
                writer.Flush();
                reader.Read();
            }
            finally
            {
                ReturnTextWriter(writer);
            }
        }
    }
}
