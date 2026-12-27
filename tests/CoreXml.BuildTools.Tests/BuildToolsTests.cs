using System.Text;
using CoreXml;
using CoreXml.BuildTools;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.BuildTools.Tests;

public sealed class BuildToolsTests
{
    private const string SampleDirectoryPackagesProps =
        "<?xml version='1.0' encoding='utf-8'?>\r\n" +
        "<!-- Central package versions: do not touch -->\r\n" +
        "<Project>\r\n" +
        "  <PropertyGroup>\r\n" +
        "    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\r\n" +
        "    <BasePkgVersion>1.2.3</BasePkgVersion>\r\n" +
        "  </PropertyGroup>\r\n" +
        "  <ItemGroup>\r\n" +
        "    <PackageVersion Include=\"Foo.Bar\" Version='1.0.0' />\r\n" +
        "    <PackageVersion Include=\"Baz.Qux\" Version=\"$(BasePkgVersion)\" Condition=\"'$(TargetFramework)' == 'net10.0'\" />\r\n" +
        "  </ItemGroup>\r\n" +
        "</Project>\r\n";

    [Test]
    public void MsBuildProjectEditor_DirectoryPackagesProps_preserves_untouched_bytes_and_expressions()
    {
        byte[] source = Encoding.UTF8.GetBytes(SampleDirectoryPackagesProps);
        MsBuildProjectEditor editor = MsBuildProjectEditor.Parse(source);

        editor.IsDirectoryPackagesProps.ShouldBeTrue();
        editor.GetPackageVersions().Count.ShouldBe(2);
        editor.GetPackageVersions()[1].Version.ShouldBe("$(BasePkgVersion)");
        editor.GetPackageVersions()[1].Condition.ShouldBe("'$(TargetFramework)' == 'net10.0'");

        editor.SetPackageVersion("Foo.Bar", "2.5.0");
        byte[] patched = editor.ToUtf8Bytes();
        string patchedText = Encoding.UTF8.GetString(patched);

        string expected = SampleDirectoryPackagesProps.Replace("Version='1.0.0'", "Version='2.5.0'", StringComparison.Ordinal);
        patchedText.ShouldBe(expected);

        // Oracle equivalence check
        var xdoc = XDocument.Parse(patchedText, LoadOptions.PreserveWhitespace);
        (xdoc.Descendants("PackageVersion").First().Attribute("Version")?.Value).ShouldBe("2.5.0");
    }

