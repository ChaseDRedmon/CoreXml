using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ParserFailureKindTests
{
    [Test]
    public void ParserFailure_MapsAllParserErrorCodesToExpectedFailureKind()
    {
        var location = new SourceLocation("", 1, 1, 0);
        foreach (ParserErrorCode code in Enum.GetValues<ParserErrorCode>())
        {
            XmlProcessingFailureKind expected = code switch
            {
                ParserErrorCode.DtdProhibited => XmlProcessingFailureKind.DtdProhibited,
                ParserErrorCode.ElementNestingLimit or
                ParserErrorCode.ContentModelNestingLimit or
                ParserErrorCode.EntityNestingLimit => XmlProcessingFailureKind.MaxDepthExceeded,
                ParserErrorCode.DocumentLimit or
                ParserErrorCode.EntityLimit or
                ParserErrorCode.ValueChunkCapacity => XmlProcessingFailureKind.MaxSizeExceeded,
                ParserErrorCode.AttributeCountLimit => XmlProcessingFailureKind.MaxAttributesExceeded,
                ParserErrorCode.NameLengthLimit => XmlProcessingFailureKind.MaxNameLengthExceeded,
                ParserErrorCode.NamespaceDeclarationLimit => XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded,
                _ => XmlProcessingFailureKind.Unspecified,
            };

            var failure = new ParserFailure(code, $"error:{code}", location);
            failure.FailureKind.ShouldBe(expected);
            failure.Code.ShouldBe(code);
        }
    }

    [Test]
    public void CreateReader_PropagatesDtdAndQuotaFailureKinds()
    {
        // DtdProhibited
        XmlProcessingException dtdEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using CoreXmlReader reader = new XmlSerializerOptions().CreateReader(new StringReader("<!DOCTYPE r><r/>"));
            while (reader.Read()) { }
        });
        dtdEx.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);
        dtdEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.DtdProhibited);

        // ElementNestingLimit -> MaxDepthExceeded
        XmlProcessingException depthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using CoreXmlReader reader = new XmlSerializerOptions { MaxDepth = 2 }.CreateReader(new StringReader("<a><b><c/></b></a>"));
            while (reader.Read()) { }
        });
        depthEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        depthEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.ElementNestingLimit);

        // DocumentLimit -> MaxSizeExceeded
        XmlProcessingException docLimitEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using CoreXmlReader reader = new XmlSerializerOptions { MaxCharactersInDocument = 5 }.CreateReader(new StringReader("<root>abcdef</root>"));
            while (reader.Read()) { }
        });
        docLimitEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        docLimitEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.DocumentLimit);

        // EntityLimit -> MaxSizeExceeded
        XmlProcessingException entityLimitEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using CoreXmlReader reader = new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 3 }
                .CreateReader(new StringReader("<!DOCTYPE r [<!ENTITY e 'abcdef'>]><r>&e;</r>"));
            while (reader.Read()) { }
        });
        entityLimitEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        entityLimitEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.EntityLimit);
    }

    [Test]
    public void DepthLimitedXmlReader_PropagatesContentModelAndEntityNestingFailureKinds()
    {
        var opts = new XmlSerializerOptions { AllowDtd = true };

        XmlProcessingException modelEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using var candidate = new Utf16ConformanceXmlReader(
                new StringReader("<!DOCTYPE r [<!ELEMENT r ((a))>]><r/>"),
                allowDtd: true,
                contentModelDepthLimit: 1);
            using var reader = new DepthLimitedXmlReader(candidate, opts, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        modelEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        modelEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.ContentModelNestingLimit);

        XmlProcessingException entityDepthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using var candidate = new Utf16ConformanceXmlReader(
                new StringReader("<!DOCTYPE r [<!ENTITY a '&b;'><!ENTITY b 'x'>]><r>&a;</r>"),
                allowDtd: true,
                entityDepthLimit: 1);
            using var reader = new DepthLimitedXmlReader(candidate, opts, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        entityDepthEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        entityDepthEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.EntityNestingLimit);
    }

    [Test]
    public void XmlByteReader_NormalizedFailures_PropagateFailureKind()
    {
        // DocumentLimit in constructor -> MaxSizeExceeded
        XmlProcessingException docLimitEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            new Utf8CoreXmlReader("<root>abcdef</root>"u8.ToArray(), documentLimit: 5, normalizeParserFailures: true));
        docLimitEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        docLimitEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.DocumentLimit);

        // Invalid UTF-8 in constructor -> Unspecified
        XmlProcessingException utf8Ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            new Utf8CoreXmlReader([0xC3, 0x28], normalizeParserFailures: true));
        utf8Ex.FailureKind.ShouldBe(XmlProcessingFailureKind.Unspecified);
        utf8Ex.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.MalformedDocument);

        // ElementNestingLimit during Read -> MaxDepthExceeded
        XmlProcessingException depthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using var reader = new Utf8CoreXmlReader("<a><b><c/></b></a>"u8.ToArray(), maxDepth: 2, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        depthEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        depthEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.ElementNestingLimit);

        // ValueChunkCapacity during ReadValueChunk -> MaxSizeExceeded
        XmlProcessingException chunkEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using var reader = new Utf8CoreXmlReader(Encoding.UTF8.GetBytes("<r>😀</r>"), normalizeParserFailures: true);
            while (reader.Read() && reader.NodeType != CoreXmlNodeType.Text) { }
            _ = reader.ReadValueChunk(new char[1], 0, 1);
        });
        chunkEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        chunkEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.ValueChunkCapacity);

        // DOCTYPE with AllowDtd = false -> DtdProhibited
        XmlProcessingException dtdEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using var reader = new Utf8CoreXmlReader("<!DOCTYPE r><r/>"u8.ToArray(), allowDtd: false, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        dtdEx.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);
        dtdEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.DtdProhibited);

        // Truncated right after <!DOCTYPE keyword with AllowDtd = false -> DtdProhibited
        XmlProcessingException truncatedDtdEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using var reader = new Utf8CoreXmlReader("<!DOCTYPE"u8.ToArray(), allowDtd: false, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        truncatedDtdEx.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);
        truncatedDtdEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.DtdProhibited);

        // DOCTYPE inside root element -> MalformedDocument (Unspecified), matching Utf16ConformanceXmlReader
        XmlProcessingException misplaceDtdEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using var reader = new Utf8CoreXmlReader("<r><!DOCTYPE x></r>"u8.ToArray(), allowDtd: false, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        misplaceDtdEx.FailureKind.ShouldBe(XmlProcessingFailureKind.Unspecified);
        misplaceDtdEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.MalformedDocument);

        // Non-DOCTYPE <!DO... markup must not misreport DtdProhibited
        XmlProcessingException nonDoctypeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            using var reader = new Utf8CoreXmlReader("<!DOG><r/>"u8.ToArray(), allowDtd: false, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        nonDoctypeEx.FailureKind.ShouldBe(XmlProcessingFailureKind.Unspecified);
        nonDoctypeEx.InnerException.ShouldBeOfType<ParserFailure>().Code.ShouldBe(ParserErrorCode.MalformedDocument);

        // normalizeParserFailures: false retains fallback behavior for <!DOCTYPE
        using var fallbackReader = new Utf8CoreXmlReader("<!DOCTYPE r><r/>"u8.ToArray(), allowDtd: false, normalizeParserFailures: false);
        ShouldlyTestExtensions.ShouldThrowExact<Utf8CoreXmlReaderFallbackException>(() => { while (fallbackReader.Read()) { } });
        fallbackReader.RequiresFallback.ShouldBeTrue();
    }
}
