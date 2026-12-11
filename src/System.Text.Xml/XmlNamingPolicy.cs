// Naming algorithms adapted from the .NET Foundation's JsonCamelCaseNamingPolicy and JsonSeparatorNamingPolicy.
// Licensed under the MIT license; see DOTNET-LICENSE.txt in the package.
using System.Buffers;
using System.Globalization;

namespace System.Text.Xml;

/// <summary>Transforms logical names using caller-provided behavior.</summary>
/// <remarks>DictionaryKeyPolicy uses the result as an XML attribute value, not an element name.
/// Implementations are responsible for their own state and concurrent use.</remarks>
public abstract class XmlNamingPolicy
{
    /// <summary>Gets the shared, stateless policy for invariant camel casing.</summary>
    /// <remarks>Rejects null. Uses UTF-16 character casing, not Unicode normalization or XML-name validation.</remarks>
    public static XmlNamingPolicy CamelCase { get; } = new CamelCasePolicy();

    /// <summary>Gets the shared policy for invariant lowercase words separated by hyphens.</summary>
    public static XmlNamingPolicy KebabCaseLower { get; } = new SeparatorCasePolicy(WordCasing.LowerCase, '-');

    /// <summary>Gets the shared policy for invariant uppercase words separated by hyphens.</summary>
    public static XmlNamingPolicy KebabCaseUpper { get; } = new SeparatorCasePolicy(WordCasing.UpperCase, '-');

    /// <summary>Gets the shared policy for invariant lowercase words separated by underscores.</summary>
    public static XmlNamingPolicy SnakeCaseLower { get; } = new SeparatorCasePolicy(WordCasing.LowerCase, '_');

    /// <summary>Gets the shared policy for invariant uppercase words separated by underscores.</summary>
    public static XmlNamingPolicy SnakeCaseUpper { get; } = new SeparatorCasePolicy(WordCasing.UpperCase, '_');

    /// <summary>Gets the shared, stateless policy for invariant Pascal casing.</summary>
    public static XmlNamingPolicy PascalCase { get; } = new SeparatorCasePolicy(WordCasing.PascalCase, separator: null);

    /// <summary>Returns the transformed name. Dictionary writes and property naming reject a null result.</summary>
    public abstract string ConvertName(string name);

    private enum WordCasing { LowerCase, UpperCase, PascalCase }

    private sealed class SeparatorCasePolicy(WordCasing wordCasing, char? separator) : XmlNamingPolicy
    {
        private readonly WordCasing _wordCasing = wordCasing;
        private readonly char? _separator = separator;

        public override string ConvertName(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            // Each UTF-16 code unit emits at most one separator and one character.
            int capacity = checked(name.Length * 2);
            char[]? rented = null;
            Span<char> buffer = capacity <= 256
                ? stackalloc char[capacity]
                : (rented = ArrayPool<char>.Shared.Rent(capacity));
            try
            {
                return new string(buffer[..Convert(name, buffer)]);
            }
            finally
            {
                if (rented is not null) ArrayPool<char>.Shared.Return(rented, clearArray: true);
            }
        }

        private int Convert(string name, Span<char> destination)
        {
            int written = 0;
            var state = SeparatorState.NotStarted;
            for (int i = 0; i < name.Length; i++)
            {
                // UTF-16 char categories deliberately leave supplementary letters and other categories unchanged.
                char current = name[i];
                var category = char.GetUnicodeCategory(current);
                switch (category)
                {
                    case UnicodeCategory.UppercaseLetter:
                        bool upperWordStart = false;
                        switch (state)
                        {
                            case SeparatorState.NotStarted:
                                upperWordStart = true;
                                break;
                            case SeparatorState.LowercaseLetterOrDigit:
                            case SeparatorState.SpaceSeparator:
                                upperWordStart = true;
                                if (_separator.HasValue) destination[written++] = _separator.Value;
                                break;
                            case SeparatorState.UppercaseLetter:
                                if (i + 1 < name.Length && char.IsLower(name[i + 1]))
                                {
                                    upperWordStart = true;
                                    if (_separator.HasValue) destination[written++] = _separator.Value;
                                }
                                break;
                        }
                        destination[written++] = _wordCasing switch
                        {
                            WordCasing.LowerCase => char.ToLowerInvariant(current),
                            WordCasing.PascalCase => upperWordStart ? current : char.ToLowerInvariant(current),
                            _ => current
                        };
                        state = SeparatorState.UppercaseLetter;
                        break;
                    case UnicodeCategory.LowercaseLetter:
                    case UnicodeCategory.DecimalDigitNumber:
                        bool lowerWordStart = state is SeparatorState.NotStarted or SeparatorState.SpaceSeparator;
                        if (state == SeparatorState.SpaceSeparator && _separator.HasValue) destination[written++] = _separator.Value;
                        char ch = current;
                        if (category == UnicodeCategory.LowercaseLetter)
                        {
                            ch = _wordCasing switch
                            {
                                WordCasing.UpperCase => char.ToUpperInvariant(current),
                                WordCasing.PascalCase => lowerWordStart ? char.ToUpperInvariant(current) : current,
                                _ => current
                            };
                        }
                        destination[written++] = ch;
                        state = SeparatorState.LowercaseLetterOrDigit;
                        break;
                    case UnicodeCategory.SpaceSeparator:
                        if (state != SeparatorState.NotStarted) state = SeparatorState.SpaceSeparator;
                        break;
                    default:
                        destination[written++] = current;
                        state = SeparatorState.NotStarted;
                        break;
                }
            }
            return written;
        }

        private enum SeparatorState { NotStarted, UppercaseLetter, LowercaseLetterOrDigit, SpaceSeparator }
    }

    private sealed class CamelCasePolicy : XmlNamingPolicy
    {
        public override string ConvertName(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            if (name.Length == 0 || !char.IsUpper(name[0])) return name;
            return string.Create(name.Length, name, static (chars, value) =>
            {
                value.CopyTo(chars);
                // ponytail: UTF-16 char casing leaves supplementary letters unchanged; Rune casing needs versioned semantics.
                for (int i = 0; i < chars.Length; i++)
                {
                    if (i == 1 && !char.IsUpper(chars[i])) break;
                    if (i > 0 && i + 1 < chars.Length && !char.IsUpper(chars[i + 1]))
                    {
                        if (chars[i + 1] == ' ') chars[i] = char.ToLowerInvariant(chars[i]);
                        break;
                    }
                    chars[i] = char.ToLowerInvariant(chars[i]);
                }
            });
        }
    }
}
