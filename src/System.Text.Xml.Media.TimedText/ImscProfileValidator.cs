namespace System.Text.Xml.Media.TimedText;

/// <summary>
/// Offline W3C IMSC 1.1 / 1.2 Text and Image profile validator.
/// Guarantees zero external font or resource fetches (never performs network or filesystem I/O).
/// </summary>
public static class ImscProfileValidator
{
    /// <summary>IMSC 1.1 Text profile designator URI.</summary>
    public const string Imsc11TextProfileUri = "http://www.w3.org/ns/ttml/profile/imsc1.1/text";

    /// <summary>IMSC 1.1 Image profile designator URI.</summary>
    public const string Imsc11ImageProfileUri = "http://www.w3.org/ns/ttml/profile/imsc1.1/image";

    /// <summary>IMSC 1.2 Text profile designator URI.</summary>
    public const string Imsc12TextProfileUri = "http://www.w3.org/ns/ttml/profile/imsc1.2/text";

    /// <summary>IMSC 1.2 Image profile designator URI.</summary>
    public const string Imsc12ImageProfileUri = "http://www.w3.org/ns/ttml/profile/imsc1.2/image";

    /// <summary>Parses and validates UTF-8 TTML bytes against the specified IMSC profile.</summary>
    public static TtmlValidationResult Validate(ReadOnlySpan<byte> utf8Xml, ImscProfile profile, TtmlOptions? options = null)
    {
        TtmlDocument document = TtmlDocument.Parse(utf8Xml, options);
        return Validate(document, profile);
    }

    /// <summary>Validates an already parsed <see cref="TtmlDocument"/> against the specified IMSC profile.</summary>
    public static TtmlValidationResult Validate(TtmlDocument document, ImscProfile profile)
    {
        ArgumentNullException.ThrowIfNull(document);
        var issues = new List<TtmlValidationIssue>();

        string expectedUri = profile switch
        {
            ImscProfile.Imsc11Text => Imsc11TextProfileUri,
            ImscProfile.Imsc11Image => Imsc11ImageProfileUri,
            ImscProfile.Imsc12Text => Imsc12TextProfileUri,
            ImscProfile.Imsc12Image => Imsc12ImageProfileUri,
            _ => throw new ArgumentOutOfRangeException(nameof(profile), "Unknown IMSC profile."),
        };

        bool isImageProfile = profile is ImscProfile.Imsc11Image or ImscProfile.Imsc12Image;
        bool isImsc11 = profile is ImscProfile.Imsc11Text or ImscProfile.Imsc11Image;

        // Zero external font fetches — always fail closed on external font URLs or <font> elements.
        if (document.HasFontElement)
            issues.Add(new TtmlValidationIssue("IMSC_FONT_ELEMENT_FORBIDDEN", TtmlValidationSeverity.Error, "External <font> elements are prohibited; IMSC validation performs zero external font fetches."));

        for (int i = 0; i < document.ExternalFontReferences.Count; i++)
        {
            issues.Add(new TtmlValidationIssue(
                "IMSC_EXTERNAL_FONT_FORBIDDEN",
                TtmlValidationSeverity.Error,
                $"External font reference '{document.ExternalFontReferences[i]}' is forbidden and was not fetched."));
        }

        // Check declared profile URI if present.
        if (!string.IsNullOrEmpty(document.Profile) && !string.Equals(document.Profile, expectedUri, StringComparison.Ordinal))
        {
            issues.Add(new TtmlValidationIssue(
                "IMSC_PROFILE_MISMATCH",
                TtmlValidationSeverity.Error,
                $"Declared ttp:profile '{document.Profile}' does not match expected '{expectedUri}'."));
        }

        // IMSC 1.1/1.2 requires media timeBase.
        if (document.TimecodeContext.Timebase != TtmlTimebase.Media)
        {
            issues.Add(new TtmlValidationIssue(
                "IMSC_INVALID_TIMEBASE",
                TtmlValidationSeverity.Error,
                $"IMSC requires ttp:timeBase='media', found '{document.TimecodeContext.Timebase}'."));
        }

        if (string.IsNullOrWhiteSpace(document.Language))
        {
            issues.Add(new TtmlValidationIssue(
                "IMSC_MISSING_LANG",
                TtmlValidationSeverity.Warning,
                "IMSC recommends specifying xml:lang on the root <tt> element."));
        }

        // IMSC 1.1 forbids IMSC 1.2-only styling/parameter features.
        if (isImsc11 && document.UsesImsc12Features)
        {
            issues.Add(new TtmlValidationIssue(
                "IMSC11_UNSUPPORTED_FEATURE",
                TtmlValidationSeverity.Error,
                "Document uses IMSC 1.2-only features under an IMSC 1.1 validation profile."));
        }

        // Text vs Image profile separation.
        if (isImageProfile)
        {
            if (document.HasTextCueContent)
            {
                issues.Add(new TtmlValidationIssue(
                    "IMSC_IMAGE_TEXT_CONTENT",
                    TtmlValidationSeverity.Error,
                    "IMSC Image profile forbids text content inside <p> cue elements."));
            }
            if (!document.UsesSmpteImages && !document.HasBackgroundImage)
            {
                issues.Add(new TtmlValidationIssue(
                    "IMSC_IMAGE_MISSING_MEDIA",
                    TtmlValidationSeverity.Warning,
                    "IMSC Image profile document contains no <smpte:image> or smpte:backgroundImage references."));
            }
        }
        else
        {
            if (document.UsesSmpteImages || document.HasBackgroundImage)
            {
                issues.Add(new TtmlValidationIssue(
                    "IMSC_TEXT_IMAGE_FORBIDDEN",
                    TtmlValidationSeverity.Error,
                    "IMSC Text profile forbids <smpte:image> and smpte:backgroundImage content."));
            }
        }

        // Check cue timing order and unresolved refs.
        for (int i = 0; i < document.InvalidCueRanges.Count; i++)
        {
            issues.Add(new TtmlValidationIssue(
                "IMSC_INVALID_CUE_RANGE",
                TtmlValidationSeverity.Error,
                "Cue end time must be strictly greater than begin time.",
                document.InvalidCueRanges[i]));
        }

        for (int i = 0; i < document.UnresolvedReferences.Count; i++)
        {
            issues.Add(new TtmlValidationIssue(
                "IMSC_UNRESOLVED_REFERENCE",
                TtmlValidationSeverity.Error,
                $"Unresolved reference '{document.UnresolvedReferences[i]}'."));
        }

        return new TtmlValidationResult(expectedUri, issues);
    }
}
