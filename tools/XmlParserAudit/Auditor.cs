using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text.Xml.Serialization.Metadata;

namespace XmlParserAudit;

public static class Auditor
{
    private const int SourceLimit = 1024 * 1024;
    private static readonly HttpClient s_httpClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    { Timeout = TimeSpan.FromSeconds(30) };
    public static SourcePins Pins { get; } = ReadPins<SourcePins>("source-pins.json");
    // Resolve once for the process: loaders, reports and temporary-pack helpers share these exact pins.
    private static readonly Lazy<ReferencePackPins> SelectedReferencePack = new(() =>
        ReadPins<ReferencePackPins>(Environment.GetEnvironmentVariable("STX_XML_AUDIT_REFERENCE_PROFILE") switch
        {
            null or "local" => "reference-pins.json",
            "official-sdk-10.0.405-linux-x64" => "reference-pins-official-sdk-10.0.405-linux-x64.json",
            var profile => throw new InvalidDataException($"Unknown STX_XML_AUDIT_REFERENCE_PROFILE: '{profile}'.")
        }));
    public static ReferencePackPins ReferencePack => SelectedReferencePack.Value;

    private static T ReadPins<T>(string resource)
    {
        using var stream = typeof(Auditor).Assembly.GetManifestResourceStream("XmlParserAudit." + resource)!;
        return JsonSerializer.Deserialize<T>(stream)!;
    }

