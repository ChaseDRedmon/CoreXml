using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public class FastPathEmptyBodyShape
{
    public string[] Arr { get; set; } = Array.Empty<string>();
    public List<string> Items { get; set; } = new();
    public FastPathEmptyBodyNested? N { get; set; }
}

public class FastPathEmptyBodyNested
{
    [XmlAttribute("A")] public string A { get; set; } = "x";
}

[XmlSerializable(typeof(FastPathEmptyBodyShape))]
public partial class FastPathEmptyBodyContext : XmlSerializerContext;

// Empty collection bodies, empty attribute-only nested models, and populated graphs must be
// byte-identical to the reflection writer in both compact and indented modes: the generated
// one-pass write path rewrites an open tag as self-closing whenever its body stays empty
// (the writer's empty-element spelling), matching '<Arr />' and '<N A="x" />'.
public sealed class FastPathEmptyBodyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EmptyBodies_MatchReflection(bool writeIndented)
    {
        var shape = new FastPathEmptyBodyShape();
        byte[] fast = S.SerializeToUtf8Bytes(shape, new FastPathEmptyBodyContext(new XmlSerializerOptions { WriteIndented = writeIndented }));
        byte[] reflection = S.SerializeToUtf8Bytes(shape, new XmlSerializerOptions { WriteIndented = writeIndented });
        Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Populated_MatchReflection(bool writeIndented)
    {
        var shape = new FastPathEmptyBodyShape
        {
            Arr = new[] { "a", "b" },
            Items = new List<string> { "x" },
            N = new FastPathEmptyBodyNested(),
        };
        byte[] fast = S.SerializeToUtf8Bytes(shape, new FastPathEmptyBodyContext(new XmlSerializerOptions { WriteIndented = writeIndented }));
        byte[] reflection = S.SerializeToUtf8Bytes(shape, new XmlSerializerOptions { WriteIndented = writeIndented });
        Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast));
    }
}