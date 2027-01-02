using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CodeLists.Tests;

[TestFixture]
public sealed class CodeListsWriteStrictUtf8Tests
{
    [Test]
    public void GenericodeReader_StringOverload_EnforcesMaxBytesOnMultibyteUtf8AndRejectsUnpairedSurrogates()
    {
        // Multi-byte UTF-8 input whose UTF-16 char length <= MaxBytes, but whose UTF-8 byte length > MaxBytes.
        string gcXml =
            "<gc:CodeList xmlns:gc=\"http://docs.oasis-open.org/codelist/ns/genericode/1.0/\">" +
            "<ColumnSet><Column Id=\"code\" Use=\"required\"><ShortName>" + new string('\u20AC', 40) + "</ShortName></Column></ColumnSet>" +
            "<SimpleCodeList><Row><Value ColumnRef=\"code\"><SimpleValue>A</SimpleValue></Value></Row></SimpleCodeList>" +
            "</gc:CodeList>";

        int utf16Len = gcXml.Length;
        int utf8Len = System.Text.Encoding.UTF8.GetByteCount(gcXml);
        (utf8Len > utf16Len).ShouldBeTrue();

        CodeListsException limitEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() =>
            _ = GenericodeReader.Read(gcXml, new CodeListOptions { MaxBytes = utf16Len }));
        limitEx.FailureKind.ShouldBe(CodeListsFailureKind.LimitExceeded);

        // Exact UTF-8 byte length succeeds.
        CodeListTable table = GenericodeReader.Read(gcXml, new CodeListOptions { MaxBytes = utf8Len });
        table.ContainsCode("A").ShouldBeTrue();

        // Unpaired surrogate fails with SyntaxError and respects PrivacySafeDiagnostics.
        CodeListsException badSurrogate = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() =>
            _ = GenericodeReader.Read("<r>\uD800</r>", new CodeListOptions { PrivacySafeDiagnostics = false }));
        badSurrogate.FailureKind.ShouldBe(CodeListsFailureKind.SyntaxError);

        CodeListsException privacyBad = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() =>
            _ = GenericodeReader.Read("<r>\uD800</r>", new CodeListOptions { PrivacySafeDiagnostics = true }));
        privacyBad.FailureKind.ShouldBe(CodeListsFailureKind.SyntaxError);
        privacyBad.InnerException.ShouldBeNull();
    }

    [Test]
    public void CvaCompiler_StringOverload_EnforcesMaxBytesOnMultibyteUtf8AndRejectsUnpairedSurrogates()
    {
        string cvaXml =
            "<cva:ContextValueAssociation xmlns:cva=\"http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/\">" +
            "<Title>" + new string('\u20AC', 40) + "</Title>" +
            "<ValueLists/>" +
            "<Contexts/>" +
            "</cva:ContextValueAssociation>";

        int utf16Len = cvaXml.Length;
        int utf8Len = System.Text.Encoding.UTF8.GetByteCount(cvaXml);
        (utf8Len > utf16Len).ShouldBeTrue();

        CodeListsException limitEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() =>
            _ = CvaCompiler.Compile(cvaXml, _ => null, new CvaOptions { MaxBytes = utf16Len }));
        limitEx.FailureKind.ShouldBe(CodeListsFailureKind.LimitExceeded);

        // Exact UTF-8 byte length succeeds.
        CvaCompiledDocument compiled = CvaCompiler.Compile(cvaXml, _ => null, new CvaOptions { MaxBytes = utf8Len });
        compiled.Title.ShouldBe(new string('\u20AC', 40));

        // Unpaired surrogate fails with SyntaxError.
        CodeListsException badSurrogate = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() =>
            _ = CvaCompiler.Compile("<r>\uDC00</r>", _ => null));
        badSurrogate.FailureKind.ShouldBe(CodeListsFailureKind.SyntaxError);
    }
}
