namespace SystemTextXml.Tests;

internal static class CorpusRepository
{
    internal const string SourceRootVariable = "STX_XML_TEST_SOURCE_ROOT";
    internal static string Root => Find(Environment.GetEnvironmentVariable(SourceRootVariable), AppContext.BaseDirectory);

    internal static string Find(string? configuredRoot, string baseDirectory)
    {
        if (configuredRoot is not null)
        {
            if (string.IsNullOrWhiteSpace(configuredRoot) || !Path.IsPathFullyQualified(configuredRoot))
                throw new ArgumentException($"{SourceRootVariable} must be a nonblank absolute source-root path.", nameof(configuredRoot));
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredRoot));
            return HasMarkers(root) ? root
                : throw new DirectoryNotFoundException($"{SourceRootVariable}='{root}' is missing repository evidence/overlay markers.");
        }
        for (DirectoryInfo? dir = new(baseDirectory); dir is not null; dir = dir.Parent)
            if (HasMarkers(dir.FullName)) return dir.FullName;
        throw new DirectoryNotFoundException($"Repository evidence/overlay markers not found; set {SourceRootVariable} to an absolute source checkout.");
    }

    private static bool HasMarkers(string root) =>
        File.Exists(Path.Combine(root, "docs/evidence/conformance-step2-summary.json")) &&
        File.Exists(Path.Combine(root, "tools/XmlConformance/overlays/w3c-20130923-paths.json"));
}
