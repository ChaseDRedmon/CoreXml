using System.Globalization;
using System.Runtime.CompilerServices;
using CoreXml.XPath;

namespace CoreXml.XPath2.Internal;

internal static class XPath2TypeSystem
{
    private static readonly ConditionalWeakTable<XmlXPathDocument, StrongBox<long>> s_documentOrderIds = new();
    private static long s_nextDocumentOrderId;

    internal static bool TryParseAtomicTarget(ReadOnlySpan<char> localName, out XPath2AtomicTarget target)
    {
        switch (localName)
        {
            case "untypedAtomic": target = XPath2AtomicTarget.UntypedAtomic; return true;
            case "string": target = XPath2AtomicTarget.String; return true;
            case "normalizedString": target = XPath2AtomicTarget.NormalizedString; return true;
            case "token": target = XPath2AtomicTarget.Token; return true;
            case "NCName": target = XPath2AtomicTarget.NCName; return true;
            case "boolean": target = XPath2AtomicTarget.Boolean; return true;
            case "decimal": target = XPath2AtomicTarget.Decimal; return true;
            case "integer": target = XPath2AtomicTarget.Integer; return true;
            case "long": target = XPath2AtomicTarget.Long; return true;
            case "int": target = XPath2AtomicTarget.Int; return true;
            case "short": target = XPath2AtomicTarget.Short; return true;
            case "byte": target = XPath2AtomicTarget.Byte; return true;
            case "nonNegativeInteger": target = XPath2AtomicTarget.NonNegativeInteger; return true;
            case "positiveInteger": target = XPath2AtomicTarget.PositiveInteger; return true;
            case "nonPositiveInteger": target = XPath2AtomicTarget.NonPositiveInteger; return true;
            case "negativeInteger": target = XPath2AtomicTarget.NegativeInteger; return true;
            case "double": target = XPath2AtomicTarget.Double; return true;
            case "float": target = XPath2AtomicTarget.Float; return true;
            case "date": target = XPath2AtomicTarget.Date; return true;
            case "dateTime": target = XPath2AtomicTarget.DateTime; return true;
            case "time": target = XPath2AtomicTarget.Time; return true;
            case "duration": target = XPath2AtomicTarget.Duration; return true;
            case "yearMonthDuration": target = XPath2AtomicTarget.YearMonthDuration; return true;
            case "dayTimeDuration": target = XPath2AtomicTarget.DayTimeDuration; return true;
            case "QName": target = XPath2AtomicTarget.QName; return true;
            case "anyURI": target = XPath2AtomicTarget.AnyUri; return true;
            case "anyAtomicType": target = XPath2AtomicTarget.AnyAtomicType; return true;
            default: target = default; return false;
        }
    }

    internal static XdmItem CastAtomic(XdmItem source, XPath2AtomicTarget target, XPath2ExecutionState state)
    {
        XdmItem atom = source.Atomize(state);
        XdmAtomicType srcType = atom.AtomicType!.Value;

        switch (target)
        {
            case XPath2AtomicTarget.AnyAtomicType:
                return atom;
            case XPath2AtomicTarget.UntypedAtomic:
            {
                if (srcType == XdmAtomicType.UntypedAtomic)
                    return atom;
                string s = atom.StringValue;
                if (!source.IsNode)
                    state.CheckAndChargeString(s.Length);
                return XdmItem.FromUntypedAtomic(s);
            }
            case XPath2AtomicTarget.String:
            {
                if (srcType == XdmAtomicType.String)
                    return atom;
                string s = atom.StringValue;
                if (!source.IsNode)
                    state.CheckAndChargeString(s.Length);
                return XdmItem.FromString(s);
            }
            case XPath2AtomicTarget.NormalizedString:
            {
                string raw = atom.StringValue;
                state.EnsureStringLengthOnly(raw.Length);
                string replaced = XmlWhitespace.Replace(raw);
                if (!source.IsNode || !ReferenceEquals(replaced, raw))
                    state.CheckAndChargeString(replaced.Length);
                return XdmItem.FromString(replaced);
            }
            case XPath2AtomicTarget.Token:
            {
                string raw = atom.StringValue;
                state.EnsureStringLengthOnly(raw.Length);
                string collapsed = XmlWhitespace.Collapse(raw);
                if (!source.IsNode || !ReferenceEquals(collapsed, raw))
                    state.CheckAndChargeString(collapsed.Length);
                return XdmItem.FromString(collapsed);
            }
            case XPath2AtomicTarget.NCName:
            {
                string raw = atom.StringValue;
                state.EnsureStringLengthOnly(raw.Length);
                string collapsed = XmlWhitespace.Collapse(raw);
                if (!source.IsNode || !ReferenceEquals(collapsed, raw))
                    state.CheckAndChargeString(collapsed.Length);
                if (!XmlName.IsValidNCName(collapsed))
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot cast value to xs:NCName.");
                return XdmItem.FromString(collapsed);
            }
            case XPath2AtomicTarget.AnyUri:
            {
                string raw = atom.StringValue;
                ReadOnlySpan<char> trimmedSpan = XmlWhitespace.Trim(raw);
                state.EnsureStringLengthOnly(trimmedSpan.Length);
                string trimmed = trimmedSpan.Length == raw.Length ? raw : trimmedSpan.ToString();
                if (!source.IsNode || !ReferenceEquals(trimmed, raw))
                    state.CheckAndChargeString(trimmed.Length);
                return XdmItem.FromAnyUri(trimmed);
            }
            case XPath2AtomicTarget.Boolean:
                return XdmItem.FromBoolean(CastToBoolean(atom, srcType));
            case XPath2AtomicTarget.Decimal:
                return XdmItem.FromDecimal(atom.AsDecimal());
            case XPath2AtomicTarget.Integer:
                return XdmItem.FromInteger(atom.AsInteger());
            case XPath2AtomicTarget.Long:
                return XdmItem.FromInteger(atom.AsInteger());
            case XPath2AtomicTarget.Int:
                return XdmItem.FromInteger(CheckRange(atom.AsInteger(), int.MinValue, int.MaxValue, "xs:int"));
            case XPath2AtomicTarget.Short:
                return XdmItem.FromInteger(CheckRange(atom.AsInteger(), short.MinValue, short.MaxValue, "xs:short"));
            case XPath2AtomicTarget.Byte:
                return XdmItem.FromInteger(CheckRange(atom.AsInteger(), sbyte.MinValue, sbyte.MaxValue, "xs:byte"));
            case XPath2AtomicTarget.NonNegativeInteger:
                return XdmItem.FromInteger(CheckRange(atom.AsInteger(), 0, long.MaxValue, "xs:nonNegativeInteger"));
            case XPath2AtomicTarget.PositiveInteger:
                return XdmItem.FromInteger(CheckRange(atom.AsInteger(), 1, long.MaxValue, "xs:positiveInteger"));
            case XPath2AtomicTarget.NonPositiveInteger:
                return XdmItem.FromInteger(CheckRange(atom.AsInteger(), long.MinValue, 0, "xs:nonPositiveInteger"));
            case XPath2AtomicTarget.NegativeInteger:
                return XdmItem.FromInteger(CheckRange(atom.AsInteger(), long.MinValue, -1, "xs:negativeInteger"));
            case XPath2AtomicTarget.Double:
                return XdmItem.FromDouble(atom.AsDouble());
            case XPath2AtomicTarget.Float:
                return XdmItem.FromFloat(atom.AsFloat());
            case XPath2AtomicTarget.Date:
                return XdmItem.FromDate(CastToDate(atom, srcType));
            case XPath2AtomicTarget.DateTime:
                return XdmItem.FromDateTime(CastToDateTime(atom, srcType));
            case XPath2AtomicTarget.Time:
                return XdmItem.FromTime(CastToTime(atom, srcType));
            case XPath2AtomicTarget.Duration:
                return XdmItem.FromDuration(CastToDuration(atom, srcType, XdmAtomicType.Duration));
            case XPath2AtomicTarget.YearMonthDuration:
                return XdmItem.FromDuration(CastToDuration(atom, srcType, XdmAtomicType.YearMonthDuration));
            case XPath2AtomicTarget.DayTimeDuration:
                return XdmItem.FromDuration(CastToDuration(atom, srcType, XdmAtomicType.DayTimeDuration));
            case XPath2AtomicTarget.QName:
                return XdmItem.FromQName(CastToQName(atom, srcType, state));
            default:
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", string.Create(CultureInfo.InvariantCulture, $"Unsupported cast target {target}."));
        }
    }

