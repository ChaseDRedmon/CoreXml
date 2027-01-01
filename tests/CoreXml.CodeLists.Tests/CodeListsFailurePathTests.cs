using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CodeLists.Tests;

[TestFixture]
public sealed class CodeListsFailurePathTests
{
    [Test]
    public void GenericodeReader_PrivacySafeTrue_StripsRawInnerExceptionAndWireDetails()
    {
        byte[] malformed = """
            <gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/">
              <Identification><ShortName>SECRET_CL_999</ShortName><broken
            """u8.ToArray();

        CodeListsException privacyEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() =>
            GenericodeReader.Read(malformed, new CodeListOptions { PrivacySafeDiagnostics = true }));
        privacyEx.FailureKind.ShouldBe(CodeListsFailureKind.SyntaxError);
        privacyEx.InnerException.ShouldBeNull();
        privacyEx.Message.ShouldNotContain("SECRET_CL_999");

        byte[] dtd = """
            <!DOCTYPE CodeList [<!ENTITY x "y">]>
            <gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/"/>
            """u8.ToArray();
        CodeListsException dtdEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() =>
            GenericodeReader.Read(dtd, new CodeListOptions { PrivacySafeDiagnostics = true }));
        dtdEx.FailureKind.ShouldBe(CodeListsFailureKind.DtdProhibited);
        dtdEx.InnerException.ShouldBeNull();

        // Explicit opt-out preserves InnerException
        CodeListsException nonPrivacyEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() =>
            GenericodeReader.Read(malformed, new CodeListOptions { PrivacySafeDiagnostics = false }));
        nonPrivacyEx.InnerException.ShouldNotBeNull();
    }

    [Test]
    public void CvaCompiler_WhitespaceNamespaceUri_ThrowsCodeListsExceptionInsteadOfArgumentException()
    {
        CodeListTable table = GenericodeReader.Read("""
            <gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/">
              <Identification><ShortName>Test</ShortName><Version>1</Version><CanonicalUri>urn:test</CanonicalUri><CanonicalVersionUri>urn:test:1</CanonicalVersionUri></Identification>
              <ColumnSet>
                <Column Id="code" Use="required"><ShortName>Code</ShortName><Data Type="string"/></Column>
                <Key Id="k"><ShortName>K</ShortName><ColumnRef Ref="code"/></Key>
              </ColumnSet>
              <SimpleCodeList><Row><Value ColumnRef="code"><SimpleValue>A</SimpleValue></Value></Row></SimpleCodeList>
            </gc:CodeList>
            """u8);

        byte[] cva = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/"
                                         xmlns:ws="   "
                                         id="urn:test:cva" name="test">
              <ValueLists>
                <ValueList xml:id="vl1" uri="codes.gc"/>
              </ValueLists>
              <Contexts>
                <Context item="ws:Code" values="vl1"/>
              </Contexts>
            </cva:ContextValueAssociation>
            """u8.ToArray();

        CodeListsException ex = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() =>
            CvaCompiler.Compile(cva, _ => table));
        ex.FailureKind.ShouldBe(CodeListsFailureKind.InvalidDocument);
    }
}
