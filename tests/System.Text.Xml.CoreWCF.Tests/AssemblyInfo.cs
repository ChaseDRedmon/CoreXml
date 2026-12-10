// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Xunit;

// Several interop tests assert the process-wide diagnostic hook
// UseSystemTextXmlAttribute.ConfiguredOperations / ClearConfiguredOperations()
// while starting Kestrel/CoreWCF hosts. Running CoreWCF host tests sequentially
// prevents cross-class interference while keeping total suite runtime under 2 seconds.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