    private static long CheckRange(long value, long min, long max, string typeName)
    {
        if (value < min || value > max)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", string.Create(CultureInfo.InvariantCulture, $"Value is out of range for {typeName}."));
        return value;
    }

    private static bool CastToBoolean(XdmItem atom, XdmAtomicType srcType)
    {
        if (srcType == XdmAtomicType.Boolean) return atom.AsBoolean();
        if (XdmItem.IsNumericType(srcType)) return atom.AsBoolean();
        if (srcType is XdmAtomicType.String or XdmAtomicType.UntypedAtomic)
        {
            ReadOnlySpan<char> s = XmlWhitespace.Trim(atom.StringValue);
            if (s is "true" or "1") return true;
            if (s is "false" or "0") return false;
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot cast value to xs:boolean.");
        }
        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", string.Create(CultureInfo.InvariantCulture, $"Cannot cast {srcType} to xs:boolean."));
    }

    private static XdmDate CastToDate(XdmItem atom, XdmAtomicType srcType)
    {
        if (srcType == XdmAtomicType.Date) return atom.AsDate();
        if (srcType == XdmAtomicType.DateTime) return atom.AsDateTime().Date;
        if (srcType is XdmAtomicType.String or XdmAtomicType.UntypedAtomic)
        {
            if (XdmDate.TryParse(atom.StringValue, out XdmDate d))
                return d;
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot cast value to xs:date.");
        }
        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", string.Create(CultureInfo.InvariantCulture, $"Cannot cast {srcType} to xs:date."));
    }

    private static XdmDateTime CastToDateTime(XdmItem atom, XdmAtomicType srcType)
    {
        if (srcType == XdmAtomicType.DateTime) return atom.AsDateTime();
        if (srcType == XdmAtomicType.Date)
        {
            XdmDate d = atom.AsDate();
            return new XdmDateTime(d.Year, d.Month, d.Day, 0, 0, 0m, d.TimezoneOffset);
        }
        if (srcType is XdmAtomicType.String or XdmAtomicType.UntypedAtomic)
        {
            if (XdmDateTime.TryParse(atom.StringValue, out XdmDateTime dt))
                return dt;
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot cast value to xs:dateTime.");
        }
        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", string.Create(CultureInfo.InvariantCulture, $"Cannot cast {srcType} to xs:dateTime."));
    }

    private static XdmTime CastToTime(XdmItem atom, XdmAtomicType srcType)
    {
        if (srcType == XdmAtomicType.Time) return atom.AsTime();
        if (srcType == XdmAtomicType.DateTime) return atom.AsDateTime().Time;
        if (srcType is XdmAtomicType.String or XdmAtomicType.UntypedAtomic)
        {
            if (XdmTime.TryParse(atom.StringValue, out XdmTime t))
                return t;
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot cast value to xs:time.");
        }
        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", string.Create(CultureInfo.InvariantCulture, $"Cannot cast {srcType} to xs:time."));
    }

    private static bool TryParseDurationForTarget(ReadOnlySpan<char> text, XdmAtomicType targetKind, out XdmDuration result)
    {
        result = default;
        ReadOnlySpan<char> s = XmlWhitespace.Trim(text);
        if (!XdmDuration.TryParse(s, out XdmDuration parsed))
            return false;

        if (targetKind == XdmAtomicType.YearMonthDuration)
        {
            if (s.ContainsAny('D', 'T'))
                return false;
            result = parsed.ToYearMonthDuration();
            return true;
        }

        if (targetKind == XdmAtomicType.DayTimeDuration)
        {
            int tIdx = s.IndexOf('T');
            ReadOnlySpan<char> datePart = tIdx >= 0 ? s[..tIdx] : s;
            if (datePart.ContainsAny('Y', 'M'))
                return false;
            result = parsed.ToDayTimeDuration();
            return true;
        }

        result = new XdmDuration(parsed.TotalMonths, parsed.TotalSeconds, XdmAtomicType.Duration);
        return true;
    }

