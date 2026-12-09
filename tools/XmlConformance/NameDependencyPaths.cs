using System.Text;
using System.Text.Json.Serialization;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using XmlTools.Shared;
using XmlTools.Shared.HistoricalNativeReader;

namespace XmlConformance;

// Observation only: the caller authenticates the finite 313-input selection before calling.
// No tree nodes, input bytes, rewritten XML, or case/report-derived expectations are retained.
internal static class NameDependencyPaths
{
    private const int FileLimit = 1024 * 1024;
    private const int MessageLimit = 1024;

    internal sealed record Report(Observation ProductionReader, Observation DomViaProductionReader,
        Observation DomViaCandidateReader)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Observation? LinqViaProductionReader { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Observation? LinqViaCandidateReader { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Observation? ProductionTextReader { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Report? NativeControls { get; init; }
    }
    internal sealed record Root(string? Name, string LocalName, string? Prefix, string NamespaceUri);
    internal sealed record Error(string Type, string Message, int? Line, int? Column);
    // accepted requires completed processing AND EOF. A tree-route rejection is a pipeline
    // rejection, not evidence that the tree loader alone rejected the input.
    internal sealed record Observation(string Classification, string Stage, bool? ReaderEOF,
        Root? Root, string? PolicyReason, Error? Exception);

    internal static Report Observe(byte[] original, bool linqPaths = false, bool textReader = false, bool publicDefault = false)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Length > FileLimit)
            throw new ArgumentOutOfRangeException(nameof(original), "Input exceeds 1 MiB.");
        // The caller must not mutate the authenticated byte array during these synchronous passes.
        return new(ObservePath(original, Tree.None, false, native: !publicDefault),
            ObservePath(original, Tree.Dom, false, native: !publicDefault), ObservePath(original, Tree.Dom, true))
        {
            LinqViaProductionReader = linqPaths ? ObservePath(original, Tree.Linq, false, native: !publicDefault) : null,
            LinqViaCandidateReader = linqPaths ? ObservePath(original, Tree.Linq, true) : null,
            ProductionTextReader = textReader ? ObservePath(original, Tree.None, false, true, !publicDefault) : null,
            NativeControls = publicDefault ? Observe(original, linqPaths, textReader) : null
        };
    }

    private enum Tree { None, Dom, Linq }

    private static Observation ObservePath(byte[] original, Tree tree, bool candidate, bool textReader = false, bool native = true)
    {
        string stage = textReader ? "decode-original-utf8" : "create-reader";
        bool readerCreated = false;
        try
        {
            // The authenticated finite inventory is BOM-free UTF-8 with no XML declaration.
            // Decode strictly without transport heuristics, stripping, or stream encoding credit.
            using var text = textReader ? new StringReader(new UTF8Encoding(false, true).GetString(original)) : null;
            stage = "create-reader";
            using var input = textReader ? null : new MemoryStream(original, writable: false);
            var options = candidate ? null : new XmlSerializerOptions
            {
                AllowDtd = true, MaxDepth = 128, MaxCharactersInDocument = FileLimit,
                MaxCharactersFromEntities = FileLimit
            };
            using CoreXmlReader reader = candidate
                ? new CandidateXmlReader(input!, historicalExperimentalSemantics: true, allowDtd: true, documentLimit: FileLimit,
                    entityLimit: FileLimit, elementDepthLimit: 128, entityDepthLimit: 32)
                : native
                    ? text is not null ? HistoricalNativeReaderFactory.CreateReader(text, options!) : HistoricalNativeReaderFactory.CreateReader(input!, options!)
                    : text is not null ? options!.CreateReader(text) : options!.CreateReader(input!);
            readerCreated = true;
            // Core exposes no entity-nesting setting. Its character/depth limits and
            // rejecting resolver remain in force; CandidateXmlReader never resolves externally.
            Root? root = null;
            XmlDocument? document = null;
            try
            {
                stage = tree == Tree.None ? "read-production-reader" : "read-to-document-element";
                if (tree != Tree.None)
                {
                    // Never offer a DocumentType to a tree loader: an internal-subset reparse
                    // would not inherit the source reader's expansion budget.
                    if (reader.MoveToContent() != CoreXmlNodeType.Element || reader.Depth != 0)
                        return new("harness-error", stage, reader.EOF, null, null, null);
                    stage = tree == Tree.Linq ? "load-root-subtree-linq-pipeline" : "load-root-subtree-dom-pipeline";
                    if (tree == Tree.Dom) document = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
                    using (var subtree = reader.ReadSubtree())
                    {
                        // Framework loaders consume the actual Core subtree; its using owns disposal.
                        var frameworkReader = new CoreXmlFrameworkReader(subtree);
                        if (tree == Tree.Linq)
                        {
                            var loaded = XDocument.Load(frameworkReader, LoadOptions.PreserveWhitespace);
                            // XName retains expanded names, not lexical QNames or prefixes.
                            if (loaded.Root is { } element)
                                root = new(null, element.Name.LocalName, null, element.Name.NamespaceName);
                        }
                        else
                        {
                            document!.Load(frameworkReader);
                            root = ObserveRoot(document.DocumentElement);
                        }
                        if (!subtree.EOF || root is null)
                            return new("harness-error", stage, reader.EOF, root, null, null);
                    }
                    stage = "read-after-root-subtree";
                    while (reader.Read())
                        if (reader.NodeType == CoreXmlNodeType.Element)
                            return new("harness-error", stage, reader.EOF, root, null, null);
                }
                else
                {
                    while (reader.Read())
                        if (root is null && reader.NodeType == CoreXmlNodeType.Element && reader.Depth == 0)
                            root = new(reader.Name, reader.LocalName, reader.Prefix, reader.NamespaceURI);
                }
                // Tree subtree completion and source-document EOF are separate requirements.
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
        string classification = string.Equals(stage, "dispose-reader", StringComparison.Ordinal) || string.Equals(policy, "reentrant-operation", StringComparison.Ordinal) ? "harness-error"
            : policy is not null ? "policy-excluded"
            : error is XmlProcessingException or XmlException ? "rejected" : "harness-error";
        var location = Selection.XmlLocation(error);
        return new(classification, stage, eof, root, policy,
            new(Bound(error.GetType().FullName ?? error.GetType().Name), Bound(error.Message),
                location.Line is > 0 ? location.Line : null,
                location.Position is > 0 ? location.Position : null));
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
        if (Selection.PolicyReason(error) is { } policy) return policy;
        if (error is NotSupportedException) return "unsupported-profile-policy";
        return error.InnerException is { } inner ? Policy(inner) : null;
    }

    private static string Bound(string value) => value.Length <= MessageLimit ? value : value[..MessageLimit];
}
