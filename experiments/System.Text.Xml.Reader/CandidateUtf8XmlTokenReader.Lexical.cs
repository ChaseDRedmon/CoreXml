using System;
using System.Collections.Generic;
using System.Text.Xml.Experimental.Reader;

namespace System.Text.Xml.Experimental.Tokens;

public sealed partial class CandidateUtf8XmlTokenReader
{
    private enum LexicalState { None, Bang, Prefix, Target, TargetClose, Separator, Pi, Comment, CData }
    private readonly bool lexicalMode;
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
                else { Fail("Unsupported declaration."); }
                prefixPosition = 0;
                lexicalState = LexicalState.Prefix;
                break;
            case LexicalState.Prefix:
                if (c != lexicalPrefix[prefixPosition++]) Fail("Invalid lexical opener.");
                if (prefixPosition == lexicalPrefix.Length)
                {
                    pending = 0;
                    lexicalState = lexicalPrefix == "-" ? LexicalState.Comment : LexicalState.CData;
                }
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
                if (lexicalTarget == "xml") ValidateDeclaration(buffer.ToString());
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
        Emit(events, kind, kind is TokenKind.XmlDeclaration or TokenKind.ProcessingInstruction ? lexicalTarget : "", Take());
        lexicalTarget = "";
        stagedCharacters = 0;
        pending = 0;
        lexicalState = LexicalState.None;
        state = State.Content;
    }

    private static void ValidateDeclaration(string body)
    {
        int i = 0;
        string ReadAttribute(string name)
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
            string value = body.Substring(start, i - start);
            i++;
            return value;
        }
        if (ReadAttribute("version") != "1.0") Fail("Only XML 1.0 is supported.");
        int stage = 0;
        while (i < body.Length)
        {
            if (!Space(body[i])) Fail("Expected declaration separator.");
            while (i < body.Length && Space(body[i])) i++;
            if (i == body.Length) break;
            if (body[i] == 'e' && stage == 0)
            {
                if (!string.Equals(ReadAttribute("encoding"), "UTF-8", StringComparison.OrdinalIgnoreCase))
                    Fail("Only UTF-8 declarations are supported.");
                stage = 1;
            }
            else if (body[i] == 's' && stage < 2)
            {
                string value = ReadAttribute("standalone");
                if (value != "yes" && value != "no") Fail("Invalid standalone value.");
                stage = 2;
            }
            else Fail("Invalid XML declaration order.");
        }
    }
}
