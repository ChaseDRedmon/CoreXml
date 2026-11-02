// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Xml;

namespace System.Text.Xml.Experimental.Reader;

internal enum ParserInputState { Active, EndOfInput, Error, Closed }
internal enum ParserErrorCode
{
    DocumentLimit, EntityLimit, EntityNestingLimit, RecursiveEntity, ExternalResource,
    MalformedSubset, TruncatedToken, LocationLimit, ReentrantOperation
}

internal readonly record struct SourceLocation(string BaseUri, int Line, int Column, long EntityId);

internal sealed class ParserFailure(ParserErrorCode code, string message, SourceLocation location, Exception? inner = null)
    : XmlException(message, inner, location.Line, location.Column)
{
    internal ParserErrorCode Code { get; } = code;
    internal SourceLocation Location { get; } = location;
}

internal sealed record EntityDefinition(string Name, bool IsParameter, string Text,
    string BaseUri = "", int Line = 1, int Column = 1);

// Adapted accounting model: runtime XmlTextReaderImpl.RegisterConsumedCharacters.
// Entity syntax/replacement characters count against BOTH limits, including nested invocations.
internal sealed class CharacterBudget
{
    internal CharacterBudget(long documentLimit, long entityLimit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(documentLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entityLimit);
        DocumentLimit = documentLimit;
        EntityLimit = entityLimit;
    }

    internal long DocumentLimit { get; }
    internal long EntityLimit { get; }
    internal long DocumentCharacters { get; private set; }
    internal long EntityCharacters { get; private set; }
    internal long RemainingDocument => DocumentLimit - DocumentCharacters;

    internal bool TryCharge(long count, bool entity, out ParserErrorCode error)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        error = ParserErrorCode.DocumentLimit;
        if (count > DocumentLimit - DocumentCharacters) return false;
        error = ParserErrorCode.EntityLimit;
        if (entity && count > EntityLimit - EntityCharacters) return false;
        DocumentCharacters += count;
        if (entity) EntityCharacters += count;
        return true;
    }
}
