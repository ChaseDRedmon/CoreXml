using System.Text;
using System.Text.Xml.BuildTools;
using System.Text.Xml.Localization;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private static void VerifyS4_8BuildToolsAndLocalization()
    {
        // BuildTools: MSBuild, .slnx, .nuspec, Maven POM + bounded interpolator, path containment
        const string csproj = "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"Foo\" Version='1.0.0' /></ItemGroup></Project>";
        MsBuildProjectEditor msbuild = MsBuildProjectEditor.Parse(csproj).SetPackageReferenceVersion("Foo", "2.0.0");
        Require(msbuild.ToXmlString().Contains("Version='2.0.0'", StringComparison.Ordinal), "S4.8 MSBuild patch mismatch");

        SlnxDocument slnx = SlnxDocument.Parse("<Solution><Folder Name=\"/src/\"><Project Path=\"src/A/A.csproj\" /></Folder></Solution>")
            .ReplaceProjectPath("src/A/A.csproj", "src/B/B.csproj", new BuildPathContainmentPolicy(Directory.GetCurrentDirectory()));
        Require(slnx.ToXmlString().Contains("src/B/B.csproj", StringComparison.Ordinal), "S4.8 SLNX patch mismatch");

        NuspecDocument nuspec = NuspecDocument.Parse("<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>P</id><version>1.0.0</version></metadata></package>")
            .SetVersion("1.1.0");
        Require(nuspec.ToXmlString().Contains("<version>1.1.0</version>", StringComparison.Ordinal), "S4.8 NuSpec patch mismatch");

        MavenPomEditor pom = MavenPomEditor.Parse("<project xmlns=\"http://maven.apache.org/POM/4.1.0\"><modelVersion>4.1.0</modelVersion><groupId>g</groupId><artifactId>a</artifactId><version>1.0.0</version><properties><k>v</k></properties></project>")
            .SetProperty("k", "v2");
        Require(pom.ToXmlString().Contains("<k>v2</k>", StringComparison.Ordinal), "S4.8 POM patch mismatch");
        MavenPropertyInterpolator interp = MavenPropertyInterpolator.FromPom(pom);
        Require(string.Equals(interp.Interpolate("${project.artifactId}-${project.version}"), "a-1.0.0", StringComparison.Ordinal), "S4.8 Maven interpolation mismatch");

        Require(!BuildPathContainmentPolicy.ValidateLexical("../../etc/passwd").IsAllowed, "S4.8 containment allowed traversal");

        // Localization: ResX safe read/write + permanent reject, XLIFF 1.2/2.2, Android escaping & AXML magic reject
        byte[] resxBytes = ResxSafeWriter.WriteToUtf8Bytes([new ResxEntry("Hello", ResxEntryKind.Text, "World")]);
        IReadOnlyList<ResxEntry> entries = ResxSafeReader.Read(resxBytes);
        Require(entries.Count == 1 && string.Equals(entries[0].Value, "World", StringComparison.Ordinal), "S4.8 ResX round-trip mismatch");

        bool rejectedBinaryResx = false;
        try
        {
            _ = ResxSafeReader.Read("<root><data name=\"x\" mimetype=\"application/x-microsoft.net.object.binary.base64\"><value>AA==</value></data></root>");
        }
        catch (ResxSecurityException)
        {
            rejectedBinaryResx = true;
        }
        Require(rejectedBinaryResx, "S4.8 ResX binary payload was not rejected");

        Xliff12Document x12 = Xliff12Document.Parse("<xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\"><file original=\"a\" source-language=\"en\" target-language=\"fr\"><body><trans-unit id=\"1\"><source>Hi</source><target>Old</target></trans-unit></body></file></xliff>")
            .SetTargetText("1", "Salut");
        Require(x12.ToXmlString().Contains("<target>Salut</target>", StringComparison.Ordinal), "S4.8 XLIFF 1.2 mismatch");

        Xliff2Document x2 = Xliff2Document.Parse("<xliff version=\"2.2\" srcLang=\"en\" trgLang=\"de\" xmlns=\"urn:oasis:names:tc:xliff:document:2.0\"><file id=\"f1\"><unit id=\"u1\"><segment id=\"s1\"><source>Hi</source><target>Alt</target></segment></unit></file></xliff>")
            .SetTargetText("u1", "s1", "Hallo");
        Require(x2.ToXmlString().Contains("<target>Hallo</target>", StringComparison.Ordinal), "S4.8 XLIFF 2.2 mismatch");

        bool rejectedAxml = false;
        try
        {
            _ = AndroidResourceXmlEditor.Parse([0x03, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00]);
        }
        catch (AndroidBinaryXmlException)
        {
            rejectedAxml = true;
        }
        Require(rejectedAxml, "S4.8 Android AXML magic header was not rejected");

        AndroidResourceXmlEditor android = AndroidResourceXmlEditor.Parse("<resources xmlns:xliff=\"urn:oasis:names:tc:xliff:document:1.2\"><string name=\"k\">Hi <xliff:g id=\"n\">%1$s</xliff:g></string></resources>")
            .SetString("k", "@Don't %1$s");
        Require(android.ToXmlString().Contains(@"\@Don\'t %1$s", StringComparison.Ordinal), "S4.8 Android patch mismatch");

        Console.WriteLine("  OK S4.8 System.Text.Xml.BuildTools + System.Text.Xml.Localization");
    }
}
