using System.Text.Xml;
using System.Text.Xml.Experimental.Reader;
using System.Xml;

namespace XmlConformance;

// Observation only: the caller authenticates the finite 313-input selection before calling.
// No DOM nodes, input bytes, rewritten XML, or case/report-derived expectations are retained.
internal static class NameDependencyPaths
{
    private const int FileLimit = 1024 * 1024;
    private const int MessageLimit = 1024;

    internal sealed record Report(Observation ProductionReader, Observation DomViaProductionReader,
        Observation DomViaCandidateReader);
    internal sealed record Root(string Name, string LocalName, string Prefix, string NamespaceUri);
    internal sealed record Error(string Type, string Message, int? Line, int? Column);
    // accepted requires completed processing AND EOF. A DOM rejection is a pipeline
    // rejection, not evidence that XmlDocument alone rejected the input.
    internal sealed record Observation(string Classification, string Stage, bool? ReaderEOF,
        Root? Root, string? PolicyReason, Error? Exception);

    internal static Report Observe(byte[] original)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Length > FileLimit)
            throw new ArgumentOutOfRangeException(nameof(original), "Input exceeds 1 MiB.");
        // The caller must not mutate the authenticated byte array during these synchronous passes.
        return new(ObservePath(original, false, false), ObservePath(original, true, false),
            ObservePath(original, true, true));
    }

    private static Observation ObservePath(byte[] original, bool dom, bool candidate)
    {
        string stage = "create-reader";
        bool readerCreated = false;
        try
        {
            using var input = new MemoryStream(original, writable: false);
            using XmlReader reader = candidate
                ? new CandidateXmlReader(input, allowDtd: true, documentLimit: FileLimit,
                    entityLimit: FileLimit, elementDepthLimit: 128, entityDepthLimit: 32)
                : new XmlSerializerOptions
                {
                    AllowDtd = true, MaxDepth = 128, MaxCharactersInDocument = FileLimit,
                    MaxCharactersFromEntities = FileLimit
                }.CreateReader(input);
            readerCreated = true;
            // Core exposes no entity-nesting setting. Its character/depth limits and
            // rejecting resolver remain in force; CandidateXmlReader never resolves externally.
            Root? root = null;
            XmlDocument? document = null;
            try
            {
                stage = dom ? "read-to-document-element" : "read-production-reader";
                if (dom)
                {
                    // Never offer a DocumentType to XmlDocument: its internal-subset reparse
                    // would not inherit the source reader's expansion budget.
                    if (reader.MoveToContent() != XmlNodeType.Element || reader.Depth != 0)
                        return new("harness-error", stage, reader.EOF, null, null, null);
                    stage = "load-root-subtree-dom-pipeline";
                    document = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
                    using (var subtree = reader.ReadSubtree())
                    {
                        document.Load(subtree);
                        root = ObserveRoot(document.DocumentElement);
                        if (!subtree.EOF || root is null)
                            return new("harness-error", stage, reader.EOF, root, null, null);
                    }
                    stage = "read-after-root-subtree";
                    while (reader.Read())
                        if (reader.NodeType == XmlNodeType.Element)
                            return new("harness-error", stage, reader.EOF, root, null, null);
                }
                else
                {
                    while (reader.Read())
                        if (root is null && reader.NodeType == XmlNodeType.Element && reader.Depth == 0)
                            root = new(reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI);
                }
                // DOM subtree completion and source-document EOF are separate requirements.
                if (!reader.EOF || root is null)
                    return new("harness-error", stage, reader.EOF, root, null, null);
                return new("accepted", stage, reader.EOF, root, null, null);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                root ??= ObserveRoot(document?.DocumentElement);
                return Failure(error, stage, reader.EOF, root);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Creation/disposal failures provide no reliable live reader/DOM evidence.
            return Failure(error, readerCreated ? "dispose-reader" : stage, null, null);
        }
    }

    private static Root? ObserveRoot(XmlElement? element) => element is null ? null
        : new(element.Name, element.LocalName, element.Prefix, element.NamespaceURI);

    private static Observation Failure(Exception error, string stage, bool? eof, Root? root)
    {
        string? policy = Policy(error);
        string classification = stage == "dispose-reader" || policy == "reentrant-operation" ? "harness-error"
            : policy is not null ? "policy-excluded"
            : error is XmlException ? "rejected" : "harness-error";
        var xml = error as XmlException;
        return new(classification, stage, eof, root, policy,
            new(Bound(error.GetType().FullName ?? error.GetType().Name), Bound(error.Message),
                xml is { LineNumber: > 0 } ? xml.LineNumber : null,
                xml is { LinePosition: > 0 } ? xml.LinePosition : null));
    }

    private static string? Policy(Exception error)
    {
        if (error is ParserFailure failure)
        {
            string? reason = failure.Code switch
            {
                ParserErrorCode.ExternalResource => "external-resource-policy",
                ParserErrorCode.DocumentLimit or ParserErrorCode.EntityLimit or
                ParserErrorCode.EntityNestingLimit or ParserErrorCode.LocationLimit or
                ParserErrorCode.ContentModelNestingLimit or ParserErrorCode.ElementNestingLimit or
                ParserErrorCode.ValueChunkCapacity => "resource-limit-policy",
                ParserErrorCode.UnsupportedEncoding or ParserErrorCode.UnsupportedDtdProfile or
                ParserErrorCode.UnsupportedXml11Profile or ParserErrorCode.DtdProhibited => "unsupported-profile-policy",
                ParserErrorCode.ReentrantOperation => "reentrant-operation",
                _ => null
            };
            if (reason is not null) return reason;
        }
        if (error is XmlException xml && Selection.PolicyReason(xml) is { } policy) return policy;
        if (error is NotSupportedException) return "unsupported-profile-policy";
        return error.InnerException is { } inner ? Policy(inner) : null;
    }

    private static string Bound(string value) => value.Length <= MessageLimit ? value : value[..MessageLimit];
}
