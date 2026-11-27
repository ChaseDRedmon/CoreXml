using System;
using System.Collections.Generic;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

public sealed partial class Utf8XmlReader
{
    private enum LexicalState { None, Bang, Prefix, DoctypeBoundary, Target, TargetClose, Separator, Pi, Comment, CData }
    private readonly bool lexicalMode, allowXml10VersionNumbers;
    private LexicalState lexicalState;
    private bool declarationAllowed = true, declarationStart;
    private string lexicalTarget = "", lexicalPrefix = "";
    private int prefixPosition, pending;

    private void LexicalScalar(int c, List<Token> events)
    {
        switch (lexicalState)
        {
            case LexicalState.Bang:
                if (c == '-') { lexicalPrefix = "-"; }
                else if (c == '[' && elements.Count != 0) { lexicalPrefix = "CDATA["; }
                else if (c == 'D') { lexicalPrefix = "OCTYPE"; }
                else { Fail("Unsupported declaration."); }
                prefixPosition = 0;
                lexicalState = LexicalState.Prefix;
                break;
            case LexicalState.Prefix:
                if (c != lexicalPrefix[prefixPosition++]) Fail("Invalid lexical opener.");
                if (prefixPosition == lexicalPrefix.Length)
                {
                    pending = 0;
                    lexicalState = lexicalPrefix == "-" ? LexicalState.Comment :
                        lexicalPrefix == "OCTYPE" ? LexicalState.DoctypeBoundary : LexicalState.CData;
                }
                break;
            case LexicalState.DoctypeBoundary:
                if (!Space(c)) Fail("Invalid lexical opener.");
                if (rootSeen) Fail("DOCTYPE is only permitted before the document element.");
                Unsupported("Unsupported declaration.");
                break;
            case LexicalState.Target:
                if (c != ':' && (buffer.Length == 0 ? XmlNameCharacters.IsStart(c) : XmlNameCharacters.IsCharacter(c)))
                    AppendName(c);
                else
                {
                    if (buffer.Length == 0 || (!Space(c) && c != '?')) Fail("Invalid PI target.");
                    lexicalTarget = Take();
                    if (string.Equals(lexicalTarget, "xml", StringComparison.OrdinalIgnoreCase) &&
                        (lexicalTarget != "xml" || !declarationStart)) Fail("Reserved PI target.");
                    stagedCharacters = lexicalTarget.Length;
                    pending = c == '?' ? 1 : 0;
                    lexicalState = c == '?' ? LexicalState.TargetClose : LexicalState.Separator;
                }
                break;
            case LexicalState.TargetClose:
                if (c != '>') Fail("Expected > after PI target ?.");
                PiScalar(c, events);
                break;
            case LexicalState.Separator:
                if (Space(c)) break;
                lexicalState = LexicalState.Pi;
                PiScalar(c, events);
                break;
            case LexicalState.Pi:
                PiScalar(c, events);
                break;
            case LexicalState.Comment:
                if (pending == 2)
                {
                    if (c != '>') Fail("Double hyphen in comment.");
                    FinishLexical(events, TokenKind.Comment);
                }
                else if (c == '-') pending++;
                else
                {
                    if (pending != 0) Append('-');
                    pending = 0;
                    Append(c);
                }
                break;
            case LexicalState.CData:
                if (c == ']' && pending < 2) pending++;
                else if (c == '>' && pending == 2) FinishLexical(events, TokenKind.CData);
                else
                {
                    // Retain only the longest possible closing-delimiter suffix.
                    if (c == ']' && pending == 2) Append(']');
                    else
                    {
                        while (pending > 0) { Append(']'); pending--; }
                        Append(c);
                    }
                }
                break;
        }
    }

    private void PiScalar(int c, List<Token> events)
    {
        if (pending != 0)
        {
            if (c == '>')
            {
                FinishLexical(events, lexicalTarget == "xml" ? TokenKind.XmlDeclaration : TokenKind.ProcessingInstruction);
                return;
            }
            Append('?');
        }
        pending = c == '?' ? 1 : 0;
        if (pending == 0) Append(c);
    }