    private static XdmDuration CastToDuration(XdmItem atom, XdmAtomicType srcType, XdmAtomicType targetKind)
    {
        if (XdmItem.IsDurationType(srcType))
        {
            XdmDuration existing = atom.AsDuration();
            return targetKind switch
            {
                XdmAtomicType.YearMonthDuration => existing.ToYearMonthDuration(),
                XdmAtomicType.DayTimeDuration => existing.ToDayTimeDuration(),
                _ => new XdmDuration(existing.TotalMonths, existing.TotalSeconds, XdmAtomicType.Duration),
            };
        }

        if (srcType is XdmAtomicType.String or XdmAtomicType.UntypedAtomic)
        {
            if (TryParseDurationForTarget(atom.StringValue, targetKind, out XdmDuration parsed))
                return parsed;
            string typeName = targetKind switch
            {
                XdmAtomicType.YearMonthDuration => "xs:yearMonthDuration",
                XdmAtomicType.DayTimeDuration => "xs:dayTimeDuration",
                _ => "xs:duration",
            };
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", $"Cannot cast value to {typeName}.");
        }

        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", string.Create(CultureInfo.InvariantCulture, $"Cannot cast {srcType} to {targetKind}."));
    }

    private static XdmQName CastToQName(XdmItem atom, XdmAtomicType srcType, XPath2ExecutionState state)
    {
        if (srcType == XdmAtomicType.QName) return atom.AsQName();
        if (srcType is XdmAtomicType.String or XdmAtomicType.UntypedAtomic)
        {
            ReadOnlySpan<char> s = XmlWhitespace.Trim(atom.StringValue);
            int colon = s.IndexOf(':');
            if (colon < 0)
            {
                string local = s.ToString();
                if (!XmlName.IsValidNCName(local))
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot cast value to xs:QName.");
                return new XdmQName(local);
            }
            string prefix = s[..colon].ToString();
            string localPart = s[(colon + 1)..].ToString();
            if (!XmlName.IsValidNCName(prefix) || !XmlName.IsValidNCName(localPart))
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot cast value to xs:QName.");
            string nsUri = ResolvePrefix(prefix, state);
            return new XdmQName(localPart, nsUri, prefix);
        }
        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", string.Create(CultureInfo.InvariantCulture, $"Cannot cast {srcType} to xs:QName."));
    }

    private static string ResolvePrefix(string prefix, XPath2ExecutionState state)
    {
        if (string.Equals(prefix, "xml", StringComparison.Ordinal)) return XPath2Namespaces.Xml;
        if (state.StaticNamespaces.TryGetValue(prefix, out string? uri)) return uri;
        if (string.Equals(prefix, "xs", StringComparison.Ordinal)) return XPath2Namespaces.Xs;
        if (string.Equals(prefix, "fn", StringComparison.Ordinal)) return XPath2Namespaces.Fn;
        throw new XmlXPathException(XmlXPathFailureKind.UnknownNamespacePrefix, "FONS0004", $"Namespace prefix '{prefix}' is not bound.");
    }

    internal static bool MatchesSequenceType(XdmSequence seq, XPath2SequenceType type)
    {
        if (type.IsEmptySequence)
            return seq.Count == 0;

        bool countOk = type.Occurrence switch
        {
            XPath2Occurrence.ExactlyOne => seq.Count == 1,
            XPath2Occurrence.Optional => seq.Count <= 1,
            XPath2Occurrence.ZeroOrMore => true,
            XPath2Occurrence.OneOrMore => seq.Count >= 1,
            _ => false,
        };
        if (!countOk)
            return false;

        for (int i = 0; i < seq.Count; i++)
        {
            if (!MatchesItemType(seq[i], type))
                return false;
        }
        return true;
    }

    private static bool MatchesItemType(XdmItem item, XPath2SequenceType type)
    {
        if (type.IsKindTest)
        {
            if (type.KindTest.KindTest == XPath2KindTestKind.AnyItem)
                return true;
            return item.IsNode && MatchesNodeTest(item.AsNode(), type.KindTest);
        }

        if (!item.IsAtomic)
            return false;

        XdmAtomicType actual = item.AtomicType!.Value;
        return type.AtomicTarget switch
        {
            XPath2AtomicTarget.AnyAtomicType => true,
            XPath2AtomicTarget.UntypedAtomic => actual == XdmAtomicType.UntypedAtomic,
            XPath2AtomicTarget.String or XPath2AtomicTarget.NormalizedString or XPath2AtomicTarget.Token or XPath2AtomicTarget.NCName => actual == XdmAtomicType.String,
            XPath2AtomicTarget.AnyUri => actual == XdmAtomicType.AnyUri,
            XPath2AtomicTarget.Boolean => actual == XdmAtomicType.Boolean,
            XPath2AtomicTarget.Decimal => actual is XdmAtomicType.Decimal or XdmAtomicType.Integer,
            XPath2AtomicTarget.Integer => actual == XdmAtomicType.Integer,
            XPath2AtomicTarget.Long => actual == XdmAtomicType.Integer,
            XPath2AtomicTarget.Int => actual == XdmAtomicType.Integer && item.AsInteger() is >= int.MinValue and <= int.MaxValue,
            XPath2AtomicTarget.Short => actual == XdmAtomicType.Integer && item.AsInteger() is >= short.MinValue and <= short.MaxValue,
            XPath2AtomicTarget.Byte => actual == XdmAtomicType.Integer && item.AsInteger() is >= sbyte.MinValue and <= sbyte.MaxValue,
            XPath2AtomicTarget.NonNegativeInteger => actual == XdmAtomicType.Integer && item.AsInteger() >= 0,
            XPath2AtomicTarget.PositiveInteger => actual == XdmAtomicType.Integer && item.AsInteger() >= 1,
            XPath2AtomicTarget.NonPositiveInteger => actual == XdmAtomicType.Integer && item.AsInteger() <= 0,
            XPath2AtomicTarget.NegativeInteger => actual == XdmAtomicType.Integer && item.AsInteger() <= -1,
            XPath2AtomicTarget.Double => actual == XdmAtomicType.Double,
            XPath2AtomicTarget.Float => actual == XdmAtomicType.Float,
            XPath2AtomicTarget.Date => actual == XdmAtomicType.Date,
            XPath2AtomicTarget.DateTime => actual == XdmAtomicType.DateTime,
            XPath2AtomicTarget.Time => actual == XdmAtomicType.Time,
            XPath2AtomicTarget.Duration => XdmItem.IsDurationType(actual),
            XPath2AtomicTarget.YearMonthDuration => actual == XdmAtomicType.YearMonthDuration,
            XPath2AtomicTarget.DayTimeDuration => actual == XdmAtomicType.DayTimeDuration,
            XPath2AtomicTarget.QName => actual == XdmAtomicType.QName,
            _ => false,
        };
    }

