using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace CoreXml.BuildTools;

/// <summary>Categorizes failures raised by <see cref="MavenPropertyInterpolator"/>.</summary>
public enum MavenInterpolationFailureKind
{
    /// <summary>A direct or indirect property reference cycle was detected.</summary>
    CycleDetected = 0,

    /// <summary>Recursion depth exceeded <see cref="MavenInterpolationOptions.MaxDepth"/>.</summary>
    MaxDepthExceeded = 1,

    /// <summary>Total placeholder expansions exceeded <see cref="MavenInterpolationOptions.MaxExpansions"/>.</summary>
    MaxExpansionsExceeded = 2,

    /// <summary>Expanded output length exceeded <see cref="MavenInterpolationOptions.MaxOutputLength"/>.</summary>
    MaxOutputLengthExceeded = 3,

    /// <summary>An unknown property placeholder was encountered while <see cref="MavenInterpolationOptions.FailOnUnresolved"/> was enabled.</summary>
    UnresolvedProperty = 4,

    /// <summary>A malformed placeholder expression (such as an unclosed <c>${</c>) was encountered.</summary>
    MalformedExpression = 5,
}

/// <summary>Exception thrown when bounded Maven property interpolation fails closed.</summary>
public sealed class MavenInterpolationException : InvalidOperationException
{
    /// <summary>Initializes a new instance of <see cref="MavenInterpolationException"/>.</summary>
    public MavenInterpolationException(MavenInterpolationFailureKind failureKind, string? propertyName, string message)
        : base(message)
    {
        FailureKind = failureKind;
        PropertyName = propertyName;
    }

    /// <summary>Gets the failure category.</summary>
    public MavenInterpolationFailureKind FailureKind { get; }

    /// <summary>Gets the property name involved, if available.</summary>
    public string? PropertyName { get; }
}

/// <summary>Immutable bounds configuration for <see cref="MavenPropertyInterpolator"/>.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct MavenInterpolationOptions
{
    /// <summary>Default maximum recursion depth (16).</summary>
    public const int DefaultMaxDepth = 16;

    /// <summary>Default maximum total placeholder expansions (256).</summary>
    public const int DefaultMaxExpansions = 256;

    /// <summary>Default maximum output string length in UTF-16 code units (16,384).</summary>
    public const int DefaultMaxOutputLength = 16 * 1024;

    private readonly int _maxDepth;
    private readonly int _maxExpansions;
    private readonly int _maxOutputLength;

    /// <summary>Initializes default bounded interpolation options.</summary>
    public MavenInterpolationOptions()
    {
    }

    /// <summary>Gets or sets the maximum nesting depth of property expansions (default 16).</summary>
    public int MaxDepth
    {
        get => _maxDepth == 0 ? DefaultMaxDepth : _maxDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1024);
            _maxDepth = value;
        }
    }

    /// <summary>Gets or sets the maximum total number of placeholder expansions per <see cref="MavenPropertyInterpolator.Interpolate"/> call (default 256).</summary>
    public int MaxExpansions
    {
        get => _maxExpansions == 0 ? DefaultMaxExpansions : _maxExpansions;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxExpansions = value;
        }
    }

    /// <summary>Gets or sets the maximum expanded output length in UTF-16 characters (default 16,384).</summary>
    public int MaxOutputLength
    {
        get => _maxOutputLength == 0 ? DefaultMaxOutputLength : _maxOutputLength;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxOutputLength = value;
        }
    }

    /// <summary>Gets or sets a value indicating whether unresolved <c>${name}</c> tokens throw instead of remaining literal.</summary>
    public bool FailOnUnresolved { get; init; }
}

/// <summary>
/// Bounded, read-only Maven <c>${property}</c> interpolator that prevents direct/indirect cycles and
/// exponential expansion bombs (<c>${a} -&gt; ${b}${b}</c>). Never reads environment variables or executes code.
/// </summary>
public sealed class MavenPropertyInterpolator
{
    private readonly Dictionary<string, string> _properties;
    private readonly MavenInterpolationOptions _options;

    /// <summary>Initializes an interpolator over an explicit read-only property dictionary.</summary>
    public MavenPropertyInterpolator(IReadOnlyDictionary<string, string> properties, MavenInterpolationOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(properties);
        _properties = new Dictionary<string, string>(properties, StringComparer.Ordinal);
        _options = options;
    }

    /// <summary>Gets the active interpolation bounds.</summary>
    public MavenInterpolationOptions Options => _options;

    /// <summary>Creates a bounded read-only interpolator populated from a <see cref="MavenPomEditor"/>.</summary>
    public static MavenPropertyInterpolator FromPom(MavenPomEditor pom, MavenInterpolationOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(pom);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> kv in pom.Properties)
        {
            map[kv.Key] = kv.Value;
        }

        string? groupId = pom.GroupId ?? pom.Parent?.GroupId;
        string? artifactId = pom.ArtifactId;
        string? version = pom.Version ?? pom.Parent?.Version;
        if (groupId is not null)
        {
            map["project.groupId"] = groupId;
            map["pom.groupId"] = groupId;
        }

