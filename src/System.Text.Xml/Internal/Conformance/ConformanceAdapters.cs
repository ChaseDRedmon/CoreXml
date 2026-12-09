// Debug-only conformance seam for issue #287. Compiled only into DEBUG builds; Release excludes
// every file in this folder via the Compile Remove guard in System.Text.Xml.csproj.

using System.Text;
using System.Text.Xml.Internal.Reader;

namespace System.Text.Xml.Internal.Conformance;

/// <summary>Adapts a pull-based <see cref="CoreXmlReader"/> to the minimal conformance seam.</summary>
internal sealed class CoreXmlReaderAdapter(CoreXmlReader reader) : IXmlReader
{
    public bool Read() => reader.Read();

    public void Dispose() => reader.Dispose();
}

/// <summary>Drives the internal candidate reader over bytes with sustained conformance settings and
/// projects every event through <see cref="IXmlWriter"/>. Exceptions propagate: any error counts as
/// rejection in the corpus walk.</summary>
internal sealed class CandidateEventReader : IXmlReader
{
    private readonly CandidateXmlReader _reader;
    private readonly IXmlWriter? _writer;

    public CandidateEventReader(Stream input, IXmlWriter? writer = null)
    {
        _reader = new CandidateXmlReader(
            input,
            allowDtd: true,
            documentLimit: ConformanceLimits.DocumentLimit,
            elementDepthLimit: ConformanceLimits.ElementDepthLimit,
            entityDepthLimit: ConformanceLimits.EntityDepthLimit,
            contentModelDepthLimit: ConformanceLimits.ContentModelDepthLimit,
            // historicalExperimentalSemantics deliberately NOT set: the conformance seam walks
            // production-profile semantics. Legacy permissiveness would mask name-validation gaps.
            historicalExperimentalSemantics: false);
        _writer = writer;
    }

    public bool Read()
    {
        if (!_reader.Read()) return false;
        Project(_reader.NodeType, _reader.LocalName, SafeValue());
        return true;
    }

    private string SafeValue()
    {
        try { return _reader.HasValue ? _reader.Value ?? "" : ""; }
        catch (NotSupportedException) { return ""; } // composite/incomplete values are observations, not walk content
    }

    private void Project(CoreXmlNodeType nodeType, string name, string value)
    {
        if (_writer is null) return;
        switch (nodeType)
        {
            case CoreXmlNodeType.Element:
                _writer.StartElement(name);
                if (_reader.AttributeCount > 0)
                {
                    try
                    {
                        for (int i = 0; i < _reader.AttributeCount; i++)
                        {
                            _reader.MoveToAttribute(i);
                            _writer.Attribute(_reader.Name, _reader.Value ?? "");
                        }
                    }
                    finally
                    {
                        _reader.MoveToElement();
                    }
                }
                break;
            case CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Whitespace:
                _writer.Text(value);
                break;
            case CoreXmlNodeType.EndElement:
                _writer.EndElement(name);
                break;
        }
    }

    public void Dispose() => _reader.Dispose();
}

/// <summary>Drives the public byte/token reader over one input block and records a canonical walk log.
/// The walk succeeds on accept and throws on reject; provisional events before failure are not oracle.</summary>
internal sealed class Utf8TokenWalker : IXmlReader
{
    private readonly byte[] _input;
    private readonly StringBuilder _log;
    private readonly Utf8XmlReader _reader = new();
    private bool _walked;

    public Utf8TokenWalker(ReadOnlySpan<byte> input, StringBuilder log)
    {
        _input = input.ToArray(); // span cannot be captured by a primary-constructor field (CS9110)
        _log = log;
    }

    public bool Read()
    {
        if (_walked) return false;
        _walked = true;
        Utf8XmlReader.Token[] tokens = _reader.Feed(_input, true, out _);
        foreach (var token in tokens)
            _log.Append(token.Kind).Append(' ').Append(token.Name).Append('\n');
        return false; // walk complete after the single pull
    }

    public void Dispose() { }
}