// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Xunit;

namespace CoreXml.CoreWCF.Tests;

// InteropTests, SoapLayoutTests, and RegressionTestsS5 inspect or clear the process-wide
// UseCoreXmlAttribute.ConfiguredOperations hook while starting Kestrel/CoreWCF hosts,
// and 20+ other CoreWCF test classes append to that hook via ApplyDispatchBehavior.
// Disable parallelization only for that narrow collection so all other CoreWCF test classes run in parallel.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ConfiguredOperationsCollection
{
    public const string Name = "ConfiguredOperationsTests";
}
