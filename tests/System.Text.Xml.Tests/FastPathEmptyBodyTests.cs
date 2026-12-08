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

public class FastPathTextChild
{
    [XmlText] public string Text { get; set; } = "";
}

public class FastPathTextHolder
{
    public FastPathTextChild? T { get; set; }
    public FastPathTextChild T2 { get; set; } = new();
    public List<FastPathTextChild> L { get; set; } = new();
}

[XmlSerializable(typeof(FastPathEmptyBodyShape))]
public partial class FastPathEmptyBodyContext : XmlSerializerContext;

[XmlSerializable(typeof(FastPathTextHolder))]
public partial class FastPathTextContext : XmlSerializerContext;

public class FastPathItemSpellings
{
    public string[] Items { get; set; } = Array.Empty<string>();
}

[XmlSerializable(typeof(FastPathItemSpellings))]
public partial class FastPathItemSpellingsContext : XmlSerializerContext;

public class FastPathEmptyReadModel
{
    public string? S { get; set; }
    public string[] Items { get; set; } = Array.Empty<string>();
}

[XmlSerializable(typeof(FastPathEmptyReadModel))]
public partial class FastPathEmptyReadContext : XmlSerializerContext;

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

    // A written text member commits the reflection writer to an explicit closing tag even for
    // "" (WriteString calls CloseStart unconditionally), so nested and item elements with a text
    // member must keep '</N>' spelling; null string text throws in reflection instead of
    // self-closing, which keeps the rule unambiguous.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EmptyText_MatchReflection(bool writeIndented)
    {
        var holder = new FastPathTextHolder { T = new FastPathTextChild(), L = { new FastPathTextChild() } };
        byte[] fast = S.SerializeToUtf8Bytes(holder, new FastPathTextContext(new XmlSerializerOptions { WriteIndented = writeIndented }));
        byte[] reflection = S.SerializeToUtf8Bytes(holder, new XmlSerializerOptions { WriteIndented = writeIndented });
        Assert.Equal(Encoding.UTF8.GetString(reflection), Encoding.UTF8.GetString(fast));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PopulatedText_MatchReflection(bool writeIndented)
    {
        var holder = new FastPathTextHolder { T = new FastPathTextChild { Text = "x" }, L = { new FastPathTextChild { Text = "y" } } };
        byte[] fast = S.SerializeToUtf8Bytes(holder, new FastPathTextContext(new XmlSerializerOptions { WriteIndented = writeIndented }));
        byte[] reflection = S.SerializeToUtf8Bytes(holder, new XmlSerializerOptions { WriteIndented = writeIndented });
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

// #392 regression facts for the stock-aligned empty-content spelling: the three string-item write
// spellings, the generated reader's self-closing acceptance (with its nil and duplicate controls).
public sealed class FastPathEmptyStringSpellTests
{
    private static readonly FastPathEmptyReadContext Ctx = new();
    private static byte[] Doc(string xml) => Encoding.UTF8.GetBytes(xml);

    [Fact]
    public void StringItems_Use_The_Three_StockSpellings()
    {
        var model = new FastPathItemSpellings { Items = ["x", "", null!] };
        string fast = Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(model, new FastPathItemSpellingsContext(new XmlSerializerOptions())));
        Assert.Contains("<Item>x</Item><Item /><Item></Item>", fast);
        // Non-null items match reflection byte-for-byte in both stock spellings.
        var parity = new FastPathItemSpellings { Items = ["x", ""] };
        Assert.Equal(
            S.SerializeToUtf8Bytes(parity, new XmlSerializerOptions()),
            S.SerializeToUtf8Bytes(parity, new FastPathItemSpellingsContext(new XmlSerializerOptions())));
    }

    [Fact]
    public void EmptyStrings_RoundTrip_ThroughTheGeneratedReader()
    {
        var model = new FastPathEmptyReadModel { S = "", Items = ["", "x"] };
        Assert.True(Ctx.TrySerialize(typeof(FastPathEmptyReadModel), model, out var bytes));
        string wire = Encoding.UTF8.GetString(bytes!);
        Assert.Contains("<S />", wire);
        Assert.Contains("<Item /><Item>x</Item>", wire);
        Assert.True(Ctx.TryDeserialize(typeof(FastPathEmptyReadModel), Doc(wire), out var read));
        var value = Assert.IsType<FastPathEmptyReadModel>(read);
        Assert.Equal("", value.S);
        Assert.Equal(["", "x"], value.Items);
    }

    [Fact]
    public void NilAndMixedSpellingDuplicates_KeepTheirContracts()
    {
        // xsi:nil still reads as null through the nil branch that precedes the self-close acceptance.
        Assert.True(Ctx.TryDeserialize(typeof(FastPathEmptyReadModel),
            Doc("<FastPathEmptyReadModel><S xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></FastPathEmptyReadModel>"),
            out var nil));
        Assert.Null(Assert.IsType<FastPathEmptyReadModel>(nil).S);
        // One member seen twice in either spelling order declines (#360 seen flag covers both shapes).
        Assert.False(Ctx.TryDeserialize(typeof(FastPathEmptyReadModel),
            Doc("<FastPathEmptyReadModel><S /><S>x</S></FastPathEmptyReadModel>"), out _));
        Assert.False(Ctx.TryDeserialize(typeof(FastPathEmptyReadModel),
            Doc("<FastPathEmptyReadModel><S>x</S><S /></FastPathEmptyReadModel>"), out _));
    }
}
