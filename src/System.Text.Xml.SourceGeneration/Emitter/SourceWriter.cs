using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace System.Text.Xml.SourceGeneration;

/// <summary>
/// Declarative, allocation-lean C# source builder using zero-allocation <see langword="ref struct"/>
/// <see cref="BlockScope"/> guards so C# <see langword="using"/> statements automatically balance
/// braces and indentation without <c>SyntaxFactory</c> AST overhead.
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

    public static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);

    public static string Literal(char value) => SymbolDisplay.FormatLiteral(value, quote: true);

    // -------------------------------------------------------------------------
    // Declarative C# scopes (use with C# `using (...)` for automatic closing)
    // -------------------------------------------------------------------------

    /// <summary>Opens a block-scoped <c>namespace</c> when <paramref name="namespaceName"/> is non-empty; otherwise returns a no-op scope.</summary>
    public BlockScope Namespace(string? namespaceName) =>
        string.IsNullOrEmpty(namespaceName)
            ? BlockScope.NoOp
            : Block("namespace " + namespaceName);

    public BlockScope TypeDeclaration(string header) => Block(header);

    public BlockScope Method(string signature) => Block(signature);

    public BlockScope If(string condition) => Block("if (" + condition + ")");

    public BlockScope ElseIf(string condition) => Block("else if (" + condition + ")");

    public BlockScope Else() => Block("else");

    public BlockScope While(string condition) => Block("while (" + condition + ")");

    public BlockScope For(string header) => Block("for (" + header + ")");

    public BlockScope ForEach(string header) => Block("foreach (" + header + ")");

    public BlockScope Switch(string expression) => Block("switch (" + expression + ")");

    public BlockScope Case(string label)
    {
        WriteLine("case " + label + ":");
        _indentation++;
        return new BlockScope(this, ScopeKind.IndentOnly, closingSuffix: null);
    }

    public BlockScope DefaultCase()
    {
        WriteLine("default:");
        _indentation++;
        return new BlockScope(this, ScopeKind.IndentOnly, closingSuffix: null);
    }

    public BlockScope Try() => Block("try");

    public BlockScope Catch(string? declaration = null) =>
        string.IsNullOrEmpty(declaration)
            ? Block("catch")
            : Block("catch (" + declaration + ")");

    public BlockScope Finally() => Block("finally");

    public BlockScope Block()
    {
        WriteLine("{");
        _indentation++;
        return new BlockScope(this, ScopeKind.Brace, closingSuffix: null);
    }

    public BlockScope Block(string header, string? closingSuffix = null)
    {
        WriteLine(header);
        WriteLine("{");
        _indentation++;
        return new BlockScope(this, ScopeKind.Brace, closingSuffix);
    }

    public BlockScope ConditionalBlock(bool emit, string header, string? closingSuffix = null) =>
        emit ? Block(header, closingSuffix) : BlockScope.NoOp;

    public BlockScope IndentScope()
    {
        _indentation++;
        return new BlockScope(this, ScopeKind.IndentOnly, closingSuffix: null);
    }

    // -------------------------------------------------------------------------
    // Manual indentation / block controls
    // -------------------------------------------------------------------------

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

    public void CloseBlock(string? suffix = null)
    {
        if (_indentation > 0)
            _indentation--;
        WriteIndent();
        _sb.Append('}');
        if (!string.IsNullOrEmpty(suffix))
            _sb.Append(suffix);
        _sb.AppendLine();
    }

    // -------------------------------------------------------------------------
    // Fluent statement & expression writers
    // -------------------------------------------------------------------------

    public SourceWriter WriteLine()
    {
        _sb.AppendLine();
        return this;
    }

    public SourceWriter WriteLine(string line)
    {
        if (line.Length != 0)
        {
            WriteIndent();
            _sb.Append(line);
        }
        _sb.AppendLine();
        return this;
    }

    public SourceWriter WriteSummary(string summary) =>
        WriteLine("/// <summary>" + summary + "</summary>");

    public SourceWriter WriteAttribute(string attributeExpression) =>
        WriteLine("[" + attributeExpression + "]");

    public SourceWriter WriteReturn(string? expression = null) =>
        string.IsNullOrEmpty(expression)
            ? WriteLine("return;")
            : WriteLine("return " + expression + ";");

    public SourceWriter WriteThrow(string exceptionType, string messageExpression)
    {
        WriteIndent();
        _sb.Append("throw new ").Append(exceptionType).Append('(').Append(messageExpression).AppendLine(");");
        return this;
    }

    public SourceWriter WriteThrowIfNull(string argumentExpression) =>
        WriteLine("global::System.ArgumentNullException.ThrowIfNull(" + argumentExpression + ");");

    public SourceWriter WriteCall(string target, params ReadOnlySpan<string> arguments)
    {
        WriteIndent();
        _sb.Append(target).Append('(');
        for (int i = 0; i < arguments.Length; i++)
        {
            if (i != 0)
                _sb.Append(", ");
            _sb.Append(arguments[i]);
        }
        _sb.AppendLine(");");
        return this;
    }

    public SourceWriter WriteIndented(string text)
    {
        WriteIndent();
        _sb.Append(text);
        return this;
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

    public SourceWriter AppendLine()
    {
        _sb.AppendLine();
        return this;
    }

    public SourceWriter AppendLine(string text)
    {
        _sb.AppendLine(text);
        return this;
    }

    public override string ToString() => _sb.ToString();

    private void WriteIndent()
    {
        if (_indentation > 0)
            _sb.Append(' ', _indentation * 4);
    }

    internal enum ScopeKind : byte
    {
        NoOp = 0,
        Brace = 1,
        IndentOnly = 2,
    }

    /// <summary>
    /// Zero-allocation stack guard returned by <see cref="SourceWriter"/> scope methods.
    /// Disposing automatically restores indentation and emits the matching closing brace (plus any suffix).
    /// </summary>
    internal readonly ref struct BlockScope
    {
        private readonly SourceWriter? _writer;
        private readonly ScopeKind _kind;
        private readonly string? _closingSuffix;

        internal static BlockScope NoOp => default;

        internal BlockScope(SourceWriter writer, ScopeKind kind, string? closingSuffix)
        {
            _writer = writer;
            _kind = kind;
            _closingSuffix = closingSuffix;
        }

        public void Dispose()
        {
            if (_writer is null)
                return;

            if (_kind == ScopeKind.Brace)
            {
                _writer.CloseBlock(_closingSuffix);
            }
            else if (_kind == ScopeKind.IndentOnly)
            {
                _writer.Unindent();
            }
        }
    }
}
