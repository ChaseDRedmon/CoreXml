using System.Globalization;
using System.Text;
using System.Text.Xml.Schema.Datatypes;
using System.Text.Xml.Schema.Model;

namespace System.Text.Xml.Schema.Engine;

/// <summary>
/// Pushdown streaming XSD 1.0 instance validation state machine fed token-by-token from <see cref="Utf8XmlReader"/>.
/// Holds zero <see langword="ref struct"/> references so async <see cref="System.IO.Stream"/> and
/// <see cref="System.IO.Pipelines.PipeReader"/> loops can suspend across chunk boundaries cleanly.
/// </summary>
internal sealed class StreamingValidationState : IDisposable
{
    private sealed class ElementFrame
    {
        internal XsdQName Name { get; init; }
        internal int SiblingIndex { get; init; }
        internal CompiledElementDecl? Decl { get; set; }
        internal CompiledType? EffectiveType { get; set; }
        internal ContentModelValidator? ContentValidator { get; set; }
        internal bool SkipSubtree { get; set; }
        internal bool IsNilled { get; set; }
        internal bool SawChildElement { get; set; }
        internal bool SawNonWhitespaceText { get; set; }
        internal StringBuilder? TextBuffer { get; set; }
        internal Dictionary<XsdQName, int>? ChildCounts { get; set; }
        internal long StartOffset { get; init; }
    }

    private readonly struct BufferedAttribute(string prefix, string localName, string value, long byteOffset)
    {
        internal readonly string Prefix = prefix;
        internal readonly string LocalName = localName;
        internal readonly string Value = value;
        internal readonly long ByteOffset = byteOffset;
    }

    private readonly CompiledSchemaIndex _schema;
    private readonly XmlSchemaValidationOptions _options;
    private readonly Utf8XmlNamespaceResolver _namespaces = new();
    private readonly IdentityConstraintTracker _identity;
    private readonly List<ElementFrame> _stack = new(16);
    private readonly List<BufferedAttribute> _pendingAttrs = new(8);
    private readonly List<XmlSchemaValidationDiagnostic> _diagnostics = [];
    private readonly Utf8LineTracker _lineTracker = new();

    private bool _inStartTag;
    private string _pendingElemPrefix = string.Empty;
    private string _pendingElemLocal = string.Empty;
    private long _pendingElemOffset;
    private bool _rootSeen;
    private bool _truncated;
    private long _currentTokenOffset;
    private long _chunkBaseOffset;
    private bool _hasByteSource;

    internal StreamingValidationState(CompiledSchemaIndex schema, XmlSchemaValidationOptions options)
    {
        _schema = schema;
        _options = options;
        _identity = new IdentityConstraintTracker(options.MaxIdentityKeyCount);
    }

    internal bool ShouldStopEarly => _truncated;

    internal void MarkHasByteSource() => _hasByteSource = true;

    internal void AdvanceChunkLineInfo(ReadOnlySpan<byte> chunk)
    {
        if (_options.CollectLineInfo)
            _lineTracker.AdvanceChunk(chunk);
        _chunkBaseOffset += chunk.Length;
    }

    internal void ConsumeToken(ref Utf8XmlReader reader, ReadOnlySpan<byte> currentChunk, long baseOffset)
    {
        if (_truncated)
            return;

        _currentTokenOffset = baseOffset + reader.BytesConsumed;
        XmlTokenType token = reader.TokenType;

        if (_inStartTag && token != XmlTokenType.Attribute)
            CommitStartTag(currentChunk);

        if (_truncated)
            return;

        switch (token)
        {
            case XmlTokenType.StartElement:
                BeginStartTag(reader.GetPrefix(), reader.GetLocalName(), _currentTokenOffset, currentChunk);
                break;

            case XmlTokenType.Attribute:
                BufferAttribute(ref reader, _currentTokenOffset);
                break;

            case XmlTokenType.EndElement:
                EndElement(currentChunk);
                break;

            case XmlTokenType.Text:
            case XmlTokenType.CData:
                OnCharacterData(reader.GetString(), isWhitespace: false, currentChunk);
                break;

            case XmlTokenType.Whitespace:
                OnCharacterData(reader.GetString(), isWhitespace: true, currentChunk);
                break;
        }
    }

