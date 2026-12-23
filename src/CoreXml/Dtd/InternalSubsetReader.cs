// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Globalization;
using System.Text;

namespace CoreXml.Internal.Reader;

// Grammar profile adapted from the pinned runtime DtdParser routines for whitespace,
// entity declarations, names, and parameter-entity references; deliberately not a full DTD parser.
internal sealed partial class InternalSubsetReader(ParserInput input,
    Action<string, SourceLocation>? onComment = null,
    Action<string, string, SourceLocation>? onProcessingInstruction = null,
    int contentModelDepthLimit = 64, bool xml11ElementDeclarations = false, bool xml11SimpleAttributes = false, bool xml11ContentModels = false, bool xml11TextEntities = false,
    ExternalResourceLoader? externalResourceLoader = null)
{
    private readonly ParserInput _input = input ?? throw new ArgumentNullException(nameof(input));
    private readonly ExternalResourceLoader? _externalResourceLoader = externalResourceLoader;
    private System.Text.StringBuilder? _nameScratch;
    private readonly Action<string, SourceLocation>? _onComment = onComment;
    internal Action<string, string, SourceLocation>? ProcessingInstructionObserver { get; set; } = onProcessingInstruction;
    // The physical reader also uses this lexer for ordinary XML. Create the
    // declaration stores only on paths that need a subset or entity lookup.
    private Dictionary<(string Name, bool IsParameter), EntityDefinition> EntityDeclarations => field ??= new();
    private Dictionary<(string ElementName, string Name), DtdAttributeDefinition> AttributeDeclarations => field ??= new();
    private Dictionary<string, DtdElementDefinition> ElementDeclarations => field ??= new(StringComparer.Ordinal);
    private Dictionary<string, DtdNotationDefinition> NotationDeclarations => field ??= new(StringComparer.Ordinal);
    private List<(string Name, SourceLocation Location, bool InParameterEntity)> EntityValueReferences => field ??= new();
    private readonly int _contentModelDepthLimit = contentModelDepthLimit is >= 1 and <= 1024
        ? contentModelDepthLimit : throw new ArgumentOutOfRangeException(nameof(contentModelDepthLimit));
    private readonly bool _xml11ElementDeclarations = xml11ElementDeclarations;
    private readonly bool _xml11SimpleAttributes = !xml11SimpleAttributes || (input.Xml11 && xml11ElementDeclarations)
        ? xml11SimpleAttributes : throw new ArgumentException("Simple attributes require the XML 1.1 element-declaration profile.", nameof(xml11SimpleAttributes));
    private readonly bool _xml11ContentModels = !xml11ContentModels || (input.Xml11 && xml11ElementDeclarations)
        ? xml11ContentModels : throw new ArgumentException("Content models require the XML 1.1 element-declaration profile.", nameof(xml11ContentModels));
    private readonly bool _xml11TextEntities = !xml11TextEntities || (input.Xml11 && xml11ElementDeclarations)
        ? xml11TextEntities : throw new ArgumentException("Text entities require the XML 1.1 element-declaration profile.", nameof(xml11TextEntities));
    // Finite decoded UTF-16 replacement bound, checked for losing declarations too.
    private const int TextEntityReplacementLimit = 1024;
    private bool _read, _externalSubsetRead, _hasParameterEntityReferences, _inContentModel, _inMarkupDeclaration, _suppressPeExpansion;
    private long _markupBaseEntityId;
    private List<long>? _conditionalSectionEntityIds;
    private DtdValidationEvidence? _validationEvidence;

    // Explicit per-reader opt-in, before either synchronous or asynchronous subset read.
    // Off by default: no particle/name/default observation collections are allocated.
    internal void EnableDeclarationEvidence()
    {
        if (_read || _input.State != ParserInputState.Active)
            throw new InvalidOperationException("Declaration evidence must be enabled before subset reading.");
        _validationEvidence ??= new();
    }
    // Successful PushEntity admission proves an internal, charged replacement, not just a binding.
    internal bool HasNonemptyParameterEntityInclusion { get; private set; }

    // Only the whole-document reader can establish the supported non-standalone profile.
    internal bool AllowUnresolvedReferences { get; set; }
    // Core whole-document standalone policy, established before any subset/default read.
    internal bool EnforceStandaloneEntityOrigins { get; set; }

    // Identity, not record equality: copied/preloaded definitions have no validation proof.
    internal bool IsValidatedTextEntity(ParserInput input, EntityDefinition entity) =>
        ReferenceEquals(input, _input) && _xml11TextEntities && !entity.IsParameter &&
        EntityDeclarations.TryGetValue((entity.Name, false), out var admitted) && ReferenceEquals(admitted, entity);

    internal bool IsValidatedEntity(ParserInput input, EntityDefinition entity) =>
        ReferenceEquals(input, _input) && !entity.IsParameter &&
        EntityDeclarations.TryGetValue((entity.Name, false), out var admitted) && ReferenceEquals(admitted, entity);

    internal IReadOnlyDictionary<(string Name, bool IsParameter), EntityDefinition> ReadAll() => ReadModel().Entities;

    // Nonvalidating declaration model only, not standalone/document acceptance.
    // Preloaded ParserInput fragments do not establish whole-document PE history.
    internal DtdModel ReadModel(bool stopAtEndBracket = false, bool retainEntityValueReferences = false, bool deferPublish = false) =>
        ParserInput.Complete(ReadModelCoreAsync(stopAtEndBracket, retainEntityValueReferences, deferPublish, false, default));

    internal async ValueTask<DtdModel> ReadModelAsync(bool stopAtEndBracket = false, bool retainEntityValueReferences = false,
        bool deferPublish = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return await ReadModelCoreAsync(stopAtEndBracket, retainEntityValueReferences, deferPublish, true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    internal DtdModel ReadExternalSubset(bool retainEntityValueReferences = false) =>
        ParserInput.Complete(ReadExternalSubsetCoreAsync(retainEntityValueReferences, false, default));

    internal async ValueTask<DtdModel> ReadExternalSubsetAsync(bool retainEntityValueReferences = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return await ReadExternalSubsetCoreAsync(retainEntityValueReferences, true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    private async ValueTask<DtdModel> ReadModelCoreAsync(bool stopAtEndBracket, bool retainEntityValueReferences,
        bool deferPublish, bool asynchronous, CancellationToken cancellationToken)
    {
        if (_read || _input.State != ParserInputState.Active)
            throw new InvalidOperationException("Subset reader can only be read once from active input.");
        // Instrumentation may preload arbitrary frames; they have no profile validation provenance.
        if (_xml11TextEntities && _input.InEntity) RejectTextEntitiesProfile();
        _read = true;
        await ReadSubsetLoopAsync(stopAtEndBracket, isExternalSubset: false, asynchronous, cancellationToken).ConfigureAwait(false);
        return deferPublish
            ? new DtdModel(EntityDeclarations, AttributeDeclarations, ElementDeclarations, NotationDeclarations, _hasParameterEntityReferences, _validationEvidence)
            : PublishModel(retainEntityValueReferences);
    }

    private async ValueTask<DtdModel> ReadExternalSubsetCoreAsync(bool retainEntityValueReferences,
        bool asynchronous, CancellationToken cancellationToken)
    {
        if (_externalSubsetRead || _input.State != ParserInputState.Active || !_input.InExternalSubset)
            throw new InvalidOperationException("External subset reader requires an active external subset frame.");
        _externalSubsetRead = true;
        _read = true;
        await ReadSubsetLoopAsync(stopAtEndBracket: false, isExternalSubset: true, asynchronous, cancellationToken).ConfigureAwait(false);
        _input.PopExternalSubset();
        return PublishModel(retainEntityValueReferences);
    }

    private async ValueTask ReadSubsetLoopAsync(bool stopAtEndBracket, bool isExternalSubset,
        bool asynchronous, CancellationToken cancellationToken)
    {
        long subsetEntityId = _input.Location.EntityId;
        while (true)
        {
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (ch < 0)
            {
                if (_conditionalSectionEntityIds is { Count: > 0 } && _conditionalSectionEntityIds[^1] == _input.Location.EntityId)
                    Truncated("Unterminated INCLUDE conditional section.");
                // Entry/exit at top-level only acts as XML §4.4.8 separating space.
                // No token may join parent text; synthetic separators do not consume quota.
                if (_input.InEntity && ((!stopAtEndBracket && !isExternalSubset) || _input.Location.EntityId != subsetEntityId))
                { _input.PopEntity(); continue; }
                if (_conditionalSectionEntityIds is { Count: > 0 })
                    Truncated("Unterminated INCLUDE conditional section.");
                if (stopAtEndBracket) Truncated("Unterminated DOCTYPE internal subset.");
                return;
            }
            if (ch == ']')
            {
                if (_conditionalSectionEntityIds is { Count: > 0 } && _input.InExternalContext)
                {
                    long closeEntityId = _input.Location.EntityId;
                    await ExpectAsync(']', asynchronous, cancellationToken).ConfigureAwait(false);
                    await ExpectAsync(']', asynchronous, cancellationToken).ConfigureAwait(false);
                    await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
                    long openEntityId = _conditionalSectionEntityIds[^1];
                    _conditionalSectionEntityIds.RemoveAt(_conditionalSectionEntityIds.Count - 1);
                    if (closeEntityId != openEntityId)
                        _input.Throw(ParserErrorCode.MalformedSubset, "Conditional section must open and close in the same entity.");
                    continue;
                }
                if (stopAtEndBracket && _input.Location.EntityId == subsetEntityId)
                    return;
                _input.Throw(ParserErrorCode.MalformedSubset, "Unexpected ']' in DTD subset.");
            }
            if (ch == '<') { await ReadDeclarationAsync(asynchronous, cancellationToken).ConfigureAwait(false); continue; }
            if (ch == '%')
            {
                if (_xml11ElementDeclarations) RejectElementOnlyProfile();
                await ExpandReferenceAsync(padWithSpaces: false, asynchronous, cancellationToken).ConfigureAwait(false); continue;
            }
            _input.Throw(ParserErrorCode.MalformedSubset, "Invalid internal subset token.");
        }
    }

    private DtdModel PublishModel(bool retainEntityValueReferences)
    {
        // XML §4.4.9: retain raw known-unparsed checking, including losing declarations and forward targets.
        // Bypass is unexpanded syntax; the whole-document reader can separately require declared bindings.
        foreach (var reference in EntityValueReferences)
        {
            bool declared = EntityDeclarations.TryGetValue((reference.Name, false), out var target);
            if (declared && target!.IsUnparsed)
                _input.Throw(ParserErrorCode.UnparsedEntityInEntityValue,
                    $"EntityValue cannot reference unparsed entity '{reference.Name}'.", reference.Location);
            // XML §4.1 Entity Declared ([9]/[67]/[68]): adjudicate actual raw
            // references against final bindings, including unused/losing declarations.
            // Observation only: no expansion, generated-ampersand rescan or parse-policy change.
            if (!declared && PredefinedCharacter(reference.Name) is null)
                _validationEvidence?.Observe(DtdDeclarationRule.EntityDeclared, reference.Location);
        }
        if (!retainEntityValueReferences) EntityValueReferences.Clear();
        return new DtdModel(EntityDeclarations, AttributeDeclarations, ElementDeclarations, NotationDeclarations, _hasParameterEntityReferences, _validationEvidence);
    }

    // Whole-document standalone=yes only, after closing grammar and the supported-profile gate.
    internal void RequireDeclaredEntityValueReferences()
    {
        try
        {
            foreach (var reference in EntityValueReferences)
            {
                if (PredefinedCharacter(reference.Name) is not null) continue;
                if (!EntityDeclarations.TryGetValue((reference.Name, false), out var target))
                {
                    // §4.1's standalone Entity Declared WFC is expressly outside-PE.
                    // Retain the eager refusal inside a PE as a profile limit, not syntax evidence.
                    if (EnforceStandaloneEntityOrigins && reference.InParameterEntity)
                        _input.Throw(ParserErrorCode.UnsupportedDtdProfile,
                            "Undeclared raw entity references within parameter entities are outside the supported standalone profile.", reference.Location);
                    _input.Throw(ParserErrorCode.MalformedSubset,
                        $"EntityValue references undeclared entity '{reference.Name}'.", reference.Location);
                }
                if (EnforceStandaloneEntityOrigins && target!.Origin is not { IsExternalMarkupDeclaration: false })
                {
                    if (_externalResourceLoader is not null && reference.InParameterEntity) continue;
                    RejectStandaloneEntityOrigin(target, reference.Location, reference.InParameterEntity);
                }
            }
        }
        finally { EntityValueReferences.Clear(); }
    }

    private void SkipWhitespace() => ParserInput.Complete(SkipWhitespaceAsync(false, default));

    private async ValueTask SkipWhitespaceAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        await SkipWhitespaceTrackedAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        await RejectContentModelParameterReferenceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> SkipWhitespaceTrackedAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        bool skipped = false;
        while (true)
        {
            while (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) is ' ' or '\t' or '\r' or '\n')
            {
                if (!_input.TrySkipBufferedWhitespace())
                    await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                skipped = true;
            }
            if (_inMarkupDeclaration && _input.InExternalContext)
            {
                int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (ch < 0 && _input.InParameterEntity && _input.Location.EntityId != _markupBaseEntityId)
                {
                    _input.PopEntity();
                    continue;
                }
                if (ch == '%' && !_suppressPeExpansion)
                {
                    await ExpandReferenceAsync(padWithSpaces: true, asynchronous, cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }
            return skipped;
        }
    }

    private void ObserveDeclarationNesting(DeclarationOrigin origin)
    {
        if (_input.Location.EntityId != origin.Location.EntityId)
            _validationEvidence?.Observe(DtdDeclarationRule.ProperDeclarationPeNesting, _input.Location);
    }

    private async ValueTask ReadConditionalSectionAsync(SourceLocation markupOrigin, bool asynchronous, CancellationToken cancellationToken)
    {
        int maxDepth = _externalResourceLoader?.Limits.MaxConditionalSectionDepth ?? 32;
        int currentDepth = _conditionalSectionEntityIds?.Count ?? 0;
        if (currentDepth >= maxDepth)
            _input.Throw(ParserErrorCode.MalformedSubset, "DTD conditional section nesting limit exceeded.");

        await ExpectAsync('[', asynchronous, cancellationToken).ConfigureAwait(false);
        string keyword;
        bool prevMarkup = _inMarkupDeclaration;
        long prevBase = _markupBaseEntityId;
        _inMarkupDeclaration = true;
        _markupBaseEntityId = markupOrigin.EntityId;
        try
        {
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            keyword = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (_input.Location.EntityId != markupOrigin.EntityId)
                _input.Throw(ParserErrorCode.MalformedSubset, "Conditional section must open and close in the same entity.");
            await ExpectAsync('[', asynchronous, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _inMarkupDeclaration = prevMarkup;
            _markupBaseEntityId = prevBase;
        }

        if (string.Equals(keyword, "INCLUDE", StringComparison.Ordinal))
        {
            (_conditionalSectionEntityIds ??= new()).Add(markupOrigin.EntityId);
            return;
        }

        if (!string.Equals(keyword, "IGNORE", StringComparison.Ordinal))
            _input.Throw(ParserErrorCode.MalformedSubset, "Conditional section requires INCLUDE or IGNORE.");

        // XML 1.0 [63]-[65]: iteratively consume IGNORE body without expanding entities or markup.
        int ignoreDepth = 1;
        while (ignoreDepth > 0)
        {
            int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (ch < 0) Truncated("Unterminated IGNORE conditional section.");
            if (ch == '<')
            {
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '!')
                {
                    await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '[')
                    {
                        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                        ignoreDepth++;
                        if (currentDepth + ignoreDepth > maxDepth)
                            _input.Throw(ParserErrorCode.MalformedSubset, "DTD conditional section nesting limit exceeded.");
                    }
                }
                continue;
            }
            if (ch == ']')
            {
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == ']')
                {
                    await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    while (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == ']')
                        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '>')
                    {
                        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                        ignoreDepth--;
                    }
                }
                continue;
            }
            await ReadXmlCharacterAsync(null, asynchronous, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask ReadDeclarationAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        var markupOrigin = _input.Location;
        await ExpectAsync('<', asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '?') { await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); await ReadProcessingInstructionCoreAsync(markupOrigin, ProcessingInstructionObserver, null, asynchronous, cancellationToken).ConfigureAwait(false); return; }
        await ExpectAsync('!', asynchronous, cancellationToken).ConfigureAwait(false);
        if (_xml11ElementDeclarations && await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '[') RejectElementOnlyProfile();
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '-') { await ReadCommentCoreAsync(markupOrigin, _onComment, asynchronous, cancellationToken).ConfigureAwait(false); return; }
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '[')
        {
            if (!_input.InExternalContext)
                _input.Throw(ParserErrorCode.MalformedSubset, "Conditional sections are forbidden in an internal subset.");
            await ReadConditionalSectionAsync(markupOrigin, asynchronous, cancellationToken).ConfigureAwait(false);
            return;
        }
        string keyword = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
        if (_xml11ElementDeclarations && !string.Equals(keyword, "ELEMENT", StringComparison.Ordinal) && !(_xml11SimpleAttributes && string.Equals(keyword, "ATTLIST", StringComparison.Ordinal)) && !(_xml11TextEntities && string.Equals(keyword, "ENTITY", StringComparison.Ordinal)))
            RejectElementOnlyProfile();
        var declarationOrigin = new DeclarationOrigin(markupOrigin, _input.InParameterEntity, _input.InExternalSubset);
        bool prevMarkup = _inMarkupDeclaration;
        long prevBase = _markupBaseEntityId;
        _inMarkupDeclaration = true;
        _markupBaseEntityId = markupOrigin.EntityId;
        try
        {
            if (string.Equals(keyword, "ATTLIST", StringComparison.Ordinal)) { await ReadAttlistDeclarationAsync(declarationOrigin, asynchronous, cancellationToken).ConfigureAwait(false); return; }
            if (string.Equals(keyword, "ELEMENT", StringComparison.Ordinal)) { await ReadElementDeclarationAsync(declarationOrigin, asynchronous, cancellationToken).ConfigureAwait(false); return; }
            if (string.Equals(keyword, "NOTATION", StringComparison.Ordinal)) { await ReadNotationDeclarationAsync(declarationOrigin, asynchronous, cancellationToken).ConfigureAwait(false); return; }
            if (!string.Equals(keyword, "ENTITY", StringComparison.Ordinal))
            {
                if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0 && ("ENTITY".StartsWith(keyword, StringComparison.Ordinal) ||
                    "ATTLIST".StartsWith(keyword, StringComparison.Ordinal) ||
                    "ELEMENT".StartsWith(keyword, StringComparison.Ordinal) ||
                    "NOTATION".StartsWith(keyword, StringComparison.Ordinal))) Truncated("Truncated DTD declaration keyword.");
                _input.Throw(ParserErrorCode.MalformedSubset, "Invalid DTD declaration keyword.");
            }
            _suppressPeExpansion = true;
            try
            {
                await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            }
            finally { _suppressPeExpansion = false; }

            bool parameter = false;
            while (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '%')
            {
                if (_xml11TextEntities) RejectTextEntitiesProfile();
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                int afterPercent = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (afterPercent is ' ' or '\t' or '\r' or '\n')
                {
                    await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    parameter = true;
                    break;
                }
                if (_input.InExternalContext && afterPercent >= 0)
                {
                    await ExpandReferenceAfterPercentAsync(padWithSpaces: true, asynchronous, cancellationToken).ConfigureAwait(false);
                    _suppressPeExpansion = true;
                    try { await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); }
                    finally { _suppressPeExpansion = false; }
                    continue;
                }
                await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            }
            var name = await ReadNameTokenAsync(false, NameTokenContext.Declaration, asynchronous, cancellationToken).ConfigureAwait(false);
            if (_xml11TextEntities && PredefinedCharacter(name) is not null) RejectTextEntitiesProfile();
            await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            int quote = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (quote < 0) Truncated("Truncated entity declaration.");
            if (quote is not ('\'' or '"'))
            {
                if (_xml11TextEntities) RejectTextEntitiesProfile();
                string identifierKind = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
                if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0 && ("SYSTEM".StartsWith(identifierKind, StringComparison.Ordinal) ||
                    "PUBLIC".StartsWith(identifierKind, StringComparison.Ordinal))) Truncated("Truncated external identifier keyword.");
                if (identifierKind is not ("SYSTEM" or "PUBLIC"))
                    _input.Throw(ParserErrorCode.MalformedSubset, "Entity requires a quoted value or external identifier.");
                await ReadExternalEntityDeclarationAsync(name, parameter, identifierKind, declarationOrigin, asynchronous, cancellationToken).ConfigureAwait(false);
                return;
            }
            var key = (name, parameter);
            bool firstBinding = !EntityDeclarations.ContainsKey(key);
            // Losing values still parse fully; only lexical postchecks require their text.
            bool retainValue = firstBinding || _xml11TextEntities ||
                (!parameter && PredefinedCharacter(name) is not null);
            await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            var origin = _input.Location;
            long openingId = origin.EntityId;
            var value = retainValue ? new System.Text.StringBuilder() : null;
            while (true)
            {
                int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (ch < 0)
                {
                    if (_input.Location.EntityId != openingId) { _input.PopEntity(); continue; }
                    Truncated("Unterminated entity value.");
                }
                if (ch == quote && _input.Location.EntityId == openingId) { await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); break; }
                // XML §2.8 WFC: applies to internal-subset declarations; permitted inside external subset/PEs (§4.4.5, no space padding).
                if (ch == '%')
                {
                    if (_xml11TextEntities)
                    {
                        // Recognize a denied PE reference without crediting it as syntax evidence.
                        // A bare/malformed percent still fails the EntityValue grammar.
                        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false); await ExpectAsync(';', asynchronous, cancellationToken).ConfigureAwait(false); RejectTextEntitiesProfile();
                    }
                    if (!_input.InExternalContext)
                        _input.Throw(ParserErrorCode.MalformedSubset, "Parameter references cannot occur within internal-subset declarations.");
                    await ExpandReferenceAsync(padWithSpaces: false, asynchronous, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (ch == '&') await ReadValueReferenceCoreAsync(value, EntityReferenceContext.EntityValue, asynchronous, cancellationToken).ConfigureAwait(false);
                else await ReadXmlCharacterAsync(value, asynchronous, cancellationToken).ConfigureAwait(false);
                if (_xml11TextEntities && (value!.Length > TextEntityReplacementLimit ||
                    value![^1] is '<' or '&'))
                    RejectTextEntitiesProfile();
            }
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            ObserveDeclarationNesting(declarationOrigin);
            await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
            if (value is null) return; // Losing binding without a replacement-text postcheck.
            string replacement = value.ToString();
            if (_xml11TextEntities && replacement.Contains("]]>", StringComparison.Ordinal)) RejectTextEntitiesProfile();
            if (!parameter) VerifyPredefinedDeclaration(name, replacement);
            if (firstBinding)
                EntityDeclarations.Add(key, new EntityDefinition(name, parameter, replacement,
                    origin.BaseUri, origin.Line, origin.Column, declarationOrigin));
        }
        finally
        {
            _inMarkupDeclaration = prevMarkup;
            _markupBaseEntityId = prevBase;
        }
    }

    // XML [66]-[68], §4.4.7 and §4.5: decode CharRef now; bypass general refs in EntityValue.
    internal UnresolvedEntityReference? ReadValueReference(System.Text.StringBuilder? value, EntityReferenceContext context = EntityReferenceContext.EntityValue) =>
        ParserInput.Complete(ReadValueReferenceCoreAsync(value, context, false, default));

    internal async ValueTask<UnresolvedEntityReference?> ReadValueReferenceAsync(System.Text.StringBuilder? value,
        EntityReferenceContext context = EntityReferenceContext.EntityValue, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return await ReadValueReferenceCoreAsync(value, context, true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    private async ValueTask<UnresolvedEntityReference?> ReadValueReferenceCoreAsync(System.Text.StringBuilder? value,
        EntityReferenceContext context, bool asynchronous, CancellationToken cancellationToken)
    {
        if (context is EntityReferenceContext.Content or EntityReferenceContext.AttributeValue &&
            (!asynchronous || !cancellationToken.IsCancellationRequested))
        {
            if (_input.TryReadBufferedPredefinedReference(out char predefined))
            {
                value?.Append(predefined);
                return null;
            }
            if (_input.TryReadBufferedNumericReference(out int decoded))
            {
                AppendCharacterReference(value, decoded);
                return null;
            }
        }

        var location = _input.Location;
        bool inParameterEntity = _input.InParameterEntity || _input.InExternalSubset;
        await ExpectAsync('&', asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) != '#')
        {
            if (_xml11TextEntities && context == EntityReferenceContext.EntityValue) RejectTextEntitiesProfile();
            string name = await ReadNameTokenAsync(false, NameTokenContext.GeneralEntityReference, asynchronous, cancellationToken).ConfigureAwait(false);
            await ExpectAsync(';', asynchronous, cancellationToken).ConfigureAwait(false);
            if (context == EntityReferenceContext.EntityValue)
            {
                EntityValueReferences.Add((name, location, inParameterEntity));
                value?.Append('&').Append(name).Append(';');
            }
            else if (PredefinedCharacter(name) is char character) value?.Append(character);
            else
            {
                // Reject before lookup/expansion, even for preloaded or losing declarations.
                if (_xml11TextEntities && (context == EntityReferenceContext.AttributeDefault || _input.InEntity ||
                    !EntityDeclarations.ContainsKey((name, false)))) RejectTextEntitiesProfile();
                if (_xml11SimpleAttributes && !(_xml11TextEntities && context is EntityReferenceContext.Content or EntityReferenceContext.AttributeValue))
                    RejectSimpleAttributesProfile();
                if (!EntityDeclarations.TryGetValue((name, false), out var entity))
                {
                    var reference = new UnresolvedEntityReference(name, context, location,
                        _hasParameterEntityReferences, _input.InParameterEntity, _input.InParameterEntityExpansion);
                    if (AllowUnresolvedReferences && _hasParameterEntityReferences) return reference;
                    string kind = context == EntityReferenceContext.Content ? "content" : "attribute-value";
                    var failure = new ParserFailure(ParserErrorCode.MalformedSubset, $"Undefined {kind} entity '{name}'.", location,
                        unresolvedReference: reference, isInGeneralEntityReplacement: _input.InEntity && !_input.InParameterEntity);
                    _input.Fault();
                    throw failure;
                }
                // XML §4.1 WFC Parsed Entity: only a completed reference with a known target.
                if (entity.IsUnparsed)
                    _input.Throw(ParserErrorCode.UnparsedEntityReference,
                        "Unparsed entities cannot be referenced as parsed XML.", location);
                // Remaining external targets are parsed; attribute values cannot reference them.
                if (entity.IsExternal &&
                    context is EntityReferenceContext.AttributeValue or EntityReferenceContext.AttributeDefault)
                    _input.Throw(ParserErrorCode.ExternalParsedEntityInAttributeValue,
                        $"Attribute values cannot reference external parsed entity '{name}'.", location);
                if (EnforceStandaloneEntityOrigins &&
                    entity.Origin is not { IsExternalMarkupDeclaration: false })
                    RejectStandaloneEntityOrigin(entity, location, _input.InParameterEntityExpansion);
                if (entity.IsExternal)
                {
                    if (_externalResourceLoader is null) _input.RejectExternal();
                    if (_input.IsEntityActive(entity.Name, isParameter: false))
                        _input.Throw(ParserErrorCode.RecursiveEntity, $"Recursive entity '{entity.Name}'.", location);
                    var request = new XmlExternalResourceRequest(
                        XmlExternalResourceKind.ExternalGeneralEntity,
                        entity.Name, entity.PublicId, entity.SystemId!, entity.BaseUri);
                    var loaded = asynchronous
                        ? await _externalResourceLoader.LoadAsync(request, _input, cancellationToken).ConfigureAwait(false)
                        : _externalResourceLoader.Load(request, _input);
                    _input.PushExternalEntity(entity, loaded.Text, loaded.ResolvedUri);
                }
                else
                {
                    _input.PushEntity(entity, _input.Xml11 ? this : null);
                }
            }
            return null;
        }

        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        int radix = 10;
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == 'x') { await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); radix = 16; }
        int scalar = 0;
        bool hasDigit = false;
        while (true)
        {
            int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (ch < 0) Truncated("Truncated character reference.");
            int digit = ch is >= '0' and <= '9' ? ch - '0'
                : radix == 16 && ch is >= 'a' and <= 'f' ? ch - 'a' + 10
                : radix == 16 && ch is >= 'A' and <= 'F' ? ch - 'A' + 10 : -1;
            if (digit < 0) break;
            if (scalar > (0x10FFFF - digit) / radix)
                _input.Throw(ParserErrorCode.MalformedSubset, "Character reference exceeds the Unicode range.");
            scalar = scalar * radix + digit;
            hasDigit = true;
            await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        }
        if (!hasDigit) _input.Throw(ParserErrorCode.MalformedSubset, "Character reference requires digits.");
        await ExpectAsync(';', asynchronous, cancellationToken).ConfigureAwait(false);
        if (!IsXmlCharacter(scalar)) _input.Throw(ParserErrorCode.MalformedSubset, "Invalid XML character reference.");
        // This character is not rescanned as syntax or subjected to source EOL normalization.
        AppendCharacterReference(value, scalar);
        return null;
    }

    private static void AppendCharacterReference(StringBuilder? value, int scalar)
    {
        if (value is null) return;
        if (scalar <= char.MaxValue)
        {
            value.Append((char)scalar);
            return;
        }

        StackBuffer4<char> pairStorage = default;
        Span<char> pair = pairStorage.AsSpan(2);
        int written = new Rune(scalar).EncodeToUtf16(pair);
        value.Append(pair[..written]);
    }

    private void RejectStandaloneEntityOrigin(EntityDefinition entity, SourceLocation location, bool inParameterExpansion)
    {
        // §4.1 WFC applies to recognized outside-PE occurrences with a known PE-origin
        // first binding. Within a PE (including relayed GE frames), and for unknown
        // origins, retain a policy refusal, not a normative diagnosis. Raw bypassed
        // references are checked but not expanded; their wider §2.9 effect is unassessed.
        if (inParameterExpansion || entity.Origin is null)
            _input.Throw(ParserErrorCode.UnsupportedDtdProfile,
                "Standalone entity reference origin is outside the supported profile.", location);
        _input.Throw(ParserErrorCode.MalformedSubset,
            $"Standalone entity reference '{entity.Name}' requires a declaration outside a parameter entity.", location);
    }

    internal static (string Name, char Character)? Predefined(ReadOnlySpan<char> name) => name switch
    {
        "lt" => ("lt", '<'),
        "gt" => ("gt", '>'),
        "amp" => ("amp", '&'),
        "apos" => ("apos", '\''),
        "quot" => ("quot", '"'),
        _ => null
    };

    private static char? PredefinedCharacter(string name) => Predefined(name)?.Character;

    // A split reference, or one being captured, still takes the complete lexer
    // path. Reuse the predefined spelling after it has passed the name grammar.
    private static string FinishNameToken(StringBuilder name, NameTokenContext context)
    {
        if (context == NameTokenContext.GeneralEntityReference && name.Length is >= 2 and <= 4)
        {
            StackBuffer4<char> tokenStorage = default;
            Span<char> token = tokenStorage.AsSpan();
            name.CopyTo(0, token, name.Length);
            if (Predefined(token[..name.Length]) is { } entity) return entity.Name;
        }
        return name.ToString();
    }

    private void VerifyPredefinedDeclaration(string name, string replacement)
    {
        if (PredefinedCharacter(name) is not char expected) return;
        if (name is not ("lt" or "amp") && replacement.Length == 1 && replacement[0] == expected) return;
        if (replacement.StartsWith("&#", StringComparison.Ordinal) && replacement[^1] == ';')
        {
            var digits = replacement.AsSpan(2, replacement.Length - 3);
            bool hex = digits.StartsWith("x", StringComparison.Ordinal);
            if (hex) digits = digits[1..];
            if (int.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out int scalar) && scalar == expected) return;
        }
        _input.Throw(ParserErrorCode.MalformedSubset, $"Invalid declaration of predefined entity '{name}'.");
    }

    internal void ReadXmlCharacter(System.Text.StringBuilder? value) =>
        ParserInput.Complete(ReadXmlCharacterAsync(value, false, default));

    internal async ValueTask ReadXmlCharacterAsync(System.Text.StringBuilder? value,
        bool asynchronous, CancellationToken cancellationToken)
    {
        int ch = await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (ch < 0) Truncated("Truncated XML token.");
        if (ch == '\r' && !_input.EolNormalized)
        {
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '\n')
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            value?.Append('\n');
        }
        else if (char.IsHighSurrogate((char)ch))
        {
            int low = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (low < 0) Truncated("Truncated XML surrogate pair.");
            if (!char.IsLowSurrogate((char)low)) _input.Throw(ParserErrorCode.MalformedSubset, "Invalid XML surrogate pair.");
            int consumedLow = await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            value?.Append((char)ch).Append((char)consumedLow);
        }
        else if (IsXmlCharacter(ch) && (!_input.Xml11 || !IsRestrictedXml11Character(ch) ||
            (_xml11TextEntities ? _input.InValidatedXml11TextEntity : _input.InValidatedXml11Entity))) value?.Append((char)ch);
        else _input.Throw(ParserErrorCode.MalformedSubset, "Invalid XML character.");
    }

    private static bool IsRestrictedXml11Character(int ch) =>
        ch is >= 0x1 and <= 0x8 or 0xB or 0xC or >= 0xE and <= 0x1F
            or >= 0x7F and <= 0x84 or >= 0x86 and <= 0x9F;

    private bool IsXmlCharacter(int ch) =>
        (_input.Xml11 && ch is >= 1 and <= 0xD7FF) ||
        ch is '\t' or '\n' or '\r' or >= 0x20 and <= 0xD7FF or >= 0xE000 and <= 0xFFFD or >= 0x10000 and <= 0x10FFFF;

    private async ValueTask ExpandReferenceAsync(bool padWithSpaces, bool asynchronous, CancellationToken cancellationToken)
    {
        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        await ExpandReferenceAfterPercentAsync(padWithSpaces, asynchronous, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask ExpandReferenceAfterPercentAsync(bool padWithSpaces, bool asynchronous, CancellationToken cancellationToken)
    {
        var location = _input.Location;
        var name = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated parameter entity reference.");
        await ExpectAsync(';', asynchronous, cancellationToken).ConfigureAwait(false);
        if (!EntityDeclarations.TryGetValue((name, true), out var entity))
            _input.Throw(ParserErrorCode.MissingPriorParameterEntityBinding, $"Undefined parameter entity '{name}'.", location);
        if (entity.IsExternal)
        {
            if (_externalResourceLoader is null) _input.RejectExternal();
            if (_input.IsEntityActive(entity.Name, isParameter: true))
                _input.Throw(ParserErrorCode.RecursiveEntity, $"Recursive entity '{entity.Name}'.", location);
            var request = new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalParameterEntity,
                entity.Name, entity.PublicId, entity.SystemId!, entity.BaseUri);
            var loaded = asynchronous
                ? await _externalResourceLoader.LoadAsync(request, _input, cancellationToken).ConfigureAwait(false)
                : _externalResourceLoader.Load(request, _input);
            _input.PushExternalEntity(entity, loaded.Text, loaded.ResolvedUri, padWithSpaces);
            _hasParameterEntityReferences = true;
            HasNonemptyParameterEntityInclusion |= loaded.Text.Length != 0;
        }
        else
        {
            _input.PushEntity(entity, padWithSpaces: padWithSpaces);
            _hasParameterEntityReferences = true;
            HasNonemptyParameterEntityInclusion |= entity.Text.Length != 0;
        }
    }

    // Namespace-aware Name contexts use NCName; QName adds its one separator separately.
    internal string ReadName() => ReadNameToken(false);

    internal async ValueTask<string> ReadNameAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return await ReadNameTokenAsync(false, NameTokenContext.Ordinary, true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    internal string ReadProcessingInstructionTarget() => ReadNameToken(false, NameTokenContext.ProcessingInstructionTarget);

    internal async ValueTask<string> ReadProcessingInstructionTargetAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return await ReadNameTokenAsync(false, NameTokenContext.ProcessingInstructionTarget, true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    private enum NameTokenContext { Ordinary, ProcessingInstructionTarget, Declaration, NDataNotation, NotationAttributeMember, GeneralEntityReference }

    private string ReadNameToken(bool nmtoken, NameTokenContext context = NameTokenContext.Ordinary) =>
        ParserInput.Complete(ReadNameTokenAsync(nmtoken, context, false, default));

    private async ValueTask<string> ReadNameTokenAsync(bool nmtoken, NameTokenContext context,
        bool asynchronous, CancellationToken cancellationToken, bool bufferedContinuation = false)
    {
        var name = BorrowScratch();
        try
        {
            while (true)
            {
                if (bufferedContinuation && name.Length != 0 && _input.TryAppendBufferedNameContinuation(name)) continue;
                await RejectContentModelParameterReferenceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                int scalar = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (scalar < 0)
                {
                    if (name.Length == 0) Truncated("Truncated XML name.");
                    return FinishNameToken(name, context);
                }
                if (scalar == ':')
                {
                    switch (context)
                    {
                        case NameTokenContext.ProcessingInstructionTarget:
                            _input.Throw(ParserErrorCode.ColonInProcessingInstructionTarget,
                                "Processing-instruction targets must not contain a colon.");
                            break;
                        case NameTokenContext.GeneralEntityReference:
                            _input.Throw(ParserErrorCode.ColonInGeneralEntityReference,
                                "General entity reference names must not contain a colon.");
                            break;
                        case NameTokenContext.Declaration:
                            _input.Throw(ParserErrorCode.ColonInDtdDeclarationName,
                                "DTD entity and notation declaration names must not contain a colon.");
                            break;
                        case NameTokenContext.NDataNotation:
                            _input.Throw(ParserErrorCode.ColonInNDataNotationName,
                                "DTD unparsed entity notation references must not contain a colon.");
                            break;
                        case NameTokenContext.NotationAttributeMember:
                            _input.Throw(ParserErrorCode.ColonInNotationAttributeMember,
                                "DTD NOTATION attribute type names must not contain a colon.");
                            break;
                    }
                }
                int high = -1;
                if (scalar is >= 0xD800 and <= 0xDBFF)
                {
                    high = await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    int low = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    if (low < 0) Truncated("Truncated XML name surrogate pair.");
                    if (!char.IsLowSurrogate((char)low))
                        _input.Throw(ParserErrorCode.MalformedSubset, "Invalid XML name surrogate pair.");
                    scalar = char.ConvertToUtf32((char)high, (char)low);
                }
                bool allowed = nmtoken ? XmlNameCharacters.IsCharacter(scalar, _input.FourthEdition)
                    : scalar != ':' && (name.Length == 0 ? XmlNameCharacters.IsStart(scalar, _input.FourthEdition)
                        : XmlNameCharacters.IsCharacter(scalar, _input.FourthEdition));
                if (!allowed)
                {
                    if (name.Length == 0 || scalar >= 0x80)
                        _input.Throw(ParserErrorCode.MalformedSubset, "Invalid XML name character.");
                    return FinishNameToken(name, context);
                }
                if (high >= 0) name.Append((char)high).Append((char)await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false));
                else name.Append((char)await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false));
            }
        }
        finally
        {
            ReturnScratch(name);
        }
    }

    private System.Text.StringBuilder BorrowScratch()
    {
        var builder = _nameScratch ?? new System.Text.StringBuilder();
        _nameScratch = null;
        return builder.Clear();
    }

    private void ReturnScratch(System.Text.StringBuilder? value)
    {
        // Retain only modest scratch capacity after reading a name or external identifier.
        if (value is { Capacity: <= 256 }) _nameScratch = value;
    }

    private void RequireWhitespace() => ParserInput.Complete(RequireWhitespaceAsync(false, default));

    private async ValueTask RequireWhitespaceAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        if (_inMarkupDeclaration && _input.InExternalContext && !_suppressPeExpansion &&
            await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '%')
        {
            await ExpandReferenceAsync(padWithSpaces: true, asynchronous, cancellationToken).ConfigureAwait(false);
        }
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) is not (' ' or '\t' or '\r' or '\n'))
        {
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated entity declaration.");
            _input.Throw(ParserErrorCode.MalformedSubset, "Whitespace required in entity declaration.");
        }
    }

    private void Expect(char expected) => ParserInput.Complete(ExpectAsync(expected, false, default));

    private async ValueTask ExpectAsync(char expected, bool asynchronous, CancellationToken cancellationToken)
    {
        await RejectContentModelParameterReferenceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        int actual = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (actual < 0) Truncated("Truncated entity declaration.");
        if (actual != expected) _input.Throw(ParserErrorCode.MalformedSubset, $"Expected '{expected}'.");
        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
    }

    private void RejectContentModelParameterReference() =>
        ParserInput.Complete(RejectContentModelParameterReferenceAsync(false, default));

    private async ValueTask RejectContentModelParameterReferenceAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        if (_xml11ContentModels && _inContentModel &&
            await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '%')
            _input.Throw(ParserErrorCode.UnsupportedDtdProfile,
                "Parameter references are excluded from the XML 1.1 content-model profile.");
    }

    private void RejectTextEntitiesProfile() => _input.Throw(ParserErrorCode.UnsupportedDtdProfile,
        "The XML 1.1 text-entity profile permits only internal general text entities up to 1024 UTF-16 units, without named references, markup, literal restricted controls or predefined redeclarations.");

    private void RejectSimpleAttributesProfile() => _input.Throw(ParserErrorCode.UnsupportedDtdProfile,
        "The XML 1.1 simple-attribute profile permits only CDATA/ID/IDREF/IDREFS/NMTOKEN/NMTOKENS and numeric or predefined references.");

    private void RejectElementOnlyProfile() => _input.Throw(ParserErrorCode.UnsupportedDtdProfile,
        "The XML 1.1 element-declaration profile permits comments, processing instructions and only explicitly selected declaration kinds and content models.");

    private void Truncated(string message) => _input.Throw(ParserErrorCode.TruncatedToken, message);
}
