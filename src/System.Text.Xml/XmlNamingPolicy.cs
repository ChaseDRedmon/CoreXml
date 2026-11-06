// Camel-case algorithm adapted from the .NET Foundation's JsonCamelCaseNamingPolicy.
// Licensed under the MIT license; see DOTNET-LICENSE.txt in the package.
namespace System.Text.Xml;

/// <summary>Transforms logical names using caller-provided behavior.</summary>
/// <remarks>DictionaryKeyPolicy uses the result as an XML attribute value, not an element name.
/// Implementations are responsible for their own state and concurrent use.</remarks>
public abstract class XmlNamingPolicy
{
    /// <summary>Gets the shared, stateless policy for invariant camel casing.</summary>
    /// <remarks>Rejects null. Uses UTF-16 character casing, not Unicode normalization or XML-name validation.</remarks>
    public static XmlNamingPolicy CamelCase { get; } = new CamelCasePolicy();

    /// <summary>Returns the transformed name. Dictionary writes reject a null result.</summary>
    public abstract string ConvertName(string name);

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
