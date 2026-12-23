using System.Buffers;
using System.IO;
using CoreXml.Mtom;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace CoreXml.Tests;

public sealed class MemorySafetyInvariantsTests
{
    private static readonly HashSet<string> s_forbiddenMemoryMarshalMembers = new(StringComparer.Ordinal)
    {
        "GetReference",
        "GetArrayDataReference",
        "CreateSpan",
        "CreateReadOnlySpan",
        "AsRef",
        "Read",
        "Write",
        "TryRead",
        "TryWrite",
        "AsMemory",
    };

    [Fact]
    public void Configurable_pooled_buffers_default_ZeroBuffersOnDispose_to_true()
    {
        using var stream = new MemoryStream("<?xml version=\"1.0\"?><r/>"u8.ToArray());
        using var streamBuffer = new Utf8XmlStreamBuffer(stream);
        Assert.True(streamBuffer.ZeroBuffersOnDispose);

        using var memStreamBuffer = new Utf8XmlStreamBuffer(new byte[] { (byte)'<' });
        Assert.True(memStreamBuffer.ZeroBuffersOnDispose);

        using var pooledWriter = new XmlPooledBufferWriter();
        Assert.True(pooledWriter.ZeroBuffersOnDispose);

        using var outStream = new MemoryStream();
        using var streamWriter = new XmlStreamBufferWriter(outStream);
        // Write and dispose without error under default zeroing.
        Span<byte> dst = streamWriter.GetSpan(4);
        "<r/>"u8.CopyTo(dst);
        streamWriter.Advance(4);

        using var startTag = new Utf8XmlStartTag();
        Assert.True(startTag.ZeroBuffersOnDispose);

        using var base64 = new Utf8XmlBase64Decoder();
        // Verify explicit opt-out remains honored when caller requests false.
        var trackingPool = new RecordingBytePool();
        using (var optOut = new Utf8XmlStreamBuffer(new MemoryStream(new byte[64]), trackingPool, initialBufferSize: 32, maxBufferBytes: 64, zeroBuffersOnDispose: false))
        {
            Assert.False(optOut.ZeroBuffersOnDispose);
        }
        Assert.Single(trackingPool.ClearFlags);
        Assert.False(trackingPool.ClearFlags[0]);

        var multipartOptions = new XmlMultipartReaderOptions();
        Assert.True(multipartOptions.ZeroBuffersOnDispose);
    }

    [Fact]
    public void Source_libraries_contain_no_unsafe_code_or_uninitialized_or_unzeroed_array_pools()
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
            string relative = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');

            var tree = CSharpSyntaxTree.ParseText(text, path: file);
            var root = tree.GetRoot();

            foreach (SyntaxToken token in root.DescendantTokens())
            {
                if (token.IsKind(SyntaxKind.UnsafeKeyword))
                {
                    int line = token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{relative}:{line}: forbidden 'unsafe' keyword");
                }
            }

            foreach (SyntaxNode node in root.DescendantNodes())
            {
                switch (node)
                {
                    case FixedStatementSyntax:
                    case PointerTypeSyntax:
                    case FunctionPointerTypeSyntax:
                    case StackAllocArrayCreationExpressionSyntax:
                    case ImplicitStackAllocArrayCreationExpressionSyntax:
                    {
                        int line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        violations.Add($"{relative}:{line}: forbidden low-level/stackalloc construct '{node.Kind()}'");
                        break;
                    }
                    case AttributeSyntax attr:
                    {
                        string attrName = attr.Name.ToString();
                        if (attrName.Contains("SkipLocalsInit", StringComparison.Ordinal))
                        {
                            int line = attr.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                            violations.Add($"{relative}:{line}: forbidden [SkipLocalsInit] attribute");
                        }
                        break;
                    }
                    case InvocationExpressionSyntax invocation:
                    {
                        CheckInvocation(invocation, relative, violations);
                        break;
                    }
                }
            }
        }

        Assert.True(scannedFiles > 0, $"Expected at least one source file under '{srcRoot}'.");
        Assert.True(
            violations.Count == 0,
            "Production sources under src/ violated memory-safety or ArrayPool-zeroing invariants:" +
            Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    private static void CheckInvocation(InvocationExpressionSyntax invocation, string relative, List<string> violations)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
            return;

        string memberName = memberAccess.Name.Identifier.ValueText;
        string targetText = memberAccess.Expression.ToString();
        int line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

        if (string.Equals(memberName, "AllocateUninitializedArray", StringComparison.Ordinal))
        {
            violations.Add($"{relative}:{line}: forbidden GC.AllocateUninitializedArray call");
            return;
        }

        if (string.Equals(memberName, "LoadUnsafe", StringComparison.Ordinal) ||
            string.Equals(memberName, "StoreUnsafe", StringComparison.Ordinal))
        {
            violations.Add($"{relative}:{line}: forbidden SIMD {memberName} call");
            return;
        }

        if ((string.Equals(targetText, "Unsafe", StringComparison.Ordinal) ||
             targetText.EndsWith(".Unsafe", StringComparison.Ordinal)) &&
            memberName.Length > 0)
        {
            violations.Add($"{relative}:{line}: forbidden Unsafe.{memberName} call");
            return;
        }

        if ((string.Equals(targetText, "MemoryMarshal", StringComparison.Ordinal) ||
             targetText.EndsWith(".MemoryMarshal", StringComparison.Ordinal)) &&
            s_forbiddenMemoryMarshalMembers.Contains(memberName))
        {
            violations.Add($"{relative}:{line}: forbidden MemoryMarshal.{memberName} call");
            return;
        }

        if ((string.Equals(targetText, "Marshal", StringComparison.Ordinal) ||
             targetText.EndsWith(".Marshal", StringComparison.Ordinal) ||
             string.Equals(targetText, "GCHandle", StringComparison.Ordinal) ||
             targetText.EndsWith(".GCHandle", StringComparison.Ordinal) ||
             string.Equals(targetText, "NativeMemory", StringComparison.Ordinal) ||
             targetText.EndsWith(".NativeMemory", StringComparison.Ordinal)) &&
            memberName.Length > 0)
        {
            violations.Add($"{relative}:{line}: forbidden unmanaged {targetText}.{memberName} call");
            return;
        }

        if (string.Equals(memberName, "Return", StringComparison.Ordinal) &&
            (targetText.Contains("ArrayPool", StringComparison.Ordinal) ||
             targetText.Contains("Pool", StringComparison.OrdinalIgnoreCase)))
        {
            var args = invocation.ArgumentList.Arguments;
            if (args.Count < 2)
            {
                violations.Add($"{relative}:{line}: ArrayPool.Return must explicitly pass clearArray: '{invocation}'");
            }
            else
            {
                ArgumentSyntax clearArg = args.FirstOrDefault(static a =>
                    string.Equals(a.NameColon?.Name.Identifier.ValueText, "clearArray", StringComparison.Ordinal)) ?? args[1];
                if (clearArg.Expression is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.FalseLiteralExpression))
                {
                    violations.Add($"{relative}:{line}: ArrayPool.Return must not pass literal false for clearArray: '{invocation}'");
                }
            }
        }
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

    private sealed class RecordingBytePool : ArrayPool<byte>
    {
        public List<bool> ClearFlags { get; } = [];

        public override byte[] Rent(int minimumLength) => ArrayPool<byte>.Shared.Rent(minimumLength);

        public override void Return(byte[] array, bool clearArray = false)
        {
            ClearFlags.Add(clearArray);
            ArrayPool<byte>.Shared.Return(array, clearArray: true);
        }
    }
}
