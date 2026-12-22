using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml.Linking;
using Xunit;

namespace SystemTextXml.Linking.Tests;

public sealed class LinkResolverPolicyTests
{
    [Fact]
    public async Task DenyAllLinkResolver_BlocksEverything()
    {
        var req = new XmlLinkRequest(new Uri("https://example.com/a.xml"), "https://example.com/a.xml");
        Assert.False(DenyAllLinkResolver.Instance.TryResolve(req, out XmlLinkResource? syncRes));
        Assert.Null(syncRes);

        XmlLinkResource? asyncRes = await DenyAllLinkResolver.Instance.ResolveAsync(req);
        Assert.Null(asyncRes);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await DenyAllLinkResolver.Instance.ResolveAsync(req, cts.Token));
    }

    [Theory]
    [InlineData("http://docs.example.com/a.xml")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://docs.example.com/a.xml")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/xml,<root/>")]
    public void AllowlistedPolicy_BlocksDisallowedSchemes(string uri)
    {
        using var policy = new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"]);
        XmlLinkUriDecision decision = policy.EvaluateUri(new Uri(uri));
        Assert.False(decision.IsAllowed);
        Assert.Equal("STX_LINK_SCHEME_DENIED", decision.ReasonCode);
    }

    [Theory]
    [InlineData("https://127.0.0.1/a.xml")]
    [InlineData("https://127.255.255.254/a.xml")]
    [InlineData("https://[::1]/a.xml")]
    [InlineData("https://[::ffff:127.0.0.1]/a.xml")]
    [InlineData("https://localhost/a.xml")]
    [InlineData("https://api.localhost/a.xml")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://[::ffff:169.254.169.254]/latest/meta-data/")]
    [InlineData("https://[fe80::1]/a.xml")]
    [InlineData("https://10.0.0.1/a.xml")]
    [InlineData("https://172.16.0.1/a.xml")]
    [InlineData("https://172.31.255.254/a.xml")]
    [InlineData("https://192.168.1.10/a.xml")]
    [InlineData("https://100.64.0.1/a.xml")]
    [InlineData("https://198.18.0.1/a.xml")]
    [InlineData("https://240.0.0.1/a.xml")]
    [InlineData("https://[fc00::1]/a.xml")]
    [InlineData("https://[fd12:3456::1]/a.xml")]
    [InlineData("https://[::2]/a.xml")]
    [InlineData("https://[64:ff9b::1]/a.xml")]
    [InlineData("https://224.0.0.1/a.xml")]
    [InlineData("https://[ff02::1]/a.xml")]
    [InlineData("https://0.0.0.0/a.xml")]
    [InlineData("https://[::]/a.xml")]
    [InlineData("https://evil.example.com/a.xml")]
    [InlineData("https://user:pass@docs.example.com/a.xml")]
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
        Assert.False(decision.IsAllowed, $"Expected {uri} to be blocked.");
    }

    [Fact]
    public void AllowlistedPolicy_AllowsExplicitlyPermittedHostAndCidr()
    {
        using var policy = new AllowlistedLinkResolverPolicy(
            allowedHosts: ["docs.example.com"],
            allowedNetworks: [XmlIpNetwork.Parse("203.0.113.0/24")]);

        Assert.True(policy.EvaluateUri(new Uri("https://docs.example.com/schema.xml")).IsAllowed);
        Assert.True(policy.EvaluateUri(new Uri("https://DOCS.EXAMPLE.COM./schema.xml")).IsAllowed);
        Assert.True(policy.EvaluateUri(new Uri("https://203.0.113.42/schema.xml")).IsAllowed);
        Assert.False(policy.EvaluateUri(new Uri("https://203.0.114.1/schema.xml")).IsAllowed);
    }

    [Fact]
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
        Assert.NotNull(ok);
        Assert.Equal("<ok/>", Encoding.UTF8.GetString(ok!.Content.Span));

        XmlLinkResource? ssrf = await policy.ResolveAsync(
            new XmlLinkRequest(new Uri("https://docs.example.com/redir-ssrf"), "/redir-ssrf"));
        Assert.Null(ssrf);

        XmlLinkResource? loop = await policy.ResolveAsync(
            new XmlLinkRequest(new Uri("https://docs.example.com/redir-loop"), "/redir-loop"));
        Assert.Null(loop);

        XmlLinkingException sizeEx = await Assert.ThrowsAsync<XmlLinkingException>(async () =>
            await policy.ResolveAsync(new XmlLinkRequest(new Uri("https://docs.example.com/too-big"), "/too-big")));
        Assert.Equal(XmlLinkingFailureKind.LimitExceeded, sizeEx.FailureKind);
        Assert.Equal("STX_LINK_MAX_RESPONSE_BYTES", sizeEx.FailureCode);
    }

    [Fact]
    public void XmlIpNetwork_ValueEqualityAndHashCode_CompareAddressAndPrefix()
    {
        XmlIpNetwork a = XmlIpNetwork.Parse("10.0.0.1/8");
        XmlIpNetwork b = XmlIpNetwork.Parse("10.255.255.255/8");
        XmlIpNetwork c = XmlIpNetwork.Parse("10.0.0.0/16");

        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
        Assert.NotEqual(default, a);
    }

    [Fact]
    public void AllowlistedPolicy_RejectsCallerHandlerWithAutoRedirectEnabled()
    {
        using var socketsHandler = new SocketsHttpHandler { AllowAutoRedirect = true };
        Assert.Throws<ArgumentException>(() =>
            new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"], httpMessageHandler: socketsHandler));

        using var clientHandler = new HttpClientHandler { AllowAutoRedirect = true };
        Assert.Throws<ArgumentException>(() =>
            new AllowlistedLinkResolverPolicy(allowedHosts: ["docs.example.com"], httpMessageHandler: clientHandler));
    }

    [Fact]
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

        Assert.IsAssignableFrom<System.Collections.Frozen.FrozenSet<string>>(policy.AllowedSchemes);
        Assert.IsAssignableFrom<System.Collections.Frozen.FrozenSet<string>>(policy.AllowedHosts);

        using XmlLinkResource? ok = await policy.ResolveAsync(
            new XmlLinkRequest(new Uri("https://docs.example.com/exact"), "/exact"));
        Assert.NotNull(ok);
        Assert.Equal(exact, ok!.Content.ToArray());

        using XmlLinkResource? empty = await policy.ResolveAsync(
            new XmlLinkRequest(new Uri("https://docs.example.com/empty"), "/empty"));
        Assert.NotNull(empty);
        Assert.Empty(empty!.Content.ToArray());

        XmlLinkingException ex = await Assert.ThrowsAsync<XmlLinkingException>(async () =>
            await policy.ResolveAsync(new XmlLinkRequest(new Uri("https://docs.example.com/over"), "/over")));
        Assert.Equal(XmlLinkingFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("STX_LINK_MAX_RESPONSE_BYTES", ex.FailureCode);
    }

    [Fact]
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

        XmlLinkingException ex = await Assert.ThrowsAsync<XmlLinkingException>(async () =>
            await policy.ResolveAsync(new XmlLinkRequest(new Uri("https://docs.example.com/ok"), "/ok")));
        Assert.Equal(XmlLinkingFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("STX_LINK_MAX_RESPONSE_BYTES", ex.FailureCode);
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
}
