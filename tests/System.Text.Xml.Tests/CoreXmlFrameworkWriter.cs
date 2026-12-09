using System.Text.Xml;
using System.Text.Xml.Internal.Writer;
using System.Xml;

namespace SystemTextXml.Tests;

// Borrowed synchronous view for genuine framework consumers, not a processing backend.
internal sealed class CoreXmlFrameworkWriter : XmlWriter
{
    private readonly CoreXmlWriter _writer;

    internal CoreXmlFrameworkWriter(FifthEditionXmlWriter writer) =>
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));

    // The experimental instances admitted by this view have no settings observation.
    public override XmlWriterSettings? Settings => null;
    public override WriteState WriteState => _writer.WriteState switch
    {
        CoreXmlWriteState.Start => WriteState.Start,
        CoreXmlWriteState.Prolog => WriteState.Prolog,
        CoreXmlWriteState.Element => WriteState.Element,
        CoreXmlWriteState.Attribute => WriteState.Attribute,
        CoreXmlWriteState.Content => WriteState.Content,
        CoreXmlWriteState.Closed => WriteState.Closed,
        CoreXmlWriteState.Error => WriteState.Error,
        _ => throw new InvalidOperationException("Unknown Core writer state.")
    };
    public override XmlSpace XmlSpace => _writer.XmlSpace switch
    {
        CoreXmlSpace.None => XmlSpace.None,
        CoreXmlSpace.Default => XmlSpace.Default,
        CoreXmlSpace.Preserve => XmlSpace.Preserve,
        _ => throw new InvalidOperationException("Unknown Core XML space.")
    };
    public override string? XmlLang => _writer.XmlLang;
    public override void WriteStartDocument() => _writer.WriteStartDocument();
    public override void WriteStartDocument(bool standalone) => _writer.WriteStartDocument(standalone);
    public override void WriteEndDocument() => _writer.WriteEndDocument();
    public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) =>
        _writer.WriteDocType(name, pubid, sysid, subset);
    public override void WriteStartElement(string? prefix, string localName, string? ns) => _writer.WriteStartElement(prefix, localName, ns);
    public override void WriteEndElement() => _writer.WriteEndElement();
    public override void WriteFullEndElement() => _writer.WriteFullEndElement();
    public override void WriteStartAttribute(string? prefix, string localName, string? ns) => _writer.WriteStartAttribute(prefix, localName, ns);
    public override void WriteEndAttribute() => _writer.WriteEndAttribute();
    public override void WriteCData(string? text) => _writer.WriteCData(text);
    public override void WriteComment(string? text) => _writer.WriteComment(text);
    public override void WriteProcessingInstruction(string name, string? text) => _writer.WriteProcessingInstruction(name, text);
    public override void WriteEntityRef(string name) => _writer.WriteEntityRef(name);
    public override void WriteCharEntity(char ch) => _writer.WriteCharEntity(ch);
    public override void WriteWhitespace(string? ws) => _writer.WriteWhitespace(ws);
    public override void WriteString(string? text) => _writer.WriteString(text);
    public override void WriteSurrogateCharEntity(char lowChar, char highChar) => _writer.WriteSurrogateCharEntity(lowChar, highChar);
    public override void WriteChars(char[] buffer, int index, int count) => _writer.WriteChars(buffer, index, count);
    public override void WriteRaw(char[] buffer, int index, int count) => _writer.WriteRaw(buffer, index, count);
    public override void WriteRaw(string data) => _writer.WriteRaw(data);
    public override void WriteBase64(byte[] buffer, int index, int count) => _writer.WriteBase64(buffer, index, count);
    public override void WriteBinHex(byte[] buffer, int index, int count) => _writer.WriteBinHex(buffer, index, count);
    public override void WriteNmToken(string name) => _writer.WriteNmToken(name);
    public override void WriteName(string name) => _writer.WriteName(name);
    public override void WriteQualifiedName(string localName, string? ns) => _writer.WriteQualifiedName(localName, ns);
    public override string? LookupPrefix(string ns) => _writer.LookupPrefix(ns);
    public override void WriteValue(object value) => _writer.WriteValue(value);
    public override void WriteValue(string? value) => _writer.WriteValue(value);
    public override void WriteValue(bool value) => _writer.WriteValue(value);
    public override void WriteValue(DateTime value) => _writer.WriteValue(value);
    public override void WriteValue(DateTimeOffset value) => _writer.WriteValue(value);
    public override void WriteValue(double value) => _writer.WriteValue(value);
    public override void WriteValue(float value) => _writer.WriteValue(value);
    public override void WriteValue(decimal value) => _writer.WriteValue(value);
    public override void WriteValue(int value) => _writer.WriteValue(value);
    public override void WriteValue(long value) => _writer.WriteValue(value);
    public override void Flush() => _writer.Flush();
    public override void Close() => _writer.Close();
#pragma warning disable CA2215 // The existing owner retains completion/disposal.
    protected override void Dispose(bool disposing) { }
#pragma warning restore CA2215
}