    [Test]
    public void MsBuildProjectEditor_Csproj_handles_properties_refs_imports_and_never_executes_targets()
    {
        const string csproj = """
            <Project Sdk="Microsoft.NET.Sdk">
              <!-- Keep comment &amp; order -->
              <Import Project="$(MSBuildThisFileDirectory)common.props" Condition="Exists('$(MSBuildThisFileDirectory)common.props')" />
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Alpha" Version="1.0.0" />
                <PackageReference Include="Beta">
                  <Version>3.0.0</Version>
                </PackageReference>
                <ProjectReference Include="sub/Lib.csproj" />
              </ItemGroup>
              <Target Name="Evil">
                <Exec Command="echo should-never-run" />
              </Target>
            </Project>
            """;

        string tempRoot = CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "src", "app", "sub"));
            File.WriteAllText(Path.Combine(tempRoot, "src", "app", "common.props"), "<Project />");
            File.WriteAllText(Path.Combine(tempRoot, "src", "app", "sub", "Lib.csproj"), "<Project />");

            var policy = new BuildPathContainmentPolicy(tempRoot);
            MsBuildProjectEditor editor = MsBuildProjectEditor.Parse(csproj);

            editor.GetProperties().Select(static p => p.Name).ToArray().ShouldBe(["TargetFramework", "Nullable"]);
            IReadOnlyList<BuildPathValidationResult> imports = editor.ValidateImports(policy, "src/app");
            imports.ShouldHaveSingleItem();
            imports[0].IsAllowed.ShouldBeTrue();

            IReadOnlyList<BuildPathValidationResult> projRefs = editor.ValidateProjectReferences(policy, "src/app");
            projRefs.ShouldHaveSingleItem();
            projRefs[0].IsAllowed.ShouldBeTrue();

            editor.SetPackageReferenceVersion("Alpha", "1.1.0");
            editor.SetPackageReferenceVersion("Beta", "3.2.0");
            editor.SetProperty("Nullable", "disable");
            editor.AddPackageReference("Gamma", "0.9.0");

            string result = editor.ToXmlString();
            result.ShouldContain("Version=\"1.1.0\"",Shouldly.Case.Sensitive);
            result.ShouldContain("<Version>3.2.0</Version>",Shouldly.Case.Sensitive);
            result.ShouldContain("<Nullable>disable</Nullable>",Shouldly.Case.Sensitive);
            result.ShouldContain("Include=\"Gamma\" Version=\"0.9.0\"",Shouldly.Case.Sensitive);
            result.ShouldContain("<!-- Keep comment &amp; order -->",Shouldly.Case.Sensitive);
            result.ShouldContain("<Exec Command=\"echo should-never-run\" />",Shouldly.Case.Sensitive);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Test]
    public void MsBuildProjectEditor_rejects_dtd_xxe_and_escaping_import()
    {
        const string xxe = "<!DOCTYPE Project [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><Project><PropertyGroup><A>&xxe;</A></PropertyGroup></Project>";
        XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => MsBuildProjectEditor.Parse(xxe));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);

        string tempRoot = CreateTempDirectory();
        try
        {
            var policy = new BuildPathContainmentPolicy(tempRoot);
            MsBuildProjectEditor editor = MsBuildProjectEditor.Parse("<Project><Import Project=\"../../evil.props\" /></Project>");
            IReadOnlyList<BuildPathValidationResult> checks = editor.ValidateImports(policy);
            checks.ShouldHaveSingleItem();
            checks[0].IsAllowed.ShouldBeFalse();
            checks[0].ViolationKind.ShouldBe(BuildPathViolationKind.ParentTraversal);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Test]
    public void MsBuildProjectEditor_ParseFile_rejects_symlink()
    {
        string tempRoot = CreateTempDirectory();
        string outsideRoot = CreateTempDirectory();
        try
        {
            string outsideFile = Path.Combine(outsideRoot, "secret.props");
            File.WriteAllText(outsideFile, "<Project />");
            string linkPath = Path.Combine(tempRoot, "linked.props");
            File.CreateSymbolicLink(linkPath, outsideFile);

            var policy = new BuildPathContainmentPolicy(tempRoot, checkFilesystemSymlinks: true);
            BuildPathContainmentException ex = ShouldlyTestExtensions.ShouldThrowExact<BuildPathContainmentException>(() => MsBuildProjectEditor.ParseFile("linked.props", policy));
            ex.ViolationKind.ShouldBe(BuildPathViolationKind.SymlinkDetected);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
            DeleteTempDirectory(outsideRoot);
        }
    }

    [Test]
    public void SlnxDocument_minimal_diff_edits_and_containment()
    {
        const string slnx =
            "<Solution>\n" +
            "  <!-- Keep header -->\n" +
            "  <Folder Name=\"/src/\">\n" +
            "    <Project Path=\"src/App/App.csproj\" />\n" +
            "    <File Path=\"Directory.Build.props\" />\n" +
            "  </Folder>\n" +
            "</Solution>\n";

        string tempRoot = CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "src", "App"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "src", "Lib"));
            File.WriteAllText(Path.Combine(tempRoot, "src", "App", "App.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(tempRoot, "src", "Lib", "Lib.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(tempRoot, "Directory.Build.props"), "<Project />");

            var policy = new BuildPathContainmentPolicy(tempRoot);
            SlnxDocument doc = SlnxDocument.Parse(slnx);

            doc.Projects.ShouldHaveSingleItem();
            doc.Folders.ShouldHaveSingleItem();
            doc.ValidateProjectPaths(policy).ShouldAllMatch(static r => r.IsAllowed.ShouldBeTrue());
            doc.ValidateFilePaths(policy).ShouldAllMatch(static r => r.IsAllowed.ShouldBeTrue());

            doc.AddProject("src/Lib/Lib.csproj", folderName: "/src/", containment: policy);
            string patched = doc.ToXmlString();
            patched.ShouldContain("<!-- Keep header -->",Shouldly.Case.Sensitive);
            patched.ShouldContain("<Project Path=\"src/App/App.csproj\" />",Shouldly.Case.Sensitive);
            patched.ShouldContain("<Project Path=\"src/Lib/Lib.csproj\"/>",Shouldly.Case.Sensitive);

            ShouldlyTestExtensions.ShouldThrowExact<BuildPathContainmentException>(() => doc.AddProject("../escape/Evil.csproj", containment: policy));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => SlnxDocument.Parse("<!DOCTYPE Solution []><Solution />"));
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Test]
    public void NuspecDocument_supports_201305_and_unnamespaced_and_checks_file_src()
    {
        const string nsNuspec = """
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>Contoso.Tool</id>
                <version>1.0.0</version>
                <authors>Contoso</authors>
                <description>Before</description>
              </metadata>
              <files>
                <file src="bin/Release/**/*.dll" target="lib/net10.0" />
                <file src="../../secret.key" target="content" />
              </files>
            </package>
            """;

        string tempRoot = CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "bin", "Release"));
            var policy = new BuildPathContainmentPolicy(tempRoot);

            NuspecDocument doc = NuspecDocument.Parse(nsNuspec);
            doc.NamespaceUri.ShouldBe(NuspecDocument.Nuspec201305Namespace);
            doc.Version.ShouldBe("1.0.0");

            IReadOnlyList<BuildPathValidationResult> fileChecks = doc.ValidateFiles(policy);
            fileChecks.Count.ShouldBe(2);
            fileChecks[0].IsAllowed.ShouldBeTrue();
            fileChecks[1].IsAllowed.ShouldBeFalse();
            fileChecks[1].ViolationKind.ShouldBe(BuildPathViolationKind.ParentTraversal);

            doc.SetVersion("2.0.0");
            doc.RemoveFile("../../secret.key");
            string patched = doc.ToXmlString();
            patched.ShouldContain("<version>2.0.0</version>",Shouldly.Case.Sensitive);
            patched.ShouldNotContain("secret.key",Shouldly.Case.Sensitive);

            // Unnamespaced also accepted
            NuspecDocument plain = NuspecDocument.Parse("<package><metadata><id>A</id><version>0.1.0</version></metadata></package>");
            plain.NamespaceUri.ShouldBe(string.Empty);
            plain.Version.ShouldBe("0.1.0");

            // Unsupported namespace rejected
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => NuspecDocument.Parse("<package xmlns=\"http://example.invalid/bad\"><metadata/></package>"));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => NuspecDocument.Parse("<!DOCTYPE package []><package><metadata/></package>"));
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Test]
    public void MavenPomEditor_supports_400_and_410_and_validates_paths()
    {
        const string pom400 = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!-- Preserve Maven comment -->
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <modelVersion>4.0.0</modelVersion>
              <parent>
                <groupId>com.example</groupId>
                <artifactId>root</artifactId>
                <version>1.0.0</version>
                <relativePath>../outside/pom.xml</relativePath>
              </parent>
              <artifactId>service</artifactId>
              <version>1.2.3</version>
              <properties>
                <dep.ver>2.0.0</dep.ver>
              </properties>
              <modules>
                <module>module-a</module>
                <module>/etc/passwd</module>
              </modules>
              <dependencies>
                <dependency>
                  <groupId>org.example</groupId>
                  <artifactId>lib</artifactId>
                  <version>${dep.ver}</version>
                </dependency>
              </dependencies>
            </project>
            """;

        string tempRoot = CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "module-a"));
            var policy = new BuildPathContainmentPolicy(tempRoot);

            MavenPomEditor pom = MavenPomEditor.Parse(pom400);
            pom.ModelVersion.ShouldBe("4.0.0");
            IReadOnlyList<BuildPathValidationResult> checks = pom.ValidatePaths(policy);
            checks.Count.ShouldBe(3);
            checks[0].ViolationKind.ShouldBe(BuildPathViolationKind.ParentTraversal);
            checks[1].IsAllowed.ShouldBeTrue();
            checks[2].ViolationKind.ShouldBe(BuildPathViolationKind.AbsoluteOrRootedPath);

            MavenPropertyInterpolator interp = MavenPropertyInterpolator.FromPom(pom);
            interp.Interpolate("${dep.ver}").ShouldBe("2.0.0");
            interp.Interpolate("${project.groupId}:${project.artifactId}:${project.version}").ShouldBe("com.example:service:1.2.3");

            pom.SetVersion("1.3.0");
            pom.SetProperty("dep.ver", "2.1.0");
            string patched = pom.ToXmlString();
            patched.ShouldContain("<!-- Preserve Maven comment -->",Shouldly.Case.Sensitive);
            patched.ShouldContain("<version>1.3.0</version>",Shouldly.Case.Sensitive);
            patched.ShouldContain("<dep.ver>2.1.0</dep.ver>",Shouldly.Case.Sensitive);
            patched.ShouldContain("<version>${dep.ver}</version>",Shouldly.Case.Sensitive);

            // 4.1.0 build POM
            const string pom410 = "<project xmlns=\"http://maven.apache.org/POM/4.1.0\"><modelVersion>4.1.0</modelVersion><groupId>g</groupId><artifactId>a</artifactId><version>1.0</version></project>";
            MavenPomEditor buildPom = MavenPomEditor.Parse(pom410);
            buildPom.ModelVersion.ShouldBe("4.1.0");
            buildPom.NamespaceUri.ShouldBe(MavenPomEditor.Pom410Namespace);

            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => MavenPomEditor.Parse("<!DOCTYPE project []><project/>"));
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Test]
    public void MavenPropertyInterpolator_stops_cycles_and_exponential_expansion_bombs()
    {
        var cycle = new MavenPropertyInterpolator(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["a"] = "${b}",
            ["b"] = "${a}",
        });
        MavenInterpolationException cycleEx = ShouldlyTestExtensions.ShouldThrowExact<MavenInterpolationException>(() => cycle.Interpolate("${a}"));
        cycleEx.FailureKind.ShouldBe(MavenInterpolationFailureKind.CycleDetected);

        var selfCycle = new MavenPropertyInterpolator(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["self"] = "x-${self}",
        });
        ShouldlyTestExtensions.ShouldThrowExact<MavenInterpolationException>(() => selfCycle.Interpolate("${self}")).FailureKind.ShouldBe(            MavenInterpolationFailureKind.CycleDetected);

        var bomb = new MavenPropertyInterpolator(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["p0"] = "${p1}${p1}",
                ["p1"] = "${p2}${p2}",
                ["p2"] = "${p3}${p3}",
                ["p3"] = "${p4}${p4}",
                ["p4"] = "${p5}${p5}",
                ["p5"] = "${p6}${p6}",
                ["p6"] = "${p7}${p7}",
                ["p7"] = "${p8}${p8}",
                ["p8"] = "${p9}${p9}",
                ["p9"] = "BOOM",
            },
            new MavenInterpolationOptions { MaxDepth = 16, MaxExpansions = 100, MaxOutputLength = 4096 });
        MavenInterpolationException bombEx = ShouldlyTestExtensions.ShouldThrowExact<MavenInterpolationException>(() => bomb.Interpolate("${p0}"));
        bombEx.FailureKind.ShouldBe(MavenInterpolationFailureKind.MaxExpansionsExceeded);

        var lengthBomb = new MavenPropertyInterpolator(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["big"] = new string('A', 200),
            },
            new MavenInterpolationOptions { MaxOutputLength = 100 });
        ShouldlyTestExtensions.ShouldThrowExact<MavenInterpolationException>(() => lengthBomb.Interpolate("${big}")).FailureKind.ShouldBe(            MavenInterpolationFailureKind.MaxOutputLengthExceeded);

        var depthBomb = new MavenPropertyInterpolator(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["d1"] = "${d2}",
                ["d2"] = "${d3}",
                ["d3"] = "ok",
            },
            new MavenInterpolationOptions { MaxDepth = 2 });
        ShouldlyTestExtensions.ShouldThrowExact<MavenInterpolationException>(() => depthBomb.Interpolate("${d1}")).FailureKind.ShouldBe(            MavenInterpolationFailureKind.MaxDepthExceeded);

        // Diamond reuse is allowed when within bounds
        var diamond = new MavenPropertyInterpolator(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["base"] = "1.0",
            ["pair"] = "${base}-${base}",
        });
        diamond.Interpolate("${pair}").ShouldBe("1.0-1.0");
        diamond.Interpolate("${missing}").ShouldBe("${missing}");

        var strict = new MavenPropertyInterpolator(
            new Dictionary<string, string>(StringComparer.Ordinal),
            new MavenInterpolationOptions { FailOnUnresolved = true });
        ShouldlyTestExtensions.ShouldThrowExact<MavenInterpolationException>(() => strict.Interpolate("${missing}")).FailureKind.ShouldBe(            MavenInterpolationFailureKind.UnresolvedProperty);
        ShouldlyTestExtensions.ShouldThrowExact<MavenInterpolationException>(() => strict.Interpolate("${unclosed")).FailureKind.ShouldBe(            MavenInterpolationFailureKind.MalformedExpression);
    }
    [TestCase("",BuildPathViolationKind.EmptyPath)]
    [TestCase("   ",BuildPathViolationKind.EmptyPath)]
    [TestCase("a\0b.props",BuildPathViolationKind.ControlCharacter)]
    [TestCase("file:///etc/passwd",BuildPathViolationKind.UriScheme)]
    [TestCase("file://host/share",BuildPathViolationKind.UriScheme)]
    [TestCase("file://host/share/a.props",BuildPathViolationKind.UriScheme)]
    [TestCase("https://example.invalid/a.props",BuildPathViolationKind.UriScheme)]
    [TestCase("jar:file:///x.jar!/a.xml",BuildPathViolationKind.UriScheme)]
    [TestCase(@"\\server\share\a.props",BuildPathViolationKind.UncPath)]
    [TestCase("//server/share/a.props",BuildPathViolationKind.UncPath)]
    [TestCase("/etc/passwd",BuildPathViolationKind.AbsoluteOrRootedPath)]
    [TestCase(@"\windows\win.ini",BuildPathViolationKind.AbsoluteOrRootedPath)]
    [TestCase(@"C:\Windows\System32\a.props",BuildPathViolationKind.AbsoluteOrRootedPath)]
    [TestCase("C:relative.props",BuildPathViolationKind.DriveRelativePath)]
    [TestCase("../outside.props",BuildPathViolationKind.ParentTraversal)]
    [TestCase(@"a\..\..\outside.props",BuildPathViolationKind.ParentTraversal)]
    [TestCase("a/../b.props",BuildPathViolationKind.ParentTraversal)]
    [TestCase("$(Evil)/a.props",BuildPathViolationKind.UnresolvedPropertyExpression)]
    [TestCase("${evil}/a.props",BuildPathViolationKind.UnresolvedPropertyExpression)]
    public void BuildPathContainmentPolicy_blocks_disallowed_paths(string path, BuildPathViolationKind expected)
    {
        BuildPathValidationResult result = BuildPathContainmentPolicy.ValidateLexical(path);
        result.IsAllowed.ShouldBeFalse();
        result.ViolationKind.ShouldBe(expected);
    }

    [Test]
    public void BuildPathContainmentPolicy_blocks_directory_and_dangling_symlinks()
    {
        string tempRoot = CreateTempDirectory();
        string outsideRoot = CreateTempDirectory();
        try
        {
            string outsideDir = Path.Combine(outsideRoot, "ext");
            Directory.CreateDirectory(outsideDir);
            File.WriteAllText(Path.Combine(outsideDir, "a.props"), "<Project />");
            Directory.CreateSymbolicLink(Path.Combine(tempRoot, "dirlink"), outsideDir);
            File.CreateSymbolicLink(Path.Combine(tempRoot, "dangling"), Path.Combine(outsideRoot, "missing"));

            var policy = new BuildPathContainmentPolicy(tempRoot, checkFilesystemSymlinks: true);
            policy.Evaluate("dirlink/a.props").ViolationKind.ShouldBe(BuildPathViolationKind.SymlinkDetected);
            policy.Evaluate("dangling").ViolationKind.ShouldBe(BuildPathViolationKind.SymlinkDetected);

            string safeFile = Path.Combine(tempRoot, "safe", "ok.props");
            Directory.CreateDirectory(Path.GetDirectoryName(safeFile)!);
            File.WriteAllText(safeFile, "<Project />");
            BuildPathValidationResult ok = policy.Evaluate("safe/ok.props");
            ok.IsAllowed.ShouldBeTrue();
            ok.NormalizedRelativePath.ShouldBe("safe/ok.props");
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
            DeleteTempDirectory(outsideRoot);
        }
    }

    [Test]
    public void MsBuildProjectEditor_InsertItem_does_not_leak_unconditional_items_into_conditional_groups()
    {
        const string csproj = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup Condition="'$(OS)' == 'Windows_NT'">
                <PackageReference Include="WinOnly" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """;

        MsBuildProjectEditor editor = MsBuildProjectEditor.Parse(csproj);
        editor.AddPackageReference("Shared", "2.0.0");

        MsBuildProjectEditor reparsed = MsBuildProjectEditor.Parse(editor.ToXmlString());
        MsBuildItemEntry shared = reparsed.GetPackageReferences().Single(static r => string.Equals(r.Include, "Shared", StringComparison.Ordinal));
        shared.ParentCondition.ShouldBeNull();

        MsBuildItemEntry winOnly = reparsed.GetPackageReferences().Single(static r => string.Equals(r.Include, "WinOnly", StringComparison.Ordinal));
        winOnly.ParentCondition.ShouldBe("'$(OS)' == 'Windows_NT'");

        // Conditional insert targets matching conditional group
        reparsed.AddPackageReference("WinExtra", "1.1.0", condition: "'$(OS)' == 'Windows_NT'");
        MsBuildProjectEditor reparsed2 = MsBuildProjectEditor.Parse(reparsed.ToXmlString());
        MsBuildItemEntry winExtra = reparsed2.GetPackageReferences().Single(static r => string.Equals(r.Include, "WinExtra", StringComparison.Ordinal));
        winExtra.ParentCondition.ShouldBe("'$(OS)' == 'Windows_NT'");
    }

    [Test]
    public void Empty_self_closing_containers_and_prefixed_inserts_do_not_duplicate()
    {
        MsBuildProjectEditor msbuild = MsBuildProjectEditor.Parse("<Project><PropertyGroup /><ItemGroup /></Project>");
        msbuild.SetProperty("Nullable", "enable");
        msbuild.AddPackageReference("Foo", "1.0.0");
        var msXdoc = XDocument.Parse(msbuild.ToXmlString());
        msXdoc.Descendants("PropertyGroup").ShouldHaveSingleItem();
        msXdoc.Descendants("ItemGroup").ShouldHaveSingleItem();

        SlnxDocument slnx = SlnxDocument.Parse("<Solution><Folder Name=\"/src/\" /></Solution>");
        slnx.AddProject("src/App/App.csproj", folderName: "/src/");
        var slnxXdoc = XDocument.Parse(slnx.ToXmlString());
        slnxXdoc.Descendants("Folder").ShouldHaveSingleItem();
        (slnxXdoc.Descendants("Folder").Single().Attribute("Name")?.Value).ShouldBe("/src/");

        NuspecDocument nuspec = NuspecDocument.Parse(
            "<n:package xmlns:n=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><n:metadata><n:id>A</n:id><n:version>1.0</n:version></n:metadata><n:files /></n:package>");
        nuspec.AddFile("lib/a.dll", "lib/net10.0");
        string nuspecText = nuspec.ToXmlString();
        var nuspecXdoc = XDocument.Parse(nuspecText);
        nuspecXdoc.Root!.Elements().Where(static e => string.Equals(e.Name.LocalName, "files", StringComparison.Ordinal)).ShouldHaveSingleItem();
        nuspecText.ShouldContain("<n:file ",Shouldly.Case.Sensitive);

        MavenPomEditor pom = MavenPomEditor.Parse(
            "<m:project xmlns:m=\"http://maven.apache.org/POM/4.0.0\"><m:modelVersion>4.0.0</m:modelVersion><m:groupId>g</m:groupId><m:artifactId>a</m:artifactId><m:version>1.0</m:version><m:properties /><m:modules /><m:dependencies><m:dependency><m:groupId>og</m:groupId><m:artifactId>oa</m:artifactId></m:dependency></m:dependencies></m:project>");
        pom.SetProperty("k", "v");
        pom.AddModule("mod-a");
        pom.SetDependencyVersion("og", "oa", "2.0");
        string pomText = pom.ToXmlString();
        var pomXdoc = XDocument.Parse(pomText);
        pomXdoc.Root!.Elements().Where(static e => string.Equals(e.Name.LocalName, "properties", StringComparison.Ordinal)).ShouldHaveSingleItem();
        pomXdoc.Root!.Elements().Where(static e => string.Equals(e.Name.LocalName, "modules", StringComparison.Ordinal)).ShouldHaveSingleItem();
        pomText.ShouldContain("<m:k>v</m:k>",Shouldly.Case.Sensitive);
        pomText.ShouldContain("<m:module>mod-a</m:module>",Shouldly.Case.Sensitive);
        pomText.ShouldContain("<m:version>2.0</m:version>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void BuildPathContainmentPolicy_blocks_DEL_and_sibling_prefix_confusion()
    {
        BuildPathContainmentPolicy.ValidateLexical("a\u007Fb.props").ViolationKind.ShouldBe(BuildPathViolationKind.ControlCharacter);

        string baseParent = CreateTempDirectory();
        string repo = Path.Combine(baseParent, "repo");
        string repo2 = Path.Combine(baseParent, "repo2");
        try
        {
            Directory.CreateDirectory(repo);
            Directory.CreateDirectory(repo2);
            File.WriteAllText(Path.Combine(repo2, "secret.props"), "<Project />");

            var policy = new BuildPathContainmentPolicy(repo, checkFilesystemSymlinks: true);
            BuildPathValidationResult escape = policy.Evaluate("../repo2/secret.props");
            escape.IsAllowed.ShouldBeFalse();
            escape.ViolationKind.ShouldBe(BuildPathViolationKind.ParentTraversal);

            string absoluteSibling = Path.Combine(repo2, "secret.props");
            BuildPathValidationResult absCheck = policy.Evaluate(absoluteSibling);
            absCheck.IsAllowed.ShouldBeFalse();
            absCheck.ViolationKind.ShouldBe(BuildPathViolationKind.AbsoluteOrRootedPath);

            // '#' is treated as literal filename content, never stripped as a URI fragment.
            BuildPathValidationResult hashTraversal = policy.Evaluate("dir/file#../../etc/passwd");
            hashTraversal.IsAllowed.ShouldBeFalse();
            hashTraversal.ViolationKind.ShouldBe(BuildPathViolationKind.ParentTraversal);

            BuildPathValidationResult hashLiteral = policy.Evaluate("dir/file#v2.txt");
            hashLiteral.IsAllowed.ShouldBeTrue();
            hashLiteral.NormalizedRelativePath.ShouldBe("dir/file#v2.txt");

            // Explicit file:// URI scheme with remote authority classifies as UriScheme across Evaluate and ctor,
            // while pure UNC prefixes (\\host\share and //host/share) remain UncPath.
            policy.Evaluate("file://host/share").ViolationKind.ShouldBe(BuildPathViolationKind.UriScheme);
            policy.Evaluate("file://host/share/a.props").ViolationKind.ShouldBe(BuildPathViolationKind.UriScheme);
            policy.Evaluate(@"\\host\share\a.props").ViolationKind.ShouldBe(BuildPathViolationKind.UncPath);
            policy.Evaluate("//host/share/a.props").ViolationKind.ShouldBe(BuildPathViolationKind.UncPath);

            BuildPathContainmentException fileRootEx = ShouldlyTestExtensions.ShouldThrowExact<BuildPathContainmentException>(() => new BuildPathContainmentPolicy("file://host/share"));
            fileRootEx.ViolationKind.ShouldBe(BuildPathViolationKind.UriScheme);

            BuildPathContainmentException uncBackslashEx = ShouldlyTestExtensions.ShouldThrowExact<BuildPathContainmentException>(() => new BuildPathContainmentPolicy(@"\\host\share"));
            uncBackslashEx.ViolationKind.ShouldBe(BuildPathViolationKind.UncPath);

            BuildPathContainmentException uncSlashEx = ShouldlyTestExtensions.ShouldThrowExact<BuildPathContainmentException>(() => new BuildPathContainmentPolicy("//host/share"));
            uncSlashEx.ViolationKind.ShouldBe(BuildPathViolationKind.UncPath);
        }
        finally
        {
            DeleteTempDirectory(baseParent);
        }
    }

    [Test]
    public void BuildTools_editors_auto_escape_and_prevent_xml_injection_on_insert()
    {
        const string payload = "a&b<c>\"d\"'e'";
        const string condPayload = "'$(X)' == \"a&b<c>\"";

        MsBuildProjectEditor msbuild = MsBuildProjectEditor.Parse("<Project>\r\n  <PropertyGroup>\r\n    <A>1</A>\r\n  </PropertyGroup>\r\n</Project>\r\n");
        msbuild.SetProperty("NewProp", payload);
        msbuild.AddPackageReference("Pkg\"Id&<1>", "1.0&\"<2>", condition: condPayload);
        string msPatched = msbuild.ToXmlString();
        msPatched.ShouldContain("\r\n    <NewProp>",Shouldly.Case.Sensitive);
        var msDoc = XDocument.Parse(msPatched, LoadOptions.PreserveWhitespace);
        msDoc.Descendants("NewProp").Single().Value.ShouldBe(payload);
        XElement pkgRef = msDoc.Descendants("PackageReference").Single();
        (pkgRef.Attribute("Include")?.Value).ShouldBe("Pkg\"Id&<1>");
        (pkgRef.Attribute("Version")?.Value).ShouldBe("1.0&\"<2>");
        (pkgRef.Attribute("Condition")?.Value).ShouldBe(condPayload);

        SlnxDocument slnx = SlnxDocument.Parse("<Solution>\r\n  <Project Path=\"a.csproj\" />\r\n</Solution>\r\n");
        slnx.AddProject("sub/b&c.csproj", folderName: "/f\"<1>/", typeId: "t\"&");
        var slnxDoc = XDocument.Parse(slnx.ToXmlString(), LoadOptions.PreserveWhitespace);
        XElement folder = slnxDoc.Descendants("Folder").Single();
        (folder.Attribute("Name")?.Value).ShouldBe("/f\"<1>/");
        (folder.Element("Project")?.Attribute("Path")?.Value).ShouldBe("sub/b&c.csproj");
        (folder.Element("Project")?.Attribute("Type")?.Value).ShouldBe("t\"&");

        NuspecDocument nuspec = NuspecDocument.Parse("<package><metadata><id>A</id><version>1.0</version></metadata></package>");
        nuspec.SetMetadataValue("description", payload);
        nuspec.AddFile("lib/a&b.dll", "lib/net10.0\"<x>", exclude: "*.tmp\"&");
        var nuspecDoc = XDocument.Parse(nuspec.ToXmlString(), LoadOptions.PreserveWhitespace);
        nuspecDoc.Descendants("description").Single().Value.ShouldBe(payload);
        XElement fileElem = nuspecDoc.Descendants("file").Single();
        (fileElem.Attribute("src")?.Value).ShouldBe("lib/a&b.dll");
        (fileElem.Attribute("target")?.Value).ShouldBe("lib/net10.0\"<x>");
        (fileElem.Attribute("exclude")?.Value).ShouldBe("*.tmp\"&");

        MavenPomEditor pom = MavenPomEditor.Parse("<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion><groupId>g</groupId><artifactId>a</artifactId><version>1.0</version></project>");
        pom.SetProperty("p.val", payload);
        pom.AddModule("mod&<1>");
        var pomDoc = XDocument.Parse(pom.ToXmlString(), LoadOptions.PreserveWhitespace);
        XNamespace mns = MavenPomEditor.Pom400Namespace;
        pomDoc.Descendants(mns + "p.val").Single().Value.ShouldBe(payload);
        pomDoc.Descendants(mns + "module").Single().Value.ShouldBe("mod&<1>");
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "stx-buildtools-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
