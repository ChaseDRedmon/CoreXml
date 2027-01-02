using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace CoreXml.Linking;

/// <summary>Represents the decision produced by <see cref="AllowlistedLinkResolverPolicy.EvaluateUri"/>.</summary>
public sealed record XmlLinkUriDecision(bool IsAllowed, string ReasonCode, string Reason);

/// <summary>Represents an immutable CIDR IP network prefix for IPv4 or IPv6 allow/block evaluation.</summary>
public readonly record struct XmlIpNetwork
{
    private readonly byte[] _networkBytes;
    private readonly int _prefixLength;

    /// <summary>Gets the base network address.</summary>
    public IPAddress NetworkAddress { get; }

    /// <summary>Gets the CIDR prefix length in bits.</summary>
    public int PrefixLength => _prefixLength;

    private XmlIpNetwork(IPAddress networkAddress, byte[] networkBytes, int prefixLength)
    {
        NetworkAddress = networkAddress;
        _networkBytes = networkBytes;
        _prefixLength = prefixLength;
    }

    /// <summary>Parses a CIDR notation string (for example, <c>10.0.0.0/8</c> or <c>2001:db8::/32</c>).</summary>
    public static XmlIpNetwork Parse(string cidr)
    {
        if (TryParse(cidr, out XmlIpNetwork network))
            return network;
        throw new FormatException($"'{cidr}' is not a valid CIDR network specification.");
    }

    /// <summary>Attempts to parse a CIDR notation string.</summary>
    public static bool TryParse(string? cidr, out XmlIpNetwork network)
    {
        network = default;
        if (string.IsNullOrWhiteSpace(cidr))
            return false;

        int slash = cidr.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == cidr.Length - 1)
            return false;

        if (!IPAddress.TryParse(cidr.AsSpan(0, slash), out IPAddress? addr))
            return false;

        int maxBits = addr.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (!int.TryParse(cidr.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int prefix) ||
            prefix < 0 || prefix > maxBits)
        {
            return false;
        }

        byte[] bytes = addr.GetAddressBytes();
        MaskBytes(bytes, prefix);
        network = new XmlIpNetwork(new IPAddress(bytes), bytes, prefix);
        return true;
    }

    /// <summary>Determines whether this network equals another <see cref="XmlIpNetwork"/> by normalized address and prefix length.</summary>
    public bool Equals(XmlIpNetwork other) =>
        _prefixLength == other._prefixLength &&
        Equals(NetworkAddress, other.NetworkAddress);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(NetworkAddress, _prefixLength);

    /// <summary>Determines whether <paramref name="address"/> falls within this CIDR prefix (unmapping IPv4-mapped IPv6 addresses).</summary>
    public bool Contains(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (_networkBytes is null)
            return false;

        IPAddress normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (normalized.AddressFamily != NetworkAddress.AddressFamily)
            return false;

        byte[] candidateBytes = normalized.GetAddressBytes();
        int fullBytes = _prefixLength / 8;
        for (int i = 0; i < fullBytes; i++)
        {
            if (candidateBytes[i] != _networkBytes[i])
                return false;
        }

        int remainingBits = _prefixLength % 8;
        if (remainingBits != 0)
        {
            int mask = 0xFF << (8 - remainingBits);
            if ((candidateBytes[fullBytes] & mask) != _networkBytes[fullBytes])
                return false;
        }

        return true;
    }

    private static void MaskBytes(byte[] bytes, int prefixLength)
    {
        int fullBytes = prefixLength / 8;
        int remainingBits = prefixLength % 8;
        if (fullBytes < bytes.Length)
        {
            if (remainingBits != 0)
            {
                bytes[fullBytes] = (byte)(bytes[fullBytes] & (0xFF << (8 - remainingBits)));
                fullBytes++;
            }
            for (int i = fullBytes; i < bytes.Length; i++)
                bytes[i] = 0;
        }
    }
}

/// <summary>
/// SSRF-hardened, allowlist-based <see cref="IXmlLinkResolver"/> policy that blocks loopback, private (RFC 1918 / ULA),
/// link-local (including cloud metadata <c>169.254.169.254</c>), CGNAT, multicast, and unspecified addresses by default.
/// </summary>
public sealed class AllowlistedLinkResolverPolicy : IXmlLinkResolver, IDisposable
{
    private static readonly XmlIpNetwork[] s_loopbackNetworks =
    [
        XmlIpNetwork.Parse("127.0.0.0/8"),
        XmlIpNetwork.Parse("::1/128"),
    ];

