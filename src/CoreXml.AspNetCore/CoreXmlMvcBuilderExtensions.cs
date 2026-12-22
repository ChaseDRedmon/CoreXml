using System.Diagnostics.CodeAnalysis;
using CoreXml.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CoreXml.AspNetCore;

/// <summary>
/// Extension methods to register the <see cref="CoreXml"/> ASP.NET Core formatters.
/// </summary>
public static class CoreXmlMvcBuilderExtensions
{
    /// <summary>
    /// Registers the input and output formatters so XML request bodies and responses are
    /// handled by the library's asynchronous serializer.
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public static IMvcBuilder AddCoreXmlFormatters(this IMvcBuilder builder, CoreXmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AddToMvcOptions(builder.Services, options);
        return builder;
    }

    /// <summary>
    /// Registers the input and output formatters configured with a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    public static IMvcBuilder AddCoreXmlFormatters(this IMvcBuilder builder, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(context);
        AddContextToMvcOptions(builder.Services, context);
        return builder;
    }

    /// <summary>
    /// Registers the input and output formatters on an <see cref="IMvcCoreBuilder"/>.
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public static IMvcCoreBuilder AddCoreXmlFormatters(this IMvcCoreBuilder builder, CoreXmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AddToMvcOptions(builder.Services, options);
        return builder;
    }

    /// <summary>
    /// Registers the input and output formatters on an <see cref="IMvcCoreBuilder"/>
    /// configured with a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    public static IMvcCoreBuilder AddCoreXmlFormatters(this IMvcCoreBuilder builder, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(context);
        AddContextToMvcOptions(builder.Services, context);
        return builder;
    }

    private static void AddContextToMvcOptions(IServiceCollection services, XmlSerializerContext context)
    {
        var inputFormatter = new CoreXmlInputFormatter(context);
        var outputFormatter = new CoreXmlOutputFormatter(context);

        services.Configure<MvcOptions>(mvcOptions =>
        {
            mvcOptions.InputFormatters.Add(inputFormatter);
            mvcOptions.OutputFormatters.Add(outputFormatter);
        });
    }

    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    private static void AddToMvcOptions(IServiceCollection services, CoreXmlOptions? options)
    {
        var inputFormatter = new CoreXmlInputFormatter(options);
        var outputFormatter = new CoreXmlOutputFormatter(options);

        // The MVC runtime resolves formatters from MvcOptions.InputFormatters/OutputFormatters
        // (not from the DI container), so the formatters must be added to those collections.
        services.Configure<MvcOptions>(mvcOptions =>
        {
            mvcOptions.InputFormatters.Add(inputFormatter);
            mvcOptions.OutputFormatters.Add(outputFormatter);
        });
    }
}
