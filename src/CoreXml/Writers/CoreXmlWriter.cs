// Compatibility helpers adapted from .NET runtime v10.0.8 XmlWriter.cs (MIT).
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See src/CoreXml/DOTNET-LICENSE.txt.

using System.Buffers;

namespace CoreXml;

/// <summary>A synchronous, forward-only XML writer with owned cursor-copy helpers.</summary>
public abstract class CoreXmlWriter : IDisposable
{
    private const int WriteNodeBufferSize = 1024;

    public virtual CoreXmlWriterSettings? Settings => null;
    /// <summary>Optional active MTOM/XOP attachment resolver associated with this writer.</summary>
    public virtual Mtom.XmlXopResolver? XopResolver => null;
    /// <summary>Minimum binary payload size in bytes before emitting <c>&lt;xop:Include&gt;</c> when <see cref="XopResolver"/> is set.</summary>
    public virtual int MtomThresholdBytes => Mtom.XmlXopLimits.DefaultMtomThresholdBytes;
    public abstract CoreXmlWriteState WriteState { get; }
    public virtual CoreXmlSpace XmlSpace => CoreXmlSpace.Default;
    public virtual string? XmlLang => string.Empty;

    public abstract void WriteStartDocument();
    public abstract void WriteStartDocument(bool standalone);
    public abstract void WriteEndDocument();
    public abstract void WriteDocType(string name, string? pubid, string? sysid, string? subset);
    public abstract void WriteStartElement(string? prefix, string localName, string? ns);
    public abstract void WriteEndElement();
    public abstract void WriteFullEndElement();
    public abstract void WriteStartAttribute(string? prefix, string localName, string? ns);
    public abstract void WriteEndAttribute();
    public abstract void WriteCData(string? text);
    public abstract void WriteComment(string? text);
    public abstract void WriteProcessingInstruction(string name, string? text);
    public abstract void WriteEntityRef(string name);
    public abstract void WriteCharEntity(char ch);
    public abstract void WriteWhitespace(string? ws);
    public abstract void WriteString(string? text);
    public abstract void WriteSurrogateCharEntity(char lowChar, char highChar);
    public abstract void WriteChars(char[] buffer, int index, int count);
    public abstract void WriteRaw(char[] buffer, int index, int count);
    public abstract void WriteRaw(string data);
    public abstract void WriteBase64(byte[] buffer, int index, int count);
    /// <summary>Streams binary content from <paramref name="source"/> as Base64 chunks without buffering the entire stream.</summary>
    public virtual void WriteBase64Stream(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        XmlSerializer.WriteStreamAsBase64Chunks(this, source);
    }
    public abstract void WriteBinHex(byte[] buffer, int index, int count);
    public abstract void WriteNmToken(string name);
    public abstract void WriteName(string name);
    public abstract void WriteQualifiedName(string localName, string? ns);
    public abstract void Flush();
    public abstract string? LookupPrefix(string ns);

    public virtual void Close() { }
    public void Dispose() { Dispose(true); GC.SuppressFinalize(this); }
    protected virtual void Dispose(bool disposing)
    {
        if (disposing && WriteState != CoreXmlWriteState.Closed) Close();
    }

    // Trusted serializer layout only; the concrete writer retains its existing raw fence.
    internal virtual void WriteLayoutWhitespace(string data) => WriteRaw(data);

    public void WriteStartElement(string localName, string? ns) => WriteStartElement(null, localName, ns);
    public void WriteStartElement(string localName) => WriteStartElement(null, localName, null);
    public void WriteStartAttribute(string localName, string? ns) => WriteStartAttribute(null, localName, ns);
    public void WriteStartAttribute(string localName) => WriteStartAttribute(null, localName, null);

    public void WriteAttributeString(string localName, string? ns, string? value) =>
        WriteAttributeString(null, localName, ns, value);
    public void WriteAttributeString(string localName, string? value) =>
        WriteAttributeString(null, localName, null, value);
    public void WriteAttributeString(string? prefix, string localName, string? ns, string? value)
    {
        WriteStartAttribute(prefix, localName, ns);
        WriteString(value);
        WriteEndAttribute();
    }

    /// <summary>
    /// Writes non-redundant namespace declarations from <paramref name="namespaces"/> onto the currently open element start tag.
    /// </summary>
    public void WriteNamespaceDeclarations(Serialization.XmlSerializerNamespaces namespaces)
    {
        ArgumentNullException.ThrowIfNull(namespaces);
        if (WriteState != CoreXmlWriteState.Element)
            ThrowHelper.ThrowInvalidOperationException("Namespace declarations require an open element start tag.");
        if (Settings?.XmlEdition == Xml10Edition.Fourth)
            namespaces.ValidateForEdition(Xml10Edition.Fourth);
        var coreUtf8 = this as Internal.Writer.CoreUtf8XmlWriter;
        ReadOnlySpan<KeyValuePair<string, string>> entries = namespaces.AsSpan();
        for (int i = 0; i < entries.Length; i++)
        {
            string prefix = entries[i].Key;
            string uri = entries[i].Value;
            if (coreUtf8 is not null)
            {
                if (coreUtf8.TryLookupActiveNamespace(prefix, out string? existingUri) &&
                    string.Equals(existingUri, uri, StringComparison.Ordinal))
                {
                    continue;
                }
            }
            else if (string.Equals(LookupPrefix(uri), prefix, StringComparison.Ordinal))
            {
                continue;
            }
            if (prefix.Length == 0)
                WriteAttributeString(null, "xmlns", Utf8XmlNamespaceScope.XmlnsNamespace, uri);
            else
                WriteAttributeString("xmlns", prefix, Utf8XmlNamespaceScope.XmlnsNamespace, uri);
        }
    }

