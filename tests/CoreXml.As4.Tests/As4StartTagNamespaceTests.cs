using System.Text;
using CoreXml.As4;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.As4.Tests;

public sealed class As4StartTagNamespaceTests
{
    [Test]
    public void EbMs3HeaderSerializer_RejectsDuplicateExpandedAttributesAndUnboundPrefix()
    {
        byte[] dupXml = Encoding.UTF8.GetBytes(
            """
            <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/"
                          xmlns:a="urn:dup:attr"
                          xmlns:b="urn:dup:attr"
                          a:k="1"
                          b:k="2"/>
            """);

        As4Exception dupEx = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() => EbMs3HeaderSerializer.Parse(dupXml));
        dupEx.FailureKind.ShouldBe(As4FailureKind.DuplicateElement);
        dupEx.FailureCode.ShouldBe("AS4_DUPLICATE_ATTRIBUTE");

        byte[] unboundXml = Encoding.UTF8.GetBytes(
            """
            <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/"
                          ghost:k="1"/>
            """);

        As4Exception unboundEx = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() => EbMs3HeaderSerializer.Parse(unboundXml));
        unboundEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        unboundEx.FailureCode.ShouldBe("AS4_UNDECLARED_NAMESPACE");
    }

    [Test]
    public void As4SoapEnvelopeReader_RejectsDuplicateExpandedAttributesAndUnboundPrefix()
    {
        byte[] dupEnvelope = Encoding.UTF8.GetBytes(
            """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"
                        xmlns:a="urn:dup:soap"
                        xmlns:b="urn:dup:soap"
                        a:x="1"
                        b:x="2">
              <s:Header/>
              <s:Body/>
            </s:Envelope>
            """);

        As4Exception dupEx = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4SoapEnvelopeReader.Inspect(dupEnvelope, As4Limits.Default));
        dupEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        dupEx.FailureCode.ShouldBe("AS4_MALFORMED_SOAP");

        byte[] unboundEnvelope = Encoding.UTF8.GetBytes(
            """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" ghost:x="1">
              <s:Header/>
              <s:Body/>
            </s:Envelope>
            """);

        As4Exception unboundEx = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4SoapEnvelopeReader.Inspect(unboundEnvelope, As4Limits.Default));
        unboundEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        unboundEx.FailureCode.ShouldBe("AS4_UNDECLARED_NAMESPACE");
    }
}
