// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Unicode;
using System.Xml;

namespace System.Text.Xml.CoreWCF
{
    internal sealed partial class StxXmlSerializer
    {
        private static void CopyReaderElementToUtf8Buffer(
            XmlDictionaryReader reader,
            PooledByteBufferWriter destination,
            string rootNameOverride,
            string stripContractNamespace)
        {
            string[] nameKeys = ArrayPool<string>.Shared.Rent(32);
            byte[][] nameValues = ArrayPool<byte[]>.Shared.Rent(32);
            char[] charBuf = reader.CanReadValueChunk ? ArrayPool<char>.Shared.Rent(4096) : null;
            try
            {
                var nameCache = new StringToUtf8Cache(nameKeys, nameValues);
                CopyElementToFastBuffer(reader, destination, depth: 0, parentDefaultNs: string.Empty, rootNameOverride, stripContractNamespace, ref nameCache, charBuf);
            }
            finally
            {
                Array.Clear(nameKeys, 0, 32);
                Array.Clear(nameValues, 0, 32);
                ArrayPool<string>.Shared.Return(nameKeys);
                ArrayPool<byte[]>.Shared.Return(nameValues);
                if (charBuf is not null)
                {
                    ArrayPool<char>.Shared.Return(charBuf);
                }
            }
        }

