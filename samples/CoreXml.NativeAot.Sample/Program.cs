using System.Buffers;
using CoreXml;
using CoreXml.Serialization;

namespace CoreXml.NativeAot.Sample;

[XmlPolymorphic]
[XmlDerivedType(typeof(BookItem), "book")]
[XmlDerivedType(typeof(DeviceItem), "device")]
public abstract class CatalogItem
{
    [XmlAttribute("sku")]
    public string Sku { get; set; } = string.Empty;
}

public sealed class BookItem : CatalogItem
{
    [XmlElement("title")]
    public string Title { get; set; } = string.Empty;
}

public sealed class DeviceItem : CatalogItem
{
    [XmlElement("watts")]
    public int Watts { get; set; }
}

[XmlRoot("catalog", Namespace = "urn:corexml:samples:aot")]
public sealed class CatalogEnvelope
{
    [XmlElement("item", Namespace = "urn:corexml:samples:aot", IsUnwrapped = true)]
    public List<CatalogItem> Items { get; set; } = [];

    [XmlArray("ratings", Namespace = "urn:corexml:samples:aot")]
    public List<int?> Ratings { get; set; } = [];
}

[XmlSerializable(typeof(CatalogEnvelope))]
public sealed partial class CatalogContext : XmlSerializerContext;

public static class Program
{
    private static readonly CatalogContext s_catalogContext = new(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });
    private static readonly byte[] s_badgeElem = "badge"u8.ToArray();
    private static readonly byte[] s_skuElem = "sku"u8.ToArray();

    public static int Main()
    {
        var catalog = new CatalogEnvelope
        {
            Items =
            [
                new BookItem { Sku = "BK-001", Title = "Streaming XML" },
                new DeviceItem { Sku = "DV-007", Watts = 65 },
            ],
            Ratings = [5, null, 4],
        };

        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(catalog, s_catalogContext);
        CatalogEnvelope? roundTrip = XmlSerializer.Deserialize<CatalogEnvelope>(utf8, s_catalogContext);
        if (roundTrip is null
            || roundTrip.Items.Count != 2
            || roundTrip.Items[0] is not BookItem book
            || !string.Equals(book.Title, "Streaming XML", StringComparison.Ordinal)
            || roundTrip.Ratings.Count != 3
            || roundTrip.Ratings[1] is not null)
        {
            throw new InvalidOperationException("NativeAOT source-generated round-trip failed.");
        }

        // Direct allocation-free UTF-8 token write & read:
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8XmlWriter(buffer))
        {
            writer.StartElementUtf8(s_badgeElem);
            writer.StartElementUtf8(s_skuElem);
            writer.TextUtf8("BK-001"u8);
            writer.EndElement();
            writer.EndElement();
            writer.Complete();
        }

        var reader = new Utf8XmlReader(buffer.WrittenSpan);
        bool sawSku = false;
        while (reader.Read())
        {
            if (reader.TokenType == XmlTokenType.StartElement && reader.LocalNameEquals("sku"u8))
            {
                sawSku = reader.Read() && reader.TokenType == XmlTokenType.Text && reader.ValueTextEquals("BK-001"u8);
            }
        }

        if (!sawSku)
        {
            throw new InvalidOperationException("Direct UTF-8 token round-trip failed.");
        }

        Console.WriteLine($"PASS CoreXml.NativeAot.Sample ({utf8.Length} UTF-8 bytes)");
        return 0;
    }
}
