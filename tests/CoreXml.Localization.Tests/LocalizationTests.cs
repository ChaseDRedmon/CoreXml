using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Localization;
using CoreXml.Trivia;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Localization.Tests;

public sealed class LocalizationTests
{
    [Test]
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
            readBack.Count.ShouldBe(3);
            readBack[0].Value.ShouldBe("Hello & welcome!");
            readBack[1].Kind.ShouldBe(ResxEntryKind.Primitive);
            readBack[2].Kind.ShouldBe(ResxEntryKind.FileRef);
            readBack[2].FileRef!.RelativePath.ShouldBe("assets/banner.txt");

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
            Encoding.UTF8.GetString(patched).ShouldBe(expected);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }
    [TestCase("application/x-microsoft.net.object.binary.base64")]
    [TestCase("APPLICATION/X-MICROSOFT.NET.OBJECT.BINARY.BASE64")]
    [TestCase("application/x-microsoft.net.object.soap.base64")]
    [TestCase("application/x-microsoft.net.object.bytearray.base64")]
    [TestCase("application/octet-stream")]
    public void ResxSafeReader_permanently_rejects_unsafe_mimetypes(string mimeType)
    {
        string xml = $"""
            <root>
              <data name="RcePayload" mimetype="{mimeType}">
                <value>AAEAAAD/////AQAAAAAAAAAEAQ==</value>
              </data>
            </root>
            """;

        ResxSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() => ResxSafeReader.Read(xml));
        ex.FailureKind.ShouldBe(ResxSecurityFailureKind.UnsafeMimeType);
        ex.EntryName.ShouldBe("RcePayload");
    }
    [TestCase("System.Drawing.Bitmap, System.Drawing")]
    [TestCase("System.Diagnostics.Process, System")]
    [TestCase("System.Windows.Data.ObjectDataProvider, PresentationFramework")]
    [TestCase("Contoso.EvilTypeConverter, Contoso.Evil")]
    [TestCase("System.Int32, EvilAssembly")]
    [TestCase("System.Collections.Generic.List`1[[System.String, mscorlib]], mscorlib")]
    public void ResxSafeReader_permanently_rejects_arbitrary_type_converters(string unsafeType)
    {
        string xml = $"""
            <root>
              <data name="Gadget" type="{unsafeType}">
                <value>payload</value>
              </data>
            </root>
            """;

        ResxSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() => ResxSafeReader.Read(xml));
        ex.FailureKind.ShouldBe(ResxSecurityFailureKind.UnsafeType);
    }

    [Test]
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
                ResxSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() => ResxSafeReader.Read(xml, new ResxReaderOptions { RepositoryRoot = tempRoot }));
                ex.FailureKind.ShouldBe(ResxSecurityFailureKind.UnsafeFileRefPath);
            }

            const string dtd = "<!DOCTYPE root [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><root><data name=\"A\"><value>&e;</value></data></root>";
            ResxSecurityException dtdEx = ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() => ResxSafeReader.Read(dtd));
            dtdEx.FailureKind.ShouldBe(ResxSecurityFailureKind.DtdProhibited);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
            DeleteTempDirectory(outsideRoot);
        }
    }

    [Test]
    public void ResxSafeReader_rejects_dangling_symlinks_control_chars_and_encoded_traversal()
    {
        string tempRoot = CreateTempDirectory();
        string outsideRoot = CreateTempDirectory();
        try
        {
            File.CreateSymbolicLink(Path.Combine(tempRoot, "dangling.txt"), Path.Combine(outsideRoot, "missing.txt"));
            Directory.CreateSymbolicLink(Path.Combine(tempRoot, "dangling-dir"), Path.Combine(outsideRoot, "missing-dir"));

            string[] badPaths =
            [
                "dangling.txt;System.String, mscorlib;utf-8",
                "dangling-dir/sub.txt;System.String, mscorlib;utf-8",
                "a\tb.txt;System.String, mscorlib;utf-8",
                "a\rb.txt;System.String, mscorlib;utf-8",
                "a\nb.txt;System.String, mscorlib;utf-8",
                "%2e%2e/secret.txt;System.String, mscorlib;utf-8",
                "a%2fb.txt;System.String, mscorlib;utf-8",
                "a%252fb.txt;System.String, mscorlib;utf-8",
            ];

            foreach (string bad in badPaths)
            {
                string xml = $"<root><data name=\"F\" type=\"System.Resources.ResXFileRef, System.Windows.Forms\"><value>{bad}</value></data></root>";
                ResxSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() => ResxSafeReader.Read(xml, new ResxReaderOptions { RepositoryRoot = tempRoot }));
                ex.FailureKind.ShouldBe(ResxSecurityFailureKind.UnsafeFileRefPath);
            }

            // '#' is treated as literal filename content, never silently stripped as a URI fragment.
            const string hashTraversal = "<root><data name=\"F\" type=\"System.Resources.ResXFileRef, System.Windows.Forms\"><value>dir/file#../../etc/passwd;System.String, mscorlib;utf-8</value></data></root>";
            ResxSecurityException hashEx = ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() => ResxSafeReader.Read(hashTraversal, new ResxReaderOptions { RepositoryRoot = tempRoot }));
            hashEx.FailureKind.ShouldBe(ResxSecurityFailureKind.UnsafeFileRefPath);

            const string hashLiteral = "<root><data name=\"F\" type=\"System.Resources.ResXFileRef, System.Windows.Forms\"><value>dir/file#v2.txt;System.String, mscorlib;utf-8</value></data></root>";
            IReadOnlyList<ResxEntry> entries = ResxSafeReader.Read(hashLiteral, new ResxReaderOptions { RepositoryRoot = tempRoot });
            entries.ShouldHaveSingleItem().FileRef!.RelativePath.ShouldBe("dir/file#v2.txt");
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
            DeleteTempDirectory(outsideRoot);
        }
    }

    [Test]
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
        doc.Files.ShouldHaveSingleItem();
        doc.Files[0].SourceLanguage.ShouldBe("en-US");
        doc.Files[0].TargetLanguage.ShouldBe("fr-CA");
        Xliff12TransUnit u1 = doc.Files[0].Units[0];
        u1.Source.PreserveWhitespace.ShouldBeTrue();
        u1.Source.InlineCodes.Select(static c => c.Name).ToArray().ShouldBe(["g", "ph", "x"]);

        doc.SetTargetRawXml("u1", "  Salut <g id=\"1\"><ph id=\"2\">{0}</ph></g>  ", preserveWhitespace: true);
        doc.SetTargetText("u2", "Pas encore", preserveWhitespace: true);
        string patched = doc.ToXmlString();
        patched.ShouldContain("<!-- XLIFF 1.2 comment -->",Shouldly.Case.Sensitive);
        patched.ShouldContain("  Salut <g id=\"1\"><ph id=\"2\">{0}</ph></g>  ",Shouldly.Case.Sensitive);
        patched.ShouldContain("<target xml:space=\"preserve\">Pas encore</target>",Shouldly.Case.Sensitive);

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Xliff12Document.Parse("<xliff version=\"1.2\"><file original=\"a\" source-language=\"en_US\"><body/></file></xliff>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Xliff12Document.Parse("<!DOCTYPE xliff []><xliff version=\"1.2\"/>"));
    }
    [TestCase("2.0")]
    [TestCase("2.1")]
    [TestCase("2.2")]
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
        doc.Version.ShouldBe(version);
        doc.NamespaceUri.ShouldBe(Xliff2Document.Xliff20Namespace);
        IReadOnlyList<XliffInlineCode> codes = doc.Files[0].Units[0].Segments[0].Source.InlineCodes;
        codes.Select(static c => c.Name).ToArray().ShouldBe(["pc", "ph", "sc", "ec"]);

        doc.SetTargetText("u1", "s1", "Jetzt klicken", state: "translated", preserveWhitespace: true);
        string patched = doc.ToXmlString();
        patched.ShouldContain($"<!-- XLIFF {version} -->",Shouldly.Case.Sensitive);
        patched.ShouldContain("state=\"translated\"",Shouldly.Case.Sensitive);
        patched.ShouldContain("xml:space=\"preserve\">Jetzt klicken</target>",Shouldly.Case.Sensitive);

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Xliff2Document.Parse("<xliff version=\"3.0\" srcLang=\"en\" />"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Xliff2Document.Parse("<xliff version=\"2.1\" srcLang=\"123\" />"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Xliff2Document.Parse("<!DOCTYPE xliff []><xliff version=\"2.0\" srcLang=\"en\"/>"));
    }

    [Test]
    public void AndroidResourceXmlEditor_rejects_binary_axml_and_handles_escaping_and_xliff_g()
    {
        byte[] axml = [0x03, 0x00, 0x08, 0x00, 0x10, 0x00, 0x00, 0x00];
        AndroidBinaryXmlException binEx = ShouldlyTestExtensions.ShouldThrowExact<AndroidBinaryXmlException>(() => AndroidResourceXmlEditor.Parse(axml));
        binEx.MagicHeader.ShouldBe(AndroidBinaryXmlException.AxmlMagicHeader);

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
        editor.Strings.Count.ShouldBe(2);
        editor.Strings[0].Placeholders.ShouldHaveSingleItem();
        editor.Strings[0].Placeholders[0].Id.ShouldBe("name");
        editor.Strings[0].Placeholders[0].Content.ShouldBe("%1$s");
        AndroidResourceXmlEditor.GetAttributesByPrefix(editor.Strings[0].Element, "tools").ShouldHaveSingleItem();
        AndroidResourceXmlEditor.GetAttributesByPrefix(editor.Strings[1].Element, "android").ShouldHaveSingleItem();
        AndroidResourceXmlEditor.GetAttributesByPrefix(editor.Strings[1].Element, "app").ShouldHaveSingleItem();

        string escaped = AndroidResourceXmlEditor.EscapeAndroidString("@Don't \"ask\" %1$s\nline\\2");
        escaped.ShouldBe(@"\@Don\'t \""ask\"" %1$s\nline\\2");
        AndroidResourceXmlEditor.UnescapeAndroidString(escaped).ShouldBe("@Don't \"ask\" %1$s\nline\\2");
        AndroidResourceXmlEditor.EscapeAndroidString("?attr/color").ShouldBe(@"\?attr/color");

        editor.SetString("unchanged", "?What's \"new\" %2$d");
        editor.AddString("added", "Ok'ay");
        string patched = editor.ToXmlString();
        patched.ShouldContain("<!-- Android strings -->",Shouldly.Case.Sensitive);
        patched.ShouldContain(@"\?What\'s \""new\"" %2$d",Shouldly.Case.Sensitive);
        patched.ShouldContain(@"<string name=""added"">Ok\'ay</string>",Shouldly.Case.Sensitive);

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => AndroidResourceXmlEditor.Parse("<!DOCTYPE resources []><resources/>"));
    }
    [TestCase("application/x-microsoft.net.object.binary.base64",null)]
    [TestCase("application/x-microsoft.net.object.soap.base64",null)]
    [TestCase("application/x-microsoft.net.object.bytearray.base64",null)]
    [TestCase(null,"System.Drawing.Bitmap, System.Drawing")]
    public void ResxSafeReader_and_UpdateEntryMinimalDiff_reject_unsafe_metadata_elements(string? mimeType, string? unsafeType)
    {
        string attr = mimeType is not null ? $"mimetype=\"{mimeType}\"" : $"type=\"{unsafeType}\"";
        string xml = $"<root><metadata name=\"Designer\" {attr}><value>AAEAAAD/////</value></metadata><data name=\"A\"><value>ok</value></data></root>";

        ResxSecurityFailureKind expected = mimeType is not null ? ResxSecurityFailureKind.UnsafeMimeType : ResxSecurityFailureKind.UnsafeType;
        ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() => ResxSafeReader.Read(xml)).FailureKind.ShouldBe(expected);
        ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() => ResxSafeWriter.UpdateEntryMinimalDiff(Encoding.UTF8.GetBytes(xml), "A", "new")).FailureKind.ShouldBe(expected);
    }

    [Test]
    public void ResxSafeWriter_validates_fileref_updates_semicolons_and_wraps_dtd()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "assets"));
            File.WriteAllText(Path.Combine(tempRoot, "assets", "a.txt"), "ok");
            File.WriteAllText(Path.Combine(tempRoot, "assets", "b.txt"), "ok2");

            const string existing =
                "<root><data name=\"Banner\" type=\"System.Resources.ResXFileRef, System.Windows.Forms\">" +
                "<value>assets/a.txt;System.String, mscorlib;utf-8</value></data></root>";

            var opts = new ResxReaderOptions { RepositoryRoot = tempRoot };
            ResxSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(                () => ResxSafeWriter.UpdateEntryMinimalDiff(Encoding.UTF8.GetBytes(existing), "Banner", "../../etc/passwd;System.String, mscorlib;utf-8", options: opts));
            ex.FailureKind.ShouldBe(ResxSecurityFailureKind.UnsafeFileRefPath);

            byte[] validUpdate = ResxSafeWriter.UpdateEntryMinimalDiff(Encoding.UTF8.GetBytes(existing), "Banner", "assets/b.txt;System.String, mscorlib;utf-8", options: opts);
            Encoding.UTF8.GetString(validUpdate).ShouldContain("assets/b.txt",Shouldly.Case.Sensitive);

            // Reject semicolon smuggling inside ResxFileRef.RelativePath
            var smuggled = new ResxEntry("Bad", ResxEntryKind.FileRef, string.Empty, FileRef: new ResxFileRef("assets/a.txt;../../etc/passwd", "System.String, mscorlib", "utf-8"));
            ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() => ResxSafeWriter.WriteToUtf8Bytes([smuggled], tempRoot)).FailureKind.ShouldBe(                ResxSecurityFailureKind.UnsafeFileRefPath);

            // Reject DEL control char in ResXFileRef path
            var delPath = new ResxEntry("Del", ResxEntryKind.FileRef, "assets/a\u007Fb.txt;System.String, mscorlib;utf-8");
            ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() => ResxSafeWriter.WriteToUtf8Bytes([delPath], tempRoot)).FailureKind.ShouldBe(                ResxSecurityFailureKind.UnsafeFileRefPath);

            // UpdateEntryMinimalDiff wraps DtdProhibited in ResxSecurityException
            const string dtd = "<!DOCTYPE root []><root><data name=\"A\"><value>1</value></data></root>";
            ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() => ResxSafeWriter.UpdateEntryMinimalDiff(Encoding.UTF8.GetBytes(dtd), "A", "2")).FailureKind.ShouldBe(                ResxSecurityFailureKind.DtdProhibited);
        }
        finally
        {
            DeleteTempDirectory(tempRoot);
        }
    }

    [Test]
    public void Xliff_SetTargetRawXml_preserves_target_attributes_and_rejects_lone_x_or_i_bcp47()
    {
        const string xliff12 =
            "<xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">" +
            "<file original=\"a\" source-language=\"x-custom\" target-language=\"i-klingon\"><body>" +
            "<trans-unit id=\"u1\"><source>Hi</source><target state=\"needs-review-translation\" xml:lang=\"fr\" xml:space=\"preserve\">  Old  </target></trans-unit>" +
            "</body></file></xliff>";
        Xliff12Document d12 = Xliff12Document.Parse(xliff12);
        d12.SetTargetRawXml("u1", "  <g id=\"1\">New</g>  ", preserveWhitespace: false);
        string p12 = d12.ToXmlString();
        p12.ShouldContain("state=\"needs-review-translation\"",Shouldly.Case.Sensitive);
        p12.ShouldContain("xml:lang=\"fr\"",Shouldly.Case.Sensitive);
        p12.ShouldContain("xml:space=\"preserve\"",Shouldly.Case.Sensitive);

        const string xliff2 =
            "<xliff version=\"2.1\" srcLang=\"en\" trgLang=\"de\" xmlns=\"urn:oasis:names:tc:xliff:document:2.0\">" +
            "<file id=\"f1\"><unit id=\"u1\"><segment id=\"s1\"><source>Hi</source>" +
            "<target xml:lang=\"de\" xml:space=\"preserve\" subState=\"custom\">  Alt  </target></segment></unit></file></xliff>";
        Xliff2Document d2 = Xliff2Document.Parse(xliff2);
        d2.SetTargetRawXml("u1", "s1", "  <ph id=\"1\"/>Neu  ", preserveWhitespace: false);
        string p2 = d2.ToXmlString();
        p2.ShouldContain("xml:lang=\"de\"",Shouldly.Case.Sensitive);
        p2.ShouldContain("xml:space=\"preserve\"",Shouldly.Case.Sensitive);
        p2.ShouldContain("subState=\"custom\"",Shouldly.Case.Sensitive);

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Xliff12Document.Parse("<xliff version=\"1.2\"><file original=\"a\" source-language=\"x\"><body/></file></xliff>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Xliff2Document.Parse("<xliff version=\"2.1\" srcLang=\"i\" />"));
    }

    [Test]
    public void AndroidResourceXmlEditor_Parse_string_rejects_latin1_decoded_axml_header()
    {
        ShouldlyTestExtensions.ShouldThrowExact<AndroidBinaryXmlException>(() => AndroidResourceXmlEditor.Parse("\u0003\u0000\u0008\u0000rest"));
        ShouldlyTestExtensions.ShouldThrowExact<AndroidBinaryXmlException>(() => AndroidResourceXmlEditor.Parse("\u0003\u0008rest"));
    }

    [Test]
    public void Localization_editors_auto_escape_and_reject_malformed_raw_xml()
    {
        const string payload = "a&b<c>\"d\"'e'";

        // RESX minimal-diff append + comment insertion with CRLF and special characters.
        const string resx =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<root>\r\n" +
            "  <data name=\"Existing\" xml:space=\"preserve\">\r\n" +
            "    <value>old</value>\r\n" +
            "  </data>\r\n" +
            "</root>\r\n";
        byte[] withComment = ResxSafeWriter.UpdateEntryMinimalDiff(Encoding.UTF8.GetBytes(resx), "Existing", payload, comment: payload);
        byte[] withNew = ResxSafeWriter.UpdateEntryMinimalDiff(withComment, "New\"<&Key", payload, comment: "c<&\"");
        string resxText = Encoding.UTF8.GetString(withNew);
        resxText.ShouldContain("\r\n    <comment>",Shouldly.Case.Sensitive);
        IReadOnlyList<ResxEntry> readBack = ResxSafeReader.Read(withNew);
        readBack.Count.ShouldBe(2);
        readBack[0].Value.ShouldBe(payload);
        readBack[0].Comment.ShouldBe(payload);
        readBack[1].Name.ShouldBe("New\"<&Key");
        readBack[1].Value.ShouldBe(payload);
        readBack[1].Comment.ShouldBe("c<&\"");

        // Android AddString auto-escaping & SetStringWithPlaceholders rejects malformed markup / DTD.
        AndroidResourceXmlEditor android = AndroidResourceXmlEditor.Parse("<resources xmlns:xliff=\"urn:oasis:names:tc:xliff:document:1.2\"><string name=\"a\">1</string></resources>");
        android.AddString("b\"<&", "val<&>\"");
        android.SetStringWithPlaceholders("a", "Hi <xliff:g id=\"u\">%1$s</xliff:g>!", translatable: false);
        AndroidResourceXmlEditor androidReparsed = AndroidResourceXmlEditor.Parse(android.ToXmlString());
        AndroidStringEntry added = androidReparsed.Strings.Single(static s => string.Equals(s.Name, "b\"<&", StringComparison.Ordinal));
        AndroidStringEntry replaced = androidReparsed.Strings.Single(static s => string.Equals(s.Name, "a", StringComparison.Ordinal));
        added.RawInnerXml.Replace("&lt;", "<", StringComparison.Ordinal).Replace("&gt;", ">", StringComparison.Ordinal).Replace("&amp;", "&", StringComparison.Ordinal).ShouldBe("val<&>\\\"");
        replaced.Translatable.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => AndroidResourceXmlEditor.Parse("<resources><string name=\"a\">1</string></resources>").SetStringWithPlaceholders("a", "<unclosed>"));

        // XLIFF 1.2 & 2.x insert auto-escaped target text and reject malformed target raw XML.
        const string x12Xml = "<xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\"><file original=\"a\" source-language=\"en\"><body><trans-unit id=\"u1\"><source>Hi</source></trans-unit></body></file></xliff>";
        Xliff12Document x12 = Xliff12Document.Parse(x12Xml);
        x12.SetTargetText("u1", payload, preserveWhitespace: true);
        Xliff12Document.Parse(x12.ToXmlString()).Files[0].Units[0].Target!.PlainText.ShouldBe(payload);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Xliff12Document.Parse(x12Xml).SetTargetRawXml("u1", "<g id=\"1\">unclosed"));

        const string x2Xml = "<xliff version=\"2.1\" srcLang=\"en\" xmlns=\"urn:oasis:names:tc:xliff:document:2.0\"><file id=\"f1\"><unit id=\"u1\"><segment id=\"s1\"><source>Hi</source></segment></unit></file></xliff>";
        Xliff2Document x2 = Xliff2Document.Parse(x2Xml);
        x2.SetTargetText("u1", "s1", payload, state: "translated", preserveWhitespace: true);
        Xliff2Document.Parse(x2.ToXmlString()).Files[0].Units[0].Segments[0].Target!.PlainText.ShouldBe(payload);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Xliff2Document.Parse(x2Xml).SetTargetRawXml("u1", "s1", "<ph id=\"1\">unclosed"));
    }

    [Test]
    public void Issue1278_Xliff12AndXliff2_DeepNestedGroupsAndInlineCodes_TraverseIterativelyInOrder()
    {
        const int nesting = 300;
        var opts = new XmlTriviaOptions { MaxDepth = 1024 };

        // XLIFF 1.2: deeply nested <group> + deeply nested <g> inline codes + sibling order check
        var sb12 = new StringBuilder();
        sb12.Append("<xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\"><file original=\"a\" source-language=\"en\"><body>");
        sb12.Append("<trans-unit id=\"u0\"><source>first</source></trans-unit>");
        for (int i = 0; i < nesting; i++) sb12.Append("<group>");
        sb12.Append("<trans-unit id=\"u1\"><source>");
        for (int i = 0; i < nesting; i++) sb12.Append(CultureInfo.InvariantCulture, $"<g id=\"g{i}\">");
        sb12.Append("inner");
        for (int i = 0; i < nesting; i++) sb12.Append("</g>");
        sb12.Append("</source></trans-unit>");
        for (int i = 0; i < nesting; i++) sb12.Append("</group>");
        sb12.Append("<trans-unit id=\"u2\"><source>last</source></trans-unit>");
        sb12.Append("</body></file></xliff>");

        Xliff12Document d12 = Xliff12Document.Parse(sb12.ToString(), opts);
        d12.Files[0].Units.Select(u => u.Id).ToArray().ShouldBe(["u0", "u1", "u2"]);
        IReadOnlyList<XliffInlineCode> codes12 = d12.Files[0].Units[1].Source.InlineCodes;
        codes12.Count.ShouldBe(nesting);
        codes12[0].Id.ShouldBe("g0");
        codes12[0].Depth.ShouldBe(0);
        codes12[nesting - 1].Id.ShouldBe($"g{nesting - 1}");
        codes12[nesting - 1].Depth.ShouldBe(nesting - 1);

        // XLIFF 2.1: deeply nested <group> + deeply nested <pc> inline codes + sibling order check
        var sb2 = new StringBuilder();
        sb2.Append("<xliff version=\"2.1\" srcLang=\"en\" xmlns=\"urn:oasis:names:tc:xliff:document:2.0\"><file id=\"f1\">");
        sb2.Append("<unit id=\"u0\"><segment><source>first</source></segment></unit>");
        for (int i = 0; i < nesting; i++) sb2.Append("<group>");
        sb2.Append("<unit id=\"u1\"><segment><source>");
        for (int i = 0; i < nesting; i++) sb2.Append(CultureInfo.InvariantCulture, $"<pc id=\"p{i}\">");
        sb2.Append("inner");
        for (int i = 0; i < nesting; i++) sb2.Append("</pc>");
        sb2.Append("</source></segment></unit>");
        for (int i = 0; i < nesting; i++) sb2.Append("</group>");
        sb2.Append("<unit id=\"u2\"><segment><source>last</source></segment></unit>");
        sb2.Append("</file></xliff>");

        Xliff2Document d2 = Xliff2Document.Parse(sb2.ToString(), opts);
        d2.Files[0].Units.Select(u => u.Id).ToArray().ShouldBe(["u0", "u1", "u2"]);
        IReadOnlyList<XliffInlineCode> codes2 = d2.Files[0].Units[1].Segments[0].Source.InlineCodes;
        codes2.Count.ShouldBe(nesting);
        codes2[0].Id.ShouldBe("p0");
        codes2[0].Depth.ShouldBe(0);
        codes2[nesting - 1].Id.ShouldBe($"p{nesting - 1}");
        codes2[nesting - 1].Depth.ShouldBe(nesting - 1);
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