    private static readonly XmlIpNetwork[] s_unspecifiedNetworks =
    [
        XmlIpNetwork.Parse("0.0.0.0/8"),
        XmlIpNetwork.Parse("::/128"),
    ];

    private static readonly XmlIpNetwork[] s_linkLocalNetworks =
    [
        XmlIpNetwork.Parse("169.254.0.0/16"),
        XmlIpNetwork.Parse("fe80::/10"),
    ];

    private static readonly XmlIpNetwork[] s_privateNetworks =
    [
        XmlIpNetwork.Parse("10.0.0.0/8"),
        XmlIpNetwork.Parse("172.16.0.0/12"),
        XmlIpNetwork.Parse("192.168.0.0/16"),
        XmlIpNetwork.Parse("100.64.0.0/10"),
        XmlIpNetwork.Parse("192.0.0.0/24"),
        XmlIpNetwork.Parse("198.18.0.0/15"),
        XmlIpNetwork.Parse("240.0.0.0/4"),
        XmlIpNetwork.Parse("fc00::/7"),
        XmlIpNetwork.Parse("::/96"),
        XmlIpNetwork.Parse("::ffff:0:0:0/96"),
        XmlIpNetwork.Parse("64:ff9b::/96"),
        XmlIpNetwork.Parse("64:ff9b:1::/48"),
        XmlIpNetwork.Parse("100::/64"),
        XmlIpNetwork.Parse("2001::/32"),
        XmlIpNetwork.Parse("2002::/16"),
        XmlIpNetwork.Parse("fec0::/10"),
    ];

    private static readonly XmlIpNetwork[] s_multicastNetworks =
    [
        XmlIpNetwork.Parse("224.0.0.0/4"),
        XmlIpNetwork.Parse("ff00::/8"),
    ];

    private readonly FrozenSet<string> _allowedSchemes;
    private readonly FrozenSet<string> _allowedHosts;
    private readonly XmlIpNetwork[] _allowedNetworks;
    private readonly int _maxRedirects;
    private readonly TimeSpan _timeout;
    private readonly long _maxResponseBytes;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private bool _disposed;

    /// <summary>Gets the permitted URI schemes (default: <c>https</c> only).</summary>
    public IReadOnlySet<string> AllowedSchemes => _allowedSchemes;

    /// <summary>Gets the explicitly permitted hostnames or literal IPs.</summary>
    public IReadOnlySet<string> AllowedHosts => _allowedHosts;

    /// <summary>Gets the explicitly permitted CIDR IP networks.</summary>
    public IReadOnlyList<XmlIpNetwork> AllowedNetworks => _allowedNetworks;

    /// <summary>Gets whether loopback addresses (<c>127.0.0.0/8</c>, <c>::1</c>, <c>localhost</c>) are permitted.</summary>
    public bool AllowLoopback { get; }

    /// <summary>Gets whether RFC 1918, CGNAT, and IPv6 ULA private addresses are permitted.</summary>
    public bool AllowPrivateNetworks { get; }

    /// <summary>Gets whether link-local addresses (<c>169.254.0.0/16</c>, <c>fe80::/10</c>) are permitted.</summary>
    public bool AllowLinkLocal { get; }

    /// <summary>Gets whether multicast addresses (<c>224.0.0.0/4</c>, <c>ff00::/8</c>) are permitted.</summary>
    public bool AllowMulticast { get; }

    /// <summary>Gets whether unspecified addresses (<c>0.0.0.0/8</c>, <c>::</c>) are permitted.</summary>
    public bool AllowUnspecified { get; }

    /// <summary>Gets the maximum number of HTTP redirects followed (default 3).</summary>
    public int MaxRedirects => _maxRedirects;

    /// <summary>Gets the per-request timeout (default 10 seconds).</summary>
    public TimeSpan Timeout => _timeout;

    /// <summary>Gets the maximum permitted response payload size in bytes (default 4 MiB).</summary>
    public long MaxResponseBytes => _maxResponseBytes;