    private void FinishLexical(List<Token> events, TokenKind kind)
    {
        string body = Take();
        if (kind == TokenKind.XmlDeclaration) ValidateDeclaration(body);
        Emit(events, kind, kind is TokenKind.XmlDeclaration or TokenKind.ProcessingInstruction ? lexicalTarget : "", body);
        lexicalTarget = "";
        stagedCharacters = 0;
        pending = 0;
        lexicalState = LexicalState.None;
        state = State.Content;
    }

    private void ValidateDeclaration(string body)
    {
        int i = 0;
        ReadOnlySpan<char> ReadAttribute(string name)
        {
            foreach (char c in name)
                if (i == body.Length || body[i++] != c) Fail("Invalid XML declaration field.");
            while (i < body.Length && Space(body[i])) i++;
            if (i == body.Length || body[i++] != '=') Fail("Expected declaration equals.");
            while (i < body.Length && Space(body[i])) i++;
            if (i == body.Length || (body[i] != '\'' && body[i] != '"')) Fail("Expected declaration quote.");
            char q = body[i++];
            int start = i;
            while (i < body.Length && body[i] != q) i++;
            if (i == body.Length) Fail("Incomplete declaration value.");
            ReadOnlySpan<char> value = body.AsSpan(start, i - start);
            i++;
            return value;
        }
        ReadOnlySpan<char> version = ReadAttribute("version");
        if (!version.StartsWith("1.", StringComparison.Ordinal) || version.Length < 3 ||
            version[2..].ContainsAnyExceptInRange('0', '9')) Fail("Only XML 1.0 is supported.");
        bool admittedVersion = allowXml10VersionNumbers || version.SequenceEqual("1.0");
        string? unsupported = !admittedVersion ? "Only XML 1.0 is supported." : null;
        bool incompatibleEncoding = false;
        int stage = 0;
        while (i < body.Length)
        {
            if (!Space(body[i])) Fail("Expected declaration separator.");
            while (i < body.Length && Space(body[i])) i++;
            if (i == body.Length) break;
            if (body[i] == 'e' && stage == 0)
            {
                ReadOnlySpan<char> encoding = ReadAttribute("encoding");
                if (encoding.Length == 0 || !char.IsAsciiLetter(encoding[0]))
                    Fail("Only UTF-8 declarations are supported.");
                foreach (char ch in encoding)
                    if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-'))
                        Fail("Only UTF-8 declarations are supported.");
                if (!encoding.Equals("UTF-8", StringComparison.OrdinalIgnoreCase))
                    unsupported ??= "Only UTF-8 declarations are supported.";
                // EncName has already been restricted to ASCII; recognize only this finite family.
                if (HasUtf8Preamble == true && admittedVersion)
                    incompatibleEncoding = BomObservingStream.IsAsciiOrLatin1Encoding(encoding) ||
                        encoding.Equals("UTF-16", StringComparison.OrdinalIgnoreCase) ||
                        encoding.Equals("UTF-16LE", StringComparison.OrdinalIgnoreCase) ||
                        encoding.Equals("UTF-16BE", StringComparison.OrdinalIgnoreCase) ||
                        encoding.Equals("UTF-32", StringComparison.OrdinalIgnoreCase) ||
                        encoding.Equals("UTF-32LE", StringComparison.OrdinalIgnoreCase) ||
                        encoding.Equals("UTF-32BE", StringComparison.OrdinalIgnoreCase);
                stage = 1;
            }
            else if (body[i] == 's' && stage < 2)
            {
                ReadOnlySpan<char> value = ReadAttribute("standalone");
                if (!value.SequenceEqual("yes") && !value.SequenceEqual("no")) Fail("Invalid standalone value.");
                stage = 2;
            }
            else Fail("Invalid XML declaration order.");
        }
        // Adjudicate the physical BOM only after the entire admitted XML 1.0 declaration validates.
        if (incompatibleEncoding)
            Fail("XML declaration encoding contradicts the initial UTF-8 BOM.");
        if (unsupported is not null) Unsupported(unsupported);
    }
}
