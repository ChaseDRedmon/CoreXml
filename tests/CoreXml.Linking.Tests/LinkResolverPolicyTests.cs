using System.Net;
using System.Net.Http.Headers;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Linking.Tests;

public sealed class LinkResolverPolicyTests
{
    [Test]
    public async Task DenyAllLinkResolver_BlocksEverything()
    {
        var req = new XmlLinkRequest(new Uri("https://example.com/a.xml"), "https://example.com/a.xml");
        DenyAllLinkResolver.Instance.TryResolve(req, out XmlLinkResource? syncRes).ShouldBeFalse();
        syncRes.ShouldBeNull();

        XmlLinkResource? asyncRes = await DenyAllLinkResolver.Instance.ResolveAsync(req);
        asyncRes.ShouldBeNull();

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(            async () => await DenyAllLinkResolver.Instance.ResolveAsync(req, cts.Token));
    }
    [TestCase("http://docs.example.com/a.xml")]
    [TestCase("file:///etc/passwd")]
    [TestCase("ftp://docs.example.com/a.xml")]
    [TestCase("javascript:alert(1)")]
    [TestCase("data:text/xml,<root/>")]
    public void AllowlistedPolicy_BlocksDisallowedSchemes(string uri)
    {
        using var policy = new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"]);
        XmlLinkUriDecision decision = policy.EvaluateUri(new Uri(uri));
        decision.IsAllowed.ShouldBeFalse();
        decision.ReasonCode.ShouldBe("CXML_LINK_SCHEME_DENIED");
    }
    [TestCase("https://127.0.0.1/a.xml")]
    [TestCase("https://127.255.255.254/a.xml")]
    [TestCase("https://[::1]/a.xml")]
    [TestCase("https://[::ffff:127.0.0.1]/a.xml")]
    [TestCase("https://localhost/a.xml")]
    [TestCase("https://api.localhost/a.xml")]
    [TestCase("https://169.254.169.254/latest/meta-data/")]
    [TestCase("https://[::ffff:169.254.169.254]/latest/meta-data/")]
    [TestCase("https://[fe80::1]/a.xml")]
    [TestCase("https://10.0.0.1/a.xml")]
    [TestCase("https://172.16.0.1/a.xml")]
    [TestCase("https://172.31.255.254/a.xml")]
    [TestCase("https://192.168.1.10/a.xml")]
    [TestCase("https://100.64.0.1/a.xml")]
    [TestCase("https://198.18.0.1/a.xml")]
    [TestCase("https://240.0.0.1/a.xml")]
    [TestCase("https://[fc00::1]/a.xml")]
    [TestCase("https://[fd12:3456::1]/a.xml")]
    [TestCase("https://[::2]/a.xml")]
    [TestCase("https://[64:ff9b::1]/a.xml")]
    [TestCase("https://224.0.0.1/a.xml")]
    [TestCase("https://[ff02::1]/a.xml")]
    [TestCase("https://0.0.0.0/a.xml")]
    [TestCase("https://[::]/a.xml")]
    [TestCase("https://evil.example.com/a.xml")]
    [TestCase("https://user:pass@docs.example.com/a.xml")]
    public void AllowlistedPolicy_BlocksSsrfAndUnallowlistedTargets(string uri)
    {
        using var policy = new AllowlistedLinkResolverPolicy(
            allowedHosts:
            [
                "docs.example.com",
                "127.0.0.1",
                "169.254.169.254",
                "10.0.0.1",
                "localhost",
            ]);

        XmlLinkUriDecision decision = policy.EvaluateUri(new Uri(uri));
        decision.IsAllowed.ShouldBeFalse($"Expected {uri} to be blocked.");
    }

    [Test]
    public void AllowlistedPolicy_AllowsExplicitlyPermittedHostAndCidr()
    {
        using var policy = new AllowlistedLinkResolverPolicy(
            allowedHosts: ["docs.example.com"],
            allowedNetworks: [XmlIpNetwork.Parse("203.0.113.0/24")]);

        policy.EvaluateUri(new Uri("https://docs.example.com/schema.xml")).IsAllowed.ShouldBeTrue();
        policy.EvaluateUri(new Uri("https://DOCS.EXAMPLE.COM./schema.xml")).IsAllowed.ShouldBeTrue();
        policy.EvaluateUri(new Uri("https://203.0.113.42/schema.xml")).IsAllowed.ShouldBeTrue();
        policy.EvaluateUri(new Uri("https://203.0.114.1/schema.xml")).IsAllowed.ShouldBeFalse();
    }

