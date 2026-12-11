using System.Collections.Immutable;
using System.Text.Xml;
using Microsoft.CodeAnalysis;

namespace SystemTextXml.Tests;

internal static class OpaqueGeneratorReferences
{
    internal static readonly ImmutableArray<MetadataReference> Refs = Create();

    private static ImmutableArray<MetadataReference> Create()
    {
        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        string platforms = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return platforms.Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Where(path => !string.Equals(path, corePath, StringComparison.Ordinal))
            .Append(corePath)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToImmutableArray();
    }
}
