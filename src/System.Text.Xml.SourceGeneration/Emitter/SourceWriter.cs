using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace System.Text.Xml.SourceGeneration;

/// <summary>
/// Lightweight, allocation-lean C# source writer modeled after dotnet/runtime's <c>SourceWriter</c>.
/// Manages indentation, block scopes, string literal escaping, and UTF-8 byte-span literals without
/// <c>SyntaxFactory</c> AST overhead.
/// </summary>
internal sealed class SourceWriter
{
    private readonly StringBuilder _sb;
    private int _indentation;

    public SourceWriter(int initialCapacity = 4096) => _sb = new StringBuilder(initialCapacity);

    public SourceWriter(StringBuilder existing) => _sb = existing;

    public int Indentation
    {
        get => _indentation;
        set => _indentation = value < 0 ? 0 : value;
    }

    public StringBuilder Builder => _sb;

    public void Indent() => _indentation++;

    public void Unindent()
    {
        if (_indentation > 0)
            _indentation--;
    }

    public void OpenBlock(string header)
    {
        WriteLine(header);
        WriteLine("{");
        _indentation++;
    }

    public void OpenBlock()
    {
        WriteLine("{");
        _indentation++;
    }

    public void CloseBlock(string suffix = "")
    {
        if (_indentation > 0)
            _indentation--;
        WriteIndent();
        _sb.Append('}');
        if (suffix.Length != 0)
            _sb.Append(suffix);
        _sb.AppendLine();
    }

    public void WriteLine() => _sb.AppendLine();

    public void WriteLine(string line)
    {
        if (line.Length != 0)
        {
            WriteIndent();
            _sb.Append(line);
        }
        _sb.AppendLine();
    }

    public void WriteIndented(string text)
    {
        WriteIndent();
        _sb.Append(text);
    }

    public SourceWriter Append(string text)
    {
        _sb.Append(text);
        return this;
    }

    public SourceWriter Append(char ch)
    {
        _sb.Append(ch);
        return this;
    }

    public SourceWriter Append(int value)
    {
        _sb.Append(value.ToString(CultureInfo.InvariantCulture));
        return this;
    }

    public SourceWriter AppendLiteral(string value)
    {
        _sb.Append(SymbolDisplay.FormatLiteral(value, quote: true));
        return this;
    }

    public void AppendLine() => _sb.AppendLine();

    public void AppendLine(string text) => _sb.AppendLine(text);

    public override string ToString() => _sb.ToString();

    private void WriteIndent()
    {
        if (_indentation > 0)
            _sb.Append(' ', _indentation * 4);
    }
}
