// Debug-only conformance seam for issue #287. Compiled only into DEBUG builds; Release and any
// other configuration exclude every file in this folder (the test project is excluded the same way
// by System.Text.Xml.Tests.csproj). Production artifacts never reference these types.

namespace System.Text.Xml.Internal.Conformance;

/// <summary>Minimal reader injection point for conformance suites: advance to end of document or throw.</summary>
internal interface IXmlReader : IDisposable
{
    bool Read();

    /// <summary>Advances the reader to end of document. Any exception counts as rejection.</summary>
    static void AdvanceToEnd(IXmlReader reader)
    {
        while (reader.Read()) { }
    }
}

/// <summary>Sustained permissive settings for conformance walks: internal DTDs allowed so grammar-bearing
/// cases exercise the reader rather than a policy quota; nesting limits raised above catalog case depths
/// (deep trees are content here, not attacks). Document/entity quotas still bound memory.</summary>
internal static class ConformanceLimits
{
    public const long DocumentLimit = 64L * 1024 * 1024;
    public const int ElementDepthLimit = 512;
    public const int EntityDepthLimit = 512;
    public const int ContentModelDepthLimit = 512;
}

/// <summary>Token-level writer projection used by the conformance walk. Names are local names;
/// values and namespace URIs are recorded as observed by the underlying reader without resolution claims.</summary>
internal interface IXmlWriter
{
    void StartElement(string name);
    void Attribute(string name, string value);
    void Text(string value);
    void EndElement(string name);
}

/// <summary>Catalog-validated corpus case identity (TYPE vocabulary: valid / invalid / not-wf / error).</summary>
internal sealed record ConformanceCase(string Id, string Kind, string Path);