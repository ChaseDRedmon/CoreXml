using CoreXml.Internal;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace CoreXml.Tests;

public sealed class StackBuffersTests
{
    [Fact]
    public void StackBuffers_expose_expected_lengths_and_slicing_semantics()
    {
        Verify4();
        Verify8();
        Verify16();
        Verify32();
        Verify64();
        Verify128();
        Verify256();
        Verify512();
        Verify1024();
        Verify2048();
        Verify4096();
    }

    [Fact]
    public void Source_libraries_contain_no_stackalloc_expressions()
    {
        string? repoRoot = FindRepoRoot();
        Assert.NotNull(repoRoot);

        string srcRoot = Path.Combine(repoRoot, "src");
        Assert.True(Directory.Exists(srcRoot), $"Expected src directory at '{srcRoot}'.");

        int scannedFiles = 0;
        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            string relativeFromSrc = Path.GetRelativePath(srcRoot, file).Replace('\\', '/');
            string guardedRelative = "/" + relativeFromSrc;
            if (guardedRelative.Contains("/obj/", StringComparison.Ordinal) ||
                guardedRelative.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }

            scannedFiles++;
            string text = File.ReadAllText(file);
            if (!text.Contains("stackalloc", StringComparison.Ordinal))
                continue;

            var tree = CSharpSyntaxTree.ParseText(text, path: file);
            var root = tree.GetRoot();
            foreach (var node in root.DescendantNodes())
            {
                if (node is StackAllocArrayCreationExpressionSyntax or ImplicitStackAllocArrayCreationExpressionSyntax)
                {
                    var lineSpan = node.GetLocation().GetLineSpan();
                    string relative = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
                    violations.Add($"{relative}:{lineSpan.StartLinePosition.Line + 1}: {node}");
                }
            }
        }

        Assert.True(scannedFiles > 0, $"Expected at least one source file under '{srcRoot}'.");
        Assert.True(
            violations.Count == 0,
            "Production sources under src/ must use C# 12 [InlineArray] ref struct stack buffers instead of stackalloc. Violations:" +
            Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    private static void Verify4()
    {
        StackBuffer4<int> buf = default;
        Span<int> full = buf.AsSpan();
        Assert.Equal(4, full.Length);
        full[0] = 11;
        full[3] = 44;
        Assert.Equal(11, full[0]);
        Assert.Equal(44, full[3]);
        Assert.Equal(2, buf.AsSpan(2).Length);
        Assert.Equal(11, buf.AsSpan(2)[0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer4<int> b = default; _ = b.AsSpan(-1); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer4<int> b = default; _ = b.AsSpan(5); });
    }

    private static void Verify8()
    {
        StackBuffer8<byte> buf = default;
        Assert.Equal(8, buf.AsSpan().Length);
        buf.AsSpan()[7] = 0xAB;
        Assert.Equal(0xAB, buf.AsSpan()[7]);
        Assert.Equal(5, buf.AsSpan(5).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer8<byte> b = default; _ = b.AsSpan(9); });
    }

    private static void Verify16()
    {
        StackBuffer16<byte> buf = default;
        Assert.Equal(16, buf.AsSpan().Length);
        buf.AsSpan()[15] = 0x5A;
        Assert.Equal(0x5A, buf.AsSpan()[15]);
        Assert.Equal(10, buf.AsSpan(10).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer16<byte> b = default; _ = b.AsSpan(17); });
    }

    private static void Verify32()
    {
        StackBuffer32<char> buf = default;
        Assert.Equal(32, buf.AsSpan().Length);
        buf.AsSpan()[31] = 'Z';
        Assert.Equal('Z', buf.AsSpan()[31]);
        Assert.Equal(24, buf.AsSpan(24).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer32<char> b = default; _ = b.AsSpan(33); });
    }

    private static void Verify64()
    {
        StackBuffer64<byte> buf = default;
        Assert.Equal(64, buf.AsSpan().Length);
        buf.AsSpan()[63] = 7;
        Assert.Equal(7, buf.AsSpan()[63]);
        Assert.Equal(40, buf.AsSpan(40).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer64<byte> b = default; _ = b.AsSpan(65); });
    }

    private static void Verify128()
    {
        StackBuffer128<byte> buf = default;
        Assert.Equal(128, buf.AsSpan().Length);
        buf.AsSpan()[127] = 9;
        Assert.Equal(9, buf.AsSpan()[127]);
        Assert.Equal(92, buf.AsSpan(92).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer128<byte> b = default; _ = b.AsSpan(129); });
    }

    private static void Verify256()
    {
        StackBuffer256<char> buf = default;
        Assert.Equal(256, buf.AsSpan().Length);
        buf.AsSpan()[255] = 'Q';
        Assert.Equal('Q', buf.AsSpan()[255]);
        Assert.Equal(192, buf.AsSpan(192).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer256<char> b = default; _ = b.AsSpan(257); });
    }

    private static void Verify512()
    {
        StackBuffer512<byte> buf = default;
        Assert.Equal(512, buf.AsSpan().Length);
        buf.AsSpan()[511] = 0x7E;
        Assert.Equal(0x7E, buf.AsSpan()[511]);
        Assert.Equal(258, buf.AsSpan(258).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer512<byte> b = default; _ = b.AsSpan(513); });
    }

    private static void Verify1024()
    {
        StackBuffer1024<byte> buf = default;
        Assert.Equal(1024, buf.AsSpan().Length);
        buf.AsSpan()[1023] = 0x3C;
        Assert.Equal(0x3C, buf.AsSpan()[1023]);
        Assert.Equal(768, buf.AsSpan(768).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer1024<byte> b = default; _ = b.AsSpan(1025); });
    }

    private static void Verify2048()
    {
        StackBuffer2048<byte> buf = default;
        Assert.Equal(2048, buf.AsSpan().Length);
        buf.AsSpan()[2047] = 0x2F;
        Assert.Equal(0x2F, buf.AsSpan()[2047]);
        Assert.Equal(1536, buf.AsSpan(1536).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer2048<byte> b = default; _ = b.AsSpan(2049); });
    }

    private static void Verify4096()
    {
        StackBuffer4096<byte> buf = default;
        Assert.Equal(4096, buf.AsSpan().Length);
        buf.AsSpan()[4095] = 0x41;
        Assert.Equal(0x41, buf.AsSpan()[4095]);
        Assert.Equal(3072, buf.AsSpan(3072).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => { StackBuffer4096<byte> b = default; _ = b.AsSpan(4097); });
    }

    private static string? FindRepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CoreXml.slnx")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src")))
            {
                return dir.FullName;
            }
        }

        return null;
    }
}
