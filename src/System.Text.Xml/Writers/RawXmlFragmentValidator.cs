using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Xml.Internal.Reader;

namespace System.Text.Xml;

// Private raw-only policy. Structured writes do not consume these limits.
internal sealed class RawXmlFragmentValidator
{
    internal const int MaxContentLength = 1024 * 1024;
    internal const int MaxContextLength = 1024 * 1024;
    internal const int MaxBindings = 4096;
    private int _remainingWork = 16 * 1024 * 1024;

    internal void Charge(long units)
    {
        if (units < 0 || units > _remainingWork)
            ThrowHelper.ThrowInvalidOperationException("Raw XML validation work quota exceeded.");
        _remainingWork -= (int)units;
    }

    internal void InspectScope(Utf8XmlNamespaceScope scope)
    {
        CheckBindingCount(scope);
        foreach (var binding in scope.RawBindings())
            Charge(1L + binding.Key.Length + binding.Value.Length);
    }

    private static void CheckBindingCount(Utf8XmlNamespaceScope scope)
    {
        if (scope.RawBindingCount > MaxBindings)
            ThrowHelper.ThrowInvalidOperationException("Raw XML namespace binding quota exceeded.");
    }

    internal void Validate(string content, Utf8XmlNamespaceScope scope, int bracketSuffix,
        int depthLimit, int maxNameLength, int maxAttributes, bool fourthEdition)
    {
        CheckBindingCount(scope);
        // Measure before allocating the escaped context. Charge before scanning each URI.
        long contextLength = "<r>".Length + "</r>".Length + bracketSuffix;
        string defaultNamespace = string.Empty;
        foreach (var binding in scope.RawBindings())
        {
            Charge(1L + binding.Key.Length + binding.Value.Length);
            if (binding.Key.Length == 0) defaultNamespace = binding.Value;
            contextLength += binding.Key.Length == 0 ? " xmlns=\"\"".Length
                : " xmlns:=\"\"".Length + (long)binding.Key.Length;
            if (contextLength > MaxContextLength) ContextLimit();
            foreach (char ch in binding.Value)
            {
                contextLength += Utf8XmlWriter.CharacterEscape(ch, attribute: true)?.Length ?? 1;
                if (contextLength > MaxContextLength) ContextLimit();
            }
        }
        // Charge the entire synthetic input before allocation, location inspection or parsing.
        int inputLength = checked((int)contextLength + content.Length);
        Charge(inputLength);
        var input = new StringBuilder(inputLength);
        input.Append("<r");
        foreach (var binding in scope.RawBindings())
        {
            input.Append(" xmlns");
            if (binding.Key.Length != 0) input.Append(':').Append(binding.Key);
            input.Append("=\"");
            AppendAttribute(input, binding.Value);
            input.Append('"');
        }
        input.Append('>').Append(']', bracketSuffix).Append(content);
        // Match ParserInput's XML 1.0 physical UTF-16 coordinates, including CRLF.
        int line = 1, column = 1;
        bool previousCr = false;
        for (int i = 0; i < input.Length; i++)
        {
            char ch = input[i];
            if (ch == '\r' || (ch == '\n' && !previousCr)) { line++; column = 1; }
            else if (ch != '\n') column++;
            previousCr = ch == '\r';
        }
        var closingOrigin = new SourceLocation("", line, column, 0);
        input.Append("</r>");
        using var source = new StringReader(input.ToString());
        using var reader = new StandardXmlReader(source, allowDtd: false,
            documentLimit: inputLength, entityLimit: inputLength, elementDepthLimit: depthLimit,
            xml11: false, fourthEdition: fourthEdition);
        if (!reader.Read() || !IsWrapper(reader, CoreXmlNodeType.Element, defaultNamespace) ||
            reader.IsEmptyElement || reader.ValidationLocation != new SourceLocation("", 1, 1, 0))
            InvalidFragment();
        bool closed = false;
        while (reader.Read())
        {
            if (reader.Depth == 0)
            {
                if (closed || !IsWrapper(reader, CoreXmlNodeType.EndElement, defaultNamespace) ||
                    reader.ValidationLocation != closingOrigin)
                    InvalidFragment();
                closed = true;
                continue;
            }
            if (closed) InvalidFragment();
            if (reader.Name.Length > maxNameLength ||
                (reader.NodeType == CoreXmlNodeType.Element && reader.AttributeCount > maxAttributes))
                ThrowHelper.ThrowInvalidOperationException("Raw XML fragment name or attribute quota exceeded.");
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                for (int i = 0; i < reader.AttributeCount; i++)
                {
                    reader.MoveToAttribute(i);
                    if (reader.Name.Length > maxNameLength)
                        ThrowHelper.ThrowInvalidOperationException("Raw XML fragment attribute name quota exceeded.");
                }
                reader.MoveToElement();
            }
        }
        if (!closed || reader.ReadState != CoreXmlReadState.EndOfFile) InvalidFragment();
    }

    private static bool IsWrapper(StandardXmlReader reader, CoreXmlNodeType type, string uri) =>
        reader.NodeType == type && reader.Depth == 0 && string.Equals(reader.Name, "r", StringComparison.Ordinal) &&
string.Equals(reader.LocalName, "r", StringComparison.Ordinal) && reader.Prefix.Length == 0 && string.Equals(reader.NamespaceURI, uri, StringComparison.Ordinal);

    private static void AppendAttribute(StringBuilder builder, string value)
    {
        foreach (char ch in value)
        {
            string? escape = Utf8XmlWriter.CharacterEscape(ch, attribute: true);
            if (escape is null) builder.Append(ch);
            else builder.Append(escape);
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ContextLimit() =>
        ThrowHelper.ThrowInvalidOperationException("Raw XML escaped namespace context quota exceeded.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InvalidFragment() =>
        ThrowHelper.ThrowXmlProcessingException("A complete XML element-content fragment is required per raw call.");
}
