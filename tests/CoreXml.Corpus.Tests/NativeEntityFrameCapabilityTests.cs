using System.Security.Cryptography;
using System.Text;
using System.Xml;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

/// <summary>
/// Finite #7 capability experiment, NOT a production parser or input-facing API.
/// Only the authenticated original and these two trusted literals reach the legacy reader.
/// Attributes (including attribute entity events), external resources, encodings and general
/// quota enforcement are NOT evaluated. XmlTextReader lacks XmlReaderSettings character quotas:
/// event/depth/resolve caps bound this fixed experiment, not work inside a native Read call.
/// </summary>
public sealed class NativeEntityFrameCapabilityTests
{
    // Fresh SHA256 from /var/tmp/stx-p3-corpuszip01/original.zip,
    // member xmlconf/xmltest/not-wf/sa/074.xml (79 original bytes, no normalization).
    private const string OriginalSha = "71c02ff05652c206803bc2d2051fae75210bcfb5921dc6be448ef32c77051c5f";
    private const string Balanced = "<!DOCTYPE doc [<!ENTITY e '<leaf>ok</leaf>'>]><doc>&e;</doc>";
    private const string Nested = "<!DOCTYPE doc [<!ENTITY inner '<leaf>ok</leaf>'><!ENTITY outer '&inner;'>]><doc>&outer;</doc>";

    [Test]
    public void Trusted_literal_controls_require_native_entity_events_and_balanced_content()
    {
        CheckControl(Balanced, 1);
        CheckControl(Nested, 2);
    }

    [CorpusFact, Category("Corpus")]
    public void Original_not_wf_sa_074_must_be_rejected_by_native_or_explicit_frame_guard()
    {
        // Positive controls are mandatory even when running only the corpus test.
        CheckControl(Balanced, 1);
        CheckControl(Nested, 2);
        string root = CorpusRepository.CorpusRoot;
        Path.IsPathFullyQualified(root).ShouldBeTrue("Corpus root must be absolute.");
        string path = Path.GetFullPath(Path.Combine(root, "xmltest/not-wf/sa/074.xml"));
        using var file = File.OpenRead(path);
        file.Length.ShouldBe(79L);
        byte[] bytes = new byte[79];
        file.ReadExactly(bytes);
        file.ReadByte().ShouldBe(-1);
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant().ShouldBe(OriginalSha);
        string original = new UTF8Encoding(false, true).GetString(bytes);
        global::NUnit.Framework.TestContext.Out.WriteLine($"original={path}; bytes=79; sha256={OriginalSha}; normative=reject (XML 1.0 4.3.2 replacement-text nesting)");

        // The normal secure native route may expose a known acceptance discrepancy.
        // Do not bless that observation as the normative oracle or hide its stage.
        var normal = Observe(original, explicitFrames: false);
        var framed = Observe(original, explicitFrames: true);
        global::NUnit.Framework.TestContext.Out.WriteLine($"normal native secure route: {normal.Stage}; explicit native events: {framed.Stage}");
        (framed.Stage is "native XmlException" or "explicit frame guard").ShouldBeTrue(            "Normative negative accepted: neither native API nor frame guard rejected crossing.");
    }

    private void CheckControl(string literal, int expectedResolves)
    {
        var normal = Observe(literal, explicitFrames: false);
        var framed = Observe(literal, explicitFrames: true);
        normal.Stage.ShouldBe("accepted EOF");
        framed.Stage.ShouldBe("accepted EOF");
        // Independent literal oracle, not merely agreement between two readers.
        string[] expected = ["+doc", "+leaf", "=ok", "-leaf", "-doc"];
        normal.Content.ShouldBe(expected);
        framed.Content.ShouldBe(expected);
        framed.Resolves.ShouldBe(expectedResolves);
        framed.EndEntities.ShouldBe(expectedResolves);
        global::NUnit.Framework.TestContext.Out.WriteLine($"trusted control resolves={expectedResolves}: normal and explicit accepted; literal content and frame counts matched");
    }

    private sealed class FrameCrossingException : Exception { }
    private sealed record Observation(string Stage, string[] Content, int Resolves, int EndEntities);

    // Private and called ONLY with authenticated bytes or the two constants above.
    private Observation Observe(string trusted, bool explicitFrames)
    {
        trusted.Length.ShouldBeInRange(1,1024);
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
                (++events).ShouldBeInRange(1,128);
                reader.Depth.ShouldBeInRange(0,16);
                global::NUnit.Framework.TestContext.Out.WriteLine($"{(explicitFrames ? "frames" : "normal")}: {reader.NodeType} name={reader.Name} depth={reader.Depth} value={reader.Value}");
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        reader.AttributeCount.ShouldBe(0); // attributes are out of scope
                        content.Add("+" + reader.Name);
                        if (reader.IsEmptyElement) content.Add("-" + reader.Name);
                        else (++depth).ShouldBeInRange(1,8);
                        break;
                    case XmlNodeType.EndElement:
                        if (frames.Count > 0 && depth <= frames.Peek())
                            throw new FrameCrossingException();
                        content.Add("-" + reader.Name);
                        (--depth).ShouldBeInRange(0,8);
                        break;
                    case XmlNodeType.Text:
                        content.Add("=" + reader.Value);
                        break;
                    case XmlNodeType.EntityReference:
                        explicitFrames.ShouldBeTrue();
                        (++resolves).ShouldBeInRange(1,8);
                        (frames.Count + 1).ShouldBeInRange(1,4);
                        frames.Push(depth);
                        reader.ResolveEntity();
                        break;
                    case XmlNodeType.EndEntity:
                        frames.ShouldNotBeEmpty();
                        if (depth != frames.Pop()) throw new FrameCrossingException();
                        ends++;
                        break;
                }
            }
            frames.ShouldBeEmpty();
            depth.ShouldBe(0);
        }
        catch (XmlException ex)
        {
            stage = "native XmlException";
            global::NUnit.Framework.TestContext.Out.WriteLine($"native rejection: {ex.Message}");
        }
        catch (FrameCrossingException)
        {
            stage = "explicit frame guard";
        }
        return new(stage, content.ToArray(), resolves, ends);
    }
}
