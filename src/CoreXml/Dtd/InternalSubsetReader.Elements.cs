// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Text;
namespace CoreXml.Internal.Reader;

internal sealed partial class InternalSubsetReader
{
    private async ValueTask ReadElementDeclarationAsync(DeclarationOrigin origin, bool asynchronous, CancellationToken cancellationToken)
    {
        await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        string name = await ReadQNameCoreAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        _inContentModel = true;
        bool firstBinding = !ElementDeclarations.ContainsKey(name);
        StringBuilder? model = null;
        string? literal = null;
        if (!firstBinding) _validationEvidence?.Observe(DtdDeclarationRule.DuplicateElement, origin.Location);
        List<DtdContentParticle>? particles = _validationEvidence?.Reserve(1 + name.Length) == true ? new() : null;
        DtdContentKind kind;
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '(')
        {
            if (_xml11ElementDeclarations && !_xml11ContentModels) RejectElementOnlyProfile();
            var location = _input.Location;
            if (firstBinding) model = new();
            await ExpectAsync('(', asynchronous, cancellationToken).ConfigureAwait(false); model?.Append('('); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '#') { kind = DtdContentKind.Mixed; await ReadMixedContentAsync(model, particles, location.EntityId, asynchronous, cancellationToken).ConfigureAwait(false); }
            else { kind = DtdContentKind.Children; await ReadChildrenContentAsync(model, particles, location, asynchronous, cancellationToken).ConfigureAwait(false); }
        }
        else
        {
            string keyword = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated element content keyword.");
            kind = keyword switch { "EMPTY" => DtdContentKind.Empty, "ANY" => DtdContentKind.Any, _ => (DtdContentKind)(-1) };
            if ((int)kind < 0) _input.Throw(ParserErrorCode.MalformedSubset, "Invalid element content specification.");
            literal = keyword;
        }
        await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        ObserveDeclarationNesting(origin);
        await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
        _inContentModel = false;
        if (firstBinding) ElementDeclarations.Add(name, new DtdElementDefinition(name, kind, literal ?? model!.ToString(), origin));
        if (particles is not null)
            _validationEvidence!.Add(new DtdElementContentEvidence(name, kind, particles.AsReadOnly(), origin));
    }

    private async ValueTask ReadMixedContentAsync(StringBuilder? model, List<DtdContentParticle>? particles, long openEntityId, bool asynchronous, CancellationToken cancellationToken)
    {
        await ExpectAsync('#', asynchronous, cancellationToken).ConfigureAwait(false);
        string keyword = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated mixed-content keyword.");
        if (!string.Equals(keyword, "PCDATA", StringComparison.Ordinal)) _input.Throw(ParserErrorCode.MalformedSubset, "Mixed content must begin with #PCDATA.");
        model?.Append("#PCDATA");
        bool hasNames = false;
        HashSet<string>? names = particles is not null ? new(StringComparer.Ordinal) : null;
        await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        while (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '|')
        {
            await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); model?.Append('|'); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            var location = _input.Location;
            string name = await ReadQNameCoreAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            model?.Append(name); hasNames = true;
            if (particles is not null && _validationEvidence!.Reserve(1 + name.Length))
            {
                if (!names!.Add(name)) _validationEvidence.Observe(DtdDeclarationRule.DuplicateMixedName, location);
                particles.Add(new(-1, DtdParticleKind.Name, name, DtdOccurrence.Once, location));
            }
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        }
        if (_input.Location.EntityId != openEntityId)
            _validationEvidence?.Observe(DtdDeclarationRule.ProperGroupPeNesting, _input.Location);
        await ExpectAsync(')', asynchronous, cancellationToken).ConfigureAwait(false); model?.Append(')');
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '*') { await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); model?.Append('*'); }
        else if (hasNames)
        {
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated mixed-content suffix.");
            _input.Throw(ParserErrorCode.MalformedSubset, "Mixed content with element names requires '*'.");
        }
        // XML [51] permits both (#PCDATA) and (#PCDATA)*.
    }

    private async ValueTask ReadChildrenContentAsync(StringBuilder? model, List<DtdContentParticle>? particles, SourceLocation location, bool asynchronous, CancellationToken cancellationToken)
    {
        // Explicit bounded frames avoid CLR-stack recursion, even with hostile nested groups.
        var groups = new List<(char Separator, long OpenEntityId)> { ('\0', location.EntityId) };
        List<int>? observedGroups = particles is not null ? new() : null;
        int root = AddParticle(particles, -1, DtdParticleKind.Sequence, null, location);
        if (root >= 0) observedGroups!.Add(root);
        // A child is entered only while needing a particle; closing it completes that particle.
        bool needsParticle = true;
        while (groups.Count > 0)
        {
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated element content group.");
            if (needsParticle)
            {
                if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '(')
                {
                    if (groups.Count >= _contentModelDepthLimit)
                        _input.Throw(ParserErrorCode.ContentModelNestingLimit, "XML content-model nesting limit exceeded.");
                    var groupLocation = _input.Location;
                    int parent = _validationEvidence?.IsComplete == true && observedGroups is { Count: > 0 } ? observedGroups[^1] : -1;
                    int group = AddParticle(particles, parent, DtdParticleKind.Sequence, null, groupLocation);
                    if (group >= 0) observedGroups!.Add(group);
                    await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); model?.Append('('); groups.Add(('\0', groupLocation.EntityId));
                    continue;
                }
                var nameLocation = _input.Location;
                string name = await ReadQNameCoreAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                model?.Append(name);
                int parentIndex = _validationEvidence?.IsComplete == true && observedGroups is { Count: > 0 } ? observedGroups[^1] : -1;
                int particle = AddParticle(particles, parentIndex, DtdParticleKind.Name, name, nameLocation);
                var occurrence = await ReadOccurrenceAsync(model, asynchronous, cancellationToken).ConfigureAwait(false);
                if (particle >= 0 && occurrence != DtdOccurrence.Once) particles![particle] = particles[particle] with { Occurrence = occurrence };
                needsParticle = false;
                continue;
            }
            int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (ch == ')')
            {
                var (Separator, OpenEntityId) = groups[^1];
                if (_input.Location.EntityId != OpenEntityId)
                    _validationEvidence?.Observe(DtdDeclarationRule.ProperGroupPeNesting, _input.Location);
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); model?.Append(')'); groups.RemoveAt(groups.Count - 1);
                var occurrence = await ReadOccurrenceAsync(model, asynchronous, cancellationToken).ConfigureAwait(false);
                if (_validationEvidence?.IsComplete == true && observedGroups is { Count: > 0 })
                {
                    int group = observedGroups[^1];
                    if (occurrence != DtdOccurrence.Once) particles![group] = particles[group] with { Occurrence = occurrence };
                    observedGroups.RemoveAt(observedGroups.Count - 1);
                }
                needsParticle = false;
            }
            else if (ch is ',' or '|')
            {
                if (groups[^1].Separator != '\0' && groups[^1].Separator != ch)
                    _input.Throw(ParserErrorCode.MalformedSubset, "Choice and sequence separators cannot mix within a group.");
                groups[^1] = ((char)ch, groups[^1].OpenEntityId);
                if (_validationEvidence?.IsComplete == true && observedGroups is { Count: > 0 })
                {
                    int group = observedGroups[^1];
                    if (ch == '|' && particles![group].Kind != DtdParticleKind.Choice) particles[group] = particles[group] with { Kind = DtdParticleKind.Choice };
                }
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); model?.Append((char)ch);
                needsParticle = true;
            }
            else _input.Throw(ParserErrorCode.MalformedSubset, "Expected a content-model separator or closing parenthesis.");
        }
    }

    private int AddParticle(List<DtdContentParticle>? particles, int parent, DtdParticleKind kind, string? name, SourceLocation location)
    {
        if (particles is null || !_validationEvidence!.Reserve(1 + (name?.Length ?? 0))) return -1;
        int index = particles.Count;
        particles.Add(new(parent, kind, name, DtdOccurrence.Once, location));
        return index;
    }

    private async ValueTask<DtdOccurrence> ReadOccurrenceAsync(StringBuilder? model, bool asynchronous, CancellationToken cancellationToken)
    {
        await RejectContentModelParameterReferenceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) is '?' or '*' or '+')
        {
            char occurrence = (char)await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            model?.Append(occurrence);
            return occurrence switch { '?' => DtdOccurrence.Optional, '*' => DtdOccurrence.ZeroOrMore, _ => DtdOccurrence.OneOrMore };
        }
        return DtdOccurrence.Once;
    }
}
