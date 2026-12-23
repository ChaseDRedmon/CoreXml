using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CoreXml.Internal;
using CoreXml.Schema.Datatypes;

namespace CoreXml.Schema.Model;

internal enum CompiledSimpleVariety : byte
{
    Atomic = 0,
    List = 1,
    Union = 2,
}

internal enum CompiledContentKind : byte
{
    Empty = 0,
    Simple = 1,
    ElementOnly = 2,
    Mixed = 3,
}

internal abstract class CompiledType
{
    internal XsdQName Name { get; init; }
    internal bool IsSimple => this is CompiledSimpleType;
}

internal sealed class CompiledSimpleType : CompiledType
{
    internal static CompiledSimpleType AnySimpleType { get; } = new()
    {
        Name = new XsdQName(XsdBuiltInTypes.XmlSchemaNamespace, "anySimpleType"),
        Variety = CompiledSimpleVariety.Atomic,
        BuiltInType = XsdBuiltInType.AnySimpleType,
        WhiteSpace = XsdWhiteSpaceHandling.Preserve,
    };

    internal CompiledSimpleVariety Variety { get; init; }
    internal XsdBuiltInType BuiltInType { get; init; }
    internal CompiledSimpleType? BaseType { get; init; }
    internal XsdWhiteSpaceHandling WhiteSpace { get; init; }

    // Facets (each outer list entry is one derivation step's OR-set of patterns; all steps are ANDed)
    internal List<Regex[]> PatternSteps { get; } = [];
    internal List<XsdTypedValue>? Enumerations { get; set; }
    internal int? Length { get; set; }
    internal int? MinLength { get; set; }
    internal int? MaxLength { get; set; }
    internal XsdTypedValue? MinInclusive { get; set; }
    internal XsdTypedValue? MaxInclusive { get; set; }
    internal XsdTypedValue? MinExclusive { get; set; }
    internal XsdTypedValue? MaxExclusive { get; set; }
    internal int? TotalDigits { get; set; }
    internal int? FractionDigits { get; set; }

    // List & Union
    internal CompiledSimpleType? ItemType { get; set; }
    internal CompiledSimpleType[]? MemberTypes { get; set; }

    internal bool IsIdType => Variety == CompiledSimpleVariety.Atomic && BuiltInType == XsdBuiltInType.Id;
    internal bool IsIdRefType => Variety == CompiledSimpleVariety.Atomic && BuiltInType == XsdBuiltInType.IdRef;
    internal bool IsIdRefsType =>
        (Variety == CompiledSimpleVariety.Atomic && BuiltInType == XsdBuiltInType.IdRefs) ||
        (Variety == CompiledSimpleVariety.List && ItemType is { IsIdRefType: true });

