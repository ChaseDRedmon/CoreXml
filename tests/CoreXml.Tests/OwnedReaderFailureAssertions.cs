using CoreXml;
using CoreXml.Internal.Reader;
using Shouldly;

namespace CoreXml.Tests;

// The finite owned reasons are independent literal oracles, not values read from the parser.
internal static class OwnedReaderFailureAssertions
{
    internal static void AssertParserFailure(XmlProcessingException error, ParserErrorCode code, string rawMessage)
    {
        var cause = error.InnerException.ShouldBeOfType<ParserFailure>();
        cause.Code.ShouldBe(code); cause.RawMessage.ShouldBe(rawMessage);
        error.Message.ShouldContain(rawMessage,Shouldly.Case.Sensitive);
    }

    internal static void AssertOwnedFailure(XmlProcessingException error, ParserErrorCode code)
    {
        var cause = error.InnerException.ShouldBeOfType<ParserFailure>();
        cause.Code.ShouldBe(code);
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
        cause.RawMessage.ShouldBe(expected);
        error.Message.ShouldBe(new XmlProcessingException(expected, null, cause.LineNumber, cause.LinePosition).Message);
    }
}
