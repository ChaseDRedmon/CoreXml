using CoreXml.Serialization;

namespace CoreXml.AspNetCore;

/// <summary>
/// Options for the CoreXml ASP.NET Core formatters. Wraps the library's
/// <see cref="XmlSerializerOptions"/> and is the configuration bag registered via
/// <see cref="CoreXmlMvcBuilderExtensions.AddCoreXmlFormatters(Microsoft.Extensions.DependencyInjection.IMvcBuilder, CoreXmlOptions?)"/>.
/// </summary>
public sealed class CoreXmlOptions
{
    /// <summary>The library options used by both the input and output formatters.</summary>
    public XmlSerializerOptions SerializerOptions { get; }

    /// <summary>
    /// The optional <see cref="XmlSerializerContext"/> used to dispatch directly to
    /// source-generated fast paths when configured via <see cref="CoreXmlOptions(XmlSerializerContext)"/>.
    /// </summary>
    public XmlSerializerContext? SerializerContext { get; }

    /// <summary>
    /// Gets or initializes whether <see cref="CoreXmlInputFormatter"/> attaches raw parsing or
    /// deserialization exceptions to <c>ModelState</c>. Defaults to <see langword="false"/> to align
    /// with NIST SP 800-53 SI-11 and HIPAA ePHI non-disclosure guidance; enable explicitly only for
    /// non-production diagnostics.
    /// </summary>
    public bool IncludeDetailedErrorMessages { get; init; }

    /// <summary>
    /// Creates options. When no serializer options are supplied, fresh defaults are used,
    /// which already satisfy the async API's requirements (DTDs disabled, finite character
    /// quotas, finite depth).
    /// </summary>
    public CoreXmlOptions(XmlSerializerOptions? serializerOptions = null)
        => SerializerOptions = serializerOptions ?? new XmlSerializerOptions();

    /// <summary>
    /// Creates options bound to a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    public CoreXmlOptions(XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        SerializerContext = context;
        SerializerOptions = context.Options;
    }
}
