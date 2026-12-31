// Naming algorithms adapted from the .NET Foundation's JsonCamelCaseNamingPolicy and JsonSeparatorNamingPolicy.
// Licensed under the MIT license; see DOTNET-LICENSE.txt in the package.
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CoreXml.Internal;

internal enum XmlNamingWordCasing
{
    LowerCase,
    UpperCase,
    PascalCase,
}

internal static class XmlNamingPolicyHelpers
{
    private enum SeparatorState
    {
        NotStarted,
        UppercaseLetter,
        LowercaseLetterOrDigit,
        SpaceSeparator,
    }

    internal static string ConvertCamelCase(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0 || !char.IsUpper(name[0]))
            return name;

        return string.Create(name.Length, name, static (chars, value) =>
        {
            value.CopyTo(chars);
            // UTF-16 char casing leaves supplementary letters unchanged.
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

    internal static string ConvertSeparatorCase(string name, XmlNamingWordCasing wordCasing, char? separator)
    {
        ArgumentNullException.ThrowIfNull(name);
        // Each UTF-16 code unit emits at most one separator and one character.
        int capacity = checked(name.Length * 2);
        char[]? rented = null;
        CharBuffer256 storage = default;
        Span<char> buffer = capacity <= 256
            ? storage.AsSpan(capacity)
            : (rented = ArrayPool<char>.Shared.Rent(capacity));
        try
        {
            return new string(buffer[..ConvertSeparatorCore(name, wordCasing, separator, buffer)]);
        }
        finally
        {
            if (rented is not null)
            {
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(rented.AsSpan()));
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
            }
        }
    }

    private static int ConvertSeparatorCore(string name, XmlNamingWordCasing wordCasing, char? separator, Span<char> destination)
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
                            if (separator.HasValue) destination[written++] = separator.Value;
                            break;
                        case SeparatorState.UppercaseLetter:
                            if (i + 1 < name.Length && char.IsLower(name[i + 1]))
                            {
                                upperWordStart = true;
                                if (separator.HasValue) destination[written++] = separator.Value;
                            }
                            break;
                    }
                    destination[written++] = wordCasing switch
                    {
                        XmlNamingWordCasing.LowerCase => char.ToLowerInvariant(current),
                        XmlNamingWordCasing.PascalCase => upperWordStart ? current : char.ToLowerInvariant(current),
                        _ => current,
                    };
                    state = SeparatorState.UppercaseLetter;
                    break;
                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.DecimalDigitNumber:
                    bool lowerWordStart = state is SeparatorState.NotStarted or SeparatorState.SpaceSeparator;
                    if (state == SeparatorState.SpaceSeparator && separator.HasValue) destination[written++] = separator.Value;
                    char ch = current;
                    if (category == UnicodeCategory.LowercaseLetter)
                    {
                        ch = wordCasing switch
                        {
                            XmlNamingWordCasing.UpperCase => char.ToUpperInvariant(current),
                            XmlNamingWordCasing.PascalCase => lowerWordStart ? char.ToUpperInvariant(current) : current,
                            _ => current,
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

    private ref struct CharBuffer256
    {
        [InlineArray(256)]
        private struct Storage
        {
            private char _element0;
        }

        private Storage _storage;

#pragma warning disable MA0102
        [UnscopedRef]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<char> AsSpan(int length) => ((Span<char>)_storage)[..length];
#pragma warning restore MA0102
    }
}
