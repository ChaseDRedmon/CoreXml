using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using CoreXml.XPath;
using CoreXml.XPath2.Internal;

namespace CoreXml.XPath2;

/// <summary>Represents a single item in a W3C XDM sequence: either an <see cref="XmlXPathNode"/> or a typed atomic value.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XdmItem : IEquatable<XdmItem>
{
    private const byte TagEmpty = 0;
    private const byte TagNode = 1;
    private const byte TagAtomic = 2;

    private readonly XmlXPathNode _node;
    private readonly object? _obj;
    private readonly long _bits;
    private readonly XdmAtomicType _atomicType;
    private readonly byte _tag;

    private XdmItem(XmlXPathNode node)
    {
        _node = node;
        _obj = null;
        _bits = 0;
        _atomicType = default;
        _tag = TagNode;
    }

    private XdmItem(XdmAtomicType type, long bits, object? obj)
    {
        _node = default;
        _obj = obj;
        _bits = bits;
        _atomicType = type;
        _tag = TagAtomic;
    }

    /// <summary>Gets a value indicating whether this item is an XML node.</summary>
    public bool IsNode => _tag == TagNode;

    /// <summary>Gets a value indicating whether this item is a typed atomic value.</summary>
    public bool IsAtomic => _tag == TagAtomic;

    /// <summary>Gets the atomic type if <see cref="IsAtomic"/> is <see langword="true"/>, otherwise <see langword="null"/>.</summary>
    public XdmAtomicType? AtomicType => _tag == TagAtomic ? _atomicType : null;

    /// <summary>Gets the underlying CLR value (the boxed <see cref="XmlXPathNode"/> for nodes, or the typed atomic CLR value).</summary>
    public object? RawValue => _tag switch
    {
        TagNode => _node,
        TagAtomic => _atomicType switch
        {
            XdmAtomicType.Boolean => _bits != 0,
            XdmAtomicType.Integer => _bits,
            XdmAtomicType.Double => BitConverter.Int64BitsToDouble(_bits),
            XdmAtomicType.Float => BitConverter.Int32BitsToSingle((int)_bits),
            _ => _obj,
        },
        _ => null,
    };

    /// <summary>Creates a node item.</summary>
    public static XdmItem FromNode(XmlXPathNode node) => new(node);

    /// <summary>Creates an <c>xs:string</c> item.</summary>
    public static XdmItem FromString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(XdmAtomicType.String, 0, value);
    }

    /// <summary>Creates an <c>xs:untypedAtomic</c> item.</summary>
    public static XdmItem FromUntypedAtomic(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(XdmAtomicType.UntypedAtomic, 0, value);
    }

    /// <summary>Creates an <c>xs:anyURI</c> item.</summary>
    public static XdmItem FromAnyUri(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(XdmAtomicType.AnyUri, 0, value);
    }

    /// <summary>Creates an <c>xs:boolean</c> item.</summary>
    public static XdmItem FromBoolean(bool value) => new(XdmAtomicType.Boolean, value ? 1L : 0L, null);

    /// <summary>Creates an <c>xs:decimal</c> item.</summary>
    public static XdmItem FromDecimal(decimal value) => new(XdmAtomicType.Decimal, 0, value);

    /// <summary>Creates an <c>xs:integer</c> item.</summary>
    public static XdmItem FromInteger(long value) => new(XdmAtomicType.Integer, value, null);

    /// <summary>Creates an <c>xs:double</c> item.</summary>
    public static XdmItem FromDouble(double value) => new(XdmAtomicType.Double, BitConverter.DoubleToInt64Bits(value), null);

    /// <summary>Creates an <c>xs:float</c> item.</summary>
    public static XdmItem FromFloat(float value) => new(XdmAtomicType.Float, BitConverter.SingleToInt32Bits(value), null);

    /// <summary>Creates an <c>xs:date</c> item.</summary>
    public static XdmItem FromDate(XdmDate value) => new(XdmAtomicType.Date, 0, value);

    /// <summary>Creates an <c>xs:dateTime</c> item.</summary>
    public static XdmItem FromDateTime(XdmDateTime value) => new(XdmAtomicType.DateTime, 0, value);

    /// <summary>Creates an <c>xs:time</c> item.</summary>
    public static XdmItem FromTime(XdmTime value) => new(XdmAtomicType.Time, 0, value);

    /// <summary>Creates an <c>xs:duration</c>, <c>xs:yearMonthDuration</c>, or <c>xs:dayTimeDuration</c> item.</summary>
    public static XdmItem FromDuration(XdmDuration value) => new(value.Kind, 0, value);

    /// <summary>Creates an <c>xs:QName</c> item.</summary>
    public static XdmItem FromQName(XdmQName value) => new(XdmAtomicType.QName, 0, value);

    /// <summary>Gets the canonical XDM string value of this item.</summary>
    public string StringValue => GetStringValue(state: null);

    internal string GetStringValue(XPath2ExecutionState? state)
    {
        if (_tag == TagNode)
            return GetNodeStringValue(_node, state);
        if (_tag != TagAtomic)
            return string.Empty;

        return _atomicType switch
        {
            XdmAtomicType.String or XdmAtomicType.UntypedAtomic or XdmAtomicType.AnyUri => (string)_obj!,
            XdmAtomicType.Boolean => _bits != 0 ? "true" : "false",
            XdmAtomicType.Integer => _bits.ToString(CultureInfo.InvariantCulture),
            XdmAtomicType.Decimal => FormatDecimal((decimal)_obj!),
            XdmAtomicType.Double => FormatDouble(BitConverter.Int64BitsToDouble(_bits)),
            XdmAtomicType.Float => FormatFloat(BitConverter.Int32BitsToSingle((int)_bits)),
            XdmAtomicType.Date => ((XdmDate)_obj!).ToString(),
            XdmAtomicType.DateTime => ((XdmDateTime)_obj!).ToString(),
            XdmAtomicType.Time => ((XdmTime)_obj!).ToString(),
            XdmAtomicType.Duration or XdmAtomicType.YearMonthDuration or XdmAtomicType.DayTimeDuration => ((XdmDuration)_obj!).ToString(),
            XdmAtomicType.QName => ((XdmQName)_obj!).ToString(),
            _ => string.Empty,
        };
    }

    internal static string GetNodeStringValue(XmlXPathNode node, XPath2ExecutionState? state)
    {
        string value = node.StringValue;
        state?.CheckAndChargeString(value.Length);
        return value;
    }

    /// <summary>Returns this item as an <see cref="XmlXPathNode"/>, or throws <see cref="XmlXPathException"/> if it is atomic.</summary>
    public XmlXPathNode AsNode()
    {
        if (_tag != TagNode)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidType,
                "XPTY0004",
                string.Create(CultureInfo.InvariantCulture, $"Expected an XML node item, but got {_atomicType}."));
        }
        return _node;
    }

    /// <summary>Converts this item to a <see cref="decimal"/> according to XDM rules.</summary>
    public decimal AsDecimal()
    {
        if (_tag == TagAtomic)
        {
            switch (_atomicType)
            {
                case XdmAtomicType.Decimal:
                    return (decimal)_obj!;
                case XdmAtomicType.Integer:
                    return _bits;
                case XdmAtomicType.Boolean:
                    return _bits != 0 ? 1m : 0m;
                case XdmAtomicType.Double:
                {
                    double d = BitConverter.Int64BitsToDouble(_bits);
                    if (double.IsNaN(d) || double.IsInfinity(d))
                        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOCA0002", "Cannot convert NaN or Infinity to xs:decimal.");
                    try { return checked((decimal)d); }
                    catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex); }
                }
                case XdmAtomicType.Float:
                {
                    float f = BitConverter.Int32BitsToSingle((int)_bits);
                    if (float.IsNaN(f) || float.IsInfinity(f))
                        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOCA0002", "Cannot convert NaN or Infinity to xs:decimal.");
                    try { return checked((decimal)f); }
                    catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex); }
                }
                case XdmAtomicType.String or XdmAtomicType.UntypedAtomic:
                    return ParseDecimal((string)_obj!);
                default:
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", string.Create(CultureInfo.InvariantCulture, $"Cannot convert {_atomicType} to xs:decimal."));
            }
        }

        if (_tag == TagNode)
            return ParseDecimal(_node.StringValue);

        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Cannot convert uninitialized XdmItem to xs:decimal.");
    }

    /// <summary>Converts this item to a 64-bit integer (<c>xs:integer</c>) according to XDM rules.</summary>
    public long AsInteger()
    {
        if (_tag == TagAtomic)
        {
            switch (_atomicType)
            {
                case XdmAtomicType.Integer:
                    return _bits;
                case XdmAtomicType.Decimal:
                    try { return checked((long)decimal.Truncate((decimal)_obj!)); }
                    catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex); }
                case XdmAtomicType.Boolean:
                    return _bits != 0 ? 1L : 0L;
                case XdmAtomicType.Double:
                {
                    double d = BitConverter.Int64BitsToDouble(_bits);
                    if (double.IsNaN(d) || double.IsInfinity(d))
                        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOCA0002", "Cannot convert NaN or Infinity to xs:integer.");
                    try { return checked((long)Math.Truncate(d)); }
                    catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex); }
                }
                case XdmAtomicType.Float:
                {
                    float f = BitConverter.Int32BitsToSingle((int)_bits);
                    if (float.IsNaN(f) || float.IsInfinity(f))
                        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOCA0002", "Cannot convert NaN or Infinity to xs:integer.");
                    try { return checked((long)MathF.Truncate(f)); }
                    catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex); }
                }
                case XdmAtomicType.String or XdmAtomicType.UntypedAtomic:
                    return ParseInteger((string)_obj!);
                default:
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", string.Create(CultureInfo.InvariantCulture, $"Cannot convert {_atomicType} to xs:integer."));
            }
        }

        if (_tag == TagNode)
            return ParseInteger(_node.StringValue);

        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Cannot convert uninitialized XdmItem to xs:integer.");
    }

    /// <summary>Converts this item to an IEEE 754 double (<c>xs:double</c>) according to XDM rules.</summary>
    public double AsDouble()
    {
        if (_tag == TagAtomic)
        {
            return _atomicType switch
            {
                XdmAtomicType.Double => BitConverter.Int64BitsToDouble(_bits),
                XdmAtomicType.Float => BitConverter.Int32BitsToSingle((int)_bits),
                XdmAtomicType.Integer => _bits,
                XdmAtomicType.Decimal => (double)(decimal)_obj!,
                XdmAtomicType.Boolean => _bits != 0 ? 1.0 : 0.0,
                XdmAtomicType.String or XdmAtomicType.UntypedAtomic => ParseDouble((string)_obj!),
                _ => throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", string.Create(CultureInfo.InvariantCulture, $"Cannot convert {_atomicType} to xs:double.")),
            };
        }

        if (_tag == TagNode)
            return ParseDouble(_node.StringValue);

        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Cannot convert uninitialized XdmItem to xs:double.");
    }

    /// <summary>Converts this item to an IEEE 754 single-precision float (<c>xs:float</c>) according to XDM rules.</summary>
    public float AsFloat()
    {
        if (_tag == TagAtomic)
        {
            return _atomicType switch
            {
                XdmAtomicType.Float => BitConverter.Int32BitsToSingle((int)_bits),
                XdmAtomicType.Double => (float)BitConverter.Int64BitsToDouble(_bits),
                XdmAtomicType.Integer => _bits,
                XdmAtomicType.Decimal => (float)(decimal)_obj!,
                XdmAtomicType.Boolean => _bits != 0 ? 1.0f : 0.0f,
                XdmAtomicType.String or XdmAtomicType.UntypedAtomic => ParseFloat((string)_obj!),
                _ => throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", string.Create(CultureInfo.InvariantCulture, $"Cannot convert {_atomicType} to xs:float.")),
            };
        }

        if (_tag == TagNode)
            return ParseFloat(_node.StringValue);

        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Cannot convert uninitialized XdmItem to xs:float.");
    }

    /// <summary>Converts this item to a boolean using W3C XPath 2.0 effective boolean value rules.</summary>
    public bool AsBoolean()
    {
        if (_tag == TagNode)
            return true;
        if (_tag != TagAtomic)
            return false;

        return _atomicType switch
        {
            XdmAtomicType.Boolean => _bits != 0,
            XdmAtomicType.String or XdmAtomicType.UntypedAtomic or XdmAtomicType.AnyUri => ((string)_obj!).Length > 0,
            XdmAtomicType.Integer => _bits != 0,
            XdmAtomicType.Decimal => (decimal)_obj! != 0m,
            XdmAtomicType.Double => BitConverter.Int64BitsToDouble(_bits) is var d && !double.IsNaN(d) && d != 0.0,
            XdmAtomicType.Float => BitConverter.Int32BitsToSingle((int)_bits) is var f && !float.IsNaN(f) && f != 0.0f,
            _ => throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0006", string.Create(CultureInfo.InvariantCulture, $"Effective boolean value is not defined for {_atomicType}.")),
        };
    }

    /// <summary>Returns the <see cref="XdmDate"/> value or throws if incompatible.</summary>
    public XdmDate AsDate() => _tag == TagAtomic && _atomicType == XdmAtomicType.Date
        ? (XdmDate)_obj!
        : throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Expected an xs:date item.");

    /// <summary>Returns the <see cref="XdmDateTime"/> value or throws if incompatible.</summary>
    public XdmDateTime AsDateTime() => _tag == TagAtomic && _atomicType == XdmAtomicType.DateTime
        ? (XdmDateTime)_obj!
        : throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Expected an xs:dateTime item.");

    /// <summary>Returns the <see cref="XdmTime"/> value or throws if incompatible.</summary>
    public XdmTime AsTime() => _tag == TagAtomic && _atomicType == XdmAtomicType.Time
        ? (XdmTime)_obj!
        : throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Expected an xs:time item.");

    /// <summary>Returns the <see cref="XdmDuration"/> value or throws if incompatible.</summary>
    public XdmDuration AsDuration() => _tag == TagAtomic && _atomicType is XdmAtomicType.Duration or XdmAtomicType.YearMonthDuration or XdmAtomicType.DayTimeDuration
        ? (XdmDuration)_obj!
        : throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Expected an xs:duration item.");

    /// <summary>Returns the <see cref="XdmQName"/> value or throws if incompatible.</summary>
    public XdmQName AsQName() => _tag == TagAtomic && _atomicType == XdmAtomicType.QName
        ? (XdmQName)_obj!
        : throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Expected an xs:QName item.");

    /// <summary>Atomizes this item (nodes become <c>xs:untypedAtomic</c>; atomics are returned unchanged).</summary>
    public XdmItem Atomize() => Atomize(state: null);

    internal XdmItem Atomize(XPath2ExecutionState? state) =>
        _tag == TagNode ? FromUntypedAtomic(GetNodeStringValue(_node, state)) : this;

    /// <summary>Performs W3C XPath 2.0 <c>fn:deep-equal</c> comparison between two items.</summary>
    public bool DeepEquals(XdmItem other) => DeepEquals(other, state: null);

    internal bool DeepEquals(XdmItem other, XPath2ExecutionState? state)
    {
        if (_tag != other._tag)
            return false;
        if (_tag == TagEmpty)
            return true;
        if (_tag == TagNode)
            return DeepEqualNodes(_node, other._node, state);

        return DeepEqualAtomics(this, other, state?.Context.ImplicitTimezone ?? TimeSpan.Zero);
    }

    internal static bool DeepEqualAtomics(XdmItem a, XdmItem b, TimeSpan implicitTimezone)
    {
        XdmAtomicType ta = a._atomicType;
        XdmAtomicType tb = b._atomicType;

        if (IsNumericType(ta) && IsNumericType(tb))
        {
            if (ta == XdmAtomicType.Double || tb == XdmAtomicType.Double)
            {
                double da = a.AsDouble();
                double db = b.AsDouble();
                return (double.IsNaN(da) && double.IsNaN(db)) || da == db;
            }
            if (ta == XdmAtomicType.Float || tb == XdmAtomicType.Float)
            {
                float fa = a.AsFloat();
                float fb = b.AsFloat();
                return (float.IsNaN(fa) && float.IsNaN(fb)) || fa == fb;
            }
            return a.AsDecimal() == b.AsDecimal();
        }

        if (IsStringLike(ta) && IsStringLike(tb))
            return string.Equals((string)a._obj!, (string)b._obj!, StringComparison.Ordinal);

        if (ta == XdmAtomicType.Boolean && tb == XdmAtomicType.Boolean)
            return a._bits == b._bits;

        if (ta == XdmAtomicType.Date && tb == XdmAtomicType.Date)
            return ((XdmDate)a._obj!).ValueEquals((XdmDate)b._obj!, implicitTimezone);

        if (ta == XdmAtomicType.DateTime && tb == XdmAtomicType.DateTime)
            return ((XdmDateTime)a._obj!).ValueEquals((XdmDateTime)b._obj!, implicitTimezone);

        if (ta == XdmAtomicType.Time && tb == XdmAtomicType.Time)
            return ((XdmTime)a._obj!).ValueEquals((XdmTime)b._obj!, implicitTimezone);

        if (IsDurationType(ta) && IsDurationType(tb))
            return ((XdmDuration)a._obj!).Equals((XdmDuration)b._obj!);

        if (ta == XdmAtomicType.QName && tb == XdmAtomicType.QName)
            return ((XdmQName)a._obj!).Equals((XdmQName)b._obj!);

        return false;
    }

    internal static bool DeepEqualNodes(XmlXPathNode a, XmlXPathNode b, XPath2ExecutionState? state, int depth = 0)
    {
        state?.ChargeSteps();
        if (depth > 256)
            throw new XmlXPathException(XmlXPathFailureKind.LimitExceeded, "CXML_XPATH2_LIMIT_DEPTH", "deep-equal recursion depth exceeded.");

        if (a.Kind != b.Kind)
            return false;

        switch (a.Kind)
        {
            case XmlXPathNodeKind.Root:
                return DeepEqualChildren(a, b, state, depth + 1);
            case XmlXPathNodeKind.Element:
            {
                if (!string.Equals(a.LocalName, b.LocalName, StringComparison.Ordinal) ||
                    !string.Equals(a.NamespaceUri, b.NamespaceUri, StringComparison.Ordinal))
                    return false;

                Dictionary<(string Ns, string Local), string>? attrsB = null;
                int countB = 0;
                foreach (XmlXPathNode attr in b.EnumerateAttributes())
                {
                    state?.ChargeSteps();
                    attrsB ??= new Dictionary<(string, string), string>();
                    attrsB[(attr.NamespaceUri, attr.LocalName)] = GetNodeStringValue(attr, state);
                    countB++;
                }

                int countA = 0;
                foreach (XmlXPathNode attr in a.EnumerateAttributes())
                {
                    state?.ChargeSteps();
                    countA++;
                    if (attrsB is null ||
                        !attrsB.TryGetValue((attr.NamespaceUri, attr.LocalName), out string? valB) ||
                        !string.Equals(GetNodeStringValue(attr, state), valB, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                if (countA != countB)
                    return false;

                return DeepEqualChildren(a, b, state, depth + 1);
            }
            case XmlXPathNodeKind.Attribute:
                return string.Equals(a.LocalName, b.LocalName, StringComparison.Ordinal) &&
                       string.Equals(a.NamespaceUri, b.NamespaceUri, StringComparison.Ordinal) &&
                       string.Equals(GetNodeStringValue(a, state), GetNodeStringValue(b, state), StringComparison.Ordinal);
            case XmlXPathNodeKind.Text:
            case XmlXPathNodeKind.Comment:
                return string.Equals(GetNodeStringValue(a, state), GetNodeStringValue(b, state), StringComparison.Ordinal);
            case XmlXPathNodeKind.ProcessingInstruction:
            case XmlXPathNodeKind.Namespace:
                return string.Equals(a.LocalName, b.LocalName, StringComparison.Ordinal) &&
                       string.Equals(GetNodeStringValue(a, state), GetNodeStringValue(b, state), StringComparison.Ordinal);
            default:
                return false;
        }
    }

    private static bool DeepEqualChildren(XmlXPathNode a, XmlXPathNode b, XPath2ExecutionState? state, int depth)
    {
        var enumA = a.EnumerateChildren();
        var enumB = b.EnumerateChildren();
        while (true)
        {
            bool hasA = MoveNextNonTrivia(ref enumA, out XmlXPathNode ca);
            bool hasB = MoveNextNonTrivia(ref enumB, out XmlXPathNode cb);
            if (!hasA || !hasB)
                return hasA == hasB;
            if (!DeepEqualNodes(ca, cb, state, depth))
                return false;
        }
    }

    private static bool MoveNextNonTrivia(ref XmlXPathNode.ChildEnumerator enumerator, out XmlXPathNode node)
    {
        while (enumerator.MoveNext())
        {
            XmlXPathNode cur = enumerator.Current;
            if (cur.Kind is XmlXPathNodeKind.Comment or XmlXPathNodeKind.ProcessingInstruction)
                continue;
            node = cur;
            return true;
        }
        node = default;
        return false;
    }

    internal static bool IsNumericType(XdmAtomicType t) =>
        t is XdmAtomicType.Integer or XdmAtomicType.Decimal or XdmAtomicType.Double or XdmAtomicType.Float;

    internal static bool IsStringLike(XdmAtomicType t) =>
        t is XdmAtomicType.String or XdmAtomicType.UntypedAtomic or XdmAtomicType.AnyUri;

    internal static bool IsDurationType(XdmAtomicType t) =>
        t is XdmAtomicType.Duration or XdmAtomicType.YearMonthDuration or XdmAtomicType.DayTimeDuration;

    internal static string FormatDecimal(decimal value)
    {
        if (value == 0m)
            return "0";
        return value.ToString("0.############################", CultureInfo.InvariantCulture);
    }

    internal static string FormatDouble(double value)
    {
        if (double.IsNaN(value)) return "NaN";
        if (value == 0.0) return "0";
        if (double.IsPositiveInfinity(value)) return "INF";
        if (double.IsNegativeInfinity(value)) return "-INF";
        double abs = Math.Abs(value);
        if (abs >= 1e-6 && abs < 1e6)
        {
            if (Math.Floor(value) == value)
                return ((long)value).ToString(CultureInfo.InvariantCulture);
            return value.ToString("R", CultureInfo.InvariantCulture);
        }
        return value.ToString("0.################E0", CultureInfo.InvariantCulture);
    }

    internal static string FormatFloat(float value)
    {
        if (float.IsNaN(value)) return "NaN";
        if (value == 0.0f) return "0";
        if (float.IsPositiveInfinity(value)) return "INF";
        if (float.IsNegativeInfinity(value)) return "-INF";
        float abs = MathF.Abs(value);
        if (abs >= 1e-6f && abs < 1e6f)
        {
            if (MathF.Floor(value) == value)
                return ((long)value).ToString(CultureInfo.InvariantCulture);
            return value.ToString("R", CultureInfo.InvariantCulture);
        }
        return value.ToString("0.######E0", CultureInfo.InvariantCulture);
    }

    internal static decimal ParseDecimal(ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> s = XmlWhitespace.Trim(text);
        if (s.IsEmpty)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot parse empty string as xs:decimal.");
        if (!decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value))
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", $"Invalid xs:decimal lexical value '{s}'.");
        return value;
    }

    internal static long ParseInteger(ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> s = XmlWhitespace.Trim(text);
        if (s.IsEmpty)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot parse empty string as xs:integer.");
        if (!long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", $"Invalid xs:integer lexical value '{s}'.");
        return value;
    }

    internal static double ParseDouble(ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> s = XmlWhitespace.Trim(text);
        if (s.IsEmpty)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot parse empty string as xs:double.");
        if (s is "INF" or "+INF") return double.PositiveInfinity;
        if (s is "-INF") return double.NegativeInfinity;
        if (s is "NaN") return double.NaN;
        if (s is "Infinity" or "-Infinity")
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", $"Invalid xs:double lexical value '{s}'.");
        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", $"Invalid xs:double lexical value '{s}'.");
        return value;
    }

    internal static float ParseFloat(ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> s = XmlWhitespace.Trim(text);
        if (s.IsEmpty)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot parse empty string as xs:float.");
        if (s is "INF" or "+INF") return float.PositiveInfinity;
        if (s is "-INF") return float.NegativeInfinity;
        if (s is "NaN") return float.NaN;
        if (s is "Infinity" or "-Infinity")
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", $"Invalid xs:float lexical value '{s}'.");
        if (!float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", $"Invalid xs:float lexical value '{s}'.");
        return value;
    }

    /// <inheritdoc />
    public bool Equals(XdmItem other)
    {
        if (_tag != other._tag)
            return false;
        if (_tag == TagEmpty)
            return true;
        if (_tag == TagNode)
            return _node.Equals(other._node);
        if (_atomicType != other._atomicType)
            return false;
        return _atomicType switch
        {
            XdmAtomicType.Boolean or XdmAtomicType.Integer => _bits == other._bits,
            XdmAtomicType.Double => BitConverter.Int64BitsToDouble(_bits).Equals(BitConverter.Int64BitsToDouble(other._bits)),
            XdmAtomicType.Float => BitConverter.Int32BitsToSingle((int)_bits).Equals(BitConverter.Int32BitsToSingle((int)other._bits)),
            XdmAtomicType.String or XdmAtomicType.UntypedAtomic or XdmAtomicType.AnyUri => string.Equals((string)_obj!, (string)other._obj!, StringComparison.Ordinal),
            XdmAtomicType.Decimal => (decimal)_obj! == (decimal)other._obj!,
            _ => Equals(_obj, other._obj),
        };
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XdmItem other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        if (_tag == TagEmpty) return 0;
        if (_tag == TagNode) return HashCode.Combine(TagNode, _node);
        return _atomicType switch
        {
            XdmAtomicType.Boolean or XdmAtomicType.Integer => HashCode.Combine(TagAtomic, _atomicType, _bits),
            XdmAtomicType.Double => HashCode.Combine(TagAtomic, _atomicType, NormalizeDoubleHashBits(BitConverter.Int64BitsToDouble(_bits))),
            XdmAtomicType.Float => HashCode.Combine(TagAtomic, _atomicType, NormalizeFloatHashBits(BitConverter.Int32BitsToSingle((int)_bits))),
            XdmAtomicType.String or XdmAtomicType.UntypedAtomic or XdmAtomicType.AnyUri => HashCode.Combine(TagAtomic, _atomicType, StringComparer.Ordinal.GetHashCode((string)_obj!)),
            _ => HashCode.Combine(TagAtomic, _atomicType, _obj),
        };
    }

    internal static long NormalizeDoubleHashBits(double value)
    {
        if (double.IsNaN(value)) return BitConverter.DoubleToInt64Bits(double.NaN);
        if (value == 0.0) return 0L;
        return BitConverter.DoubleToInt64Bits(value);
    }

    internal static int NormalizeFloatHashBits(float value)
    {
        if (float.IsNaN(value)) return BitConverter.SingleToInt32Bits(float.NaN);
        if (value == 0.0f) return 0;
        return BitConverter.SingleToInt32Bits(value);
    }

    /// <inheritdoc />
    public override string ToString() => _tag == TagEmpty ? "()" : StringValue;

    /// <summary>Equality operator.</summary>
    public static bool operator ==(XdmItem left, XdmItem right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(XdmItem left, XdmItem right) => !left.Equals(right);
}

/// <summary>
/// Immutable W3C XDM sequence of 0..N <see cref="XdmItem"/> values with zero-allocation empty and singleton fast paths.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XdmSequence : IReadOnlyList<XdmItem>, IEquatable<XdmSequence>
{
    private readonly XdmItem _single;
    private readonly XdmItem[]? _items;
    private readonly int _count;

    private XdmSequence(XdmItem single)
    {
        _single = single;
        _items = null;
        _count = 1;
    }

    private XdmSequence(XdmItem[] items)
    {
        if (items.Length == 0)
        {
            _single = default;
            _items = null;
            _count = 0;
        }
        else if (items.Length == 1)
        {
            _single = items[0];
            _items = null;
            _count = 1;
        }
        else
        {
            _single = default;
            _items = items;
            _count = items.Length;
        }
    }

    /// <summary>Gets the empty XDM sequence (<c>()</c>).</summary>
    public static XdmSequence Empty => default;

    /// <summary>Gets a value indicating whether this sequence contains zero items.</summary>
    public bool IsEmpty => _count == 0;

    /// <summary>Gets the number of items in this sequence.</summary>
    public int Count => _count;

    /// <summary>Gets the item at the specified zero-based <paramref name="index"/>.</summary>
    public XdmItem this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
                throw new ArgumentOutOfRangeException(nameof(index));
            return _items is null ? _single : _items[index];
        }
    }

    /// <summary>Creates a singleton sequence without heap array allocation.</summary>
    public static XdmSequence Singleton(XdmItem item) => new(item);

    /// <summary>Creates an immutable sequence copied from a span of items.</summary>
    public static XdmSequence Create(ReadOnlySpan<XdmItem> items)
    {
        if (items.IsEmpty) return Empty;
        if (items.Length == 1) return Singleton(items[0]);
        return new XdmSequence(items.ToArray());
    }

    /// <summary>Creates an immutable sequence from an enumerable of items.</summary>
    public static XdmSequence Create(IEnumerable<XdmItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items is XdmSequence seq) return seq;
        if (items is XdmItem[] arr) return Create(arr.AsSpan());
        var list = new List<XdmItem>();
        foreach (XdmItem item in items)
            list.Add(item);
        return list.Count == 0 ? Empty : list.Count == 1 ? Singleton(list[0]) : new XdmSequence(list.ToArray());
    }

    /// <summary>Wraps an already-owned immutable array without copying (internal fast path).</summary>
    internal static XdmSequence WrapOwned(XdmItem[] items) => new(items);

    /// <summary>Creates a sequence from a list of XML nodes.</summary>
    public static XdmSequence FromNodes(IReadOnlyList<XmlXPathNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (nodes.Count == 0) return Empty;
        if (nodes.Count == 1) return Singleton(XdmItem.FromNode(nodes[0]));
        var arr = new XdmItem[nodes.Count];
        for (int i = 0; i < arr.Length; i++)
            arr[i] = XdmItem.FromNode(nodes[i]);
        return new XdmSequence(arr);
    }

    /// <summary>Computes the W3C XPath 2.0 §2.4.3 effective boolean value of this sequence.</summary>
    public bool EffectiveBooleanValue()
    {
        if (_count == 0)
            return false;

        XdmItem first = _items is null ? _single : _items[0];
        if (first.IsNode)
            return true;

        if (_count != 1)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidType,
                "FORG0006",
                string.Create(CultureInfo.InvariantCulture, $"Effective boolean value is not defined for a sequence of {_count} atomic items."));
        }

        return first.AsBoolean();
    }

    /// <summary>Atomizes every item in this sequence (nodes become <c>xs:untypedAtomic</c>).</summary>
    public XdmSequence Atomize() => Atomize(state: null);

    internal XdmSequence Atomize(XPath2ExecutionState? state)
    {
        if (_count == 0) return Empty;
        if (_count == 1)
        {
            XdmItem item = _items is null ? _single : _items[0];
            return item.IsNode ? Singleton(item.Atomize(state)) : this;
        }

        XdmItem[] src = _items!;
        bool anyNode = false;
        for (int i = 0; i < src.Length; i++)
        {
            if (src[i].IsNode)
            {
                anyNode = true;
                break;
            }
        }
        if (!anyNode)
            return this;

        state?.CheckSequenceLength(src.Length);
        var dst = new XdmItem[src.Length];
        for (int i = 0; i < src.Length; i++)
        {
            state?.ChargeSteps();
            dst[i] = src[i].Atomize(state);
        }
        return new XdmSequence(dst);
    }

    /// <summary>Returns all items as <see cref="XmlXPathNode"/> instances, throwing <see cref="XmlXPathException"/> if any item is atomic.</summary>
    public IReadOnlyList<XmlXPathNode> AsNodes()
    {
        if (_count == 0)
            return Array.Empty<XmlXPathNode>();
        if (_count == 1)
            return [(_items is null ? _single : _items[0]).AsNode()];

        XdmItem[] src = _items!;
        var nodes = new XmlXPathNode[src.Length];
        for (int i = 0; i < src.Length; i++)
            nodes[i] = src[i].AsNode();
        return nodes;
    }

    /// <summary>Returns an enumerator over the items in this sequence.</summary>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<XdmItem> IEnumerable<XdmItem>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public bool Equals(XdmSequence other)
    {
        if (_count != other._count)
            return false;
        if (_count == 0)
            return true;
        if (_count == 1)
            return this[0].Equals(other[0]);

        for (int i = 0; i < _count; i++)
        {
            if (!this[i].Equals(other[i]))
                return false;
        }
        return true;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XdmSequence other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(_count);
        for (int i = 0; i < _count; i++)
            hc.Add(this[i]);
        return hc.ToHashCode();
    }

    /// <summary>Equality operator.</summary>
    public static bool operator ==(XdmSequence left, XdmSequence right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(XdmSequence left, XdmSequence right) => !left.Equals(right);

    /// <summary>Zero-allocation enumerator over an <see cref="XdmSequence"/>.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct Enumerator : IEnumerator<XdmItem>
    {
        private readonly XdmSequence _seq;
        private int _index;

        internal Enumerator(XdmSequence seq)
        {
            _seq = seq;
            _index = -1;
        }

        /// <summary>Gets the current item.</summary>
        public readonly XdmItem Current => _seq[_index];
        readonly object IEnumerator.Current => Current;

        /// <summary>Advances to the next item.</summary>
        public bool MoveNext()
        {
            int next = _index + 1;
            if (next < _seq._count)
            {
                _index = next;
                return true;
            }
            return false;
        }

        /// <summary>Resets the enumerator.</summary>
        public void Reset() => _index = -1;

        /// <inheritdoc />
        public readonly void Dispose() { }
    }
}
