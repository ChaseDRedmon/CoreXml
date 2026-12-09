using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using XmlConformance;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateXml11TokenizedNameTests
{
    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_IBM_inputs_have_actual_event_values_and_all_eight_profile_outcomes()
    {
        string root = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(root));
        foreach (var pin in new[]
        {
            (Path: "P05/ibm05v04.xml", Length: 7794, Hash: "0efa3cc24399d320a8bf8ab6009c77c9d0be6275ddaeea98bc1323e357899397", Name: "LegalName"),
            (Path: "P07/ibm07v01.xml", Length: 3009, Hash: "d21b8c29aec85dae2b18b74e977b5cc5d54d3f80e34319c751ee35a8d97471b8", Name: "NMtokenName")
        })
        {
            byte[] data = File.ReadAllBytes(Path.Combine(root, "ibm/xml-1.1/valid", pin.Path));
            Assert.Equal(pin.Length, data.Length);
            Assert.Equal(pin.Hash, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant());
            foreach (bool attributes in new[] { false, true })
            foreach (bool models in new[] { false, true })
            foreach (bool entities in new[] { false, true })
                Assert.Equal(attributes ? "pass" : "policy-excluded", EditionMatrix.EvaluateDecoded(data, "valid",
                    xml11: true, simpleAttributes: attributes, contentModels: models, textEntities: entities).Status);
            foreach (bool bytes in new[] { false, true })
            foreach (int buffer in new[] { 1, 7 })
            {
                using var reader = bytes
                    ? new CandidateXmlReader(new MemoryStream(data), xml11: true, xml11ElementDeclarations: true,
                        xml11SimpleAttributes: true, bufferSize: buffer, historicalExperimentalSemantics: true)
                    : new CandidateXmlReader(new StringReader(Encoding.UTF8.GetString(data)), xml11: true,
                        xml11ElementDeclarations: true, xml11SimpleAttributes: true, bufferSize: buffer, historicalExperimentalSemantics: true);
                while (reader.Read() && reader.NodeType != CoreXmlNodeType.Element) { }
                Assert.Equal(pin.Name, reader.Name);
                if (string.Equals(pin.Name, "LegalName", StringComparison.Ordinal))
                {
                    // The apparent attr assignments are TEXT after '>', not attributes on LegalName0 etc.
                    Assert.Equal(0, reader.AttributeCount);
                    var text = new StringBuilder();
                    while (reader.Read())
                        if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                            text.Append(reader.Value);
                    Assert.Contains("attr0=\":\" attr00=\":\"", text.ToString());
                    Assert.Contains("attr47=\"nullnullnull\u2040\"", text.ToString());
                }
                else
                {
                    string[] values = [":", "\u00c0", "\u00c1", "\u02fe", "\u00c0", "\u00c1", "\u02fe", "\u02ff",
                        "\u0370", "\u0371", "\u037c", "\u037d", "\u037f", "\u0380", "\u1ffe", "\u1fff",
                        "\u200c", "\u200d", "\u2070", "\u2071", "\u218e", "\u218f", "\u2c00", "\u2c01",
                        "\u2fee", "\u2fef", "\u3001", "\u3002", "\ud7fe", "\ud7ff", "\uf900", "\uf901",
                        "_", ".", "0", "\u00b7", "\u00c0", "\u037c"];
                    Assert.Equal(values.Length, reader.AttributeCount);
                    for (int i = 0; i < values.Length; i++)
                    {
                        Assert.True(reader.MoveToAttribute("thistoken" + i));
                        Assert.Equal(values[i], reader.Value);
                        Assert.False(reader.IsDefault);
                        Assert.True(reader.MoveToElement());
                    }
                    while (reader.Read()) { }
                }
                Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            }
        }
    }

    [Fact]
    public void Tokenized_marker_tracks_only_simple_attributes_in_all_eight_profiles()
    {
        var method = typeof(EditionMatrix).GetMethod("DecodedPolicy", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (bool attributes in new[] { false, true })
        foreach (bool models in new[] { false, true })
        foreach (bool entities in new[] { false, true })
        {
            var policy = Assert.IsType<Dictionary<string, object>>(method.Invoke(null,
                ["decoded-xml11", attributes, models, entities, false]));
            Assert.Equal(attributes, policy.ContainsKey("Xml11TokenizedNames"));
            if (attributes) Assert.Equal(true, policy["Xml11TokenizedNames"]);
        }
    }
}
