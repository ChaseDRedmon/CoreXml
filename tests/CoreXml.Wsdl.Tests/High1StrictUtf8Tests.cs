using CoreXml.Wsdl;
using Xunit;

namespace CoreXml.Wsdl.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void WsdlParsers_UnpairedSurrogateAndInvalidUtf8_ThrowWsdlSyntaxError()
    {
        WsdlException ex11Str = Assert.Throws<WsdlException>(() => Wsdl11Document.Parse("<definitions xmlns=\"http://schemas.xmlsoap.org/wsdl/\">bad\uD800</definitions>"));
        Assert.Equal(WsdlFailureKind.SyntaxError, ex11Str.FailureKind);

        WsdlException ex11Bytes = Assert.Throws<WsdlException>(() => Wsdl11Document.Parse([.. "<definitions xmlns=\"http://schemas.xmlsoap.org/wsdl/\">"u8, 0xFF, .. "</definitions>"u8]));
        Assert.Equal(WsdlFailureKind.SyntaxError, ex11Bytes.FailureKind);

        WsdlException ex20Str = Assert.Throws<WsdlException>(() => Wsdl20Document.Parse("<description xmlns=\"http://www.w3.org/ns/wsdl\">bad\uDC00</description>"));
        Assert.Equal(WsdlFailureKind.SyntaxError, ex20Str.FailureKind);

        WsdlException ex20Bytes = Assert.Throws<WsdlException>(() => Wsdl20Document.Parse([.. "<description xmlns=\"http://www.w3.org/ns/wsdl\">"u8, 0xFF, .. "</description>"u8]));
        Assert.Equal(WsdlFailureKind.SyntaxError, ex20Bytes.FailureKind);
    }
}
