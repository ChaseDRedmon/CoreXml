using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;

namespace XmlConformance;

// Supplementary transport observations, never syntax verdicts or historical acceptance.
internal static class OptionalEncodingProbe
{
    private static readonly FrozenDictionary<string, (string Encoding, string Hash)> Originals = new Dictionary<string, (string Encoding, string Hash)>(StringComparer.Ordinal)
    {
        ["pr-xml-euc-jp"] = ("euc-jp", "7b5b7cc9ce672e901c08daa9eadd5e4ff59191980c91f1db6acabab72b6dc655"),
        ["pr-xml-iso-2022-jp"] = ("iso-2022-jp", "34b947550cf03967736493469e1c7a4ef9ae286fccbc73e1df564069198069ab"),
        ["pr-xml-shift_jis"] = ("shift_jis", "96aa401656333ed6d7d6a3439b9e456ccc57c1f7722d53065eae5fe0fc6b7dee"),
        ["weekly-euc-jp"] = ("euc-jp", "44080d84744259ba1410b23b9cd70e83e02f6251a1ca37682e2a40c41d546537"),
        ["weekly-iso-2022-jp"] = ("iso-2022-jp", "834e76f4f57ff2d3c77ad69284091551e3fbf64f869e994652dfed7cebddac45"),
        ["weekly-shift_jis"] = ("Shift_JIS", "f16cf8b16b8fe53705964a06bd82ca4cc8d8612890f0f3e6fd7040be8d3bbb19")
    }.ToFrozenDictionary(StringComparer.Ordinal);

    internal static bool Supports(string id) => Originals.ContainsKey(id);
    internal sealed record Observation(string Id, string ArchiveMember, string InputSha256,
        string ExpectedEncName, bool ExpectedObservation, bool? ReadReturned, string? ExceptionType,
        string? ErrorCode, string? Diagnostic, string ReadState, string NodeType);

    internal static List<Observation> Run(string manifest, string root, IReadOnlyList<XElement> cases,
        HashSet<string> selected, MatrixSnapshot snapshot, MatrixArchiveVerification archive)
    {
        // Authenticate all selected inputs and catalog bytes before any candidate Read.
        var inputs = new List<(string Id, byte[] Bytes, string Member)>();
        foreach (string id in selected.OrderBy(id => id, StringComparer.Ordinal))
        {
            var test = cases.Single(t => string.Equals((string?)t.Attribute("ID"), id, StringComparison.Ordinal));
            var expected = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ID"] = id, ["TYPE"] = "error", ["URI"] = id + ".xml",
                ["ENTITIES"] = "parameter", ["SECTIONS"] = "4.3.3 [4,84]",
                ["RECOMMENDATION"] = "XML1.0", ["NAMESPACE"] = "yes"
            };
            if (test.Attributes().Count() != expected.Count || expected.Any(a => !string.Equals((string?)test.Attribute(a.Key), a.Value, StringComparison.Ordinal)))
                throw new InvalidDataException("Optional encoding catalog attributes differ: " + id);
            Uri basis = new(manifest);
            foreach (var ancestor in test.AncestorsAndSelf().Reverse())
                if (ancestor.Attribute(XNamespace.Xml + "base") is { } value)
                { basis = new Uri(basis, value.Value); snapshot.Check(basis); }
            Uri uri = new(basis, id + ".xml");
            string relative = Path.GetRelativePath(root, snapshot.Check(uri)).Replace(Path.DirectorySeparatorChar, '/');
            string member = "xmlconf/" + relative;
            if (!string.Equals(member, "xmlconf/japanese/" + id + ".xml", StringComparison.Ordinal))
                throw new InvalidDataException("Optional encoding member path differs: " + id);
            byte[] bytes = snapshot.Read(uri);
            string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(hash, Originals[id].Hash, StringComparison.Ordinal))
                throw new InvalidDataException("Optional encoding original hash differs: " + id);
            inputs.Add((id, bytes, member));
        }
        archive.Verify(root, snapshot);
        var observations = new List<Observation>();
        foreach (var (id, bytes, member) in inputs)
        {
            using var stream = new MemoryStream(bytes, false);
            using var parser = new StandardXmlReader(stream, historicalExperimentalSemantics: true, allowDtd: false,
                documentLimit: 16 * 1024 * 1024, entityLimit: 1024 * 1024,
                elementDepthLimit: 64, entityDepthLimit: 64, bufferSize: 4096, contentModelDepthLimit: 64);
            bool? returned = null;
            Exception? failure = null;
            try { returned = parser.Read(); }
            catch (Exception e) when (e is XmlProcessingException or XmlException or IOException or InvalidOperationException or NotSupportedException) { failure = e; }
            string encName = Originals[id].Encoding;
            bool expected = failure is ParserFailure { Code: ParserErrorCode.UnsupportedEncoding }
                && failure.Message.Contains("Unsupported XML encoding name: " + encName, StringComparison.Ordinal)
                && parser.ReadState == CoreXmlReadState.Error && parser.NodeType == CoreXmlNodeType.None;
            string? diagnostic = failure?.Message;
            if (diagnostic?.Length > 2048) diagnostic = diagnostic[..2048];
            observations.Add(new(id, member, Originals[id].Hash, encName, expected, returned,
                failure?.GetType().FullName, (failure as ParserFailure)?.Code.ToString(), diagnostic,
                parser.ReadState.ToString(), parser.NodeType.ToString()));
        }
        return observations;
    }
}