    [Test]
    public async Task ResolveAsync_RevalidatesRedirectsAndEnforcesByteCaps()
    {
        using var handler = new StubHandler(req =>
        {
            return req.RequestUri!.AbsolutePath switch
            {
                "/ok" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("<ok/>"))
                    {
                        Headers = { ContentType = new MediaTypeHeaderValue("application/xml") },
                    },
                },
                "/redir-good" => Redirect("https://docs.example.com/ok"),
                "/redir-ssrf" => Redirect("https://169.254.169.254/latest/meta-data/"),
                "/redir-loop" => Redirect("https://docs.example.com/redir-loop"),
                "/too-big" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[2048]),
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });

        using var policy = new AllowlistedLinkResolverPolicy(
            allowedHosts: ["docs.example.com"],
            maxRedirects: 2,
            maxResponseBytes: 1024,
            httpMessageHandler: handler);

        using XmlLinkResource? ok = await policy.ResolveAsync(
            new XmlLinkRequest(new Uri("https://docs.example.com/redir-good"), "/redir-good"));
        ok.ShouldNotBeNull();
        Encoding.UTF8.GetString(ok!.Content.Span).ShouldBe("<ok/>");

        XmlLinkResource? ssrf = await policy.ResolveAsync(
            new XmlLinkRequest(new Uri("https://docs.example.com/redir-ssrf"), "/redir-ssrf"));
        ssrf.ShouldBeNull();

        XmlLinkResource? loop = await policy.ResolveAsync(
            new XmlLinkRequest(new Uri("https://docs.example.com/redir-loop"), "/redir-loop"));
        loop.ShouldBeNull();

        XmlLinkingException sizeEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlLinkingException>(async () =>
            await policy.ResolveAsync(new XmlLinkRequest(new Uri("https://docs.example.com/too-big"), "/too-big")));
        sizeEx.FailureKind.ShouldBe(XmlLinkingFailureKind.LimitExceeded);
        sizeEx.FailureCode.ShouldBe("CXML_LINK_MAX_RESPONSE_BYTES");
    }

    [Test]
    public void XmlIpNetwork_ValueEqualityAndHashCode_CompareAddressAndPrefix()
    {
        XmlIpNetwork a = XmlIpNetwork.Parse("10.0.0.1/8");
        XmlIpNetwork b = XmlIpNetwork.Parse("10.255.255.255/8");
        XmlIpNetwork c = XmlIpNetwork.Parse("10.0.0.0/16");

        b.ShouldBe(a);
        (a == b).ShouldBeTrue();
        b.GetHashCode().ShouldBe(a.GetHashCode());
        c.ShouldNotBe(a);
        a.ShouldNotBe(default);
    }

    [Test]
    public void AllowlistedPolicy_RejectsCallerHandlerWithAutoRedirectEnabled()
    {
        using var socketsHandler = new SocketsHttpHandler { AllowAutoRedirect = true };
        ArgumentException ex1 = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"], httpMessageHandler: socketsHandler));
        ex1.ParamName.ShouldBe("httpMessageHandler");

        using var clientHandler = new HttpClientHandler { AllowAutoRedirect = true };
        ArgumentException ex2 = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"], httpMessageHandler: clientHandler));
        ex2.ParamName.ShouldBe("httpMessageHandler");
    }

    [TestCase("https://[64:ff9b:1::1]/")]
    [TestCase("https://[64:ff9b:1::7f00:1]/")]
    [TestCase("https://[::ffff:0:127.0.0.1]/")]
    [TestCase("https://[::ffff:0:169.254.169.254]/")]
    [TestCase("https://[2002:7f00:1::1]/")]
    [TestCase("https://[2001:0:4136:e378:8000:63bf:3fff:fdd2]/")]
    [TestCase("https://[fec0::1]/")]
    [TestCase("https://[100::1]/")]
    [TestCase("https://192.0.0.1/")]
    [TestCase("https://[::ffff:192.0.0.1]/")]
    public void Issue1568_AllowlistedPolicy_BlocksAdditionalReservedTranslationAndTunnelingRanges(string uri)
    {
        XmlIpNetwork[] networks =
        [
            XmlIpNetwork.Parse("64:ff9b:1::/48"),
            XmlIpNetwork.Parse("::ffff:0:0:0/96"),
            XmlIpNetwork.Parse("2002::/16"),
            XmlIpNetwork.Parse("2001::/32"),
            XmlIpNetwork.Parse("fec0::/10"),
            XmlIpNetwork.Parse("100::/64"),
            XmlIpNetwork.Parse("192.0.0.0/24"),
        ];

        using var defaultPolicy = new AllowlistedLinkResolverPolicy(allowedNetworks: networks);
        XmlLinkUriDecision denied = defaultPolicy.EvaluateUri(new Uri(uri));
        denied.IsAllowed.ShouldBeFalse($"Expected {uri} to be blocked by default.");
        denied.ReasonCode.ShouldBe("CXML_LINK_PRIVATE_DENIED");

        using var optInPolicy = new AllowlistedLinkResolverPolicy(
            allowedNetworks: networks,
            allowPrivateNetworks: true);
        XmlLinkUriDecision allowed = optInPolicy.EvaluateUri(new Uri(uri));
        allowed.IsAllowed.ShouldBeTrue($"Expected {uri} to be allowed when allowPrivateNetworks is true and explicitly allowlisted.");
    }

    [Test]
    public void Issue1568_AllowlistedPolicy_WalksDelegatingHandlerChainForAutoRedirectCyclesAndDepth()
    {
        // Single-hop DelegatingHandler wrapping SocketsHttpHandler with AllowAutoRedirect = true
        using (var innerSockets = new SocketsHttpHandler { AllowAutoRedirect = true })
        using (var singleHop = new PassThroughDelegatingHandler(innerSockets))
        {
            ArgumentException ex = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
                new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"], httpMessageHandler: singleHop));
            ex.ParamName.ShouldBe("httpMessageHandler");
        }

        // Multi-hop DelegatingHandler wrapping HttpClientHandler with AllowAutoRedirect = true
        using (var innerClient = new HttpClientHandler { AllowAutoRedirect = true })
        using (var hop3 = new PassThroughDelegatingHandler(innerClient))
        using (var hop2 = new PassThroughDelegatingHandler(hop3))
        using (var hop1 = new PassThroughDelegatingHandler(hop2))
        {
            ArgumentException ex = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
                new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"], httpMessageHandler: hop1));
            ex.ParamName.ShouldBe("httpMessageHandler");
        }

        // Cyclic DelegatingHandler chain fails closed with ArgumentException
        var cycleA = new PassThroughDelegatingHandler(null);
        var cycleB = new PassThroughDelegatingHandler(cycleA);
        cycleA.InnerHandler = cycleB;
        try
        {
            ArgumentException ex = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
                new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"], httpMessageHandler: cycleA));
            ex.ParamName.ShouldBe("httpMessageHandler");
        }
        finally
        {
            // Break the cycle before disposing so DelegatingHandler.Dispose does not recurse.
            using var breaker = new StubHandler(_ => new HttpResponseMessage());
            cycleA.InnerHandler = breaker;
            cycleB.Dispose();
        }

        // Chain of 32 hops is accepted; chain exceeding 32 hops (33 hops) fails closed with ArgumentException
        using var deepBase = new SocketsHttpHandler { AllowAutoRedirect = false };
        var deepChain = new List<PassThroughDelegatingHandler>(33);
        try
        {
            HttpMessageHandler next = deepBase;
            for (int i = 0; i < 32; i++)
            {
                var wrapper = new PassThroughDelegatingHandler(next);
                deepChain.Add(wrapper);
                next = wrapper;
            }

            using (var maxDepthPolicy = new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"], httpMessageHandler: deepChain[^1]))
            {
                maxDepthPolicy.EvaluateUri(new Uri("https://docs.example.com/a.xml")).IsAllowed.ShouldBeTrue();
            }

            var hop33 = new PassThroughDelegatingHandler(deepChain[^1]);
            deepChain.Add(hop33);

            ArgumentException ex = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
                new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"], httpMessageHandler: hop33));
            ex.ParamName.ShouldBe("httpMessageHandler");
        }
        finally
        {
            if (deepChain.Count > 0)
            {
                deepChain[^1].Dispose();
            }
        }

        // Valid DelegatingHandler with AllowAutoRedirect = false inner handler is accepted
        using (var safeInner = new SocketsHttpHandler { AllowAutoRedirect = false })
        using (var safeWrapper = new PassThroughDelegatingHandler(safeInner))
        using (var policy = new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"], httpMessageHandler: safeWrapper))
        {
            policy.EvaluateUri(new Uri("https://docs.example.com/a.xml")).IsAllowed.ShouldBeTrue();
        }

        // Valid DelegatingHandler with null InnerHandler is accepted cleanly
        using (var terminalDelegating = new PassThroughDelegatingHandler(null))
        using (var policy = new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"], httpMessageHandler: terminalDelegating))
        {
            policy.EvaluateUri(new Uri("https://docs.example.com/a.xml")).IsAllowed.ShouldBeTrue();
        }
    }

    [Test]
    public async Task ReadBoundedAsync_NonSeekableStream_EnforcesExactAndOverflowByteCaps_AndEmptyBody()
    {
        byte[] exact = new byte[128];
        Random.Shared.NextBytes(exact);
        byte[] over = new byte[129];
        Random.Shared.NextBytes(over);

        using var handler = new StubHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/exact" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekableStream(exact)) },
            "/over" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekableStream(over)) },
            "/empty" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekableStream([])) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });

        using var policy = new AllowlistedLinkResolverPolicy(
            allowedHosts: ["docs.example.com"],
            maxResponseBytes: 128,
            httpMessageHandler: handler);

        policy.AllowedSchemes.ShouldBeAssignableTo<System.Collections.Frozen.FrozenSet<string>>();
        policy.AllowedHosts.ShouldBeAssignableTo<System.Collections.Frozen.FrozenSet<string>>();

        using XmlLinkResource? ok = await policy.ResolveAsync(
            new XmlLinkRequest(new Uri("https://docs.example.com/exact"), "/exact"));
        ok.ShouldNotBeNull();
        ok!.Content.ToArray().ShouldBe(exact);

        using XmlLinkResource? empty = await policy.ResolveAsync(
            new XmlLinkRequest(new Uri("https://docs.example.com/empty"), "/empty"));
        empty.ShouldNotBeNull();
        empty!.Content.ToArray().ShouldBeEmpty();

        XmlLinkingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlLinkingException>(async () =>
            await policy.ResolveAsync(new XmlLinkRequest(new Uri("https://docs.example.com/over"), "/over")));
        ex.FailureKind.ShouldBe(XmlLinkingFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_LINK_MAX_RESPONSE_BYTES");
    }

    [Test]
    public async Task ResolveAsync_MaxResponseBytesAboveInt32Max_FailsClosed()
    {
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("<ok/>")),
        });

        using var policy = new AllowlistedLinkResolverPolicy(
            allowedHosts: ["docs.example.com"],
            maxResponseBytes: (long)int.MaxValue + 1,
            httpMessageHandler: handler);

        XmlLinkingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlLinkingException>(async () =>
            await policy.ResolveAsync(new XmlLinkRequest(new Uri("https://docs.example.com/ok"), "/ok")));
        ex.FailureKind.ShouldBe(XmlLinkingFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_LINK_MAX_RESPONSE_BYTES");
    }

    private static HttpResponseMessage Redirect(string location)
    {
        var msg = new HttpResponseMessage(HttpStatusCode.Found);
        msg.Headers.Location = new Uri(location);
        return msg;
    }

    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int remaining = data.Length - _pos;
            if (remaining <= 0) return 0;
            int toCopy = Math.Min(remaining, Math.Min(count, 32));
            data.AsSpan(_pos, toCopy).CopyTo(buffer.AsSpan(offset));
            _pos += toCopy;
            return toCopy;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int remaining = data.Length - _pos;
            if (remaining <= 0) return ValueTask.FromResult(0);
            int toCopy = Math.Min(remaining, Math.Min(buffer.Length, 32));
            data.AsSpan(_pos, toCopy).CopyTo(buffer.Span);
            _pos += toCopy;
            return ValueTask.FromResult(toCopy);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class PassThroughDelegatingHandler : DelegatingHandler
    {
        public PassThroughDelegatingHandler(HttpMessageHandler? innerHandler)
        {
            if (innerHandler is not null)
                InnerHandler = innerHandler;
        }
    }
}
