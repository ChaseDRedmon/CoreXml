namespace System.Text.Xml.RelaxNg.Internal;

internal static class RelaxNgConstants
{
    internal const string StructureNamespace = "http://relaxng.org/ns/structure/1.0";
    internal const string CompatibilityAnnotationsNamespace = "http://relaxng.org/ns/compatibility/annotations/1.0";
    internal const string XsdDatatypesNamespace = "http://www.w3.org/2001/XMLSchema-datatypes";
    internal const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    internal const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    internal const string NvdlStructureNamespace = "http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0";
    internal const string NvdlInstanceNamespace = "http://purl.oclc.org/dsdl/nvdl/ns/instance/1.0";
    internal const string XsdSchemaNamespace = "http://www.w3.org/2001/XMLSchema";
    internal const string SchematronNamespace = "http://purl.oclc.org/dsdl/schematron";
}

internal enum CombineKind : byte
{
    None = 0,
    Choice = 1,
    Interleave = 2,
}

internal abstract class NameClassAst
{
    internal int Line { get; init; }
    internal int Column { get; init; }
}

internal sealed class AnyNameClassAst : NameClassAst
{
    internal NameClassAst? Except { get; init; }
}

internal sealed class NsNameClassAst : NameClassAst
{
    internal string NamespaceUri { get; init; } = string.Empty;
    internal NameClassAst? Except { get; init; }
}

internal sealed class ExactNameClassAst : NameClassAst
{
    internal string NamespaceUri { get; init; } = string.Empty;
    internal string LocalName { get; init; } = string.Empty;
}

internal sealed class ChoiceNameClassAst : NameClassAst
{
    internal NameClassAst Left { get; init; } = null!;
    internal NameClassAst Right { get; init; } = null!;
}

internal readonly record struct ParamAst(string Name, string Value, int Line, int Column);

internal abstract class PatternAst
{
    internal int Line { get; init; }
    internal int Column { get; init; }
}

internal sealed class EmptyPatternAst : PatternAst
{
    internal static readonly EmptyPatternAst Instance = new();
}

internal sealed class NotAllowedPatternAst : PatternAst
{
    internal static readonly NotAllowedPatternAst Instance = new();
}

internal sealed class TextPatternAst : PatternAst
{
    internal static readonly TextPatternAst Instance = new();
}

internal sealed class ElementPatternAst : PatternAst
{
    internal NameClassAst NameClass { get; init; } = null!;
    internal PatternAst Content { get; init; } = null!;
}

internal sealed class AttributePatternAst : PatternAst
{
    internal NameClassAst NameClass { get; init; } = null!;
    internal PatternAst Content { get; init; } = null!;
    internal string? DefaultValue { get; init; }
}

internal sealed class GroupPatternAst : PatternAst
{
    internal PatternAst Left { get; init; } = null!;
    internal PatternAst Right { get; init; } = null!;
}

internal sealed class InterleavePatternAst : PatternAst
{
    internal PatternAst Left { get; init; } = null!;
    internal PatternAst Right { get; init; } = null!;
}

internal sealed class ChoicePatternAst : PatternAst
{
    internal PatternAst Left { get; init; } = null!;
    internal PatternAst Right { get; init; } = null!;
}

internal sealed class OneOrMorePatternAst : PatternAst
{
    internal PatternAst Child { get; init; } = null!;
}

internal sealed class ZeroOrMorePatternAst : PatternAst
{
    internal PatternAst Child { get; init; } = null!;
}

internal sealed class OptionalPatternAst : PatternAst
{
    internal PatternAst Child { get; init; } = null!;
}

internal sealed class ListPatternAst : PatternAst
{
    internal PatternAst Child { get; init; } = null!;
}

internal sealed class MixedPatternAst : PatternAst
{
    internal PatternAst Child { get; init; } = null!;
}

internal sealed class DataPatternAst : PatternAst
{
    internal string DatatypeLibrary { get; init; } = string.Empty;
    internal string Type { get; init; } = string.Empty;
    internal List<ParamAst> Params { get; } = [];
    internal PatternAst? Except { get; init; }
}

internal sealed class ValuePatternAst : PatternAst
{
    internal string DatatypeLibrary { get; init; } = string.Empty;
    internal string Type { get; init; } = "token";
    internal string NamespaceUri { get; init; } = string.Empty;
    internal string LexicalValue { get; init; } = string.Empty;
    internal Dictionary<string, string>? PrefixBindings { get; init; }
}

internal sealed class RefPatternAst : PatternAst
{
    internal string Name { get; init; } = string.Empty;
    internal bool IsParent { get; init; }
}

internal sealed class DefineAst
{
    internal string Name { get; init; } = string.Empty;
    internal CombineKind Combine { get; init; }
    internal PatternAst Body { get; init; } = null!;
    internal int Line { get; init; }
    internal int Column { get; init; }
}

internal sealed class IncludeAst
{
    internal string Href { get; init; } = string.Empty;
    internal string? InheritedNamespace { get; init; }
    internal string DatatypeLibrary { get; init; } = string.Empty;
    internal List<DefineAst> StartOverrides { get; } = [];
    internal List<DefineAst> DefineOverrides { get; } = [];
    internal int Line { get; init; }
    internal int Column { get; init; }
}

