using System.IO;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;

namespace System.Text.Xml.W3cCorpus;

// W3C corpus conformance suite run against the P4 public reader
// (XmlSerializerOptions.CreateReader). This is the baseline reader for the conformance harness.
public sealed class P4ReaderW3cCorpusTests : W3cCorpusConformanceTests
{
    internal override IXmlReader CreateReader(Stream input)
        => new XmlReaderAdapter(new XmlSerializerOptions { AllowDtd = true, MaxDepth = 1024 }.CreateReader(input));
}
