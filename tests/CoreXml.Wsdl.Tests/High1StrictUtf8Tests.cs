using CoreXml.Wsdl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Wsdl.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void WsdlParsers_UnpairedSurrogateAndInvalidUtf8_ThrowWsdlSyntaxError()
    {
        WsdlException ex11Str = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse("<definitions xmlns=\"http://schemas.xmlsoap.org/wsdl/\">bad\uD800</definitions>"));
        ex11Str.FailureKind.ShouldBe(WsdlFailureKind.SyntaxError);

        WsdlException ex11Bytes = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse([.. "<definitions xmlns=\"http://schemas.xmlsoap.org/wsdl/\">"u8, 0xFF, .. "</definitions>"u8]));
        ex11Bytes.FailureKind.ShouldBe(WsdlFailureKind.SyntaxError);

        WsdlException ex20Str = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl20Document.Parse("<description xmlns=\"http://www.w3.org/ns/wsdl\">bad\uDC00</description>"));
        ex20Str.FailureKind.ShouldBe(WsdlFailureKind.SyntaxError);

        WsdlException ex20Bytes = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl20Document.Parse([.. "<description xmlns=\"http://www.w3.org/ns/wsdl\">"u8, 0xFF, .. "</description>"u8]));
        ex20Bytes.FailureKind.ShouldBe(WsdlFailureKind.SyntaxError);
    }
}
