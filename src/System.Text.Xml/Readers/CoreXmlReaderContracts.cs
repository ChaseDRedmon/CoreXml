using System.Diagnostics.CodeAnalysis;

namespace System.Text.Xml;

/// <summary>The node kinds exposed by the owned XML cursor.</summary>
public enum CoreXmlNodeType
{
    None = 0, Element = 1, Attribute = 2, Text = 3, CDATA = 4,
    EntityReference = 5, ProcessingInstruction = 7, Comment = 8,
    DocumentType = 10, Whitespace = 13, SignificantWhitespace = 14,
    EndElement = 15, EndEntity = 16, XmlDeclaration = 17
}

public enum CoreXmlReadState { Initial = 0, Interactive = 1, Error = 2, EndOfFile = 3, Closed = 4 }
public enum CoreXmlSpace { None = 0, Default = 1, Preserve = 2 }
public enum CoreXmlNamespaceScope { All = 0, ExcludeXml = 1, Local = 2 }

/// <summary>Resolves namespace bindings in an XML cursor's current context.</summary>
public interface ICoreXmlNamespaceResolver
{
    IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope);
    string? LookupNamespace(string prefix);
    string? LookupPrefix(string namespaceName);
}

/// <summary>An atom table shared by a reader's names and namespace URIs.</summary>
public abstract class CoreXmlNameTable
{
    public abstract string Add(string value);
    public abstract string Add(char[] array, int offset, int length);
    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Mirrors System.Xml.XmlNameTable.Get public contract.")]
    public abstract string? Get(string value);
    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Mirrors System.Xml.XmlNameTable.Get public contract.")]
    public abstract string? Get(char[] array, int offset, int length);
}

/// <summary>An immutable observation of the reader's admitted policy, not a configuration surface.</summary>
public sealed class CoreXmlReaderSettings
{
    internal CoreXmlReaderSettings(Xml10Edition xmlEdition, bool allowDtd, int maxDepth,
        long maxCharactersInDocument, long maxCharactersFromEntities, int maxEntityDepth,
        int maxContentModelDepth, bool eventObservation, XmlVersion xmlVersion = XmlVersion.Xml10)
    {
        XmlEdition = xmlEdition;
        XmlVersion = xmlVersion;
        AllowDtd = allowDtd;
        MaxDepth = maxDepth;
        MaxCharactersInDocument = maxCharactersInDocument;
        MaxCharactersFromEntities = maxCharactersFromEntities;
        MaxEntityDepth = maxEntityDepth;
        MaxContentModelDepth = maxContentModelDepth;
        EventObservation = eventObservation;
    }

    public Xml10Edition XmlEdition { get; }
    public XmlVersion XmlVersion { get; }
    public bool AllowDtd { get; }
    public int MaxDepth { get; }
    public long MaxCharactersInDocument { get; }
    public long MaxCharactersFromEntities { get; }
    public int MaxEntityDepth { get; }
    public int MaxContentModelDepth { get; }
    public bool EventObservation { get; }
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Public instance property mirroring XmlReaderSettings.")]
    public bool Async => true;
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Public instance property mirroring XmlReaderSettings.")]
    public bool CheckCharacters => true;
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Public instance property mirroring XmlReaderSettings.")]
    public bool CloseInput => false;
}
