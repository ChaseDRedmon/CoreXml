using System.Globalization;
using System.Text.Xml.Serialization;
using Xunit;
using NativeXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using NativeXmlElement = System.Xml.Serialization.XmlElementAttribute;
using NativeXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace SystemTextXml.Integration.Tests;

public enum InvoiceStatus
{
    Draft = 0,
    Submitted = 1,
    Approved = 2,
    Settled = 3,
}

[XmlRoot("Invoice", Namespace = "urn:stx:integration:v1")]
public sealed class InvoiceDocument
{
    [XmlAttribute("id")]
    public string Id { get; set; } = string.Empty;

    [XmlAttribute("version")]
    public int Version { get; set; }

    [XmlElement("CorrelationId", Namespace = "urn:stx:integration:v1")]
    public Guid CorrelationId { get; set; }

    [XmlElement("Status", Namespace = "urn:stx:integration:v1")]
    public InvoiceStatus Status { get; set; }

    [XmlElement("IssuedAt", Namespace = "urn:stx:integration:v1")]
    public DateTimeOffset IssuedAt { get; set; }

    [XmlElement("DueDate", Namespace = "urn:stx:integration:v1")]
    public DateOnly DueDate { get; set; }

    [XmlElement("CutoffTime", Namespace = "urn:stx:integration:v1")]
    public TimeOnly CutoffTime { get; set; }

    [XmlElement("ProcessingWindow", Namespace = "urn:stx:integration:v1")]
    public TimeSpan ProcessingWindow { get; set; }

    [XmlElement("CustomerName", Namespace = "urn:stx:integration:v1")]
    public string CustomerName { get; set; } = string.Empty;

    [XmlElement("Notes", Namespace = "urn:stx:integration:v1")]
    public string? Notes { get; set; }

    [XmlElement("DiscountRate", Namespace = "urn:stx:integration:v1")]
    public decimal? DiscountRate { get; set; }

    [XmlElement("TotalAmount", Namespace = "urn:stx:integration:v1")]
    public decimal TotalAmount { get; set; }

    [XmlElement("Expedited", Namespace = "urn:stx:integration:v1")]
    public bool Expedited { get; set; }

    [XmlElement("Checksum", Namespace = "urn:stx:integration:v1")]
    public byte[] Checksum { get; set; } = [];

    [XmlElement("BillingAddress", Namespace = "urn:stx:integration:v1")]
    public InvoiceAddress BillingAddress { get; set; } = new();

    [XmlElement("Lines", Namespace = "urn:stx:integration:v1")]
    public List<InvoiceLine> Lines { get; set; } = [];

    [XmlElement("Tags", Namespace = "urn:stx:integration:v1")]
    public string[] Tags { get; set; } = [];

    [XmlElement("Metadata", Namespace = "urn:stx:integration:v1")]
    public Dictionary<string, string> Metadata { get; set; } = new(StringComparer.Ordinal);
}

public sealed class InvoiceAddress
{
    [XmlElement("Street", Namespace = "urn:stx:integration:v1")]
    public string Street { get; set; } = string.Empty;

    [XmlElement("City", Namespace = "urn:stx:integration:v1")]
    public string City { get; set; } = string.Empty;

    [XmlElement("CountryCode", Namespace = "urn:stx:integration:v1")]
    public string CountryCode { get; set; } = string.Empty;
}

public sealed class InvoiceLine
{
    [XmlAttribute("lineNo")]
    public int LineNumber { get; set; }

    [XmlElement("Sku", Namespace = "urn:stx:integration:v1")]
    public string Sku { get; set; } = string.Empty;

    [XmlElement("Description", Namespace = "urn:stx:integration:v1")]
    public string Description { get; set; } = string.Empty;

    [XmlElement("Quantity", Namespace = "urn:stx:integration:v1")]
    public int Quantity { get; set; }

    [XmlElement("UnitPrice", Namespace = "urn:stx:integration:v1")]
    public decimal UnitPrice { get; set; }

    [XmlElement("TaxExempt", Namespace = "urn:stx:integration:v1")]
    public bool TaxExempt { get; set; }
}

/// <summary>
/// Dual-attributed contract shared with native <see cref="System.Xml.Serialization.XmlSerializer"/>
/// for strict bidirectional wire interoperability verification.
/// </summary>
[XmlRoot("InteropOrder", Namespace = "urn:stx:interop:v1")]
[NativeXmlRoot("InteropOrder", Namespace = "urn:stx:interop:v1")]
public sealed class InteropOrderDto
{
    [XmlAttribute("id")]
    [NativeXmlAttribute("id")]
    public string Id { get; set; } = string.Empty;

    [XmlElement("Customer", Namespace = "urn:stx:interop:v1")]
    [NativeXmlElement("Customer", Namespace = "urn:stx:interop:v1")]
    public string Customer { get; set; } = string.Empty;

    [XmlElement("Total", Namespace = "urn:stx:interop:v1")]
    [NativeXmlElement("Total", Namespace = "urn:stx:interop:v1")]
    public decimal Total { get; set; }

