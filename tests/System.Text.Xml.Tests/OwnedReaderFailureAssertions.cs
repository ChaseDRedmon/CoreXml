using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

// The finite owned reasons are independent literal oracles, not values read from the parser.
internal static class OwnedReaderFailureAssertions
{
    internal static void AssertParserFailure(XmlProcessingException error, ParserErrorCode code, string rawMessage)
    {
        var cause = Assert.IsType<ParserFailure>(error.InnerException);
        Assert.Equal(code, cause.Code); Assert.Equal(rawMessage, cause.RawMessage);
        Assert.Contains(rawMessage, error.Message);
    }

    internal static void AssertOwnedFailure(XmlProcessingException error, ParserErrorCode code)
    {
        var cause = Assert.IsType<ParserFailure>(error.InnerException);
        Assert.Equal(code, cause.Code);
        string expected = code switch
        {
            ParserErrorCode.DocumentLimit => "XML document character limit exceeded.",
            ParserErrorCode.EntityLimit => "XML expanded entity character limit exceeded.",
            ParserErrorCode.ElementNestingLimit => "XML element nesting limit exceeded.",
            ParserErrorCode.DtdProhibited => "DTD processing is prohibited.",
            ParserErrorCode.ExternalResource => "External XML entities and DTDs are not permitted.",
            ParserErrorCode.UnsupportedEncoding => "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.",
            _ => throw new ArgumentOutOfRangeException(nameof(code))
        };
        Assert.Equal(expected, cause.RawMessage);
        Assert.Equal(new XmlProcessingException(expected, null, cause.LineNumber, cause.LinePosition).Message, error.Message);
    }
}
