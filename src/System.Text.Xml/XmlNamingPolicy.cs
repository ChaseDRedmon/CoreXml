// Naming algorithms adapted from the .NET Foundation's JsonCamelCaseNamingPolicy and JsonSeparatorNamingPolicy.
// Licensed under the MIT license; see DOTNET-LICENSE.txt in the package.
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
    public static XmlNamingPolicy KebabCaseLower { get; } = new SeparatorCasePolicy(lowercase: true, '-');

    /// <summary>Gets the shared policy for invariant uppercase words separated by hyphens.</summary>
    public static XmlNamingPolicy KebabCaseUpper { get; } = new SeparatorCasePolicy(lowercase: false, '-');

    /// <summary>Gets the shared policy for invariant lowercase words separated by underscores.</summary>
    public static XmlNamingPolicy SnakeCaseLower { get; } = new SeparatorCasePolicy(lowercase: true, '_');

    /// <summary>Gets the shared policy for invariant uppercase words separated by underscores.</summary>
    public static XmlNamingPolicy SnakeCaseUpper { get; } = new SeparatorCasePolicy(lowercase: false, '_');

    /// <summary>Returns the transformed name. Dictionary writes reject a null result.</summary>
    public abstract string ConvertName(string name);

    private sealed class SeparatorCasePolicy(bool lowercase, char separator) : XmlNamingPolicy
    {
        private readonly bool _lowercase = lowercase;
        private readonly char _separator = separator;

        public override string ConvertName(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            // ponytail: local StringBuilder favors simplicity over pooled buffers; pool only after measured allocation pressure.
            var output = new StringBuilder(name.Length);
            var state = SeparatorState.NotStarted;
            for (int i = 0; i < name.Length; i++)
            {
                // UTF-16 char categories deliberately leave supplementary letters and other categories unchanged.
                char current = name[i];
                var category = char.GetUnicodeCategory(current);
                switch (category)
                {
                    case UnicodeCategory.UppercaseLetter:
                        if (state is SeparatorState.LowercaseLetterOrDigit or SeparatorState.SpaceSeparator ||
                            (state == SeparatorState.UppercaseLetter && i + 1 < name.Length && char.IsLower(name[i + 1])))
                            output.Append(_separator);
                        output.Append(_lowercase ? char.ToLowerInvariant(current) : current);
                        state = SeparatorState.UppercaseLetter;
                        break;
                    case UnicodeCategory.LowercaseLetter:
                    case UnicodeCategory.DecimalDigitNumber:
                        if (state == SeparatorState.SpaceSeparator) output.Append(_separator);
                        output.Append(!_lowercase && category == UnicodeCategory.LowercaseLetter ? char.ToUpperInvariant(current) : current);
                        state = SeparatorState.LowercaseLetterOrDigit;
                        break;
                    case UnicodeCategory.SpaceSeparator:
                        if (state != SeparatorState.NotStarted) state = SeparatorState.SpaceSeparator;
                        break;
                    default:
                        output.Append(current);
                        state = SeparatorState.NotStarted;
                        break;
                }
            }
            return output.ToString();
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