    /// <summary>Initializes a new <see cref="AllowlistedLinkResolverPolicy"/>.</summary>
    public AllowlistedLinkResolverPolicy(
        IEnumerable<string>? allowedSchemes = null,
        IEnumerable<string>? allowedHosts = null,
        IEnumerable<XmlIpNetwork>? allowedNetworks = null,
        bool allowLoopback = false,
        bool allowPrivateNetworks = false,
        bool allowLinkLocal = false,
        bool allowMulticast = false,
        bool allowUnspecified = false,
        int maxRedirects = 3,
        TimeSpan? timeout = null,
        long maxResponseBytes = 4 * 1024 * 1024,
        HttpMessageHandler? httpMessageHandler = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRedirects);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxResponseBytes);

        TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromSeconds(10);
        if (effectiveTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be positive.");

        var allowedSchemesSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (allowedSchemes is null)
        {
            allowedSchemesSet.Add("https");
        }
        else
        {
            foreach (string scheme in allowedSchemes)
            {
                if (!string.IsNullOrWhiteSpace(scheme))
                    allowedSchemesSet.Add(scheme.Trim());
            }
        }
        _allowedSchemes = allowedSchemesSet.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        var allowedHostsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (allowedHosts is not null)
        {
            foreach (string host in allowedHosts)
            {
                string normalized = NormalizeHost(host);
                if (normalized.Length > 0)
                    allowedHostsSet.Add(normalized);
            }
        }
        _allowedHosts = allowedHostsSet.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        _allowedNetworks = allowedNetworks is null ? [] : [.. allowedNetworks];

        AllowLoopback = allowLoopback;
        AllowPrivateNetworks = allowPrivateNetworks;
        AllowLinkLocal = allowLinkLocal;
        AllowMulticast = allowMulticast;
        AllowUnspecified = allowUnspecified;
        _maxRedirects = maxRedirects;
        _timeout = effectiveTimeout;
        _maxResponseBytes = maxResponseBytes;

        if (httpMessageHandler is not null)
        {
            ValidateHttpMessageHandler(httpMessageHandler);
            _httpClient = new HttpClient(httpMessageHandler, disposeHandler: false);
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectCallback = ConnectWithSsrfValidationAsync,
            };
            _httpClient = new HttpClient(handler, disposeHandler: true);
        }
        _httpClient.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        _ownsClient = true;
    }

    /// <summary>Evaluates whether <paramref name="uri"/> is permitted by this policy without opening any network connection.</summary>
    public XmlLinkUriDecision EvaluateUri(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
            return new XmlLinkUriDecision(false, "CXML_LINK_INVALID_URI", "URI must be non-null and absolute.");

        if (!_allowedSchemes.Contains(uri.Scheme))
            return new XmlLinkUriDecision(false, "CXML_LINK_SCHEME_DENIED", $"URI scheme '{uri.Scheme}' is not allowlisted.");

        if (uri.UserInfo.Length > 0)
            return new XmlLinkUriDecision(false, "CXML_LINK_USERINFO_DENIED", "URIs containing userinfo credentials are denied.");

        string host = NormalizeHost(uri.IdnHost);
        if (host.Length == 0)
            return new XmlLinkUriDecision(false, "CXML_LINK_EMPTY_HOST", "URI must specify a host.");

        if (TryParseIpHost(host, out IPAddress? ip))
        {
            XmlLinkUriDecision ipDecision = EvaluateIpAddress(ip);
            if (!ipDecision.IsAllowed)
                return ipDecision;

            bool ipAllowed = _allowedHosts.Contains(host) || MatchesAllowedNetwork(ip);
            return ipAllowed
                ? new XmlLinkUriDecision(true, "CXML_LINK_ALLOWED", "IP literal permitted by policy.")
                : new XmlLinkUriDecision(false, "CXML_LINK_HOST_DENIED", string.Create(CultureInfo.InvariantCulture, $"IP address '{ip}' is not in the allowlist."));
        }

        if (!AllowLoopback && IsLocalhostName(host))
            return new XmlLinkUriDecision(false, "CXML_LINK_LOOPBACK_DENIED", $"Loopback hostname '{host}' is denied.");

        return _allowedHosts.Contains(host)
            ? new XmlLinkUriDecision(true, "CXML_LINK_ALLOWED", "Hostname permitted by policy.")
            : new XmlLinkUriDecision(false, "CXML_LINK_HOST_DENIED", $"Hostname '{host}' is not in the allowlist.");
    }

    /// <summary>Always returns <see langword="false"/> to avoid synchronous network I/O; use <see cref="ResolveAsync"/> for HTTP resolution.</summary>
    public bool TryResolve(XmlLinkRequest request, [NotNullWhen(true)] out XmlLinkResource? resource)
    {
        ArgumentNullException.ThrowIfNull(request);
        resource = null;
        return false;
    }

    /// <summary>Resolves an external link asynchronously after enforcing URI policy, redirect re-validation, timeout, and response byte caps.</summary>
    public async ValueTask<XmlLinkResource?> ResolveAsync(XmlLinkRequest request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        XmlLinkUriDecision initial = EvaluateUri(request.Uri);
        if (!initial.IsAllowed)
            return null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_timeout);

        Uri currentUri = request.Uri;
        for (int redirectCount = 0; redirectCount <= _maxRedirects; redirectCount++)
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Get, currentUri);
            using HttpResponseMessage response = await _httpClient
                .SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(ConfigureAwaitOptions.None);

            if (IsRedirectStatus(response.StatusCode))
            {
                if (redirectCount >= _maxRedirects || response.Headers.Location is null)
                    return null;

                Uri? nextUri;
                if (response.Headers.Location.IsAbsoluteUri)
                {
                    nextUri = response.Headers.Location;
                }
                else if (!Uri.TryCreate(currentUri, response.Headers.Location, out nextUri))
                {
                    return null;
                }

                if (!EvaluateUri(nextUri).IsAllowed)
                    return null;

                currentUri = nextUri;
                continue;
            }

            if (!response.IsSuccessStatusCode)
                return null;

            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength.HasValue && contentLength.Value > _maxResponseBytes)
                throw XmlLinkingException.Create(
                    XmlLinkingFailureKind.LimitExceeded,
                    "CXML_LINK_MAX_RESPONSE_BYTES",
                    string.Create(CultureInfo.InvariantCulture, $"Response exceeded the maximum size limit of {_maxResponseBytes} bytes."),
                    currentUri.OriginalString);

            byte[] payload = await ReadBoundedAsync(response.Content, _maxResponseBytes, currentUri, cts.Token)
                .ConfigureAwait(ConfigureAwaitOptions.None);
            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            return new XmlLinkResource(currentUri, payload, mediaType);
        }

        return null;
    }

    /// <summary>Disposes the underlying <see cref="HttpClient"/>.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            if (_ownsClient)
                _httpClient.Dispose();
        }
    }

    private XmlLinkUriDecision EvaluateIpAddress(IPAddress address)
    {
        IPAddress normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

        if (!AllowUnspecified && MatchesAny(normalized, s_unspecifiedNetworks))
            return new XmlLinkUriDecision(false, "CXML_LINK_UNSPECIFIED_DENIED", string.Create(CultureInfo.InvariantCulture, $"Unspecified IP address '{address}' is denied."));

        if (!AllowLoopback && MatchesAny(normalized, s_loopbackNetworks))
            return new XmlLinkUriDecision(false, "CXML_LINK_LOOPBACK_DENIED", string.Create(CultureInfo.InvariantCulture, $"Loopback IP address '{address}' is denied."));

        if (!AllowLinkLocal && MatchesAny(normalized, s_linkLocalNetworks))
            return new XmlLinkUriDecision(false, "CXML_LINK_LINKLOCAL_DENIED", string.Create(CultureInfo.InvariantCulture, $"Link-local IP address '{address}' is denied."));

        if (!AllowPrivateNetworks && MatchesAny(normalized, s_privateNetworks))
            return new XmlLinkUriDecision(false, "CXML_LINK_PRIVATE_DENIED", string.Create(CultureInfo.InvariantCulture, $"Private IP address '{address}' is denied."));

        if (!AllowMulticast && MatchesAny(normalized, s_multicastNetworks))
            return new XmlLinkUriDecision(false, "CXML_LINK_MULTICAST_DENIED", string.Create(CultureInfo.InvariantCulture, $"Multicast IP address '{address}' is denied."));

        return new XmlLinkUriDecision(true, "CXML_LINK_ALLOWED", "IP address passed SSRF range checks.");
    }

    private bool MatchesAllowedNetwork(IPAddress address)
    {
        for (int i = 0; i < _allowedNetworks.Length; i++)
        {
            if (_allowedNetworks[i].Contains(address))
                return true;
        }
        return false;
    }

    private async ValueTask<Stream> ConnectWithSsrfValidationAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.None);

        Exception? lastError = null;
        for (int i = 0; i < addresses.Length; i++)
        {
            IPAddress address = addresses[i];
            if (!EvaluateIpAddress(address).IsAllowed)
            {
                throw XmlLinkingException.Create(
                    XmlLinkingFailureKind.ExternalLinkDenied,
                    "CXML_LINK_SSRF_BLOCKED",
                    "Resolved target address is blocked by SSRF policy.",
                    context.DnsEndPoint.Host);
            }

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken)
                    .ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is SocketException or OperationCanceledException && i + 1 < addresses.Length)
            {
                socket.Dispose();
                lastError = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw lastError ?? new SocketException((int)SocketError.HostNotFound);
    }

    private static async Task<byte[]> ReadBoundedAsync(
        HttpContent content,
        long maxBytes,
        Uri uri,
        CancellationToken cancellationToken)
    {
        if (maxBytes > Array.MaxLength)
        {
            throw XmlLinkingException.Create(
                XmlLinkingFailureKind.LimitExceeded,
                "CXML_LINK_MAX_RESPONSE_BYTES",
                string.Create(CultureInfo.InvariantCulture, $"Configured maximum response size limit of {maxBytes} bytes exceeds the supported buffer limit of {Array.MaxLength} bytes."),
                uri.OriginalString);
        }

        int boundedMax = (int)maxBytes;
        Stream stream = await content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.None);
        await using (stream.ConfigureAwait(false))
        {
            using var writer = new XmlPooledBufferWriter(
                initialCapacity: Math.Min(boundedMax, 16 * 1024),
                zeroBuffersOnDispose: true,
                maxBytes: boundedMax);
            if (!await writer.TryReadFromAsync(stream, cancellationToken).ConfigureAwait(false))
            {
                throw XmlLinkingException.Create(
                    XmlLinkingFailureKind.LimitExceeded,
                    "CXML_LINK_MAX_RESPONSE_BYTES",
                    string.Create(CultureInfo.InvariantCulture, $"Response exceeded the maximum size limit of {maxBytes} bytes."),
                    uri.OriginalString);
            }

            return writer.ToArray();
        }
    }

    private static void ValidateHttpMessageHandler(HttpMessageHandler httpMessageHandler)
    {
        const int MaxHandlerChainDepth = 32;
        HashSet<object?>? visited = null;
        HttpMessageHandler? current = httpMessageHandler;
        int depth = 0;

        while (current is not null)
        {
            if (current is SocketsHttpHandler { AllowAutoRedirect: true } or HttpClientHandler { AllowAutoRedirect: true })
            {
                throw new ArgumentException(
                    "Caller-supplied HttpMessageHandler must disable AllowAutoRedirect so redirects can be re-validated against SSRF policy.",
                    nameof(httpMessageHandler));
            }

            if (current is not DelegatingHandler delegating)
                break;

            if (depth >= MaxHandlerChainDepth)
            {
                throw new ArgumentException(
                    "Caller-supplied DelegatingHandler chain exceeds maximum supported depth.",
                    nameof(httpMessageHandler));
            }

            visited ??= [with(ReferenceEqualityComparer.Instance)];
            if (!visited.Add(current))
            {
                throw new ArgumentException(
                    "Caller-supplied DelegatingHandler chain contains a cycle.",
                    nameof(httpMessageHandler));
            }

            current = delegating.InnerHandler;
            depth++;
        }
    }

    private static bool MatchesAny(IPAddress address, XmlIpNetwork[] networks)
    {
        for (int i = 0; i < networks.Length; i++)
        {
            if (networks[i].Contains(address))
                return true;
        }
        return false;
    }

    private static bool TryParseIpHost(string host, [NotNullWhen(true)] out IPAddress? address)
    {
        ReadOnlySpan<char> span = host.AsSpan();
        int zone = span.IndexOf('%');
        if (zone >= 0)
            span = span[..zone];

        return IPAddress.TryParse(span, out address);
    }

    private static string NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return string.Empty;

        string trimmed = host.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']')
            trimmed = trimmed[1..^1];

        return trimmed.TrimEnd('.').ToLowerInvariant();
    }

    private static bool IsLocalhostName(string host) =>
        string.Equals(host, "localhost", StringComparison.Ordinal) ||
        host.EndsWith(".localhost", StringComparison.Ordinal);

    private static bool IsRedirectStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;
}
