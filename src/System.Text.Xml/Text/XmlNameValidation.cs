using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace System.Text.Xml.Internal;

internal static class XmlNameValidation
{
    private static readonly SearchValues<char> s_asciiTail =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789._-");

    // Legacy framework NCName admission is the Fourth Edition repertoire. Keep the
    // current lexical diagnostic and location contract.
    internal static void VerifyFourthEditionNCName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        int start = 0;
        if (char.IsAsciiLetter(name[0]) || name[0] == '_')
        {
            int slow = name.AsSpan(1).IndexOfAnyExcept(s_asciiTail);
            if (slow < 0) return;
            start = slow + 1;
        }
        for (int i = start; i < name.Length; i++)
        {
            char character = name[i];
            if (character != ':' && (i == 0 ? XmlNameCharacters.IsFourthEditionStart(character)
                : XmlNameCharacters.IsFourthEditionCharacter(character))) continue;

            ThrowInvalidNCName(name, i);
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidNCName(string name, int index)
    {
        char character = name[index];
        int code = character;
        string display = character == '\0' ? "." : character.ToString();
        if (char.IsHighSurrogate(character) && index + 1 < name.Length && name[index + 1] != '\0')
        {
            // Preserve the existing diagnostic's two-code-unit display and hex value.
            display = name.Substring(index, 2);
            code = (name[index + 1] - 0xDC00) | (((character - 0xD800) << 10) + 0x10000);
        }
        string hex = "0x" + code.ToString("X2", CultureInfo.InvariantCulture);
        string message = index == 0
            ? $"Name cannot begin with the '{display}' character, hexadecimal value {hex}."
            : $"The '{display}' character, hexadecimal value {hex}, cannot be included in a name.";
        throw new XmlProcessingException(message, null, 0, index + 1);
    }
}
