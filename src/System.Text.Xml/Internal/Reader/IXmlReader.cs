namespace System.Text.Xml.Internal.Reader;

/// <summary>
/// Minimal abstraction over an XML reader so the W3C conformance suite can be run against any
/// reader implementation. The suite currently only advances the reader to the end of the document,
/// so the interface is intentionally minimal and can be expanded as more conformance checks are added.
/// Readers that are our own types implement this directly; other readers (for example the P4 public
/// reader) are adapted through a small adapter in the W3C corpus test project.
/// </summary>
internal interface IXmlReader : IDisposable
{
    /// <summary>Advances the reader to the next node. Returns false at the end of the document.</summary>
    bool Read();
}
