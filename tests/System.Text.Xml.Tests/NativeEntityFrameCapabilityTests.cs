using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Xunit;
using Xunit.Abstractions;

namespace SystemTextXml.Tests;

/// <summary>
/// Finite #7 capability experiment, NOT a production parser or input-facing API.
/// Only the authenticated original and these two trusted literals reach the legacy reader.
/// Attributes (including attribute entity events), external resources, encodings and general
/// quota enforcement are NOT evaluated. XmlTextReader lacks XmlReaderSettings character quotas:
/// event/depth/resolve caps bound this fixed experiment, not work inside a native Read call.
/// </summary>
public sealed class NativeEntityFrameCapabilityTests(ITestOutputHelper output)
{
    // Fresh SHA256 from /var/tmp/stx-p3-corpuszip01/original.zip,
    // member xmlconf/xmltest/not-wf/sa/074.xml (79 original bytes, no normalization).
    private const string OriginalSha = "71c02ff05652c206803bc2d2051fae75210bcfb5921dc6be448ef32c77051c5f";
    private const string Balanced = "<!DOCTYPE doc [<!ENTITY e '<leaf>ok</leaf>'>]><doc>&e;</doc>";
    private const string Nested = "<!DOCTYPE doc [<!ENTITY inner '<leaf>ok</leaf>'><!ENTITY outer '&inner;'>]><doc>&outer;</doc>";

    [Fact]
    public void Trusted_literal_controls_require_native_entity_events_and_balanced_content()
    {
        CheckControl(Balanced, 1);
        CheckControl(Nested, 2);
    }

    [CorpusFact]
    public void Original_not_wf_sa_074_must_be_rejected_by_native_or_explicit_frame_guard()
    {
        // Positive controls are mandatory even when running only the corpus test.
        CheckControl(Balanced, 1);
        CheckControl(Nested, 2);
        string root = Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT")!;
        Assert.True(Path.IsPathFullyQualified(root), "Corpus root must be absolute.");
        string path = Path.GetFullPath(Path.Combine(root, "xmltest/not-wf/sa/074.xml"));
        using var file = File.OpenRead(path);
        Assert.Equal(79L, file.Length);
        byte[] bytes = new byte[79];
        file.ReadExactly(bytes);
        Assert.Equal(-1, file.ReadByte());
        Assert.Equal(OriginalSha, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        string original = new UTF8Encoding(false, true).GetString(bytes);
        output.WriteLine($"original={path}; bytes=79; sha256={OriginalSha}; normative=reject (XML 1.0 4.3.2 replacement-text nesting)");

        // The normal secure native route may expose a known acceptance discrepancy.
        // Do not bless that observation as the normative oracle or hide its stage.
        var normal = Observe(original, explicitFrames: false);
        var framed = Observe(original, explicitFrames: true);
        output.WriteLine($"normal native secure route: {normal.Stage}; explicit native events: {framed.Stage}");
        Assert.True(framed.Stage is "native XmlException" or "explicit frame guard",
            "Normative negative accepted: neither native API nor frame guard rejected crossing.");
    }

    private void CheckControl(string literal, int expectedResolves)
    {
        var normal = Observe(literal, explicitFrames: false);
        var framed = Observe(literal, explicitFrames: true);
        Assert.Equal("accepted EOF", normal.Stage);
        Assert.Equal("accepted EOF", framed.Stage);
        // Independent literal oracle, not merely agreement between two readers.
        string[] expected = ["+doc", "+leaf", "=ok", "-leaf", "-doc"];
        Assert.Equal(expected, normal.Content);
        Assert.Equal(expected, framed.Content);
        Assert.Equal(expectedResolves, framed.Resolves);
        Assert.Equal(expectedResolves, framed.EndEntities);
        output.WriteLine($"trusted control resolves={expectedResolves}: normal and explicit accepted; literal content and frame counts matched");
    }

    private sealed class FrameCrossingException : Exception { }
    private sealed record Observation(string Stage, string[] Content, int Resolves, int EndEntities);

    // Private and called ONLY with authenticated bytes or the two constants above.
    private Observation Observe(string trusted, bool explicitFrames)
    {
        Assert.InRange(trusted.Length, 1, 1024);
        using var input = new StringReader(trusted);
        using XmlReader reader = explicitFrames
            ? new XmlTextReader(input)
            {
                DtdProcessing = DtdProcessing.Parse,
                EntityHandling = EntityHandling.ExpandCharEntities,
                XmlResolver = null
            }
            : XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse,
                XmlResolver = null,
                MaxCharactersInDocument = 1024,
                MaxCharactersFromEntities = 256
            });
        var frames = new Stack<int>();
        var content = new List<string>();
        int events = 0, depth = 0, resolves = 0, ends = 0;
        string stage = "accepted EOF";
        try
        {
            while (reader.Read())
            {
                // Budget failures are assertion failures, NEVER qualifying syntax rejection.
                Assert.InRange(++events, 1, 128);
                Assert.InRange(reader.Depth, 0, 16);
                output.WriteLine($"{(explicitFrames ? "frames" : "normal")}: {reader.NodeType} name={reader.Name} depth={reader.Depth} value={reader.Value}");
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        Assert.Equal(0, reader.AttributeCount); // attributes are out of scope
                        content.Add("+" + reader.Name);
                        if (reader.IsEmptyElement) content.Add("-" + reader.Name);
                        else Assert.InRange(++depth, 1, 8);
                        break;
                    case XmlNodeType.EndElement:
                        if (frames.Count > 0 && depth <= frames.Peek())
                            throw new FrameCrossingException();
                        content.Add("-" + reader.Name);
                        Assert.InRange(--depth, 0, 8);
                        break;
                    case XmlNodeType.Text:
                        content.Add("=" + reader.Value);
                        break;
                    case XmlNodeType.EntityReference:
                        Assert.True(explicitFrames);
                        Assert.InRange(++resolves, 1, 8);
                        Assert.InRange(frames.Count + 1, 1, 4);
                        frames.Push(depth);
                        reader.ResolveEntity();
                        break;
                    case XmlNodeType.EndEntity:
                        Assert.NotEmpty(frames);
                        if (depth != frames.Pop()) throw new FrameCrossingException();
                        ends++;
                        break;
                }
            }
            Assert.Empty(frames);
            Assert.Equal(0, depth);
        }
        catch (XmlException ex)
        {
            stage = "native XmlException";
            output.WriteLine($"native rejection: {ex.Message}");
        }
        catch (FrameCrossingException)
        {
            stage = "explicit frame guard";
        }
        return new(stage, content.ToArray(), resolves, ends);
    }
}