    internal static bool MatchesNodeTest(XmlXPathNode node, in XPath2NodeTest test, XPath2Axis axis = XPath2Axis.Child)
    {
        if (test.IsKindTest)
        {
            return test.KindTest switch
            {
                XPath2KindTestKind.AnyNode or XPath2KindTestKind.AnyItem => true,
                XPath2KindTestKind.Text => node.Kind == XmlXPathNodeKind.Text,
                XPath2KindTestKind.Comment => node.Kind == XmlXPathNodeKind.Comment,
                XPath2KindTestKind.NamespaceNode => node.Kind == XmlXPathNodeKind.Namespace,
                XPath2KindTestKind.ProcessingInstruction =>
                    node.Kind == XmlXPathNodeKind.ProcessingInstruction &&
                    (test.TargetName is null || string.Equals(node.LocalName, test.TargetName, StringComparison.Ordinal)),
                XPath2KindTestKind.Element =>
                    node.Kind == XmlXPathNodeKind.Element &&
                    (test.MatchAnyNamespace || string.Equals(node.NamespaceUri, test.NamespaceUri, StringComparison.Ordinal)) &&
                    (test.MatchAnyLocalName || string.Equals(node.LocalName, test.LocalName, StringComparison.Ordinal)),
                XPath2KindTestKind.Attribute =>
                    node.Kind == XmlXPathNodeKind.Attribute &&
                    (test.MatchAnyNamespace || string.Equals(node.NamespaceUri, test.NamespaceUri, StringComparison.Ordinal)) &&
                    (test.MatchAnyLocalName || string.Equals(node.LocalName, test.LocalName, StringComparison.Ordinal)),
                XPath2KindTestKind.DocumentNode => node.Kind == XmlXPathNodeKind.Root && MatchesDocumentInnerElement(node, test),
                _ => false,
            };
        }

        // Principal node kind check for NameTest
        XmlXPathNodeKind principal = axis switch
        {
            XPath2Axis.Attribute => XmlXPathNodeKind.Attribute,
            XPath2Axis.Namespace => XmlXPathNodeKind.Namespace,
            _ => XmlXPathNodeKind.Element,
        };
        if (node.Kind != principal)
            return false;

        if (node.Kind == XmlXPathNodeKind.Namespace)
            return test.MatchAnyLocalName || string.Equals(node.LocalName, test.LocalName, StringComparison.Ordinal);

        if (!test.MatchAnyNamespace && !string.Equals(node.NamespaceUri, test.NamespaceUri, StringComparison.Ordinal))
            return false;
        return test.MatchAnyLocalName || string.Equals(node.LocalName, test.LocalName, StringComparison.Ordinal);
    }

    private static bool MatchesDocumentInnerElement(XmlXPathNode root, in XPath2NodeTest test)
    {
        if (test.MatchAnyNamespace && test.MatchAnyLocalName)
            return true;
        foreach (XmlXPathNode child in root.EnumerateChildren())
        {
            if (child.Kind == XmlXPathNodeKind.Element)
            {
                return (test.MatchAnyNamespace || string.Equals(child.NamespaceUri, test.NamespaceUri, StringComparison.Ordinal)) &&
                       (test.MatchAnyLocalName || string.Equals(child.LocalName, test.LocalName, StringComparison.Ordinal));
            }
        }
        return false;
    }

    internal static XdmSequence EvaluateArithmetic(XPath2BinaryOp op, XdmSequence leftSeq, XdmSequence rightSeq, TimeSpan implicitTimezone, XPath2ExecutionState? state = null)
    {
        if (leftSeq.Count == 0 || rightSeq.Count == 0)
            return XdmSequence.Empty;
        if (leftSeq.Count != 1 || rightSeq.Count != 1)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Arithmetic operands must be singleton sequences.");

        XdmItem l = leftSeq[0].Atomize(state);
        XdmItem r = rightSeq[0].Atomize(state);
        XdmAtomicType tl = l.AtomicType!.Value;
        XdmAtomicType tr = r.AtomicType!.Value;

        // UntypedAtomic promotes to xs:double in arithmetic per W3C XPath 2.0 §3.4.
        if (tl == XdmAtomicType.UntypedAtomic) { l = XdmItem.FromDouble(l.AsDouble()); tl = XdmAtomicType.Double; }
        if (tr == XdmAtomicType.UntypedAtomic) { r = XdmItem.FromDouble(r.AsDouble()); tr = XdmAtomicType.Double; }

        // Numeric arithmetic
        if (XdmItem.IsNumericType(tl) && XdmItem.IsNumericType(tr))
            return XdmSequence.Singleton(EvaluateNumericOp(op, l, tl, r, tr));

        // Temporal / duration arithmetic
        return XdmSequence.Singleton(EvaluateTemporalOp(op, l, tl, r, tr, implicitTimezone));
    }