    public static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) && !string.Equals(relative, "..", StringComparison.Ordinal) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    // Explicit opt-in download only. Existing files must match; never replace them.
    public static async Task FetchAsync(string root)
    {
        foreach (var pin in Pins.Files)
        {
            string path = Path.Combine(root, pin.Path);
            if (File.Exists(path)) { ReadVerified(root, pin); continue; }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var response = await s_httpClient.GetAsync(
                $"https://raw.githubusercontent.com/dotnet/runtime/{Pins.Revision}/{pin.Path}", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            var buffer = new byte[SourceLimit + 1];
            int length = await input.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: timeout.Token);
            Verify(pin, buffer.AsSpan(0, length));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await output.WriteAsync(buffer.AsMemory(0, length));
        }
    }

    public static void Verify(SourcePin pin, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > SourceLimit || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(pin.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Source size/hash mismatch: {pin.Path}");
    }

    private static byte[] ReadVerified(string root, SourcePin pin)
    {
        string path = Path.Combine(root, pin.Path);
        if (new FileInfo(path).Length > SourceLimit) throw new InvalidDataException($"Source too large: {pin.Path}");
        byte[] bytes = File.ReadAllBytes(path);
        Verify(pin, bytes);
        return bytes;
    }

    internal static SourcePin[] GetCompilerAssemblyPins()
    {
        return [Pin(typeof(CSharpCompilation).Assembly.Location), Pin(typeof(Compilation).Assembly.Location)];

        static SourcePin Pin(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024);
            return new SourcePin(Path.GetFileName(path), Convert.ToHexString(SHA256.HashData(stream)));
        }
    }

    public static MetadataReference[] LoadReferences(string referenceDirectory)
    {
        // FrameworkList includes facades without ReferenceAssemblyAttribute. Pin the complete approved pack instead.
        var actual = Directory.GetFiles(referenceDirectory, "*.dll").Select(Path.GetFileName).Order(StringComparer.Ordinal);
        if (!actual.SequenceEqual(ReferencePack.Files.Select(p => p.Path), StringComparer.Ordinal))
            throw new InvalidDataException("Reference DLL inventory differs from the pinned .NET 10.0.16 pack.");
        string manifest = Path.Combine(referenceDirectory, "..", "..", "data", "FrameworkList.xml");
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(manifest))), ReferencePack.ManifestSha256.ToUpperInvariant(), StringComparison.Ordinal))
            throw new InvalidDataException("Reference pack manifest hash differs from the approved pack.");
        return ReferencePack.Files.Select(pin =>
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(referenceDirectory, pin.Path));
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(pin.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Reference hash mismatch: {pin.Path}");
            return (MetadataReference)MetadataReference.CreateFromImage(bytes);
        }).ToArray();
    }

    public static AuditDiagnostic[] Describe(IEnumerable<Diagnostic> diagnostics) => diagnostics.Select(d =>
    {
        var span = d.Location.GetLineSpan();
        return new AuditDiagnostic(d.Id, d.Severity.ToString(), span.Path,
            span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1, d.GetMessage(CultureInfo.InvariantCulture));
    }).Distinct().OrderBy(d => d.Path, StringComparer.Ordinal).ThenBy(d => d.Line).ThenBy(d => d.Column)
        .ThenBy(d => d.Id, StringComparer.Ordinal).ToArray();

    public static AuditReport Run(string root, string referenceDirectory)
    {
        // Parse only the four pinned C# inputs, with upstream text unchanged. Never load/execute emitted code.
        var parseOptions = new CSharpParseOptions(LanguageVersion.CSharp14);
        var trees = new List<SyntaxTree>();
        foreach (var pin in Pins.Files)
        {
            byte[] bytes = ReadVerified(root, pin);
            if (pin.Path.EndsWith(".cs", StringComparison.Ordinal))
                trees.Add(CSharpSyntaxTree.ParseText(Encoding.UTF8.GetString(bytes), parseOptions, path: pin.Path));
        }
        var references = LoadReferences(referenceDirectory);
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true,
            optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable,
            deterministic: true);
        var compilation = CSharpCompilation.Create("StandaloneXmlReaderSeed", trees, references, options);
        using var assembly = new MemoryStream();
        var emit = compilation.Emit(assembly);
        var diagnostics = Describe(compilation.GetDiagnostics().Concat(emit.Diagnostics));
        return new(Environment.Version.ToString(), typeof(CSharpCompilation).Assembly.GetName().Version!.ToString(),
            GetCompilerAssemblyPins(),
            Pins, ReferencePack,
            new { LanguageVersion = "CSharp14", Output = "Library", AllowUnsafe = true, Nullable = "Enable", Optimize = "Release", Deterministic = true, Defines = Array.Empty<string>(), Transformations = Array.Empty<string>(), Resources = Array.Empty<string>() },
            emit.Success, diagnostics.Count(d => string.Equals(d.Severity, "Error", StringComparison.Ordinal)), diagnostics.Count(d => string.Equals(d.Severity, "Warning", StringComparison.Ordinal)),
            diagnostics.GroupBy(d => d.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal), diagnostics,
            new[] { "r", "\u02FE", "\u037F", "\u200C", "\U00010000", "\U000EFFFF", "\u037E", "a b" }.Select(ProbeName).ToArray());
    }

    public static NameProbe ProbeName(string name) => new(name,
        Observe(() => XmlConvert.VerifyNCName(name)),
        Observe(() => { using var text = new StringReader("<" + name + "/>"); using var reader = XmlReader.Create(text); while (reader.Read()) { } }),
        Observe(() => { using var output = new StringWriter(CultureInfo.InvariantCulture); using var writer = XmlWriter.Create(output); writer.WriteStartElement(name); writer.WriteEndElement(); }),
        Observe(() => { _ = new XmlTypeInfo(typeof(object), name, null, []); }),
        Observe(() => { _ = new XmlPropertyInfo(name, typeof(string), _ => "", null); }));

    private static ProbeOutcome Observe(Action action)
    {
        try { action(); return new(true, null, null); }
        catch (Exception error) when (error is XmlProcessingException or XmlException or ArgumentException or InvalidOperationException)
        { return new(false, error.GetType().FullName, error.Message); }
    }
}

public sealed record SourcePin(string Path, string Sha256);
public sealed record SourcePins(string Revision, ImmutableArray<SourcePin> Files);
public sealed record AuditDiagnostic(string Id, string Severity, string Path, int Line, int Column, string Message);
public sealed record ProbeOutcome(bool Success, string? ErrorType, string? Message);
public sealed record NameProbe(string Name, ProbeOutcome VerifyNCName, ProbeOutcome Reader, ProbeOutcome Writer, ProbeOutcome RootMetadata, ProbeOutcome MemberMetadata);
public sealed record ReferencePackPins(string Version, string ManifestSha256, ImmutableArray<SourcePin> Files);
public sealed record AuditReport(string Runtime, string CompilerVersion, SourcePin[] CompilerAssemblies, SourcePins Sources,
    ReferencePackPins References, object CompilationOptions, bool EmitSuccess, int ErrorCount, int WarningCount,
    Dictionary<string, int> DiagnosticCounts, AuditDiagnostic[] Diagnostics, NameProbe[] NameProbes);
