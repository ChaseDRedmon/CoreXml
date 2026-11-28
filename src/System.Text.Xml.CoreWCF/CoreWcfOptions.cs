// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;

namespace System.Text.Xml.CoreWCF
{
    /// <summary>
    /// Options for the STX CoreWCF adapter.
    /// </summary>
    /// <remarks>
    /// The adapter serializes the body and header with the System.Text.Xml defaults.
    /// Register these options via <see cref="SystemTextXmlCoreWcfExtensions.AddSystemTextXmlCoreWcf"/>
    /// to make the adapter available in a DI container.
    /// </remarks>
    public sealed class CoreWcfOptions
    {
        public CoreWcfOptions()
        {
        }
    }
}
