using System.Text;
namespace CoreXml;

public enum CoreXmlWriteState
{
    Start = 0, Prolog = 1, Element = 2, Attribute = 3, Content = 4, Closed = 5, Error = 6
}

public enum CoreXmlConformanceLevel { Auto = 0, Fragment = 1, Document = 2 }
public enum CoreXmlNewLineHandling { Replace = 0, Entitize = 1, None = 2 }

/// <summary>An immutable observation of the writer's admitted policy, not a configuration surface.</summary>
public sealed class CoreXmlWriterSettings
{
    private readonly Encoding _encoding;

    internal CoreXmlWriterSettings(Encoding encoding, Xml10Edition xmlEdition,
        bool omitXmlDeclaration, bool indent, bool checkCharacters, bool closeOutput,
        CoreXmlNewLineHandling newLineHandling, CoreXmlConformanceLevel conformanceLevel,
        bool async = false, XmlVersion xmlVersion = XmlVersion.Xml10)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        _encoding = (Encoding)encoding.Clone();
        XmlEdition = xmlEdition;
        XmlVersion = xmlVersion;
        OmitXmlDeclaration = omitXmlDeclaration;
        Indent = indent;
        CheckCharacters = checkCharacters;
        CloseOutput = closeOutput;
        NewLineHandling = newLineHandling;
        ConformanceLevel = conformanceLevel;
        Async = async;
    }

    public Encoding Encoding => (Encoding)_encoding.Clone();
    public Xml10Edition XmlEdition { get; }
    public XmlVersion XmlVersion { get; }
    public bool OmitXmlDeclaration { get; }
    public bool Indent { get; }
    public bool CheckCharacters { get; }
    public bool CloseOutput { get; }
    public CoreXmlNewLineHandling NewLineHandling { get; }
    public CoreXmlConformanceLevel ConformanceLevel { get; }
    public bool Async { get; }
}
