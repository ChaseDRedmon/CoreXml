using System.Buffers;
using CoreXml.Mtom;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NUnit.Framework;
using Shouldly;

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

    [Test]
    public void Configurable_pooled_buffers_default_ZeroBuffersOnDispose_to_true()
    {
        using var stream = new MemoryStream("<?xml version=\"1.0\"?><r/>"u8.ToArray());
        using var streamBuffer = new Utf8XmlStreamBuffer(stream);
        streamBuffer.ZeroBuffersOnDispose.ShouldBeTrue();

        using var memStreamBuffer = new Utf8XmlStreamBuffer(new byte[] { (byte)'<' });
        memStreamBuffer.ZeroBuffersOnDispose.ShouldBeTrue();

        using var pooledWriter = new XmlPooledBufferWriter();
        pooledWriter.ZeroBuffersOnDispose.ShouldBeTrue();

        using var outStream = new MemoryStream();
        using var streamWriter = new XmlStreamBufferWriter(outStream);
        // Write and dispose without error under default zeroing.
        Span<byte> dst = streamWriter.GetSpan(4);
        "<r/>"u8.CopyTo(dst);
        streamWriter.Advance(4);

        using var startTag = new Utf8XmlStartTag();
        startTag.ZeroBuffersOnDispose.ShouldBeTrue();

        using var base64 = new Utf8XmlBase64Decoder();
        // Verify explicit opt-out remains honored when caller requests false.
        var trackingPool = new RecordingBytePool();
        using (var optOut = new Utf8XmlStreamBuffer(new MemoryStream(new byte[64]), trackingPool, initialBufferSize: 32, maxBufferBytes: 64, zeroBuffersOnDispose: false))
        {
            optOut.ZeroBuffersOnDispose.ShouldBeFalse();
        }
        trackingPool.ClearFlags.ShouldHaveSingleItem();
        trackingPool.ClearFlags[0].ShouldBeFalse();

        var multipartOptions = new XmlMultipartReaderOptions();
        multipartOptions.ZeroBuffersOnDispose.ShouldBeTrue();
    }

    [Test]
    public void BannedSymbols_and_msbuild_guards_cover_all_unsafe_bcl_overloads_and_src_projects()
    {
        string? repoRoot = FindRepoRoot();
        repoRoot.ShouldNotBeNull();

        string propsText = File.ReadAllText(Path.Combine(repoRoot, "Directory.Build.props"));
        propsText.ShouldContain("<AllowUnsafeBlocks Condition=\"'$(_StxIsSrcProject)' == 'true'\">false</AllowUnsafeBlocks>",Shouldly.Case.Sensitive);

        string targetsText = File.ReadAllText(Path.Combine(repoRoot, "Directory.Build.targets"));
        targetsText.ShouldContain("Microsoft.CodeAnalysis.BannedApiAnalyzers",Shouldly.Case.Sensitive);
        targetsText.ShouldContain("src/BannedSymbols.txt",Shouldly.Case.Sensitive);
        targetsText.ShouldContain("tools/CoreXml.InternalAnalyzers/CoreXml.InternalAnalyzers.csproj",Shouldly.Case.Sensitive);
        targetsText.ShouldContain("VerifyNoUnsafeBlocksInSrc",Shouldly.Case.Sensitive);

        string srcRoot = Path.Combine(repoRoot, "src");
        string[] srcProjects = Directory.GetFiles(srcRoot, "*.csproj", SearchOption.AllDirectories);
        (srcProjects.Length >= 52).ShouldBeTrue($"Expected at least 52 src csproj files, found {srcProjects.Length}.");
        foreach (string csproj in srcProjects)
        {
            string xml = File.ReadAllText(csproj);
            xml.ShouldNotContain("<AllowUnsafeBlocks>true</AllowUnsafeBlocks>",Shouldly.Case.Insensitive);
        }

        string bannedPath = Path.Combine(srcRoot, "BannedSymbols.txt");
        File.Exists(bannedPath).ShouldBeTrue($"Expected '{bannedPath}' to exist.");

        var bannedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (string rawLine in File.ReadLines(bannedPath))
        {
            string trimmedRaw = rawLine.TrimStart();
            trimmedRaw.StartsWith('#').ShouldBeFalse(                $"BannedSymbols.txt uses '//' comments, not '#' ('{rawLine}').");

            int commentIndex = rawLine.IndexOf("//", StringComparison.Ordinal);
            string withoutComment = commentIndex >= 0 ? rawLine[..commentIndex] : rawLine;
            string line = withoutComment.Trim();
            if (line.Length == 0)
                continue;
            int semi = line.IndexOf(';');
            string docId = (semi >= 0 ? line[..semi] : line).Trim();
            bannedIds.Add(docId).ShouldBeTrue($"Duplicate DocId '{docId}' in src/BannedSymbols.txt.");
        }

        string[] requiredBannedTypes =
        [
            "T:System.Runtime.CompilerServices.Unsafe",
            "T:System.Runtime.CompilerServices.SkipLocalsInitAttribute",
            "T:System.Runtime.InteropServices.Marshal",
            "T:System.Runtime.InteropServices.GCHandle",
            "T:System.Runtime.InteropServices.NativeMemory",
        ];
        foreach (string typeId in requiredBannedTypes)
        {
            bannedIds.ShouldContain(typeId, StringComparer.Ordinal);
        }

        var compilation = CSharpCompilation.Create(
            "BannedDocIdAudit",
            references: CoreXml.TestSupport.RoslynTestReferences.Full);

        var unresolvedIds = new List<string>();
        foreach (string bannedId in bannedIds)
        {
            var resolved = DocumentationCommentId.GetSymbolsForDeclarationId(bannedId, compilation);
            if (resolved.IsDefaultOrEmpty)
            {
                unresolvedIds.Add(bannedId);
            }
        }

        (unresolvedIds.Count == 0).ShouldBeTrue(            "src/BannedSymbols.txt contains unresolved/typoed DocIds on this TFM:" +
            Environment.NewLine + string.Join(Environment.NewLine, unresolvedIds));

        (string MetadataName, string[] ForbiddenMethods)[] auditedTypes =
        [
            ("System.GC", ["AllocateUninitializedArray"]),
            ("System.Runtime.InteropServices.CollectionsMarshal", ["SetCount", "GetValueRefOrNullRef"]),
            ("System.Runtime.InteropServices.MemoryMarshal", [.. s_forbiddenMemoryMarshalMembers, "CreateReadOnlySpanFromNullTerminated", "CreateFromPinnedArray"]),
            ("System.Numerics.Vector", ["LoadUnsafe", "StoreUnsafe", "CreateScalarUnsafe", "AsVector3Unsafe", "AsVector4Unsafe"]),
            ("System.Numerics.Vector2", ["LoadUnsafe", "CreateScalarUnsafe"]),
            ("System.Numerics.Vector3", ["LoadUnsafe", "CreateScalarUnsafe"]),
            ("System.Numerics.Vector4", ["LoadUnsafe", "CreateScalarUnsafe"]),
            ("System.Runtime.Intrinsics.Vector64", ["LoadUnsafe", "StoreUnsafe", "CreateScalarUnsafe", "ToVector128Unsafe"]),
            ("System.Runtime.Intrinsics.Vector128", ["LoadUnsafe", "StoreUnsafe", "CreateScalarUnsafe", "ToVector256Unsafe", "AsVector128Unsafe"]),
            ("System.Runtime.Intrinsics.Vector256", ["LoadUnsafe", "StoreUnsafe", "CreateScalarUnsafe", "ToVector512Unsafe"]),
            ("System.Runtime.Intrinsics.Vector512", ["LoadUnsafe", "StoreUnsafe", "CreateScalarUnsafe"]),
        ];

        var missingDocIds = new List<string>();
        foreach ((string metadataName, string[] forbiddenMethods) in auditedTypes)
        {
            INamedTypeSymbol? typeSymbol = compilation.GetTypeByMetadataName(metadataName);
            typeSymbol.ShouldNotBeNull();
            var methodSet = new HashSet<string>(forbiddenMethods, StringComparer.Ordinal);
            foreach (IMethodSymbol method in typeSymbol.GetMembers().OfType<IMethodSymbol>())
            {
                if (method.DeclaredAccessibility == Accessibility.Public && methodSet.Contains(method.Name))
                {
                    string? docId = method.GetDocumentationCommentId();
                    docId.ShouldNotBeNull();
                    if (!bannedIds.Contains(docId))
                    {
                        missingDocIds.Add(docId);
                    }
                }
            }
        }

        (missingDocIds.Count == 0).ShouldBeTrue(            "src/BannedSymbols.txt is missing BCL overloads on this TFM:" +
            Environment.NewLine + string.Join(Environment.NewLine, missingDocIds));
    }

    [Test]
    public void Source_libraries_contain_no_unsafe_code_or_uninitialized_or_unzeroed_array_pools()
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

        (scannedFiles > 0).ShouldBeTrue($"Expected at least one source file under '{srcRoot}'.");
        (violations.Count == 0).ShouldBeTrue(            "Production sources under src/ violated memory-safety or ArrayPool-zeroing invariants:" +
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
            // XmlZeroingArrayPool (and forwarding shim ZeroingArrayPool) are the audited helpers that wipe
            // byte[]/char[] via CryptographicOperations.ZeroMemory before calling pool.Return(array, clearArray: false)
            // (enforced by CXMS001 in MemorySafetyAnalyzer).
            if (string.Equals(targetText, "XmlZeroingArrayPool", StringComparison.Ordinal) ||
                targetText.EndsWith(".XmlZeroingArrayPool", StringComparison.Ordinal) ||
                string.Equals(targetText, "ZeroingArrayPool", StringComparison.Ordinal) ||
                targetText.EndsWith(".ZeroingArrayPool", StringComparison.Ordinal))
            {
                if (invocation.ArgumentList.Arguments.Any(static a =>
                        a.Expression is LiteralExpressionSyntax lit &&
                            (lit.IsKind(SyntaxKind.FalseLiteralExpression) || lit.IsKind(SyntaxKind.DefaultLiteralExpression))
                        || a.Expression is DefaultExpressionSyntax
                        || a.Expression is ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 0 }
                        || a.Expression is ImplicitObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 0 }))
                {
                    violations.Add($"{relative}:{line}: XmlZeroingArrayPool.Return must not pass literal false/default: '{invocation}'");
                }

                return;
            }

            if (string.Equals(relative, "src/CoreXml/XmlZeroingArrayPool.cs", StringComparison.Ordinal) &&
                string.Equals(targetText, "pool", StringComparison.Ordinal))
            {
                return;
            }

            if (targetText.Contains("ArrayPool<byte>", StringComparison.Ordinal) ||
                targetText.Contains("ArrayPool<char>", StringComparison.Ordinal))
            {
                violations.Add($"{relative}:{line}: ArrayPool<byte/char>.Return must use CoreXml.XmlZeroingArrayPool.Return: '{invocation}'");
                return;
            }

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
        string? envRoot = Environment.GetEnvironmentVariable("STX_XML_TEST_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot) &&
            File.Exists(Path.Combine(envRoot, "CoreXml.slnx")) &&
            Directory.Exists(Path.Combine(envRoot, "src")))
        {
            return envRoot;
        }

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
