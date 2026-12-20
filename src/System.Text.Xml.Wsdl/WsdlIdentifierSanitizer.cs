using System.Collections.Frozen;
using System.Globalization;

namespace System.Text.Xml.Wsdl;

/// <summary>
/// Strictly sanitizes untrusted WSDL/XSD identifiers into collision-free ASCII C# identifiers and
/// escapes string literals so malicious WSDL names cannot inject arbitrary C# code.
/// </summary>
public static class WsdlIdentifierSanitizer
{
    private static readonly FrozenSet<string> s_keywords = new[]
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
        "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else", "enum",
        "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto",
        "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace",
        "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public",
        "readonly", "record", "ref", "required", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc",
        "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint",
        "ulong", "unchecked", "unsafe", "ushort", "using", "var", "virtual", "void", "volatile", "while",
        "add", "allows", "alias", "and", "ascending", "args", "async", "await", "by", "descending",
        "dynamic", "equals", "extension", "field", "file", "from", "get", "global", "group", "init",
        "into", "join", "let", "managed", "nameof", "nint", "not", "notnull", "nuint", "on",
        "or", "orderby", "partial", "remove", "scoped", "select", "set", "unmanaged", "value", "when",
        "where", "with", "yield",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Sanitizes a WSDL or XSD identifier into a safe ASCII PascalCase C# type or member name.</summary>
    public static string SanitizePascalCase(string rawName, string fallback = "Item")
    {
        ArgumentNullException.ThrowIfNull(rawName);
        ArgumentException.ThrowIfNullOrEmpty(fallback);

        var sb = new StringBuilder(rawName.Length + 4);
        bool capitalizeNext = true;

        for (int i = 0; i < rawName.Length; i++)
        {
            char ch = rawName[i];
            if (IsAsciiAlphaNumeric(ch))
            {
                if (capitalizeNext && ch is >= 'a' and <= 'z')
                    sb.Append((char)(ch - 32));
                else
                    sb.Append(ch);
                capitalizeNext = false;
            }
            else if (ch == '_')
            {
                capitalizeNext = true;
                if (sb.Length > 0 && sb[^1] != '_')
                    sb.Append('_');
            }
            else
            {
                capitalizeNext = true;
            }
        }

        while (sb.Length > 0 && sb[^1] == '_')
            sb.Length--;

        if (sb.Length == 0)
            sb.Append(fallback);

        if (sb[0] is >= '0' and <= '9')
            sb.Insert(0, '_');

        string candidate = sb.ToString();
        if (IsReservedIdentifier(candidate))
            return candidate + "Value";

        if (candidate[0] is >= 'a' and <= 'z')
            candidate = string.Concat(((char)(candidate[0] - 32)).ToString(), candidate.AsSpan(1));

        return candidate;
    }

    /// <summary>Sanitizes a WSDL/XSD namespace string into a dotted C# namespace identifier.</summary>
    public static string SanitizeNamespace(string rawNamespace, string fallback = "GeneratedWsdl")
    {
        ArgumentNullException.ThrowIfNull(rawNamespace);
        string[] parts = rawNamespace.Split(['.', '/', ':', '-', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return fallback;

        var sb = new StringBuilder(rawNamespace.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            string segment = SanitizePascalCase(parts[i], "Ns");
            if (sb.Length > 0)
                sb.Append('.');
            sb.Append(segment);
        }

        return sb.Length == 0 ? fallback : sb.ToString();
    }

    /// <summary>Allocates a collision-free identifier within <paramref name="usedNames"/>.</summary>
    public static string MakeUnique(string sanitizedName, ISet<string> usedNames, string? enclosingTypeName = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(sanitizedName);
        ArgumentNullException.ThrowIfNull(usedNames);

        string candidate = sanitizedName;
        if (enclosingTypeName is not null && string.Equals(candidate, enclosingTypeName, StringComparison.Ordinal))
            candidate += "Member";

        if (IsMemberNameReserved(candidate))
            candidate += "Value";

        if (usedNames.Add(candidate))
            return candidate;

        int suffix = 2;
        while (true)
        {
            string numbered = string.Create(CultureInfo.InvariantCulture, $"{candidate}_{suffix}");
            if (usedNames.Add(numbered))
                return numbered;
            suffix++;
        }
    }

    /// <summary>Escapes an arbitrary string into a safe double-quoted C# string literal.</summary>
    public static string EscapeStringLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var sb = new StringBuilder(value.Length + 8);
        sb.Append('"');
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                default:
                    if (ch is < ' ' or > '~')
                        sb.Append(CultureInfo.InvariantCulture, $"\\u{(int)ch:X4}");
                    else
                        sb.Append(ch);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static bool IsAsciiAlphaNumeric(char ch) =>
        (ch >= 'A' && ch <= 'Z') ||
        (ch >= 'a' && ch <= 'z') ||
        (ch >= '0' && ch <= '9');

    private static bool IsReservedIdentifier(string name) =>
        s_keywords.Contains(name) || s_keywords.Contains(name.ToLowerInvariant());

    private static bool IsMemberNameReserved(string name) =>
        string.Equals(name, "Equals", StringComparison.Ordinal) ||
        string.Equals(name, "GetHashCode", StringComparison.Ordinal) ||
        string.Equals(name, "ToString", StringComparison.Ordinal) ||
        string.Equals(name, "GetType", StringComparison.Ordinal) ||
        string.Equals(name, "MemberwiseClone", StringComparison.Ordinal) ||
        string.Equals(name, "Finalize", StringComparison.Ordinal) ||
        string.Equals(name, "ReferenceEquals", StringComparison.Ordinal);
}