    internal bool IsDerivedFrom(CompiledType ancestor)
    {
        if (ReferenceEquals(this, ancestor)) return true;
        if (ancestor is CompiledComplexType ct && ct.IsAnyType) return true;
        if (ancestor is not CompiledSimpleType ancSimple) return false;
        if (ancSimple.BuiltInType == XsdBuiltInType.AnySimpleType && ancSimple.BaseType is null) return true;
        CompiledSimpleType? cur = this;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, ancSimple)) return true;
            if (cur.Name == ancSimple.Name && !cur.Name.IsEmpty) return true;
            cur = cur.BaseType;
        }
        if (Variety == CompiledSimpleVariety.Atomic && ancSimple.Variety == CompiledSimpleVariety.Atomic &&
            ancSimple.BaseType is null && ancSimple.BuiltInType != XsdBuiltInType.None)
        {
            return XsdBuiltInTypes.IsDerivedFrom(BuiltInType, ancSimple.BuiltInType);
        }
        return false;
    }

    internal bool TryValidate(
        string rawText,
        Func<string, string?>? prefixLookup,
        out XsdTypedValue typedValue,
        out XmlSchemaErrorCode errorCode,
        out string? errorMessage) =>
        TryValidateCore(rawText.AsSpan(), rawText, prefixLookup, out typedValue, out errorCode, out errorMessage);

    internal bool TryValidate(
        ReadOnlySpan<char> rawText,
        Func<string, string?>? prefixLookup,
        out XsdTypedValue typedValue,
        out XmlSchemaErrorCode errorCode,
        out string? errorMessage) =>
        TryValidateCore(rawText, rawString: null, prefixLookup, out typedValue, out errorCode, out errorMessage);

    private bool TryValidateCore(
        scoped ReadOnlySpan<char> rawText,
        string? rawString,
        Func<string, string?>? prefixLookup,
        out XsdTypedValue typedValue,
        out XmlSchemaErrorCode errorCode,
        out string? errorMessage)
    {
        switch (WhiteSpace)
        {
            case XsdWhiteSpaceHandling.Preserve:
                return ValidateNormalized(rawText, rawString, rawText, rawString, prefixLookup, out typedValue, out errorCode, out errorMessage);

            case XsdWhiteSpaceHandling.Replace:
                if (rawText.IndexOfAny('\t', '\n', '\r') < 0)
                    return ValidateNormalized(rawText, rawString, rawText, rawString, prefixLookup, out typedValue, out errorCode, out errorMessage);
                return NormalizeReplaceAndValidate(rawText, rawString, prefixLookup, out typedValue, out errorCode, out errorMessage);

            default: // Collapse
                ReadOnlySpan<char> trimmed = XmlWhitespace.Trim(rawText);
                if (trimmed.IsEmpty)
                    return ValidateNormalized(rawText, rawString, ReadOnlySpan<char>.Empty, string.Empty, prefixLookup, out typedValue, out errorCode, out errorMessage);
                if (trimmed.IndexOfAny('\t', '\n', '\r') < 0 && trimmed.IndexOf("  ", StringComparison.Ordinal) < 0)
                {
                    string? normalizedString = rawString is not null && trimmed.Length == rawString.Length ? rawString : null;
                    return ValidateNormalized(rawText, rawString, trimmed, normalizedString, prefixLookup, out typedValue, out errorCode, out errorMessage);
                }
                return NormalizeCollapseAndValidate(rawText, rawString, trimmed, prefixLookup, out typedValue, out errorCode, out errorMessage);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool NormalizeReplaceAndValidate(
        scoped ReadOnlySpan<char> rawText,
        string? rawString,
        Func<string, string?>? prefixLookup,
        out XsdTypedValue typedValue,
        out XmlSchemaErrorCode errorCode,
        out string? errorMessage)
    {
        char[]? rentedNorm = null;
        StackBuffer256<char> bufStorage = default;
        Span<char> buf = rawText.Length <= 256 ? bufStorage.AsSpan() : (rentedNorm = ArrayPool<char>.Shared.Rent(rawText.Length));
        try
        {
            for (int i = 0; i < rawText.Length; i++)
            {
                char c = rawText[i];
                buf[i] = c is '\t' or '\n' or '\r' ? ' ' : c;
            }
            return ValidateNormalized(rawText, rawString, buf[..rawText.Length], normalizedString: null, prefixLookup, out typedValue, out errorCode, out errorMessage);
        }
        finally
        {
            if (rentedNorm is not null)
                ArrayPool<char>.Shared.Return(rentedNorm, clearArray: true);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool NormalizeCollapseAndValidate(
        scoped ReadOnlySpan<char> rawText,
        string? rawString,
        scoped ReadOnlySpan<char> trimmed,
        Func<string, string?>? prefixLookup,
        out XsdTypedValue typedValue,
        out XmlSchemaErrorCode errorCode,
        out string? errorMessage)
    {
        char[]? rentedNorm = null;
        StackBuffer256<char> bufStorage = default;
        Span<char> buf = trimmed.Length <= 256 ? bufStorage.AsSpan() : (rentedNorm = ArrayPool<char>.Shared.Rent(trimmed.Length));
        try
        {
            int written = 0;
            bool lastWasSpace = false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (XmlWhitespace.IsXmlWhitespace(c))
                {
                    if (!lastWasSpace)
                    {
                        buf[written++] = ' ';
                        lastWasSpace = true;
                    }
                }
                else
                {
                    buf[written++] = c;
                    lastWasSpace = false;
                }
            }
            return ValidateNormalized(rawText, rawString, buf[..written], normalizedString: null, prefixLookup, out typedValue, out errorCode, out errorMessage);
        }
        finally
        {
            if (rentedNorm is not null)
                ArrayPool<char>.Shared.Return(rentedNorm, clearArray: true);
        }
    }

    private bool ValidateNormalized(
        scoped ReadOnlySpan<char> rawText,
        string? rawString,
        scoped ReadOnlySpan<char> normalized,
        string? normalizedString,
        Func<string, string?>? prefixLookup,
        out XsdTypedValue typedValue,
        out XmlSchemaErrorCode errorCode,
        out string? errorMessage)
    {
        typedValue = default;
        errorCode = XmlSchemaErrorCode.None;
        errorMessage = null;

        // Pattern facets apply on the lexical space (normalized per whiteSpace facet)
        for (int s = 0; s < PatternSteps.Count; s++)
        {
            Regex[] group = PatternSteps[s];
            bool matchedAny = false;
            for (int p = 0; p < group.Length; p++)
            {
                try
                {
                    if (group[p].IsMatch(normalized))
                    {
                        matchedAny = true;
                        break;
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    errorCode = XmlSchemaErrorCode.LimitExceeded;
                    errorMessage = "xs:pattern evaluation timed out.";
                    return false;
                }
            }

            if (!matchedAny)
            {
                errorCode = XmlSchemaErrorCode.PatternMismatch;
                errorMessage = $"Value '{XsdValueParser.FormatDiagnosticValue(normalized)}' does not match required xs:pattern facet.";
                return false;
            }
        }

        switch (Variety)
        {
            case CompiledSimpleVariety.Atomic:
                if (!XsdValueParser.TryParseBuiltIn(BuiltInType, normalized, normalizedString, prefixLookup, out typedValue, out errorMessage))
                {
                    errorCode = XmlSchemaErrorCode.InvalidSimpleValue;
                    return false;
                }
                return CheckFacets(typedValue, out errorCode, out errorMessage);

            case CompiledSimpleVariety.List:
            {
                XsdTypedValue[] items;
                if (normalized.IsEmpty)
                {
                    items = [];
                }
                else
                {
                    int count = 0;
                    foreach (Range r in normalized.Split(' '))
                    {
                        if (!normalized[r].IsEmpty) count++;
                    }
                    items = new XsdTypedValue[count];
                    CompiledSimpleType itemType = ItemType ?? AnySimpleType;
                    int idx = 0;
                    foreach (Range r in normalized.Split(' '))
                    {
                        ReadOnlySpan<char> token = normalized[r];
                        if (token.IsEmpty) continue;
                        if (!itemType.TryValidate(token, prefixLookup, out items[idx++], out errorCode, out errorMessage))
                            return false;
                    }
                }
                typedValue = XsdTypedValue.FromList(items);
                return CheckFacets(typedValue, out errorCode, out errorMessage);
            }

            case CompiledSimpleVariety.Union:
            {
                if (MemberTypes is null || MemberTypes.Length == 0)
                {
                    errorCode = XmlSchemaErrorCode.InvalidSimpleValue;
                    errorMessage = "Union simpleType has no member types.";
                    return false;
                }

                for (int i = 0; i < MemberTypes.Length; i++)
                {
                    if (MemberTypes[i].TryValidateCore(rawText, rawString, prefixLookup, out XsdTypedValue candidate, out _, out _))
                    {
                        typedValue = candidate;
                        return CheckFacets(typedValue, out errorCode, out errorMessage);
                    }
                }

                errorCode = XmlSchemaErrorCode.InvalidSimpleValue;
                errorMessage = $"Value '{XsdValueParser.FormatDiagnosticValue(normalized)}' does not match any member type of union '{Name}'.";
                return false;
            }

            default:
                errorCode = XmlSchemaErrorCode.InvalidSimpleValue;
                errorMessage = "Unsupported simpleType variety.";
                return false;
        }
    }

    private bool CheckFacets(XsdTypedValue val, out XmlSchemaErrorCode errorCode, out string? errorMessage)
    {
        errorCode = XmlSchemaErrorCode.None;
        errorMessage = null;

        if (Length is int exactLen && val.CharacterOrByteLength != exactLen)
        {
            errorCode = XmlSchemaErrorCode.FacetViolation;
            errorMessage = string.Create(CultureInfo.InvariantCulture, $"Length {val.CharacterOrByteLength} violates xs:length={exactLen}.");
            return false;
        }
        if (MinLength is int minLen && val.CharacterOrByteLength < minLen)
        {
            errorCode = XmlSchemaErrorCode.FacetViolation;
            errorMessage = string.Create(CultureInfo.InvariantCulture, $"Length {val.CharacterOrByteLength} violates xs:minLength={minLen}.");
            return false;
        }
        if (MaxLength is int maxLen && val.CharacterOrByteLength > maxLen)
        {
            errorCode = XmlSchemaErrorCode.FacetViolation;
            errorMessage = string.Create(CultureInfo.InvariantCulture, $"Length {val.CharacterOrByteLength} violates xs:maxLength={maxLen}.");
            return false;
        }

        if (XsdBuiltInTypes.IsDecimalFamily(val.PrimitiveKind))
        {
            if (TotalDigits is int td && val.DecimalValue.TotalDigits > td)
            {
                errorCode = XmlSchemaErrorCode.FacetViolation;
                errorMessage = string.Create(CultureInfo.InvariantCulture, $"totalDigits {val.DecimalValue.TotalDigits} exceeds xs:totalDigits={td}.");
                return false;
            }
            if (FractionDigits is int fd && val.DecimalValue.FractionDigits > fd)
            {
                errorCode = XmlSchemaErrorCode.FacetViolation;
                errorMessage = string.Create(CultureInfo.InvariantCulture, $"fractionDigits {val.DecimalValue.FractionDigits} exceeds xs:fractionDigits={fd}.");
                return false;
            }
        }

        if (MinInclusive is { } minInc)
        {
            int? cmp = val.TryCompareTo(minInc);
            if (cmp is null || cmp.Value < 0)
            {
                errorCode = XmlSchemaErrorCode.FacetViolation;
                errorMessage = "Value violates xs:minInclusive facet.";
                return false;
            }
        }
        if (MaxInclusive is { } maxInc)
        {
            int? cmp = val.TryCompareTo(maxInc);
            if (cmp is null || cmp.Value > 0)
            {
                errorCode = XmlSchemaErrorCode.FacetViolation;
                errorMessage = "Value violates xs:maxInclusive facet.";
                return false;
            }
        }
        if (MinExclusive is { } minExc)
        {
            int? cmp = val.TryCompareTo(minExc);
            if (cmp is null || cmp.Value <= 0)
            {
                errorCode = XmlSchemaErrorCode.FacetViolation;
                errorMessage = "Value violates xs:minExclusive facet.";
                return false;
            }
        }
        if (MaxExclusive is { } maxExc)
        {
            int? cmp = val.TryCompareTo(maxExc);
            if (cmp is null || cmp.Value >= 0)
            {
                errorCode = XmlSchemaErrorCode.FacetViolation;
                errorMessage = "Value violates xs:maxExclusive facet.";
                return false;
            }
        }

        if (Enumerations is { Count: > 0 } enums)
        {
            bool found = false;
            for (int i = 0; i < enums.Count; i++)
            {
                if (val.Equals(enums[i]))
                {
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                errorCode = XmlSchemaErrorCode.EnumerationMismatch;
                errorMessage = "Value is not permitted by xs:enumeration facet.";
                return false;
            }
        }

        return true;
    }
}

internal sealed class CompiledWildcard
{
    private readonly string _spec;
    private readonly string _targetNamespace;
    private readonly HashSet<string>? _allowedNamespaces;
    private readonly bool _allowLocal;

    internal XsdProcessContents ProcessContents { get; }

    internal CompiledWildcard(string spec, string targetNamespace, XsdProcessContents processContents)
    {
        _spec = spec.Trim();
        _targetNamespace = targetNamespace;
        ProcessContents = processContents;

        if (!string.Equals(_spec, "##any", StringComparison.Ordinal) &&
            !string.Equals(_spec, "##other", StringComparison.Ordinal))
        {
            _allowedNamespaces = new HashSet<string>(StringComparer.Ordinal);
            ReadOnlySpan<char> specSpan = _spec.AsSpan();
            foreach (Range r in specSpan.SplitAny(XmlWhitespace.CharSearchValues))
            {
                ReadOnlySpan<char> tok = specSpan[r];
                if (tok.IsEmpty)
                    continue;
                if (tok is "##targetNamespace")
                {
                    if (_targetNamespace.Length == 0) _allowLocal = true;
                    else _allowedNamespaces.Add(_targetNamespace);
                }
                else if (tok is "##local")
                {
                    _allowLocal = true;
                }
                else
                {
                    _allowedNamespaces.Add(tok.Length == _spec.Length ? _spec : tok.ToString());
                }
            }
        }
    }

    internal bool MatchesNamespace(string namespaceUri)
    {
        if (string.Equals(_spec, "##any", StringComparison.Ordinal))
            return true;
        if (string.Equals(_spec, "##other", StringComparison.Ordinal))
            return namespaceUri.Length > 0 && !string.Equals(namespaceUri, _targetNamespace, StringComparison.Ordinal);
        if (namespaceUri.Length == 0)
            return _allowLocal;
        return _allowedNamespaces is not null && _allowedNamespaces.Contains(namespaceUri);
    }

    internal bool Intersects(CompiledWildcard other)
    {
        if (string.Equals(_spec, "##any", StringComparison.Ordinal) ||
            string.Equals(other._spec, "##any", StringComparison.Ordinal))
            return true;
        if (string.Equals(_spec, "##other", StringComparison.Ordinal) &&
            string.Equals(other._spec, "##other", StringComparison.Ordinal))
            return true; // infinitely many third namespaces match both
        if (_allowedNamespaces is not null)
        {
            if (_allowLocal && other.MatchesNamespace(string.Empty)) return true;
            foreach (string ns in _allowedNamespaces)
            {
                if (other.MatchesNamespace(ns)) return true;
            }
            return false;
        }
        return other.Intersects(this);
    }
}

internal sealed class CompiledAttributeUse
{
    internal XsdQName Name { get; init; }
    internal CompiledSimpleType Type { get; init; } = CompiledSimpleType.AnySimpleType;
    internal XsdAttributeUse Use { get; init; }
    internal string? DefaultValue { get; init; }
    internal string? FixedValue { get; init; }
    internal XsdTypedValue? FixedTypedValue { get; init; }
}

internal sealed class CompiledElementDecl
{
    internal XsdQName Name { get; init; }
    internal CompiledType Type { get; set; } = CompiledComplexType.AnyType;
    internal bool Nillable { get; init; }
    internal bool IsAbstract { get; init; }
    internal string? DefaultValue { get; init; }
    internal string? FixedValue { get; init; }
    internal XsdTypedValue? FixedTypedValue { get; set; }
    internal XsdDerivationFlags Block { get; init; }
    internal XsdQName? SubstitutionGroupHead { get; init; }
    internal List<CompiledElementDecl>? SubstitutionMembers { get; set; }
    internal List<CompiledIdentityConstraint> IdentityConstraints { get; } = [];
}

internal sealed class CompiledParticle
{
    internal XsdParticleKind Kind { get; init; }
    internal uint MinOccurs { get; init; } = 1;
    internal uint MaxOccurs { get; init; } = 1;
    internal CompiledElementDecl? Element { get; init; }
    internal CompiledWildcard? Wildcard { get; init; }
    internal CompiledParticle[] Children { get; init; } = [];

    // Precomputed for O(1) deterministic matching & UPA checks
    internal bool IsNullable { get; set; }
    internal HashSet<XsdQName>? FirstElements { get; set; }
    internal List<CompiledWildcard>? FirstWildcards { get; set; }

    internal bool CanMatchStart(XsdQName name)
    {
        if (FirstElements is not null && FirstElements.Contains(name))
            return true;
        if (FirstWildcards is not null)
        {
            for (int i = 0; i < FirstWildcards.Count; i++)
            {
                if (FirstWildcards[i].MatchesNamespace(name.NamespaceUri))
                    return true;
            }
        }
        return false;
    }
}

internal sealed class CompiledComplexType : CompiledType
{
    internal static CompiledComplexType AnyType { get; } = new()
    {
        Name = new XsdQName(XsdBuiltInTypes.XmlSchemaNamespace, "anyType"),
        IsAnyType = true,
        ContentKind = CompiledContentKind.Mixed,
        AttributeWildcard = new CompiledWildcard("##any", string.Empty, XsdProcessContents.Lax),
        ContentModel = new CompiledParticle
        {
            Kind = XsdParticleKind.Wildcard,
            MinOccurs = 0,
            MaxOccurs = uint.MaxValue,
            Wildcard = new CompiledWildcard("##any", string.Empty, XsdProcessContents.Lax),
            IsNullable = true,
            FirstWildcards = [new CompiledWildcard("##any", string.Empty, XsdProcessContents.Lax)],
        },
    };

    internal bool IsAnyType { get; init; }
    internal bool IsAbstract { get; init; }
    internal XsdDerivationFlags Block { get; init; }
    internal XsdDerivationFlags Final { get; init; }
    internal CompiledType? BaseType { get; set; }
    internal XsdDerivationFlags DerivationMethod { get; set; }
    internal CompiledContentKind ContentKind { get; set; } = CompiledContentKind.Empty;
    internal CompiledSimpleType? SimpleContentType { get; set; }
    internal CompiledParticle? ContentModel { get; set; }
    internal Dictionary<XsdQName, CompiledAttributeUse> Attributes { get; } = [];
    internal CompiledWildcard? AttributeWildcard { get; set; }

    internal bool IsDerivedFrom(CompiledType ancestor, XsdDerivationFlags blocked)
    {
        if (ReferenceEquals(this, ancestor)) return true;
        if (ancestor is CompiledComplexType ct && ct.IsAnyType) return true;
        CompiledType? cur = this;
        while (cur is CompiledComplexType curCt)
        {
            if (ReferenceEquals(curCt, ancestor)) return true;
            if ((curCt.DerivationMethod & blocked) != XsdDerivationFlags.None) return false;
            cur = curCt.BaseType;
            if (cur is CompiledSimpleType st && ancestor is CompiledSimpleType)
                return st.IsDerivedFrom(ancestor);
        }
        return false;
    }
}

internal readonly struct XsdPathStep
{
    internal bool IsWildcard { get; init; }
    internal bool IsNamespaceWildcard { get; init; }
    internal bool IsAttribute { get; init; }
    internal bool IsSelf { get; init; }
    internal string NamespaceUri { get; init; }
    internal string LocalName { get; init; }

    internal bool MatchesElement(XsdQName qname)
    {
        if (IsAttribute || IsSelf) return false;
        if (IsWildcard) return true;
        if (IsNamespaceWildcard) return string.Equals(qname.NamespaceUri, NamespaceUri, StringComparison.Ordinal);
        return string.Equals(qname.LocalName, LocalName, StringComparison.Ordinal) &&
               string.Equals(qname.NamespaceUri, NamespaceUri, StringComparison.Ordinal);
    }

    internal bool MatchesAttribute(XsdQName qname)
    {
        if (!IsAttribute) return false;
        if (IsWildcard) return true;
        if (IsNamespaceWildcard) return string.Equals(qname.NamespaceUri, NamespaceUri, StringComparison.Ordinal);
        return string.Equals(qname.LocalName, LocalName, StringComparison.Ordinal) &&
               string.Equals(qname.NamespaceUri, NamespaceUri, StringComparison.Ordinal);
    }
}

internal sealed class XsdPathBranch
{
    internal bool DescendantStart { get; init; }
    internal XsdPathStep[] Steps { get; init; } = [];

    internal bool MatchesElementRelativePath(ReadOnlySpan<XsdQName> relativePath)
    {
        if (Steps.Length == 0)
            return relativePath.IsEmpty;
        if (Steps[^1].IsAttribute)
            return false;

        if (Steps.Length == 1 && Steps[0].IsSelf)
            return relativePath.IsEmpty;

        if (DescendantStart)
        {
            if (relativePath.Length < Steps.Length) return false;
            int offset = relativePath.Length - Steps.Length;
            for (int i = 0; i < Steps.Length; i++)
            {
                if (!Steps[i].MatchesElement(relativePath[offset + i]))
                    return false;
            }
            return true;
        }

        if (relativePath.Length != Steps.Length) return false;
        for (int i = 0; i < Steps.Length; i++)
        {
            if (!Steps[i].MatchesElement(relativePath[i]))
                return false;
        }
        return true;
    }

    internal bool MatchesAttributeRelativePath(ReadOnlySpan<XsdQName> relativeElemPath, XsdQName attrName)
    {
        if (Steps.Length == 0 || !Steps[^1].IsAttribute)
            return false;
        if (!Steps[^1].MatchesAttribute(attrName))
            return false;

        int elemStepCount = Steps.Length - 1;
        if (elemStepCount == 0)
            return DescendantStart || relativeElemPath.IsEmpty;

        if (DescendantStart)
        {
            if (relativeElemPath.Length < elemStepCount) return false;
            int offset = relativeElemPath.Length - elemStepCount;
            for (int i = 0; i < elemStepCount; i++)
            {
                if (!Steps[i].MatchesElement(relativeElemPath[offset + i]))
                    return false;
            }
            return true;
        }

        if (relativeElemPath.Length != elemStepCount) return false;
        for (int i = 0; i < elemStepCount; i++)
        {
            if (!Steps[i].MatchesElement(relativeElemPath[i]))
                return false;
        }
        return true;
    }
}

internal sealed class CompiledIdentityConstraint
{
    internal XsdIdentityConstraintKind Kind { get; init; }
    internal XsdQName Name { get; init; }
    internal XsdQName? ReferName { get; init; }
    internal XsdPathBranch[] SelectorBranches { get; init; } = [];
    internal XsdPathBranch[][] FieldBranches { get; init; } = [];

    internal bool MatchesSelector(ReadOnlySpan<XsdQName> relativePath)
    {
        for (int i = 0; i < SelectorBranches.Length; i++)
        {
            if (SelectorBranches[i].MatchesElementRelativePath(relativePath))
                return true;
        }
        return false;
    }

    internal int MatchFieldElement(ReadOnlySpan<XsdQName> relativeFromSelected)
    {
        for (int f = 0; f < FieldBranches.Length; f++)
        {
            XsdPathBranch[] branches = FieldBranches[f];
            for (int b = 0; b < branches.Length; b++)
            {
                if (branches[b].MatchesElementRelativePath(relativeFromSelected))
                    return f;
            }
        }
        return -1;
    }

    internal int MatchFieldAttribute(ReadOnlySpan<XsdQName> relativeFromSelected, XsdQName attrName)
    {
        for (int f = 0; f < FieldBranches.Length; f++)
        {
            XsdPathBranch[] branches = FieldBranches[f];
            for (int b = 0; b < branches.Length; b++)
            {
                if (branches[b].MatchesAttributeRelativePath(relativeFromSelected, attrName))
                    return f;
            }
        }
        return -1;
    }
}
