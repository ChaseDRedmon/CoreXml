using System.IO.Compression;
using System.Security.Cryptography;

namespace SystemTextXml.Tests;

internal static class CorpusRepository
{
    internal const string SourceRootVariable = "STX_XML_TEST_SOURCE_ROOT";
    internal static string Root => Find(Environment.GetEnvironmentVariable(SourceRootVariable), AppContext.BaseDirectory);

    private static readonly Lazy<(string Root, string Archive)> Corpus = new(ProvisionCorpus);
    internal static string CorpusRoot => Corpus.Value.Root;
    internal static string ArchivePath => Corpus.Value.Archive;

    private static (string Root, string Archive) ProvisionCorpus()
    {
        string? externalRoot = Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT");
        string? externalArchive = Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ARCHIVE");
        if (externalRoot is not null)
        {
            if (!Path.IsPathFullyQualified(externalRoot)) throw new InvalidOperationException("Corpus root must be absolute.");
            return (externalRoot, externalArchive ?? Path.Combine(Directory.GetParent(externalRoot)!.FullName, "original.zip"));
        }

        // Authenticate the unchanged local fixture before creating any extraction directory.
        using Stream source = externalArchive is not null
            ? File.OpenRead(externalArchive)
            : typeof(CorpusRepository).Assembly.GetManifestResourceStream("W3cCorpus.Original.zip")
                ?? throw new InvalidOperationException("Stage the pinned local W3C archive at artifacts/w3c-20130923.zip and rebuild, or set STX_XML5_CORPUS_ARCHIVE to the pinned archive.");
        const int length = 1574648;
        if (source.Length != length) throw new InvalidDataException("Pinned W3C corpus archive length mismatch.");
        byte[] bytes = new byte[length];
        source.ReadExactly(bytes);
        if (source.ReadByte() != -1 || !string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb", StringComparison.Ordinal))
            throw new InvalidDataException("Pinned W3C corpus archive identity mismatch.");
        string directory = Directory.CreateTempSubdirectory("stx-corpus-").FullName;
        string archive = Path.Combine(directory, "original.zip");
        File.WriteAllBytes(archive, bytes);
        ZipFile.ExtractToDirectory(archive, directory);
        return (Path.Combine(directory, "xmlconf"), archive);
    }

    internal static string ReportRoot => FindReportRoot(Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT"), Root);

    internal static string FindReportRoot(string? configuredRoot, string repository)
    {
        if (configuredRoot is null) return Path.Combine(repository, "artifacts");
        if (string.IsNullOrWhiteSpace(configuredRoot) || !Path.IsPathFullyQualified(configuredRoot))
            throw new ArgumentException("STX_XML_TEST_IMAGE_ROOT must be a nonblank absolute image-root path.", nameof(configuredRoot));
        return Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredRoot)), "corpus-reports");
    }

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
        File.Exists(Path.Combine(root, "tools/XmlConformance/overlays/conformance-step2-summary.json")) &&
        File.Exists(Path.Combine(root, "tools/XmlConformance/overlays/w3c-20130923-paths.json"));
}