    internal void RecordFatalSyntaxOrLimitError(XmlSchemaErrorCode code, string message, long byteOffset, string rule, ReadOnlySpan<byte> currentChunk)
    {
        EmitDiagnostic(XmlSchemaSeverity.Error, code, message, BuildCurrentPath(), byteOffset, rule, currentChunk);
        _truncated = true;
    }

    internal XmlSchemaValidationResult Complete()
    {
        if (!_truncated)
        {
            if (_inStartTag)
                CommitStartTag(ReadOnlySpan<byte>.Empty);
            if (_options.ValidateIdConstraints)
            {
                _identity.VerifyEndOfDocument((code, msg, rule, path, off) =>
                    EmitDiagnostic(XmlSchemaSeverity.Error, code, msg, path, off, rule, ReadOnlySpan<byte>.Empty));
            }
        }

        if (_diagnostics.Count == 0 && !_truncated)
            return XmlSchemaValidationResult.Valid;
        return new XmlSchemaValidationResult(_diagnostics, _truncated);
    }

    public void Dispose() => _namespaces.Dispose();

    private void BeginStartTag(string prefix, string localName, long offset, ReadOnlySpan<byte> currentChunk)
    {
        if (_stack.Count >= _options.MaxDepth)
        {
            EmitDiagnostic(
                XmlSchemaSeverity.Error,
                XmlSchemaErrorCode.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"XML element nesting depth exceeded MaxDepth ({_options.MaxDepth})."),
                BuildCurrentPath(),
                offset,
                "stx-limit-max-depth",
                currentChunk);
            _truncated = true;
            return;
        }

