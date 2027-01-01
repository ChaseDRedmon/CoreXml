using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CoreXml.Linking;

namespace CoreXml.Media.Dash;

/// <summary>
/// Deny-by-default <see cref="IXmlLinkResolver"/> policy for MPEG-DASH <c>xlink:href</c> resolution.
/// Blocks SSRF and cyclic remote <c>&lt;Period&gt;</c> chains while delegating permitted requests to an inner resolver.
/// </summary>
public sealed class DashXLinkPolicy : IXmlLinkResolver
{
    private readonly IXmlLinkResolver _innerResolver;

    /// <summary>Gets a shared deny-all default policy blocking all remote DASH XLinks.</summary>
    public static DashXLinkPolicy DenyAll { get; } = new(DenyAllLinkResolver.Instance, allowExternalLinks: false);

    /// <summary>Gets whether external <c>xlink:href</c> resolution is enabled.</summary>
    public bool AllowExternalLinks { get; }

    /// <summary>Gets the maximum recursion depth for remote Period expansion.</summary>
    public int MaxDepth { get; }

    /// <summary>Gets the maximum total remote Period expansions per MPD.</summary>
    public int MaxExpansions { get; }

    /// <summary>Initializes a deny-by-default DASH XLink policy.</summary>
    public DashXLinkPolicy(
        IXmlLinkResolver? innerResolver = null,
        bool allowExternalLinks = false,
        int maxDepth = 4,
        int maxExpansions = 16)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxDepth);
        ArgumentOutOfRangeException.ThrowIfNegative(maxExpansions);
        _innerResolver = innerResolver ?? DenyAllLinkResolver.Instance;
        AllowExternalLinks = allowExternalLinks;
        MaxDepth = maxDepth;
        MaxExpansions = maxExpansions;
    }

    /// <inheritdoc/>
    public bool TryResolve(XmlLinkRequest request, [NotNullWhen(true)] out XmlLinkResource? resource)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!AllowExternalLinks)
        {
            resource = null;
            return false;
        }
        return _innerResolver.TryResolve(request, out resource);
    }

    /// <inheritdoc/>
    public ValueTask<XmlLinkResource?> ResolveAsync(XmlLinkRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!AllowExternalLinks)
            return ValueTask.FromResult<XmlLinkResource?>(null);
        return _innerResolver.ResolveAsync(request, cancellationToken);
    }

    /// <summary>Synchronously resolves <c>xlink:href</c> remote Periods in <paramref name="mpd"/> with SSRF and cycle protection.</summary>
    public DashMpd ResolvePeriodXLinks(DashMpd mpd, Uri? baseUri = null, DashLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(mpd);
        DashLimits opts = limits ?? DashLimits.Default;
        int maxDepth = Math.Min(MaxDepth, opts.MaxXLinkDepth);
        int maxExpansions = Math.Min(MaxExpansions, opts.MaxXLinkExpansions);
        int expansions = 0;
        var activeUris = new HashSet<string>(StringComparer.Ordinal);
        if (baseUri is not null)
            activeUris.Add(baseUri.AbsoluteUri);

        var resolvedPeriods = new List<DashPeriod>(mpd.Periods.Count);
        for (int i = 0; i < mpd.Periods.Count; i++)
            ExpandPeriodSync(mpd.Periods[i], baseUri, depth: 0, maxDepth, maxExpansions, ref expansions, activeUris, opts, resolvedPeriods);

        return CloneMpdWithPeriods(mpd, resolvedPeriods);
    }

    /// <summary>Asynchronously resolves <c>xlink:href</c> remote Periods in <paramref name="mpd"/> with SSRF and cycle protection.</summary>
    public async ValueTask<DashMpd> ResolvePeriodXLinksAsync(DashMpd mpd, Uri? baseUri = null, DashLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mpd);
        cancellationToken.ThrowIfCancellationRequested();
        DashLimits opts = limits ?? DashLimits.Default;
        int maxDepth = Math.Min(MaxDepth, opts.MaxXLinkDepth);
        int maxExpansions = Math.Min(MaxExpansions, opts.MaxXLinkExpansions);
        var state = new AsyncExpansionState(maxDepth, maxExpansions);
        if (baseUri is not null)
            state.ActiveUris.Add(baseUri.AbsoluteUri);

        var resolvedPeriods = new List<DashPeriod>(mpd.Periods.Count);
        for (int i = 0; i < mpd.Periods.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ExpandPeriodAsync(mpd.Periods[i], baseUri, depth: 0, state, opts, resolvedPeriods, cancellationToken).ConfigureAwait(false);
        }

        return CloneMpdWithPeriods(mpd, resolvedPeriods);
    }

    private void ExpandPeriodSync(
        DashPeriod period,
        Uri? baseUri,
        int depth,
        int maxDepth,
        int maxExpansions,
        ref int expansions,
        HashSet<string> activeUris,
        DashLimits opts,
        List<DashPeriod> output)
    {
        if (string.IsNullOrEmpty(period.XLinkHref))
        {
            output.Add(period);
            return;
        }

        Uri targetUri = ValidateAndPrepareTarget(period.XLinkHref, baseUri, depth, maxDepth, maxExpansions, expansions, activeUris);
        expansions++;

        var request = new XmlLinkRequest(targetUri, period.XLinkHref, baseUri?.AbsoluteUri, Role: "period", ArcRole: null, MediaType: "application/dash+xml");
        if (!TryResolve(request, out XmlLinkResource? resource))
            throw new XmlLinkingException(XmlLinkingFailureKind.ExternalLinkDenied, "DASH_XLINK_DENIED", "DASH xlink:href target was denied by policy.", targetUri: null);

        using (resource)
        {
            DashMpd remote = ParseRemotePeriodDocument(resource.Content.Span, opts, targetUri.AbsoluteUri);
            activeUris.Add(targetUri.AbsoluteUri);
            try
            {
                for (int i = 0; i < remote.Periods.Count; i++)
                    ExpandPeriodSync(remote.Periods[i], targetUri, depth + 1, maxDepth, maxExpansions, ref expansions, activeUris, opts, output);
            }
            finally
            {
                activeUris.Remove(targetUri.AbsoluteUri);
            }
        }
    }

    private async ValueTask ExpandPeriodAsync(
        DashPeriod period,
        Uri? baseUri,
        int depth,
        AsyncExpansionState state,
        DashLimits opts,
        List<DashPeriod> output,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(period.XLinkHref))
        {
            output.Add(period);
            return;
        }

        Uri targetUri = ValidateAndPrepareTarget(period.XLinkHref, baseUri, depth, state.MaxDepth, state.MaxExpansions, state.Expansions, state.ActiveUris);
        state.Expansions++;

        var request = new XmlLinkRequest(targetUri, period.XLinkHref, baseUri?.AbsoluteUri, Role: "period", ArcRole: null, MediaType: "application/dash+xml");
        XmlLinkResource? resource = await ResolveAsync(request, cancellationToken).ConfigureAwait(false) ?? throw new XmlLinkingException(XmlLinkingFailureKind.ExternalLinkDenied, "DASH_XLINK_DENIED", "DASH xlink:href was denied by policy.");
        using (resource)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DashMpd remote = ParseRemotePeriodDocument(resource.Content.Span, opts, targetUri.AbsoluteUri);
            state.ActiveUris.Add(targetUri.AbsoluteUri);
            try
            {
                for (int i = 0; i < remote.Periods.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await ExpandPeriodAsync(remote.Periods[i], targetUri, depth + 1, state, opts, output, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                state.ActiveUris.Remove(targetUri.AbsoluteUri);
            }
        }
    }

    private Uri ValidateAndPrepareTarget(string href, Uri? baseUri, int depth, int maxDepth, int maxExpansions, int currentExpansions, HashSet<string> activeUris)
    {
        if (!AllowExternalLinks)
            throw new XmlLinkingException(XmlLinkingFailureKind.ExternalLinkDenied, "DASH_XLINK_DENIED", "External DASH xlink:href is denied by default.", targetUri: null);

        if (depth >= maxDepth)
            throw new XmlLinkingException(XmlLinkingFailureKind.LimitExceeded, "DASH_XLINK_MAX_DEPTH", string.Create(CultureInfo.InvariantCulture, $"DASH xlink:href depth exceeds limit ({maxDepth})."), targetUri: null);

        if (currentExpansions >= maxExpansions)
            throw new XmlLinkingException(XmlLinkingFailureKind.LimitExceeded, "DASH_XLINK_MAX_EXPANSIONS", string.Create(CultureInfo.InvariantCulture, $"DASH xlink:href expansions exceed limit ({maxExpansions})."), targetUri: null);

        if (!TryBuildAbsoluteUri(href, baseUri, out Uri? targetUri))
            throw new XmlLinkingException(XmlLinkingFailureKind.InvalidLink, "DASH_XLINK_INVALID_URI", "DASH xlink:href is not a valid absolute URI.", targetUri: null);

        if (activeUris.Contains(targetUri.AbsoluteUri))
            throw new XmlLinkingException(XmlLinkingFailureKind.CycleDetected, "DASH_XLINK_CYCLE", "Cyclic DASH xlink:href reference detected.", targetUri: null);

        return targetUri;
    }

    private static bool TryBuildAbsoluteUri(string href, Uri? baseUri, [NotNullWhen(true)] out Uri? result)
    {
        if (Uri.TryCreate(href, UriKind.Absolute, out Uri? abs))
        {
            result = abs;
            return true;
        }
        if (baseUri is not null && Uri.TryCreate(baseUri, href, out Uri? resolved))
        {
            result = resolved;
            return true;
        }
        result = null;
        return false;
    }

    private static DashMpd ParseRemotePeriodDocument(ReadOnlySpan<byte> utf8, DashLimits opts, string uri)
    {
        if (utf8.Length > opts.MaxDocumentBytes)
            throw new XmlLinkingException(XmlLinkingFailureKind.LimitExceeded, "DASH_XLINK_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"Remote DASH target exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."), targetUri: null);

        try
        {
            // Inspect root element via Utf8XmlReader so XML prologs/comments/declarations are skipped cleanly.
            var peekReader = new Utf8XmlReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = true,
                MaxDepth = Math.Max(1, opts.MaxDepth),
                MaxAttributes = Math.Max(1, opts.MaxAttributesPerElement),
            }));
            while (peekReader.Read() && peekReader.TokenType != XmlTokenType.StartElement) { }

            if (peekReader.TokenType == XmlTokenType.StartElement && peekReader.LocalNameSpan.SequenceEqual("Period"u8))
            {
                int rootStartByte = checked((int)peekReader.TokenStartIndex);
                ReadOnlySpan<byte> periodSlice = utf8[rootStartByte..];
                ReadOnlySpan<byte> prefix = "<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" type=\"static\">"u8;
                ReadOnlySpan<byte> suffix = "</MPD>"u8;
                byte[] wrapped = new byte[prefix.Length + periodSlice.Length + suffix.Length];
                prefix.CopyTo(wrapped);
                periodSlice.CopyTo(wrapped.AsSpan(prefix.Length));
                suffix.CopyTo(wrapped.AsSpan(prefix.Length + periodSlice.Length));
                DashLimits wrapperOpts = opts with { MaxDocumentBytes = Math.Max(opts.MaxDocumentBytes, wrapped.Length) };
                return DashMpdReader.Read(wrapped, wrapperOpts);
            }

            return DashMpdReader.Read(utf8, opts);
        }
        catch (Exception ex) when (ex is DashException or XmlProcessingException or FormatException)
        {
            throw new XmlLinkingException(XmlLinkingFailureKind.InvalidDocument, "DASH_XLINK_INVALID_TARGET", "Invalid remote DASH target document.");
        }
    }

    private static DashMpd CloneMpdWithPeriods(DashMpd source, List<DashPeriod> periods) => new()
    {
        NamespaceUri = source.NamespaceUri,
        Type = source.Type,
        Profiles = source.Profiles,
        MediaPresentationDuration = source.MediaPresentationDuration,
        MinimumUpdatePeriod = source.MinimumUpdatePeriod,
        MinBufferTime = source.MinBufferTime,
        TimeShiftBufferDepth = source.TimeShiftBufferDepth,
        SuggestedPresentationDelay = source.SuggestedPresentationDelay,
        AvailabilityStartTime = source.AvailabilityStartTime,
        PublishTime = source.PublishTime,
        BaseUrls = [.. source.BaseUrls],
        Periods = periods,
        ExtraAttributes = new Dictionary<string, string>(source.ExtraAttributes, StringComparer.Ordinal),
    };

    private sealed class AsyncExpansionState(int maxDepth, int maxExpansions)
    {
        public readonly int MaxDepth = maxDepth;
        public readonly int MaxExpansions = maxExpansions;
        public readonly HashSet<string> ActiveUris = [with(StringComparer.Ordinal)];
        public int Expansions;
    }
}
