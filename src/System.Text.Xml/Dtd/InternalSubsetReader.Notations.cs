// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Text;

namespace System.Text.Xml.Internal.Reader;

internal sealed partial class InternalSubsetReader
{
    private async ValueTask ReadNotationDeclarationAsync(DeclarationOrigin origin, bool asynchronous, CancellationToken cancellationToken)
    {
        await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        string name = await ReadNameTokenAsync(false, NameTokenContext.Declaration, asynchronous, cancellationToken).ConfigureAwait(false);
        await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);

        bool retain = !NotationDeclarations.ContainsKey(name);
        if (!retain) _validationEvidence?.Observe(DtdDeclarationRule.DuplicateNotation, origin.Location);
        string? publicId = null;
        string? systemId = null;
        string keyword = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) < 0) Truncated("Truncated notation external identifier keyword.");
        if (string.Equals(keyword, "SYSTEM", StringComparison.Ordinal))
        {
            await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            systemId = await ReadExternalIdLiteralAsync(false, retain, asynchronous, cancellationToken).ConfigureAwait(false);
        }
        else if (string.Equals(keyword, "PUBLIC", StringComparison.Ordinal))
        {
            await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            publicId = await ReadExternalIdLiteralAsync(true, retain, asynchronous, cancellationToken).ConfigureAwait(false);
            bool separated = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) is ' ' or '\t' or '\r' or '\n';
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) is '\'' or '"')
            {
                if (!separated) _input.Throw(ParserErrorCode.MalformedSubset, "Whitespace required before notation system identifier.");
                systemId = await ReadExternalIdLiteralAsync(false, retain, asynchronous, cancellationToken).ConfigureAwait(false);
            }
            else systemId = null;
        }
        else _input.Throw(ParserErrorCode.MalformedSubset, "Notation requires SYSTEM or PUBLIC identifier.");

        await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
        if (retain) NotationDeclarations.Add(name, new DtdNotationDefinition(name, publicId, systemId, origin));
    }

    private async ValueTask<string> ReadExternalIdLiteralAsync(bool publicId, bool retain,
        bool asynchronous, CancellationToken cancellationToken)
    {
        int quote = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (quote is not ('\'' or '"'))
        {
            if (quote < 0) Truncated("Truncated external identifier.");
            _input.Throw(ParserErrorCode.MalformedSubset, "Quoted external identifier required.");
        }
        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        var value = retain ? BorrowScratch() : null;
        try
        {
            bool fragment = false;
            while (true)
            {
                int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (ch < 0) Truncated("Unterminated external identifier.");
                if (ch == quote)
                {
                    await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    if (fragment) _input.Throw(ParserErrorCode.SystemIdentifierFragment, "System identifier must not contain a fragment.");
                    return value?.ToString() ?? string.Empty;
                }
                if (publicId && !IsPublicIdCharacter(ch))
                    _input.Throw(ParserErrorCode.MalformedSubset, "Invalid character in public identifier.");
                if (!publicId && ch == '#') fragment = true;
                await ReadXmlCharacterAsync(value, asynchronous, cancellationToken).ConfigureAwait(false);
            }
        }
        finally { ReturnScratch(value); }
    }

    private static bool IsPublicIdCharacter(int ch) =>
        ch is ' ' or '\r' or '\n' or '-' or '\'' or '(' or ')' or '+' or ',' or '.' or '/' or ':' or '=' or '?' or ';' or '!' or '*' or '#' or '@' or '$' or '_' or '%'
        or >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9';

}
