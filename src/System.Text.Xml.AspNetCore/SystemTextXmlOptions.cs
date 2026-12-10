using System.Text.Xml.Serialization;

namespace System.Text.Xml.AspNetCore;

/// <summary>
/// Options for the System.Text.Xml ASP.NET Core formatters. Wraps the library's
/// <see cref="XmlSerializerOptions"/> and is the configuration bag registered via
/// <see cref="SystemTextXmlMvcBuilderExtensions.AddSystemTextXmlFormatters(Microsoft.Extensions.DependencyInjection.IMvcBuilder, SystemTextXmlOptions?)"/>.
/// </summary>
public sealed class SystemTextXmlOptions
{
    /// <summary>The library options used by both the input and output formatters.</summary>
    public XmlSerializerOptions SerializerOptions { get; }

    /// <summary>
    /// The optional <see cref="XmlSerializerContext"/> used to dispatch directly to
    /// source-generated fast paths when configured via <see cref="SystemTextXmlOptions(XmlSerializerContext)"/>.
    /// </summary>
    public XmlSerializerContext? SerializerContext { get; }

    /// <summary>
    /// Creates options. When no serializer options are supplied, fresh defaults are used,
    /// which already satisfy the async API's requirements (DTDs disabled, finite character
    /// quotas, finite depth).
    /// </summary>
    public SystemTextXmlOptions(XmlSerializerOptions? serializerOptions = null)
        => SerializerOptions = serializerOptions ?? new XmlSerializerOptions();

    /// <summary>
    /// Creates options bound to a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    public SystemTextXmlOptions(XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        SerializerContext = context;
        SerializerOptions = context.Options;
    }
}
