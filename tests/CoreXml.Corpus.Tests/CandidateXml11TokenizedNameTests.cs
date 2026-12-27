using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal.Reader;
using XmlConformance;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class CandidateXml11TokenizedNameTests
{
    [CorpusFact, Category("Corpus")]
    public void Original_IBM_inputs_have_actual_event_values_and_all_eight_profile_outcomes()
    {
        string root = CorpusRepository.CorpusRoot;
        Path.IsPathFullyQualified(root).ShouldBeTrue();
        foreach (var pin in new[]
        {
            (Path: "P05/ibm05v04.xml", Length: 7794, Hash: "0efa3cc24399d320a8bf8ab6009c77c9d0be6275ddaeea98bc1323e357899397", Name: "LegalName"),
            (Path: "P07/ibm07v01.xml", Length: 3009, Hash: "d21b8c29aec85dae2b18b74e977b5cc5d54d3f80e34319c751ee35a8d97471b8", Name: "NMtokenName")
        })
        {
            byte[] data = File.ReadAllBytes(Path.Combine(root, "ibm/xml-1.1/valid", pin.Path));
            data.Length.ShouldBe(pin.Length);
            Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant().ShouldBe(pin.Hash);
            foreach (bool attributes in new[] { false, true })
            foreach (bool models in new[] { false, true })
            foreach (bool entities in new[] { false, true })
                EditionMatrix.EvaluateDecoded(data, "valid",
                    xml11: true, simpleAttributes: attributes, contentModels: models, textEntities: entities).Status.ShouldBe(attributes ? "pass" : "policy-excluded");
            foreach (bool bytes in new[] { false, true })
            foreach (int buffer in new[] { 1, 7 })
            {
                using var reader = bytes
                    ? new Utf16ConformanceXmlReader(new MemoryStream(data), xml11: true, xml11ElementDeclarations: true,
                        xml11SimpleAttributes: true, bufferSize: buffer, historicalExperimentalSemantics: true)
                    : new Utf16ConformanceXmlReader(new StringReader(Encoding.UTF8.GetString(data)), xml11: true,
                        xml11ElementDeclarations: true, xml11SimpleAttributes: true, bufferSize: buffer, historicalExperimentalSemantics: true);
                while (reader.Read() && reader.NodeType != CoreXmlNodeType.Element) { }
                reader.Name.ShouldBe(pin.Name);
                if (string.Equals(pin.Name, "LegalName", StringComparison.Ordinal))
                {
                    // The apparent attr assignments are TEXT after '>', not attributes on LegalName0 etc.
                    reader.AttributeCount.ShouldBe(0);
                    var text = new StringBuilder();
                    while (reader.Read())
                        if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                            text.Append(reader.Value);
                    text.ToString().ShouldContain("attr0=\":\" attr00=\":\"",Shouldly.Case.Sensitive);
                    text.ToString().ShouldContain("attr47=\"nullnullnull\u2040\"",Shouldly.Case.Sensitive);
                }
                else
                {
                    string[] values = [":", "\u00c0", "\u00c1", "\u02fe", "\u00c0", "\u00c1", "\u02fe", "\u02ff",
                        "\u0370", "\u0371", "\u037c", "\u037d", "\u037f", "\u0380", "\u1ffe", "\u1fff",
                        "\u200c", "\u200d", "\u2070", "\u2071", "\u218e", "\u218f", "\u2c00", "\u2c01",
                        "\u2fee", "\u2fef", "\u3001", "\u3002", "\ud7fe", "\ud7ff", "\uf900", "\uf901",
                        "_", ".", "0", "\u00b7", "\u00c0", "\u037c"];
                    reader.AttributeCount.ShouldBe(values.Length);
                    for (int i = 0; i < values.Length; i++)
                    {
                        reader.MoveToAttribute("thistoken" + i).ShouldBeTrue();
                        reader.Value.ShouldBe(values[i]);
                        reader.IsDefault.ShouldBeFalse();
                        reader.MoveToElement().ShouldBeTrue();
                    }
                    while (reader.Read()) { }
                }
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            }
        }
    }

    [Test]
    public void Tokenized_marker_tracks_only_simple_attributes_in_all_eight_profiles()
    {
        var method = typeof(EditionMatrix).GetMethod("DecodedPolicy", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (bool attributes in new[] { false, true })
        foreach (bool models in new[] { false, true })
        foreach (bool entities in new[] { false, true })
        {
            var policy = method.Invoke(null,
                ["decoded-xml11", attributes, models, entities, false]).ShouldBeOfType<Dictionary<string, object>>();
            policy.ContainsKey("Xml11TokenizedNames").ShouldBe(attributes);
            if (attributes) policy["Xml11TokenizedNames"].ShouldBe(true);
        }
    }
}
