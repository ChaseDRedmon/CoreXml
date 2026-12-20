using System.Text;
using System.Text.Xml;
using System.Text.Xml.Localization;
using Xunit;

namespace SystemTextXml.Localization.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void ResxSafeReader_and_Writer_round_trip_safe_entries_and_minimal_diff()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "assets"));
            File.WriteAllText(Path.Combine(tempRoot, "assets", "banner.txt"), "hello");

            ResxEntry[] entries =
            [
                new("Greeting", ResxEntryKind.Text, "Hello & welcome!", "Shown on startup"),
                new("RetryCount", ResxEntryKind.Primitive, "3", TypeName: "System.Int32, mscorlib"),
                new("Banner", ResxEntryKind.FileRef, "assets/banner.txt;System.String, mscorlib;utf-8"),
            ];

            byte[] written = ResxSafeWriter.WriteToUtf8Bytes(entries, tempRoot);
            IReadOnlyList<ResxEntry> readBack = ResxSafeReader.Read(written, new ResxReaderOptions { RepositoryRoot = tempRoot });
            Assert.Equal(3, readBack.Count);
            Assert.Equal("Hello & welcome!", readBack[0].Value);
            Assert.Equal(ResxEntryKind.Primitive, readBack[1].Kind);
            Assert.Equal(ResxEntryKind.FileRef, readBack[2].Kind);
            Assert.Equal("assets/banner.txt", readBack[2].FileRef!.RelativePath);

            const string existing =
                "<?xml version='1.0' encoding='utf-8'?>\r\n" +
                "<!-- preserve me -->\r\n" +
                "<root>\r\n" +
                "  <resheader name=\"resmimetype\"><value>text/microsoft-resx</value></resheader>\r\n" +
                "  <data name=\"A\" xml:space=\"preserve\">\r\n" +
                "    <value>old</value>\r\n" +
                "  </data>\r\n" +
                "  <data name=\"B\" xml:space=\"preserve\">\r\n" +
                "    <value>keep &amp; verbatim</value>\r\n" +
                "  </data>\r\n" +
                "</root>\r\n";
            byte[] patched = ResxSafeWriter.UpdateEntryMinimalDiff(Encoding.UTF8.GetBytes(existing), "A", "new");
            string expected = existing.Replace("<value>old</value>", "<value>new</value>", StringComparison.Ordinal);
            Assert.Equal(expected, Encoding.UTF8.GetString(patched));
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Theory]
    [InlineData("application/x-microsoft.net.object.binary.base64")]
    [InlineData("APPLICATION/X-MICROSOFT.NET.OBJECT.BINARY.BASE64")]
    [InlineData("application/x-microsoft.net.object.soap.base64")]
    [InlineData("application/x-microsoft.net.object.bytearray.base64")]
    [InlineData("application/octet-stream")]
    public void ResxSafeReader_permanently_rejects_unsafe_mimetypes(string mimeType)
    {
        string xml = $"""
            <root>
              <data name="RcePayload" mimetype="{mimeType}">
                <value>AAEAAAD/////AQAAAAAAAAAEAQ==</value>
              </data>
            </root>
            """;

        ResxSecurityException ex = Assert.Throws<ResxSecurityException>(() => ResxSafeReader.Read(xml));
        Assert.Equal(ResxSecurityFailureKind.UnsafeMimeType, ex.FailureKind);
        Assert.Equal("RcePayload", ex.EntryName);
    }

    [Theory]
    [InlineData("System.Drawing.Bitmap, System.Drawing")]
    [InlineData("System.Diagnostics.Process, System")]
    [InlineData("System.Windows.Data.ObjectDataProvider, PresentationFramework")]
    [InlineData("Contoso.EvilTypeConverter, Contoso.Evil")]
    [InlineData("System.Int32, EvilAssembly")]
    [InlineData("System.Collections.Generic.List`1[[System.String, mscorlib]], mscorlib")]
    public void ResxSafeReader_permanently_rejects_arbitrary_type_converters(string unsafeType)
    {
        string xml = $"""
            <root>
              <data name="Gadget" type="{unsafeType}">
                <value>payload</value>
              </data>
            </root>
            """;

        ResxSecurityException ex = Assert.Throws<ResxSecurityException>(() => ResxSafeReader.Read(xml));
        Assert.Equal(ResxSecurityFailureKind.UnsafeType, ex.FailureKind);
    }

    [Fact]
    public void ResxSafeReader_rejects_escaping_and_symlink_filerefs_and_dtd()
    {
        string tempRoot = CreateTempDirectory();
        string outsideRoot = CreateTempDirectory();
        try
        {
            string secret = Path.Combine(outsideRoot, "secret.txt");
            File.WriteAllText(secret, "secret");
            File.CreateSymbolicLink(Path.Combine(tempRoot, "link.txt"), secret);

            string[] badPaths =
            [
                "../../etc/passwd;System.String, mscorlib;utf-8",
                "/etc/passwd;System.String, mscorlib;utf-8",
                @"\\server\share\a.txt;System.String, mscorlib;utf-8",
                "file:///etc/passwd;System.String, mscorlib;utf-8",
                @"C:\secret.txt;System.String, mscorlib;utf-8",
                "link.txt;System.String, mscorlib;utf-8",
            ];

            foreach (string bad in badPaths)
            {
                string xml = $"<root><data name=\"F\" type=\"System.Resources.ResXFileRef, System.Windows.Forms\"><value>{bad}</value></data></root>";
                ResxSecurityException ex = Assert.Throws<ResxSecurityException>(() => ResxSafeReader.Read(xml, new ResxReaderOptions { RepositoryRoot = tempRoot }));
                Assert.Equal(ResxSecurityFailureKind.UnsafeFileRefPath, ex.FailureKind);
            }

            const string dtd = "<!DOCTYPE root [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><root><data name=\"A\"><value>&e;</value></data></root>";
            ResxSecurityException dtdEx = Assert.Throws<ResxSecurityException>(() => ResxSafeReader.Read(dtd));
            Assert.Equal(ResxSecurityFailureKind.DtdProhibited, dtdEx.FailureKind);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
            DeleteTempDirectory(outsideRoot);
        }
    }

    [Fact]
    public void Xliff12Document_preserves_inline_codes_trivia_and_validates_bcp47()
    {
        const string xliff12 =
            "<?xml version='1.0' encoding='utf-8'?>\n" +
            "<!-- XLIFF 1.2 comment -->\n" +
            "<xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">\n" +
            "  <file original=\"messages.res\" source-language=\"en-US\" target-language=\"fr-CA\" datatype=\"plaintext\">\n" +
            "    <body>\n" +
            "      <trans-unit id=\"u1\">\n" +
            "        <source xml:space=\"preserve\">  Hello <g id=\"1\" ctype=\"bold\"><ph id=\"2\">{0}</ph></g> <x id=\"3\"/>  </source>\n" +
            "        <target xml:space=\"preserve\">  Bonjour &amp; salut  </target>\n" +
            "      </trans-unit>\n" +
            "      <trans-unit id=\"u2\"><source>No target yet</source></trans-unit>\n" +
            "    </body>\n" +
            "  </file>\n" +
            "</xliff>\n";

        Xliff12Document doc = Xliff12Document.Parse(xliff12);
        Assert.Single(doc.Files);
        Assert.Equal("en-US", doc.Files[0].SourceLanguage);
        Assert.Equal("fr-CA", doc.Files[0].TargetLanguage);
        Xliff12TransUnit u1 = doc.Files[0].Units[0];
        Assert.True(u1.Source.PreserveWhitespace);
        Assert.Equal(["g", "ph", "x"], u1.Source.InlineCodes.Select(static c => c.Name).ToArray());

        doc.SetTargetRawXml("u1", "  Salut <g id=\"1\"><ph id=\"2\">{0}</ph></g>  ", preserveWhitespace: true);
        doc.SetTargetText("u2", "Pas encore", preserveWhitespace: true);
        string patched = doc.ToXmlString();
        Assert.Contains("<!-- XLIFF 1.2 comment -->", patched, StringComparison.Ordinal);
        Assert.Contains("  Salut <g id=\"1\"><ph id=\"2\">{0}</ph></g>  ", patched, StringComparison.Ordinal);
        Assert.Contains("<target xml:space=\"preserve\">Pas encore</target>", patched, StringComparison.Ordinal);

        Assert.Throws<FormatException>(() => Xliff12Document.Parse("<xliff version=\"1.2\"><file original=\"a\" source-language=\"en_US\"><body/></file></xliff>"));
        Assert.Throws<XmlProcessingException>(() => Xliff12Document.Parse("<!DOCTYPE xliff []><xliff version=\"1.2\"/>"));
    }

    [Theory]
    [InlineData("2.0")]
    [InlineData("2.1")]
    [InlineData("2.2")]
    public void Xliff2Document_supports_20_21_22_inline_codes_and_minimal_diff(string version)
    {
        string xml = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <!-- XLIFF {version} -->
            <xliff version="{version}" srcLang="en" trgLang="de-DE" xmlns="urn:oasis:names:tc:xliff:document:2.0">
              <file id="f1" original="app.json">
                <unit id="u1">
                  <segment id="s1" state="initial">
                    <source xml:space="preserve">Click <pc id="1"><ph id="2"/></pc> <sc id="3"/>now<ec startRef="3"/></source>
                    <target>Klick</target>
                  </segment>
                </unit>
              </file>
            </xliff>
            """;

        Xliff2Document doc = Xliff2Document.Parse(xml);
        Assert.Equal(version, doc.Version);
        Assert.Equal(Xliff2Document.Xliff20Namespace, doc.NamespaceUri);
        IReadOnlyList<XliffInlineCode> codes = doc.Files[0].Units[0].Segments[0].Source.InlineCodes;
        Assert.Equal(["pc", "ph", "sc", "ec"], codes.Select(static c => c.Name).ToArray());

        doc.SetTargetText("u1", "s1", "Jetzt klicken", state: "translated", preserveWhitespace: true);
        string patched = doc.ToXmlString();
        Assert.Contains($"<!-- XLIFF {version} -->", patched, StringComparison.Ordinal);
        Assert.Contains("state=\"translated\"", patched, StringComparison.Ordinal);
        Assert.Contains("xml:space=\"preserve\">Jetzt klicken</target>", patched, StringComparison.Ordinal);

        Assert.Throws<FormatException>(() => Xliff2Document.Parse("<xliff version=\"3.0\" srcLang=\"en\" />"));
        Assert.Throws<FormatException>(() => Xliff2Document.Parse("<xliff version=\"2.1\" srcLang=\"123\" />"));
        Assert.Throws<XmlProcessingException>(() => Xliff2Document.Parse("<!DOCTYPE xliff []><xliff version=\"2.0\" srcLang=\"en\"/>"));
    }

    [Fact]
    public void AndroidResourceXmlEditor_rejects_binary_axml_and_handles_escaping_and_xliff_g()
    {
        byte[] axml = [0x03, 0x00, 0x08, 0x00, 0x10, 0x00, 0x00, 0x00];
        AndroidBinaryXmlException binEx = Assert.Throws<AndroidBinaryXmlException>(() => AndroidResourceXmlEditor.Parse(axml));
        Assert.Equal(AndroidBinaryXmlException.AxmlMagicHeader, binEx.MagicHeader);

        const string stringsXml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<!-- Android strings -->\n" +
            "<resources xmlns:android=\"http://schemas.android.com/apk/res/android\"\n" +
            "           xmlns:app=\"http://schemas.android.com/apk/res-auto\"\n" +
            "           xmlns:tools=\"http://schemas.android.com/tools\"\n" +
            "           xmlns:xliff=\"urn:oasis:names:tc:xliff:document:1.2\">\n" +
            "  <string name=\"welcome\" tools:ignore=\"UnusedResources\">Hello <xliff:g id=\"name\" example=\"Ada\">%1$s</xliff:g>!</string>\n" +
            "  <string name=\"unchanged\" android:tag=\"keep\" app:theme=\"base\">Don\\'t touch &amp; keep</string>\n" +
            "</resources>\n";

        AndroidResourceXmlEditor editor = AndroidResourceXmlEditor.Parse(stringsXml);
        Assert.Equal(2, editor.Strings.Count);
        Assert.Single(editor.Strings[0].Placeholders);
        Assert.Equal("name", editor.Strings[0].Placeholders[0].Id);
        Assert.Equal("%1$s", editor.Strings[0].Placeholders[0].Content);
        Assert.Single(AndroidResourceXmlEditor.GetAttributesByPrefix(editor.Strings[0].Element, "tools"));
        Assert.Single(AndroidResourceXmlEditor.GetAttributesByPrefix(editor.Strings[1].Element, "android"));
        Assert.Single(AndroidResourceXmlEditor.GetAttributesByPrefix(editor.Strings[1].Element, "app"));

        string escaped = AndroidResourceXmlEditor.EscapeAndroidString("@Don't \"ask\" %1$s\nline\\2");
        Assert.Equal(@"\@Don\'t \""ask\"" %1$s\nline\\2", escaped);
        Assert.Equal("@Don't \"ask\" %1$s\nline\\2", AndroidResourceXmlEditor.UnescapeAndroidString(escaped));
        Assert.Equal(@"\?attr/color", AndroidResourceXmlEditor.EscapeAndroidString("?attr/color"));

        editor.SetString("unchanged", "?What's \"new\" %2$d");
        editor.AddString("added", "Ok'ay");
        string patched = editor.ToXmlString();
        Assert.Contains("<!-- Android strings -->", patched, StringComparison.Ordinal);
        Assert.Contains(@"\?What\'s \""new\"" %2$d", patched, StringComparison.Ordinal);
        Assert.Contains(@"<string name=""added"">Ok\'ay</string>", patched, StringComparison.Ordinal);

        Assert.Throws<XmlProcessingException>(() => AndroidResourceXmlEditor.Parse("<!DOCTYPE resources []><resources/>"));
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "stx-localization-tests-" + Guid.NewGuid().ToString("N"));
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
