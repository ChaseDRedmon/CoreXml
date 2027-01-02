using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class XmlPathConfinementWalkTests
{
    [Test]
    public void WalkConfinedFiles_NestedTree_YieldsNormalizedRelativePathsAndExactDepths()
    {
        string tempRoot = CreateTempDirectory("walk-nested");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "a", "b"));
            File.WriteAllText(Path.Combine(tempRoot, "root.xml"), "<r/>");
            File.WriteAllText(Path.Combine(tempRoot, "a", "mid.xml"), "<m/>");
            File.WriteAllText(Path.Combine(tempRoot, "a", "b", "leaf.xml"), "<l/>");

            XmlPathConfinementResult canonical = XmlPathConfinement.CanonicalizeRoot(tempRoot, XmlSymlinkRootPolicy.ResolveCanonical);
            canonical.IsValid.ShouldBeTrue();

            var found = new Dictionary<string, XmlConfinedFileEntry>(StringComparer.Ordinal);
            XmlPathConfinementResult result = XmlPathConfinement.WalkConfinedFiles(
                canonical.CanonicalPath!,
                entry => found.Add(entry.RelativePath, entry));

            result.IsValid.ShouldBeTrue();
            result.Status.ShouldBe(XmlPathConfinementStatus.Ok);
            found.Count.ShouldBe(3);

            found["root.xml"].Depth.ShouldBe(0);
            found["a/mid.xml"].Depth.ShouldBe(1);
            found["a/b/leaf.xml"].Depth.ShouldBe(2);
            found["a/b/leaf.xml"].FileInfo.Name.ShouldBe("leaf.xml");
            XmlPathConfinement.IsWithinRoot(found["a/b/leaf.xml"].FullPath, canonical.CanonicalPath!).ShouldBeTrue();
        }
        finally
        {
            DeleteDirectorySafe(tempRoot);
        }
    }

    [Test]
    public void WalkConfinedFiles_LiveAndDanglingSymlinks_RejectPolicy_FailsClosedWithSymlinkDetected()
    {
        string tempParent = CreateTempDirectory("walk-sym-reject");
        string rootDir = Path.Combine(tempParent, "root");
        string outsideDir = Path.Combine(tempParent, "outside");
        Directory.CreateDirectory(rootDir);
        Directory.CreateDirectory(outsideDir);

        try
        {
            string outsideFile = Path.Combine(outsideDir, "secret.xml");
            File.WriteAllText(outsideFile, "<secret/>");
            File.WriteAllText(Path.Combine(rootDir, "ok.xml"), "<ok/>");

            XmlPathConfinementResult canonical = XmlPathConfinement.CanonicalizeRoot(rootDir, XmlSymlinkRootPolicy.ResolveCanonical);
            canonical.IsValid.ShouldBeTrue();
            string canonicalRoot = canonical.CanonicalPath!;

            // Live file symlink -> SymlinkDetected.
            string liveFileLink = Path.Combine(canonicalRoot, "live-file.xml");
            File.CreateSymbolicLink(liveFileLink, outsideFile);
            XmlPathConfinementResult res1 = XmlPathConfinement.WalkConfinedFiles(canonicalRoot, _ => { });
            res1.Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            res1.OffendingSegment.ShouldBe("live-file.xml");
            File.Delete(liveFileLink);

            // Live directory symlink -> SymlinkDetected.
            string liveDirLink = Path.Combine(canonicalRoot, "live-dir");
            Directory.CreateSymbolicLink(liveDirLink, outsideDir);
            XmlPathConfinementResult res2 = XmlPathConfinement.WalkConfinedFiles(canonicalRoot, _ => { });
            res2.Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            res2.OffendingSegment.ShouldBe("live-dir");
            DeleteDirectorySymlink(liveDirLink);

            // Dangling file symlink -> MUST return SymlinkDetected, never VanishedEntry.
            string danglingFileLink = Path.Combine(canonicalRoot, "dangling-file.xml");
            File.CreateSymbolicLink(danglingFileLink, Path.Combine(outsideDir, "does-not-exist.xml"));
            XmlPathConfinementResult res3 = XmlPathConfinement.WalkConfinedFiles(canonicalRoot, _ => { });
            res3.Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            res3.OffendingSegment.ShouldBe("dangling-file.xml");
            File.Delete(danglingFileLink);

            // Dangling directory symlink -> MUST return SymlinkDetected, never VanishedEntry.
            string danglingDirLink = Path.Combine(canonicalRoot, "dangling-dir");
            Directory.CreateSymbolicLink(danglingDirLink, Path.Combine(outsideDir, "does-not-exist-dir"));
            XmlPathConfinementResult res4 = XmlPathConfinement.WalkConfinedFiles(canonicalRoot, _ => { });
            res4.Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            res4.OffendingSegment.ShouldBe("dangling-dir");
            DeleteDirectorySymlink(danglingDirLink);

            // Root itself being a symlink -> SymlinkDetected (even under Skip policy).
            string symRoot = Path.Combine(tempParent, "sym-root");
            Directory.CreateSymbolicLink(symRoot, rootDir);
            XmlPathConfinementResult res5 = XmlPathConfinement.WalkConfinedFiles(
                symRoot,
                _ => { },
                new XmlDirectoryWalkOptions { SymlinkPolicy = XmlConfinedWalkPolicy.Skip });
            res5.Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            DeleteDirectorySymlink(symRoot);
        }
        finally
        {
            DeleteDirectorySafe(tempParent);
        }
    }

    [Test]
    public void WalkConfinedFiles_LiveAndDanglingSymlinks_SkipPolicy_SkipsLinksWithoutFollowing()
    {
        string tempParent = CreateTempDirectory("walk-sym-skip");
        string rootDir = Path.Combine(tempParent, "root");
        string subDir = Path.Combine(rootDir, "sub");
        string outsideDir = Path.Combine(tempParent, "outside");
        Directory.CreateDirectory(subDir);
        Directory.CreateDirectory(outsideDir);

        try
        {
            string outsideFile = Path.Combine(outsideDir, "secret.xml");
            File.WriteAllText(outsideFile, "<secret/>");
            File.WriteAllText(Path.Combine(rootDir, "a.xml"), "<a/>");
            File.WriteAllText(Path.Combine(subDir, "b.xml"), "<b/>");

            XmlPathConfinementResult canonical = XmlPathConfinement.CanonicalizeRoot(rootDir, XmlSymlinkRootPolicy.ResolveCanonical);
            canonical.IsValid.ShouldBeTrue();
            string canonicalRoot = canonical.CanonicalPath!;

            File.CreateSymbolicLink(Path.Combine(canonicalRoot, "link-file.xml"), outsideFile);
            Directory.CreateSymbolicLink(Path.Combine(canonicalRoot, "link-dir"), outsideDir);
            File.CreateSymbolicLink(Path.Combine(canonicalRoot, "dangling-file.xml"), Path.Combine(outsideDir, "missing.xml"));
            Directory.CreateSymbolicLink(Path.Combine(canonicalRoot, "dangling-dir"), Path.Combine(outsideDir, "missing-dir"));

            var yielded = new List<string>();
            XmlPathConfinementResult result = XmlPathConfinement.WalkConfinedFiles(
                canonicalRoot,
                entry => yielded.Add(entry.RelativePath),
                new XmlDirectoryWalkOptions { SymlinkPolicy = XmlConfinedWalkPolicy.Skip });

            result.IsValid.ShouldBeTrue();
            yielded.Sort(StringComparer.Ordinal);
            yielded.ShouldBe(["a.xml", "sub/b.xml"]);
        }
        finally
        {
            DeleteDirectorySafe(tempParent);
        }
    }

    [Test]
    public void WalkConfinedFiles_ToctouVanishedAndSwappedEntries_HonorsRejectAndSkipPolicies()
    {
        string tempParent = CreateTempDirectory("walk-toctou");
        string rootDir = Path.Combine(tempParent, "root");
        string subDir = Path.Combine(rootDir, "sub");
        string outsideDir = Path.Combine(tempParent, "outside");
        Directory.CreateDirectory(subDir);
        Directory.CreateDirectory(outsideDir);

        try
        {
            string keepFile = Path.Combine(rootDir, "keep.xml");
            string subFile = Path.Combine(subDir, "target.xml");
            string secretFile = Path.Combine(outsideDir, "secret.xml");
            File.WriteAllText(keepFile, "<k/>");
            File.WriteAllText(subFile, "<t/>");
            File.WriteAllText(secretFile, "<s/>");

            XmlPathConfinementResult canonical = XmlPathConfinement.CanonicalizeRoot(rootDir, XmlSymlinkRootPolicy.ResolveCanonical);
            canonical.IsValid.ShouldBeTrue();
            string canonicalRoot = canonical.CanonicalPath!;

            // 1. File vanishes before inspection: Reject -> VanishedEntry, Skip -> Ok (skips vanished file).
            XmlPathConfinementResult vanishFileReject = XmlPathConfinement.WalkConfinedFiles(
                canonicalRoot,
                _ => { },
                new XmlDirectoryWalkOptions
                {
                    VanishedEntryPolicy = XmlConfinedWalkPolicy.Reject,
                    OnEntryInspecting = fsi =>
                    {
                        if (string.Equals(fsi.Name, "target.xml", StringComparison.Ordinal) && File.Exists(subFile))
                            File.Delete(subFile);
                    },
                });
            vanishFileReject.Status.ShouldBe(XmlPathConfinementStatus.VanishedEntry);
            File.WriteAllText(subFile, "<t/>");

            var afterSkipVanishedFile = new List<string>();
            XmlPathConfinementResult vanishFileSkip = XmlPathConfinement.WalkConfinedFiles(
                canonicalRoot,
                entry => afterSkipVanishedFile.Add(entry.RelativePath),
                new XmlDirectoryWalkOptions
                {
                    VanishedEntryPolicy = XmlConfinedWalkPolicy.Skip,
                    OnEntryInspecting = fsi =>
                    {
                        if (string.Equals(fsi.Name, "target.xml", StringComparison.Ordinal) && File.Exists(subFile))
                            File.Delete(subFile);
                    },
                });
            vanishFileSkip.IsValid.ShouldBeTrue();
            afterSkipVanishedFile.ShouldBe(["keep.xml"]);
            File.WriteAllText(subFile, "<t/>");

            // 2. Queued subdirectory vanishes before entering: Reject -> VanishedEntry, Skip -> Ok.
            XmlPathConfinementResult vanishDirReject = XmlPathConfinement.WalkConfinedFiles(
                canonicalRoot,
                _ => { },
                new XmlDirectoryWalkOptions
                {
                    VanishedEntryPolicy = XmlConfinedWalkPolicy.Reject,
                    OnDirectoryEntering = dir =>
                    {
                        if (string.Equals(dir.Name, "sub", StringComparison.Ordinal) && Directory.Exists(subDir))
                            Directory.Delete(subDir, recursive: true);
                    },
                });
            vanishDirReject.Status.ShouldBe(XmlPathConfinementStatus.VanishedEntry);
            Directory.CreateDirectory(subDir);
            File.WriteAllText(subFile, "<t/>");

            var afterSkipVanishedDir = new List<string>();
            XmlPathConfinementResult vanishDirSkip = XmlPathConfinement.WalkConfinedFiles(
                canonicalRoot,
                entry => afterSkipVanishedDir.Add(entry.RelativePath),
                new XmlDirectoryWalkOptions
                {
                    VanishedEntryPolicy = XmlConfinedWalkPolicy.Skip,
                    OnDirectoryEntering = dir =>
                    {
                        if (string.Equals(dir.Name, "sub", StringComparison.Ordinal) && Directory.Exists(subDir))
                            Directory.Delete(subDir, recursive: true);
                    },
                });
            vanishDirSkip.IsValid.ShouldBeTrue();
            afterSkipVanishedDir.ShouldBe(["keep.xml"]);
            Directory.CreateDirectory(subDir);
            File.WriteAllText(subFile, "<t/>");

            // 3. File swapped for symlink before inspection: Reject -> SymlinkDetected, Skip -> Ok.
            XmlPathConfinementResult swapFileReject = XmlPathConfinement.WalkConfinedFiles(
                canonicalRoot,
                _ => { },
                new XmlDirectoryWalkOptions
                {
                    SymlinkPolicy = XmlConfinedWalkPolicy.Reject,
                    OnEntryInspecting = fsi =>
                    {
                        if (string.Equals(fsi.Name, "target.xml", StringComparison.Ordinal) && File.Exists(subFile))
                        {
                            File.Delete(subFile);
                            File.CreateSymbolicLink(subFile, secretFile);
                        }
                    },
                });
            swapFileReject.Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            File.Delete(subFile);
            File.WriteAllText(subFile, "<t/>");

            var afterSkipSwappedFile = new List<string>();
            XmlPathConfinementResult swapFileSkip = XmlPathConfinement.WalkConfinedFiles(
                canonicalRoot,
                entry => afterSkipSwappedFile.Add(entry.RelativePath),
                new XmlDirectoryWalkOptions
                {
                    SymlinkPolicy = XmlConfinedWalkPolicy.Skip,
                    OnEntryInspecting = fsi =>
                    {
                        if (string.Equals(fsi.Name, "target.xml", StringComparison.Ordinal) && File.Exists(subFile))
                        {
                            File.Delete(subFile);
                            File.CreateSymbolicLink(subFile, secretFile);
                        }
                    },
                });
            swapFileSkip.IsValid.ShouldBeTrue();
            afterSkipSwappedFile.ShouldBe(["keep.xml"]);
            File.Delete(subFile);
            File.WriteAllText(subFile, "<t/>");

            // 4. Queued subdirectory swapped for symlink before entering: Reject -> SymlinkDetected, Skip -> Ok without traversing outsideDir.
            XmlPathConfinementResult swapDirReject = XmlPathConfinement.WalkConfinedFiles(
                canonicalRoot,
                _ => { },
                new XmlDirectoryWalkOptions
                {
                    SymlinkPolicy = XmlConfinedWalkPolicy.Reject,
                    OnDirectoryEntering = dir =>
                    {
                        if (string.Equals(dir.Name, "sub", StringComparison.Ordinal) && Directory.Exists(subDir))
                        {
                            Directory.Delete(subDir, recursive: true);
                            Directory.CreateSymbolicLink(subDir, outsideDir);
                        }
                    },
                });
            swapDirReject.Status.ShouldBe(XmlPathConfinementStatus.SymlinkDetected);
            DeleteDirectorySymlink(subDir);
            Directory.CreateDirectory(subDir);
            File.WriteAllText(subFile, "<t/>");

            var afterSkipSwappedDir = new List<string>();
            XmlPathConfinementResult swapDirSkip = XmlPathConfinement.WalkConfinedFiles(
                canonicalRoot,
                entry => afterSkipSwappedDir.Add(entry.RelativePath),
                new XmlDirectoryWalkOptions
                {
                    SymlinkPolicy = XmlConfinedWalkPolicy.Skip,
                    OnDirectoryEntering = dir =>
                    {
                        if (string.Equals(dir.Name, "sub", StringComparison.Ordinal) && Directory.Exists(subDir))
                        {
                            Directory.Delete(subDir, recursive: true);
                            Directory.CreateSymbolicLink(subDir, outsideDir);
                        }
                    },
                });
            swapDirSkip.IsValid.ShouldBeTrue();
            afterSkipSwappedDir.ShouldBe(["keep.xml"]);
            DeleteDirectorySymlink(subDir);
        }
        finally
        {
            DeleteDirectorySafe(tempParent);
        }
    }

    [Test]
    public void WalkConfinedFiles_MaxDepth_MatchesS1000DBoundarySemantics()
    {
        string tempRoot = CreateTempDirectory("walk-depth");
        try
        {
            string current = tempRoot;
            for (int i = 1; i <= 32; i++)
                current = Path.Combine(current, $"d{i}");
            Directory.CreateDirectory(current);
            File.WriteAllText(Path.Combine(current, "deep.xml"), "<d/>");

            XmlPathConfinementResult canonical = XmlPathConfinement.CanonicalizeRoot(tempRoot, XmlSymlinkRootPolicy.ResolveCanonical);
            canonical.IsValid.ShouldBeTrue();

            // Depth 32 with MaxDepth = 32 succeeds.
            int observedDepth = -1;
            XmlPathConfinementResult ok = XmlPathConfinement.WalkConfinedFiles(
                canonical.CanonicalPath!,
                entry => observedDepth = entry.Depth,
                new XmlDirectoryWalkOptions { MaxDepth = 32 });
            ok.IsValid.ShouldBeTrue();
            observedDepth.ShouldBe(32);

            // Adding a 33rd subdirectory fails with MaxDepthExceeded under MaxDepth = 32.
            Directory.CreateDirectory(Path.Combine(current, "d33"));
            XmlPathConfinementResult tooDeep = XmlPathConfinement.WalkConfinedFiles(
                canonical.CanonicalPath!,
                _ => { },
                new XmlDirectoryWalkOptions { MaxDepth = 32 });
            tooDeep.Status.ShouldBe(XmlPathConfinementStatus.MaxDepthExceeded);
            tooDeep.OffendingSegment.ShouldBe("d33");
        }
        finally
        {
            DeleteDirectorySafe(tempRoot);
        }
    }

    [Test]
    public void WalkConfinedFiles_MaxEntries_EnforcesExactBoundary()
    {
        string tempRoot = CreateTempDirectory("walk-entries");
        try
        {
            File.WriteAllText(Path.Combine(tempRoot, "1.xml"), "<a/>");
            File.WriteAllText(Path.Combine(tempRoot, "2.xml"), "<b/>");
            File.WriteAllText(Path.Combine(tempRoot, "3.xml"), "<c/>");

            XmlPathConfinementResult canonical = XmlPathConfinement.CanonicalizeRoot(tempRoot, XmlSymlinkRootPolicy.ResolveCanonical);
            canonical.IsValid.ShouldBeTrue();

            int countExact = 0;
            XmlPathConfinementResult ok = XmlPathConfinement.WalkConfinedFiles(
                canonical.CanonicalPath!,
                _ => countExact++,
                new XmlDirectoryWalkOptions { MaxEntries = 3 });
            ok.IsValid.ShouldBeTrue();
            countExact.ShouldBe(3);

            int countOver = 0;
            XmlPathConfinementResult exceeded = XmlPathConfinement.WalkConfinedFiles(
                canonical.CanonicalPath!,
                _ => countOver++,
                new XmlDirectoryWalkOptions { MaxEntries = 2 });
            exceeded.Status.ShouldBe(XmlPathConfinementStatus.MaxEntriesExceeded);
            countOver.ShouldBe(2);
        }
        finally
        {
            DeleteDirectorySafe(tempRoot);
        }
    }

    [Test]
    public void WalkConfinedFiles_InvalidArgumentsAndRoots_ReturnExpectedFailuresOrThrow()
    {
        string tempRoot = CreateTempDirectory("walk-args");
        try
        {
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() =>
                XmlPathConfinement.WalkConfinedFiles(tempRoot, null!));

            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
                XmlPathConfinement.WalkConfinedFiles(tempRoot, _ => { }, new XmlDirectoryWalkOptions { MaxDepth = -1 }));

            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
                XmlPathConfinement.WalkConfinedFiles(tempRoot, _ => { }, new XmlDirectoryWalkOptions { MaxEntries = -1 }));

            XmlPathConfinement.WalkConfinedFiles(string.Empty, _ => { }).Status.ShouldBe(XmlPathConfinementStatus.EmptyPath);
            XmlPathConfinement.WalkConfinedFiles(Path.Combine(tempRoot, "does-not-exist"), _ => { }).Status.ShouldBe(XmlPathConfinementStatus.RootNotFound);
            XmlPathConfinement.WalkConfinedFiles("bad\0root", _ => { }).Status.ShouldBe(XmlPathConfinementStatus.ControlCharacter);
            XmlPathConfinement.WalkConfinedFiles("\\\\server\\share", _ => { }).Status.ShouldBe(XmlPathConfinementStatus.UncPath);
        }
        finally
        {
            DeleteDirectorySafe(tempRoot);
        }
    }

    [Test]
    public void WalkConfinedFiles_CancellationAndCallerExceptions_PropagateUntouched()
    {
        string tempRoot = CreateTempDirectory("walk-cancel");
        try
        {
            File.WriteAllText(Path.Combine(tempRoot, "1.xml"), "<a/>");
            File.WriteAllText(Path.Combine(tempRoot, "2.xml"), "<b/>");

            XmlPathConfinementResult canonical = XmlPathConfinement.CanonicalizeRoot(tempRoot, XmlSymlinkRootPolicy.ResolveCanonical);
            canonical.IsValid.ShouldBeTrue();

            using var preCanceled = new CancellationTokenSource();
            preCanceled.Cancel();
            Should.Throw<OperationCanceledException>(() =>
                XmlPathConfinement.WalkConfinedFiles(canonical.CanonicalPath!, _ => { }, cancellationToken: preCanceled.Token));

            using var midWalk = new CancellationTokenSource();
            Should.Throw<OperationCanceledException>(() =>
                XmlPathConfinement.WalkConfinedFiles(
                    canonical.CanonicalPath!,
                    _ => midWalk.Cancel(),
                    cancellationToken: midWalk.Token));

            ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() =>
                XmlPathConfinement.WalkConfinedFiles(
                    canonical.CanonicalPath!,
                    _ => throw new InvalidDataException("caller-error")));
        }
        finally
        {
            DeleteDirectorySafe(tempRoot);
        }
    }

    private static string CreateTempDirectory(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"corexml-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectorySafe(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    private static void DeleteDirectorySymlink(string path)
    {
        if (OperatingSystem.IsWindows())
            Directory.Delete(path);
        else
            File.Delete(path);
    }
}
