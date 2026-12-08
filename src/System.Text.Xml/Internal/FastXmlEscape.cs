namespace System.Text.Xml.Internal;

/// <summary>
/// Table-driven XML character escaping shared by the source-generated fast-path writers and the
/// library writer's escaped-run path (issue #273). The generated escape helpers used to inline a
/// per-character comparison chain, so every ordinary character paid for up to seven comparisons
/// before being copied; one 128-entry classification load replaces it. The escape sets and entities
/// are byte-identical to the chains they replace and to <c>Utf8XmlWriter.CharacterEscape</c>'s
/// contract: '&amp;', '&lt;', '&gt;' and CR always escape; '"', LF and TAB escape only in attribute
/// position. Non-ASCII units are never escapable. Legality validation stays separate with
/// <see cref="FastWriteValidation.Validate"/>, called by the generated helpers before escaping.
/// </summary>
public static class FastXmlEscape
{
    // kind: 0 = copy as-is; 1-4 always escape (&amp; &lt; &gt; &#xD;); 5-7 attribute position only (&quot; &#xA; &#x9;).
    private static readonly byte[] Kind = CreateKind();
    private static readonly string?[] Sequences = { null, "&amp;", "&lt;", "&gt;", "&#xD;", "&quot;", "&#xA;", "&#x9;" };

    /// <summary>Appends value to sb escaping XML text content: '&amp;', '&lt;', '&gt;' and CR become entities.</summary>
    public static void AppendText(System.Text.StringBuilder sb, string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            byte kind = KindFor(c);
            if (kind != 0 && kind <= 4) sb.Append(Sequences[kind]);
            else sb.Append(c);
        }
    }

    /// <summary>Appends value to sb escaping an attribute value: the text set plus '"', LF and TAB.</summary>
    public static void AppendAttribute(System.Text.StringBuilder sb, string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            byte kind = KindFor(c);
            if (kind != 0) sb.Append(Sequences[kind]);
            else sb.Append(c);
        }
    }

    /// <summary>The escape kind of one UTF-16 code unit: 0 when the unit needs no escaping.</summary>
    internal static byte KindFor(char c) => (uint)c < 128 ? Kind[c] : (byte)0;

    /// <summary>The entity for a nonzero escape kind.</summary>
    internal static string? SequenceFor(byte kind) => Sequences[kind];

    private static byte[] CreateKind()
    {
        var kind = new byte[128];
        kind['&'] = 1; kind['<'] = 2; kind['>'] = 3; kind['\r'] = 4;
        kind['"'] = 5; kind['\n'] = 6; kind['\t'] = 7;
        return kind;
    }
}