    [XmlElement("Active", Namespace = "urn:stx:interop:v1")]
    [NativeXmlElement("Active", Namespace = "urn:stx:interop:v1")]
    public bool Active { get; set; }

    [XmlElement("Priority", Namespace = "urn:stx:interop:v1")]
    [NativeXmlElement("Priority", Namespace = "urn:stx:interop:v1")]
    public int Priority { get; set; }
}

[XmlSerializable(typeof(InvoiceDocument))]
[XmlSerializable(typeof(InvoiceAddress))]
[XmlSerializable(typeof(InvoiceLine))]
[XmlSerializable(typeof(InteropOrderDto))]
public sealed partial class IntegrationXmlContext : XmlSerializerContext;

internal static class IntegrationFixtures
{
    public static InvoiceDocument CreateInvoice(int lineCount)
    {
        var lines = new List<InvoiceLine>(lineCount);
        decimal total = 0m;
        for (int i = 0; i < lineCount; i++)
        {
            int qty = (i % 7) + 1;
            decimal unitPrice = 12.50m + ((i % 19) * 1.25m);
            total += qty * unitPrice;
            lines.Add(new InvoiceLine
            {
                LineNumber = i + 1,
                Sku = string.Create(CultureInfo.InvariantCulture, $"SKU-{i + 1:D6}"),
                Description = i % 3 == 0
                    ? string.Create(CultureInfo.InvariantCulture, $"Widget & Co <{i + 1}> \"Café\" 日本語")
                    : string.Create(CultureInfo.InvariantCulture, $"Standard component #{i + 1}"),
                Quantity = qty,
                UnitPrice = unitPrice,
                TaxExempt = (i & 1) == 0,
            });
        }

        return new InvoiceDocument
        {
            Id = string.Create(CultureInfo.InvariantCulture, $"INV-{lineCount:D6}"),
            Version = 1,
            CorrelationId = Guid.Parse("7f4c9a12-3b2e-4f91-9e12-55a4b8c3d019"),
            Status = InvoiceStatus.Submitted,
            IssuedAt = new DateTimeOffset(2026, 12, 9, 14, 30, 15, TimeSpan.Zero),
            DueDate = new DateOnly(2027, 1, 15),
            CutoffTime = new TimeOnly(17, 45, 0),
            ProcessingWindow = TimeSpan.FromHours(36),
            CustomerName = "Acme & Sons <Global> \"HQ\" 🚀",
            Notes = "Handle with care: a < b && c > d; ]]> safe!",
            DiscountRate = 0.075m,
            TotalAmount = total,
            Expedited = true,
            Checksum = [0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x23, 0x45, 0x67],
            BillingAddress = new InvoiceAddress
            {
                Street = "420 Main St, Suite #9 & Annex",
                City = "Zürich",
                CountryCode = "CH",
            },
            Lines = lines,
            Tags = ["priority", "xml-1.0", "round-trip"],
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["origin"] = "integration-suite",
                ["region"] = "eu-central",
                ["escaped"] = "x<y&z>w",
            },
        };
    }

    public static void AssertInvoiceEqual(InvoiceDocument expected, InvoiceDocument? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.CorrelationId, actual.CorrelationId);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.IssuedAt, actual.IssuedAt);
        Assert.Equal(expected.DueDate, actual.DueDate);
        Assert.Equal(expected.CutoffTime, actual.CutoffTime);
        Assert.Equal(expected.ProcessingWindow, actual.ProcessingWindow);
        Assert.Equal(expected.CustomerName, actual.CustomerName);
        Assert.Equal(expected.Notes, actual.Notes);
        Assert.Equal(expected.DiscountRate, actual.DiscountRate);
        Assert.Equal(expected.TotalAmount, actual.TotalAmount);
        Assert.Equal(expected.Expedited, actual.Expedited);
        Assert.Equal(expected.Checksum, actual.Checksum);

        Assert.NotNull(actual.BillingAddress);
        Assert.Equal(expected.BillingAddress.Street, actual.BillingAddress.Street);
        Assert.Equal(expected.BillingAddress.City, actual.BillingAddress.City);
        Assert.Equal(expected.BillingAddress.CountryCode, actual.BillingAddress.CountryCode);

        Assert.Equal(expected.Tags, actual.Tags);
        Assert.Equal(expected.Metadata.Count, actual.Metadata.Count);
        foreach (KeyValuePair<string, string> kv in expected.Metadata)
        {
            Assert.True(actual.Metadata.TryGetValue(kv.Key, out string? actualValue));
            Assert.Equal(kv.Value, actualValue);
        }

        Assert.Equal(expected.Lines.Count, actual.Lines.Count);
        for (int i = 0; i < expected.Lines.Count; i++)
        {
            InvoiceLine el = expected.Lines[i];
            InvoiceLine al = actual.Lines[i];
            Assert.Equal(el.LineNumber, al.LineNumber);
            Assert.Equal(el.Sku, al.Sku);
            Assert.Equal(el.Description, al.Description);
            Assert.Equal(el.Quantity, al.Quantity);
            Assert.Equal(el.UnitPrice, al.UnitPrice);
            Assert.Equal(el.TaxExempt, al.TaxExempt);
        }
    }
}
