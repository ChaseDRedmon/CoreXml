// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.Extensions.DependencyInjection;

namespace System.Text.Xml.CoreWCF
{
    /// <summary>
    /// Extension methods to register the STX CoreWCF adapter.
    /// </summary>
    public static class SystemTextXmlCoreWcfExtensions
    {
        /// <summary>
        /// Registers the STX CoreWCF adapter options in the DI container.
        /// </summary>
        /// <remarks>
        /// CoreWCF discovers operation behaviors through attributes, so the per-operation
        /// opt-in is the <see cref="UseSystemTextXmlAttribute"/> attribute (write
        /// <c>[UseSystemTextXml]</c> on the operation or its interface). This method
        /// registers the adapter options so the integration is available in the container.
        /// </remarks>
        public static IServiceCollection AddSystemTextXmlCoreWcf(this IServiceCollection services, CoreWcfOptions options = null)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.AddSingleton(options ?? new CoreWcfOptions());
            return services;
        }
    }
}
