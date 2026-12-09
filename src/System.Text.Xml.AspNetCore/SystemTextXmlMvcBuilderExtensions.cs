using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace System.Text.Xml.AspNetCore;

/// <summary>
/// Extension methods to register the <see cref="System.Text.Xml"/> ASP.NET Core formatters.
/// </summary>
public static class SystemTextXmlMvcBuilderExtensions
{
    /// <summary>
    /// Registers the input and output formatters so XML request bodies and responses are
    /// handled by the library's asynchronous serializer.
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public static IMvcBuilder AddSystemTextXmlFormatters(this IMvcBuilder builder, SystemTextXmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AddToMvcOptions(builder.Services, options);
        return builder;
    }

    /// <summary>
    /// Registers the input and output formatters configured with a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public static IMvcBuilder AddSystemTextXmlFormatters(this IMvcBuilder builder, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(context);
        AddToMvcOptions(builder.Services, new SystemTextXmlOptions(context));
        return builder;
    }

    /// <summary>
    /// Registers the input and output formatters on an <see cref="IMvcCoreBuilder"/>.
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public static IMvcCoreBuilder AddSystemTextXmlFormatters(this IMvcCoreBuilder builder, SystemTextXmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AddToMvcOptions(builder.Services, options);
        return builder;
    }

    /// <summary>
    /// Registers the input and output formatters on an <see cref="IMvcCoreBuilder"/>
    /// configured with a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public static IMvcCoreBuilder AddSystemTextXmlFormatters(this IMvcCoreBuilder builder, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(context);
        AddToMvcOptions(builder.Services, new SystemTextXmlOptions(context));
        return builder;
    }

    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    private static void AddToMvcOptions(IServiceCollection services, SystemTextXmlOptions? options)
    {
        var inputFormatter = new SystemTextXmlInputFormatter(options);
        var outputFormatter = new SystemTextXmlOutputFormatter(options);

        // The MVC runtime resolves formatters from MvcOptions.InputFormatters/OutputFormatters
        // (not from the DI container), so the formatters must be added to those collections.
        services.Configure<MvcOptions>(mvcOptions =>
        {
            mvcOptions.InputFormatters.Add(inputFormatter);
            mvcOptions.OutputFormatters.Add(outputFormatter);
        });
    }
}
