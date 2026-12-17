// Naming algorithms adapted from the .NET Foundation's JsonCamelCaseNamingPolicy and JsonSeparatorNamingPolicy.
// Licensed under the MIT license; see DOTNET-LICENSE.txt in the package.
using System.Text.Xml.Internal;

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
    public static XmlNamingPolicy KebabCaseLower { get; } = new SeparatorCasePolicy(XmlNamingWordCasing.LowerCase, '-');

    /// <summary>Gets the shared policy for invariant uppercase words separated by hyphens.</summary>
    public static XmlNamingPolicy KebabCaseUpper { get; } = new SeparatorCasePolicy(XmlNamingWordCasing.UpperCase, '-');

    /// <summary>Gets the shared policy for invariant lowercase words separated by underscores.</summary>
    public static XmlNamingPolicy SnakeCaseLower { get; } = new SeparatorCasePolicy(XmlNamingWordCasing.LowerCase, '_');

    /// <summary>Gets the shared policy for invariant uppercase words separated by underscores.</summary>
    public static XmlNamingPolicy SnakeCaseUpper { get; } = new SeparatorCasePolicy(XmlNamingWordCasing.UpperCase, '_');

    /// <summary>Gets the shared, stateless policy for invariant Pascal casing.</summary>
    public static XmlNamingPolicy PascalCase { get; } = new SeparatorCasePolicy(XmlNamingWordCasing.PascalCase, separator: null);

    /// <summary>Returns the transformed name. Dictionary writes and property naming reject a null result.</summary>
    public abstract string ConvertName(string name);

    private sealed class SeparatorCasePolicy(XmlNamingWordCasing wordCasing, char? separator) : XmlNamingPolicy
    {
        private readonly XmlNamingWordCasing _wordCasing = wordCasing;
        private readonly char? _separator = separator;

        public override string ConvertName(string name) =>
            XmlNamingPolicyHelpers.ConvertSeparatorCase(name, _wordCasing, _separator);
    }

    private sealed class CamelCasePolicy : XmlNamingPolicy
    {
        public override string ConvertName(string name) =>
            XmlNamingPolicyHelpers.ConvertCamelCase(name);
    }
}