internal sealed class GrammarPatternAst : PatternAst
{
    internal string? EffectiveBaseUri { get; init; }
    internal List<DefineAst> Starts { get; } = [];
    internal List<DefineAst> Defines { get; } = [];
    internal List<IncludeAst> Includes { get; } = [];
}

internal static class RelaxNgXmlTextHelpers
{
    internal static NameClassAst FoldBalancedNameClass(List<NameClassAst> items)
    {
        if (items.Count == 1)
            return items[0];
        return FoldBalancedNameClassRange(items, 0, items.Count);
    }

    private static NameClassAst FoldBalancedNameClassRange(List<NameClassAst> items, int start, int count)
    {
        if (count == 1)
            return items[start];
        if (count == 2)
            return new ChoiceNameClassAst { Left = items[start], Right = items[start + 1], Line = items[start].Line, Column = items[start].Column };
        int mid = count / 2;
        return new ChoiceNameClassAst
        {
            Left = FoldBalancedNameClassRange(items, start, mid),
            Right = FoldBalancedNameClassRange(items, start + mid, count - mid),
            Line = items[start].Line,
            Column = items[start].Column,
        };
    }

    internal static PatternAst FoldBalanced(List<PatternAst> items, Func<PatternAst, PatternAst, PatternAst> factory)
    {
        if (items.Count == 1)
            return items[0];
        return FoldBalancedRange(items, 0, items.Count, factory);
    }

    private static PatternAst FoldBalancedRange(List<PatternAst> items, int start, int count, Func<PatternAst, PatternAst, PatternAst> factory)
    {
        if (count == 1)
            return items[start];
        if (count == 2)
            return factory(items[start], items[start + 1]);
        int mid = count / 2;
        return factory(
            FoldBalancedRange(items, start, mid, factory),
            FoldBalancedRange(items, start + mid, count - mid, factory));
    }

    internal static bool IsAllXmlWhitespace(ReadOnlySpan<char> text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not (' ' or '\t' or '\r' or '\n'))
                return false;
        }
        return true;
    }

    internal static string CollapseXmlWhitespace(string input)
    {
        ReadOnlySpan<char> span = input.AsSpan().Trim([' ', '\t', '\r', '\n']);
        if (span.IsEmpty)
            return string.Empty;

        var sb = new StringBuilder(span.Length);
        bool inWs = false;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                if (!inWs)
                {
                    sb.Append(' ');
                    inWs = true;
                }
            }
            else
            {
                sb.Append(c);
                inWs = false;
            }
        }
        return sb.ToString();
    }

    internal static string ReplaceXmlWhitespace(string input)
    {
        if (input.IndexOfAny('\t', '\r', '\n') < 0)
            return input;
        char[] chars = input.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] is '\t' or '\r' or '\n')
                chars[i] = ' ';
        }
        return new string(chars);
    }

    internal static string ResolveEffectiveUri(string href, string? baseUri)
    {
        if (string.IsNullOrEmpty(baseUri) || Uri.TryCreate(href, UriKind.Absolute, out _))
            return href;
        if (Uri.TryCreate(baseUri, UriKind.Absolute, out Uri? baseAbs) &&
            Uri.TryCreate(baseAbs, href, out Uri? combined))
        {
            return combined.AbsoluteUri;
        }
        int lastSlash = baseUri.AsSpan().LastIndexOf('/');
        if (lastSlash < 0)
            return href;
        return string.Concat(baseUri.AsSpan(0, lastSlash + 1), href);
    }

    internal static bool IsValidNcName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || !IsNameStartChar(name[0]) || name[0] == ':')
            return false;
        for (int i = 1; i < name.Length; i++)
        {
            if (name[i] == ':' || !IsNameChar(name[i]))
                return false;
        }
        return true;
    }

    internal static bool IsValidName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || !IsNameStartChar(name[0]))
            return false;
        for (int i = 1; i < name.Length; i++)
        {
            if (!IsNameChar(name[i]))
                return false;
        }
        return true;
    }

    internal static bool IsValidNmToken(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty)
            return false;
        for (int i = 0; i < name.Length; i++)
        {
            if (!IsNameChar(name[i]))
                return false;
        }
        return true;
    }

    private static bool IsNameStartChar(char c) =>
        c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_' or ':'
            or (>= '\u00C0' and <= '\u00D6') or (>= '\u00D8' and <= '\u00F6')
            or (>= '\u00F8' and <= '\u02FF') or (>= '\u0370' and <= '\u037D')
            or (>= '\u037F' and <= '\u1FFF') or (>= '\u200C' and <= '\u200D')
            or (>= '\u2070' and <= '\u218F') or (>= '\u2C00' and <= '\u2FEF')
            or (>= '\u3001' and <= '\uD7FF') or (>= '\uF900' and <= '\uFDCF')
            or (>= '\uFDF0' and <= '\uFFFD');

    private static bool IsNameChar(char c) =>
        IsNameStartChar(c) || c is '-' or '.' or (>= '0' and <= '9') or '\u00B7'
            or (>= '\u0300' and <= '\u036F') or (>= '\u203F' and <= '\u2040');
}
