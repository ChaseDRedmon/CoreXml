using System.Collections.Immutable;
using CoreXml.TestSupport;
using Microsoft.CodeAnalysis;

namespace CoreXml.Tests;

internal static class OpaqueGeneratorReferences
{
    internal static readonly ImmutableArray<MetadataReference> Refs = RoslynTestReferences.Full;
}