        _namespaces.PushScope();
        _inStartTag = true;
        _pendingElemPrefix = prefix;
        _pendingElemLocal = localName;
        _pendingElemOffset = offset;
        _pendingAttrs.Clear();
    }

    private void BufferAttribute(ref Utf8XmlReader reader, long offset)
    {
        ReadOnlySpan<byte> prefixUtf8 = reader.PrefixSpan;
        ReadOnlySpan<byte> localUtf8 = reader.LocalNameSpan;
        string value = reader.GetString();

        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefixUtf8, localUtf8, out ReadOnlySpan<byte> declaredPrefix))
        {
            _namespaces.Declare(declaredPrefix, value.AsSpan());
            return;
        }

        string prefix = prefixUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(prefixUtf8);
        string local = Encoding.UTF8.GetString(localUtf8);
        _pendingAttrs.Add(new BufferedAttribute(prefix, local, value, offset));
    }

    private void CommitStartTag(ReadOnlySpan<byte> currentChunk)
    {
        _inStartTag = false;

        bool elemPrefixBound = TryResolveNamespace(_pendingElemPrefix, isAttribute: false, out string elemNs);
        var elemName = new XsdQName(elemNs, _pendingElemLocal);

        ElementFrame? parent = _stack.Count > 0 ? _stack[^1] : null;
        int siblingIndex = 1;
        if (parent is not null)
        {
            parent.SawChildElement = true;
            parent.ChildCounts ??= [];
            parent.ChildCounts.TryGetValue(elemName, out int prev);
            siblingIndex = prev + 1;
            parent.ChildCounts[elemName] = siblingIndex;
        }

        var frame = new ElementFrame
        {
            Name = elemName,
            SiblingIndex = siblingIndex,
            StartOffset = _pendingElemOffset,
        };
        _stack.Add(frame);
        string currentPath = BuildCurrentPath();

        if (!elemPrefixBound)
        {
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.XmlSyntaxError, $"Unbound XML namespace prefix '{_pendingElemPrefix}' on element '{_pendingElemLocal}'.", currentPath, _pendingElemOffset, "xml-ns-prefix", currentChunk);
            frame.SkipSubtree = true;
            return;
        }

        // Determine element declaration & skip mode
        if (parent is null)
        {
            if (_rootSeen)
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedElement, $"Unexpected second root element '{elemName}'.", currentPath, _pendingElemOffset, "cvc-elt.1", currentChunk);
                frame.SkipSubtree = true;
                return;
            }
            _rootSeen = true;

            if (_schema.GlobalElements.TryGetValue(elemName, out CompiledElementDecl? rootDecl))
            {
                frame.Decl = rootDecl;
            }
            else
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnknownRootElement, $"No global xs:element declaration matches root element '{elemName}'.", currentPath, _pendingElemOffset, "cvc-elt.1", currentChunk);
                frame.SkipSubtree = true;
                return;
            }
        }
        else if (parent.SkipSubtree)
        {
            frame.SkipSubtree = true;
            return;
        }
        else
        {
            if (parent.IsNilled)
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.NilViolation, $"Element '{parent.Name}' has xsi:nil='true' and cannot contain child element '{elemName}'.", currentPath, _pendingElemOffset, "cvc-elt.3.2.1", currentChunk);
                frame.SkipSubtree = true;
                return;
            }

            if (parent.ContentValidator is null)
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedElement, $"Parent element '{parent.Name}' does not allow child element '{elemName}'.", currentPath, _pendingElemOffset, "cvc-complex-type.2.1", currentChunk);
                frame.SkipSubtree = true;
                return;
            }

            ParticleMatchStatus match = parent.ContentValidator.TryConsumeElement(
                elemName,
                out CompiledElementDecl? matchedDecl,
                out CompiledWildcard? matchedWildcard,
                out string? detail);

            if (match == ParticleMatchStatus.MatchedElement)
            {
                frame.Decl = matchedDecl;
            }
            else if (match == ParticleMatchStatus.MatchedWildcard)
            {
                XsdProcessContents pc = matchedWildcard!.ProcessContents;
                if (pc == XsdProcessContents.Skip)
                {
                    frame.SkipSubtree = true;
                    return;
                }
                if (_schema.GlobalElements.TryGetValue(elemName, out CompiledElementDecl? globalDecl))
                {
                    frame.Decl = globalDecl;
                }
                else if (pc == XsdProcessContents.Strict)
                {
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedElement, $"Strict xs:any wildcard requires a global declaration for '{elemName}'.", currentPath, _pendingElemOffset, "cvc-wildcard.1", currentChunk);
                    frame.SkipSubtree = true;
                    return;
                }
                else
                {
                    frame.EffectiveType = CompiledComplexType.AnyType;
                }
            }
            else
            {
                XmlSchemaErrorCode code = match == ParticleMatchStatus.TooManyOccurrences
                    ? XmlSchemaErrorCode.TooManyElements
                    : XmlSchemaErrorCode.UnexpectedElement;
                EmitDiagnostic(XmlSchemaSeverity.Error, code, detail ?? $"Unexpected element '{elemName}'.", currentPath, _pendingElemOffset, "cvc-complex-type.2.4", currentChunk);
                frame.SkipSubtree = true;
                return;
            }
        }

        if (frame.Decl is { IsAbstract: true })
        {
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.AbstractTypeOrElement, $"Element '{elemName}' is declared abstract and cannot be instantiated directly.", currentPath, _pendingElemOffset, "cvc-elt.2", currentChunk);
        }

        _identity.OnElementStart(elemName, frame.Decl, currentPath, _pendingElemOffset);

        string? xsiTypeRaw = null;
        string? xsiNilRaw = null;
        for (int i = 0; i < _pendingAttrs.Count; i++)
        {
            BufferedAttribute ba = _pendingAttrs[i];
            if (ba.Prefix.Length == 0) continue;
            if (!TryResolveNamespace(ba.Prefix, isAttribute: true, out string attrNs)) continue;
            if (!string.Equals(attrNs, XsdBuiltInTypes.XmlSchemaInstanceNamespace, StringComparison.Ordinal))
                continue;

            if (string.Equals(ba.LocalName, "type", StringComparison.Ordinal))
                xsiTypeRaw = ba.Value;
            else if (string.Equals(ba.LocalName, "nil", StringComparison.Ordinal))
                xsiNilRaw = ba.Value;
        }

        CompiledType effectiveType = frame.Decl?.Type ?? frame.EffectiveType ?? CompiledComplexType.AnyType;

        if (xsiTypeRaw is not null)
            effectiveType = ResolveXsiType(xsiTypeRaw, frame.Decl, effectiveType, currentPath, _pendingElemOffset, currentChunk);

        if (effectiveType is CompiledComplexType { IsAbstract: true } absCt)
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.AbstractTypeOrElement, $"Type '{absCt.Name}' is abstract and cannot be instantiated without a concrete xsi:type.", currentPath, _pendingElemOffset, "cvc-type.2", currentChunk);

        if (xsiNilRaw is not null)
        {
            string normNil = XsdValueParser.NormalizeWhiteSpace(xsiNilRaw, XsdWhiteSpaceHandling.Collapse);
            if (string.Equals(normNil, "true", StringComparison.Ordinal) || string.Equals(normNil, "1", StringComparison.Ordinal))
            {
                if (frame.Decl is not { Nillable: true })
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.NilViolation, $"Element '{elemName}' is not declared nillable='true'.", currentPath, _pendingElemOffset, "cvc-elt.3.1", currentChunk);
                if (frame.Decl?.FixedValue is not null)
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.NilViolation, $"Element '{elemName}' has a fixed value and cannot be xsi:nil='true'.", currentPath, _pendingElemOffset, "cvc-elt.3.2.2", currentChunk);
                frame.IsNilled = true;
            }
            else if (!string.Equals(normNil, "false", StringComparison.Ordinal) && !string.Equals(normNil, "0", StringComparison.Ordinal))
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.NilViolation, $"Invalid xsi:nil value '{xsiNilRaw}'.", currentPath, _pendingElemOffset, "cvc-elt.3.1", currentChunk);
            }
        }

        frame.EffectiveType = effectiveType;

        ValidateAttributes(frame, effectiveType, currentPath, currentChunk);

        if (effectiveType is CompiledComplexType ct && ct.ContentModel is not null && !frame.IsNilled)
            frame.ContentValidator = new ContentModelValidator(ct.ContentModel);
    }

    private CompiledType ResolveXsiType(string rawQName, CompiledElementDecl? decl, CompiledType declaredType, string path, long offset, ReadOnlySpan<byte> currentChunk)
    {
        string trimmed = rawQName.Trim();
        int colon = trimmed.AsSpan().IndexOf(':');
        string prefix = colon < 0 ? string.Empty : trimmed[..colon];
        string local = colon < 0 ? trimmed : trimmed[(colon + 1)..];
        if (!TryResolveNamespace(prefix, isAttribute: false, out string nsUri))
        {
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.InvalidXsiType, $"xsi:type '{rawQName}' uses unbound namespace prefix '{prefix}'.", path, offset, "cvc-elt.4.2", currentChunk);
            return declaredType;
        }
        var qn = new XsdQName(nsUri, local);

        if (!_schema.GlobalTypes.TryGetValue(qn, out CompiledType? targetType))
        {
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.InvalidXsiType, $"xsi:type '{rawQName}' resolves to unknown type '{qn}'.", path, offset, "cvc-elt.4.2", currentChunk);
            return declaredType;
        }

        if (ReferenceEquals(targetType, declaredType))
            return targetType;

        XsdDerivationFlags blocked = (decl?.Block ?? XsdDerivationFlags.None) |
            (declaredType is CompiledComplexType dct ? dct.Block : XsdDerivationFlags.None);

        bool isDerived = targetType switch
        {
            CompiledComplexType targetCt => targetCt.IsDerivedFrom(declaredType, blocked),
            CompiledSimpleType targetSt => targetSt.IsDerivedFrom(declaredType),
            _ => false,
        };

        if (!isDerived)
        {
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.InvalidXsiType, $"xsi:type '{qn}' is not validly derived from declared type '{declaredType.Name}' (or derivation is blocked).", path, offset, "cvc-elt.4.3", currentChunk);
            return declaredType;
        }

        return targetType;
    }

    private void ValidateAttributes(ElementFrame frame, CompiledType effectiveType, string elementPath, ReadOnlySpan<byte> currentChunk)
    {
        CompiledComplexType? ct = effectiveType as CompiledComplexType;
        HashSet<XsdQName>? seenDeclared = ct is { Attributes.Count: > 0 } ? new HashSet<XsdQName>() : null;
        _namespaces.BeginAttributeCheck();

        for (int i = 0; i < _pendingAttrs.Count; i++)
        {
            BufferedAttribute ba = _pendingAttrs[i];
            string attrNs = string.Empty;
            if (ba.Prefix.Length != 0 && !TryResolveNamespace(ba.Prefix, isAttribute: true, out attrNs))
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.XmlSyntaxError, $"Unbound XML namespace prefix '{ba.Prefix}' on attribute '{ba.LocalName}'.", $"{elementPath}/@{ba.LocalName}", ba.ByteOffset, "xml-ns-prefix", currentChunk);
                continue;
            }
            if (!_namespaces.TryAddExpandedAttribute(attrNs.AsSpan(), ba.LocalName.AsSpan()))
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.XmlSyntaxError, $"Duplicate expanded attribute name '{{{attrNs}}}{ba.LocalName}'.", $"{elementPath}/@{ba.LocalName}", ba.ByteOffset, "xml-ns-unique-attr", currentChunk);
                continue;
            }
            var attrName = new XsdQName(attrNs, ba.LocalName);

            if (string.Equals(attrNs, XsdBuiltInTypes.XmlSchemaInstanceNamespace, StringComparison.Ordinal))
            {
                if (ba.LocalName is not ("type" or "nil" or "schemaLocation" or "noNamespaceSchemaLocation"))
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedAttribute, $"Unknown xsi attribute 'xsi:{ba.LocalName}'.", $"{elementPath}/@{ba.LocalName}", ba.ByteOffset, "cvc-complex-type.3", currentChunk);
                continue;
            }

            if (ct is null)
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedAttribute, $"Simple-typed element '{frame.Name}' cannot have attribute '{attrName}'.", $"{elementPath}/@{ba.LocalName}", ba.ByteOffset, "cvc-type.3.1.1", currentChunk);
                continue;
            }

            if (ct.Attributes.TryGetValue(attrName, out CompiledAttributeUse? attrUse))
            {
                seenDeclared?.Add(attrName);
                if (attrUse.Use == XsdAttributeUse.Prohibited)
                {
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.ProhibitedAttribute, $"Attribute '{attrName}' is prohibited on '{frame.Name}'.", $"{elementPath}/@{ba.LocalName}", ba.ByteOffset, "cvc-complex-type.3.1", currentChunk);
                    continue;
                }
                ValidateAttributeValue(attrUse, ba.Value, $"{elementPath}/@{ba.LocalName}", ba.ByteOffset, currentChunk);
            }
            else if (ct.AttributeWildcard is { } wc && wc.MatchesNamespace(attrNs))
            {
                if (wc.ProcessContents != XsdProcessContents.Skip)
                {
                    if (_schema.GlobalAttributes.TryGetValue(attrName, out CompiledAttributeUse? globalAttr))
                        ValidateAttributeValue(globalAttr, ba.Value, $"{elementPath}/@{ba.LocalName}", ba.ByteOffset, currentChunk);
                    else if (wc.ProcessContents == XsdProcessContents.Strict)
                        EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedAttribute, $"Strict xs:anyAttribute requires a global declaration for '{attrName}'.", $"{elementPath}/@{ba.LocalName}", ba.ByteOffset, "cvc-complex-type.3.2.2", currentChunk);
                }
            }
            else
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedAttribute, $"Undeclared attribute '{attrName}' is not permitted on '{frame.Name}'.", $"{elementPath}/@{ba.LocalName}", ba.ByteOffset, "cvc-complex-type.3.2.2", currentChunk);
            }
        }

        if (ct is not null)
        {
            foreach (KeyValuePair<XsdQName, CompiledAttributeUse> kv in ct.Attributes)
            {
                CompiledAttributeUse attrUse = kv.Value;
                if (seenDeclared is not null && seenDeclared.Contains(kv.Key))
                    continue;

                if (attrUse.Use == XsdAttributeUse.Required)
                {
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.MissingRequiredAttribute, $"Missing required attribute '{attrUse.Name}' on '{frame.Name}'.", elementPath, frame.StartOffset, "cvc-complex-type.4", currentChunk);
                }
                else if (attrUse.DefaultValue is not null &&
                         attrUse.Type.TryValidate(attrUse.DefaultValue, LookupPrefixString, out XsdTypedValue defVal, out _, out _))
                {
                    _identity.OnAttributeValidated(attrUse.Name, defVal);
                }
            }
        }
    }

    private void ValidateAttributeValue(CompiledAttributeUse attrUse, string rawValue, string attrPath, long offset, ReadOnlySpan<byte> currentChunk)
    {
        if (!attrUse.Type.TryValidate(rawValue, LookupPrefixString, out XsdTypedValue typed, out XmlSchemaErrorCode errCode, out string? errMsg))
        {
            XmlSchemaErrorCode reported = errCode == XmlSchemaErrorCode.InvalidSimpleValue
                ? XmlSchemaErrorCode.InvalidAttributeValue
                : errCode;
            EmitDiagnostic(XmlSchemaSeverity.Error, reported, $"Attribute '{attrUse.Name}': {errMsg}", attrPath, offset, "cvc-attribute.3", currentChunk);
            return;
        }

        if (attrUse.FixedValue is not null)
        {
            bool matches = attrUse.FixedTypedValue is { } fTyped
                ? typed.Equals(fTyped)
                : string.Equals(rawValue, attrUse.FixedValue, StringComparison.Ordinal);
            if (!matches)
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.FixedValueMismatch, $"Attribute '{attrUse.Name}' value '{rawValue}' does not match fixed value '{attrUse.FixedValue}'.", attrPath, offset, "cvc-attribute.4", currentChunk);
        }

        TrackIdIfNeeded(attrUse.Type, typed, attrPath, offset, currentChunk);
        _identity.OnAttributeValidated(attrUse.Name, typed);
    }

    private void OnCharacterData(string text, bool isWhitespace, ReadOnlySpan<byte> currentChunk)
    {
        if (_stack.Count == 0)
            return;

        ElementFrame frame = _stack[^1];
        if (frame.SkipSubtree)
            return;

        if (!isWhitespace && !string.IsNullOrWhiteSpace(text))
            frame.SawNonWhitespaceText = true;

        if (frame.IsNilled)
        {
            if (text.Length > 0)
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.NilViolation, $"Element '{frame.Name}' has xsi:nil='true' and cannot contain character data.", BuildCurrentPath(), _currentTokenOffset, "cvc-elt.3.2.1", currentChunk);
            return;
        }

        if (frame.EffectiveType is CompiledComplexType ct)
        {
            if (ct.ContentKind is CompiledContentKind.Empty or CompiledContentKind.ElementOnly)
            {
                if (!isWhitespace && !string.IsNullOrWhiteSpace(text))
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.ContentNotAllowed, $"Character content is not allowed in element '{frame.Name}' (non-mixed content).", BuildCurrentPath(), _currentTokenOffset, "cvc-complex-type.2.3", currentChunk);
                return;
            }
            if (ct.ContentKind == CompiledContentKind.Mixed)
                return;
        }

        frame.TextBuffer ??= new StringBuilder(Math.Min(text.Length, 256));
        if (frame.TextBuffer.Length + text.Length > _options.MaxElementTextChars)
        {
            EmitDiagnostic(
                XmlSchemaSeverity.Error,
                XmlSchemaErrorCode.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Element '{frame.Name}' text length exceeded MaxElementTextChars ({_options.MaxElementTextChars})."),
                BuildCurrentPath(),
                _currentTokenOffset,
                "stx-limit-element-text",
                currentChunk);
            _truncated = true;
            return;
        }
        frame.TextBuffer.Append(text);
    }

    private void EndElement(ReadOnlySpan<byte> currentChunk)
    {
        if (_stack.Count == 0)
            return;

        ElementFrame frame = _stack[^1];
        string currentPath = BuildCurrentPath();

        if (!frame.SkipSubtree)
        {
            if (frame.ContentValidator is not null && !frame.IsNilled)
            {
                if (!frame.ContentValidator.TryFinish(out string? missingDetail))
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.MissingRequiredElement, missingDetail ?? $"Missing required child elements in '{frame.Name}'.", currentPath, _currentTokenOffset, "cvc-complex-type.2.4.b", currentChunk);
            }

            CompiledSimpleType? simpleTarget = frame.EffectiveType switch
            {
                CompiledSimpleType st => st,
                CompiledComplexType { ContentKind: CompiledContentKind.Simple, SimpleContentType: { } sct } => sct,
                _ => null,
            };

            if (simpleTarget is not null && !frame.IsNilled)
            {
                string rawText = frame.TextBuffer?.ToString() ?? string.Empty;
                if (rawText.Length == 0)
                {
                    if (frame.Decl?.DefaultValue is { } defVal)
                        rawText = defVal;
                    else if (frame.Decl?.FixedValue is { } fixVal)
                        rawText = fixVal;
                }

                if (!simpleTarget.TryValidate(rawText, LookupPrefixString, out XsdTypedValue typed, out XmlSchemaErrorCode errCode, out string? errMsg))
                {
                    EmitDiagnostic(XmlSchemaSeverity.Error, errCode, $"Element '{frame.Name}': {errMsg}", currentPath, _currentTokenOffset, "cvc-datatype-valid.1.2", currentChunk);
                }
                else
                {
                    if (frame.Decl?.FixedValue is not null)
                    {
                        bool matches = frame.Decl.FixedTypedValue is { } ft
                            ? typed.Equals(ft)
                            : string.Equals(rawText, frame.Decl.FixedValue, StringComparison.Ordinal);
                        if (!matches)
                            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.FixedValueMismatch, $"Element '{frame.Name}' value '{rawText}' does not match fixed value '{frame.Decl.FixedValue}'.", currentPath, _currentTokenOffset, "cvc-elt.5.2.2.2.2", currentChunk);
                    }

                    TrackIdIfNeeded(simpleTarget, typed, currentPath, _currentTokenOffset, currentChunk);
                    _identity.OnElementValueValidated(typed, isNilled: false);
                }
            }

            if (_identity.HasActiveScopes)
            {
                (int endLine, int endCol) = ComputeLineColumn(currentChunk, _currentTokenOffset);
                _identity.OnElementEnd((code, msg, rule, path, off) =>
                    EmitDiagnosticWithPosition(XmlSchemaSeverity.Error, code, msg, path, off, rule, endLine, endCol));
            }
            else
            {
                _identity.OnElementEnd(static (_, _, _, _, _) => { });
            }
        }

        _stack.RemoveAt(_stack.Count - 1);
        _namespaces.PopScope();
    }

    private void TrackIdIfNeeded(CompiledSimpleType st, XsdTypedValue typed, string path, long offset, ReadOnlySpan<byte> currentChunk)
    {
        if (!_options.ValidateIdConstraints)
            return;

        if (st.IsIdType && typed.TextValue is { Length: > 0 } idVal)
        {
            (int line, int col) = ComputeLineColumn(currentChunk, offset);
            _identity.RegisterId(idVal, (code, msg, rule) =>
                EmitDiagnosticWithPosition(XmlSchemaSeverity.Error, code, msg, path, offset, rule, line, col));
        }
        else if (st.IsIdRefType && typed.TextValue is { Length: > 0 } refVal)
        {
            (int line, int col) = ComputeLineColumn(currentChunk, offset);
            _identity.RegisterIdRef(refVal, path, offset, (code, msg, rule) =>
                EmitDiagnosticWithPosition(XmlSchemaSeverity.Error, code, msg, path, offset, rule, line, col));
        }
        else if (st.IsIdRefsType && typed.ListItems is { Length: > 0 } items)
        {
            (int line, int col) = ComputeLineColumn(currentChunk, offset);
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i].TextValue is { Length: > 0 } itemRef)
                {
                    _identity.RegisterIdRef(itemRef, path, offset, (code, msg, rule) =>
                        EmitDiagnosticWithPosition(XmlSchemaSeverity.Error, code, msg, path, offset, rule, line, col));
                }
            }
        }
    }

    private bool TryResolveNamespace(string prefix, bool isAttribute, out string namespaceUri)
    {
        if (_namespaces.TryLookupNamespace(prefix.AsSpan(), isAttribute, out string? resolved))
        {
            namespaceUri = resolved;
            return true;
        }
        namespaceUri = string.Empty;
        return prefix.Length == 0;
    }

    private string? LookupPrefixString(string prefix) =>
        _namespaces.TryLookupNamespace(prefix.AsSpan(), isAttribute: false, out string? resolved)
            ? resolved
            : (prefix.Length == 0 ? string.Empty : null);

    private string BuildCurrentPath()
    {
        if (_stack.Count == 0)
            return "/";
        var sb = new StringBuilder(_stack.Count * 16);
        for (int i = 0; i < _stack.Count; i++)
        {
            ElementFrame f = _stack[i];
            sb.Append(CultureInfo.InvariantCulture, $"/{f.Name.LocalName}[{f.SiblingIndex}]");
        }
        return sb.ToString();
    }

    private void EmitDiagnostic(XmlSchemaSeverity severity, XmlSchemaErrorCode code, string message, string path, long byteOffset, string rule, ReadOnlySpan<byte> currentChunk)
    {
        if (_diagnostics.Count >= _options.MaxDiagnostics)
        {
            _truncated = true;
            return;
        }

        (int line, int col) = ComputeLineColumn(currentChunk, byteOffset);
        _diagnostics.Add(new XmlSchemaValidationDiagnostic(severity, code, message, line, col, byteOffset, path, rule));
    }

    private void EmitDiagnosticWithPosition(XmlSchemaSeverity severity, XmlSchemaErrorCode code, string message, string path, long byteOffset, string rule, int line, int col)
    {
        if (_diagnostics.Count >= _options.MaxDiagnostics)
        {
            _truncated = true;
            return;
        }

        _diagnostics.Add(new XmlSchemaValidationDiagnostic(severity, code, message, line, col, byteOffset, path, rule));
    }

    private (int Line, int Column) ComputeLineColumn(ReadOnlySpan<byte> currentChunk, long byteOffset)
    {
        if (!_options.CollectLineInfo || !_hasByteSource)
            return (0, 0);

        long rel = byteOffset - _chunkBaseOffset;
        if (!currentChunk.IsEmpty && rel >= 0 && rel <= currentChunk.Length)
        {
            (int baseLine, int baseCol) = _lineTracker.CurrentPosition;
            ReadOnlySpan<byte> slice = currentChunk[..(int)rel];
            while (true)
            {
                int nl = slice.IndexOf((byte)'\n');
                if (nl < 0)
                {
                    baseCol += slice.Length;
                    break;
                }
                baseLine++;
                baseCol = 1;
                slice = slice[(nl + 1)..];
            }
            return (baseLine, baseCol);
        }
        return _lineTracker.CurrentPosition;
    }
}
