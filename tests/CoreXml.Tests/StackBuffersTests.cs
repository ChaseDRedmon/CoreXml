using CoreXml.Internal;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class StackBuffersTests
{
    [Test]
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

    [Test]
    public void Source_libraries_contain_no_stackalloc_expressions()
    {
        string? repoRoot = FindRepoRoot();
        repoRoot.ShouldNotBeNull();

        string srcRoot = Path.Combine(repoRoot, "src");
        Directory.Exists(srcRoot).ShouldBeTrue($"Expected src directory at '{srcRoot}'.");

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

        (scannedFiles > 0).ShouldBeTrue($"Expected at least one source file under '{srcRoot}'.");
        (violations.Count == 0).ShouldBeTrue(            "Production sources under src/ must use C# 12 [InlineArray] ref struct stack buffers instead of stackalloc. Violations:" +
            Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    private static void Verify4()
    {
        StackBuffer4<int> buf = default;
        Span<int> full = buf.AsSpan();
        full.Length.ShouldBe(4);
        full[0] = 11;
        full[3] = 44;
        full[0].ShouldBe(11);
        full[3].ShouldBe(44);
        buf.AsSpan(2).Length.ShouldBe(2);
        buf.AsSpan(2)[0].ShouldBe(11);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer4<int> b = default; _ = b.AsSpan(-1); });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer4<int> b = default; _ = b.AsSpan(5); });
    }

    private static void Verify8()
    {
        StackBuffer8<byte> buf = default;
        buf.AsSpan().Length.ShouldBe(8);
        buf.AsSpan()[7] = 0xAB;
        buf.AsSpan()[7].ShouldBe((byte)0xAB);
        buf.AsSpan(5).Length.ShouldBe(5);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer8<byte> b = default; _ = b.AsSpan(9); });
    }

    private static void Verify16()
    {
        StackBuffer16<byte> buf = default;
        buf.AsSpan().Length.ShouldBe(16);
        buf.AsSpan()[15] = 0x5A;
        buf.AsSpan()[15].ShouldBe((byte)0x5A);
        buf.AsSpan(10).Length.ShouldBe(10);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer16<byte> b = default; _ = b.AsSpan(17); });
    }

    private static void Verify32()
    {
        StackBuffer32<char> buf = default;
        buf.AsSpan().Length.ShouldBe(32);
        buf.AsSpan()[31] = 'Z';
        buf.AsSpan()[31].ShouldBe('Z');
        buf.AsSpan(24).Length.ShouldBe(24);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer32<char> b = default; _ = b.AsSpan(33); });
    }

    private static void Verify64()
    {
        StackBuffer64<byte> buf = default;
        buf.AsSpan().Length.ShouldBe(64);
        buf.AsSpan()[63] = 7;
        buf.AsSpan()[63].ShouldBe((byte)7);
        buf.AsSpan(40).Length.ShouldBe(40);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer64<byte> b = default; _ = b.AsSpan(65); });
    }

    private static void Verify128()
    {
        StackBuffer128<byte> buf = default;
        buf.AsSpan().Length.ShouldBe(128);
        buf.AsSpan()[127] = 9;
        buf.AsSpan()[127].ShouldBe((byte)9);
        buf.AsSpan(92).Length.ShouldBe(92);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer128<byte> b = default; _ = b.AsSpan(129); });
    }

    private static void Verify256()
    {
        StackBuffer256<char> buf = default;
        buf.AsSpan().Length.ShouldBe(256);
        buf.AsSpan()[255] = 'Q';
        buf.AsSpan()[255].ShouldBe('Q');
        buf.AsSpan(192).Length.ShouldBe(192);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer256<char> b = default; _ = b.AsSpan(257); });
    }

    private static void Verify512()
    {
        StackBuffer512<byte> buf = default;
        buf.AsSpan().Length.ShouldBe(512);
        buf.AsSpan()[511] = 0x7E;
        buf.AsSpan()[511].ShouldBe((byte)0x7E);
        buf.AsSpan(258).Length.ShouldBe(258);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer512<byte> b = default; _ = b.AsSpan(513); });
    }

    private static void Verify1024()
    {
        StackBuffer1024<byte> buf = default;
        buf.AsSpan().Length.ShouldBe(1024);
        buf.AsSpan()[1023] = 0x3C;
        buf.AsSpan()[1023].ShouldBe((byte)0x3C);
        buf.AsSpan(768).Length.ShouldBe(768);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer1024<byte> b = default; _ = b.AsSpan(1025); });
    }

    private static void Verify2048()
    {
        StackBuffer2048<byte> buf = default;
        buf.AsSpan().Length.ShouldBe(2048);
        buf.AsSpan()[2047] = 0x2F;
        buf.AsSpan()[2047].ShouldBe((byte)0x2F);
        buf.AsSpan(1536).Length.ShouldBe(1536);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer2048<byte> b = default; _ = b.AsSpan(2049); });
    }

    private static void Verify4096()
    {
        StackBuffer4096<byte> buf = default;
        buf.AsSpan().Length.ShouldBe(4096);
        buf.AsSpan()[4095] = 0x41;
        buf.AsSpan()[4095].ShouldBe((byte)0x41);
        buf.AsSpan(3072).Length.ShouldBe(3072);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => { StackBuffer4096<byte> b = default; _ = b.AsSpan(4097); });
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