    private static XdmItem EvaluateNumericOp(XPath2BinaryOp op, XdmItem l, XdmAtomicType tl, XdmItem r, XdmAtomicType tr)
    {
        if (op == XPath2BinaryOp.IDiv)
        {
            if (tl == XdmAtomicType.Double || tr == XdmAtomicType.Double)
            {
                double ld = l.AsDouble();
                double rd = r.AsDouble();
                if (rd == 0.0) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0001", "Integer division by zero.");
                double q = ld / rd;
                if (double.IsNaN(q) || double.IsInfinity(q)) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", "idiv overflow or NaN.");
                return XdmItem.FromInteger(checked((long)Math.Truncate(q)));
            }
            decimal ldec = l.AsDecimal();
            decimal rdec = r.AsDecimal();
            if (rdec == 0m) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0001", "Integer division by zero.");
            try { return XdmItem.FromInteger(checked((long)decimal.Truncate(ldec / rdec))); }
            catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex); }
        }

        if (tl == XdmAtomicType.Double || tr == XdmAtomicType.Double)
        {
            double a = l.AsDouble();
            double b = r.AsDouble();
            return XdmItem.FromDouble(op switch
            {
                XPath2BinaryOp.Add => a + b,
                XPath2BinaryOp.Sub => a - b,
                XPath2BinaryOp.Mul => a * b,
                XPath2BinaryOp.Div => a / b,
                XPath2BinaryOp.Mod => a % b,
                _ => throw new InvalidOperationException(),
            });
        }

        if (tl == XdmAtomicType.Float || tr == XdmAtomicType.Float)
        {
            float a = l.AsFloat();
            float b = r.AsFloat();
            return XdmItem.FromFloat(op switch
            {
                XPath2BinaryOp.Add => a + b,
                XPath2BinaryOp.Sub => a - b,
                XPath2BinaryOp.Mul => a * b,
                XPath2BinaryOp.Div => a / b,
                XPath2BinaryOp.Mod => a % b,
                _ => throw new InvalidOperationException(),
            });
        }

        // Exact integer / decimal arithmetic
        if (tl == XdmAtomicType.Integer && tr == XdmAtomicType.Integer && op != XPath2BinaryOp.Div)
        {
            long a = l.AsInteger();
            long b = r.AsInteger();
            try
            {
                return op switch
                {
                    XPath2BinaryOp.Add => XdmItem.FromInteger(checked(a + b)),
                    XPath2BinaryOp.Sub => XdmItem.FromInteger(checked(a - b)),
                    XPath2BinaryOp.Mul => XdmItem.FromInteger(checked(a * b)),
                    XPath2BinaryOp.Mod => b == 0 ? throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0001", "Modulo by zero.") : XdmItem.FromInteger(a % b),
                    _ => throw new InvalidOperationException(),
                };
            }
            catch (OverflowException)
            {
                // Promote arbitrary-precision xs:integer overflow into exact decimal where representable.
            }
        }

        decimal da = l.AsDecimal();
        decimal db = r.AsDecimal();
        try
        {
            return op switch
            {
                XPath2BinaryOp.Add => XdmItem.FromDecimal(da + db),
                XPath2BinaryOp.Sub => XdmItem.FromDecimal(da - db),
                XPath2BinaryOp.Mul => XdmItem.FromDecimal(da * db),
                XPath2BinaryOp.Div => db == 0m ? throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0001", "Division by zero.") : XdmItem.FromDecimal(da / db),
                XPath2BinaryOp.Mod => db == 0m ? throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0001", "Modulo by zero.") : XdmItem.FromDecimal(da % db),
                _ => throw new InvalidOperationException(),
            };
        }
        catch (OverflowException ex)
        {
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex);
        }
    }

    private static bool IsSubDuration(XdmAtomicType t) =>
        t is XdmAtomicType.YearMonthDuration or XdmAtomicType.DayTimeDuration;

    private static XdmItem MultiplyDuration(XdmDuration dur, XdmItem num, XdmAtomicType numType)
    {
        if (numType is XdmAtomicType.Double or XdmAtomicType.Float)
        {
            double d = num.AsDouble();
            if (double.IsNaN(d))
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOCA0005", "Cannot multiply duration by NaN.");
            if (double.IsInfinity(d))
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0002", "Duration overflow multiplying by Infinity.");
            try
            {
                return XdmItem.FromDuration(dur * (decimal)d);
            }
            catch (OverflowException ex)
            {
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0002", ex.Message, innerException: ex);
            }
        }

        try
        {
            return XdmItem.FromDuration(dur * num.AsDecimal());
        }
        catch (OverflowException ex)
        {
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0002", ex.Message, innerException: ex);
        }
    }

    private static XdmItem DivideDuration(XdmDuration dur, XdmItem num, XdmAtomicType numType)
    {
        XdmDuration zero = dur.Kind == XdmAtomicType.YearMonthDuration
            ? XdmDuration.FromMonths(0)
            : XdmDuration.FromSeconds(0m);

        if (numType is XdmAtomicType.Double or XdmAtomicType.Float)
        {
            double d = num.AsDouble();
            if (double.IsNaN(d))
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOCA0005", "Cannot divide duration by NaN.");
            if (d == 0.0)
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0002", "Duration division by zero.");
            if (double.IsInfinity(d))
                return XdmItem.FromDuration(zero);
            decimal dec;
            try
            {
                dec = (decimal)d;
            }
            catch (OverflowException)
            {
                return XdmItem.FromDuration(zero);
            }
            if (dec == 0m)
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0002", "Duration overflow dividing by subnormal scalar.");
            try
            {
                return XdmItem.FromDuration(dur / dec);
            }
            catch (OverflowException ex)
            {
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0002", ex.Message, innerException: ex);
            }
        }

        decimal divisor = num.AsDecimal();
        if (divisor == 0m)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0002", "Duration division by zero.");
        try
        {
            return XdmItem.FromDuration(dur / divisor);
        }
        catch (OverflowException ex)
        {
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0002", ex.Message, innerException: ex);
        }
    }

    private static XdmItem EvaluateTemporalOp(XPath2BinaryOp op, XdmItem l, XdmAtomicType tl, XdmItem r, XdmAtomicType tr, TimeSpan implicitTimezone)
    {
        if (op == XPath2BinaryOp.Add)
        {
            try
            {
                if (tl == XdmAtomicType.Date && IsSubDuration(tr)) return XdmItem.FromDate(l.AsDate() + r.AsDuration());
                if (IsSubDuration(tl) && tr == XdmAtomicType.Date) return XdmItem.FromDate(r.AsDate() + l.AsDuration());
                if (tl == XdmAtomicType.DateTime && IsSubDuration(tr)) return XdmItem.FromDateTime(l.AsDateTime() + r.AsDuration());
                if (IsSubDuration(tl) && tr == XdmAtomicType.DateTime) return XdmItem.FromDateTime(r.AsDateTime() + l.AsDuration());
                if (tl == XdmAtomicType.Time && tr == XdmAtomicType.DayTimeDuration) return XdmItem.FromTime(l.AsTime() + r.AsDuration());
                if (tl == XdmAtomicType.DayTimeDuration && tr == XdmAtomicType.Time) return XdmItem.FromTime(r.AsTime() + l.AsDuration());
            }
            catch (Exception ex) when (ex is OverflowException or ArgumentOutOfRangeException)
            {
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0001", ex.Message, innerException: ex);
            }

            if ((tl == XdmAtomicType.YearMonthDuration && tr == XdmAtomicType.YearMonthDuration) ||
                (tl == XdmAtomicType.DayTimeDuration && tr == XdmAtomicType.DayTimeDuration))
            {
                try { return XdmItem.FromDuration(l.AsDuration() + r.AsDuration()); }
                catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0002", ex.Message, innerException: ex); }
            }
        }
        else if (op == XPath2BinaryOp.Sub)
        {
            try
            {
                if (tl == XdmAtomicType.Date && IsSubDuration(tr)) return XdmItem.FromDate(l.AsDate() - r.AsDuration());
                if (tl == XdmAtomicType.DateTime && IsSubDuration(tr)) return XdmItem.FromDateTime(l.AsDateTime() - r.AsDuration());
                if (tl == XdmAtomicType.Time && tr == XdmAtomicType.DayTimeDuration) return XdmItem.FromTime(l.AsTime() - r.AsDuration());
            }
            catch (Exception ex) when (ex is OverflowException or ArgumentOutOfRangeException)
            {
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0001", ex.Message, innerException: ex);
            }

            try
            {
                if (tl == XdmAtomicType.Date && tr == XdmAtomicType.Date) return XdmItem.FromDuration(l.AsDate().Subtract(r.AsDate(), implicitTimezone));
                if (tl == XdmAtomicType.DateTime && tr == XdmAtomicType.DateTime) return XdmItem.FromDuration(l.AsDateTime().Subtract(r.AsDateTime(), implicitTimezone));
                if (tl == XdmAtomicType.Time && tr == XdmAtomicType.Time) return XdmItem.FromDuration(l.AsTime().Subtract(r.AsTime(), implicitTimezone));
                if ((tl == XdmAtomicType.YearMonthDuration && tr == XdmAtomicType.YearMonthDuration) ||
                    (tl == XdmAtomicType.DayTimeDuration && tr == XdmAtomicType.DayTimeDuration))
                    return XdmItem.FromDuration(l.AsDuration() - r.AsDuration());
            }
            catch (OverflowException ex)
            {
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0002", ex.Message, innerException: ex);
            }
        }
        else if (op == XPath2BinaryOp.Mul)
        {
            if (IsSubDuration(tl) && XdmItem.IsNumericType(tr))
                return MultiplyDuration(l.AsDuration(), r, tr);
            if (XdmItem.IsNumericType(tl) && IsSubDuration(tr))
                return MultiplyDuration(r.AsDuration(), l, tl);
        }
        else if (op == XPath2BinaryOp.Div)
        {
            if (IsSubDuration(tl) && XdmItem.IsNumericType(tr))
                return DivideDuration(l.AsDuration(), r, tr);
            if (tl == XdmAtomicType.YearMonthDuration && tr == XdmAtomicType.YearMonthDuration)
            {
                long denom = r.AsDuration().TotalMonths;
                if (denom == 0) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0001", "Duration division by zero.");
                return XdmItem.FromDecimal((decimal)l.AsDuration().TotalMonths / denom);
            }
            if (tl == XdmAtomicType.DayTimeDuration && tr == XdmAtomicType.DayTimeDuration)
            {
                decimal denom = r.AsDuration().TotalSeconds;
                if (denom == 0m) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0001", "Duration division by zero.");
                try { return XdmItem.FromDecimal(l.AsDuration().TotalSeconds / denom); }
                catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex); }
            }
        }

        throw new XmlXPathException(
            XmlXPathFailureKind.InvalidType,
            "XPTY0004",
            string.Create(CultureInfo.InvariantCulture, $"Operator {op} is not defined for operand types {tl} and {tr}."));
    }

    internal static XdmSequence EvaluateComparison(XPath2BinaryOp op, XdmSequence left, XdmSequence right, TimeSpan implicitTimezone, XPath2ExecutionState? state = null)
    {
        // Node comparisons (is, <<, >>)
        if (op is XPath2BinaryOp.NodeIs or XPath2BinaryOp.NodeBefore or XPath2BinaryOp.NodeAfter)
        {
            if (left.Count == 0 || right.Count == 0)
                return XdmSequence.Empty;
            if (left.Count != 1 || right.Count != 1)
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Node comparison requires singleton operands.");
            XmlXPathNode a = left[0].AsNode();
            XmlXPathNode b = right[0].AsNode();
            return XdmSequence.Singleton(XdmItem.FromBoolean(op switch
            {
                XPath2BinaryOp.NodeIs => a.Equals(b),
                XPath2BinaryOp.NodeBefore => CompareNodeOrder(a, b) < 0,
                XPath2BinaryOp.NodeAfter => CompareNodeOrder(a, b) > 0,
                _ => false,
            }));
        }

        // Value comparisons (eq, ne, lt, le, gt, ge)
        if (op is >= XPath2BinaryOp.ValEq and <= XPath2BinaryOp.ValGe)
        {
            if (left.Count == 0 || right.Count == 0)
                return XdmSequence.Empty;
            if (left.Count != 1 || right.Count != 1)
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Value comparison requires singleton operands.");

            XdmItem a = left[0].Atomize(state);
            XdmItem b = right[0].Atomize(state);
            // In value comparison, xs:untypedAtomic is cast to xs:string.
            if (a.AtomicType == XdmAtomicType.UntypedAtomic) a = XdmItem.FromString(a.StringValue);
            if (b.AtomicType == XdmAtomicType.UntypedAtomic) b = XdmItem.FromString(b.StringValue);

            return XdmSequence.Singleton(XdmItem.FromBoolean(CompareAtomics(op - 6, a, b, implicitTimezone)));
        }

        // General comparisons (=, !=, <, <=, >, >=): existential quantification over pairs
        if (left.Count == 0 || right.Count == 0)
            return XdmSequence.Singleton(XdmItem.FromBoolean(false));

        if (left.Count == 1)
        {
            XdmItem a = left[0].Atomize(state);
            for (int j = 0; j < right.Count; j++)
            {
                state?.ChargeSteps();
                XdmItem b = right[j].Atomize(state);
                if (CompareGeneralPair(op, a, b, implicitTimezone))
                    return XdmSequence.Singleton(XdmItem.FromBoolean(true));
            }
            return XdmSequence.Singleton(XdmItem.FromBoolean(false));
        }

        // Pre-atomize right once before the outer loop to prevent O(L * R) repeated node atomizations.
        bool rightHasNode = false;
        for (int j = 0; j < right.Count; j++)
        {
            if (right[j].IsNode)
            {
                rightHasNode = true;
                break;
            }
        }

        if (!rightHasNode)
        {
            for (int i = 0; i < left.Count; i++)
            {
                XdmItem a = left[i].Atomize(state);
                for (int j = 0; j < right.Count; j++)
                {
                    state?.ChargeSteps();
                    if (CompareGeneralPair(op, a, right[j], implicitTimezone))
                        return XdmSequence.Singleton(XdmItem.FromBoolean(true));
                }
            }
            return XdmSequence.Singleton(XdmItem.FromBoolean(false));
        }

        state?.CheckSequenceLength(right.Count);
        List<XdmItem>? pooledRight = state?.RentItemList();
        XdmItem[]? fallbackRight = pooledRight is null ? new XdmItem[right.Count] : null;
        try
        {
            if (pooledRight is not null)
            {
                if (pooledRight.Capacity < right.Count)
                    pooledRight.Capacity = Math.Min(right.Count, 1024);
                for (int j = 0; j < right.Count; j++)
                {
                    state!.ChargeSteps();
                    pooledRight.Add(right[j].Atomize(state));
                }
            }
            else
            {
                for (int j = 0; j < right.Count; j++)
                    fallbackRight![j] = right[j].Atomize(state);
            }

            for (int i = 0; i < left.Count; i++)
            {
                XdmItem a = left[i].Atomize(state);
                for (int j = 0; j < right.Count; j++)
                {
                    state?.ChargeSteps();
                    XdmItem b = pooledRight is not null ? pooledRight[j] : fallbackRight![j];
                    if (CompareGeneralPair(op, a, b, implicitTimezone))
                        return XdmSequence.Singleton(XdmItem.FromBoolean(true));
                }
            }
            return XdmSequence.Singleton(XdmItem.FromBoolean(false));
        }
        finally
        {
            if (pooledRight is not null)
                state!.ReturnItemList(pooledRight);
        }
    }

    private static bool CompareGeneralPair(XPath2BinaryOp op, XdmItem a, XdmItem b, TimeSpan implicitTimezone)
    {
        XdmAtomicType ta = a.AtomicType!.Value;
        XdmAtomicType tb = b.AtomicType!.Value;

        if (ta == XdmAtomicType.UntypedAtomic && tb == XdmAtomicType.UntypedAtomic)
        {
            a = XdmItem.FromString(a.StringValue);
            b = XdmItem.FromString(b.StringValue);
        }
        else if (ta == XdmAtomicType.UntypedAtomic)
        {
            a = CoerceUntypedTo(a.StringValue, tb);
        }
        else if (tb == XdmAtomicType.UntypedAtomic)
        {
            b = CoerceUntypedTo(b.StringValue, ta);
        }

        return CompareAtomics(op, a, b, implicitTimezone);
    }

    private static XdmItem CoerceUntypedTo(string text, XdmAtomicType target)
    {
        try
        {
            return target switch
            {
                XdmAtomicType.String => XdmItem.FromString(text),
                XdmAtomicType.AnyUri => XdmItem.FromAnyUri(text),
                XdmAtomicType.Boolean => XdmItem.FromBoolean(CastToBoolean(XdmItem.FromUntypedAtomic(text), XdmAtomicType.UntypedAtomic)),
                XdmAtomicType.Double => XdmItem.FromDouble(XdmItem.ParseDouble(text)),
                XdmAtomicType.Float => XdmItem.FromFloat(XdmItem.ParseFloat(text)),
                XdmAtomicType.Decimal => XdmItem.FromDecimal(XdmItem.ParseDecimal(text)),
                // Intentionally coerce via exact decimal (instead of xs:double) when comparing untypedAtomic against xs:integer
                // to avoid binary floating-point drift in financial/Schematron rules.
                XdmAtomicType.Integer => XdmItem.FromDecimal(XdmItem.ParseDecimal(text)),
                XdmAtomicType.Date => XdmItem.FromDate(XdmDate.Parse(text)),
                XdmAtomicType.DateTime => XdmItem.FromDateTime(XdmDateTime.Parse(text)),
                XdmAtomicType.Time => XdmItem.FromTime(XdmTime.Parse(text)),
                XdmAtomicType.Duration or XdmAtomicType.YearMonthDuration or XdmAtomicType.DayTimeDuration =>
                    TryParseDurationForTarget(text, target, out XdmDuration dur)
                        ? XdmItem.FromDuration(dur)
                        : throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", "Cannot cast value to duration type."),
                _ => XdmItem.FromString(text),
            };
        }
        catch (FormatException ex)
        {
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0001", ex.Message, innerException: ex);
        }
    }

    private static bool CompareAtomics(XPath2BinaryOp genOp, XdmItem a, XdmItem b, TimeSpan implicitTimezone)
    {
        XdmAtomicType ta = a.AtomicType!.Value;
        XdmAtomicType tb = b.AtomicType!.Value;

        if (XdmItem.IsNumericType(ta) && XdmItem.IsNumericType(tb))
        {
            if (ta == XdmAtomicType.Double || tb == XdmAtomicType.Double)
            {
                double da = a.AsDouble();
                double db = b.AsDouble();
                return genOp switch
                {
                    XPath2BinaryOp.GenEq => da == db,
                    XPath2BinaryOp.GenNe => da != db,
                    XPath2BinaryOp.GenLt => da < db,
                    XPath2BinaryOp.GenLe => da <= db,
                    XPath2BinaryOp.GenGt => da > db,
                    XPath2BinaryOp.GenGe => da >= db,
                    _ => false,
                };
            }
            if (ta == XdmAtomicType.Float || tb == XdmAtomicType.Float)
            {
                float fa = a.AsFloat();
                float fb = b.AsFloat();
                return genOp switch
                {
                    XPath2BinaryOp.GenEq => fa == fb,
                    XPath2BinaryOp.GenNe => fa != fb,
                    XPath2BinaryOp.GenLt => fa < fb,
                    XPath2BinaryOp.GenLe => fa <= fb,
                    XPath2BinaryOp.GenGt => fa > fb,
                    XPath2BinaryOp.GenGe => fa >= fb,
                    _ => false,
                };
            }
            return EvalOrd(genOp, a.AsDecimal().CompareTo(b.AsDecimal()));
        }

        if (XdmItem.IsStringLike(ta) && XdmItem.IsStringLike(tb))
            return EvalOrd(genOp, string.CompareOrdinal(a.StringValue, b.StringValue));

        if (ta == XdmAtomicType.Boolean && tb == XdmAtomicType.Boolean)
            return EvalOrd(genOp, a.AsBoolean().CompareTo(b.AsBoolean()));

        if (ta == XdmAtomicType.Date && tb == XdmAtomicType.Date)
            return EvalOrd(genOp, a.AsDate().CompareTo(b.AsDate(), implicitTimezone));

        if (ta == XdmAtomicType.DateTime && tb == XdmAtomicType.DateTime)
            return EvalOrd(genOp, a.AsDateTime().CompareTo(b.AsDateTime(), implicitTimezone));

        if (ta == XdmAtomicType.Time && tb == XdmAtomicType.Time)
            return EvalOrd(genOp, a.AsTime().CompareTo(b.AsTime(), implicitTimezone));

        if (XdmItem.IsDurationType(ta) && XdmItem.IsDurationType(tb))
        {
            XdmDuration da = a.AsDuration();
            XdmDuration db = b.AsDuration();
            if (genOp is XPath2BinaryOp.GenEq or XPath2BinaryOp.GenNe)
                return genOp == XPath2BinaryOp.GenEq ? da.Equals(db) : !da.Equals(db);
            if ((ta == XdmAtomicType.YearMonthDuration && tb == XdmAtomicType.YearMonthDuration) ||
                (ta == XdmAtomicType.DayTimeDuration && tb == XdmAtomicType.DayTimeDuration))
            {
                return EvalOrd(genOp, da.CompareTo(db));
            }
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidType,
                "XPTY0004",
                string.Create(CultureInfo.InvariantCulture, $"Ordering comparison is not defined for duration types {ta} and {tb}."));
        }

        if (ta == XdmAtomicType.QName && tb == XdmAtomicType.QName && genOp is XPath2BinaryOp.GenEq or XPath2BinaryOp.GenNe)
            return genOp == XPath2BinaryOp.GenEq ? a.AsQName().Equals(b.AsQName()) : !a.AsQName().Equals(b.AsQName());

        throw new XmlXPathException(
            XmlXPathFailureKind.InvalidType,
            "XPTY0004",
            string.Create(CultureInfo.InvariantCulture, $"Cannot compare {ta} and {tb}."));
    }

    internal static int CompareAtomicsForAggregate(XdmItem a, XdmItem b, TimeSpan implicitTimezone)
    {
        XdmAtomicType ta = a.AtomicType!.Value;
        XdmAtomicType tb = b.AtomicType!.Value;
        if (ta == XdmAtomicType.UntypedAtomic) { a = XdmItem.FromString(a.StringValue); ta = XdmAtomicType.String; }
        if (tb == XdmAtomicType.UntypedAtomic) { b = XdmItem.FromString(b.StringValue); tb = XdmAtomicType.String; }

        if (XdmItem.IsNumericType(ta) && XdmItem.IsNumericType(tb))
        {
            if (ta == XdmAtomicType.Double || tb == XdmAtomicType.Double)
                return a.AsDouble().CompareTo(b.AsDouble());
            if (ta == XdmAtomicType.Float || tb == XdmAtomicType.Float)
                return a.AsFloat().CompareTo(b.AsFloat());
            return a.AsDecimal().CompareTo(b.AsDecimal());
        }
        if (XdmItem.IsStringLike(ta) && XdmItem.IsStringLike(tb))
            return string.CompareOrdinal(a.StringValue, b.StringValue);
        if (ta == XdmAtomicType.Boolean && tb == XdmAtomicType.Boolean)
            return a.AsBoolean().CompareTo(b.AsBoolean());
        if (ta == XdmAtomicType.Date && tb == XdmAtomicType.Date)
            return a.AsDate().CompareTo(b.AsDate(), implicitTimezone);
        if (ta == XdmAtomicType.DateTime && tb == XdmAtomicType.DateTime)
            return a.AsDateTime().CompareTo(b.AsDateTime(), implicitTimezone);
        if (ta == XdmAtomicType.Time && tb == XdmAtomicType.Time)
            return a.AsTime().CompareTo(b.AsTime(), implicitTimezone);
        if (XdmItem.IsDurationType(ta) && XdmItem.IsDurationType(tb))
        {
            if ((ta == XdmAtomicType.YearMonthDuration && tb == XdmAtomicType.YearMonthDuration) ||
                (ta == XdmAtomicType.DayTimeDuration && tb == XdmAtomicType.DayTimeDuration))
            {
                return a.AsDuration().CompareTo(b.AsDuration());
            }
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidType,
                "FORG0006",
                string.Create(CultureInfo.InvariantCulture, $"Duration values of type {ta} and {tb} are not orderable."));
        }

        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0006", string.Create(CultureInfo.InvariantCulture, $"Values of type {ta} and {tb} are not orderable."));
    }

    internal static int CompareNodeOrder(XmlXPathNode a, XmlXPathNode b)
    {
        if (ReferenceEquals(a.OwnerDocument, b.OwnerDocument))
            return a.CompareTo(b);
        return GetDocumentOrderId(a.OwnerDocument).CompareTo(GetDocumentOrderId(b.OwnerDocument));
    }

    private static long GetDocumentOrderId(XmlXPathDocument doc)
    {
        StrongBox<long> box = s_documentOrderIds.GetValue(doc, static _ => new StrongBox<long>(Interlocked.Increment(ref s_nextDocumentOrderId)));
        return box.Value;
    }

    private static bool EvalOrd(XPath2BinaryOp genOp, int cmp) => genOp switch
    {
        XPath2BinaryOp.GenEq => cmp == 0,
        XPath2BinaryOp.GenNe => cmp != 0,
        XPath2BinaryOp.GenLt => cmp < 0,
        XPath2BinaryOp.GenLe => cmp <= 0,
        XPath2BinaryOp.GenGt => cmp > 0,
        XPath2BinaryOp.GenGe => cmp >= 0,
        _ => false,
    };
}
