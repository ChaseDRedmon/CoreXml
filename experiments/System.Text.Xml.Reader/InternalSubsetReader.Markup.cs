// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Text;

#if XML_EXPERIMENTAL_READER
namespace System.Text.Xml.Experimental.Reader;
#else
namespace System.Text.Xml.Internal.Reader;
#endif

// XML 1.0 [15]–[17]; lexical behavior follows the pinned DtdParser provenance above.
internal sealed partial class InternalSubsetReader
{
    internal void ReadComment(SourceLocation origin, Action<string, SourceLocation>? observer) =>
        ParserInput.Complete(ReadCommentCoreAsync(origin, observer, false, default));

    internal async ValueTask ReadCommentAsync(SourceLocation origin, Action<string, SourceLocation>? observer,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { await ReadCommentCoreAsync(origin, observer, true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    private async ValueTask ReadCommentCoreAsync(SourceLocation origin, Action<string, SourceLocation>? observer,
        bool asynchronous, CancellationToken cancellationToken)
    {
        await ExpectAsync('-', asynchronous, cancellationToken).ConfigureAwait(false);
        await ExpectAsync('-', asynchronous, cancellationToken).ConfigureAwait(false);
        var value = observer is null ? null : new StringBuilder();
        while (true)
        {
            int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (ch < 0) Truncated("Unterminated comment.");
            if (ch == '-')
            {
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '-')
                {
                    await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
                    if (observer is not null)
                        InvokeComment(observer, value!, origin);
                    return;
                }
                value?.Append('-');
                continue;
            }
            await ReadXmlCharacterAsync(value, asynchronous, cancellationToken).ConfigureAwait(false);
        }
    }

    private void InvokeComment(Action<string, SourceLocation> observer, StringBuilder value, SourceLocation origin) =>
        _input.InvokeCallback(() => observer(value.ToString(), origin));

    internal void ReadProcessingInstruction(SourceLocation origin,
        Action<string, string, SourceLocation>? observer, string? target = null) =>
        ParserInput.Complete(ReadProcessingInstructionCoreAsync(origin, observer, target, false, default));

    internal async ValueTask ReadProcessingInstructionAsync(SourceLocation origin,
        Action<string, string, SourceLocation>? observer, string? target = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { await ReadProcessingInstructionCoreAsync(origin, observer, target, true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    private async ValueTask ReadProcessingInstructionCoreAsync(SourceLocation origin,
        Action<string, string, SourceLocation>? observer, string? target,
        bool asynchronous, CancellationToken cancellationToken)
    {
        target ??= await ReadNameTokenAsync(false, NameTokenContext.ProcessingInstructionTarget, asynchronous, cancellationToken).ConfigureAwait(false);
        if (string.Equals(target, "xml", StringComparison.OrdinalIgnoreCase))
            _input.Throw(ParserErrorCode.MalformedSubset, "Processing-instruction target cannot be 'xml'.");

        var value = observer is null ? null : new StringBuilder();
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '?')
        {
            await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            await ExpectAsync('>', asynchronous, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await RequireWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            await SkipWhitespaceAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            while (true)
            {
                int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (ch < 0) Truncated("Unterminated processing instruction.");
                if (ch == '?')
                {
                    await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                    if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == '>')
                    {
                        await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                        break;
                    }
                    value?.Append('?');
                    continue;
                }
                await ReadXmlCharacterAsync(value, asynchronous, cancellationToken).ConfigureAwait(false);
            }
        }

        if (observer is not null)
            InvokeProcessingInstruction(observer, target, value!.ToString(), origin);
    }

    private void InvokeProcessingInstruction(Action<string, string, SourceLocation> observer,
        string target, string value, SourceLocation origin) =>
        _input.InvokeCallback(() => observer(target, value, origin));
}
