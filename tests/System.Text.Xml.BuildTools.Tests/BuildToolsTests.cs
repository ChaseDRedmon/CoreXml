using System.Text;
using System.Text.Xml;
using System.Text.Xml.BuildTools;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.BuildTools.Tests;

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

    [Fact]
    public void MsBuildProjectEditor_DirectoryPackagesProps_preserves_untouched_bytes_and_expressions()
    {
        byte[] source = Encoding.UTF8.GetBytes(SampleDirectoryPackagesProps);
        MsBuildProjectEditor editor = MsBuildProjectEditor.Parse(source);

        Assert.True(editor.IsDirectoryPackagesProps);
        Assert.Equal(2, editor.GetPackageVersions().Count);
        Assert.Equal("$(BasePkgVersion)", editor.GetPackageVersions()[1].Version);
        Assert.Equal("'$(TargetFramework)' == 'net10.0'", editor.GetPackageVersions()[1].Condition);

        editor.SetPackageVersion("Foo.Bar", "2.5.0");
        byte[] patched = editor.ToUtf8Bytes();
        string patchedText = Encoding.UTF8.GetString(patched);

        string expected = SampleDirectoryPackagesProps.Replace("Version='1.0.0'", "Version='2.5.0'", StringComparison.Ordinal);
        Assert.Equal(expected, patchedText);

        // Oracle equivalence check
        var xdoc = XDocument.Parse(patchedText, LoadOptions.PreserveWhitespace);
        Assert.Equal("2.5.0", xdoc.Descendants("PackageVersion").First().Attribute("Version")?.Value);
    }

    [Fact]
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

            Assert.Equal(["TargetFramework", "Nullable"], editor.GetProperties().Select(static p => p.Name).ToArray());
            IReadOnlyList<BuildPathValidationResult> imports = editor.ValidateImports(policy, "src/app");
            Assert.Single(imports);
            Assert.True(imports[0].IsAllowed);

            IReadOnlyList<BuildPathValidationResult> projRefs = editor.ValidateProjectReferences(policy, "src/app");
            Assert.Single(projRefs);
            Assert.True(projRefs[0].IsAllowed);

            editor.SetPackageReferenceVersion("Alpha", "1.1.0");
            editor.SetPackageReferenceVersion("Beta", "3.2.0");
            editor.SetProperty("Nullable", "disable");
            editor.AddPackageReference("Gamma", "0.9.0");

            string result = editor.ToXmlString();
            Assert.Contains("Version=\"1.1.0\"", result, StringComparison.Ordinal);
            Assert.Contains("<Version>3.2.0</Version>", result, StringComparison.Ordinal);
            Assert.Contains("<Nullable>disable</Nullable>", result, StringComparison.Ordinal);
            Assert.Contains("Include=\"Gamma\" Version=\"0.9.0\"", result, StringComparison.Ordinal);
            Assert.Contains("<!-- Keep comment &amp; order -->", result, StringComparison.Ordinal);
            Assert.Contains("<Exec Command=\"echo should-never-run\" />", result, StringComparison.Ordinal);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Fact]
    public void MsBuildProjectEditor_rejects_dtd_xxe_and_escaping_import()
    {
        const string xxe = "<!DOCTYPE Project [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><Project><PropertyGroup><A>&xxe;</A></PropertyGroup></Project>";
        XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => MsBuildProjectEditor.Parse(xxe));
        Assert.Equal(XmlProcessingFailureKind.DtdProhibited, ex.FailureKind);

        string tempRoot = CreateTempDirectory();
        try
        {
            var policy = new BuildPathContainmentPolicy(tempRoot);
            MsBuildProjectEditor editor = MsBuildProjectEditor.Parse("<Project><Import Project=\"../../evil.props\" /></Project>");
            IReadOnlyList<BuildPathValidationResult> checks = editor.ValidateImports(policy);
            Assert.Single(checks);
            Assert.False(checks[0].IsAllowed);
            Assert.Equal(BuildPathViolationKind.ParentTraversal, checks[0].ViolationKind);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Fact]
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
            BuildPathContainmentException ex = Assert.Throws<BuildPathContainmentException>(() => MsBuildProjectEditor.ParseFile("linked.props", policy));
            Assert.Equal(BuildPathViolationKind.SymlinkDetected, ex.ViolationKind);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
            DeleteTempDirectory(outsideRoot);
        }
    }

    [Fact]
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

            Assert.Single(doc.Projects);
            Assert.Single(doc.Folders);
            Assert.All(doc.ValidateProjectPaths(policy), static r => Assert.True(r.IsAllowed));
            Assert.All(doc.ValidateFilePaths(policy), static r => Assert.True(r.IsAllowed));

            doc.AddProject("src/Lib/Lib.csproj", folderName: "/src/", containment: policy);
            string patched = doc.ToXmlString();
            Assert.Contains("<!-- Keep header -->", patched, StringComparison.Ordinal);
            Assert.Contains("<Project Path=\"src/App/App.csproj\" />", patched, StringComparison.Ordinal);
            Assert.Contains("<Project Path=\"src/Lib/Lib.csproj\"/>", patched, StringComparison.Ordinal);

            Assert.Throws<BuildPathContainmentException>(() => doc.AddProject("../escape/Evil.csproj", containment: policy));
            Assert.Throws<XmlProcessingException>(() => SlnxDocument.Parse("<!DOCTYPE Solution []><Solution />"));
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Fact]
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
            Assert.Equal(NuspecDocument.Nuspec201305Namespace, doc.NamespaceUri);
            Assert.Equal("1.0.0", doc.Version);

            IReadOnlyList<BuildPathValidationResult> fileChecks = doc.ValidateFiles(policy);
            Assert.Equal(2, fileChecks.Count);
            Assert.True(fileChecks[0].IsAllowed);
            Assert.False(fileChecks[1].IsAllowed);
            Assert.Equal(BuildPathViolationKind.ParentTraversal, fileChecks[1].ViolationKind);

            doc.SetVersion("2.0.0");
            doc.RemoveFile("../../secret.key");
            string patched = doc.ToXmlString();
            Assert.Contains("<version>2.0.0</version>", patched, StringComparison.Ordinal);
            Assert.DoesNotContain("secret.key", patched, StringComparison.Ordinal);

            // Unnamespaced also accepted
            NuspecDocument plain = NuspecDocument.Parse("<package><metadata><id>A</id><version>0.1.0</version></metadata></package>");
            Assert.Equal(string.Empty, plain.NamespaceUri);
            Assert.Equal("0.1.0", plain.Version);

            // Unsupported namespace rejected
            Assert.Throws<FormatException>(() => NuspecDocument.Parse("<package xmlns=\"http://example.invalid/bad\"><metadata/></package>"));
            Assert.Throws<XmlProcessingException>(() => NuspecDocument.Parse("<!DOCTYPE package []><package><metadata/></package>"));
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Fact]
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
            Assert.Equal("4.0.0", pom.ModelVersion);
            IReadOnlyList<BuildPathValidationResult> checks = pom.ValidatePaths(policy);
            Assert.Equal(3, checks.Count);
            Assert.Equal(BuildPathViolationKind.ParentTraversal, checks[0].ViolationKind);
            Assert.True(checks[1].IsAllowed);
            Assert.Equal(BuildPathViolationKind.AbsoluteOrRootedPath, checks[2].ViolationKind);

            MavenPropertyInterpolator interp = MavenPropertyInterpolator.FromPom(pom);
            Assert.Equal("2.0.0", interp.Interpolate("${dep.ver}"));
            Assert.Equal("com.example:service:1.2.3", interp.Interpolate("${project.groupId}:${project.artifactId}:${project.version}"));

            pom.SetVersion("1.3.0");
            pom.SetProperty("dep.ver", "2.1.0");
            string patched = pom.ToXmlString();
            Assert.Contains("<!-- Preserve Maven comment -->", patched, StringComparison.Ordinal);
            Assert.Contains("<version>1.3.0</version>", patched, StringComparison.Ordinal);
            Assert.Contains("<dep.ver>2.1.0</dep.ver>", patched, StringComparison.Ordinal);
            Assert.Contains("<version>${dep.ver}</version>", patched, StringComparison.Ordinal);

            // 4.1.0 build POM
            const string pom410 = "<project xmlns=\"http://maven.apache.org/POM/4.1.0\"><modelVersion>4.1.0</modelVersion><groupId>g</groupId><artifactId>a</artifactId><version>1.0</version></project>";
            MavenPomEditor buildPom = MavenPomEditor.Parse(pom410);
            Assert.Equal("4.1.0", buildPom.ModelVersion);
            Assert.Equal(MavenPomEditor.Pom410Namespace, buildPom.NamespaceUri);

            Assert.Throws<XmlProcessingException>(() => MavenPomEditor.Parse("<!DOCTYPE project []><project/>"));
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Fact]
    public void MavenPropertyInterpolator_stops_cycles_and_exponential_expansion_bombs()
    {
        var cycle = new MavenPropertyInterpolator(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["a"] = "${b}",
            ["b"] = "${a}",
        });
        MavenInterpolationException cycleEx = Assert.Throws<MavenInterpolationException>(() => cycle.Interpolate("${a}"));
        Assert.Equal(MavenInterpolationFailureKind.CycleDetected, cycleEx.FailureKind);

        var selfCycle = new MavenPropertyInterpolator(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["self"] = "x-${self}",
        });
        Assert.Equal(
            MavenInterpolationFailureKind.CycleDetected,
            Assert.Throws<MavenInterpolationException>(() => selfCycle.Interpolate("${self}")).FailureKind);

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
        MavenInterpolationException bombEx = Assert.Throws<MavenInterpolationException>(() => bomb.Interpolate("${p0}"));
        Assert.Equal(MavenInterpolationFailureKind.MaxExpansionsExceeded, bombEx.FailureKind);

        var lengthBomb = new MavenPropertyInterpolator(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["big"] = new string('A', 200),
            },
            new MavenInterpolationOptions { MaxOutputLength = 100 });
        Assert.Equal(
            MavenInterpolationFailureKind.MaxOutputLengthExceeded,
            Assert.Throws<MavenInterpolationException>(() => lengthBomb.Interpolate("${big}")).FailureKind);

        var depthBomb = new MavenPropertyInterpolator(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["d1"] = "${d2}",
                ["d2"] = "${d3}",
                ["d3"] = "ok",
            },
            new MavenInterpolationOptions { MaxDepth = 2 });
        Assert.Equal(
            MavenInterpolationFailureKind.MaxDepthExceeded,
            Assert.Throws<MavenInterpolationException>(() => depthBomb.Interpolate("${d1}")).FailureKind);

        // Diamond reuse is allowed when within bounds
        var diamond = new MavenPropertyInterpolator(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["base"] = "1.0",
            ["pair"] = "${base}-${base}",
        });
        Assert.Equal("1.0-1.0", diamond.Interpolate("${pair}"));
        Assert.Equal("${missing}", diamond.Interpolate("${missing}"));

        var strict = new MavenPropertyInterpolator(
            new Dictionary<string, string>(StringComparer.Ordinal),
            new MavenInterpolationOptions { FailOnUnresolved = true });
        Assert.Equal(
            MavenInterpolationFailureKind.UnresolvedProperty,
            Assert.Throws<MavenInterpolationException>(() => strict.Interpolate("${missing}")).FailureKind);
        Assert.Equal(
            MavenInterpolationFailureKind.MalformedExpression,
            Assert.Throws<MavenInterpolationException>(() => strict.Interpolate("${unclosed")).FailureKind);
    }

    [Theory]
    [InlineData("", BuildPathViolationKind.EmptyPath)]
    [InlineData("   ", BuildPathViolationKind.EmptyPath)]
    [InlineData("a\0b.props", BuildPathViolationKind.ControlCharacter)]
    [InlineData("file:///etc/passwd", BuildPathViolationKind.UriScheme)]
    [InlineData("file://host/share", BuildPathViolationKind.UriScheme)]
    [InlineData("file://host/share/a.props", BuildPathViolationKind.UriScheme)]
    [InlineData("https://example.invalid/a.props", BuildPathViolationKind.UriScheme)]
    [InlineData("jar:file:///x.jar!/a.xml", BuildPathViolationKind.UriScheme)]
    [InlineData(@"\\server\share\a.props", BuildPathViolationKind.UncPath)]
    [InlineData("//server/share/a.props", BuildPathViolationKind.UncPath)]
    [InlineData("/etc/passwd", BuildPathViolationKind.AbsoluteOrRootedPath)]
    [InlineData(@"\windows\win.ini", BuildPathViolationKind.AbsoluteOrRootedPath)]
    [InlineData(@"C:\Windows\System32\a.props", BuildPathViolationKind.AbsoluteOrRootedPath)]
    [InlineData("C:relative.props", BuildPathViolationKind.DriveRelativePath)]
    [InlineData("../outside.props", BuildPathViolationKind.ParentTraversal)]
    [InlineData(@"a\..\..\outside.props", BuildPathViolationKind.ParentTraversal)]
    [InlineData("a/../b.props", BuildPathViolationKind.ParentTraversal)]
    [InlineData("$(Evil)/a.props", BuildPathViolationKind.UnresolvedPropertyExpression)]
    [InlineData("${evil}/a.props", BuildPathViolationKind.UnresolvedPropertyExpression)]
    public void BuildPathContainmentPolicy_blocks_disallowed_paths(string path, BuildPathViolationKind expected)
    {
        BuildPathValidationResult result = BuildPathContainmentPolicy.ValidateLexical(path);
        Assert.False(result.IsAllowed);
        Assert.Equal(expected, result.ViolationKind);
    }

    [Fact]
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
            Assert.Equal(BuildPathViolationKind.SymlinkDetected, policy.Evaluate("dirlink/a.props").ViolationKind);
            Assert.Equal(BuildPathViolationKind.SymlinkDetected, policy.Evaluate("dangling").ViolationKind);

            string safeFile = Path.Combine(tempRoot, "safe", "ok.props");
            Directory.CreateDirectory(Path.GetDirectoryName(safeFile)!);
            File.WriteAllText(safeFile, "<Project />");
            BuildPathValidationResult ok = policy.Evaluate("safe/ok.props");
            Assert.True(ok.IsAllowed);
            Assert.Equal("safe/ok.props", ok.NormalizedRelativePath);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
            DeleteTempDirectory(outsideRoot);
        }
    }

    [Fact]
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
        Assert.Null(shared.ParentCondition);

        MsBuildItemEntry winOnly = reparsed.GetPackageReferences().Single(static r => string.Equals(r.Include, "WinOnly", StringComparison.Ordinal));
        Assert.Equal("'$(OS)' == 'Windows_NT'", winOnly.ParentCondition);

        // Conditional insert targets matching conditional group
        reparsed.AddPackageReference("WinExtra", "1.1.0", condition: "'$(OS)' == 'Windows_NT'");
        MsBuildProjectEditor reparsed2 = MsBuildProjectEditor.Parse(reparsed.ToXmlString());
        MsBuildItemEntry winExtra = reparsed2.GetPackageReferences().Single(static r => string.Equals(r.Include, "WinExtra", StringComparison.Ordinal));
        Assert.Equal("'$(OS)' == 'Windows_NT'", winExtra.ParentCondition);
    }

    [Fact]
    public void Empty_self_closing_containers_and_prefixed_inserts_do_not_duplicate()
    {
        MsBuildProjectEditor msbuild = MsBuildProjectEditor.Parse("<Project><PropertyGroup /><ItemGroup /></Project>");
        msbuild.SetProperty("Nullable", "enable");
        msbuild.AddPackageReference("Foo", "1.0.0");
        var msXdoc = XDocument.Parse(msbuild.ToXmlString());
        Assert.Single(msXdoc.Descendants("PropertyGroup"));
        Assert.Single(msXdoc.Descendants("ItemGroup"));

        SlnxDocument slnx = SlnxDocument.Parse("<Solution><Folder Name=\"/src/\" /></Solution>");
        slnx.AddProject("src/App/App.csproj", folderName: "/src/");
        var slnxXdoc = XDocument.Parse(slnx.ToXmlString());
        Assert.Single(slnxXdoc.Descendants("Folder"));
        Assert.Equal("/src/", slnxXdoc.Descendants("Folder").Single().Attribute("Name")?.Value);

        NuspecDocument nuspec = NuspecDocument.Parse(
            "<n:package xmlns:n=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><n:metadata><n:id>A</n:id><n:version>1.0</n:version></n:metadata><n:files /></n:package>");
        nuspec.AddFile("lib/a.dll", "lib/net10.0");
        string nuspecText = nuspec.ToXmlString();
        var nuspecXdoc = XDocument.Parse(nuspecText);
        Assert.Single(nuspecXdoc.Root!.Elements(), static e => string.Equals(e.Name.LocalName, "files", StringComparison.Ordinal));
        Assert.Contains("<n:file ", nuspecText, StringComparison.Ordinal);

        MavenPomEditor pom = MavenPomEditor.Parse(
            "<m:project xmlns:m=\"http://maven.apache.org/POM/4.0.0\"><m:modelVersion>4.0.0</m:modelVersion><m:groupId>g</m:groupId><m:artifactId>a</m:artifactId><m:version>1.0</m:version><m:properties /><m:modules /><m:dependencies><m:dependency><m:groupId>og</m:groupId><m:artifactId>oa</m:artifactId></m:dependency></m:dependencies></m:project>");
        pom.SetProperty("k", "v");
        pom.AddModule("mod-a");
        pom.SetDependencyVersion("og", "oa", "2.0");
        string pomText = pom.ToXmlString();
        var pomXdoc = XDocument.Parse(pomText);
        Assert.Single(pomXdoc.Root!.Elements(), static e => string.Equals(e.Name.LocalName, "properties", StringComparison.Ordinal));
        Assert.Single(pomXdoc.Root!.Elements(), static e => string.Equals(e.Name.LocalName, "modules", StringComparison.Ordinal));
        Assert.Contains("<m:k>v</m:k>", pomText, StringComparison.Ordinal);
        Assert.Contains("<m:module>mod-a</m:module>", pomText, StringComparison.Ordinal);
        Assert.Contains("<m:version>2.0</m:version>", pomText, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildPathContainmentPolicy_blocks_DEL_and_sibling_prefix_confusion()
    {
        Assert.Equal(BuildPathViolationKind.ControlCharacter, BuildPathContainmentPolicy.ValidateLexical("a\u007Fb.props").ViolationKind);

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
            Assert.False(escape.IsAllowed);
            Assert.Equal(BuildPathViolationKind.ParentTraversal, escape.ViolationKind);

            string absoluteSibling = Path.Combine(repo2, "secret.props");
            BuildPathValidationResult absCheck = policy.Evaluate(absoluteSibling);
            Assert.False(absCheck.IsAllowed);
            Assert.Equal(BuildPathViolationKind.AbsoluteOrRootedPath, absCheck.ViolationKind);

            // '#' is treated as literal filename content, never stripped as a URI fragment.
            BuildPathValidationResult hashTraversal = policy.Evaluate("dir/file#../../etc/passwd");
            Assert.False(hashTraversal.IsAllowed);
            Assert.Equal(BuildPathViolationKind.ParentTraversal, hashTraversal.ViolationKind);

            BuildPathValidationResult hashLiteral = policy.Evaluate("dir/file#v2.txt");
            Assert.True(hashLiteral.IsAllowed);
            Assert.Equal("dir/file#v2.txt", hashLiteral.NormalizedRelativePath);

            // Explicit file:// URI scheme with remote authority classifies as UriScheme across Evaluate and ctor,
            // while pure UNC prefixes (\\host\share and //host/share) remain UncPath.
            Assert.Equal(BuildPathViolationKind.UriScheme, policy.Evaluate("file://host/share").ViolationKind);
            Assert.Equal(BuildPathViolationKind.UriScheme, policy.Evaluate("file://host/share/a.props").ViolationKind);
            Assert.Equal(BuildPathViolationKind.UncPath, policy.Evaluate(@"\\host\share\a.props").ViolationKind);
            Assert.Equal(BuildPathViolationKind.UncPath, policy.Evaluate("//host/share/a.props").ViolationKind);

            BuildPathContainmentException fileRootEx = Assert.Throws<BuildPathContainmentException>(() => new BuildPathContainmentPolicy("file://host/share"));
            Assert.Equal(BuildPathViolationKind.UriScheme, fileRootEx.ViolationKind);

            BuildPathContainmentException uncBackslashEx = Assert.Throws<BuildPathContainmentException>(() => new BuildPathContainmentPolicy(@"\\host\share"));
            Assert.Equal(BuildPathViolationKind.UncPath, uncBackslashEx.ViolationKind);

            BuildPathContainmentException uncSlashEx = Assert.Throws<BuildPathContainmentException>(() => new BuildPathContainmentPolicy("//host/share"));
            Assert.Equal(BuildPathViolationKind.UncPath, uncSlashEx.ViolationKind);
        }
        finally
        {
            DeleteTempDirectory(baseParent);
        }
    }

    [Fact]
    public void BuildTools_editors_auto_escape_and_prevent_xml_injection_on_insert()
    {
        const string payload = "a&b<c>\"d\"'e'";
        const string condPayload = "'$(X)' == \"a&b<c>\"";

        MsBuildProjectEditor msbuild = MsBuildProjectEditor.Parse("<Project>\r\n  <PropertyGroup>\r\n    <A>1</A>\r\n  </PropertyGroup>\r\n</Project>\r\n");
        msbuild.SetProperty("NewProp", payload);
        msbuild.AddPackageReference("Pkg\"Id&<1>", "1.0&\"<2>", condition: condPayload);
        string msPatched = msbuild.ToXmlString();
        Assert.Contains("\r\n    <NewProp>", msPatched, StringComparison.Ordinal);
        var msDoc = XDocument.Parse(msPatched, LoadOptions.PreserveWhitespace);
        Assert.Equal(payload, msDoc.Descendants("NewProp").Single().Value);
        XElement pkgRef = msDoc.Descendants("PackageReference").Single();
        Assert.Equal("Pkg\"Id&<1>", pkgRef.Attribute("Include")?.Value);
        Assert.Equal("1.0&\"<2>", pkgRef.Attribute("Version")?.Value);
        Assert.Equal(condPayload, pkgRef.Attribute("Condition")?.Value);

        SlnxDocument slnx = SlnxDocument.Parse("<Solution>\r\n  <Project Path=\"a.csproj\" />\r\n</Solution>\r\n");
        slnx.AddProject("sub/b&c.csproj", folderName: "/f\"<1>/", typeId: "t\"&");
        var slnxDoc = XDocument.Parse(slnx.ToXmlString(), LoadOptions.PreserveWhitespace);
        XElement folder = slnxDoc.Descendants("Folder").Single();
        Assert.Equal("/f\"<1>/", folder.Attribute("Name")?.Value);
        Assert.Equal("sub/b&c.csproj", folder.Element("Project")?.Attribute("Path")?.Value);
        Assert.Equal("t\"&", folder.Element("Project")?.Attribute("Type")?.Value);

        NuspecDocument nuspec = NuspecDocument.Parse("<package><metadata><id>A</id><version>1.0</version></metadata></package>");
        nuspec.SetMetadataValue("description", payload);
        nuspec.AddFile("lib/a&b.dll", "lib/net10.0\"<x>", exclude: "*.tmp\"&");
        var nuspecDoc = XDocument.Parse(nuspec.ToXmlString(), LoadOptions.PreserveWhitespace);
        Assert.Equal(payload, nuspecDoc.Descendants("description").Single().Value);
        XElement fileElem = nuspecDoc.Descendants("file").Single();
        Assert.Equal("lib/a&b.dll", fileElem.Attribute("src")?.Value);
        Assert.Equal("lib/net10.0\"<x>", fileElem.Attribute("target")?.Value);
        Assert.Equal("*.tmp\"&", fileElem.Attribute("exclude")?.Value);

        MavenPomEditor pom = MavenPomEditor.Parse("<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion><groupId>g</groupId><artifactId>a</artifactId><version>1.0</version></project>");
        pom.SetProperty("p.val", payload);
        pom.AddModule("mod&<1>");
        var pomDoc = XDocument.Parse(pom.ToXmlString(), LoadOptions.PreserveWhitespace);
        XNamespace mns = MavenPomEditor.Pom400Namespace;
        Assert.Equal(payload, pomDoc.Descendants(mns + "p.val").Single().Value);
        Assert.Equal("mod&<1>", pomDoc.Descendants(mns + "module").Single().Value);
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
