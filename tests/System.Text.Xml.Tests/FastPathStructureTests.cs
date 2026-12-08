using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Issue #353: the one-pass fast path must decline malformed document structure instead of silently accepting it.
// Every declined case below is a document the reflection path rejects with XmlProcessingException; every control
// case keeps the fast path active and returns the correct value, including whitespace after the root element.
public class StructureModel
{
    [XmlElement("A")] public int A { get; set; }
}

[XmlSerializable(typeof(StructureModel))]
public partial class StructureContext : XmlSerializerContext;

public class TextStructureModel
{
    [XmlText] public string Text { get; set; } = string.Empty;
}

[XmlSerializable(typeof(TextStructureModel))]
public partial class TextStructureContext : XmlSerializerContext;

public class InnerLeaf
{
    [XmlElement("V")] public int V { get; set; }
}

public class OuterModel
{
    [XmlElement("Inner")] public InnerLeaf? Inner { get; set; }
}

[XmlSerializable(typeof(OuterModel))]
public partial class OuterContext : XmlSerializerContext;

public class CollModel
{
    [XmlElement("Items")] public List<InnerLeaf>? Items { get; set; }
}

[XmlSerializable(typeof(CollModel))]
public partial class CollContext : XmlSerializerContext;

public sealed class FastPathStructureTests
{
    private static readonly StructureContext Structure = new();
    private static readonly TextStructureContext Text = new();
    private static readonly OuterContext Outer = new();
    private static readonly CollContext Coll = new();
    private static readonly XmlSerializerOptions Options = new();

    [Fact]
    public void MismatchedCloseTag_Declined()
    {
        // The member's closer names a different element; reflection reports "End element does not match its start element".
        var xml = Encoding.UTF8.GetBytes("<StructureModel><A>1</WRONG></OTHER>");
        Assert.False(Structure.TryDeserialize(typeof(StructureModel), xml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<StructureModel>(new MemoryStream(xml), Options));
    }

    [Fact]
    public void TrailingElementAfterRoot_Declined()
    {
        // A second root-level element; reflection reports "Multiple document elements".
        var xml = Encoding.UTF8.GetBytes("<StructureModel><A>1</A></StructureModel><Extra/>");
        Assert.False(Structure.TryDeserialize(typeof(StructureModel), xml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<StructureModel>(new MemoryStream(xml), Options));
    }

    [Fact]
    public void MissingRootClose_TextModel_Declined()
    {
        // A text-only model has no element loop; the incomplete document must still be declined.
        var xml = Encoding.UTF8.GetBytes("<TextStructureModel>abc");
        Assert.False(Text.TryDeserialize(typeof(TextStructureModel), xml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<TextStructureModel>(new MemoryStream(xml), Options));
    }

    [Fact]
    public void NestedMismatchedClose_Declined()
    {
        var xml = Encoding.UTF8.GetBytes("<OuterModel><Inner><V>1</V></WRONG></OuterModel>");
        Assert.False(Outer.TryDeserialize(typeof(OuterModel), xml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<OuterModel>(new MemoryStream(xml), Options));
    }

    [Fact]
    public void CollectionItemMismatch_Declined()
    {
        var xml = Encoding.UTF8.GetBytes("<CollModel><Items><Item><V>1</V></X></Item></Items></CollModel>");
        Assert.False(Coll.TryDeserialize(typeof(CollModel), xml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<CollModel>(new MemoryStream(xml), Options));
    }

    [Fact]
    public void MissingCollectionClose_Declined()
    {
        // The item completes but the wrapper and root never close; EOF without them must decline.
        var xml = Encoding.UTF8.GetBytes("<CollModel><Items><Item><V>1</V></Item>");
        Assert.False(Coll.TryDeserialize(typeof(CollModel), xml, out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<CollModel>(new MemoryStream(xml), Options));
    }

    [Fact]
    public void TrailingWhitespaceAfterRoot_StillFastPath()
    {
        // Whitespace-only content after the root is legal (the reflection oracle accepts it), so the fast path must too.
        var xml = Encoding.UTF8.GetBytes("<StructureModel><A>1</A></StructureModel>  \n\t ");
        object? value;
        Assert.True(Structure.TryDeserialize(typeof(StructureModel), xml, out value));
        Assert.Equal(1, ((StructureModel)value!).A);
    }

    [Fact]
    public void ValidNestedDocument_StillFastPath()
    {
        var xml = Encoding.UTF8.GetBytes("<OuterModel><Inner><V>7</V></Inner></OuterModel>");
        object? value;
        Assert.True(Outer.TryDeserialize(typeof(OuterModel), xml, out value));
        Assert.Equal(7, ((OuterModel)value!).Inner!.V);
    }

    [Fact]
    public void ValidCollectionDocument_StillFastPath()
    {
        var xml = Encoding.UTF8.GetBytes("<CollModel><Items><Item><V>1</V></Item><Item><V>2</V></Item></Items></CollModel>");
        object? value;
        Assert.True(Coll.TryDeserialize(typeof(CollModel), xml, out value));
        var items = ((CollModel)value!).Items!;
        Assert.Equal(2, items.Count);
        Assert.Equal(1, items[0].V);
        Assert.Equal(2, items[1].V);
    }

    [Fact]
    public void ClosingTagTrailingWhitespace_StillFastPath()
    {
        // XML end tags allow legal whitespace between the name and '>' (S?); every closer shape stays fast-path.
        object? value;
        Assert.True(Structure.TryDeserialize(typeof(StructureModel), Encoding.UTF8.GetBytes("<StructureModel><A>1</A  ></StructureModel  >"), out value));
        Assert.Equal(1, ((StructureModel)value!).A);
        Assert.True(Text.TryDeserialize(typeof(TextStructureModel), Encoding.UTF8.GetBytes("<TextStructureModel>hi</TextStructureModel\t>"), out value));
        Assert.Equal("hi", ((TextStructureModel)value!).Text);
        Assert.True(Outer.TryDeserialize(typeof(OuterModel), Encoding.UTF8.GetBytes("<OuterModel><Inner ><V>7</V ></Inner\t></OuterModel >"), out value));
        Assert.Equal(7, ((OuterModel)value!).Inner!.V);
        Assert.True(Coll.TryDeserialize(typeof(CollModel), Encoding.UTF8.GetBytes("<CollModel><Items><Item ><V>1</V ></Item\t></Items \n></CollModel  >"), out value));
        var items = ((CollModel)value!).Items!;
        Assert.Single(items);
        Assert.Equal(1, items[0].V);
    }

    [Fact]
    public void EmptyCloseTagName_Declined()
    {
        // '</>' names no element; matching rejects empty names so the read declines instead of treating it as a scope end.
        var xml = Encoding.UTF8.GetBytes("<StructureModel><A>1</></OTHER>");
        Assert.False(Structure.TryDeserialize(typeof(StructureModel), xml, out _));
    }

    [Fact]
    public void ValidTextDocuments_StillFastPath()
    {
        object? value;
        Assert.True(Text.TryDeserialize(typeof(TextStructureModel), Encoding.UTF8.GetBytes("<TextStructureModel>hi</TextStructureModel>"), out value));
        Assert.Equal("hi", ((TextStructureModel)value!).Text);
        // Empty content keeps the acceptance the fast path has always had: the closing tag is consumed and validated.
        Assert.True(Text.TryDeserialize(typeof(TextStructureModel), Encoding.UTF8.GetBytes("<TextStructureModel></TextStructureModel>"), out value));
        Assert.Equal(string.Empty, ((TextStructureModel)value!).Text);
    }
}
