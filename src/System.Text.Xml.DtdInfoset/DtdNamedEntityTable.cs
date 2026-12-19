using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace System.Text.Xml.DtdInfoset;

/// <summary>
/// Immutable, bounded allowlist of named character entities compiled into pure numeric character
/// reference declarations (<c>&lt;!ENTITY name "&amp;#xHEX;"&gt;</c>) for prolog-only injection.
/// </summary>
public sealed class DtdNamedEntityTable
{
    private const int DefaultMaxEntries = 4096;
    private const int MaxReplacementLength = 64;

    private static readonly ReadOnlyDictionary<string, string> s_emptyDictionary =
        new(new Dictionary<string, string>(StringComparer.Ordinal));

    private readonly ReadOnlyDictionary<string, string> _entities;
    private readonly string _externalSubsetText;
    private readonly byte[] _externalSubsetUtf8Bytes;
    private readonly bool _isAsciiOnly;

    private DtdNamedEntityTable(
        ReadOnlyDictionary<string, string> entities,
        string externalSubsetText,
        byte[] externalSubsetUtf8Bytes,
        bool isAsciiOnly)
    {
        _entities = entities;
        _externalSubsetText = externalSubsetText;
        _externalSubsetUtf8Bytes = externalSubsetUtf8Bytes;
        _isAsciiOnly = isAsciiOnly;
    }

    /// <summary>Gets an empty named character entity table.</summary>
    public static DtdNamedEntityTable Empty { get; } =
        new(s_emptyDictionary, string.Empty, [], isAsciiOnly: true);

    /// <summary>
    /// Gets the pre-compiled allowlist of standard MathML, JATS, and publishing named character entities
    /// (typography, Greek upper/lower, math operators, relations, arrows, sets, and symbols).
    /// </summary>
    public static DtdNamedEntityTable MathMlAndJats { get; } = BuildMathMlAndJats();

    /// <summary>Gets the number of named entity entries in this table.</summary>
    public int Count => _entities.Count;

    /// <summary>Gets the read-only ordinal mapping from entity name to replacement text.</summary>
    public IReadOnlyDictionary<string, string> Entities => _entities;

    internal string ExternalSubsetText => _externalSubsetText;

    internal ReadOnlyMemory<byte> ExternalSubsetUtf8Bytes => _externalSubsetUtf8Bytes;

    internal bool IsAsciiOnly => _isAsciiOnly;

    /// <summary>Looks up a named character entity by ordinal name.</summary>
    public bool TryGetValue(string name, [NotNullWhen(true)] out string? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _entities.TryGetValue(name, out value);
    }

    /// <summary>
    /// Creates a validated, immutable named character entity table.
    /// Rejects predefined XML entities (<c>lt</c>, <c>gt</c>, <c>amp</c>, <c>apos</c>, <c>quot</c>),
    /// invalid XML NCNames, illegal XML 1.0 characters or unpaired surrogates, duplicate names,
    /// oversized replacement values (&gt; 64 UTF-16 code units), and tables exceeding <paramref name="maxEntries"/>.
    /// </summary>
    public static DtdNamedEntityTable Create(IEnumerable<KeyValuePair<string, string>> entities, int maxEntries = DefaultMaxEntries)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var builder = new StringBuilder();
        bool isAsciiOnly = true;