    public void WriteElementString(string localName, string? value) => WriteElementString(localName, null, value);
    public void WriteElementString(string localName, string? ns, string? value)
    {
        WriteStartElement(localName, ns);
        if (!string.IsNullOrEmpty(value)) WriteString(value);
        WriteEndElement();
    }
    public void WriteElementString(string? prefix, string localName, string? ns, string? value)
    {
        WriteStartElement(prefix, localName, ns);
        if (!string.IsNullOrEmpty(value)) WriteString(value);
        WriteEndElement();
    }

    public virtual void WriteValue(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value is XmlExpandedName name)
        {
            WriteQualifiedName(name.Name, name.Namespace);
            return;
        }
        // Deliberately finite untyped conversion: no framework QName, atomic, XPath or list fallback.
        if (value is not (bool or byte or sbyte or short or ushort or int or uint or long or ulong
            or string or byte[] or DateTime or DateTimeOffset or decimal or float or double or TimeSpan or Uri))
            ThrowHelper.ThrowNotSupportedException($"'{value.GetType()}' is not a supported untyped XML writer value.");
        WriteString(Scalar.Format(value, value.GetType()));
    }
    public virtual void WriteValue(string? value)
    {
        if (value != null) WriteString(value);
    }
    public virtual void WriteValue(bool value) => WriteString(Scalar.Format(value, typeof(bool)));
    public virtual void WriteValue(DateTime value) => WriteString(Scalar.Format(value, typeof(DateTime)));
    public virtual void WriteValue(DateTimeOffset value) =>
        // Preserve the linked base's dispatch to the DateTime overload, not object scalar formatting.
        WriteValue(value.Offset != TimeSpan.Zero ? value.LocalDateTime : value.UtcDateTime);
    public virtual void WriteValue(double value) => WriteString(Scalar.Format(value, typeof(double)));
    public virtual void WriteValue(float value) => WriteString(Scalar.Format(value, typeof(float)));
    public virtual void WriteValue(decimal value) => WriteString(Scalar.Format(value, typeof(decimal)));
    public virtual void WriteValue(int value) => WriteString(Scalar.Format(value, typeof(int)));
    public virtual void WriteValue(long value) => WriteString(Scalar.Format(value, typeof(long)));

    public virtual void WriteAttributes(CoreXmlReader reader, bool defattr)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.XmlDeclaration)
        {
            if (reader.MoveToFirstAttribute())
            {
                WriteAttributes(reader, defattr);
                reader.MoveToElement();
            }
        }
        else if (reader.NodeType != CoreXmlNodeType.Attribute)
        {
            ThrowHelper.ThrowXmlProcessingException("The current position on the Reader is neither an element nor an attribute.");
        }
        else
        {
            do
            {
                // The owned cursor exposes the admitted default-attribute observation directly.
                if (defattr || !reader.IsDefault)
                {
                    WriteStartAttribute(reader.Prefix, reader.LocalName, reader.NamespaceURI);
                    while (reader.ReadAttributeValue())
                    {
                        if (reader.NodeType == CoreXmlNodeType.EntityReference) WriteEntityRef(reader.Name);
                        else WriteString(reader.Value);
                    }
                    WriteEndAttribute();
                }
            } while (reader.MoveToNextAttribute());
        }
    }

    public virtual void WriteNode(CoreXmlReader reader, bool defattr)
    {
        ArgumentNullException.ThrowIfNull(reader);
        bool canReadChunk = reader.CanReadValueChunk;
        int depth = reader.NodeType == CoreXmlNodeType.None ? -1 : reader.Depth;
        char[]? chunkBuffer = null;
        try
        {
            do
            {
                switch (reader.NodeType)
                {
                    case CoreXmlNodeType.Element:
                        WriteStartElement(reader.Prefix, reader.LocalName, reader.NamespaceURI);
                        WriteAttributes(reader, defattr);
                        if (reader.IsEmptyElement) WriteEndElement();
                        break;
                    case CoreXmlNodeType.Text:
                        if (canReadChunk)
                        {
                            chunkBuffer ??= ArrayPool<char>.Shared.Rent(WriteNodeBufferSize);
                            int read;
                            while ((read = reader.ReadValueChunk(chunkBuffer, 0, WriteNodeBufferSize)) > 0)
                                WriteChars(chunkBuffer, 0, read);
                        }
                        else WriteString(reader.Value);
                        break;
                    case CoreXmlNodeType.Whitespace:
                    case CoreXmlNodeType.SignificantWhitespace:
                        WriteWhitespace(reader.Value);
                        break;
                    case CoreXmlNodeType.CDATA:
                        WriteCData(reader.Value);
                        break;
                    case CoreXmlNodeType.EntityReference:
                        WriteEntityRef(reader.Name);
                        break;
                    case CoreXmlNodeType.XmlDeclaration:
                    case CoreXmlNodeType.ProcessingInstruction:
                        WriteProcessingInstruction(reader.Name, reader.Value);
                        break;
                    case CoreXmlNodeType.DocumentType:
                        WriteDocType(reader.Name, reader.GetAttribute("PUBLIC"), reader.GetAttribute("SYSTEM"), reader.Value);
                        break;
                    case CoreXmlNodeType.Comment:
                        WriteComment(reader.Value);
                        break;
                    case CoreXmlNodeType.EndElement:
                        WriteFullEndElement();
                        break;
                }
            } while (reader.Read() && (depth < reader.Depth ||
                (depth == reader.Depth && reader.NodeType == CoreXmlNodeType.EndElement)));
        }
        finally
        {
            if (chunkBuffer is not null)
                Internal.ZeroingArrayPool.Return(chunkBuffer);
        }
    }
}
