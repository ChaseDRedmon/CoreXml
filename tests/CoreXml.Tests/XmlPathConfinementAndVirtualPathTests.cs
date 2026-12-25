using CoreXml;
using Xunit;

namespace CoreXml.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class XmlPathConfinementAndVirtualPathTests
{
    [Theory]
    [InlineData("a\0b")]
    [InlineData("a\tb")]
    [InlineData("a\rb")]
    [InlineData("a\nb")]
    [InlineData("a\u0001b")]
    [InlineData("a\u001fb")]
    [InlineData("a\u007fb")]
    public void ControlCharacters_RejectedByBothPrimitives(string input)
    {
        Assert.True(XmlPathConfinement.HasControlCharacters(input));

        XmlVirtualPathResult virt = XmlVirtualPath.Normalize(input);
        Assert.False(virt.IsValid);
        Assert.Equal(XmlVirtualPathStatus.ControlCharacter, virt.Status);

        XmlPathConfinementResult root = XmlPathConfinement.CanonicalizeRoot(input);
        Assert.False(root.IsValid);
        Assert.Equal(XmlPathConfinementStatus.ControlCharacter, root.Status);

        XmlPathConfinementResult abs = XmlPathConfinement.ValidateAbsolutePath(input);
        Assert.False(abs.IsValid);
        Assert.Equal(XmlPathConfinementStatus.ControlCharacter, abs.Status);

        string tempRoot = CreateTempDir();
        try
        {
            XmlPathConfinementResult rel = XmlPathConfinement.ResolvePath(tempRoot, input);
            Assert.False(rel.IsValid);
            Assert.Equal(XmlPathConfinementStatus.ControlCharacter, rel.Status);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Theory]
    [InlineData(@"\\server\share\file.xml", XmlPathConfinementStatus.UncPath)]
    [InlineData("//server/share/file.xml", XmlPathConfinementStatus.UncPath)]
    [InlineData("file://host/share/file.xml", XmlPathConfinementStatus.RemoteFileAuthority)]
    [InlineData("file://evil.example/a.xml", XmlPathConfinementStatus.RemoteFileAuthority)]
    public void UncAndRemoteFileAuthorities_Rejected(string input, XmlPathConfinementStatus expected)
    {
        Assert.True(XmlPathConfinement.IsUncOrRemotePath(input));

        XmlVirtualPathResult virt = XmlVirtualPath.Normalize(input, options: new XmlVirtualPathOptions { AllowBackslashes = true, AllowFileUri = true });
        Assert.False(virt.IsValid);
        Assert.Equal(XmlVirtualPathStatus.UncPath, virt.Status);

        string tempRoot = CreateTempDir();
        try
        {
            XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(
                tempRoot,
                input,
                new XmlPathConfinementOptions { AllowBackslashes = true, AllowFileUri = true });
            Assert.False(res.IsValid);
            Assert.Equal(expected, res.Status);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Theory]
    [InlineData(@"C:\foo\bar.xml")]
    [InlineData("C:/foo/bar.xml")]
    [InlineData("C:foo.xml")]
    public void WindowsDrivePrefixes_RejectedForRelativePaths(string input)
    {
        Assert.True(XmlPathConfinement.IsWindowsDrivePrefix(input));

        XmlVirtualPathResult virt = XmlVirtualPath.Normalize(input, options: new XmlVirtualPathOptions { AllowBackslashes = true, AllowAbsolutePath = true });
        Assert.False(virt.IsValid);
        Assert.Equal(XmlVirtualPathStatus.DrivePrefix, virt.Status);

        string tempRoot = CreateTempDir();
        try
        {
            XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(
                tempRoot,
                input,
                new XmlPathConfinementOptions { AllowBackslashes = true });
            Assert.False(res.IsValid);
            Assert.Equal(XmlPathConfinementStatus.DrivePrefix, res.Status);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Theory]
    [InlineData("http:foo", "http")]
    [InlineData("http://example.invalid/a.xml", "http")]
    [InlineData("https://example.invalid/a.xml", "https")]
    [InlineData("data:text/xml,%3Ca/%3E", "data")]
    [InlineData("jar:file:///x.jar!/a.xml", "jar")]
    [InlineData("file:a.xml", "file")]
    [InlineData("file:///a.xml", "file")]
    [InlineData("file://host/share", "file")]
    [InlineData("file://host/share/file.xml", "file")]
    public void Rfc3986Schemes_DetectedAndRejected(string input, string expectedScheme)
    {
        Assert.True(XmlPathConfinement.TryGetUriScheme(input, out ReadOnlySpan<char> scheme));
        Assert.Equal(expectedScheme, scheme.ToString());

        XmlVirtualPathResult virt = XmlVirtualPath.Normalize(input);
        Assert.False(virt.IsValid);
        Assert.Equal(XmlVirtualPathStatus.UriScheme, virt.Status);

        string tempRoot = CreateTempDir();
        try
        {
            XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(tempRoot, input);
            Assert.False(res.IsValid);
            Assert.Equal(XmlPathConfinementStatus.UriScheme, res.Status);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void TryGetUriScheme_DoesNotMisclassifyPathColonOrDriveAbsolute()
    {
        Assert.False(XmlPathConfinement.TryGetUriScheme("a/b:c", out _));
        Assert.False(XmlPathConfinement.TryGetUriScheme(@"a\b:c", out _));
        Assert.False(XmlPathConfinement.TryGetUriScheme("a?b:c", out _));
        Assert.False(XmlPathConfinement.TryGetUriScheme("a#b:c", out _));
        Assert.False(XmlPathConfinement.TryGetUriScheme(@"C:\foo", out _));
        Assert.False(XmlPathConfinement.TryGetUriScheme("C:/foo", out _));
    }

    [Theory]
    [InlineData("a%2fb.xml")]
    [InlineData("a%2Fb.xml")]
    [InlineData("a%5cb.xml")]
    [InlineData("a%5Cb.xml")]
    [InlineData("%2e/a.xml")]
    [InlineData("%2e%2e/secret.xml")]
    [InlineData("%2E./secret.xml")]
    [InlineData(".%2e/secret.xml")]
    [InlineData("a%2e%2e/secret.xml")]
    [InlineData("a%252fb.xml")]
    [InlineData("a%255cb.xml")]
    [InlineData("a%252eb.xml")]
    [InlineData("a%2500b.xml")]
    [InlineData("a%25252fb.xml")]
    [InlineData("a%00b.xml")]
    [InlineData("a%09b.xml")]
    [InlineData("a%1fb.xml")]
    [InlineData("a%7fb.xml")]
    public void PercentEncodedSpecials_AndDoubleEncoded_Rejected(string input)
    {
        XmlVirtualPathResult virtDefault = XmlVirtualPath.Normalize(input);
        Assert.Equal(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl, virtDefault.Status);

        XmlVirtualPathResult virtDecode = XmlVirtualPath.Normalize(input, options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate });
        Assert.Equal(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl, virtDecode.Status);

        string tempRoot = CreateTempDir();
        try
        {
            XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(tempRoot, input);
            Assert.Equal(XmlPathConfinementStatus.PercentEncodedSeparatorOrControl, res.Status);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void PercentEncodingPolicies_DecodeMalformedAndRejectAll()
    {
        Assert.Equal(
            XmlVirtualPathStatus.PercentEncodedSeparatorOrControl,
            XmlVirtualPath.Normalize("a%20b.xml", options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectAll }).Status);

        Assert.Equal(
            "a b.xml",
            XmlVirtualPath.Normalize("a%20b.xml", options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate }).NormalizedPath);

        Assert.Equal(
            XmlVirtualPathStatus.MalformedPercentEncoding,
            XmlVirtualPath.Normalize("a%2G.xml", options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate }).Status);

        Assert.Equal(
            XmlVirtualPathStatus.MalformedPercentEncoding,
            XmlVirtualPath.Normalize("a%2", options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate }).Status);

        Assert.Equal(
            XmlVirtualPathStatus.MalformedPercentEncoding,
            XmlVirtualPath.Normalize("a%FF.xml", options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate }).Status);
    }

    [Fact]
    public void FileUri_UnwrapsLocalhostAndRejectsRemoteOrDisabled()
    {
        string tempRoot = CreateTempDir();
        try
        {
            string filePath = Path.Combine(tempRoot, "doc.xml");
            File.WriteAllText(filePath, "<ok/>");
            var opts = new XmlPathConfinementOptions { AllowFileUri = true, AllowAbsolutePathsWithinRoot = true };

            string fileUri = new Uri(filePath).AbsoluteUri;
            string relativeUriPath = fileUri["file:///".Length..];

            XmlPathConfinementResult r1 = XmlPathConfinement.ResolvePath(tempRoot, fileUri, opts);
            Assert.True(r1.IsValid);
            Assert.Equal(filePath, r1.CanonicalPath);

            XmlPathConfinementResult r2 = XmlPathConfinement.ResolvePath(tempRoot, "file://localhost/" + relativeUriPath, opts);
            Assert.True(r2.IsValid);
            Assert.Equal(filePath, r2.CanonicalPath);

            XmlPathConfinementResult rRemote = XmlPathConfinement.ResolvePath(tempRoot, "file://remote-host/" + relativeUriPath, opts);
            Assert.Equal(XmlPathConfinementStatus.RemoteFileAuthority, rRemote.Status);

            XmlPathConfinementResult rNull = XmlPathConfinement.ResolvePath(tempRoot, "file:///schemas/item%00.xsd", opts);
            Assert.Equal(XmlPathConfinementStatus.PercentEncodedSeparatorOrControl, rNull.Status);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void SymlinkRootPolicy_RejectVsResolveCanonical_AndLexicalSymDotDot()
    {
        string baseDir = CreateTempDir();
        string realRoot = Path.Combine(baseDir, "real");
        string symRoot = Path.Combine(baseDir, "symroot");
        string sibling = Path.Combine(baseDir, "other");
        Directory.CreateDirectory(realRoot);
        Directory.CreateDirectory(sibling);
        File.WriteAllText(Path.Combine(realRoot, "ok.xml"), "<ok/>");
        File.WriteAllText(Path.Combine(sibling, "secret.xml"), "<secret/>");

        try
        {
            if (!TryCreateDirectorySymlink(symRoot, realRoot))
                return;

            XmlPathConfinementResult rejected = XmlPathConfinement.CanonicalizeRoot(symRoot, XmlSymlinkRootPolicy.Reject);
            Assert.False(rejected.IsValid);
            Assert.Equal(XmlPathConfinementStatus.SymlinkDetected, rejected.Status);

            XmlPathConfinementResult resolved = XmlPathConfinement.CanonicalizeRoot(symRoot, XmlSymlinkRootPolicy.ResolveCanonical);
            Assert.True(resolved.IsValid);
            Assert.Equal(realRoot, resolved.CanonicalPath);

            // Ancestor symlink also rejected under Reject and resolved under ResolveCanonical.
            string nestedUnderSym = Path.Combine(symRoot, "nested");
            Directory.CreateDirectory(nestedUnderSym);
            Assert.Equal(
                XmlPathConfinementStatus.SymlinkDetected,
                XmlPathConfinement.CanonicalizeRoot(nestedUnderSym, XmlSymlinkRootPolicy.Reject).Status);
            Assert.Equal(
                Path.Combine(realRoot, "nested"),
                XmlPathConfinement.CanonicalizeRoot(nestedUnderSym, XmlSymlinkRootPolicy.ResolveCanonical).CanonicalPath);

            // Lexical sym/../other rejected by ValidateAbsolutePath (both Reject and ResolveCanonical with Allow traversal).
            string symDotDot = Path.Combine(symRoot, "..", "other");
            Assert.False(XmlPathConfinement.ValidateAbsolutePath(symDotDot, XmlSymlinkRootPolicy.Reject, rejectParentTraversal: true).IsValid);
            Assert.Equal(
                XmlPathConfinementStatus.ParentTraversal,
                XmlPathConfinement.ValidateAbsolutePath(symDotDot, XmlSymlinkRootPolicy.ResolveCanonical, rejectParentTraversal: false).Status);

            // Lexical sym/../other inside root rejected even when AllowDescendantSymlinks and AllowParentTraversalWithinRoot are enabled.
            string innerReal = Path.Combine(realRoot, "inner");
            Directory.CreateDirectory(innerReal);
            string innerSym = Path.Combine(realRoot, "sym");
            if (!TryCreateDirectorySymlink(innerSym, innerReal))
                return;
            File.WriteAllText(Path.Combine(realRoot, "target.xml"), "<ok/>");

            XmlPathConfinementResult innerSymDotDot = XmlPathConfinement.ResolvePath(
                realRoot,
                "sym/../target.xml",
                new XmlPathConfinementOptions
                {
                    AllowDescendantSymlinks = true,
                    AllowParentTraversalWithinRoot = true,
                });
            Assert.False(innerSymDotDot.IsValid);
            Assert.Equal(XmlPathConfinementStatus.ParentTraversal, innerSymDotDot.Status);
        }
        finally
        {
            DeleteTempDir(baseDir);
        }
    }

    [Fact]
    public void DanglingSymlinks_DetectedWithoutExistsGate()
    {
        string baseDir = CreateTempDir();
        string root = Path.Combine(baseDir, "root");
        Directory.CreateDirectory(root);
        try
        {
            string danglingFile = Path.Combine(root, "dangling.xml");
            if (!TryCreateFileSymlink(danglingFile, Path.Combine(baseDir, "nonexistent.xml")))
                return;

            string danglingDir = Path.Combine(root, "dangling-dir");
            if (!TryCreateDirectorySymlink(danglingDir, Path.Combine(baseDir, "nonexistent-dir")))
                return;

            Assert.Equal(XmlPathConfinementStatus.SymlinkDetected, XmlPathConfinement.InspectEntryNoFollow(danglingFile).Status);
            Assert.Equal(XmlPathConfinementStatus.SymlinkDetected, XmlPathConfinement.InspectEntryNoFollow(new FileInfo(danglingFile)).Status);
            Assert.Equal(XmlPathConfinementStatus.SymlinkDetected, XmlPathConfinement.InspectEntryNoFollow(danglingDir).Status);
            Assert.Equal(XmlPathConfinementStatus.SymlinkDetected, XmlPathConfinement.InspectEntryNoFollow(new DirectoryInfo(danglingDir)).Status);
            Assert.Equal(XmlPathConfinementStatus.SymlinkDetected, XmlPathConfinement.ResolvePath(root, "dangling.xml").Status);
            Assert.Equal(XmlPathConfinementStatus.SymlinkDetected, XmlPathConfinement.ResolvePath(root, "dangling-dir/child.xml").Status);
            Assert.Equal(XmlPathConfinementStatus.SymlinkDetected, XmlPathConfinement.CanonicalizeRoot(danglingDir, XmlSymlinkRootPolicy.Reject).Status);
            Assert.Equal(XmlPathConfinementStatus.SymlinkDetected, XmlPathConfinement.CanonicalizeRoot(danglingDir, XmlSymlinkRootPolicy.ResolveCanonical).Status);

            // Plain nonexistent paths (not dangling symlinks) intentionally return Ok from InspectEntryNoFollow.
            string missingPath = Path.Combine(root, "does-not-exist.xml");
            Assert.Equal(XmlPathConfinementStatus.Ok, XmlPathConfinement.InspectEntryNoFollow(missingPath).Status);
            Assert.Equal(XmlPathConfinementStatus.Ok, XmlPathConfinement.InspectEntryNoFollow(new FileInfo(missingPath)).Status);
        }
        finally
        {
            DeleteTempDir(baseDir);
        }
    }

    [Fact]
    public void SymlinkLoops_AndMaxSymlinkHops40_Enforced()
    {
        string baseDir = CreateTempDir();
        string root = Path.Combine(baseDir, "root");
        Directory.CreateDirectory(root);
        try
        {
            Assert.Equal(40, XmlPathConfinement.MaxSymlinkHops);

            // Mutual symlink loop: a -> b, b -> a.
            string loopA = Path.Combine(root, "a.xml");
            string loopB = Path.Combine(root, "b.xml");
            if (!TryCreateFileSymlink(loopA, "b.xml") || !TryCreateFileSymlink(loopB, "a.xml"))
                return;

            var allowLinks = new XmlPathConfinementOptions { AllowDescendantSymlinks = true };
            Assert.Equal(XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded, XmlPathConfinement.ResolvePath(root, "a.xml", allowLinks).Status);

            // Directory symlink loop on root canonicalization.
            string dirA = Path.Combine(baseDir, "da");
            string dirB = Path.Combine(baseDir, "db");
            if (!TryCreateDirectorySymlink(dirA, dirB) || !TryCreateDirectorySymlink(dirB, dirA))
                return;
            Assert.Equal(
                XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded,
                XmlPathConfinement.CanonicalizeRoot(dirA, XmlSymlinkRootPolicy.ResolveCanonical).Status);

            // Exact hop boundary: 40 hops succeeds, 41 hops fails.
            string targetFile = Path.Combine(root, "real.xml");
            File.WriteAllText(targetFile, "<ok/>");
            string prev = "real.xml";
            for (int i = 1; i <= XmlPathConfinement.MaxSymlinkHops + 1; i++)
            {
                string linkName = $"hop{i}.xml";
                if (!TryCreateFileSymlink(Path.Combine(root, linkName), prev))
                    return;
                prev = linkName;
            }

            XmlPathConfinementResult ok40 = XmlPathConfinement.ResolvePath(root, $"hop{XmlPathConfinement.MaxSymlinkHops}.xml", allowLinks);
            Assert.True(ok40.IsValid);
            Assert.Equal(targetFile, ok40.CanonicalPath);

            XmlPathConfinementResult fail41 = XmlPathConfinement.ResolvePath(root, $"hop{XmlPathConfinement.MaxSymlinkHops + 1}.xml", allowLinks);
            Assert.Equal(XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded, fail41.Status);
        }
        finally
        {
            DeleteTempDir(baseDir);
        }
    }

    [Fact]
    public void SiblingPrefixConfusion_AndPrivacySafeOffendingSegment()
    {
        string baseDir = CreateTempDir();
        string root = Path.Combine(baseDir, "pkg");
        string sibling = Path.Combine(baseDir, "pkg2");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(sibling);
        string secret = Path.Combine(sibling, "secret.xml");
        File.WriteAllText(secret, "<secret/>");

        try
        {
            Assert.False(XmlPathConfinement.IsWithinRoot(secret, root));
            Assert.Equal(
                XmlPathConfinementStatus.EscapesRoot,
                XmlPathConfinement.ResolvePath(root, secret, new XmlPathConfinementOptions { AllowAbsolutePathsWithinRoot = true, AllowBackslashes = OperatingSystem.IsWindows() }).Status);

            string link = Path.Combine(root, "esc.xml");
            if (!TryCreateFileSymlink(link, secret))
                return;
            XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(root, "esc.xml");
            Assert.Equal(XmlPathConfinementStatus.SymlinkDetected, res.Status);
            Assert.Equal("esc.xml", res.OffendingSegment);
            Assert.DoesNotContain(baseDir, res.OffendingSegment, StringComparison.Ordinal);
        }
        finally
        {
            DeleteTempDir(baseDir);
        }
    }

    [Fact]
    public void VirtualPath_EnforcesConstraintsAndNormalizesValidReferences()
    {
        Assert.Equal(XmlVirtualPathStatus.EmptyPath, XmlVirtualPath.Normalize(null).Status);
        Assert.Equal(XmlVirtualPathStatus.BackslashProhibited, XmlVirtualPath.Normalize(@"a\b.xml").Status);
        Assert.Equal(XmlVirtualPathStatus.AbsolutePath, XmlVirtualPath.Normalize("/a/b.xml").Status);
        Assert.Equal(XmlVirtualPathStatus.EmptySegment, XmlVirtualPath.Normalize("a//b.xml").Status);
        Assert.Equal(XmlVirtualPathStatus.EmptySegment, XmlVirtualPath.Normalize("a/b/").Status);
        Assert.Equal(XmlVirtualPathStatus.DotSegmentProhibited, XmlVirtualPath.Normalize("./a.xml").Status);
        Assert.Equal(XmlVirtualPathStatus.ParentTraversal, XmlVirtualPath.Normalize("a/../b.xml").Status);
        Assert.Equal(XmlVirtualPathStatus.QueryProhibited, XmlVirtualPath.Normalize("a.xml?x=1").Status);
        Assert.Equal(XmlVirtualPathStatus.FragmentProhibited, XmlVirtualPath.Normalize("a.xml#s1").Status);
        Assert.Equal(XmlVirtualPathStatus.ColonInSegment, XmlVirtualPath.Normalize("a/b:c.xml", options: new XmlVirtualPathOptions { RejectColonInSegments = true }).Status);
        Assert.Equal(XmlVirtualPathStatus.PathTooLong, XmlVirtualPath.Normalize("abcdef.xml", options: new XmlVirtualPathOptions { MaxLength = 5 }).Status);
        Assert.Equal(XmlVirtualPathStatus.TooManySegments, XmlVirtualPath.Normalize("a/b/c.xml", options: new XmlVirtualPathOptions { MaxSegments = 2 }).Status);

        XmlVirtualPathResult ok = XmlVirtualPath.Normalize(
            "../chap2/index.xhtml#top",
            baseDirectory: "OEBPS/chap1",
            options: new XmlVirtualPathOptions
            {
                AllowDotSegments = true,
                AllowParentTraversalWithinBase = true,
                AllowFragment = true,
            });
        Assert.True(ok.IsValid);
        Assert.Equal("OEBPS/chap2/index.xhtml", ok.NormalizedPath);
        Assert.Equal("top", ok.Fragment);
        Assert.Equal("OEBPS/chap2", XmlVirtualPath.GetDirectory(ok.NormalizedPath!));

        XmlVirtualPathResult fragOnly = XmlVirtualPath.Normalize(
            "#sec1",
            options: new XmlVirtualPathOptions { AllowFragment = true, AllowEmptyPathWithFragment = true });
        Assert.True(fragOnly.IsValid);
        Assert.Equal(string.Empty, fragOnly.NormalizedPath);
        Assert.Equal("sec1", fragOnly.Fragment);
    }

    [Theory]
    [InlineData("\uD800%2fsecret.xml")]
    [InlineData("\uD800%00")]
    [InlineData("\uD800/%2e")]
    public void LoneHighSurrogate_DoesNotBypassValidation(string input)
    {
        XmlVirtualPathResult res = XmlVirtualPath.Normalize(
            input,
            options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate });
        Assert.False(res.IsValid);
        Assert.Equal(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl, res.Status);
    }

    [Fact]
    public void FileUri_LoneSurrogate_NestedScheme_DriveRelative_RejectAll_AndUncVariants()
    {
        string tempRoot = CreateTempDir();
        try
        {
            var opts = new XmlPathConfinementOptions { AllowFileUri = true, AllowAbsolutePathsWithinRoot = true };

            Assert.False(XmlPathConfinement.ResolvePath(tempRoot, "file:///a/\uD800%2fsecret", opts).IsValid);
            Assert.Equal(XmlPathConfinementStatus.UriScheme, XmlPathConfinement.ResolvePath(tempRoot, "file:http://evil", opts).Status);
            Assert.Equal(XmlPathConfinementStatus.DrivePrefix, XmlPathConfinement.ResolvePath(tempRoot, "file:C:foo", opts).Status);

            var rejectAllOpts = opts with { PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectAll };
            Assert.Equal(
                XmlPathConfinementStatus.PercentEncodedSeparatorOrControl,
                XmlPathConfinement.ResolvePath(tempRoot, "file:///a%20b.xml", rejectAllOpts).Status);

            foreach (string unc in new[] { "file:////server/share", "file://localhost//server/share", @"file:///\\server\share" })
            {
                Assert.True(XmlPathConfinement.IsUncOrRemotePath(unc));
                Assert.False(XmlPathConfinement.ResolvePath(tempRoot, unc, opts).IsValid);
            }
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void LiteralHash_PreservesFilenameAndValidatesAfterHash()
    {
        var opts = new XmlVirtualPathOptions { AllowLiteralHash = true };
        XmlVirtualPathResult valid = XmlVirtualPath.Normalize("dir/file#v2.txt", options: opts);
        Assert.True(valid.IsValid);
        Assert.Equal("dir/file#v2.txt", valid.NormalizedPath);
        Assert.Null(valid.Fragment);

        XmlVirtualPathResult traversal = XmlVirtualPath.Normalize("dir/file#../../etc/passwd", options: opts);
        Assert.False(traversal.IsValid);
        Assert.Equal(XmlVirtualPathStatus.ParentTraversal, traversal.Status);
    }

    [Theory]
    [InlineData("a%25%32%66b.xml")]
    [InlineData("a%252525252525252525252525252525252fb.xml")]
    public void MixedAndDeepMultiEncoded_RejectedFailClosed(string input)
    {
        Assert.Equal(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl, XmlVirtualPath.Normalize(input).Status);
        Assert.Equal(
            XmlVirtualPathStatus.PercentEncodedSeparatorOrControl,
            XmlVirtualPath.Normalize(input, options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate }).Status);
    }

    [Fact]
    public void MultiEncodedSafeSpace_StillAllowed()
    {
        Assert.True(XmlVirtualPath.Normalize("a%2520b.xml").IsValid);
        Assert.True(XmlVirtualPath.Normalize("100%25done.xml").IsValid);
    }

    [Fact]
    public void Percent25Dense4KbPath_StaysLinearAllocation_AndRejectsBuriedMultiEncodedTraversal()
    {
        string benign4Kb = "dir/" + string.Concat(Enumerable.Repeat("%2520", 800)) + ".xml";
        string expectedDecoded = "dir/" + string.Concat(Enumerable.Repeat("%20", 800)) + ".xml";
        string buriedTraversal4Kb = "dir/" + string.Concat(Enumerable.Repeat("%2520", 790)) + "%252e%252e%252fsecret.xml";
        string buriedMixed4Kb = "dir/" + string.Concat(Enumerable.Repeat("%2520", 790)) + "%25%32%66secret.xml";

        var rejectOpts = new XmlVirtualPathOptions
        {
            PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectEncodedSpecials,
            MaxLength = 4096,
        };
        var decodeOpts = new XmlVirtualPathOptions
        {
            PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate,
            MaxLength = 4096,
        };

        // Warm up JIT/static state before measuring allocations.
        _ = XmlVirtualPath.Normalize(benign4Kb, options: rejectOpts);
        _ = XmlVirtualPath.Normalize(benign4Kb, options: decodeOpts);
        _ = XmlVirtualPath.Normalize(buriedTraversal4Kb, options: rejectOpts);

        long beforeReject = GC.GetAllocatedBytesForCurrentThread();
        XmlVirtualPathResult benignReject = XmlVirtualPath.Normalize(benign4Kb, options: rejectOpts);
        long allocReject = GC.GetAllocatedBytesForCurrentThread() - beforeReject;

        Assert.True(benignReject.IsValid);
        Assert.Equal(benign4Kb, benignReject.NormalizedPath);
        Assert.True(allocReject < 512 * 1024, $"Expected O(N) allocation (<512 KiB) for 4 KB %2520-dense path, observed {allocReject} bytes.");

        long beforeDecode = GC.GetAllocatedBytesForCurrentThread();
        XmlVirtualPathResult benignDecode = XmlVirtualPath.Normalize(benign4Kb, options: decodeOpts);
        long allocDecode = GC.GetAllocatedBytesForCurrentThread() - beforeDecode;

        Assert.True(benignDecode.IsValid);
        Assert.Equal(expectedDecoded, benignDecode.NormalizedPath);
        Assert.True(allocDecode < 512 * 1024, $"Expected O(N) decode allocation (<512 KiB) for 4 KB %2520-dense path, observed {allocDecode} bytes.");

        long beforeBuried = GC.GetAllocatedBytesForCurrentThread();
        XmlVirtualPathResult buriedReject = XmlVirtualPath.Normalize(buriedTraversal4Kb, options: rejectOpts);
        long allocBuried = GC.GetAllocatedBytesForCurrentThread() - beforeBuried;

        Assert.False(buriedReject.IsValid);
        Assert.Equal(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl, buriedReject.Status);
        Assert.True(allocBuried < 512 * 1024, $"Expected O(N) rejection allocation (<512 KiB), observed {allocBuried} bytes.");

        XmlVirtualPathResult buriedDecode = XmlVirtualPath.Normalize(buriedTraversal4Kb, options: decodeOpts);
        Assert.False(buriedDecode.IsValid);
        Assert.Equal(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl, buriedDecode.Status);

        XmlVirtualPathResult buriedMixed = XmlVirtualPath.Normalize(buriedMixed4Kb, options: decodeOpts);
        Assert.False(buriedMixed.IsValid);
        Assert.Equal(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl, buriedMixed.Status);
    }

    [Fact]
    public void PercentDecodedFileHostShare_RespectsAllowFileUriClassification()
    {
        var decodeDefault = new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate };
        var decodeAllowFile = decodeDefault with { AllowFileUri = true };

        Assert.Equal(XmlVirtualPathStatus.UriScheme, XmlVirtualPath.Normalize("%66ile://host/share", options: decodeDefault).Status);
        Assert.Equal(XmlVirtualPathStatus.UncPath, XmlVirtualPath.Normalize("%66ile://host/share", options: decodeAllowFile).Status);

        string tempRoot = CreateTempDir();
        try
        {
            var confDefault = new XmlPathConfinementOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate };
            var confAllowFile = confDefault with { AllowFileUri = true };

            Assert.Equal(XmlPathConfinementStatus.UriScheme, XmlPathConfinement.ResolvePath(tempRoot, "%66ile://host/share", confDefault).Status);
            Assert.Equal(XmlPathConfinementStatus.RemoteFileAuthority, XmlPathConfinement.ResolvePath(tempRoot, "%66ile://host/share", confAllowFile).Status);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void AbsolutePathsWithinRoot_InspectLexicalSegmentsBeforeGetFullPath()
    {
        string baseDir = CreateTempDir();
        string realRoot = Path.Combine(baseDir, "root");
        string otherDir = Path.Combine(baseDir, "other");
        string innerReal = Path.Combine(realRoot, "inner");
        string sym = Path.Combine(realRoot, "sym");
        Directory.CreateDirectory(realRoot);
        Directory.CreateDirectory(otherDir);
        Directory.CreateDirectory(innerReal);
        File.WriteAllText(Path.Combine(realRoot, "ok.xml"), "<ok/>");

        try
        {
            if (!TryCreateDirectorySymlink(sym, innerReal))
                return;

            var catalogLikeOpts = new XmlPathConfinementOptions
            {
                AllowAbsolutePathsWithinRoot = true,
                AllowBackslashes = OperatingSystem.IsWindows(),
                AllowDescendantSymlinks = true,
                AllowParentTraversalWithinRoot = true,
                AllowDotSegments = true,
                AllowEmptySegments = true,
            };
            string symEscapeAttempt = Path.Combine(baseDir, "other", "..", "root", "sym", "..", "ok.xml");
            Assert.Equal(
                XmlPathConfinementStatus.ParentTraversal,
                XmlPathConfinement.ResolvePath(realRoot, symEscapeAttempt, catalogLikeOpts).Status);

            var strictAbsOpts = new XmlPathConfinementOptions { AllowAbsolutePathsWithinRoot = true, AllowBackslashes = OperatingSystem.IsWindows() };
            Assert.Equal(
                XmlPathConfinementStatus.ParentTraversal,
                XmlPathConfinement.ResolvePath(realRoot, Path.Combine(baseDir, "other", "..", "root", "ok.xml"), strictAbsOpts).Status);
            Assert.Equal(
                XmlPathConfinementStatus.InvalidSegment,
                XmlPathConfinement.ResolvePath(realRoot, Path.Combine(baseDir, ".", "root", "ok.xml"), strictAbsOpts).Status);
            Assert.Equal(
                XmlPathConfinementStatus.InvalidSegment,
                XmlPathConfinement.ResolvePath(realRoot, baseDir + "//root/ok.xml", strictAbsOpts).Status);
        }
        finally
        {
            DeleteTempDir(baseDir);
        }
    }

    [Fact]
    public void CanonicalizeRoot_ResolveCanonical_AllowsMissingChildUnderSymlinkedAncestor_RejectsDanglingOrFileSymlink()
    {
        string baseDir = CreateTempDir();
        string realParent = Path.Combine(baseDir, "real-parent");
        string symParent = Path.Combine(baseDir, "sym-parent");
        string danglingLeaf = Path.Combine(baseDir, "dangling-leaf");
        string fileTarget = Path.Combine(baseDir, "file.txt");
        string fileLeaf = Path.Combine(baseDir, "file-leaf");
        Directory.CreateDirectory(realParent);
        File.WriteAllText(fileTarget, "x");

        try
        {
            if (!TryCreateDirectorySymlink(symParent, realParent) ||
                !TryCreateDirectorySymlink(danglingLeaf, Path.Combine(baseDir, "missing-target")) ||
                !TryCreateFileSymlink(fileLeaf, fileTarget))
                return;

            string missingChildUnderSym = Path.Combine(symParent, "does-not-exist-yet");
            XmlPathConfinementResult ok = XmlPathConfinement.CanonicalizeRoot(
                missingChildUnderSym,
                XmlSymlinkRootPolicy.ResolveCanonical,
                requireExists: false);
            Assert.True(ok.IsValid);
            Assert.Equal(Path.Combine(realParent, "does-not-exist-yet"), ok.CanonicalPath);

            Assert.Equal(
                XmlPathConfinementStatus.SymlinkDetected,
                XmlPathConfinement.CanonicalizeRoot(danglingLeaf, XmlSymlinkRootPolicy.ResolveCanonical, requireExists: false).Status);
            Assert.Equal(
                XmlPathConfinementStatus.SymlinkDetected,
                XmlPathConfinement.CanonicalizeRoot(Path.Combine(danglingLeaf, "child"), XmlSymlinkRootPolicy.ResolveCanonical, requireExists: false).Status);
            Assert.Equal(
                XmlPathConfinementStatus.SymlinkDetected,
                XmlPathConfinement.CanonicalizeRoot(fileLeaf, XmlSymlinkRootPolicy.ResolveCanonical, requireExists: false).Status);
        }
        finally
        {
            DeleteTempDir(baseDir);
        }
    }

    private static bool TryCreateDirectorySymlink(string path, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(path, target);
            return true;
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            // Windows runners without Developer Mode / SeCreateSymbolicLinkPrivilege cannot create symlinks.
            return false;
        }
    }

    private static bool TryCreateFileSymlink(string path, string target)
    {
        try
        {
            File.CreateSymbolicLink(path, target);
            return true;
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            // Windows runners without Developer Mode / SeCreateSymbolicLinkPrivilege cannot create symlinks.
            return false;
        }
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"stx-path-conf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        // Resolve ancestor symlinks (e.g., macOS /var -> /private/var) once at temp-dir creation.
        XmlPathConfinementResult canonical = XmlPathConfinement.CanonicalizeRoot(path, XmlSymlinkRootPolicy.ResolveCanonical);
        return canonical.IsValid && canonical.CanonicalPath is not null ? canonical.CanonicalPath : path;
    }

    private static void DeleteTempDir(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }
}
