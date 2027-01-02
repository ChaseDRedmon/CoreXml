using System.Buffers;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Security.Tests;

[TestFixture]
public sealed class Issue1579BufferWriterTests
{
    [Test]
    public void WsTrustSerializer_BufferWriterOverloads_MatchByteArrayOverloadsByteForByte()
    {
        DateTimeOffset now = new(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);

        var rst = new WsTrustRequestSecurityToken
        {
            Version = WsTrustVersion.WsTrust14,
            Context = "ctx-1579",
            RequestType = WsTrustConstants.IssueRequestType,
            TokenType = WsTrustConstants.Saml2TokenType,
            AppliesTo = new WsAddressingEndpointReference("https://rp.example.invalid/service"),
            KeyType = WsTrustConstants.BearerKeyType,
            KeySize = 256,
            Lifetime = new WsTrustLifetime(now, now.AddHours(1)),
            ActAsRawXmlUtf8 = "<saml:Assertion xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\" ID=\"_act_1\"/>"u8.ToArray(),
        };
        rst.Claims.Add(new WsTrustClaimType("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name", isOptional: false));

        var rstr = new WsTrustRequestSecurityTokenResponse
        {
            Version = WsTrustVersion.WsTrust13,
            Context = "ctx-1579",
            TokenType = WsTrustConstants.Saml2TokenType,
            AppliesTo = new WsAddressingEndpointReference("https://rp.example.invalid/service"),
            KeySize = 256,
            Lifetime = new WsTrustLifetime(now, now.AddHours(1)),
            RequestedAttachedReferenceId = "_assert_1579",
            RequestedSecurityTokenUtf8 = "<saml:Assertion xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\" ID=\"_assert_1579\"/>"u8.ToArray(),
        };

        var collection = new WsTrustRequestSecurityTokenResponseCollection { Version = WsTrustVersion.WsTrust13 };
        collection.Responses.Add(rstr);

        AssertMatches(WsTrustSerializer.SerializeRst(rst), w => WsTrustSerializer.SerializeRst(w, rst));
        AssertMatches(WsTrustSerializer.SerializeRstr(rstr), w => WsTrustSerializer.SerializeRstr(w, rstr));
        AssertMatches(WsTrustSerializer.SerializeRstrCollection(collection), w => WsTrustSerializer.SerializeRstrCollection(w, collection));

        Should.Throw<ArgumentNullException>(() => WsTrustSerializer.SerializeRst(null!, rst));
        Should.Throw<ArgumentNullException>(() => WsTrustSerializer.SerializeRstr(null!, rstr));
        Should.Throw<ArgumentNullException>(() => WsTrustSerializer.SerializeRstrCollection(null!, collection));
    }

    private static void AssertMatches(byte[] expected, Action<IBufferWriter<byte>> write)
    {
        var buf = new ArrayBufferWriter<byte>();
        write(buf);
        buf.WrittenSpan.SequenceEqual(expected).ShouldBeTrue();
    }
}