        if (artifactId is not null)
        {
            map["project.artifactId"] = artifactId;
            map["pom.artifactId"] = artifactId;
        }

        if (version is not null)
        {
            map["project.version"] = version;
            map["pom.version"] = version;
        }

        if (pom.Parent?.GroupId is string pg)
        {
            map["project.parent.groupId"] = pg;
        }

        if (pom.Parent?.ArtifactId is string pa)
        {
            map["project.parent.artifactId"] = pa;
        }

        if (pom.Parent?.Version is string pv)
        {
            map["project.parent.version"] = pv;
        }

        return new MavenPropertyInterpolator(map, options);
    }

    /// <summary>
    /// Interpolates <c>${name}</c> placeholders in <paramref name="input"/> under strict cycle, depth,
    /// expansion-count, and output-length bounds.
    /// </summary>
    public string Interpolate(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.Contains("${", StringComparison.Ordinal))
        {
            if (input.Length > _options.MaxOutputLength)
            {
                throw new MavenInterpolationException(
                    MavenInterpolationFailureKind.MaxOutputLengthExceeded,
                    null,
                    string.Create(CultureInfo.InvariantCulture, $"Input length {input.Length} exceeds MaxOutputLength {_options.MaxOutputLength}."));
            }

            return input;
        }

        var output = new StringBuilder(Math.Min(input.Length * 2, _options.MaxOutputLength));
        var active = new HashSet<string>(StringComparer.Ordinal);
        int expansions = 0;
        InterpolateInto(input.AsSpan(), output, active, depth: 0, ref expansions);
        return output.ToString();
    }

    private void InterpolateInto(
        ReadOnlySpan<char> source,
        StringBuilder output,
        HashSet<string> active,
        int depth,
        ref int expansions)
    {
        int i = 0;
        while (i < source.Length)
        {
            int relOpen = source[i..].IndexOf("${", StringComparison.Ordinal);
            if (relOpen < 0)
            {
                AppendBounded(output, source[i..]);
                return;
            }

            if (relOpen > 0)
            {
                AppendBounded(output, source.Slice(i, relOpen));
            }

            int exprStart = i + relOpen;
            int nameStart = exprStart + 2;
            int relClose = source[nameStart..].IndexOf('}');
            if (relClose < 0)
            {
                throw new MavenInterpolationException(
                    MavenInterpolationFailureKind.MalformedExpression,
                    null,
                    "Unclosed Maven property placeholder '${'.");
            }

            ReadOnlySpan<char> nameSpan = source.Slice(nameStart, relClose);
            if (nameSpan.IsEmpty || nameSpan.Contains("${", StringComparison.Ordinal))
            {
                throw new MavenInterpolationException(
                    MavenInterpolationFailureKind.MalformedExpression,
                    null,
                    "Empty or nested Maven property placeholder name is not allowed.");
            }

            string name = nameSpan.ToString();
            if (!_properties.TryGetValue(name, out string? value))
            {
                if (_options.FailOnUnresolved)
                {
                    throw new MavenInterpolationException(
                        MavenInterpolationFailureKind.UnresolvedProperty,
                        name,
                        $"Unresolved Maven property '${{{name}}}'.");
                }

                AppendBounded(output, source.Slice(exprStart, relClose + 3));
                i = nameStart + relClose + 1;
                continue;
            }

            if (active.Contains(name))
            {
                throw new MavenInterpolationException(
                    MavenInterpolationFailureKind.CycleDetected,
                    name,
                    $"Cycle detected while interpolating Maven property '${{{name}}}'.");
            }

            int nextDepth = depth + 1;
            if (nextDepth > _options.MaxDepth)
            {
                throw new MavenInterpolationException(
                    MavenInterpolationFailureKind.MaxDepthExceeded,
                    name,
                    string.Create(CultureInfo.InvariantCulture, $"Property interpolation depth exceeded MaxDepth {_options.MaxDepth} at '${{{name}}}'."));
            }

            expansions++;
            if (expansions > _options.MaxExpansions)
            {
                throw new MavenInterpolationException(
                    MavenInterpolationFailureKind.MaxExpansionsExceeded,
                    name,
                    string.Create(CultureInfo.InvariantCulture, $"Property expansion count exceeded MaxExpansions {_options.MaxExpansions} at '${{{name}}}'."));
            }

            active.Add(name);
            try
            {
                InterpolateInto(value.AsSpan(), output, active, nextDepth, ref expansions);
            }
            finally
            {
                active.Remove(name);
            }

            i = nameStart + relClose + 1;
        }
    }

    private void AppendBounded(StringBuilder output, ReadOnlySpan<char> slice)
    {
        if (slice.IsEmpty)
        {
            return;
        }

        if ((long)output.Length + slice.Length > _options.MaxOutputLength)
        {
            throw new MavenInterpolationException(
                MavenInterpolationFailureKind.MaxOutputLengthExceeded,
                null,
                string.Create(CultureInfo.InvariantCulture, $"Expanded Maven property output exceeded MaxOutputLength {_options.MaxOutputLength}."));
        }

        output.Append(slice);
    }
}
