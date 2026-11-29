using System.Globalization;
using System.Xml;

namespace System.Text.Xml.Internal;

internal static class XmlNameValidation
{
    // Legacy framework NCName admission is the Fourth Edition repertoire. Keep the
    // current exception contract until the public XML exception migration.
    internal static void VerifyFourthEditionNCName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        for (int i = 0; i < name.Length; i++)
        {
            char character = name[i];
            if (character != ':' && (i == 0 ? XmlNameCharacters.IsFourthEditionStart(character)
                : XmlNameCharacters.IsFourthEditionCharacter(character))) continue;

            int code = character;
            string display = character == '\0' ? "." : character.ToString();
            if (char.IsHighSurrogate(character) && i + 1 < name.Length && name[i + 1] != '\0')
            {
                // Preserve the existing diagnostic's two-code-unit display and hex value.
                display = name.Substring(i, 2);
                code = (name[i + 1] - 0xDC00) | (((character - 0xD800) << 10) + 0x10000);
            }
            string hex = "0x" + code.ToString("X2", CultureInfo.InvariantCulture);
            string message = i == 0
                ? $"Name cannot begin with the '{display}' character, hexadecimal value {hex}."
                : $"The '{display}' character, hexadecimal value {hex}, cannot be included in a name.";
            throw new XmlException(message, null, 0, i + 1);
        }
    }
}
