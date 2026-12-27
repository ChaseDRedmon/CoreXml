using System.Collections.Concurrent;
using System.Collections.Immutable;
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

    private static readonly Lazy<ImmutableArray<MetadataReference>> s_withoutCore = new(BuildWithoutCore);
    private static readonly Lazy<ImmutableArray<MetadataReference>> s_full = new(() => [.. s_withoutCore.Value, GetCachedFileReference(CoreAssemblyLocation)]);
    private static readonly ConcurrentDictionary<string, MetadataReference> s_fileReferences = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<FileDigestKey, string> s_sha256Cache = new();

    public static ImmutableArray<MetadataReference> WithoutCore => s_withoutCore.Value;

    public static ImmutableArray<MetadataReference> Full => s_full.Value;

    public static ImmutableArray<MetadataReference> WithCore(MetadataReference coreReference) =>
        [.. s_withoutCore.Value, coreReference];

    public static ImmutableArray<MetadataReference> WithExtra(params MetadataReference[] extra) =>
        [.. s_full.Value, .. extra];

    /// <summary>
    /// Returns a process-wide cached file-based <see cref="MetadataReference"/> for <paramref name="path"/>.
    /// Intended for immutable BCL, SDK, and project output assemblies only — do not pass mutable
    /// temporary PE paths whose contents may be overwritten at the same path during the process lifetime.
    /// </summary>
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

    private static ImmutableArray<MetadataReference> BuildWithoutCore()
    {
        string corePath = Path.GetFullPath(CoreAssemblyLocation);
        string tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa
            .Split(Path.PathSeparator)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal))
            .Select(GetCachedFileReference)
            .ToImmutableArray();
    }

    private static MetadataReference CreateFileReference(string fullPath) =>
        MetadataReference.CreateFromFile(fullPath);

    private readonly record struct FileDigestKey(string FullPath, long Length, long LastWriteUtcTicks);
}
