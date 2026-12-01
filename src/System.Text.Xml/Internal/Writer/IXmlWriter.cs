namespace System.Text.Xml.Internal.Writer;

/// <summary>
/// Abstraction over an XML writer so conformance tests can be run against any writer implementation,
/// the same way the W3C corpus reader suite injects readers. There is no writer conformance consumer
/// yet; the interface is provided so that writer tests can inject a specific writer when that suite
/// is built. The method set is the core needed to write a document and flush it; it is expected to grow
/// as the writer conformance tests are defined.
/// </summary>
internal interface IXmlWriter : IDisposable
{
    void WriteStartDocument();
    void WriteStartElement(string name);
    void WriteString(string value);
    void WriteEndElement();
    void WriteEndDocument();
    void Flush();
}
