using System.Buffers;
using System.Text;
using CoreXml.TestSupport;
using CoreXml.Trivia;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Localization.Tests;

[TestFixture]
public sealed class LocalizationFailurePathTests
{
    [Test]
    public void ResxSafeWriter_TextKindWithResXFileRefTypeName_RejectedFailClosed()
    {
        var bypassEntry = new ResxEntry(
            Name: "Evil",
            Kind: ResxEntryKind.Text,
            Value: "../../etc/passwd;System.String",
            Comment: null,
            TypeName: "System.Resources.ResXFileRef, System.Windows.Forms",
            FileRef: null,
            PreserveWhitespace: false);

        var output = new ArrayBufferWriter<byte>();
        ResxSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() =>
            ResxSafeWriter.Write(output, [bypassEntry], repositoryRoot: "/tmp"));
        ex.FailureKind.ShouldBe(ResxSecurityFailureKind.UnsafeType);
        output.WrittenCount.ShouldBe(0);
    }

    [Test]
    public void ResxSafeWriter_SecondEntryFailsValidation_CommitsZeroPartialBytesToCallerBuffer()
    {
        var validEntry = new ResxEntry("Greeting", ResxEntryKind.Text, "Hello", null, null, null, false);
        var badEntry = new ResxEntry("", ResxEntryKind.Text, "Bad", null, null, null, false);

        var output = new ArrayBufferWriter<byte>();
        ResxSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<ResxSecurityException>(() =>
            ResxSafeWriter.Write(output, [validEntry, badEntry]));
        ex.FailureKind.ShouldBe(ResxSecurityFailureKind.MalformedEntry);
        output.WrittenCount.ShouldBe(0);
    }

    [Test]
    public void Xliff2Document_InvalidRawXmlOrState_LeavesEditorClean()
    {
        const string xml = """
            <xliff xmlns="urn:oasis:names:tc:xliff:document:2.0" version="2.0" srcLang="en" trgLang="fr">
              <file id="f1">
                <unit id="u1">
                  <segment id="s1">
                    <source>Hello</source>
                    <target>Bonjour</target>
                  </segment>
                </unit>
              </file>
            </xliff>
            """;

        Xliff2Document doc = Xliff2Document.Parse(xml);
        int before = doc.EditCount;

        Should.Throw<Exception>(() =>
            doc.SetTargetRawXml("u1", "s1", "<unclosed>", state: "translated"));
        doc.EditCount.ShouldBe(before);

        Should.Throw<FormatException>(() =>
            doc.SetTargetText("u1", "s1", "Bonjour", state: "bad\0state"));
        doc.EditCount.ShouldBe(before);

        // Subsequent valid edit still succeeds cleanly on the untouched editor
        doc.SetTargetRawXml("u1", "s1", "<pc id=\"1\">Salut</pc>", state: "translated");
        string result = doc.ToXmlString();
        result.ShouldContain("state=\"translated\"");
        result.ShouldContain("<pc id=\"1\">Salut</pc>");
    }

    [Test]
    public void Xliff12Document_InvalidRawXml_LeavesEditorClean()
    {
        const string xml = """
            <xliff xmlns="urn:oasis:names:tc:xliff:document:1.2" version="1.2">
              <file original="app.strings" source-language="en" target-language="fr" datatype="plaintext">
                <body>
                  <trans-unit id="u1">
                    <source>Hello</source>
                    <target>Bonjour</target>
                  </trans-unit>
                </body>
              </file>
            </xliff>
            """;

        Xliff12Document doc = Xliff12Document.Parse(xml);
        Should.Throw<Exception>(() => doc.SetTargetRawXml("u1", "<broken"));
        doc.EditCount.ShouldBe(0);

        doc.SetTargetRawXml("u1", "<g id=\"1\">Salut</g>");
        doc.ToXmlString().ShouldContain("<g id=\"1\">Salut</g>");
    }

    [Test]
    public void AndroidResourceXmlEditor_InvalidPlaceholderXml_LeavesEditorClean()
    {
        const string xml = """
            <resources>
              <string name="greeting">Hello</string>
            </resources>
            """;

        AndroidResourceXmlEditor editor = AndroidResourceXmlEditor.Parse(xml);
        Should.Throw<Exception>(() => editor.SetStringWithPlaceholders("greeting", "<broken"));
        editor.EditCount.ShouldBe(0);

        editor.SetStringWithPlaceholders("greeting", "Hello <b>world</b>", translatable: false);
        string updated = editor.ToXmlString();
        updated.ShouldContain("translatable=\"false\"");
        updated.ShouldContain("<b>world</b>");
    }

    [Test]
    public void AndroidAndXliff2_MaxNameLengthPreValidation_LeavesEditorsCleanOnFault()
    {
        AndroidResourceXmlEditor android = AndroidResourceXmlEditor.Parse(
            "<resources><string name=\"a\">x</string></resources>",
            new XmlTriviaOptions { MaxNameLength = 9 });
        XmlProcessingException androidEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            android.SetString("a", "y", translatable: false));
        androidEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        android.EditCount.ShouldBe(0);

        const string xliff2 = """
            <xliff xmlns="urn:oasis:names:tc:xliff:document:2.0" version="2.0" srcLang="en" trgLang="fr">
              <file id="f1">
                <unit id="u1">
                  <segment id="s1">
                    <source>Hi</source>
                    <target>Salut</target>
                  </segment>
                </unit>
              </file>
            </xliff>
            """;
        Xliff2Document doc = Xliff2Document.Parse(xliff2, new XmlTriviaOptions { MaxNameLength = 8 });
        XmlProcessingException xliffEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            doc.SetTargetText("u1", "s1", "Bonjour", preserveWhitespace: true));
        xliffEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        doc.EditCount.ShouldBe(0);
    }

    [Test]
    public void Xliff2Document_RepeatedStateEditOnTargetlessSegment_DoesNotCommitDuplicateTarget()
    {
        const string xml = """
            <xliff xmlns="urn:oasis:names:tc:xliff:document:2.0" version="2.0" srcLang="en" trgLang="fr">
              <file id="f1">
                <unit id="u1">
                  <segment id="s1">
                    <source>Hello</source>
                  </segment>
                </unit>
              </file>
            </xliff>
            """;

        Xliff2Document doc1 = Xliff2Document.Parse(xml);
        doc1.SetTargetText("u1", "s1", "Bonjour", state: "translated");
        int countAfterFirst = doc1.EditCount;

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            doc1.SetTargetText("u1", "s1", "Salut", state: "reviewed"));
        doc1.EditCount.ShouldBe(countAfterFirst);
        string out1 = doc1.ToXmlString();
        out1.IndexOf("<target>", StringComparison.Ordinal).ShouldBe(out1.LastIndexOf("<target>", StringComparison.Ordinal));

        Xliff2Document doc2 = Xliff2Document.Parse(xml);
        doc2.SetTargetRawXml("u1", "s1", "<pc id=\"1\">Bonjour</pc>", state: "translated");
        int countAfterFirstRaw = doc2.EditCount;

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            doc2.SetTargetRawXml("u1", "s1", "<pc id=\"1\">Salut</pc>", state: "reviewed"));
        doc2.EditCount.ShouldBe(countAfterFirstRaw);
        string out2 = doc2.ToXmlString();
        out2.IndexOf("<target>", StringComparison.Ordinal).ShouldBe(out2.LastIndexOf("<target>", StringComparison.Ordinal));
    }
}
