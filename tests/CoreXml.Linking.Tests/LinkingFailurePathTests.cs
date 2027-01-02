using System.Net;
using System.Net.Sockets;
using System.Text;
using CoreXml.Dom;
using CoreXml.Linking;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Linking.Tests;

[TestFixture]
public sealed class LinkingFailurePathTests
{
    [Test]
    public async Task AllowlistedLinkResolverPolicy_MalformedRelativeRedirect_ReturnsNullInsteadOfThrowingUriFormatException()
    {
        using var handler = new MalformedRedirectHandler();
        using var policy = new AllowlistedLinkResolverPolicy(
            allowedSchemes: ["https"],
            allowedHosts: ["example.test"],
            httpMessageHandler: handler);

        var req = new XmlLinkRequest(new Uri("https://example.test/start"), "https://example.test/start");
        XmlLinkResource? res = await policy.ResolveAsync(req);
        res.ShouldBeNull();
    }

    [Test]
    public async Task AllowlistedLinkResolverPolicy_SsrfBlockedDnsResolution_DoesNotDiscloseResolvedIpAddress()
    {
        // Pick a local non-"localhost" hostname that resolves to a loopback/private/link-local IP via local OS DNS/hosts.
        string? candidateHost = null;
        IPAddress[] resolvedIps = [];
        foreach (string candidate in new[] { "ip6-localhost", "localhost.localdomain", Dns.GetHostName() })
        {
            if (string.IsNullOrWhiteSpace(candidate) ||
                string.Equals(candidate, "localhost", StringComparison.OrdinalIgnoreCase) ||
                candidate.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            try
            {
                IPAddress[] ips = await Dns.GetHostAddressesAsync(candidate);
                if (ips.Length > 0 && Array.Exists(ips, IsNonPublicBlockedIp))
                {
                    candidateHost = candidate;
                    resolvedIps = ips;
                    break;
                }
            }
            catch
            {
                // Try next local hostname candidate
            }
        }

        if (candidateHost is null)
            Assert.Ignore("No local non-localhost hostname resolvable on this host.");

        using var policy = new AllowlistedLinkResolverPolicy(
            allowedSchemes: ["http"],
            allowedHosts: [candidateHost!],
            allowLoopback: false,
            allowPrivateNetworks: false,
            allowLinkLocal: false);

        var target = new Uri($"http://{candidateHost}:65530/secret");
        policy.EvaluateUri(target).IsAllowed.ShouldBeTrue();

        HttpRequestException outer = await Should.ThrowAsync<HttpRequestException>(async () =>
            await policy.ResolveAsync(new XmlLinkRequest(target, target.OriginalString)));
        XmlLinkingException ex = outer.InnerException.ShouldBeOfType<XmlLinkingException>();
        ex.FailureCode.ShouldBe("CXML_LINK_SSRF_BLOCKED");
        ex.Message.ShouldBe("Resolved target address is blocked by SSRF policy.");
        foreach (IPAddress ip in resolvedIps)
        {
            outer.Message.ShouldNotContain(ip.ToString());
            ex.Message.ShouldNotContain(ip.ToString());
        }
    }

    [Test]
    public void XLinkGraph_MalformedXml_NormalizesToXmlLinkingExceptionWithoutRawInnerMessage()
    {
        byte[] bad = Encoding.UTF8.GetBytes("<root xmlns:xlink=\"http://www.w3.org/1999/xlink\"><broken");
        XmlLinkingException ex = Should.Throw<XmlLinkingException>(() => XLinkGraph.Parse(bad));
        ex.FailureKind.ShouldBe(XmlLinkingFailureKind.InvalidDocument);
        ex.FailureCode.ShouldBe("CXML_LINK_INVALID_DOCUMENT");
        ex.Message.ShouldBe("Invalid XML document in XLink graph.");
    }

    [Test]
    public void XmlFragmentResolver_InvalidPointerAndXmlId_DoNotEchoWireTextInMessage()
    {
        const string sentinel = "SECRET_FRAGMENT_SENTINEL_999";
        XmlDocument doc = XmlDocument.Parse("<root xml:id=\"ok\"/>");
        XmlFragmentResolver resolver = XmlFragmentResolver.BuildIdIndex(doc);

        XmlLinkingException notFound = Should.Throw<XmlLinkingException>(() => resolver.Resolve(sentinel));
        notFound.FailureCode.ShouldBe("CXML_LINK_TARGET_NOT_FOUND");
        notFound.Message.ShouldNotContain(sentinel);

        XmlLinkingException badScheme = Should.Throw<XmlLinkingException>(() => resolver.TryResolve($"{sentinel}(/1)", out _));
        badScheme.FailureCode.ShouldBe("CXML_LINK_UNSUPPORTED_SCHEME");
        badScheme.Message.ShouldNotContain(sentinel);

        XmlDocument badIdDoc = XmlDocument.Parse($"<root xml:id=\"1{sentinel}\"/>");
        XmlLinkingException badId = Should.Throw<XmlLinkingException>(() => XmlFragmentResolver.BuildIdIndex(badIdDoc));
        badId.FailureCode.ShouldBe("CXML_LINK_INVALID_XML_ID");
        badId.Message.ShouldNotContain(sentinel);
    }

    private static bool IsNonPublicBlockedIp(IPAddress address)
    {
        IPAddress norm = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (IPAddress.IsLoopback(norm) || norm.IsIPv6LinkLocal || norm.IsIPv6SiteLocal)
            return true;

        if (norm.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = norm.GetAddressBytes();
            return b[0] is 0 or 10 or 127
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 100 && b[1] is >= 64 and <= 127);
        }

        if (norm.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] b = norm.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC; // fc00::/7 ULA
        }

        return false;
    }

    private sealed class MalformedRedirectHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            // Valid relative Uri object so response.Headers.Location is non-null, yet Uri.TryCreate(baseUri, location, out _) returns false.
            resp.Headers.Location = new Uri("//[invalid-ipv6", UriKind.Relative);
            resp.Headers.Location.ShouldNotBeNull();
            return Task.FromResult(resp);
        }
    }
}
