// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Text;

namespace System.Text.Xml.Internal.Reader;

internal sealed partial class InternalSubsetReader
{
    private async ValueTask ReadAttlistDeclarationAsync(DeclarationOrigin origin, bool asynchronous, CancellationToken cancellationToken)
    {
        await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        string elementName = await ReadQNameCoreAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        while (true)
        {
            bool separated = await SkipWhitespaceTrackedAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated ATTLIST declaration.");
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '>')
            {
                ObserveDeclarationNesting(origin);
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                return;
            }
            if (!separated) _input.Throw(ParserErrorCode.MalformedSubset, "Whitespace required between ATTLIST definitions.");
            var declarationLocation = _input.Location;
            string name = await ReadQNameCoreAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            var key = (elementName, name);
            bool firstBinding = !AttributeDeclarations.ContainsKey(key);
            List<string>? observedAllowed = _validationEvidence?.Reserve(1 + elementName.Length + name.Length) == true ? new() : null;
            var (type, allowed) = await ReadAttributeTypeAsync(firstBinding, observedAllowed, asynchronous, cancellationToken).ConfigureAwait(false);
            await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            DtdDefaultKind kind;
            string? value = null;
            IReadOnlyList<AttributeValuePart>? parts = null;
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '#')
            {
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                string keyword = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
                if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated attribute default keyword.");
                kind = keyword switch
                {
                    "REQUIRED" => DtdDefaultKind.Required,
                    "IMPLIED" => DtdDefaultKind.Implied,
                    "FIXED" => DtdDefaultKind.Fixed,
                    _ => (DtdDefaultKind)(-1)
                };
                if ((int)kind < 0) _input.Throw(ParserErrorCode.MalformedSubset, "Invalid attribute default declaration.");
                if (kind == DtdDefaultKind.Fixed)
                {
                    await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    (value, parts, _) = await ReadAttributeLiteralCoreAsync(type != DtdAttributeType.CData, EntityReferenceContext.AttributeDefault, firstBinding, asynchronous, cancellationToken, observeDefault: observedAllowed is not null).ConfigureAwait(false);
                }
            }
            else
            {
                kind = DtdDefaultKind.Default;
                (value, parts, _) = await ReadAttributeLiteralCoreAsync(type != DtdAttributeType.CData, EntityReferenceContext.AttributeDefault, firstBinding, asynchronous, cancellationToken, observeDefault: observedAllowed is not null).ConfigureAwait(false);
            }
            if (firstBinding)
                AttributeDeclarations.Add(key, new DtdAttributeDefinition(
                    elementName, name, type, kind, value, allowed, origin) { ValueParts = parts });
            if (observedAllowed is not null)
                _validationEvidence!.Add(new DtdAttributeDeclarationEvidence(elementName, name, type, kind, value,
                    parts, observedAllowed.AsReadOnly(), firstBinding, declarationLocation));
        }
    }

    private async ValueTask<(DtdAttributeType Type, IReadOnlyList<string> Allowed)> ReadAttributeTypeAsync(bool retain, List<string>? observedAllowed,
        bool asynchronous, CancellationToken cancellationToken)
    {
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '(')
        {
            if (_xml11SimpleAttributes) RejectSimpleAttributesProfile();
            return (DtdAttributeType.Enumeration, await ReadEnumerationAsync(true, retain, observedAllowed, asynchronous, cancellationToken).ConfigureAwait(false));
        }
        string token = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
        DtdAttributeType type = token switch
        {
            "CDATA" => DtdAttributeType.CData,
            "ID" => DtdAttributeType.Id,
            "IDREF" => DtdAttributeType.IdRef,
            "IDREFS" => DtdAttributeType.IdRefs,
            "ENTITY" => DtdAttributeType.Entity,
            "ENTITIES" => DtdAttributeType.Entities,
            "NMTOKEN" => DtdAttributeType.NmToken,
            "NMTOKENS" => DtdAttributeType.NmTokens,
            _ => (DtdAttributeType)(-1)
        };
        if (_xml11SimpleAttributes && type is not (DtdAttributeType.CData or DtdAttributeType.Id or
            DtdAttributeType.IdRef or DtdAttributeType.IdRefs or DtdAttributeType.NmToken or DtdAttributeType.NmTokens))
            RejectSimpleAttributesProfile();
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated attribute type.");
        if ((int)type >= 0) return (type, Array.Empty<string>());
        if (string.Equals(token, "NOTATION", StringComparison.Ordinal))
        {
            await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            return (DtdAttributeType.Notation, await ReadEnumerationAsync(false, retain, observedAllowed, asynchronous, cancellationToken).ConfigureAwait(false));
        }
        _input.Throw(ParserErrorCode.MalformedSubset, "Invalid attribute type.");
        return default;
    }

    private async ValueTask<IReadOnlyList<string>> ReadEnumerationAsync(bool nmtokens, bool retain, List<string>? observedAllowed,
        bool asynchronous, CancellationToken cancellationToken)
    {
        long openEntityId = _input.Location.EntityId;
        await ExpectAsync('(', asynchronous, cancellationToken).ConfigureAwait(false); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        var values = retain ? new List<string>() : null;
        HashSet<string>? seen = observedAllowed is not null ? new(StringComparer.Ordinal) : null;
        while (true)
        {
            var location = _input.Location;
            string token = nmtokens ? await ReadNameTokenAsync(true, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false) : await ReadNameTokenAsync(false, NameTokenContext.NotationAttributeMember, asynchronous, cancellationToken).ConfigureAwait(false);
            values?.Add(token);
            if (observedAllowed is not null && _validationEvidence!.Reserve(1 + token.Length))
            {
                if (!seen!.Add(token)) _validationEvidence.Observe(DtdDeclarationRule.DuplicateEnumerationToken, location);
                observedAllowed.Add(token);
            }
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == ')')
            {
                if (_input.Location.EntityId != openEntityId)
                    _validationEvidence?.Observe(DtdDeclarationRule.ProperGroupPeNesting, _input.Location);
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                return values is null ? Array.Empty<string>() : values.AsReadOnly();
            }
            await ExpectAsync('|', asynchronous, cancellationToken).ConfigureAwait(false); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        }
    }

    internal string ReadQName(bool bufferedContinuation = false)
    {
        if (bufferedContinuation && _input.TryReadBufferedUnprefixedName(out string? name)) return name;
        return ParserInput.Complete(ReadQNameCoreAsync(false, default, bufferedContinuation));
    }

    internal async ValueTask<string> ReadQNameAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return await ReadQNameCoreAsync(true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    private async ValueTask<string> ReadQNameCoreAsync(bool asynchronous, CancellationToken cancellationToken, bool bufferedContinuation = false)
    {
        string name = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken, bufferedContinuation).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == ':')
        {
            await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            return name + ":" + await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken, bufferedContinuation).ConfigureAwait(false);
        }
        return name;
    }

    internal string ReadAttributeLiteral(bool tokenized, EntityReferenceContext context, out IReadOnlyList<AttributeValuePart>? parts,
        out bool? tokenizedNormalizationChanged, bool retain = true)
    {
        var result = ParserInput.Complete(ReadAttributeLiteralCoreAsync(tokenized, context, retain, false, default));
        parts = result.Parts;
        tokenizedNormalizationChanged = result.TokenizedNormalizationChanged;
        return result.Value;
    }

    internal async ValueTask<(string Value, IReadOnlyList<AttributeValuePart>? Parts, bool? TokenizedNormalizationChanged)> ReadAttributeLiteralAsync(
        bool tokenized, EntityReferenceContext context, bool retain = true, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return await ReadAttributeLiteralCoreAsync(tokenized, context, retain, true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    private async ValueTask<(string Value, IReadOnlyList<AttributeValuePart>? Parts, bool? TokenizedNormalizationChanged)> ReadAttributeLiteralCoreAsync(
        bool tokenized, EntityReferenceContext context, bool retain, bool asynchronous, CancellationToken cancellationToken,
        bool observeDefault = false)
    {
        IReadOnlyList<AttributeValuePart>? parts = null;
        List<(int Offset, UnresolvedEntityReference Reference)>? references = null;
        int quote = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (quote is not ('\'' or '"'))
        {
            if (quote < 0) Truncated("Truncated attribute default.");
            _input.Throw(ParserErrorCode.MalformedSubset, "Quoted attribute value required.");
        }
        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        long openingId = _input.Location.EntityId;
        // Only ordinary CDATA attributes can use pages. Token normalization,
        // unresolved offsets and observed defaults require a contiguous builder.
        bool compact = retain && context == EntityReferenceContext.AttributeValue &&
            !tokenized && !observeDefault && !AllowUnresolvedReferences && !_input.Xml11 && !_input.InEntity;
        if (compact && (!asynchronous || !cancellationToken.IsCancellationRequested) &&
            _input.TryReadCompleteBufferedAttribute((char)quote, out string? complete))
            return (complete, null, null);
        XmlTextBuffer blocks = default;
        try
        {
            bool observing = observeDefault && _validationEvidence?.IsComplete == true;
            var value = retain || observing ? new StringBuilder() : null;
            while (true)
            {
                // Evidence-only losing defaults stop retaining immediately on the shared ceiling.
                if (observing && !_validationEvidence!.IsComplete)
                {
                    observing = false;
                    if (!retain) { value = null; references = null; }
                }
                int priorLength = value?.Length ?? 0;
                int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (ch < 0)
                {
                    if (_input.Location.EntityId != openingId) { _input.PopEntity(); continue; }
                    Truncated("Unterminated attribute value.");
                }
                if (_input.Location.EntityId == openingId && ch == quote)
                {
                    await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    if (value is null) return (string.Empty, null, null);
                    string result = tokenized ? NormalizeTokenized(value, references) : blocks.Finish(value);
                    if (references is not null)
                    {
                        var segments = new List<AttributeValuePart>();
                        int start = 0;
                        foreach (var reference in references)
                        {
                            if (reference.Offset > start) segments.Add(new(result[start..reference.Offset]));
                            string spelling = "&" + reference.Reference.Name + ";";
                            segments.Add(new(spelling, reference.Reference));
                            start = reference.Offset + spelling.Length;
                        }
                        if (start < result.Length) segments.Add(new(result[start..]));
                        parts = segments.AsReadOnly();
                    }
                    // §3.3.3: tokenization only removes U+0020 characters from the already
                    // CDATA-normalized value. No second value buffer or inferred replacement is needed.
                    bool? changed = tokenized && references is null ? result.Length != value.Length : null;
                    return (result, parts, changed);
                }
                if (ch == '<') _input.Throw(ParserErrorCode.MalformedSubset, "'<' is not permitted in an attribute value.");
                if (ch == '&')
                {
                    if ((await ReadValueReferenceCoreAsync(value, context, asynchronous, cancellationToken).ConfigureAwait(false)) is { } reference && value is not null)
                    {
                        // Charge before copying a possibly long bypassed reference spelling.
                        if (observing && !_validationEvidence!.Reserve(1 + reference.Name.Length + 2))
                        {
                            observing = false;
                            if (!retain) { value = null; references = null; }
                        }
                        if (value is not null)
                        {
                            (references ??= []).Add((value.Length, reference));
                            value.Append('&').Append(reference.Name).Append(';');
                        }
                        // The spelling was charged above, not as decoded characters below.
                        priorLength = value?.Length ?? 0;
                    }
                    if (observing) _validationEvidence!.Reserve((value?.Length ?? 0) - priorLength);
                    continue;
                }
                if (compact && _input.TryReadBufferedLiteral((char)quote, out var run))
                {
                    blocks.AppendRun(value, run);
                    continue;
                }
                bool normalized = _input.EolNormalized;
                if (ch is ' ' or '\t' or '\r' or '\n')
                {
                    await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    if (ch == '\r' && !normalized && await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '\n') await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    value?.Append(' ');
                }
                else await ReadXmlCharacterAsync(value, asynchronous, cancellationToken).ConfigureAwait(false);
                if (observing) _validationEvidence!.Reserve((value?.Length ?? 0) - priorLength);
            }
        }
        finally { blocks.Dispose(); }
    }

    private static string NormalizeTokenized(StringBuilder value, List<(int Offset, UnresolvedEntityReference Reference)>? references)
    {
        // GetChunks avoids quadratic indexed access across a large StringBuilder's chunks.
        if (references is null)
        {
            bool hasSpace = false;
            foreach (var chunk in value.GetChunks())
            {
                if (!chunk.Span.Contains(' ')) continue;
                hasSpace = true;
                break;
            }
            if (!hasSpace) return value.ToString();
        }
        var normalized = new StringBuilder(value.Length);
        bool space = false;
        int offset = 0, referenceIndex = 0;
        foreach (var chunk in value.GetChunks())
        foreach (char ch in chunk.Span)
        {
            if (references is not null && referenceIndex < references.Count && references[referenceIndex].Offset == offset)
            {
                var reference = references[referenceIndex];
                references[referenceIndex++] = (normalized.Length + (space ? 1 : 0), reference.Reference);
            }
            offset++;
            if (ch == ' ') { space = normalized.Length > 0; continue; }
            if (space) { normalized.Append(' '); space = false; }
            normalized.Append(ch);
        }
        return normalized.ToString();
    }
}
