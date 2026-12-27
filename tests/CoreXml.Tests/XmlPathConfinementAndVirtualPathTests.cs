using CoreXml;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class XmlPathConfinementAndVirtualPathTests
{
    [TestCase("a\0b")]
    [TestCase("a\tb")]
    [TestCase("a\rb")]
    [TestCase("a\nb")]
    [TestCase("a\u0001b")]
    [TestCase("a\u001fb")]
    [TestCase("a\u007fb")]
    public void ControlCharacters_RejectedByBothPrimitives(string input)
    {
        XmlPathConfinement.HasControlCharacters(input).ShouldBeTrue();

        XmlVirtualPathResult virt = XmlVirtualPath.Normalize(input);
        virt.IsValid.ShouldBeFalse();
        virt.Status.ShouldBe(XmlVirtualPathStatus.ControlCharacter);

        XmlPathConfinementResult root = XmlPathConfinement.CanonicalizeRoot(input);
        root.IsValid.ShouldBeFalse();
        root.Status.ShouldBe(XmlPathConfinementStatus.ControlCharacter);

        XmlPathConfinementResult abs = XmlPathConfinement.ValidateAbsolutePath(input);
        abs.IsValid.ShouldBeFalse();
        abs.Status.ShouldBe(XmlPathConfinementStatus.ControlCharacter);

        string tempRoot = CreateTempDir();
        try
        {
            XmlPathConfinementResult rel = XmlPathConfinement.ResolvePath(tempRoot, input);
            rel.IsValid.ShouldBeFalse();
            rel.Status.ShouldBe(XmlPathConfinementStatus.ControlCharacter);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }
    [TestCase(@"\\server\share\file.xml",XmlPathConfinementStatus.UncPath)]
    [TestCase("//server/share/file.xml",XmlPathConfinementStatus.UncPath)]
    [TestCase("file://host/share/file.xml",XmlPathConfinementStatus.RemoteFileAuthority)]
    [TestCase("file://evil.example/a.xml",XmlPathConfinementStatus.RemoteFileAuthority)]
    public void UncAndRemoteFileAuthorities_Rejected(string input, XmlPathConfinementStatus expected)
    {
        XmlPathConfinement.IsUncOrRemotePath(input).ShouldBeTrue();

        XmlVirtualPathResult virt = XmlVirtualPath.Normalize(input, options: new XmlVirtualPathOptions { AllowBackslashes = true, AllowFileUri = true });
        virt.IsValid.ShouldBeFalse();
        virt.Status.ShouldBe(XmlVirtualPathStatus.UncPath);

        string tempRoot = CreateTempDir();
        try
        {
            XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(
                tempRoot,
                input,
                new XmlPathConfinementOptions { AllowBackslashes = true, AllowFileUri = true });
            res.IsValid.ShouldBeFalse();
            res.Status.ShouldBe(expected);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }
    [TestCase(@"C:\foo\bar.xml")]
    [TestCase("C:/foo/bar.xml")]
    [TestCase("C:foo.xml")]
    public void WindowsDrivePrefixes_RejectedForRelativePaths(string input)
    {
        XmlPathConfinement.IsWindowsDrivePrefix(input).ShouldBeTrue();

        XmlVirtualPathResult virt = XmlVirtualPath.Normalize(input, options: new XmlVirtualPathOptions { AllowBackslashes = true, AllowAbsolutePath = true });
        virt.IsValid.ShouldBeFalse();
        virt.Status.ShouldBe(XmlVirtualPathStatus.DrivePrefix);

        string tempRoot = CreateTempDir();
        try
        {
            XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(
                tempRoot,
                input,
                new XmlPathConfinementOptions { AllowBackslashes = true });
            res.IsValid.ShouldBeFalse();
            res.Status.ShouldBe(XmlPathConfinementStatus.DrivePrefix);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }
    [TestCase("http:foo","http")]
    [TestCase("http://example.invalid/a.xml","http")]
    [TestCase("https://example.invalid/a.xml","https")]
    [TestCase("data:text/xml,%3Ca/%3E","data")]
    [TestCase("jar:file:///x.jar!/a.xml","jar")]
    [TestCase("file:a.xml","file")]
    [TestCase("file:///a.xml","file")]
    [TestCase("file://host/share","file")]
    [TestCase("file://host/share/file.xml","file")]
    public void Rfc3986Schemes_DetectedAndRejected(string input, string expectedScheme)
    {
        XmlPathConfinement.TryGetUriScheme(input, out ReadOnlySpan<char> scheme).ShouldBeTrue();
        scheme.ToString().ShouldBe(expectedScheme);

        XmlVirtualPathResult virt = XmlVirtualPath.Normalize(input);
        virt.IsValid.ShouldBeFalse();
        virt.Status.ShouldBe(XmlVirtualPathStatus.UriScheme);

        string tempRoot = CreateTempDir();
        try
        {
            XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(tempRoot, input);
            res.IsValid.ShouldBeFalse();
            res.Status.ShouldBe(XmlPathConfinementStatus.UriScheme);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Test]
    public void TryGetUriScheme_DoesNotMisclassifyPathColonOrDriveAbsolute()
    {
        XmlPathConfinement.TryGetUriScheme("a/b:c", out _).ShouldBeFalse();
        XmlPathConfinement.TryGetUriScheme(@"a\b:c", out _).ShouldBeFalse();
        XmlPathConfinement.TryGetUriScheme("a?b:c", out _).ShouldBeFalse();
        XmlPathConfinement.TryGetUriScheme("a#b:c", out _).ShouldBeFalse();
        XmlPathConfinement.TryGetUriScheme(@"C:\foo", out _).ShouldBeFalse();
        XmlPathConfinement.TryGetUriScheme("C:/foo", out _).ShouldBeFalse();
    }
    [TestCase("a%2fb.xml")]
    [TestCase("a%2Fb.xml")]
    [TestCase("a%5cb.xml")]
    [TestCase("a%5Cb.xml")]
    [TestCase("%2e/a.xml")]
    [TestCase("%2e%2e/secret.xml")]
    [TestCase("%2E./secret.xml")]
    [TestCase(".%2e/secret.xml")]
    [TestCase("a%2e%2e/secret.xml")]
    [TestCase("a%252fb.xml")]
    [TestCase("a%255cb.xml")]
    [TestCase("a%252eb.xml")]
    [TestCase("a%2500b.xml")]
    [TestCase("a%25252fb.xml")]
    [TestCase("a%00b.xml")]
    [TestCase("a%09b.xml")]
    [TestCase("a%1fb.xml")]
    [TestCase("a%7fb.xml")]
    public void PercentEncodedSpecials_AndDoubleEncoded_Rejected(string input)
    {
        XmlVirtualPathResult virtDefault = XmlVirtualPath.Normalize(input);
        virtDefault.Status.ShouldBe(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl);

        XmlVirtualPathResult virtDecode = XmlVirtualPath.Normalize(input, options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate });
        virtDecode.Status.ShouldBe(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl);

        string tempRoot = CreateTempDir();
        try
        {
            XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(tempRoot, input);
            res.Status.ShouldBe(XmlPathConfinementStatus.PercentEncodedSeparatorOrControl);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Test]
    public void PercentEncodingPolicies_DecodeMalformedAndRejectAll()
    {
        XmlVirtualPath.Normalize("a%20b.xml", options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectAll }).Status.ShouldBe(            XmlVirtualPathStatus.PercentEncodedSeparatorOrControl);

        XmlVirtualPath.Normalize("a%20b.xml", options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate }).NormalizedPath.ShouldBe(            "a b.xml");

        XmlVirtualPath.Normalize("a%2G.xml", options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate }).Status.ShouldBe(            XmlVirtualPathStatus.MalformedPercentEncoding);

        XmlVirtualPath.Normalize("a%2", options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate }).Status.ShouldBe(            XmlVirtualPathStatus.MalformedPercentEncoding);

        XmlVirtualPath.Normalize("a%FF.xml", options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate }).Status.ShouldBe(            XmlVirtualPathStatus.MalformedPercentEncoding);
    }

    [Test]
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
            r1.IsValid.ShouldBeTrue();
            r1.CanonicalPath.ShouldBe(filePath);

            XmlPathConfinementResult r2 = XmlPathConfinement.ResolvePath(tempRoot, "file://localhost/" + relativeUriPath, opts);
            r2.IsValid.ShouldBeTrue();
            r2.CanonicalPath.ShouldBe(filePath);

            XmlPathConfinementResult rRemote = XmlPathConfinement.ResolvePath(tempRoot, "file://remote-host/" + relativeUriPath, opts);
            rRemote.Status.ShouldBe(XmlPathConfinementStatus.RemoteFileAuthority);

            XmlPathConfinementResult rNull = XmlPathConfinement.ResolvePath(tempRoot, "file:///schemas/item%00.xsd", opts);
            rNull.Status.ShouldBe(XmlPathConfinementStatus.PercentEncodedSeparatorOrControl);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Test]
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
            rejected.IsValid.ShouldBeFalse();
            rejected.Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);

            XmlPathConfinementResult resolved = XmlPathConfinement.CanonicalizeRoot(symRoot, XmlSymlinkRootPolicy.ResolveCanonical);
            resolved.IsValid.ShouldBeTrue();
            resolved.CanonicalPath.ShouldBe(realRoot);

            // Ancestor symlink also rejected under Reject and resolved under ResolveCanonical.
            string nestedUnderSym = Path.Combine(symRoot, "nested");
            Directory.CreateDirectory(nestedUnderSym);
            XmlPathConfinement.CanonicalizeRoot(nestedUnderSym, XmlSymlinkRootPolicy.Reject).Status.ShouldBe(                XmlPathConfinementStatus.SymlinkDetected);
            XmlPathConfinement.CanonicalizeRoot(nestedUnderSym, XmlSymlinkRootPolicy.ResolveCanonical).CanonicalPath.ShouldBe(                Path.Combine(realRoot, "nested"));

            // Lexical sym/../other rejected by ValidateAbsolutePath (both Reject and ResolveCanonical with Allow traversal).
            string symDotDot = Path.Combine(symRoot, "..", "other");
            XmlPathConfinement.ValidateAbsolutePath(symDotDot, XmlSymlinkRootPolicy.Reject, rejectParentTraversal: true).IsValid.ShouldBeFalse();
            XmlPathConfinement.ValidateAbsolutePath(symDotDot, XmlSymlinkRootPolicy.ResolveCanonical, rejectParentTraversal: false).Status.ShouldBe(                XmlPathConfinementStatus.ParentTraversal);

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
            innerSymDotDot.IsValid.ShouldBeFalse();
            innerSymDotDot.Status.ShouldBe(XmlPathConfinementStatus.ParentTraversal);
        }
        finally
        {
            DeleteTempDir(baseDir);
        }
    }

    [Test]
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

            XmlPathConfinement.InspectEntryNoFollow(danglingFile).Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            XmlPathConfinement.InspectEntryNoFollow(new FileInfo(danglingFile)).Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            XmlPathConfinement.InspectEntryNoFollow(danglingDir).Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            XmlPathConfinement.InspectEntryNoFollow(new DirectoryInfo(danglingDir)).Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            XmlPathConfinement.ResolvePath(root, "dangling.xml").Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            XmlPathConfinement.ResolvePath(root, "dangling-dir/child.xml").Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            XmlPathConfinement.CanonicalizeRoot(danglingDir, XmlSymlinkRootPolicy.Reject).Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            XmlPathConfinement.CanonicalizeRoot(danglingDir, XmlSymlinkRootPolicy.ResolveCanonical).Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);

            // Plain nonexistent paths (not dangling symlinks) intentionally return Ok from InspectEntryNoFollow.
            string missingPath = Path.Combine(root, "does-not-exist.xml");
            XmlPathConfinement.InspectEntryNoFollow(missingPath).Status.ShouldBe(XmlPathConfinementStatus.Ok);
            XmlPathConfinement.InspectEntryNoFollow(new FileInfo(missingPath)).Status.ShouldBe(XmlPathConfinementStatus.Ok);
        }
        finally
        {
            DeleteTempDir(baseDir);
        }
    }

    [Test]
    public void SymlinkLoops_AndMaxSymlinkHops40_Enforced()
    {
        string baseDir = CreateTempDir();
        string root = Path.Combine(baseDir, "root");
        Directory.CreateDirectory(root);
        try
        {
            XmlPathConfinement.MaxSymlinkHops.ShouldBe(40);

            // Mutual symlink loop: a -> b, b -> a.
            string loopA = Path.Combine(root, "a.xml");
            string loopB = Path.Combine(root, "b.xml");
            if (!TryCreateFileSymlink(loopA, "b.xml") || !TryCreateFileSymlink(loopB, "a.xml"))
                return;

            var allowLinks = new XmlPathConfinementOptions { AllowDescendantSymlinks = true };
            XmlPathConfinement.ResolvePath(root, "a.xml", allowLinks).Status.ShouldBe(XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded);

            // Directory symlink loop on root canonicalization.
            string dirA = Path.Combine(baseDir, "da");
            string dirB = Path.Combine(baseDir, "db");
            if (!TryCreateDirectorySymlink(dirA, dirB) || !TryCreateDirectorySymlink(dirB, dirA))
                return;
            XmlPathConfinement.CanonicalizeRoot(dirA, XmlSymlinkRootPolicy.ResolveCanonical).Status.ShouldBe(                XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded);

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
            ok40.IsValid.ShouldBeTrue();
            ok40.CanonicalPath.ShouldBe(targetFile);

            XmlPathConfinementResult fail41 = XmlPathConfinement.ResolvePath(root, $"hop{XmlPathConfinement.MaxSymlinkHops + 1}.xml", allowLinks);
            fail41.Status.ShouldBe(XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded);
        }
        finally
        {
            DeleteTempDir(baseDir);
        }
    }

    [Test]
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
            XmlPathConfinement.IsWithinRoot(secret, root).ShouldBeFalse();
            XmlPathConfinement.ResolvePath(root, secret, new XmlPathConfinementOptions { AllowAbsolutePathsWithinRoot = true, AllowBackslashes = OperatingSystem.IsWindows() }).Status.ShouldBe(                XmlPathConfinementStatus.EscapesRoot);

            string link = Path.Combine(root, "esc.xml");
            if (!TryCreateFileSymlink(link, secret))
                return;
            XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(root, "esc.xml");
            res.Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            res.OffendingSegment.ShouldBe("esc.xml");
            res.OffendingSegment!.ShouldNotContain(baseDir,Shouldly.Case.Sensitive);
        }
        finally
        {
            DeleteTempDir(baseDir);
        }
    }

    [Test]
    public void VirtualPath_EnforcesConstraintsAndNormalizesValidReferences()
    {
        XmlVirtualPath.Normalize(null).Status.ShouldBe(XmlVirtualPathStatus.EmptyPath);
        XmlVirtualPath.Normalize(@"a\b.xml").Status.ShouldBe(XmlVirtualPathStatus.BackslashProhibited);
        XmlVirtualPath.Normalize("/a/b.xml").Status.ShouldBe(XmlVirtualPathStatus.AbsolutePath);
        XmlVirtualPath.Normalize("a//b.xml").Status.ShouldBe(XmlVirtualPathStatus.EmptySegment);
        XmlVirtualPath.Normalize("a/b/").Status.ShouldBe(XmlVirtualPathStatus.EmptySegment);
        XmlVirtualPath.Normalize("./a.xml").Status.ShouldBe(XmlVirtualPathStatus.DotSegmentProhibited);
        XmlVirtualPath.Normalize("a/../b.xml").Status.ShouldBe(XmlVirtualPathStatus.ParentTraversal);
        XmlVirtualPath.Normalize("a.xml?x=1").Status.ShouldBe(XmlVirtualPathStatus.QueryProhibited);
        XmlVirtualPath.Normalize("a.xml#s1").Status.ShouldBe(XmlVirtualPathStatus.FragmentProhibited);
        XmlVirtualPath.Normalize("a/b:c.xml", options: new XmlVirtualPathOptions { RejectColonInSegments = true }).Status.ShouldBe(XmlVirtualPathStatus.ColonInSegment);
        XmlVirtualPath.Normalize("abcdef.xml", options: new XmlVirtualPathOptions { MaxLength = 5 }).Status.ShouldBe(XmlVirtualPathStatus.PathTooLong);
        XmlVirtualPath.Normalize("a/b/c.xml", options: new XmlVirtualPathOptions { MaxSegments = 2 }).Status.ShouldBe(XmlVirtualPathStatus.TooManySegments);

        XmlVirtualPathResult ok = XmlVirtualPath.Normalize(
            "../chap2/index.xhtml#top",
            baseDirectory: "OEBPS/chap1",
            options: new XmlVirtualPathOptions
            {
                AllowDotSegments = true,
                AllowParentTraversalWithinBase = true,
                AllowFragment = true,
            });
        ok.IsValid.ShouldBeTrue();
        ok.NormalizedPath.ShouldBe("OEBPS/chap2/index.xhtml");
        ok.Fragment.ShouldBe("top");
        XmlVirtualPath.GetDirectory(ok.NormalizedPath!).ShouldBe("OEBPS/chap2");

        XmlVirtualPathResult fragOnly = XmlVirtualPath.Normalize(
            "#sec1",
            options: new XmlVirtualPathOptions { AllowFragment = true, AllowEmptyPathWithFragment = true });
        fragOnly.IsValid.ShouldBeTrue();
        fragOnly.NormalizedPath.ShouldBe(string.Empty);
        fragOnly.Fragment.ShouldBe("sec1");
    }
    [TestCase("\uD800%2fsecret.xml")]
    [TestCase("\uD800%00")]
    [TestCase("\uD800/%2e")]
    public void LoneHighSurrogate_DoesNotBypassValidation(string input)
    {
        XmlVirtualPathResult res = XmlVirtualPath.Normalize(
            input,
            options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate });
        res.IsValid.ShouldBeFalse();
        res.Status.ShouldBe(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl);
    }

    [Test]
    public void FileUri_LoneSurrogate_NestedScheme_DriveRelative_RejectAll_AndUncVariants()
    {
        string tempRoot = CreateTempDir();
        try
        {
            var opts = new XmlPathConfinementOptions { AllowFileUri = true, AllowAbsolutePathsWithinRoot = true };

            XmlPathConfinement.ResolvePath(tempRoot, "file:///a/\uD800%2fsecret", opts).IsValid.ShouldBeFalse();
            XmlPathConfinement.ResolvePath(tempRoot, "file:http://evil", opts).Status.ShouldBe(XmlPathConfinementStatus.UriScheme);
            XmlPathConfinement.ResolvePath(tempRoot, "file:C:foo", opts).Status.ShouldBe(XmlPathConfinementStatus.DrivePrefix);

            var rejectAllOpts = opts with { PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectAll };
            XmlPathConfinement.ResolvePath(tempRoot, "file:///a%20b.xml", rejectAllOpts).Status.ShouldBe(                XmlPathConfinementStatus.PercentEncodedSeparatorOrControl);

            foreach (string unc in new[] { "file:////server/share", "file://localhost//server/share", @"file:///\\server\share" })
            {
                XmlPathConfinement.IsUncOrRemotePath(unc).ShouldBeTrue();
                XmlPathConfinement.ResolvePath(tempRoot, unc, opts).IsValid.ShouldBeFalse();
            }
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Test]
    public void LiteralHash_PreservesFilenameAndValidatesAfterHash()
    {
        var opts = new XmlVirtualPathOptions { AllowLiteralHash = true };
        XmlVirtualPathResult valid = XmlVirtualPath.Normalize("dir/file#v2.txt", options: opts);
        valid.IsValid.ShouldBeTrue();
        valid.NormalizedPath.ShouldBe("dir/file#v2.txt");
        valid.Fragment.ShouldBeNull();

        XmlVirtualPathResult traversal = XmlVirtualPath.Normalize("dir/file#../../etc/passwd", options: opts);
        traversal.IsValid.ShouldBeFalse();
        traversal.Status.ShouldBe(XmlVirtualPathStatus.ParentTraversal);
    }
    [TestCase("a%25%32%66b.xml")]
    [TestCase("a%252525252525252525252525252525252fb.xml")]
    public void MixedAndDeepMultiEncoded_RejectedFailClosed(string input)
    {
        XmlVirtualPath.Normalize(input).Status.ShouldBe(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl);
        XmlVirtualPath.Normalize(input, options: new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate }).Status.ShouldBe(            XmlVirtualPathStatus.PercentEncodedSeparatorOrControl);
    }

    [Test]
    public void MultiEncodedSafeSpace_StillAllowed()
    {
        XmlVirtualPath.Normalize("a%2520b.xml").IsValid.ShouldBeTrue();
        XmlVirtualPath.Normalize("100%25done.xml").IsValid.ShouldBeTrue();
    }

    [Test]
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

        benignReject.IsValid.ShouldBeTrue();
        benignReject.NormalizedPath.ShouldBe(benign4Kb);
        (allocReject < 512 * 1024).ShouldBeTrue($"Expected O(N) allocation (<512 KiB) for 4 KB %2520-dense path, observed {allocReject} bytes.");

        long beforeDecode = GC.GetAllocatedBytesForCurrentThread();
        XmlVirtualPathResult benignDecode = XmlVirtualPath.Normalize(benign4Kb, options: decodeOpts);
        long allocDecode = GC.GetAllocatedBytesForCurrentThread() - beforeDecode;

        benignDecode.IsValid.ShouldBeTrue();
        benignDecode.NormalizedPath.ShouldBe(expectedDecoded);
        (allocDecode < 512 * 1024).ShouldBeTrue($"Expected O(N) decode allocation (<512 KiB) for 4 KB %2520-dense path, observed {allocDecode} bytes.");

        long beforeBuried = GC.GetAllocatedBytesForCurrentThread();
        XmlVirtualPathResult buriedReject = XmlVirtualPath.Normalize(buriedTraversal4Kb, options: rejectOpts);
        long allocBuried = GC.GetAllocatedBytesForCurrentThread() - beforeBuried;

        buriedReject.IsValid.ShouldBeFalse();
        buriedReject.Status.ShouldBe(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl);
        (allocBuried < 512 * 1024).ShouldBeTrue($"Expected O(N) rejection allocation (<512 KiB), observed {allocBuried} bytes.");

        XmlVirtualPathResult buriedDecode = XmlVirtualPath.Normalize(buriedTraversal4Kb, options: decodeOpts);
        buriedDecode.IsValid.ShouldBeFalse();
        buriedDecode.Status.ShouldBe(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl);

        XmlVirtualPathResult buriedMixed = XmlVirtualPath.Normalize(buriedMixed4Kb, options: decodeOpts);
        buriedMixed.IsValid.ShouldBeFalse();
        buriedMixed.Status.ShouldBe(XmlVirtualPathStatus.PercentEncodedSeparatorOrControl);
    }

    [Test]
    public void PercentDecodedFileHostShare_RespectsAllowFileUriClassification()
    {
        var decodeDefault = new XmlVirtualPathOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate };
        var decodeAllowFile = decodeDefault with { AllowFileUri = true };

        XmlVirtualPath.Normalize("%66ile://host/share", options: decodeDefault).Status.ShouldBe(XmlVirtualPathStatus.UriScheme);
        XmlVirtualPath.Normalize("%66ile://host/share", options: decodeAllowFile).Status.ShouldBe(XmlVirtualPathStatus.UncPath);

        string tempRoot = CreateTempDir();
        try
        {
            var confDefault = new XmlPathConfinementOptions { PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate };
            var confAllowFile = confDefault with { AllowFileUri = true };

            XmlPathConfinement.ResolvePath(tempRoot, "%66ile://host/share", confDefault).Status.ShouldBe(XmlPathConfinementStatus.UriScheme);
            XmlPathConfinement.ResolvePath(tempRoot, "%66ile://host/share", confAllowFile).Status.ShouldBe(XmlPathConfinementStatus.RemoteFileAuthority);
        }
        finally
        {
            DeleteTempDir(tempRoot);
        }
    }

    [Test]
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
            XmlPathConfinement.ResolvePath(realRoot, symEscapeAttempt, catalogLikeOpts).Status.ShouldBe(                XmlPathConfinementStatus.ParentTraversal);

            var strictAbsOpts = new XmlPathConfinementOptions { AllowAbsolutePathsWithinRoot = true, AllowBackslashes = OperatingSystem.IsWindows() };
            XmlPathConfinement.ResolvePath(realRoot, Path.Combine(baseDir, "other", "..", "root", "ok.xml"), strictAbsOpts).Status.ShouldBe(                XmlPathConfinementStatus.ParentTraversal);
            XmlPathConfinement.ResolvePath(realRoot, Path.Combine(baseDir, ".", "root", "ok.xml"), strictAbsOpts).Status.ShouldBe(                XmlPathConfinementStatus.InvalidSegment);
            XmlPathConfinement.ResolvePath(realRoot, baseDir + "//root/ok.xml", strictAbsOpts).Status.ShouldBe(                XmlPathConfinementStatus.InvalidSegment);
        }
        finally
        {
            DeleteTempDir(baseDir);
        }
    }

    [Test]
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
            ok.IsValid.ShouldBeTrue();
            ok.CanonicalPath.ShouldBe(Path.Combine(realParent, "does-not-exist-yet"));

            XmlPathConfinement.CanonicalizeRoot(danglingLeaf, XmlSymlinkRootPolicy.ResolveCanonical, requireExists: false).Status.ShouldBe(                XmlPathConfinementStatus.SymlinkDetected);
            XmlPathConfinement.CanonicalizeRoot(Path.Combine(danglingLeaf, "child"), XmlSymlinkRootPolicy.ResolveCanonical, requireExists: false).Status.ShouldBe(                XmlPathConfinementStatus.SymlinkDetected);
            XmlPathConfinement.CanonicalizeRoot(fileLeaf, XmlSymlinkRootPolicy.ResolveCanonical, requireExists: false).Status.ShouldBe(                XmlPathConfinementStatus.SymlinkDetected);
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
