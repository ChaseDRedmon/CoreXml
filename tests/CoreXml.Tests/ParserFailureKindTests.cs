using System.Text;
using CoreXml.Internal.Reader;
using Xunit;

namespace CoreXml.Tests;

public sealed class ParserFailureKindTests
{
    [Fact]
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
            Assert.Equal(expected, failure.FailureKind);
            Assert.Equal(code, failure.Code);
        }
    }

    [Fact]
    public void CreateReader_PropagatesDtdAndQuotaFailureKinds()
    {
        // DtdProhibited
        XmlProcessingException dtdEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using CoreXmlReader reader = new XmlSerializerOptions().CreateReader(new StringReader("<!DOCTYPE r><r/>"));
            while (reader.Read()) { }
        });
        Assert.Equal(XmlProcessingFailureKind.DtdProhibited, dtdEx.FailureKind);
        Assert.Equal(ParserErrorCode.DtdProhibited, Assert.IsType<ParserFailure>(dtdEx.InnerException).Code);

        // ElementNestingLimit -> MaxDepthExceeded
        XmlProcessingException depthEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using CoreXmlReader reader = new XmlSerializerOptions { MaxDepth = 2 }.CreateReader(new StringReader("<a><b><c/></b></a>"));
            while (reader.Read()) { }
        });
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, depthEx.FailureKind);
        Assert.Equal(ParserErrorCode.ElementNestingLimit, Assert.IsType<ParserFailure>(depthEx.InnerException).Code);

        // DocumentLimit -> MaxSizeExceeded
        XmlProcessingException docLimitEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using CoreXmlReader reader = new XmlSerializerOptions { MaxCharactersInDocument = 5 }.CreateReader(new StringReader("<root>abcdef</root>"));
            while (reader.Read()) { }
        });
        Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, docLimitEx.FailureKind);
        Assert.Equal(ParserErrorCode.DocumentLimit, Assert.IsType<ParserFailure>(docLimitEx.InnerException).Code);

        // EntityLimit -> MaxSizeExceeded
        XmlProcessingException entityLimitEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using CoreXmlReader reader = new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 3 }
                .CreateReader(new StringReader("<!DOCTYPE r [<!ENTITY e 'abcdef'>]><r>&e;</r>"));
            while (reader.Read()) { }
        });
        Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, entityLimitEx.FailureKind);
        Assert.Equal(ParserErrorCode.EntityLimit, Assert.IsType<ParserFailure>(entityLimitEx.InnerException).Code);
    }

    [Fact]
    public void DepthLimitedXmlReader_PropagatesContentModelAndEntityNestingFailureKinds()
    {
        var opts = new XmlSerializerOptions { AllowDtd = true };

        XmlProcessingException modelEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var candidate = new StandardXmlReader(
                new StringReader("<!DOCTYPE r [<!ELEMENT r ((a))>]><r/>"),
                allowDtd: true,
                contentModelDepthLimit: 1);
            using var reader = new DepthLimitedXmlReader(candidate, opts, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, modelEx.FailureKind);
        Assert.Equal(ParserErrorCode.ContentModelNestingLimit, Assert.IsType<ParserFailure>(modelEx.InnerException).Code);

        XmlProcessingException entityDepthEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var candidate = new StandardXmlReader(
                new StringReader("<!DOCTYPE r [<!ENTITY a '&b;'><!ENTITY b 'x'>]><r>&a;</r>"),
                allowDtd: true,
                entityDepthLimit: 1);
            using var reader = new DepthLimitedXmlReader(candidate, opts, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, entityDepthEx.FailureKind);
        Assert.Equal(ParserErrorCode.EntityNestingLimit, Assert.IsType<ParserFailure>(entityDepthEx.InnerException).Code);
    }

    [Fact]
    public void XmlByteReader_NormalizedFailures_PropagateFailureKind()
    {
        // DocumentLimit in constructor -> MaxSizeExceeded
        XmlProcessingException docLimitEx = Assert.Throws<XmlProcessingException>(() =>
            new XmlByteReader("<root>abcdef</root>"u8.ToArray(), documentLimit: 5, normalizeParserFailures: true));
        Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, docLimitEx.FailureKind);
        Assert.Equal(ParserErrorCode.DocumentLimit, Assert.IsType<ParserFailure>(docLimitEx.InnerException).Code);

        // Invalid UTF-8 in constructor -> Unspecified
        XmlProcessingException utf8Ex = Assert.Throws<XmlProcessingException>(() =>
            new XmlByteReader([0xC3, 0x28], normalizeParserFailures: true));
        Assert.Equal(XmlProcessingFailureKind.Unspecified, utf8Ex.FailureKind);
        Assert.Equal(ParserErrorCode.MalformedDocument, Assert.IsType<ParserFailure>(utf8Ex.InnerException).Code);

        // ElementNestingLimit during Read -> MaxDepthExceeded
        XmlProcessingException depthEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var reader = new XmlByteReader("<a><b><c/></b></a>"u8.ToArray(), maxDepth: 2, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, depthEx.FailureKind);
        Assert.Equal(ParserErrorCode.ElementNestingLimit, Assert.IsType<ParserFailure>(depthEx.InnerException).Code);

        // ValueChunkCapacity during ReadValueChunk -> MaxSizeExceeded
        XmlProcessingException chunkEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var reader = new XmlByteReader(Encoding.UTF8.GetBytes("<r>😀</r>"), normalizeParserFailures: true);
            while (reader.Read() && reader.NodeType != CoreXmlNodeType.Text) { }
            _ = reader.ReadValueChunk(new char[1], 0, 1);
        });
        Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, chunkEx.FailureKind);
        Assert.Equal(ParserErrorCode.ValueChunkCapacity, Assert.IsType<ParserFailure>(chunkEx.InnerException).Code);

        // DOCTYPE with AllowDtd = false -> DtdProhibited
        XmlProcessingException dtdEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var reader = new XmlByteReader("<!DOCTYPE r><r/>"u8.ToArray(), allowDtd: false, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        Assert.Equal(XmlProcessingFailureKind.DtdProhibited, dtdEx.FailureKind);
        Assert.Equal(ParserErrorCode.DtdProhibited, Assert.IsType<ParserFailure>(dtdEx.InnerException).Code);

        // Truncated right after <!DOCTYPE keyword with AllowDtd = false -> DtdProhibited
        XmlProcessingException truncatedDtdEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var reader = new XmlByteReader("<!DOCTYPE"u8.ToArray(), allowDtd: false, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        Assert.Equal(XmlProcessingFailureKind.DtdProhibited, truncatedDtdEx.FailureKind);
        Assert.Equal(ParserErrorCode.DtdProhibited, Assert.IsType<ParserFailure>(truncatedDtdEx.InnerException).Code);

        // DOCTYPE inside root element -> MalformedDocument (Unspecified), matching StandardXmlReader
        XmlProcessingException misplaceDtdEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var reader = new XmlByteReader("<r><!DOCTYPE x></r>"u8.ToArray(), allowDtd: false, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        Assert.Equal(XmlProcessingFailureKind.Unspecified, misplaceDtdEx.FailureKind);
        Assert.Equal(ParserErrorCode.MalformedDocument, Assert.IsType<ParserFailure>(misplaceDtdEx.InnerException).Code);

        // Non-DOCTYPE <!DO... markup must not misreport DtdProhibited
        XmlProcessingException nonDoctypeEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var reader = new XmlByteReader("<!DOG><r/>"u8.ToArray(), allowDtd: false, normalizeParserFailures: true);
            while (reader.Read()) { }
        });
        Assert.Equal(XmlProcessingFailureKind.Unspecified, nonDoctypeEx.FailureKind);
        Assert.Equal(ParserErrorCode.MalformedDocument, Assert.IsType<ParserFailure>(nonDoctypeEx.InnerException).Code);

        // normalizeParserFailures: false retains fallback behavior for <!DOCTYPE
        using var fallbackReader = new XmlByteReader("<!DOCTYPE r><r/>"u8.ToArray(), allowDtd: false, normalizeParserFailures: false);
        Assert.Throws<XmlByteReaderFallbackException>(() => { while (fallbackReader.Read()) { } });
        Assert.True(fallbackReader.RequiresFallback);
    }
}
