// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Text;

#if XML_EXPERIMENTAL_READER
namespace System.Text.Xml.Experimental.Reader;
#else
namespace System.Text.Xml.Internal.Reader;
#endif

internal sealed partial class InternalSubsetReader
{
    private void ReadAttlistDeclaration(DeclarationOrigin origin)
    {
        RequireWhitespace();
        SkipWhitespace();
        string elementName = ReadQName();
        while (true)
        {
            bool separated = false;
            while (_input.Peek() is ' ' or '\t' or '\r' or '\n') { _input.Read(); separated = true; }
            if (_input.Peek() < 0) Truncated("Truncated ATTLIST declaration.");
            if (_input.Peek() == '>') { _input.Read(); return; }
            if (!separated) _input.Throw(ParserErrorCode.MalformedSubset, "Whitespace required between ATTLIST definitions.");
            string name = ReadQName();
            RequireWhitespace();
            SkipWhitespace();
            var key = (elementName, name);
            bool firstBinding = !_attributes.ContainsKey(key);
            var (type, allowed) = ReadAttributeType(firstBinding);
            RequireWhitespace();
            SkipWhitespace();
            DtdDefaultKind kind;
            string? value = null;
            IReadOnlyList<AttributeValuePart>? parts = null;
            if (_input.Peek() == '#')
            {
                _input.Read();
                string keyword = ReadName();
                if (_input.Peek() < 0) Truncated("Truncated attribute default keyword.");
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
                    RequireWhitespace(); SkipWhitespace();
                    value = ReadAttributeLiteral(type != DtdAttributeType.CData, EntityReferenceContext.AttributeDefault, out parts, firstBinding);
                }
            }
            else
            {
                kind = DtdDefaultKind.Default;
                value = ReadAttributeLiteral(type != DtdAttributeType.CData, EntityReferenceContext.AttributeDefault, out parts, firstBinding);
            }
            if (firstBinding)
                _attributes.Add(key, new DtdAttributeDefinition(
                    elementName, name, type, kind, value, allowed, origin) { ValueParts = parts });
        }
    }

    private (DtdAttributeType Type, IReadOnlyList<string> Allowed) ReadAttributeType(bool retain)
    {
        if (_input.Peek() == '(')
        {
            if (_xml11SimpleAttributes) RejectSimpleAttributesProfile();
            return (DtdAttributeType.Enumeration, ReadEnumeration(true, retain));
        }
        string token = ReadName();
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
        if (_input.Peek() < 0) Truncated("Truncated attribute type.");
        if ((int)type >= 0) return (type, Array.Empty<string>());
        if (token == "NOTATION")
        {
            RequireWhitespace(); SkipWhitespace();
            return (DtdAttributeType.Notation, ReadEnumeration(false, retain));
        }
        _input.Throw(ParserErrorCode.MalformedSubset, "Invalid attribute type.");
        return default;
    }

    private IReadOnlyList<string> ReadEnumeration(bool nmtokens, bool retain)
    {
        Expect('('); SkipWhitespace();
        var values = retain ? new List<string>() : null;
        while (true)
        {
            string token = nmtokens ? ReadNmToken() : ReadNameToken(false, NameTokenContext.NotationAttributeMember);
            values?.Add(token);
            SkipWhitespace();
            if (_input.Peek() == ')') { _input.Read(); return values is null ? Array.Empty<string>() : values.AsReadOnly(); }
            Expect('|'); SkipWhitespace();
        }
    }

    private string ReadNmToken() => ReadNameToken(true);

    internal string ReadQName() => ParserInput.Complete(ReadQNameCoreAsync(false, default));

    internal async ValueTask<string> ReadQNameAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return await ReadQNameCoreAsync(true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    private async ValueTask<string> ReadQNameCoreAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        string name = await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
        if (await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false) == ':')
        {
            await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            return name + ":" + await ReadNameTokenAsync(false, NameTokenContext.Ordinary, asynchronous, cancellationToken).ConfigureAwait(false);
        }
        return name;
    }

    internal string ReadAttributeLiteral(bool tokenized, EntityReferenceContext context, out IReadOnlyList<AttributeValuePart>? parts, bool retain = true)
    {
        parts = null;
        var result = ParserInput.Complete(ReadAttributeLiteralCoreAsync(tokenized, context, retain, false, default));
        parts = result.Parts;
        return result.Value;
    }

    internal async ValueTask<(string Value, IReadOnlyList<AttributeValuePart>? Parts)> ReadAttributeLiteralAsync(
        bool tokenized, EntityReferenceContext context, bool retain = true, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return await ReadAttributeLiteralCoreAsync(tokenized, context, retain, true, cancellationToken).ConfigureAwait(false); }
        catch { _input.Fault(); throw; }
    }

    private async ValueTask<(string Value, IReadOnlyList<AttributeValuePart>? Parts)> ReadAttributeLiteralCoreAsync(
        bool tokenized, EntityReferenceContext context, bool retain, bool asynchronous, CancellationToken cancellationToken)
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
        var value = retain ? new StringBuilder() : null;
        while (true)
        {
            int ch = await _input.PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            if (ch < 0)
            {
                if (_input.Location.EntityId != openingId) { _input.PopEntity(); continue; }
                Truncated("Unterminated attribute value.");
            }
            if (_input.Location.EntityId == openingId && ch == quote)
            {
                await _input.ReadAsync(asynchronous, cancellationToken).ConfigureAwait(false);
                if (value is null) return (string.Empty, null);
                string result = tokenized ? NormalizeTokenized(value, references) : value.ToString();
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
                return (result, parts);
            }
            if (ch == '<') _input.Throw(ParserErrorCode.MalformedSubset, "'<' is not permitted in an attribute value.");
            if (ch == '&')
            {
                if ((await ReadValueReferenceCoreAsync(value, context, asynchronous, cancellationToken).ConfigureAwait(false)) is { } reference && value is not null)
                {
                    (references ??= []).Add((value.Length, reference));
                    value.Append('&').Append(reference.Name).Append(';');
                }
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
        }
    }

    private static string NormalizeTokenized(StringBuilder value, List<(int Offset, UnresolvedEntityReference Reference)>? references)
    {
        // GetChunks avoids quadratic indexed access across a large StringBuilder's chunks.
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
