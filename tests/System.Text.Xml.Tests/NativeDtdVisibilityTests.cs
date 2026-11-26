using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Experimental.Reader;
using System.Xml;
using Xunit;
using Xunit.Abstractions;

namespace SystemTextXml.Tests;

/// <summary>
/// Bounded #7 evidence, not a backend proposal or standards-pass counter.
/// Originals inspected in /var/tmp/stx-p3-corpuszip01/original.zip, SHA256
/// f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb.
/// Only bounded, authenticated corpus bytes and the independent hand-authored control are admitted.
/// Legacy readers have no character quotas: fixed nonrecursive inputs and event caps do
/// NOT establish bounded work inside Read(), general resource safety or adoption readiness.
/// </summary>
public sealed class NativeDtdVisibilityTests(ITestOutputHelper output)
{
    // Archived member paths, original lengths and SHA256; no original content is vendored.
    private static readonly (string Id, string Path, int Length, string Sha)[] Originals =
    [
        ("rmt-ns10-012", "xmlconf/eduni/namespaces/1.0/012.xml", 472,
            "4dede8c9498eadf6d39dbec5f1afa489d5ef6df95b9a1bdc4d453bb99344671b"),
        ("rmt-ns10-043", "xmlconf/eduni/namespaces/1.0/043.xml", 119,
            "8adddafc4435c4303a3e0a6b823cc6aeffa9f6e1a4983a228f0a94ffb0734bc7"),
        ("rmt-ns10-044", "xmlconf/eduni/namespaces/1.0/044.xml", 131,
            "47555bc24bcb1b73f0c01d060614b4d994296ef9d225860ab8261748a7511ed2")
    ];

    // XML 1.0 Fifth Edition §3.3.3:
    // https://www.w3.org/TR/2008/REC-xml-20081126/#AVNormalize
    // Non-CDATA values collapse spaces BEFORE namespace binding. Thus 012 violates
    // Namespaces 1.0 Third Edition §6.3, NSC: Attributes Unique:
    // https://www.w3.org/TR/2009/REC-xml-names-20091208/#uniqAttrs
    // 043/044 violate §7 Conformance of Documents (entity and notation names must
    // be NCNames), even though the declarations are unused. 044's catalog/comment
    // says "entity"; its actual declaration is a NOTATION, not an entity reference.
    // https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance
    [CorpusFact]
    public void Original_negative_visibility_is_not_a_standards_pass()
    {
        string root = Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT")!;
        Assert.True(Path.IsPathFullyQualified(root), "Corpus root must be absolute.");
        foreach (var original in Originals)
            CheckOriginal(root, original.Id, original.Path, original.Length, original.Sha);
    }

    private void CheckOriginal(string root, string id, string path, int length, string sha)
    {
        Assert.StartsWith("xmlconf/", path);
        string localPath = Path.GetFullPath(Path.Combine(root, path["xmlconf/".Length..]));
        using var file = File.OpenRead(localPath);
        Assert.Equal((long)length, file.Length);
        byte[] bytes = new byte[length];
        file.ReadExactly(bytes);
        Assert.Equal(-1, file.ReadByte());
        Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        string literal = new UTF8Encoding(false, true).GetString(bytes);
        output.WriteLine($"{id}; original={path}; length={length}; sha256={sha}; normative=reject");
        foreach (string route in Routes)
        {
            var result = Observe(literal, route);
            if (route == "production" && id == "rmt-ns10-012")
            {
                Assert.False(result.Accepted);
                AssertDuplicateFailure(result);
                var byteResult = Observe(literal, route, bytes: true);
                Assert.False(byteResult.Accepted);
                AssertDuplicateFailure(byteResult);
                output.WriteLine("production: rejected normalized duplicate (bounded guard; TextReader and Stream)");
            }
            else if (route is "production" or "secure")
            {
                // Deliberate known-production-mismatch witness, NEVER a standards pass.
                Assert.True(result.Accepted, "Known native observation changed; adjudicate, do not relabel as a pass.");
                output.WriteLine($"{route}: KNOWN PRODUCTION MISMATCH (accepted normative negative)");
            }
            if (route == "candidate")
            {
                Assert.False(result.Accepted);
                Assert.Equal(id == "rmt-ns10-012"
                    ? ParserErrorCode.MalformedDocument
                    : ParserErrorCode.MalformedSubset, result.FailureCode);
            }
            // Legacy outcome is measured, not guessed from its Normalization switch.
            output.WriteLine($"{route}: accepted={result.Accepted}; declarations exposed as structured events={result.Declarations}");
            Assert.Equal(0, result.Declarations);
            if (id == "rmt-ns10-012" && result.Accepted)
            {
                if (route is "production" or "secure") Assert.Equal("urn:xyzzy", result.Attributes["foo/@xmlns:b"]);
                Assert.Equal("1", result.Attributes["bar/@a:attr"]);
                Assert.Equal("2", result.Attributes["bar/@b:attr"]);
            }
        }
    }

    // Independently valid XML+Namespaces control: ordinary CDATA and NMTOKENS
    // attributes isolate normalization from namespace binding. No external subset or fetch:
    // an unused notation's PUBLIC identifier is metadata, not a resource request.
    private const string Control = "<!DOCTYPE r [<!ELEMENT r EMPTY>"
        + "<!ATTLIST r c CDATA #IMPLIED t NMTOKENS #IMPLIED>"
        + "<!ENTITY unused 'ok'><!NOTATION note PUBLIC 'local-note'>]>"
        + "<r c=' a  b ' t=' a  b '/>";

