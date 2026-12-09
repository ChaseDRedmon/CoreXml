using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;

namespace XmlConformance;

internal static class MatrixEngineIdentity
{
    internal const string RoutingContract = "consolidated-core-reader-source-v2";
    internal const string HistoricalBackend = "nonshipping-historical-native-reader";
    internal const string OwnedBackend = "owned-core-reader";

    private const long HashByteLimit = 128L * 1024 * 1024;

    internal static object Capture(string? engine, bool productionNativeReader = false)
    {
        // Unknown selections must never inherit the production identity.
        var components = engine switch
        {
            null => Array.Empty<object>(),
            "production" when productionNativeReader => new[]
            {
                Describe("nonshipping-historical-native-reader-guard", typeof(FrameworkNativeReaderGuard).Assembly),
                Describe("System.Xml-parser", typeof(XmlReader).Assembly),
                Describe("historical-owned-reader-base", typeof(CoreXmlReader).Assembly)
            },
            "production" => new[]
            {
                Describe("production-public-candidate-reader", typeof(XmlSerializerOptions).Assembly),
                Describe("System.Xml-support-not-production-parser", typeof(XmlReader).Assembly)
            },
            "experimental" => new[] { Describe("public-experimental-UTF8-token", typeof(Utf8XmlReader).Assembly) },
            "decoded" or "decoded-xml11" => new[]
            {
                Describe(string.Equals(engine, "decoded-xml11", StringComparison.Ordinal) ? "decoded-xml11-historical-profile" : "decoded-historical-profile", typeof(CandidateXmlReader).Assembly),
                Describe("decoded-owned-reader-base", typeof(CoreXmlReader).Assembly),
                Describe("System.Xml-support-not-production-parser", typeof(XmlReader).Assembly)
            },
            _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, "Unknown matrix engine.")
        };
        Assembly tool = typeof(MatrixEngineIdentity).Assembly;
        return new
        {
            Engine = engine ?? "none-inventory-only",
            OwnedExceptionType = typeof(XmlProcessingException).FullName,
            BuildAssertion = new
            {
                SourceRevisionId = Metadata(tool, "SourceRevisionId"),
                NETCoreSdkVersion = Metadata(tool, "NETCoreSdkVersion"),
                Status = "unverified-build-assertion"
            },
            VerifiedSourceBinaryProvenance = false,
            Runtime = new { Framework = RuntimeInformation.FrameworkDescription, Version = Environment.Version.ToString() },
            Tool = Describe("XmlConformance", tool),
            Components = components,
            Limitations = "Metadata is a build assertion, not proof of clean source, exact commit contents, SDK custody or binary provenance. Hashes identify bounded on-disk files, not authenticated loaded images. External source/build/binary verification is required for stronger claims."
        };
    }

    private static string Metadata(Assembly assembly, string key)
    {
        string? value = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.Ordinal))?.Value;
        return string.IsNullOrWhiteSpace(value) ? "unavailable" : value;
    }

    private static object Describe(string role, Assembly assembly)
    {
        string? hash = null;
        string hashStatus = "unavailable-no-file-location";
        try
        {
#pragma warning disable IL3000 // Empty locations are explicitly reported for bundled assemblies.
            string location = assembly.Location;
#pragma warning restore IL3000
            if (!string.IsNullOrEmpty(location))
            {
                using var file = new FileStream(location, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (file.Length > HashByteLimit)
                    hashStatus = "unavailable-file-exceeds-128MiB-limit";
                else
                {
                    using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    byte[] buffer = new byte[64 * 1024];
                    long total = 0;
                    int count;
                    while ((count = file.Read(buffer, 0, (int)Math.Min(buffer.Length, HashByteLimit + 1 - total))) != 0)
                    {
                        total += count;
                        if (total > HashByteLimit) break;
                        digest.AppendData(buffer, 0, count);
                    }
                    if (total > HashByteLimit)
                        hashStatus = "unavailable-file-exceeds-128MiB-limit";
                    else
                    {
                        hash = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
                        hashStatus = "observed-on-disk-file-not-verified-loaded-image";
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            // Do not leak paths or exception messages into portable reports.
            hashStatus = "unavailable-" + e.GetType().Name;
        }
        return new
        {
            Role = role,
            Name = assembly.GetName().Name,
            AssemblyVersion = assembly.GetName().Version?.ToString() ?? "unavailable",
            InformationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unavailable",
            FileVersion = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? "unavailable",
            SourceRevisionBuildAssertion = Metadata(assembly, "SourceRevisionId"),
            Sha256 = hash,
            HashStatus = hashStatus
        };
    }
}