        foreach (KeyValuePair<string, string> entry in entities)
        {
            if (map.Count >= maxEntries)
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"Named entity table exceeds the maximum entry count of {maxEntries}."),
                    nameof(entities));
            }

            string name = entry.Key;
            string value = entry.Value;

            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("Entity name cannot be null or empty.", nameof(entities));
            }

            if (IsPredefinedXmlEntity(name))
            {
                throw new ArgumentException($"Predefined XML entity '{name}' cannot be overridden in a named entity table.", nameof(entities));
            }

            if (!XmlName.IsValidNCName(name))
            {
                throw new ArgumentException($"Entity name '{name}' is not a valid XML 1.0 NCName.", nameof(entities));
            }

            if (value is null)
            {
                throw new ArgumentException($"Replacement value for entity '{name}' cannot be null.", nameof(entities));
            }

            if (value.Length > MaxReplacementLength)
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"Replacement value for entity '{name}' exceeds the maximum length of {MaxReplacementLength} UTF-16 code units."),
                    nameof(entities));
            }

            if (!XmlName.IsValidXmlChars(value, XmlVersion.Xml10))
            {
                throw new ArgumentException($"Replacement value for entity '{name}' contains illegal XML 1.0 characters or unpaired surrogates.", nameof(entities));
            }

            if (!map.TryAdd(name, value))
            {
                throw new ArgumentException($"Duplicate entity name '{name}' in named entity table.", nameof(entities));
            }

            if (isAsciiOnly && !Ascii.IsValid(name))
            {
                isAsciiOnly = false;
            }

            builder.Append("<!ENTITY ");
            builder.Append(name);
            builder.Append(" \"");
            foreach (Rune rune in value.EnumerateRunes())
            {
                builder.Append("&#x");
                builder.Append(rune.Value.ToString("X", CultureInfo.InvariantCulture));
                builder.Append(';');
            }

            builder.Append("\">\n");
        }

        if (map.Count == 0)
        {
            return Empty;
        }

        string text = builder.ToString();
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        return new DtdNamedEntityTable(new ReadOnlyDictionary<string, string>(map), text, utf8, isAsciiOnly);
    }

    private static bool IsPredefinedXmlEntity(string name) =>
        name is "lt" or "gt" or "amp" or "apos" or "quot";

    private static DtdNamedEntityTable BuildMathMlAndJats()
    {
        KeyValuePair<string, string>[] entries =
        [
            // Spaces, punctuation, Latin-1 & publishing typography
            new("nbsp", "\u00A0"),
            new("iexcl", "\u00A1"),
            new("cent", "\u00A2"),
            new("pound", "\u00A3"),
            new("curren", "\u00A4"),
            new("yen", "\u00A5"),
            new("brvbar", "\u00A6"),
            new("sect", "\u00A7"),
            new("uml", "\u00A8"),
            new("copy", "\u00A9"),
            new("ordf", "\u00AA"),
            new("laquo", "\u00AB"),
            new("not", "\u00AC"),
            new("shy", "\u00AD"),
            new("reg", "\u00AE"),
            new("macr", "\u00AF"),
            new("deg", "\u00B0"),
            new("plusmn", "\u00B1"),
            new("sup2", "\u00B2"),
            new("sup3", "\u00B3"),
            new("acute", "\u00B4"),
            new("micro", "\u00B5"),
            new("para", "\u00B6"),
            new("middot", "\u00B7"),
            new("cedil", "\u00B8"),
            new("sup1", "\u00B9"),
            new("ordm", "\u00BA"),
            new("raquo", "\u00BB"),
            new("frac14", "\u00BC"),
            new("frac12", "\u00BD"),
            new("frac34", "\u00BE"),
            new("iquest", "\u00BF"),
            new("ensp", "\u2002"),
            new("emsp", "\u2003"),
            new("thinsp", "\u2009"),
            new("ThinSpace", "\u2009"),
            new("ZeroWidthSpace", "\u200B"),
            new("zwnj", "\u200C"),
            new("zwj", "\u200D"),
            new("lrm", "\u200E"),
            new("rlm", "\u200F"),
            new("ndash", "\u2013"),
            new("mdash", "\u2014"),
            new("lsquo", "\u2018"),
            new("rsquo", "\u2019"),
            new("sbquo", "\u201A"),
            new("ldquo", "\u201C"),
            new("rdquo", "\u201D"),
            new("bdquo", "\u201E"),
            new("dagger", "\u2020"),
            new("Dagger", "\u2021"),
            new("bull", "\u2022"),
            new("hellip", "\u2026"),
            new("permil", "\u2030"),
            new("prime", "\u2032"),
            new("Prime", "\u2033"),
            new("lsaquo", "\u2039"),
            new("rsaquo", "\u203A"),
            new("oline", "\u203E"),
            new("frasl", "\u2044"),
            new("NoBreak", "\u2060"),
            new("ApplyFunction", "\u2061"),
            new("InvisibleTimes", "\u2062"),
            new("euro", "\u20AC"),
            new("trade", "\u2122"),
            new("fnof", "\u0192"),
            new("circ", "\u02C6"),
            new("tilde", "\u02DC"),

            // Greek uppercase
            new("Alpha", "\u0391"),
            new("Beta", "\u0392"),
            new("Gamma", "\u0393"),
            new("Delta", "\u0394"),
            new("Epsilon", "\u0395"),
            new("Zeta", "\u0396"),
            new("Eta", "\u0397"),
            new("Theta", "\u0398"),
            new("Iota", "\u0399"),
            new("Kappa", "\u039A"),
            new("Lambda", "\u039B"),
            new("Mu", "\u039C"),
            new("Nu", "\u039D"),
            new("Xi", "\u039E"),
            new("Omicron", "\u039F"),
            new("Pi", "\u03A0"),
            new("Rho", "\u03A1"),
            new("Sigma", "\u03A3"),
            new("Tau", "\u03A4"),
            new("Upsilon", "\u03A5"),
            new("Phi", "\u03A6"),
            new("Chi", "\u03A7"),
            new("Psi", "\u03A8"),
            new("Omega", "\u03A9"),

            // Greek lowercase & variants
            new("alpha", "\u03B1"),
            new("beta", "\u03B2"),
            new("gamma", "\u03B3"),
            new("delta", "\u03B4"),
            new("epsilon", "\u03B5"),
            new("zeta", "\u03B6"),
            new("eta", "\u03B7"),
            new("theta", "\u03B8"),
            new("iota", "\u03B9"),
            new("kappa", "\u03BA"),
            new("lambda", "\u03BB"),
            new("mu", "\u03BC"),
            new("nu", "\u03BD"),
            new("xi", "\u03BE"),
            new("omicron", "\u03BF"),
            new("pi", "\u03C0"),
            new("rho", "\u03C1"),
            new("sigmaf", "\u03C2"),
            new("varsigma", "\u03C2"),
            new("sigma", "\u03C3"),
            new("tau", "\u03C4"),
            new("upsilon", "\u03C5"),
            new("phi", "\u03D5"),
            new("varphi", "\u03C6"),
            new("chi", "\u03C7"),
            new("psi", "\u03C8"),
            new("omega", "\u03C9"),
            new("thetasym", "\u03D1"),
            new("vartheta", "\u03D1"),
            new("upsih", "\u03D2"),
            new("straightphi", "\u03D5"),
            new("piv", "\u03D6"),
            new("varpi", "\u03D6"),
            new("varkappa", "\u03F0"),
            new("varrho", "\u03F1"),
            new("straightepsilon", "\u03F5"),

            // Math operators & calculus
            new("times", "\u00D7"),
            new("divide", "\u00F7"),
            new("pm", "\u00B1"),
            new("mp", "\u2213"),
            new("minus", "\u2212"),
            new("lowast", "\u2217"),
            new("radic", "\u221A"),
            new("prop", "\u221D"),
            new("infin", "\u221E"),
            new("infty", "\u221E"),
            new("part", "\u2202"),
            new("partial", "\u2202"),
            new("nabla", "\u2207"),
            new("prod", "\u220F"),
            new("sum", "\u2211"),
            new("int", "\u222B"),
            new("sdot", "\u22C5"),
            new("cdot", "\u22C5"),
            new("oplus", "\u2295"),
            new("otimes", "\u2297"),
            new("odot", "\u2299"),
            new("plusb", "\u229E"),
            new("minusb", "\u229F"),
            new("timesb", "\u22A0"),
            new("perp", "\u22A5"),
            new("ang", "\u2220"),
            new("setminus", "\u2216"),

            // Logic & sets
            new("forall", "\u2200"),
            new("exist", "\u2203"),
            new("exists", "\u2203"),
            new("nexists", "\u2204"),
            new("empty", "\u2205"),
            new("emptyset", "\u2205"),
            new("isin", "\u2208"),
            new("notin", "\u2209"),
            new("ni", "\u220B"),
            new("and", "\u2227"),
            new("wedge", "\u2227"),
            new("or", "\u2228"),
            new("vee", "\u2228"),
            new("neg", "\u00AC"),
            new("cap", "\u2229"),
            new("cup", "\u222A"),
            new("sub", "\u2282"),
            new("subset", "\u2282"),
            new("sup", "\u2283"),
            new("supset", "\u2283"),
            new("nsub", "\u2284"),
            new("sube", "\u2286"),
            new("subseteq", "\u2286"),
            new("supe", "\u2287"),
            new("supseteq", "\u2287"),
            new("there4", "\u2234"),
            new("therefore", "\u2234"),
            new("because", "\u2235"),

            // Relations
            new("sim", "\u223C"),
            new("cong", "\u2245"),
            new("asymp", "\u2248"),
            new("approx", "\u2248"),
            new("ne", "\u2260"),
            new("neq", "\u2260"),
            new("equiv", "\u2261"),
            new("le", "\u2264"),
            new("leq", "\u2264"),
            new("ge", "\u2265"),
            new("geq", "\u2265"),
            new("ll", "\u226A"),
            new("gg", "\u226B"),

            // Arrows
            new("larr", "\u2190"),
            new("leftarrow", "\u2190"),
            new("uarr", "\u2191"),
            new("uparrow", "\u2191"),
            new("rarr", "\u2192"),
            new("rightarrow", "\u2192"),
            new("darr", "\u2193"),
            new("downarrow", "\u2193"),
            new("harr", "\u2194"),
            new("leftrightarrow", "\u2194"),
            new("mapsto", "\u21A6"),
            new("crarr", "\u21B5"),
            new("lArr", "\u21D0"),
            new("Leftarrow", "\u21D0"),
            new("DoubleLeftArrow", "\u21D0"),
            new("uArr", "\u21D1"),
            new("rArr", "\u21D2"),
            new("Rightarrow", "\u21D2"),
            new("DoubleRightArrow", "\u21D2"),
            new("dArr", "\u21D3"),
            new("hArr", "\u21D4"),
            new("Leftrightarrow", "\u21D4"),
            new("DoubleLeftRightArrow", "\u21D4"),

            // Letterlike, brackets & symbols
            new("hbar", "\u210F"),
            new("image", "\u2111"),
            new("Im", "\u2111"),
            new("ell", "\u2113"),
            new("weierp", "\u2118"),
            new("wp", "\u2118"),
            new("real", "\u211C"),
            new("Re", "\u211C"),
            new("alefsym", "\u2135"),
            new("aleph", "\u2135"),
            new("lceil", "\u2308"),
            new("rceil", "\u2309"),
            new("lfloor", "\u230A"),
            new("rfloor", "\u230B"),
            new("lang", "\u27E8"),
            new("rang", "\u27E9"),
            new("loz", "\u25CA"),
            new("spades", "\u2660"),
            new("clubs", "\u2663"),
            new("hearts", "\u2665"),
            new("diams", "\u2666"),
        ];

        return Create(entries, maxEntries: entries.Length);
    }
}
