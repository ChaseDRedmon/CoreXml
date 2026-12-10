using System.Globalization;
using BclXml = System.Xml.Serialization;
using StxXml = System.Text.Xml.Serialization;

namespace System.Text.Xml.IntegrationBenchmarks;

/// <summary>Small flat RPC DTO (~200 B XML wire payload).</summary>
public sealed class E2eFlatDto
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Active { get; set; }
    public decimal Amount { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>Nested order DTO parameterized for 10, 256, 7,500 (~1.1 MiB), and 75,000 (~11 MiB) lines.</summary>
public sealed class E2eOrderDto
{
    public int OrderId { get; set; }
    public string Customer { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    public decimal Total { get; set; }
    public DateTime CreatedUtc { get; set; }

    [BclXml.XmlArrayItem("Line")]
    [StxXml.XmlArrayItem("Line")]
    public List<E2eOrderLineDto> Lines { get; set; } = [];
}

public sealed class E2eOrderLineDto
{
    public string Sku { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

[StxXml.XmlRoot("E2eSoapOrderDto", Namespace = "http://tempuri.org/")]
public sealed class E2eSoapOrderDto
{
    [StxXml.XmlElement("OrderId", Namespace = "http://tempuri.org/")]
    public int OrderId { get; set; }

    [StxXml.XmlElement("Customer", Namespace = "http://tempuri.org/")]
    public string Customer { get; set; } = string.Empty;

    [StxXml.XmlElement("Currency", Namespace = "http://tempuri.org/")]
    public string Currency { get; set; } = string.Empty;

    [StxXml.XmlElement("Total", Namespace = "http://tempuri.org/")]
    public decimal Total { get; set; }

    [StxXml.XmlElement("CreatedUtc", Namespace = "http://tempuri.org/")]
    public DateTime CreatedUtc { get; set; }

    [BclXml.XmlArrayItem("Line")]
    [StxXml.XmlElement("Lines", Namespace = "http://tempuri.org/")]
    [StxXml.XmlArrayItem("Line", Namespace = "http://tempuri.org/")]
    public List<E2eSoapOrderLineDto> Lines { get; set; } = [];
}

public sealed class E2eSoapOrderLineDto
{
    [StxXml.XmlElement("Sku", Namespace = "http://tempuri.org/")]
    public string Sku { get; set; } = string.Empty;

    [StxXml.XmlElement("Description", Namespace = "http://tempuri.org/")]
    public string Description { get; set; } = string.Empty;

    [StxXml.XmlElement("Quantity", Namespace = "http://tempuri.org/")]
    public int Quantity { get; set; }

    [StxXml.XmlElement("UnitPrice", Namespace = "http://tempuri.org/")]
    public decimal UnitPrice { get; set; }
}

[StxXml.XmlSerializable(typeof(E2eFlatDto))]
[StxXml.XmlSerializable(typeof(E2eOrderDto))]
[StxXml.XmlSerializable(typeof(E2eOrderLineDto))]
[StxXml.XmlSerializable(typeof(E2eSoapOrderDto))]
[StxXml.XmlSerializable(typeof(E2eSoapOrderLineDto))]
public partial class E2eXmlContext : StxXml.XmlSerializerContext
{
}

internal static class E2eFixtures
{
    // Sized so XML wire payload is ~1.0 MiB and ~10.0 MiB across both Native System.Xml and STX.
    internal const int ItemsFor1MiB = 7_500;
    internal const int ItemsFor10MiB = 75_000;

    internal static E2eFlatDto Flat { get; } = new()
    {
        Id = 42_001,
        Code = "RPC-2026-ALPHA",
        Name = "Widget <Standard> & Co",
        Active = true,
        Amount = 199.95m,
        CreatedUtc = new DateTime(2026, 6, 15, 12, 30, 45, DateTimeKind.Utc)
    };

    internal static E2eOrderDto Order10 { get; } = CreateOrder(10);
    internal static E2eOrderDto Order256 { get; } = CreateOrder(256);
    internal static E2eOrderDto Order1MiB { get; } = CreateOrder(ItemsFor1MiB);
    private static E2eOrderDto? s_order10MiB;
    internal static E2eOrderDto Order10MiB => s_order10MiB ??= CreateOrder(ItemsFor10MiB);

    internal static E2eOrderDto GetOrderByTag(string tag) => tag switch
    {
        "10" => Order10,
        "256" => Order256,
        "1mb" => Order1MiB,
        "10mb" => Order10MiB,
        _ => throw new ArgumentOutOfRangeException(nameof(tag), tag, "Unknown order size tag.")
    };

    internal static E2eOrderDto CreateOrder(int lineCount)
    {
        var lines = new List<E2eOrderLineDto>(lineCount);
        decimal total = 0m;
        for (int i = 0; i < lineCount; i++)
        {
            int qty = (i % 5) + 1;
            decimal price = 10.25m + (i % 100) * 0.50m;
            total += qty * price;
            lines.Add(new E2eOrderLineDto
            {
                Sku = string.Create(CultureInfo.InvariantCulture, $"SKU-{i:D6}"),
                Description = string.Create(CultureInfo.InvariantCulture, $"Line item #{i} component & assembly"),
                Quantity = qty,
                UnitPrice = price
            });
        }

        return new E2eOrderDto
        {
            OrderId = 900_000 + lineCount,
            Customer = "Contoso Industrial Supply",
            Currency = "USD",
            Total = total,
            CreatedUtc = new DateTime(2026, 6, 15, 12, 30, 45, DateTimeKind.Utc),
            Lines = lines
        };
    }

    internal static void AssertFlatEqual(E2eFlatDto expected, E2eFlatDto? actual, string label)
    {
        if (actual is null)
            throw new InvalidOperationException($"[{label}] Deserialized E2eFlatDto was null.");
        if (actual.Id != expected.Id
            || !string.Equals(actual.Code, expected.Code, StringComparison.Ordinal)
            || !string.Equals(actual.Name, expected.Name, StringComparison.Ordinal)
            || actual.Active != expected.Active
            || actual.Amount != expected.Amount
            || actual.CreatedUtc != expected.CreatedUtc)
        {
            throw new InvalidOperationException($"[{label}] E2eFlatDto mismatch: got Id={actual.Id}, Code='{actual.Code}', Name='{actual.Name}', Active={actual.Active}, Amount={actual.Amount}, CreatedUtc={actual.CreatedUtc:O}.");
        }
    }

    internal static E2eSoapOrderDto ToSoapOrder(E2eOrderDto order) => new()
    {
        OrderId = order.OrderId,
        Customer = order.Customer,
        Currency = order.Currency,
        Total = order.Total,
        CreatedUtc = order.CreatedUtc,
        Lines = order.Lines.Select(static l => new E2eSoapOrderLineDto
        {
            Sku = l.Sku,
            Description = l.Description,
            Quantity = l.Quantity,
            UnitPrice = l.UnitPrice
        }).ToList()
    };

    internal static void AssertSoapOrderEqual(E2eSoapOrderDto expected, E2eSoapOrderDto? actual, string label)
    {
        if (actual is null)
            throw new InvalidOperationException($"[{label}] Deserialized E2eSoapOrderDto was null.");
        if (actual.OrderId != expected.OrderId
            || !string.Equals(actual.Customer, expected.Customer, StringComparison.Ordinal)
            || !string.Equals(actual.Currency, expected.Currency, StringComparison.Ordinal)
            || actual.Total != expected.Total
            || actual.CreatedUtc != expected.CreatedUtc
            || actual.Lines.Count != expected.Lines.Count)
        {
            throw new InvalidOperationException($"[{label}] E2eSoapOrderDto mismatch: expected {expected.Lines.Count} lines, got {actual.Lines.Count}.");
        }
        for (int i = 0; i < expected.Lines.Count; i++)
        {
            E2eSoapOrderLineDto e = expected.Lines[i];
            E2eSoapOrderLineDto a = actual.Lines[i];
            if (!string.Equals(a.Sku, e.Sku, StringComparison.Ordinal)
                || !string.Equals(a.Description, e.Description, StringComparison.Ordinal)
                || a.Quantity != e.Quantity
                || a.UnitPrice != e.UnitPrice)
            {
                throw new InvalidOperationException($"[{label}] SoapLine[{i}] mismatch: expected '{e.Sku}', got '{a.Sku}'.");
            }
        }
    }

    internal static void AssertOrderEqual(E2eOrderDto expected, E2eOrderDto? actual, string label)
    {
        if (actual is null)
            throw new InvalidOperationException($"[{label}] Deserialized E2eOrderDto was null.");
        if (actual.OrderId != expected.OrderId
            || !string.Equals(actual.Customer, expected.Customer, StringComparison.Ordinal)
            || !string.Equals(actual.Currency, expected.Currency, StringComparison.Ordinal)
            || actual.Total != expected.Total
            || actual.CreatedUtc != expected.CreatedUtc
            || actual.Lines.Count != expected.Lines.Count)
        {
            throw new InvalidOperationException($"[{label}] E2eOrderDto header/count mismatch: expected {expected.Lines.Count} lines, got {actual.Lines.Count}.");
        }

        for (int i = 0; i < expected.Lines.Count; i++)
        {
            AssertLineEqual(expected.Lines[i], actual.Lines[i], i, label);
        }
    }

    private static void AssertLineEqual(E2eOrderLineDto expected, E2eOrderLineDto actual, int index, string label)
    {
        if (!string.Equals(actual.Sku, expected.Sku, StringComparison.Ordinal)
            || !string.Equals(actual.Description, expected.Description, StringComparison.Ordinal)
            || actual.Quantity != expected.Quantity
            || actual.UnitPrice != expected.UnitPrice)
        {
            throw new InvalidOperationException($"[{label}] Line[{index}] mismatch: expected '{expected.Sku}', got '{actual.Sku}'.");
        }
    }
}
