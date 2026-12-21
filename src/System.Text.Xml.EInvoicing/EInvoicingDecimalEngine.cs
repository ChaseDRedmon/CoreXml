using System.Globalization;
using System.Text.Xml.Dom;

namespace System.Text.Xml.EInvoicing;

internal static class EInvoicingDecimalEngine
{
    internal static bool TryParseExactDecimal(string? text, out decimal value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = 0m;
            return false;
        }

        return XmlScalar.TryParseExactDecimal(text.AsSpan().Trim(), out value);
    }

    internal static decimal RoundHalfToEven2(decimal value) =>
        Math.Round(value, 2, MidpointRounding.ToEven);

    internal static bool TryMultiplyAndRound(decimal a, decimal b, out decimal rounded)
    {
        try
        {
            rounded = RoundHalfToEven2(checked(a * b));
            return true;
        }
        catch (OverflowException)
        {
            rounded = 0m;
            return false;
        }
    }

    internal static bool TryComputeVat(decimal taxable, decimal percent, out decimal tax)
    {
        try
        {
            decimal product = checked(taxable * percent);
            tax = RoundHalfToEven2(product / 100m);
            return true;
        }
        catch (OverflowException)
        {
            tax = 0m;
            return false;
        }
    }

    internal static bool TryAdd(decimal a, decimal b, out decimal sum)
    {
        try
        {
            sum = checked(a + b);
            return true;
        }
        catch (OverflowException)
        {
            sum = 0m;
            return false;
        }
    }

    internal static bool TrySubtract(decimal a, decimal b, out decimal diff)
    {
        try
        {
            diff = checked(a - b);
            return true;
        }
        catch (OverflowException)
        {
            diff = 0m;
            return false;
        }
    }

    internal static string? GetSingleChildText(
        XmlElementView parent,
        string localName,
        string namespaceUri,
        string parentLocation,
        string duplicateRuleId,
        FindingCollector findings,
        out int count)
    {
        count = 0;
        string? value = null;
        foreach (XmlElementView child in parent.EnumerateElements(localName, namespaceUri))
        {
            count++;
            if (count == 1)
            {
                value = child.GetInnerText().Trim();
            }
            else
            {
                findings.Add(duplicateRuleId, EInvoicingSeverity.Error, $"{parentLocation}/{localName}", $"Duplicate '{localName}' element is not allowed.");
            }
        }

        return value;
    }

    internal static string? GetSingleChildText(
        XmlElementView parent,
        string localName,
        string namespaceUri,
        string rootPath,
        string containerName,
        int containerIndex,
        string duplicateRuleId,
        FindingCollector findings,
        out int count)
    {
        count = 0;
        string? value = null;
        foreach (XmlElementView child in parent.EnumerateElements(localName, namespaceUri))
        {
            count++;
            if (count == 1)
            {
                value = child.GetInnerText().Trim();
            }
            else
            {
                findings.Add(
                    duplicateRuleId,
                    EInvoicingSeverity.Error,
                    string.Create(CultureInfo.InvariantCulture, $"{rootPath}/{containerName}[{containerIndex}]/{localName}"),
                    $"Duplicate '{localName}' element is not allowed.");
            }
        }

        return value;
    }

    internal static XmlElementView? GetSingleChildElement(
        XmlElementView parent,
        string localName,
        string namespaceUri,
        string parentLocation,
        string duplicateRuleId,
        FindingCollector findings,
        out int count)
    {
        count = 0;
        XmlElementView? found = null;
        foreach (XmlElementView child in parent.EnumerateElements(localName, namespaceUri))
        {
            count++;
            if (count == 1)
            {
                found = child;
            }
            else
            {
                findings.Add(duplicateRuleId, EInvoicingSeverity.Error, $"{parentLocation}/{localName}", $"Duplicate '{localName}' element is not allowed.");
            }
        }

        return found;
    }

    internal static bool IsValidIsoDate(string? text) =>
        text is not null && XmlScalar.TryParseDateOnly(text.AsSpan(), out _);

    internal static bool IsValidCurrencyCode(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length != 3)
            return false;

        return char.IsAsciiLetterUpper(text[0]) && char.IsAsciiLetterUpper(text[1]) && char.IsAsciiLetterUpper(text[2]);
    }
}

internal sealed class FindingCollector
{
    private readonly List<EInvoicingFinding> _findings = [];
    private readonly int _maxFindings;
    private bool _truncated;

    internal FindingCollector(int maxFindings)
    {
        _maxFindings = maxFindings;
    }

    internal bool Truncated => _truncated;
    internal IReadOnlyList<EInvoicingFinding> Findings => _findings;

    internal void Add(string ruleId, EInvoicingSeverity severity, string location, string message)
    {
        if (_findings.Count >= _maxFindings)
        {
            _truncated = true;
            return;
        }

        _findings.Add(new EInvoicingFinding(ruleId, severity, location, message));
    }

    internal void MarkTruncated() => _truncated = true;

    internal void Add(EInvoicingFinding finding)
    {
        if (_findings.Count >= _maxFindings)
        {
            _truncated = true;
            return;
        }

        _findings.Add(finding);
    }
}