    [Fact]
    public void Valid_control_distinguishes_value_normalization_from_declaration_visibility()
    {
        foreach (string route in Routes)
        {
            var result = Observe(Control, route);
            Assert.True(result.Accepted);
            Assert.Equal(" a  b ", result.Attributes["r/@c"]);
            if (route == "candidate")
            {
                // Independent XML §3.3.3 expectation, not learned from this execution.
                Assert.Equal("a b", result.Attributes["r/@t"]);
                output.WriteLine("candidate: normative typed-control expectation=[a b]");
            }
            else
            {
                // Native per-route normalization has not been established from pinned
                // source here. Record it separately; neither alternative is an oracle.
                output.WriteLine($"{route}: OBSERVATION ONLY typed-control NMTOKENS=[{result.Attributes["r/@t"]}]; normative XML value=[a b]; no native-value assertion");
            }
            Assert.Equal(0, result.Declarations);
        }
        using var input = new StringReader(Control);
        using var candidate = new CandidateXmlReader(input, allowDtd: true, documentLimit: 2048, entityLimit: 128);
        while (candidate.Read()) { }
        var dtd = Assert.IsType<DtdModel>(candidate.Dtd);
        Assert.Equal(DtdAttributeType.CData, dtd.Attributes[("r", "c")].Type);
        Assert.Equal(DtdAttributeType.NmTokens, dtd.Attributes[("r", "t")].Type);
        Assert.True(dtd.Entities.ContainsKey(("unused", false)));
        Assert.True(dtd.Notations.ContainsKey("note"));
        // Candidate-only internal model, NOT a native XmlReader event or public API.
    }

    private static readonly string[] Routes = ["production", "secure", "legacy-normalized", "legacy-raw", "candidate"];
    private sealed record Observation(bool Accepted, int Declarations, Dictionary<string, string> Attributes,
        ParserErrorCode? FailureCode = null, XmlException? XmlFailure = null);

    private static void AssertDuplicateFailure(Observation result)
    {
        var failure = Assert.IsType<XmlException>(result.XmlFailure);
        Assert.StartsWith("Duplicate expanded XML attribute name.", failure.Message);
        Assert.True(failure.LineNumber > 0);
        Assert.True(failure.LinePosition > 0);
    }

    private Observation Observe(string literal, string route, bool bytes = false)
    {
        Assert.InRange(literal.Length, 1, 1024);
        using var input = new StringReader(literal);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(literal));
        var options = new XmlSerializerOptions
        {
            AllowDtd = true, MaxCharactersInDocument = 2048,
            MaxCharactersFromEntities = 128, MaxDepth = 8
        };
        using XmlReader reader = route switch
        {
            "production" => bytes ? options.CreateReader(stream) : options.CreateReader(input), // Production's resolver rejects external access.
            "secure" => XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse, XmlResolver = null,
                MaxCharactersInDocument = 2048, MaxCharactersFromEntities = 128
            }),
            "legacy-normalized" or "legacy-raw" => new XmlTextReader(input)
            {
                DtdProcessing = DtdProcessing.Parse, XmlResolver = null,
                Normalization = route == "legacy-normalized",
                EntityHandling = EntityHandling.ExpandCharEntities
            },
            "candidate" => new CandidateXmlReader(input, allowDtd: true,
                documentLimit: 2048, entityLimit: 128, elementDepthLimit: 8),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
        var attributes = new Dictionary<string, string>();
        int events = 0, declarations = 0;
        try
        {
            while (reader.Read())
            {
                Assert.InRange(++events, 1, 128);
                Assert.InRange(reader.Depth, 0, 8);
                Assert.InRange(reader.Value.Length, 0, 1024);
                output.WriteLine($"{route}: {reader.NodeType} name={reader.Name} valueLength={reader.Value.Length}");
                // DTD event visibility, opaque subset bytes and structured declarations
                // are distinct observations. Do not parse or search the raw subset.
                if (reader.NodeType == XmlNodeType.DocumentType)
                    output.WriteLine($"{route}: DTD event exposed; raw DocumentType.Value=[{reader.Value}]; NOT structured declarations");
                if (reader.NodeType is XmlNodeType.Entity or XmlNodeType.Notation)
                {
                    declarations++;
                    output.WriteLine($"{route}: structured declaration event={reader.NodeType}; name={reader.Name}");
                }
                if (reader.NodeType != XmlNodeType.Element) continue;
                string element = reader.Name;
                Assert.InRange(reader.AttributeCount, 0, 8);
                for (int i = 0; i < reader.AttributeCount; i++)
                {
                    reader.MoveToAttribute(i);
                    attributes.Add(element + "/@" + reader.Name, reader.Value);
                    // Nonvalidating native APIs do not expose a declared DTD attribute
                    // type here. Logging the schema slot distinguishes it from ValueType
                    // (which is merely System.String, not CDATA versus NMTOKENS).
                    Assert.Null(reader.SchemaInfo?.SchemaType);
                    Assert.Equal(typeof(string), reader.ValueType);
                    output.WriteLine($"{route}: @{reader.Name}=[{reader.Value}]; namespace=[{reader.NamespaceURI}]; lookup=[{reader.LookupNamespace(reader.LocalName)}]; schemaType=null; ValueType=String");
                }
                reader.MoveToElement();
            }
            output.WriteLine($"{route}: structured declaration events={declarations}");
            return new(true, declarations, attributes);
        }
        catch (ParserFailure failure) when (route == "candidate")
        {
            output.WriteLine($"candidate rejection: {failure.Code}: {failure.Message}");
            throwIfControl();
            return new(false, declarations, attributes, failure.Code);
        }
        catch (XmlException failure) when (route != "candidate")
        {
            output.WriteLine($"{route} native rejection: {failure.Message}");
            throwIfControl();
            return new(false, declarations, attributes, XmlFailure: failure);
        }

        void throwIfControl() => Assert.NotEqual(Control, literal);
    }
}
