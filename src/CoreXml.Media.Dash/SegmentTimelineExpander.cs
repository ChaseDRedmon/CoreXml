using System.Globalization;

namespace CoreXml.Media.Dash;

/// <summary>
/// Bounded expander for DASH <c>&lt;SegmentTimeline&gt;</c> entries that prevents DoS via
/// negative (<c>r &lt; -1</c>), unbounded (<c>r == -1</c>), or excessive repeat counts.
/// </summary>
public static class SegmentTimelineExpander
{
    /// <summary>Expands a <see cref="DashSegmentTemplate"/>'s timeline entries with strict repeat and total-segment caps.</summary>
    public static IReadOnlyList<DashExpandedSegment> Expand(
        DashSegmentTemplate template,
        DashDuration? periodDuration = null,
        DashLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        return Expand(template.SegmentTimeline, template.Timescale, template.StartNumber, periodDuration, limits);
    }

    /// <summary>Expands raw <see cref="DashSegmentTimelineEntry"/> records with strict repeat and total-segment caps.</summary>
    public static IReadOnlyList<DashExpandedSegment> Expand(
        IList<DashSegmentTimelineEntry> entries,
        long timescale = 1,
        long startNumber = 1,
        DashDuration? periodDuration = null,
        DashLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        DashLimits opts = limits ?? DashLimits.Default;
        DashMpdReader.ValidateLimits(opts);

        if (timescale <= 0)
            throw new DashException("DASH_INVALID_TIMESCALE", "SegmentTemplate timescale must be positive.");
        if (entries.Count > opts.MaxSegmentTimelineEntries)
            throw new DashException("DASH_LIMIT_TIMELINE_ENTRIES", string.Create(CultureInfo.InvariantCulture, $"SegmentTimeline entry count ({entries.Count}) exceeds MaxSegmentTimelineEntries ({opts.MaxSegmentTimelineEntries})."));

        try
        {
            Int128? periodEndTicks = null;
            if (periodDuration is { } pd)
            {
                if (pd.IsNegative)
                    throw new DashException("DASH_INVALID_PERIOD_DURATION", "Period duration cannot be negative.");
                checked
                {
                    periodEndTicks = (pd.SecondsNumerator * timescale) / pd.SecondsDenominator;
                }
            }

            var result = new List<DashExpandedSegment>(Math.Min(entries.Count, opts.MaxExpandedSegments));
            long currentTime = 0;
            long segNumber = startNumber;

            for (int i = 0; i < entries.Count; i++)
            {
                DashSegmentTimelineEntry entry = entries[i];
                if (entry.Duration <= 0)
                    throw new DashException("DASH_INVALID_SEGMENT_DURATION", string.Create(CultureInfo.InvariantCulture, $"SegmentTimeline <S> duration must be positive, found {entry.Duration}."));

                if (entry.StartTime is { } explicitT)
                    currentTime = explicitT;

                long repeats;
                if (entry.RepeatCount < -1)
                {
                    throw new DashException("DASH_NEGATIVE_REPEAT_REJECTED", string.Create(CultureInfo.InvariantCulture, $"Invalid negative repeat count r={entry.RepeatCount}. Only r >= -1 is allowed."));
                }
                if (entry.RepeatCount == -1)
                {
                    // r="-1" repeats until the next <S @t="..."> or end of Period; strictly bounded.
                    Int128 targetEndTicks;
                    if (i + 1 < entries.Count && entries[i + 1].StartTime is { } nextT)
                    {
                        targetEndTicks = nextT;
                    }
                    else if (periodEndTicks is { } pEnd)
                    {
                        targetEndTicks = pEnd;
                    }
                    else
                    {
                        throw new DashException("DASH_UNBOUNDED_NEGATIVE_REPEAT", "Repeat count r=-1 requires a following explicit @t or a bounded Period duration.");
                    }

                    if (targetEndTicks <= currentTime)
                        throw new DashException("DASH_INVALID_NEGATIVE_REPEAT_RANGE", "Repeat count r=-1 target end time must exceed the current segment time.");

                    checked
                    {
                        Int128 spanTicks = targetEndTicks - currentTime;
                        Int128 segmentCount = ((spanTicks - 1) / entry.Duration) + 1;
                        if (segmentCount - 1 > opts.MaxRepeatCountPerEntry)
                            throw new DashException("DASH_LIMIT_REPEAT_COUNT", string.Create(CultureInfo.InvariantCulture, $"Expanded r=-1 repeat count ({segmentCount - 1}) exceeds MaxRepeatCountPerEntry ({opts.MaxRepeatCountPerEntry})."));

                        repeats = (long)(segmentCount - 1);
                    }
                }
                else
                {
                    if (entry.RepeatCount > opts.MaxRepeatCountPerEntry)
                        throw new DashException("DASH_LIMIT_REPEAT_COUNT", string.Create(CultureInfo.InvariantCulture, $"SegmentTimeline repeat count r={entry.RepeatCount} exceeds MaxRepeatCountPerEntry ({opts.MaxRepeatCountPerEntry})."));
                    repeats = entry.RepeatCount;
                }

                long totalForEntry = checked(repeats + 1);
                if (result.Count > opts.MaxExpandedSegments - totalForEntry)
                    throw new DashException("DASH_LIMIT_EXPANDED_SEGMENTS", string.Create(CultureInfo.InvariantCulture, $"Expanded segment count exceeds MaxExpandedSegments ({opts.MaxExpandedSegments})."));

                for (long r = 0; r < totalForEntry; r++)
                {
                    result.Add(new DashExpandedSegment(segNumber, currentTime, entry.Duration, timescale));
                    checked
                    {
                        currentTime += entry.Duration;
                        segNumber++;
                    }
                }
            }

            return result;
        }
        catch (OverflowException ex)
        {
            throw new DashException("DASH_TIMELINE_OVERFLOW", "SegmentTimeline calculation overflowed.", ex);
        }
    }
}
