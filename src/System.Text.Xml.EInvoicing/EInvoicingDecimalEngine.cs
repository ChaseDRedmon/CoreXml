using System.Globalization;
using System.Text.Xml.Dom;

namespace System.Text.Xml.EInvoicing;

internal static class EInvoicingDecimalEngine
{
    private const NumberStyles DecimalStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    internal static bool TryParseExactDecimal(string? text, out decimal value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = 0m;
            return false;
        }

        string trimmed = text.Trim();
        // Reject scientific notation, grouping separators, and currency suffixes.
        if (trimmed.IndexOfAny(['e', 'E', ',', '_']) >= 0)
        {
            value = 0m;
            return false;
        }

        if (!decimal.TryParse(trimmed, DecimalStyles, CultureInfo.InvariantCulture, out value))
            return false;

        // Guard against silent System.Decimal rounding on >28 significant digits below decimal.MaxValue.
        return trimmed.Length <= 28 || HasExactDecimalPrecision(trimmed);
    }

    private static bool HasExactDecimalPrecision(string trimmed)
    {
        int start = trimmed[0] is '+' or '-' ? 1 : 0;
        int dot = trimmed.IndexOf('.', StringComparison.Ordinal);
        int firstNonZero = -1;
        int lastNonZero = -1;
        int lastNonZeroFracPos = 0;
        int digits = 0;
        for (int i = start; i < trimmed.Length; i++)
        {
            if (i == dot) continue;
            char c = trimmed[i];
            if (c != '0')
            {
                if (firstNonZero < 0) firstNonZero = digits;
                lastNonZero = digits;
                if (dot >= 0 && i > dot)
                    lastNonZeroFracPos = i - dot;
            }
            digits++;
        }

        if (firstNonZero < 0) return true;
        return lastNonZeroFracPos <= 28 && (lastNonZero - firstNonZero + 1) <= 28;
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

    internal static bool IsValidIsoDate(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length != 10)
            return false;

        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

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
