// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

namespace System.Text.Xml.Internal.Reader;

internal sealed partial class InternalSubsetReader
{
    // XML [75]: unlike NOTATION PUBLIC, PUBLIC here requires a system literal.
    internal (string? PublicId, string SystemId) ReadRequiredExternalIdentifier(string identifierKind, bool retain) =>
        ParserInput.Complete(ReadRequiredExternalIdentifierCoreAsync(identifierKind, retain, false, default));

    internal async ValueTask<(string? PublicId, string SystemId)> ReadRequiredExternalIdentifierAsync(
        string identifierKind, bool retain, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return await ReadRequiredExternalIdentifierCoreAsync(identifierKind, retain, true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    private async ValueTask<(string? PublicId, string SystemId)> ReadRequiredExternalIdentifierCoreAsync(
        string identifierKind, bool retain, bool asynchronous, CancellationToken cancellationToken)
    {
        await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        string? publicId = null;
        if (string.Equals(identifierKind, "PUBLIC", StringComparison.Ordinal))
        {
            publicId = await ReadExternalIdLiteralAsync(true, retain, asynchronous, cancellationToken).ConfigureAwait(false);
            await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        }
        string systemId = await ReadExternalIdLiteralAsync(false, retain, asynchronous, cancellationToken).ConfigureAwait(false);
        return (publicId, systemId);
    }

    // XML [73]-[76]. Identifiers are inert metadata; PushEntity alone authorizes expansion.
    private async ValueTask ReadExternalEntityDeclarationAsync(string name, bool parameter, string identifierKind, DeclarationOrigin origin,
        bool asynchronous, CancellationToken cancellationToken)
    {
        var key = (name, parameter);
        bool retain = !EntityDeclarations.ContainsKey(key);
        var (publicId, systemId) = await ReadRequiredExternalIdentifierCoreAsync(identifierKind, retain, asynchronous, cancellationToken).ConfigureAwait(false);
        string? notationName = null;
        bool separated = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) is ' ' or '\t' or '\r' or '\n';
        await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) != '>')
        {
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated external entity declaration.");
            if (parameter) _input.Throw(ParserErrorCode.MalformedSubset, "Parameter entities cannot have NDATA declarations.");
            if (!separated) _input.Throw(ParserErrorCode.MalformedSubset, "Whitespace required before NDATA.");
            string keyword = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0 && "NDATA".StartsWith(keyword, StringComparison.Ordinal))
                Truncated("Truncated NDATA keyword.");
            if (!string.Equals(keyword, "NDATA", StringComparison.Ordinal)) _input.Throw(ParserErrorCode.MalformedSubset, "Expected NDATA or declaration end.");
            await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            notationName = await ReadNameTokenAsync(false, NameTokenContext.NDataNotation, asynchronous, cancellationToken).ConfigureAwait(false);
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        }
        await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
        // XML §4.6 requires ALL five predefined general entities to be internal, even on duplicates.
        if (!parameter && PredefinedCharacter(name) is not null)
            _input.Throw(ParserErrorCode.MalformedSubset, "Predefined general entities must be internal.");
        if (retain)
            EntityDeclarations.Add(key, new EntityDefinition(name, parameter, "",
                origin.Location.BaseUri, origin.Location.Line, origin.Location.Column, origin, publicId, systemId, notationName));
        else if (notationName is not null)
            // [76] is a declaration-local VC even when the first entity binding wins.
            _validationEvidence?.ObserveLosingNotationReference(notationName, origin.Location);
    }
}
