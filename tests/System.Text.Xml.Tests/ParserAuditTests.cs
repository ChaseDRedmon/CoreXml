using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XmlParserAudit;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class ParserAuditTests
{
    private static string ReferenceDirectory => Path.Combine(
        Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../..")),
        "packs", "Microsoft.NETCore.App.Ref", Auditor.ReferencePack.Version, "ref", "net10.0");

    [Fact]
    public void Source_verification_accepts_only_exact_hash_and_bounded_size()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("source");
        var pin = new SourcePin("test.cs", Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        Auditor.Verify(pin, bytes);
        bytes[0] ^= 1;
        Assert.Throws<InvalidDataException>(() => Auditor.Verify(pin, bytes));

        byte[] large = new byte[1024 * 1024 + 1];
        var oversized = new SourcePin("large.cs", Convert.ToHexString(SHA256.HashData(large)));
        Assert.Throws<InvalidDataException>(() => Auditor.Verify(oversized, large));
    }

    [Fact]
    public void Controlled_compile_retains_hidden_and_error_diagnostics_without_duplicates()
    {
        var compilation = CSharpCompilation.Create("DiagnosticsProbe",
            [CSharpSyntaxTree.ParseText("using System.Text; public class C { public Missing Value; }")],
            Auditor.LoadReferences(ReferenceDirectory),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var output = new MemoryStream();
        var emit = compilation.Emit(output);
        Assert.False(emit.Success);
        var descriptions = Auditor.Describe(compilation.GetDiagnostics().Concat(emit.Diagnostics));
        Assert.Equal("Hidden", Assert.Single(descriptions, d => string.Equals(d.Id, "CS8019", StringComparison.Ordinal)).Severity);
        Assert.Equal("Error", Assert.Single(descriptions, d => string.Equals(d.Id, "CS0246", StringComparison.Ordinal)).Severity);
        Assert.Equal(descriptions.Length, descriptions.Distinct().Count());
    }

    [Fact]
    public void Reference_inventory_accepts_genuine_facades_and_rejects_additions_and_substitution()
    {
        using var files = new ReferenceFiles(ReferenceDirectory);
        Assert.Equal(167, Auditor.LoadReferences(files.References).Length);

        File.Copy(typeof(ParserAuditTests).Assembly.Location, files.Extra);
        Assert.Throws<InvalidDataException>(() => Auditor.LoadReferences(files.References));
        File.Delete(files.Extra);

        string changed = Path.Combine(files.References, "System.Xml.ReaderWriter.dll");
        File.WriteAllText(changed, "not the pinned reference assembly");
        Assert.Throws<InvalidDataException>(() => Auditor.LoadReferences(files.References));

        File.Copy(Path.Combine(ReferenceDirectory, "System.Xml.ReaderWriter.dll"), changed, overwrite: true);
        Assert.Equal(167, Auditor.LoadReferences(files.References).Length);
        File.WriteAllText(files.Manifest, "<FileList/>");
        Assert.Contains("manifest hash", Assert.Throws<InvalidDataException>(() => Auditor.LoadReferences(files.References)).Message);
    }

    [Fact]
    public void Runtime_assemblies_are_not_accepted_as_public_reference_pack()
    {
        Assert.Throws<InvalidDataException>(() => Auditor.LoadReferences(RuntimeEnvironment.GetRuntimeDirectory()));
    }

    [Theory]
    [InlineData("r", true)]
    [InlineData("bad name", false)]
    public void Boundary_probe_reports_each_independent_native_and_metadata_check(string name, bool success)
    {
        var result = Auditor.ProbeName(name);
        Assert.Equal(name, result.Name);
        foreach (var probe in new[] { result.Reader, result.Writer, result.VerifyNCName, result.RootMetadata, result.MemberMetadata })
        {
            Assert.Equal(success, probe.Success);
            Assert.Equal(success, probe.ErrorType is null);
            Assert.Equal(success, probe.Message is null);
        }
    }

    [Fact]
    public void Report_boundary_does_not_confuse_sibling_with_child()
    {
        string root = Path.Combine(Path.GetTempPath(), "parser-input");
        Assert.True(Auditor.IsWithin(root, Path.Combine(root, "report.json")));
        Assert.True(Auditor.IsWithin(root, root));
        Assert.False(Auditor.IsWithin(root, root + "-sibling"));
        Assert.False(Auditor.IsWithin(root, Path.Combine(root, "..", "report.json")));
    }

    private sealed class ReferenceFiles : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "stx-ref-" + Guid.NewGuid().ToString("N"));
        public string References => Path.Combine(_root, "ref", "net10.0");
        public string Manifest => Path.Combine(_root, "data", "FrameworkList.xml");
        public string Extra => Path.Combine(References, "Unexpected.dll");

        public ReferenceFiles(string source)
        {
            Directory.CreateDirectory(References);
            Directory.CreateDirectory(Path.GetDirectoryName(Manifest)!);
            foreach (var pin in Auditor.ReferencePack.Files)
            {
                if (!string.Equals(Path.GetFileName(pin.Path), pin.Path, StringComparison.Ordinal)) throw new InvalidDataException("Unexpected reference pin path.");
                File.Copy(Path.Combine(source, pin.Path), Path.Combine(References, pin.Path));
            }
            File.Copy(Path.Combine(source, "..", "..", "data", "FrameworkList.xml"), Manifest);
        }

        public void Dispose()
        {
            // Explicit pinned filenames only; never recursive deletion or wildcard cleanup.
            File.Delete(Extra);
            File.Delete(Manifest);
            foreach (var pin in Auditor.ReferencePack.Files) File.Delete(Path.Combine(References, pin.Path));
            Directory.Delete(References);
            Directory.Delete(Path.Combine(_root, "ref"));
            Directory.Delete(Path.Combine(_root, "data"));
            Directory.Delete(_root);
        }
    }
}
