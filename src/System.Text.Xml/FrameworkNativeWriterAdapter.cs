using System.Xml;

namespace System.Text.Xml;

/// <summary>Explicit transitional native lane, removed when framework writer compatibility is retired.</summary>
internal sealed class FrameworkNativeWriterAdapter(XmlWriter writer, Xml10Edition xmlEdition) : CoreXmlWriter
{
    public override CoreXmlWriterSettings? Settings
    {
        get
        {
            var settings = writer.Settings;
            return settings is null ? null : new CoreXmlWriterSettings(settings.Encoding, xmlEdition,
                settings.OmitXmlDeclaration, settings.Indent, settings.CheckCharacters, settings.CloseOutput,
                (CoreXmlNewLineHandling)settings.NewLineHandling,
                (CoreXmlConformanceLevel)settings.ConformanceLevel, settings.Async);
        }
    }

    public override CoreXmlWriteState WriteState => (CoreXmlWriteState)writer.WriteState;
    public override CoreXmlSpace XmlSpace => (CoreXmlSpace)writer.XmlSpace;
    public override string? XmlLang => writer.XmlLang;

    public override void WriteStartDocument() => writer.WriteStartDocument();
    public override void WriteStartDocument(bool standalone) => writer.WriteStartDocument(standalone);
    public override void WriteEndDocument() => writer.WriteEndDocument();
    public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) => writer.WriteDocType(name, pubid, sysid, subset);
    public override void WriteStartElement(string? prefix, string localName, string? ns) => writer.WriteStartElement(prefix, localName, ns);
    public override void WriteEndElement() => writer.WriteEndElement();
    public override void WriteFullEndElement() => writer.WriteFullEndElement();
    public override void WriteStartAttribute(string? prefix, string localName, string? ns) => writer.WriteStartAttribute(prefix, localName, ns);
    public override void WriteEndAttribute() => writer.WriteEndAttribute();
    public override void WriteCData(string? text) => writer.WriteCData(text);
    public override void WriteComment(string? text) => writer.WriteComment(text);
    public override void WriteProcessingInstruction(string name, string? text) => writer.WriteProcessingInstruction(name, text);
    public override void WriteEntityRef(string name) => writer.WriteEntityRef(name);
    public override void WriteCharEntity(char ch) => writer.WriteCharEntity(ch);
    public override void WriteWhitespace(string? ws) => writer.WriteWhitespace(ws);
    public override void WriteString(string? text) => writer.WriteString(text);
    public override void WriteSurrogateCharEntity(char lowChar, char highChar) => writer.WriteSurrogateCharEntity(lowChar, highChar);
    public override void WriteChars(char[] buffer, int index, int count) => writer.WriteChars(buffer, index, count);
    public override void WriteRaw(char[] buffer, int index, int count) => writer.WriteRaw(buffer, index, count);
    public override void WriteRaw(string data) => writer.WriteRaw(data);
    public override void WriteBase64(byte[] buffer, int index, int count) => writer.WriteBase64(buffer, index, count);
    public override void WriteBinHex(byte[] buffer, int index, int count) => writer.WriteBinHex(buffer, index, count);
    public override void WriteNmToken(string name) => writer.WriteNmToken(name);
    public override void WriteName(string name) => writer.WriteName(name);
    public override void WriteQualifiedName(string localName, string? ns) => writer.WriteQualifiedName(localName, ns);
    public override void Flush() => writer.Flush();
    public override string? LookupPrefix(string ns) => writer.LookupPrefix(ns);
    public override void Close() => writer.Close();

    protected override void Dispose(bool disposing)
    {
        if (disposing) writer.Dispose();
    }

    public override void WriteValue(object value) => writer.WriteValue(value);
    public override void WriteValue(string? value) => writer.WriteValue(value);
    public override void WriteValue(bool value) => writer.WriteValue(value);
    public override void WriteValue(DateTime value) => writer.WriteValue(value);
    public override void WriteValue(DateTimeOffset value) => writer.WriteValue(value);
    public override void WriteValue(double value) => writer.WriteValue(value);
    public override void WriteValue(float value) => writer.WriteValue(value);
    public override void WriteValue(decimal value) => writer.WriteValue(value);
    public override void WriteValue(int value) => writer.WriteValue(value);
    public override void WriteValue(long value) => writer.WriteValue(value);

    public override void WriteAttributes(CoreXmlReader reader, bool defattr)
    {
        // FrameworkReader is the actual selected guard, never its unguarded inner reader.
        if (reader is FrameworkNativeReaderAdapter native)
            writer.WriteAttributes(native.FrameworkReader, defattr);
        else
            base.WriteAttributes(reader, defattr);
    }

    public override void WriteNode(CoreXmlReader reader, bool defattr)
    {
        if (reader is FrameworkNativeReaderAdapter native)
            writer.WriteNode(native.FrameworkReader, defattr);
        else
            base.WriteNode(reader, defattr);
    }
}
