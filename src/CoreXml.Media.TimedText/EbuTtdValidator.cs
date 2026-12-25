using System.Globalization;

namespace CoreXml.Media.TimedText;

/// <summary>Offline EBU-TT-D subtitle profile validator.</summary>
public static class EbuTtdValidator
{
    /// <summary>Profile identifier returned in <see cref="TtmlValidationResult.Profile"/>.</summary>
    public const string ProfileName = "urn:ebu:tt:distribution:2018-04";

    /// <summary>Parses and validates UTF-8 TTML bytes against the EBU-TT-D subset rules.</summary>
    public static TtmlValidationResult Validate(ReadOnlySpan<byte> utf8Xml, TtmlOptions? options = null)
    {
        TtmlDocument document = TtmlDocument.Parse(utf8Xml, options);
        return Validate(document);
    }

    /// <summary>Validates an already parsed <see cref="TtmlDocument"/> against EBU-TT-D subset rules.</summary>
    public static TtmlValidationResult Validate(TtmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var issues = new List<TtmlValidationIssue>();

        if (!document.HasExplicitTimebase || document.TimecodeContext.Timebase != TtmlTimebase.Media)
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_TIMEBASE_MEDIA_REQUIRED",
                TtmlValidationSeverity.Error,
                "EBU-TT-D requires an explicit ttp:timeBase='media' attribute on <tt>."));
        }

        if (string.IsNullOrWhiteSpace(document.Language))
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_LANG_REQUIRED",
                TtmlValidationSeverity.Error,
                "EBU-TT-D requires xml:lang on the root <tt> element."));
        }

        if (document.HasExplicitDropMode)
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_DROPMODE_FORBIDDEN",
                TtmlValidationSeverity.Error,
                "EBU-TT-D forbids ttp:dropMode under media timeBase."));
        }

        if (document.HasExplicitTickRate)
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_TICKRATE_FORBIDDEN",
                TtmlValidationSeverity.Error,
                "EBU-TT-D forbids ttp:tickRate."));
        }

        if (document.UsesSmpteImages || document.HasBackgroundImage)
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_SMPTE_IMAGE_FORBIDDEN",
                TtmlValidationSeverity.Error,
                "EBU-TT-D forbids <smpte:image> and smpte:backgroundImage content."));
        }

        if (document.HasFontElement || document.ExternalFontReferences.Count > 0)
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_EXTERNAL_FONT_FORBIDDEN",
                TtmlValidationSeverity.Error,
                "EBU-TT-D forbids external font references and <font> elements."));
        }

        if (!string.IsNullOrEmpty(document.CellResolution) && !IsValidCellResolution(document.CellResolution))
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_INVALID_CELL_RESOLUTION",
                TtmlValidationSeverity.Error,
                $"Invalid ttp:cellResolution '{document.CellResolution}'. Expected two positive integers separated by a space."));
        }

        if (document.MaxDivDepth > 1)
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_NESTED_DIV_FORBIDDEN",
                TtmlValidationSeverity.Error,
                "EBU-TT-D forbids nested <div> elements."));
        }

        for (int i = 0; i < document.MissingCueTimingLocations.Count; i++)
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_CUE_TIMING_REQUIRED",
                TtmlValidationSeverity.Error,
                "EBU-TT-D requires explicit begin and end attributes on every <p> element.",
                document.MissingCueTimingLocations[i]));
        }

        for (int i = 0; i < document.CuesMissingExplicitEnd.Count; i++)
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_CUE_TIMING_REQUIRED",
                TtmlValidationSeverity.Error,
                "EBU-TT-D requires an explicit end attribute on every <p> element.",
                document.CuesMissingExplicitEnd[i]));
        }

        for (int i = 0; i < document.CuesWithDur.Count; i++)
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_CUE_DUR_FORBIDDEN",
                TtmlValidationSeverity.Error,
                "EBU-TT-D forbids the dur attribute on <p> elements; specify begin and end instead.",
                document.CuesWithDur[i]));
        }

        for (int i = 0; i < document.InvalidCueRanges.Count; i++)
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_INVALID_CUE_RANGE",
                TtmlValidationSeverity.Error,
                "EBU-TT-D cue end time must be strictly greater than begin time.",
                document.InvalidCueRanges[i]));
        }

        for (int i = 0; i < document.UnresolvedReferences.Count; i++)
        {
            issues.Add(new TtmlValidationIssue(
                "EBUTTD_UNRESOLVED_REFERENCE",
                TtmlValidationSeverity.Error,
                $"Unresolved reference '{document.UnresolvedReferences[i]}'."));
        }

        return new TtmlValidationResult(ProfileName, issues);
    }

    private static bool IsValidCellResolution(string value)
    {
        string[] parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 &&
               int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int cols) && cols > 0 &&
               int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int rows) && rows > 0;
    }
}
