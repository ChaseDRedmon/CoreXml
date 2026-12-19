namespace System.Text.Xml.Packaging.Zip;

/// <summary>Represents a single ECMA-376 OPC relationship entry parsed from a <c>.rels</c> part.</summary>
public sealed class OpcRelationship
{
    /// <summary>Initializes a new <see cref="OpcRelationship"/>.</summary>
    /// <param name="id">The relationship identifier (<c>Id</c> attribute).</param>
    /// <param name="type">The relationship type URI (<c>Type</c> attribute).</param>
    /// <param name="target">The raw target URI reference (<c>Target</c> attribute).</param>
    /// <param name="targetMode">The relationship target mode (<see cref="OpcTargetMode.Internal"/> or <see cref="OpcTargetMode.External"/>).</param>
    /// <param name="resolvedTarget">For internal relationships, the resolved normalized package-relative part path; <see langword="null"/> for external relationships.</param>
    public OpcRelationship(
        string id,
        string type,
        string target,
        OpcTargetMode targetMode,
        string? resolvedTarget = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrEmpty(type);
        ArgumentNullException.ThrowIfNull(target);
        Id = id;
        Type = type;
        Target = target;
        TargetMode = targetMode;
        ResolvedTarget = resolvedTarget;
    }

    /// <summary>Gets the relationship identifier.</summary>
    public string Id { get; }

    /// <summary>Gets the relationship type URI.</summary>
    public string Type { get; }

    /// <summary>Gets the raw target URI string.</summary>
    public string Target { get; }

    /// <summary>Gets the target mode.</summary>
    public OpcTargetMode TargetMode { get; }

    /// <summary>Gets the resolved normalized target part path for internal relationships, or <see langword="null"/> for external relationships.</summary>
    public string? ResolvedTarget { get; }
}
