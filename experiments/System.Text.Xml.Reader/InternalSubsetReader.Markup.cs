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
    internal void ReadComment(SourceLocation origin, Action<string, SourceLocation>? observer)
    {
        Expect('-');
        Expect('-');
        var value = observer is null ? null : new StringBuilder();
        while (true)
        {
            int ch = _input.Peek();
            if (ch < 0) Truncated("Unterminated comment.");
            if (ch == '-')
            {
                _input.Read();
                if (_input.Peek() == '-')
                {
                    _input.Read();
                    Expect('>');
                    if (observer is not null)
                        _input.InvokeCallback(() => observer(value!.ToString(), origin));
                    return;
                }
                value?.Append('-');
                continue;
            }
            ReadXmlCharacter(value);
        }
    }

    internal void ReadProcessingInstruction(SourceLocation origin,
        Action<string, string, SourceLocation>? observer, string? target = null)
    {
        target ??= ReadProcessingInstructionTarget();
        if (string.Equals(target, "xml", StringComparison.OrdinalIgnoreCase))
            _input.Throw(ParserErrorCode.MalformedSubset, "Processing-instruction target cannot be 'xml'.");

        var value = observer is null ? null : new StringBuilder();
        if (_input.Peek() == '?')
        {
            _input.Read();
            Expect('>');
        }
        else
        {
            RequireWhitespace();
            SkipWhitespace();
            while (true)
            {
                int ch = _input.Peek();
                if (ch < 0) Truncated("Unterminated processing instruction.");
                if (ch == '?')
                {
                    _input.Read();
                    if (_input.Peek() == '>')
                    {
                        _input.Read();
                        break;
                    }
                    value?.Append('?');
                    continue;
                }
                ReadXmlCharacter(value);
            }
        }

        if (observer is not null)
            InvokeProcessingInstruction(observer, target, value!.ToString(), origin);
    }

    private void InvokeProcessingInstruction(Action<string, string, SourceLocation> observer,
        string target, string value, SourceLocation origin) =>
        _input.InvokeCallback(() => observer(target, value, origin));
}
