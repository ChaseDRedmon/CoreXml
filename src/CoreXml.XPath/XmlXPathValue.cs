using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using CoreXml.Internal;

namespace CoreXml.XPath;

/// <summary>Identifies the W3C XPath 1.0 value type of an <see cref="XmlXPathValue"/>.</summary>
public enum XmlXPathValueKind : byte
{
    /// <summary>An XPath 1.0 boolean value.</summary>
    Boolean = 1,

    /// <summary>An XPath 1.0 IEEE 754 double-precision floating-point number.</summary>
    Number = 2,

    /// <summary>An XPath 1.0 Unicode string.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches the normative W3C XPath 1.0 'string' data type.")]
    String = 3,

    /// <summary>An XPath 1.0 ordered, deduplicated node-set.</summary>
    NodeSet = 4,
}

/// <summary>Represents one of the four W3C XPath 1.0 value types (Boolean, Number, String, NodeSet).</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XmlXPathValue : IEquatable<XmlXPathValue>
{
    private readonly XmlXPathValueKind _kind;
    private readonly double _number;
    private readonly string? _string;
    private readonly IReadOnlyList<XmlXPathNode>? _nodeSet;

    private XmlXPathValue(XmlXPathValueKind kind, double number, string? str, IReadOnlyList<XmlXPathNode>? nodeSet)
    {
        _kind = kind;
        _number = number;
        _string = str;
        _nodeSet = nodeSet;
    }

    /// <summary>Gets the XPath 1.0 value kind.</summary>
    public XmlXPathValueKind Kind => _kind;

    /// <summary>Creates a boolean XPath value.</summary>
    public static XmlXPathValue FromBoolean(bool value) =>
        new(XmlXPathValueKind.Boolean, value ? 1.0 : 0.0, null, null);

    /// <summary>Creates a numeric XPath value.</summary>
    public static XmlXPathValue FromNumber(double value) =>
        new(XmlXPathValueKind.Number, value, null, null);

    /// <summary>Creates a string XPath value.</summary>
    public static XmlXPathValue FromString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(XmlXPathValueKind.String, 0.0, value, null);
    }

    /// <summary>Creates a node-set XPath value from an ordered, deduplicated node list.</summary>
    public static XmlXPathValue FromNodeSet(IReadOnlyList<XmlXPathNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return new(XmlXPathValueKind.NodeSet, 0.0, null, nodes);
    }

    /// <summary>Creates a singleton node-set XPath value.</summary>
    public static XmlXPathValue FromNode(XmlXPathNode node) =>
        new(XmlXPathValueKind.NodeSet, 0.0, null, [node]);

    /// <summary>Converts this value to a boolean according to W3C XPath 1.0 §4.3 (<c>boolean()</c>).</summary>
    public bool AsBoolean() => _kind switch
    {
        XmlXPathValueKind.Boolean => _number != 0.0,
        XmlXPathValueKind.Number => !double.IsNaN(_number) && _number != 0.0,
        XmlXPathValueKind.String => _string is { Length: > 0 },
        XmlXPathValueKind.NodeSet => _nodeSet is { Count: > 0 },
        _ => false,
    };

    /// <summary>Converts this value to an IEEE 754 double according to W3C XPath 1.0 §4.4 (<c>number()</c>).</summary>
    public double AsNumber() => _kind switch
    {
        XmlXPathValueKind.Number => _number,
        XmlXPathValueKind.Boolean => _number,
        XmlXPathValueKind.String => StringToNumber(_string ?? string.Empty),
        XmlXPathValueKind.NodeSet => StringToNumber(AsString()),
        _ => double.NaN,
    };

    /// <summary>Converts this value to a string according to W3C XPath 1.0 §4.2 (<c>string()</c>).</summary>
    public string AsString() => _kind switch
    {
        XmlXPathValueKind.String => _string ?? string.Empty,
        XmlXPathValueKind.Boolean => _number != 0.0 ? "true" : "false",
        XmlXPathValueKind.Number => NumberToString(_number),
        XmlXPathValueKind.NodeSet => _nodeSet is { Count: > 0 } ? _nodeSet[0].StringValue : string.Empty,
        _ => string.Empty,
    };

    /// <summary>Returns the node-set if <see cref="Kind"/> is <see cref="XmlXPathValueKind.NodeSet"/>; throws <see cref="XmlXPathException"/> otherwise.</summary>
    public IReadOnlyList<XmlXPathNode> AsNodeSet()
    {
        if (_kind != XmlXPathValueKind.NodeSet)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.InvalidType,
                "CXML_XPATH_EXPECTED_NODESET",
                string.Create(CultureInfo.InvariantCulture, $"Expected an XPath node-set value, but got {_kind}."));
        }
        return _nodeSet ?? Array.Empty<XmlXPathNode>();
    }

    internal static double StringToNumber(ReadOnlySpan<char> text)
    {
        // W3C XPath 1.0 §4.4: optional XML whitespace (0x20, 0x09, 0x0D, 0x0A), optional '-', digits / '.' digits (NO '+', NO exponent, NO Inf/NaN).
        text = TrimXmlWhitespace(text);
        if (text.IsEmpty)
            return double.NaN;

        int pos = 0;
        if (text[0] == '-')
        {
            pos = 1;
            if (pos >= text.Length)
                return double.NaN;
        }

        bool sawDigit = false;
        bool sawDot = false;
        for (int i = pos; i < text.Length; i++)
        {
            char c = text[i];
            if ((uint)(c - '0') <= 9)
            {
                sawDigit = true;
            }
            else if (c == '.' && !sawDot)
            {
                sawDot = true;
            }
            else
            {
                return double.NaN;
            }
        }

        if (!sawDigit)
            return double.NaN;

        return double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double result)
            ? result
            : double.NaN;
    }

    internal static string NumberToString(double value)
    {
        if (double.IsNaN(value))
            return "NaN";
        if (value == 0.0)
            return "0"; // Both +0.0 and -0.0 serialize as "0" per XPath 1.0 §4.2.
        if (double.IsPositiveInfinity(value))
            return "Infinity";
        if (double.IsNegativeInfinity(value))
            return "-Infinity";

        // XPath 1.0 §4.2 forbids scientific notation; format exact decimal without trailing zeros.
        double abs = Math.Abs(value);
        if (abs >= 1e-4 && abs < 1e15 && Math.Floor(value) == value)
            return ((long)value).ToString(CultureInfo.InvariantCulture);

        string s = value.ToString("R", CultureInfo.InvariantCulture);
        int expIdx = s.AsSpan().IndexOfAny('e', 'E');
        if (expIdx < 0)
            return s;

        // Expand exact round-trip scientific notation into fixed decimal representation without truncation.
        return FormatDecimalNoExponent(s, expIdx);
    }

    private static string FormatDecimalNoExponent(string roundTrip, int expIdx)
    {
        bool negative = roundTrip[0] == '-';
        int mantissaStart = negative ? 1 : 0;
        ReadOnlySpan<char> mantissa = roundTrip.AsSpan(mantissaStart, expIdx - mantissaStart);
        int exponent = int.Parse(roundTrip.AsSpan(expIdx + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

        int dotIdx = mantissa.IndexOf('.');
        StackBuffer32<char> digitsStorage = default;
        Span<char> digits = digitsStorage.AsSpan();
        int digitCount = 0;
        int intDigitsBeforeShift;
        if (dotIdx < 0)
        {
            mantissa.CopyTo(digits);
            digitCount = mantissa.Length;
            intDigitsBeforeShift = digitCount;
        }
        else
        {
            mantissa[..dotIdx].CopyTo(digits);
            digitCount = dotIdx;
            intDigitsBeforeShift = dotIdx;
            ReadOnlySpan<char> frac = mantissa[(dotIdx + 1)..];
            frac.CopyTo(digits[digitCount..]);
            digitCount += frac.Length;
        }

        // Strip trailing zeros from significant digits.
        while (digitCount > 1 && digits[digitCount - 1] == '0')
            digitCount--;

        int decimalPos = intDigitsBeforeShift + exponent;
        var sb = new System.Text.StringBuilder(Math.Max(digitCount + Math.Abs(exponent) + 4, 32));
        if (negative)
            sb.Append('-');

        if (decimalPos <= 0)
        {
            sb.Append("0.");
            sb.Append('0', -decimalPos);
            sb.Append(digits[..digitCount]);
        }
        else if (decimalPos >= digitCount)
        {
            sb.Append(digits[..digitCount]);
            sb.Append('0', decimalPos - digitCount);
        }
        else
        {
            sb.Append(digits[..decimalPos]);
            sb.Append('.');
            sb.Append(digits.Slice(decimalPos, digitCount - decimalPos));
        }

        return sb.ToString();
    }

    internal static ReadOnlySpan<char> TrimXmlWhitespace(ReadOnlySpan<char> s) => XmlWhitespace.Trim(s);

    internal static bool IsXmlWhitespace(char c) => XmlWhitespace.IsXmlWhitespace(c);

    /// <inheritdoc />
    public bool Equals(XmlXPathValue other)
    {
        if (_kind != other._kind)
            return false;

        switch (_kind)
        {
            case XmlXPathValueKind.Boolean:
                return (_number != 0.0) == (other._number != 0.0);

            case XmlXPathValueKind.Number:
                return _number.Equals(other._number);

            case XmlXPathValueKind.String:
                return string.Equals(_string, other._string, StringComparison.Ordinal);

            case XmlXPathValueKind.NodeSet:
                if (ReferenceEquals(_nodeSet, other._nodeSet))
                    return true;
                if (_nodeSet is null || other._nodeSet is null || _nodeSet.Count != other._nodeSet.Count)
                    return false;
                for (int i = 0; i < _nodeSet.Count; i++)
                {
                    if (!_nodeSet[i].Equals(other._nodeSet[i]))
                        return false;
                }
                return true;

            default:
                return true;
        }
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XmlXPathValue other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        switch (_kind)
        {
            case XmlXPathValueKind.Boolean:
                return HashCode.Combine(_kind, _number != 0.0);

            case XmlXPathValueKind.Number:
                return HashCode.Combine(_kind, _number);

            case XmlXPathValueKind.String:
                return HashCode.Combine(_kind, _string is null ? 0 : StringComparer.Ordinal.GetHashCode(_string));

            case XmlXPathValueKind.NodeSet:
            {
                var hc = new HashCode();
                hc.Add(_kind);
                if (_nodeSet is not null)
                {
                    hc.Add(_nodeSet.Count);
                    for (int i = 0; i < _nodeSet.Count; i++)
                        hc.Add(_nodeSet[i]);
                }
                return hc.ToHashCode();
            }

            default:
                return 0;
        }
    }

    /// <summary>Determines whether two <see cref="XmlXPathValue"/> instances are equal.</summary>
    public static bool operator ==(XmlXPathValue left, XmlXPathValue right) => left.Equals(right);

    /// <summary>Determines whether two <see cref="XmlXPathValue"/> instances are not equal.</summary>
    public static bool operator !=(XmlXPathValue left, XmlXPathValue right) => !left.Equals(right);
}
