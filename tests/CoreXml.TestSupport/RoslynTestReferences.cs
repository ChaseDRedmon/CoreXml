using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;

namespace CoreXml.TestSupport;

/// <summary>
/// Process-wide cache of immutable Roslyn <see cref="MetadataReference"/> instances and
/// assembly SHA-256 digests so test suites avoid reloading and re-hashing the ~150 BCL
/// assemblies on every compilation.
/// </summary>
public static class RoslynTestReferences
{
    public static string CoreAssemblyLocation { get; } = typeof(XmlSerializerOptions).Assembly.Location;

    private static readonly Lazy<MetadataReference[]> s_withoutCore = new(BuildWithoutCore);
    private static readonly Lazy<MetadataReference[]> s_full = new(() => [.. s_withoutCore.Value, CreateFileReference(CoreAssemblyLocation)]);
    private static readonly ConcurrentDictionary<string, MetadataReference> s_fileReferences = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<FileDigestKey, string> s_sha256Cache = new();

    public static MetadataReference[] WithoutCore => s_withoutCore.Value;

    public static MetadataReference[] Full => s_full.Value;

    public static MetadataReference[] WithCore(MetadataReference coreReference) =>
        [.. s_withoutCore.Value, coreReference];

    public static MetadataReference[] WithExtra(params MetadataReference[] extra) =>
        [.. s_full.Value, .. extra];

    public static MetadataReference GetCachedFileReference(string path) =>
        s_fileReferences.GetOrAdd(Path.GetFullPath(path), CreateFileReference);

    /// <summary>
    /// Returns the lowercase hex SHA-256 digest for <paramref name="path"/>, cached by
    /// full path, byte length, and UTC last-write ticks so mutable temp assemblies re-hash
    /// automatically when overwritten while immutable BCL/SDK assemblies hash once per process.
    /// </summary>
    public static string GetCachedSha256(string path)
    {
        string fullPath = Path.GetFullPath(path);
        var info = new FileInfo(fullPath);
        var key = new FileDigestKey(fullPath, info.Length, info.LastWriteTimeUtc.Ticks);
        return s_sha256Cache.GetOrAdd(key, static k =>
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(k.FullPath))));
    }

    private static MetadataReference[] BuildWithoutCore()
    {
        string corePath = Path.GetFullPath(CoreAssemblyLocation);
        string tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(Path.GetFullPath(p), corePath, StringComparison.Ordinal))
            .Select(GetCachedFileReference)
            .ToArray();
    }

    private static MetadataReference CreateFileReference(string fullPath) =>
        MetadataReference.CreateFromFile(fullPath);

    private readonly record struct FileDigestKey(string FullPath, long Length, long LastWriteUtcTicks);
}
