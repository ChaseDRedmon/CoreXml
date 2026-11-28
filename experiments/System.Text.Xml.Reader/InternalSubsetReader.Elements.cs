// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

#if XML_EXPERIMENTAL_READER
namespace System.Text.Xml.Experimental.Reader;
#else
namespace System.Text.Xml.Internal.Reader;
#endif

internal sealed partial class InternalSubsetReader
{
    private async ValueTask ReadElementDeclarationAsync(DeclarationOrigin origin, bool asynchronous, CancellationToken cancellationToken)
    {
        await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        string name = await ReadQNameCoreAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        _inContentModel = true;
        StringBuilder? model = _elements.ContainsKey(name) ? null : new();
        DtdContentKind kind;
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '(')
        {
            if (_xml11ElementDeclarations && !_xml11ContentModels) RejectElementOnlyProfile();
            await ExpectAsync('(', asynchronous, cancellationToken).ConfigureAwait(false); model?.Append('('); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '#') { kind = DtdContentKind.Mixed; await ReadMixedContentAsync(model, asynchronous, cancellationToken).ConfigureAwait(false); }
            else { kind = DtdContentKind.Children; await ReadChildrenContentAsync(model, asynchronous, cancellationToken).ConfigureAwait(false); }
        }
        else
        {
            string keyword = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated element content keyword.");
            kind = keyword switch { "EMPTY" => DtdContentKind.Empty, "ANY" => DtdContentKind.Any, _ => (DtdContentKind)(-1) };
            if ((int)kind < 0) _input.Throw(ParserErrorCode.MalformedSubset, "Invalid element content specification.");
            model?.Append(keyword);
        }
        await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false); await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
        _inContentModel = false;
        // Duplicate declarations and deterministic/instance-content checks are validity concerns.
        if (model is not null) _elements.Add(name, new DtdElementDefinition(name, kind, model.ToString(), origin));
    }

    private async ValueTask ReadMixedContentAsync(StringBuilder? model, bool asynchronous, CancellationToken cancellationToken)
    {
        await ExpectAsync('#', asynchronous, cancellationToken).ConfigureAwait(false);
        string keyword = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated mixed-content keyword.");
        if (keyword != "PCDATA") _input.Throw(ParserErrorCode.MalformedSubset, "Mixed content must begin with #PCDATA.");
        model?.Append("#PCDATA");
        bool hasNames = false;
        await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        while (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '|')
        {
            await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); model?.Append('|'); await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            string name = await ReadQNameCoreAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            model?.Append(name); hasNames = true;
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        }
        await ExpectAsync(')', asynchronous, cancellationToken).ConfigureAwait(false); model?.Append(')');
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '*') { await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); model?.Append('*'); }
        else if (hasNames)
        {
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated mixed-content suffix.");
            _input.Throw(ParserErrorCode.MalformedSubset, "Mixed content with element names requires '*'.");
        }
        // XML [51] permits both (#PCDATA) and (#PCDATA)*.
    }

    private async ValueTask ReadChildrenContentAsync(StringBuilder? model, bool asynchronous, CancellationToken cancellationToken)
    {
        // Explicit bounded frames avoid CLR-stack recursion, even with hostile nested groups.
        var groups = new List<char> { '\0' };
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
                    await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); model?.Append('('); groups.Add('\0');
                    continue;
                }
                string name = await ReadQNameCoreAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                model?.Append(name);
                await ReadOccurrenceAsync(model, asynchronous, cancellationToken).ConfigureAwait(false);
                needsParticle = false;
                continue;
            }
            int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (ch == ')')
            {
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); model?.Append(')'); groups.RemoveAt(groups.Count - 1);
                await ReadOccurrenceAsync(model, asynchronous, cancellationToken).ConfigureAwait(false);
                needsParticle = false;
            }
            else if (ch is ',' or '|')
            {
                if (groups[^1] != '\0' && groups[^1] != ch)
                    _input.Throw(ParserErrorCode.MalformedSubset, "Choice and sequence separators cannot mix within a group.");
                groups[^1] = (char)ch;
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false); model?.Append((char)ch);
                needsParticle = true;
            }
            else _input.Throw(ParserErrorCode.MalformedSubset, "Expected a content-model separator or closing parenthesis.");
        }
    }

    private async ValueTask ReadOccurrenceAsync(StringBuilder? model, bool asynchronous, CancellationToken cancellationToken)
    {
        await RejectContentModelParameterReferenceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) is '?' or '*' or '+')
        {
            char occurrence = (char)await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            model?.Append(occurrence);
        }
    }
}
