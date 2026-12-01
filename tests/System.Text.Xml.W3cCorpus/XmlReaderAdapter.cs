using System.Text.Xml.Internal.Reader;
using System.Xml;

namespace System.Text.Xml.W3cCorpus;

/// <summary>
/// Adapts any standard <see cref="XmlReader"/> to <see cref="IXmlReader"/> so the W3C conformance
/// suite can be run against reader implementations that are not our own internal types (for example
/// the P4 public reader). The adapter delegates every read to the wrapped reader, so the conformance
/// result depends only on how the underlying reader reads the document.
/// </summary>
internal sealed class XmlReaderAdapter : IXmlReader
{
    private readonly XmlReader _reader;

    public XmlReaderAdapter(XmlReader reader)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
    }

    public bool Read() => _reader.Read();

    public void Dispose() => _reader.Dispose();
}