        private static void CopyElementToFastBuffer(
            XmlDictionaryReader reader,
            PooledByteBufferWriter destination,
            int depth,
            string parentDefaultNs,
            string rootNameOverride,
            string stripContractNamespace,
            ref StringToUtf8Cache nameCache,
            char[] charBuf)
        {
            string rawNs = reader.NamespaceURI ?? string.Empty;
            string effectiveNs;
            if (stripContractNamespace is not null)
            {
                if (ReferenceEquals(rawNs, stripContractNamespace) || string.Equals(rawNs, stripContractNamespace, StringComparison.Ordinal))
                {
                    effectiveNs = string.Empty;
                }
                else if (rawNs.Length == 0 && stripContractNamespace.Length != 0)
                {
                    effectiveNs = UnqualifiedMismatchNamespace;
                }
                else
                {
                    effectiveNs = rawNs;
                }
            }
            else
            {
                effectiveNs = rawNs;
            }

            string localName = (depth == 0 && rootNameOverride is not null) ? rootNameOverride : reader.LocalName;
            byte[] localNameUtf8 = nameCache.GetOrAdd(localName);
            destination.WriteByte((byte)'<');
            destination.Write(localNameUtf8);

            if (!ReferenceEquals(effectiveNs, parentDefaultNs) && !string.Equals(effectiveNs, parentDefaultNs, StringComparison.Ordinal))
            {
                destination.Write(" xmlns=\""u8);
                WriteEscapedAttributeUtf8(destination, effectiveNs.AsSpan());
                destination.WriteByte((byte)'"');
            }

            bool isEmpty = reader.IsEmptyElement;
            if (reader.AttributeCount > 0)
            {
                bool declaredXsi = false;
                List<(string Prefix, string Uri)> extraNs = null;
                int prefixSeq = 0;

                while (reader.MoveToNextAttribute())
                {
                    string attrNs = reader.NamespaceURI ?? string.Empty;
                    if (string.Equals(attrNs, XmlnsNamespace, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (attrNs.Length == 0)
                    {
                        destination.WriteByte((byte)' ');
                        destination.Write(nameCache.GetOrAdd(reader.LocalName));
                        destination.Write("=\""u8);
                        WriteEscapedAttributeUtf8(destination, reader.Value.AsSpan());
                        destination.WriteByte((byte)'"');
                    }
                    else if (string.Equals(attrNs, XmlNamespace, StringComparison.Ordinal))
                    {
                        destination.Write(" xml:"u8);
                        destination.Write(nameCache.GetOrAdd(reader.LocalName));
                        destination.Write("=\""u8);
                        WriteEscapedAttributeUtf8(destination, reader.Value.AsSpan());
                        destination.WriteByte((byte)'"');
                    }
                    else if (string.Equals(attrNs, XsiNamespace, StringComparison.Ordinal))
                    {
                        if (!declaredXsi)
                        {
                            destination.Write(" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\""u8);
                            declaredXsi = true;
                        }
                        destination.Write(" xsi:"u8);
                        destination.Write(nameCache.GetOrAdd(reader.LocalName));
                        destination.Write("=\""u8);
                        WriteEscapedAttributeUtf8(destination, reader.Value.AsSpan());
                        destination.WriteByte((byte)'"');
                    }
                    else
                    {
                        string prefix = null;
                        if (extraNs is not null)
                        {
                            for (int i = 0; i < extraNs.Count; i++)
                            {
                                if (string.Equals(extraNs[i].Uri, attrNs, StringComparison.Ordinal))
                                {
                                    prefix = extraNs[i].Prefix;
                                    break;
                                }
                            }
                        }

                        if (prefix is null)
                        {
                            prefix = "p" + (++prefixSeq).ToString(CultureInfo.InvariantCulture);
                            extraNs ??= new List<(string, string)>(2);
                            extraNs.Add((prefix, attrNs));
                            destination.Write(" xmlns:"u8);
                            WriteUnescapedUtf8(destination, prefix.AsSpan());
                            destination.Write("=\""u8);
                            WriteEscapedAttributeUtf8(destination, attrNs.AsSpan());
                            destination.WriteByte((byte)'"');
                        }
                        destination.WriteByte((byte)' ');
                        WriteUnescapedUtf8(destination, prefix.AsSpan());
                        destination.WriteByte((byte)':');
                        destination.Write(nameCache.GetOrAdd(reader.LocalName));
                        destination.Write("=\""u8);
                        WriteEscapedAttributeUtf8(destination, reader.Value.AsSpan());
                        destination.WriteByte((byte)'"');
                    }
                }

                reader.MoveToElement();
            }

            if (isEmpty)
            {
                destination.Write(" />"u8);
                return;
            }

            destination.WriteByte((byte)'>');
            reader.Read();
            XmlNodeType nodeType;
            while ((nodeType = reader.NodeType) != XmlNodeType.EndElement && nodeType != XmlNodeType.None)
            {
                if (nodeType == XmlNodeType.Element)
                {
                    CopyElementToFastBuffer(reader, destination, depth + 1, effectiveNs, rootNameOverride: null, stripContractNamespace, ref nameCache, charBuf);
                    reader.Read();
                }
                else if (nodeType == XmlNodeType.Text || nodeType == XmlNodeType.CDATA
                    || nodeType == XmlNodeType.Whitespace || nodeType == XmlNodeType.SignificantWhitespace)
                {
                    if (charBuf is not null)
                    {
                        CopyValueChunksToUtf8(reader, destination, charBuf);
                    }
                    else
                    {
                        WriteEscapedTextUtf8(destination, reader.Value.AsSpan());
                    }
                    reader.Read();
                }
                else if (nodeType == XmlNodeType.Comment)
                {
                    destination.Write("<!--"u8);
                    WriteUnescapedUtf8(destination, reader.Value.AsSpan());
                    destination.Write("-->"u8);
                    reader.Read();
                }
                else if (nodeType == XmlNodeType.ProcessingInstruction)
                {
                    destination.Write("<?"u8);
                    WriteUnescapedUtf8(destination, reader.Name.AsSpan());
                    string piVal = reader.Value;
                    if (!string.IsNullOrEmpty(piVal))
                    {
                        destination.WriteByte((byte)' ');
                        WriteUnescapedUtf8(destination, piVal.AsSpan());
                    }
                    destination.Write("?>"u8);
                    reader.Read();
                }
                else
                {
                    reader.Read();
                }
            }

            destination.Write("</"u8);
            destination.Write(localNameUtf8);
            destination.WriteByte((byte)'>');
        }

        private static void CopyValueChunksToUtf8(XmlDictionaryReader reader, PooledByteBufferWriter destination, char[] charBuf)
        {
            int pendingHigh = 0;
            while (true)
            {
                int read = reader.ReadValueChunk(charBuf, pendingHigh, charBuf.Length - pendingHigh);
                int total = pendingHigh + read;
                if (read == 0)
                {
                    if (pendingHigh > 0)
                    {
                        WriteEscapedTextUtf8(destination, charBuf.AsSpan(0, pendingHigh));
                    }
                    return;
                }
                if (char.IsHighSurrogate(charBuf[total - 1]))
                {
                    if (total > 1)
                    {
                        WriteEscapedTextUtf8(destination, charBuf.AsSpan(0, total - 1));
                    }
                    charBuf[0] = charBuf[total - 1];
                    pendingHigh = 1;
                }
                else
                {
                    WriteEscapedTextUtf8(destination, charBuf.AsSpan(0, total));
                    pendingHigh = 0;
                }
            }
        }

        private static void WriteUnescapedUtf8(PooledByteBufferWriter destination, ReadOnlySpan<char> span)
        {
            if (span.IsEmpty) return;
            Span<byte> dst = destination.GetSpan(checked(span.Length * 3));
            OperationStatus status = Utf8.FromUtf16(span, dst, out _, out int written, replaceInvalidSequences: false);
            if (status != OperationStatus.Done)
            {
                int byteCount = Encoding.UTF8.GetByteCount(span);
                dst = destination.GetSpan(byteCount);
                written = Encoding.UTF8.GetBytes(span, dst);
            }
            destination.Advance(written);
        }

        private static void WriteEscapedTextUtf8(PooledByteBufferWriter destination, ReadOnlySpan<char> span)
        {
            while (!span.IsEmpty)
            {
                int idx = span.IndexOfAny(s_textEscapables);
                if (idx < 0)
                {
                    WriteUnescapedUtf8(destination, span);
                    return;
                }
                if (idx > 0)
                {
                    WriteUnescapedUtf8(destination, span.Slice(0, idx));
                }
                destination.Write(span[idx] switch
                {
                    '&' => "&amp;"u8,
                    '<' => "&lt;"u8,
                    '>' => "&gt;"u8,
                    _ => "&#xD;"u8
                });
                span = span.Slice(idx + 1);
            }
        }

        private static void WriteEscapedAttributeUtf8(PooledByteBufferWriter destination, ReadOnlySpan<char> span)
        {
            while (!span.IsEmpty)
            {
                int idx = span.IndexOfAny(s_attrEscapables);
                if (idx < 0)
                {
                    WriteUnescapedUtf8(destination, span);
                    return;
                }
                if (idx > 0)
                {
                    WriteUnescapedUtf8(destination, span.Slice(0, idx));
                }
                destination.Write(span[idx] switch
                {
                    '&' => "&amp;"u8,
                    '<' => "&lt;"u8,
                    '>' => "&gt;"u8,
                    '\r' => "&#xD;"u8,
                    '"' => "&quot;"u8,
                    '\n' => "&#xA;"u8,
                    _ => "&#x9;"u8
                });
                span = span.Slice(idx + 1);
            }
        }

        private static bool IsRawTextWriter(XmlDictionaryWriter writer)
        {
            // Only take the raw-inner-XML shortcut on standard UTF-8 text dictionary writers
            // (XmlUTF8TextWriter from XmlDictionaryWriter.CreateTextWriter / CoreWCF TextMessageEncoder).
            // Binary writers, MTOM writers, and custom XmlDictionaryWriter subclasses stay on token replay.
            return string.Equals(writer.GetType().FullName, "System.Xml.XmlUTF8TextWriter", StringComparison.Ordinal);
        }

        private static bool TryWriteRawInnerXml(
            ReadOnlySpan<byte> utf8,
            XmlDictionaryWriter writer,
            string rootNameOverride,
            string rootNamespaceOverride,
            string defaultEmptyElementNamespace)
        {
            if (utf8.Length < 3 || utf8[0] != (byte)'<')
            {
                return false;
            }
            byte second = utf8[1];
            if (second == (byte)'?' || second == (byte)'!' || second == (byte)'/')
            {
                return false;
            }

            int nameEnd = 1;
            while (nameEnd < utf8.Length)
            {
                byte b = utf8[nameEnd];
                if (b == (byte)':' ) return false; // prefixed root: fall back to structured replay
                if (b == (byte)'>' || b == (byte)'/' || b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n')
                    break;
                nameEnd++;
            }
            if (nameEnd == 1 || nameEnd >= utf8.Length)
            {
                return false;
            }

            ReadOnlySpan<byte> rootNameBytes = utf8.Slice(1, nameEnd - 1);

            // Scan to the closing '>' of the root open tag, skipping quoted attribute values.
            int gt = -1;
            byte quote = 0;
            for (int i = nameEnd; i < utf8.Length; i++)
            {
                byte b = utf8[i];
                if (quote != 0)
                {
                    if (b == quote) quote = 0;
                }
                else if (b == (byte)'"' || b == (byte)'\'')
                {
                    quote = b;
                }
                else if (b == (byte)'>')
                {
                    gt = i;
                    break;
                }
            }
            if (gt < 0)
            {
                return false;
            }

            bool selfClosing = gt > nameEnd && utf8[gt - 1] == (byte)'/';
            ReadOnlySpan<byte> attrRegion = utf8.Slice(nameEnd, (selfClosing ? gt - 1 : gt) - nameEnd).Trim(" \t\r\n"u8);
            string rootXmlns = string.Empty;
            bool sawRootXmlns = false;
            const int MaxRootAttrs = 16;
            Span<int> attrBounds = stackalloc int[MaxRootAttrs * 4];
            int attrCount = 0;

            if (!attrRegion.IsEmpty)
            {
                // Admit optional default xmlns="..." plus unprefixed root attributes without entity escapes
                // or whitespace characters needing XML attribute normalization. Prefixed attributes and
                // xmlns:prefix declarations fall back to structured token replay.
                int pos = 0;
                while (pos < attrRegion.Length)
                {
                    while (pos < attrRegion.Length && attrRegion[pos] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                    {
                        pos++;
                    }
                    if (pos >= attrRegion.Length)
                    {
                        break;
                    }

                    int aNameStart = pos;
                    while (pos < attrRegion.Length)
                    {
                        byte b = attrRegion[pos];
                        if (b == (byte)':')
                        {
                            return false;
                        }
                        if (b is (byte)'=' or (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                        {
                            break;
                        }
                        pos++;
                    }
                    int aNameLen = pos - aNameStart;
                    if (aNameLen == 0)
                    {
                        return false;
                    }

                    while (pos < attrRegion.Length && attrRegion[pos] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                    {
                        pos++;
                    }
                    if (pos >= attrRegion.Length || attrRegion[pos] != (byte)'=')
                    {
                        return false;
                    }
                    pos++;

                    while (pos < attrRegion.Length && attrRegion[pos] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                    {
                        pos++;
                    }
                    if (pos >= attrRegion.Length)
                    {
                        return false;
                    }
                    byte q = attrRegion[pos];
                    if (q != (byte)'"' && q != (byte)'\'')
                    {
                        return false;
                    }
                    pos++;

                    int aValStart = pos;
                    int closeRel = attrRegion.Slice(pos).IndexOf(q);
                    if (closeRel < 0)
                    {
                        return false;
                    }
                    ReadOnlySpan<byte> valSpan = attrRegion.Slice(aValStart, closeRel);
                    if (valSpan.IndexOfAny((byte)'&', (byte)'<') >= 0 || valSpan.IndexOfAny((byte)'\r', (byte)'\n', (byte)'\t') >= 0)
                    {
                        return false;
                    }
                    pos += closeRel + 1;
                    if (pos < attrRegion.Length && attrRegion[pos] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                    {
                        return false;
                    }

                    ReadOnlySpan<byte> nameSpan = attrRegion.Slice(aNameStart, aNameLen);
                    if (nameSpan.SequenceEqual("xmlns"u8))
                    {
                        if (sawRootXmlns)
                        {
                            return false;
                        }
                        sawRootXmlns = true;
                        rootXmlns = valSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(valSpan);
                    }
                    else
                    {
                        if (attrCount >= MaxRootAttrs)
                        {
                            return false;
                        }
                        int slot = attrCount * 4;
                        attrBounds[slot] = aNameStart;
                        attrBounds[slot + 1] = aNameLen;
                        attrBounds[slot + 2] = aValStart;
                        attrBounds[slot + 3] = closeRel;
                        attrCount++;
                    }
                }
            }

            string outRootName = rootNameOverride ?? Encoding.UTF8.GetString(rootNameBytes);
            string outRootNs = rootNamespaceOverride
                ?? (rootXmlns.Length == 0 && defaultEmptyElementNamespace is not null ? defaultEmptyElementNamespace : rootXmlns);

            if (outRootNs.Length != 0 && !string.IsNullOrEmpty(writer.LookupPrefix(outRootNs)))
            {
                // XmlUTF8TextWriter reuses a non-empty ancestor prefix even when prefix=="" is passed,
                // which would leave raw unprefixed inner elements in the wrong default namespace.
                return false;
            }

            if (selfClosing)
            {
                if (gt + 1 != utf8.Length)
                {
                    return false;
                }
                writer.WriteStartElement(string.Empty, outRootName, outRootNs);
                WriteRootAttributes(writer, attrRegion, attrBounds, attrCount);
                writer.WriteEndElement();
                return true;
            }

            int closeLen = rootNameBytes.Length + 3;
            int closeStart = utf8.Length - closeLen;
            if (closeStart <= gt
                || utf8[closeStart] != (byte)'<'
                || utf8[closeStart + 1] != (byte)'/'
                || utf8[^1] != (byte)'>'
                || !utf8.Slice(closeStart + 2, rootNameBytes.Length).SequenceEqual(rootNameBytes))
            {
                return false;
            }

            ReadOnlySpan<byte> inner = utf8.Slice(gt + 1, closeStart - (gt + 1));
            if (defaultEmptyElementNamespace is not null)
            {
                if (rootXmlns.Length != 0
                    || !string.Equals(outRootNs, defaultEmptyElementNamespace, StringComparison.Ordinal)
                    || inner.IndexOf("xmlns="u8) >= 0)
                {
                    return false;
                }
            }
            else if (!string.Equals(outRootNs, rootXmlns, StringComparison.Ordinal))
            {
                return false;
            }

            // Require Element/Content state and probe WriteRaw before opening the element:
            // XmlBaseWriter throws NotSupportedException on WriteRaw when WS-Security canonicalization
            // (StartCanonicalization) is active. Fall back cleanly to structured token replay if so.
            if (writer.WriteState is not (WriteState.Element or WriteState.Content))
            {
                return false;
            }
            try
            {
                writer.WriteRaw(Array.Empty<char>(), 0, 0);
            }
            catch (NotSupportedException)
            {
                return false;
            }

            writer.WriteStartElement(string.Empty, outRootName, outRootNs);
            WriteRootAttributes(writer, attrRegion, attrBounds, attrCount);
            if (!inner.IsEmpty)
            {
                WriteRawUtf8Chunks(writer, inner);
            }
            writer.WriteEndElement();
            return true;
        }

        private static void WriteRootAttributes(
            XmlDictionaryWriter writer,
            ReadOnlySpan<byte> attrRegion,
            ReadOnlySpan<int> attrBounds,
            int attrCount)
        {
            for (int i = 0; i < attrCount; i++)
            {
                int slot = i * 4;
                string attrName = Encoding.UTF8.GetString(attrRegion.Slice(attrBounds[slot], attrBounds[slot + 1]));
                int valLen = attrBounds[slot + 3];
                string attrVal = valLen == 0 ? string.Empty : Encoding.UTF8.GetString(attrRegion.Slice(attrBounds[slot + 2], valLen));
                writer.WriteAttributeString(attrName, string.Empty, attrVal);
            }
        }

        private static void WriteRawUtf8Chunks(XmlDictionaryWriter writer, ReadOnlySpan<byte> utf8)
        {
            char[] charBuf = ArrayPool<char>.Shared.Rent(16384);
            try
            {
                ReadOnlySpan<byte> remaining = utf8;
                while (!remaining.IsEmpty)
                {
                    OperationStatus status = Utf8.ToUtf16(remaining, charBuf, out int bytesRead, out int charsWritten, replaceInvalidSequences: false, isFinalBlock: true);
                    if (status is OperationStatus.InvalidData or OperationStatus.NeedMoreData)
                    {
                        throw new InvalidOperationException("Serialized UTF-8 XML contained invalid UTF-8 bytes.");
                    }
                    if (charsWritten > 0)
                    {
                        writer.WriteRaw(charBuf, 0, charsWritten);
                    }
                    remaining = remaining.Slice(bytesRead);
                }
            }
            finally
            {
                ArrayPool<char>.Shared.Return(charBuf);
            }
        }

        private static void WriteUtf8XmlToDictionaryWriter(
            ReadOnlySpan<byte> utf8,
            XmlDictionaryWriter writer,
            string rootNameOverride,
            string rootNamespaceOverride,
            string defaultEmptyElementNamespace,
            bool contentsOnly)
        {
            if (!contentsOnly && IsRawTextWriter(writer) &&
                TryWriteRawInnerXml(utf8, writer, rootNameOverride, rootNamespaceOverride, defaultEmptyElementNamespace))
            {
                return;
            }

            var reader = new Utf8XmlReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(s_tokenReaderOptions));
            var nsBindings = new List<(int Depth, string Prefix, string Uri)>(4);
            List<(string Prefix, string LocalName, string Value)> pendingAttrs = null;
            byte[][] nameKeys = ArrayPool<byte[]>.Shared.Rent(32);
            string[] nameValues = ArrayPool<string>.Shared.Rent(32);
            char[] textCharBuf = ArrayPool<char>.Shared.Rent(4096);
            var localNameCache = new Utf8ToStringCache(nameKeys, nameValues);

            bool hasPendingStart = false;
            string pendingPrefix = null;
            string pendingLocalName = null;
            int pendingDepth = 0;

            void FlushPendingStart()
            {
                if (!hasPendingStart)
                {
                    return;
                }
                hasPendingStart = false;

                string elemNs = ResolveNamespace(nsBindings, pendingPrefix, isAttribute: false);
                if (elemNs.Length == 0 && defaultEmptyElementNamespace is not null)
                {
                    elemNs = defaultEmptyElementNamespace;
                }

                if (pendingDepth == 0)
                {
                    if (!contentsOnly)
                    {
                        writer.WriteStartElement(rootNameOverride ?? pendingLocalName, rootNamespaceOverride ?? elemNs);
                    }
                }
                else
                {
                    writer.WriteStartElement(pendingLocalName, elemNs);
                }

                if (pendingAttrs is { Count: > 0 })
                {
                    for (int i = 0; i < pendingAttrs.Count; i++)
                    {
                        var attr = pendingAttrs[i];
                        string attrNs = attr.Prefix.Length == 0 ? string.Empty : ResolveNamespace(nsBindings, attr.Prefix, isAttribute: true);
                        if (string.Equals(attrNs, XmlNamespace, StringComparison.Ordinal))
                        {
                            writer.WriteAttributeString("xml", attr.LocalName, null, attr.Value);
                        }
                        else
                        {
                            writer.WriteAttributeString(attr.LocalName, attrNs, attr.Value);
                        }
                    }
                    pendingAttrs.Clear();
                }
            }

            try
            {
                while (reader.Read())
                {
                    switch (reader.TokenType)
                    {
                        case XmlTokenType.StartElement:
                            FlushPendingStart();
                            hasPendingStart = true;
                            pendingDepth = reader.CurrentDepth - 1;
                            pendingPrefix = reader.PrefixSpan.IsEmpty ? string.Empty : localNameCache.GetOrAdd(reader.PrefixSpan);
                            pendingLocalName = localNameCache.GetOrAdd(reader.LocalNameSpan);
                            break;

                        case XmlTokenType.Attribute:
                            if (reader.PrefixSpan.IsEmpty && reader.LocalNameEquals("xmlns"u8))
                            {
                                nsBindings.Add((pendingDepth, string.Empty, reader.GetString()));
                            }
                            else if (reader.PrefixEquals("xmlns"u8))
                            {
                                nsBindings.Add((pendingDepth, localNameCache.GetOrAdd(reader.LocalNameSpan), reader.GetString()));
                            }
                            else
                            {
                                pendingAttrs ??= new List<(string, string, string)>(4);
                                pendingAttrs.Add((
                                    reader.PrefixSpan.IsEmpty ? string.Empty : localNameCache.GetOrAdd(reader.PrefixSpan),
                                    localNameCache.GetOrAdd(reader.LocalNameSpan),
                                    reader.GetString()));
                            }
                            break;

                        case XmlTokenType.Text:
                        case XmlTokenType.Whitespace:
                        case XmlTokenType.CData:
                            FlushPendingStart();
                            if (reader.TokenType != XmlTokenType.CData && reader.ValueSpan.IndexOfAny((byte)'&', (byte)'\r') < 0)
                            {
                                WriteUtf8TextToWriter(writer, reader.ValueSpan, textCharBuf);
                            }
                            else
                            {
                                writer.WriteString(reader.GetString());
                            }
                            break;

                        case XmlTokenType.Comment:
                            FlushPendingStart();
                            writer.WriteComment(reader.GetString());
                            break;

                        case XmlTokenType.ProcessingInstruction:
                            FlushPendingStart();
                            writer.WriteProcessingInstruction(reader.GetName(), reader.GetString());
                            break;

                        case XmlTokenType.EndElement:
                            FlushPendingStart();
                            int endDepth = reader.CurrentDepth;
                            for (int i = nsBindings.Count - 1; i >= 0; i--)
                            {
                                if (nsBindings[i].Depth >= endDepth)
                                {
                                    nsBindings.RemoveAt(i);
                                }
                                else
                                {
                                    break;
                                }
                            }
                            if (!(contentsOnly && endDepth == 0))
                            {
                                writer.WriteEndElement();
                            }
                            break;
                    }
                }
            }
            finally
            {
                Array.Clear(nameKeys, 0, 32);
                Array.Clear(nameValues, 0, 32);
                ArrayPool<byte[]>.Shared.Return(nameKeys);
                ArrayPool<string>.Shared.Return(nameValues);
                ArrayPool<char>.Shared.Return(textCharBuf);
            }
        }

        private static void WriteUtf8TextToWriter(XmlDictionaryWriter writer, ReadOnlySpan<byte> utf8, char[] charBuf)
        {
            ReadOnlySpan<byte> remaining = utf8;
            while (!remaining.IsEmpty)
            {
                OperationStatus status = Utf8.ToUtf16(remaining, charBuf, out int bytesRead, out int charsWritten, replaceInvalidSequences: false, isFinalBlock: true);
                if (status is OperationStatus.InvalidData or OperationStatus.NeedMoreData)
                {
                    throw new InvalidOperationException("Serialized UTF-8 XML text contained invalid UTF-8 bytes.");
                }
                if (charsWritten > 0)
                {
                    writer.WriteChars(charBuf, 0, charsWritten);
                }
                remaining = remaining.Slice(bytesRead);
            }
        }

        private static string ResolveNamespace(List<(int Depth, string Prefix, string Uri)> bindings, string prefix, bool isAttribute)
        {
            if (prefix.Length == 0 && isAttribute)
            {
                return string.Empty;
            }
            if (string.Equals(prefix, "xml", StringComparison.Ordinal))
            {
                return XmlNamespace;
            }
            for (int i = bindings.Count - 1; i >= 0; i--)
            {
                if (string.Equals(bindings[i].Prefix, prefix, StringComparison.Ordinal))
                {
                    return bindings[i].Uri;
                }
            }
            return string.Empty;
        }
    }
}
