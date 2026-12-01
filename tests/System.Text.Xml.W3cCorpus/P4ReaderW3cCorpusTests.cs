using System.IO;
using System.Xml;
using System.Text.Xml;

namespace System.Text.Xml.W3cCorpus;

// W3C corpus conformance suite run against the P4 public reader
// (XmlSerializerOptions.CreateReader). This is the baseline reader for the conformance harness.
public sealed class P4ReaderW3cCorpusTests : W3cCorpusConformanceTests
{
    protected override XmlReader CreateReader(Stream input)
        => new XmlSerializerOptions { AllowDtd = true, MaxDepth = 1024 }.CreateReader(input);
}
