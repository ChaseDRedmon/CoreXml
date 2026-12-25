using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace CoreXml.Media.TimedText;

/// <summary>
/// Exact rational time value in seconds backed by <see cref="Int128"/> numerator and denominator.
/// Never uses IEEE-754 floating-point arithmetic.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct TtmlTimecode : IEquatable<TtmlTimecode>, IComparable<TtmlTimecode>
{
    /// <summary>Zero timecode (<c>0/1s</c>).</summary>
    public static TtmlTimecode Zero => new(0, 1, alreadyNormalized: true);

    /// <summary>Gets the reduced numerator in seconds.</summary>
    public Int128 Numerator { get; }

    /// <summary>Gets the strictly positive reduced denominator in seconds.</summary>
    public Int128 Denominator { get; }

    /// <summary>Gets whether this timecode is negative.</summary>
    public bool IsNegative => Numerator < 0;

    /// <summary>Gets whether this timecode equals zero.</summary>
    public bool IsZero => Numerator == 0;

    /// <summary>Initializes a default zero timecode.</summary>
    public TtmlTimecode()
    {
        Numerator = 0;
        Denominator = 1;
    }

    private TtmlTimecode(Int128 numerator, Int128 denominator, bool alreadyNormalized)
    {
        _ = alreadyNormalized;
        Numerator = numerator;
        Denominator = denominator == 0 ? 1 : denominator;
    }

    /// <summary>Creates a normalized exact rational timecode in seconds.</summary>
    public static TtmlTimecode FromRational(Int128 numerator, Int128 denominator)
    {
        if (denominator == 0)
            throw new TtmlFormatException("TTML_DIVIDE_BY_ZERO", "Timecode denominator cannot be zero.");
        if (numerator == 0)
            return Zero;
        checked
        {
            if (denominator < 0)
            {
                numerator = -numerator;
                denominator = -denominator;
            }
            Int128 g = Gcd(numerator, denominator);
            return new TtmlTimecode(numerator / g, denominator / g, alreadyNormalized: true);
        }
    }

    /// <summary>Creates a timecode representing an exact number of seconds.</summary>
    public static TtmlTimecode FromSeconds(long seconds) => new(seconds, 1, alreadyNormalized: true);

    /// <summary>Creates a timecode representing an exact number of milliseconds.</summary>
    public static TtmlTimecode FromMilliseconds(long milliseconds) => FromRational(milliseconds, 1000);

    /// <summary>Creates a timecode from an exact integer tick count and tick rate.</summary>
    public static TtmlTimecode FromTicks(long ticks, long tickRate)
    {
        if (tickRate <= 0)
            throw new TtmlFormatException("TTML_INVALID_TICK_RATE", "Tick rate must be positive.");
        return FromRational(ticks, tickRate);
    }

    /// <summary>Creates a timecode from a linear frame count in the supplied timing context.</summary>
    public static TtmlTimecode FromFrames(long frames, TtmlTimecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Validate();
        checked
        {
            Int128 fpsNum = context.EffectiveFrameRateNumerator;
            Int128 fpsDen = context.EffectiveFrameRateDenominator;
            return FromRational((Int128)frames * fpsDen, fpsNum);
        }
    }

    /// <summary>Parses a TTML offset-time or clock-time expression using exact rational arithmetic.</summary>
    public static TtmlTimecode Parse(ReadOnlySpan<char> value, TtmlTimecodeContext? context = null)
    {
        if (!TryParseCore(value, context ?? TtmlTimecodeContext.Default, out TtmlTimecode result, out string? code, out string? message))
            throw new TtmlFormatException(code!, message!);
        return result;
    }

    /// <summary>Attempts to parse a TTML offset-time or clock-time expression using exact rational arithmetic.</summary>
    public static bool TryParse(ReadOnlySpan<char> value, out TtmlTimecode timecode, TtmlTimecodeContext? context = null) =>
        TryParseCore(value, context ?? TtmlTimecodeContext.Default, out timecode, out _, out _);

    /// <summary>Converts this timecode to a linear frame index if it falls exactly on a frame boundary.</summary>
    public bool TryToExactFrameNumber(TtmlTimecodeContext context, out long frameNumber)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Validate();
        checked
        {
            Int128 scaledNum = Numerator * context.EffectiveFrameRateNumerator;
            Int128 scaledDen = Denominator * context.EffectiveFrameRateDenominator;
            Int128 q = scaledNum / scaledDen;
            Int128 r = scaledNum % scaledDen;
            if (r == 0 && q >= long.MinValue && q <= long.MaxValue)
            {
                frameNumber = (long)q;
                return true;
            }
            frameNumber = 0;
            return false;
        }
    }

    /// <summary>Converts this timecode to an exact integer frame count or throws when fractional.</summary>
    public long ToExactFrameNumber(TtmlTimecodeContext context)
    {
        if (!TryToExactFrameNumber(context, out long frameNumber))
            throw new TtmlFormatException("TTML_INEXACT_FRAME", $"Timecode '{this}' does not fall on an exact frame boundary for the supplied context.");
        return frameNumber;
    }

    /// <summary>Converts this timecode to an exact integer tick count for <paramref name="tickRate"/>.</summary>
    public bool TryToExactTicks(long tickRate, out long ticks)
    {
        if (tickRate <= 0)
            throw new TtmlFormatException("TTML_INVALID_TICK_RATE", "Tick rate must be positive.");
        checked
        {
            Int128 scaled = Numerator * tickRate;
            Int128 q = scaled / Denominator;
            Int128 r = scaled % Denominator;
            if (r == 0 && q >= long.MinValue && q <= long.MaxValue)
            {
                ticks = (long)q;
                return true;
            }
            ticks = 0;
            return false;
        }
    }

    /// <summary>Formats this timecode as a SMPTE clock time (<c>HH:MM:SS:FF</c> or <c>HH:MM:SS;FF</c> when requested).</summary>
    public string FormatClockTime(TtmlTimecodeContext context, bool useSemicolonForDrop = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Validate();
        if (IsNegative)
            throw new TtmlFormatException("TTML_NEGATIVE_CLOCK_TIME", "Negative timecodes cannot be formatted as SMPTE clock time.");

        try
        {
            checked
            {
                // Compute total frames and optional subframes via exact rational math.
                Int128 totalSubFramesNum = Numerator * context.EffectiveFrameRateNumerator * context.SubFrameRate;
                Int128 totalSubFramesDen = Denominator * context.EffectiveFrameRateDenominator;
                Int128 totalSubFrames = totalSubFramesNum / totalSubFramesDen;
                Int128 remainder = totalSubFramesNum % totalSubFramesDen;
                if (remainder != 0)
                    throw new TtmlFormatException("TTML_INEXACT_FRAME", $"Timecode '{this}' is not an exact frame or subframe boundary.");

                long frameIndex = (long)(totalSubFrames / context.SubFrameRate);
                long subFrame = (long)(totalSubFrames % context.SubFrameRate);

                long adjusted = ApplyDropOffsetInverse(frameIndex, context);
                long fps = context.FrameRate;
                long ff = adjusted % fps;
                long totalSeconds = adjusted / fps;
                long ss = totalSeconds % 60;
                long totalMinutes = totalSeconds / 60;
                long mm = totalMinutes % 60;
                long hh = totalMinutes / 60;

                char sep = useSemicolonForDrop && context.DropMode != TtmlDropMode.NonDrop ? ';' : ':';
                if (subFrame > 0)
                    return string.Create(CultureInfo.InvariantCulture, $"{hh:D2}:{mm:D2}:{ss:D2}{sep}{ff:D2}.{subFrame}");
                return string.Create(CultureInfo.InvariantCulture, $"{hh:D2}:{mm:D2}:{ss:D2}{sep}{ff:D2}");
            }
        }
        catch (OverflowException ex)
        {
            throw new TtmlFormatException("TTML_TIMECODE_OVERFLOW", "Timecode overflows SMPTE clock-time formatting bounds.", ex);
        }
    }

    /// <summary>Formats this timecode as an exact TTML tick offset (<c>{ticks}t</c>).</summary>
    public string FormatTicks(long tickRate)
    {
        if (!TryToExactTicks(tickRate, out long ticks))
            throw new TtmlFormatException("TTML_INEXACT_TICK", string.Create(CultureInfo.InvariantCulture, $"Timecode '{this}' does not align to tickRate {tickRate}."));
        return string.Create(CultureInfo.InvariantCulture, $"{ticks}t");
    }

    /// <summary>Formats this timecode as a decimal second offset string up to <paramref name="maxFractionDigits"/> fractional digits.</summary>
    public string FormatOffsetSeconds(int maxFractionDigits = 9)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxFractionDigits);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxFractionDigits, 28);

        if (Numerator == 0)
            return "0s";

        var sb = new StringBuilder(24);
        UInt128 num = AbsToUInt128(Numerator);
        UInt128 den = AbsToUInt128(Denominator == 0 ? 1 : Denominator);
        if (Numerator < 0)
            sb.Append('-');

        UInt128 whole = num / den;
        UInt128 rem = num % den;
        sb.Append(whole.ToString(CultureInfo.InvariantCulture));
        if (rem != 0 && maxFractionDigits > 0)
        {
            sb.Append('.');
            int start = sb.Length;
            for (int i = 0; i < maxFractionDigits && rem != 0; i++)
            {
                rem *= 10;
                UInt128 digit = rem / den;
                rem %= den;
                sb.Append((char)('0' + (int)digit));
            }
            while (sb.Length > start && sb[^1] == '0')
                sb.Length--;
            if (sb.Length == start)
                sb.Length--;
        }

        sb.Append('s');
        return sb.ToString();
    }

    /// <summary>Adds two rational timecodes exactly.</summary>
    public static TtmlTimecode operator +(TtmlTimecode left, TtmlTimecode right)
    {
        checked
        {
            Int128 ld = left.Denominator == 0 ? 1 : left.Denominator;
            Int128 rd = right.Denominator == 0 ? 1 : right.Denominator;
            Int128 g = Gcd(ld, rd);
            Int128 num = left.Numerator * (rd / g) + right.Numerator * (ld / g);
            Int128 den = (ld / g) * rd;
            return FromRational(num, den);
        }
    }

    /// <summary>Subtracts two rational timecodes exactly.</summary>
    public static TtmlTimecode operator -(TtmlTimecode left, TtmlTimecode right) => left + (-right);

    /// <summary>Negates a timecode.</summary>
    public static TtmlTimecode operator -(TtmlTimecode value) =>
        new(checked(-value.Numerator), value.Denominator == 0 ? 1 : value.Denominator, alreadyNormalized: true);

    /// <summary>Multiplies a timecode by an exact integer scalar.</summary>
    public static TtmlTimecode operator *(TtmlTimecode left, long right)
    {
        checked
        {
            return FromRational(left.Numerator * right, left.Denominator == 0 ? 1 : left.Denominator);
        }
    }

    /// <summary>Divides a timecode by an exact non-zero integer scalar.</summary>
    public static TtmlTimecode operator /(TtmlTimecode left, long right)
    {
        checked
        {
            if (right == 0)
                throw new DivideByZeroException("Cannot divide timecode by zero.");
            return FromRational(left.Numerator, (left.Denominator == 0 ? 1 : left.Denominator) * right);
        }
    }

    /// <inheritdoc/>
    public int CompareTo(TtmlTimecode other)
    {
        Int128 ld = Denominator == 0 ? 1 : Denominator;
        Int128 rd = other.Denominator == 0 ? 1 : other.Denominator;
        int signL = Numerator.CompareTo(0);
        int signR = other.Numerator.CompareTo(0);
        if (signL != signR)
            return signL.CompareTo(signR);
        if (signL == 0)
            return 0;

        int mag = ComparePositiveRationals(AbsToUInt128(Numerator), AbsToUInt128(ld), AbsToUInt128(other.Numerator), AbsToUInt128(rd));
        return signL > 0 ? mag : -mag;
    }

    private static UInt128 AbsToUInt128(Int128 v) =>
        v < 0 ? unchecked((UInt128)(-(v + 1)) + 1) : (UInt128)v;

    private static int ComparePositiveRationals(UInt128 a, UInt128 b, UInt128 c, UInt128 d)
    {
        while (true)
        {
            UInt128 q1 = a / b;
            UInt128 q2 = c / d;
            if (q1 != q2)
                return q1.CompareTo(q2);
            UInt128 r1 = a % b;
            UInt128 r2 = c % d;
            if (r1 == 0 && r2 == 0)
                return 0;
            if (r1 == 0)
                return -1;
            if (r2 == 0)
                return 1;
            (a, b, c, d) = (d, r2, b, r1);
        }
    }

    /// <inheritdoc/>
    public bool Equals(TtmlTimecode other)
    {
        Int128 ld = Denominator == 0 ? 1 : Denominator;
        Int128 rd = other.Denominator == 0 ? 1 : other.Denominator;
        return Numerator == other.Numerator && ld == rd;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is TtmlTimecode other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Numerator, Denominator == 0 ? (Int128)1 : Denominator);

    /// <inheritdoc/>
    public override string ToString()
    {
        Int128 den = Denominator == 0 ? 1 : Denominator;
        return den == 1
            ? string.Create(CultureInfo.InvariantCulture, $"{Numerator}s")
            : string.Create(CultureInfo.InvariantCulture, $"{Numerator}/{den}s");
    }

    /// <summary>Equality operator.</summary>
    public static bool operator ==(TtmlTimecode left, TtmlTimecode right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(TtmlTimecode left, TtmlTimecode right) => !left.Equals(right);

    /// <summary>Less-than operator.</summary>
    public static bool operator <(TtmlTimecode left, TtmlTimecode right) => left.CompareTo(right) < 0;

    /// <summary>Less-than-or-equal operator.</summary>
    public static bool operator <=(TtmlTimecode left, TtmlTimecode right) => left.CompareTo(right) <= 0;

    /// <summary>Greater-than operator.</summary>
    public static bool operator >(TtmlTimecode left, TtmlTimecode right) => left.CompareTo(right) > 0;

    /// <summary>Greater-than-or-equal operator.</summary>
    public static bool operator >=(TtmlTimecode left, TtmlTimecode right) => left.CompareTo(right) >= 0;

    internal static Int128 Gcd(Int128 a, Int128 b)
    {
        UInt128 ua = AbsToUInt128(a);
        UInt128 ub = AbsToUInt128(b);
        while (ub != 0)
        {
            UInt128 t = ua % ub;
            ua = ub;
            ub = t;
        }
        return ua == 0 ? 1 : checked((Int128)ua);
    }

    private static bool TryParseCore(
        ReadOnlySpan<char> value,
        TtmlTimecodeContext context,
        out TtmlTimecode result,
        out string? errorCode,
        out string? errorMessage)
    {
        result = Zero;
        errorCode = null;
        errorMessage = null;

        try
        {
            context.Validate();
        }
        catch (TtmlFormatException ex)
        {
            errorCode = ex.ErrorCode;
            errorMessage = ex.Message;
            return false;
        }

        ReadOnlySpan<char> span = value.Trim();
        if (span.IsEmpty)
        {
            errorCode = "TTML_EMPTY_TIMECODE";
            errorMessage = "TTML time expression cannot be empty.";
            return false;
        }

        try
        {
            // Offset-time expression ending in metric: h, m, s, ms, f, t
            if (span.EndsWith("ms", StringComparison.Ordinal))
                return TryParseOffset(span[..^2], 1, 1000, context, isFrames: false, isTicks: false, out result, out errorCode, out errorMessage);

            char last = span[^1];
            if (last is 'h' or 'm' or 's' or 'f' or 't')
            {
                return last switch
                {
                    'h' => TryParseOffset(span[..^1], 3600, 1, context, false, false, out result, out errorCode, out errorMessage),
                    'm' => TryParseOffset(span[..^1], 60, 1, context, false, false, out result, out errorCode, out errorMessage),
                    's' => TryParseOffset(span[..^1], 1, 1, context, false, false, out result, out errorCode, out errorMessage),
                    'f' => TryParseOffset(span[..^1], 1, 1, context, true, false, out result, out errorCode, out errorMessage),
                    't' => TryParseOffset(span[..^1], 1, 1, context, false, true, out result, out errorCode, out errorMessage),
                    _ => false,
                };
            }

            // Clock-time expression: HH:MM:SS[.frac] or HH:MM:SS[:;]FF[.SF]
            return TryParseClockTime(span, context, out result, out errorCode, out errorMessage);
        }
        catch (OverflowException)
        {
            result = Zero;
            errorCode = "TTML_TIMECODE_OVERFLOW";
            errorMessage = $"TTML time expression '{span.ToString()}' overflows exact rational bounds.";
            return false;
        }
    }

    private static bool TryParseOffset(
        ReadOnlySpan<char> numberSpan,
        Int128 scaleNum,
        Int128 scaleDen,
        TtmlTimecodeContext context,
        bool isFrames,
        bool isTicks,
        out TtmlTimecode result,
        out string? errorCode,
        out string? errorMessage)
    {
        result = Zero;
        errorCode = null;
        errorMessage = null;

        if (!TryParseExactDecimal(numberSpan, out Int128 num, out Int128 den))
        {
            errorCode = "TTML_INVALID_OFFSET_TIME";
            errorMessage = $"Invalid TTML offset time expression '{numberSpan.ToString()}'.";
            return false;
        }

        checked
        {
            if (isFrames)
            {
                scaleNum = context.EffectiveFrameRateDenominator;
                scaleDen = context.EffectiveFrameRateNumerator;
            }
            else if (isTicks)
            {
                scaleNum = 1;
                scaleDen = context.TickRate;
            }

            result = FromRational(num * scaleNum, den * scaleDen);
            return true;
        }
    }

    private static bool TryParseClockTime(
        ReadOnlySpan<char> span,
        TtmlTimecodeContext context,
        out TtmlTimecode result,
        out string? errorCode,
        out string? errorMessage)
    {
        result = Zero;
        errorCode = null;
        errorMessage = null;

        int colonIdx = span.IndexOf(':');
        if (colonIdx < 2 || !TryParseNonNegativeLong(span[..colonIdx], out long hh) ||
            (context.Timebase == TtmlTimebase.Clock && hh >= 24))
        {
            errorCode = "TTML_INVALID_CLOCK_TIME";
            errorMessage = $"Invalid TTML clock time expression '{span.ToString()}'.";
            return false;
        }

        ReadOnlySpan<char> rest = span[(colonIdx + 1)..];
        if (rest.Length < 5 || rest[2] != ':' || !TryParseTwoDigits(rest[..2], out long mm) || mm >= 60)
        {
            errorCode = "TTML_INVALID_CLOCK_TIME";
            errorMessage = "Invalid minutes component in TTML clock time.";
            return false;
        }

        rest = rest[3..];
        if (rest.Length < 2 || !TryParseTwoDigits(rest[..2], out long ss) || ss >= 60)
        {
            errorCode = "TTML_INVALID_CLOCK_TIME";
            errorMessage = "Invalid seconds component in TTML clock time.";
            return false;
        }

        ReadOnlySpan<char> tail = rest[2..];
        Int128 baseSeconds;
        checked
        {
            baseSeconds = (Int128)hh * 3600 + (Int128)mm * 60 + ss;
        }

        if (tail.IsEmpty)
        {
            result = FromRational(baseSeconds, 1);
            return true;
        }

        if (tail[0] == '.')
        {
            if (tail.Length == 1 || !TryParseDigitsAsFraction(tail[1..], out Int128 fracNum, out Int128 fracDen))
            {
                errorCode = "TTML_INVALID_CLOCK_TIME";
                errorMessage = "Invalid fractional seconds component in TTML clock time.";
                return false;
            }
            checked
            {
                result = FromRational(baseSeconds * fracDen + fracNum, fracDen);
            }
            return true;
        }

        if (tail[0] is ':' or ';')
        {
            if (tail[0] == ';' && context.DropMode == TtmlDropMode.NonDrop)
            {
                errorCode = "TTML_DROP_DELIMITER_MISMATCH";
                errorMessage = "Semicolon drop-frame delimiter is not valid in NonDrop mode.";
                return false;
            }

            ReadOnlySpan<char> frameTail = tail[1..];
            int dotIdx = frameTail.IndexOf('.');
            ReadOnlySpan<char> framePart = dotIdx >= 0 ? frameTail[..dotIdx] : frameTail;
            ReadOnlySpan<char> subFramePart = dotIdx >= 0 ? frameTail[(dotIdx + 1)..] : default;

            if (framePart.Length < 2 || !TryParseNonNegativeLong(framePart, out long ff) || ff >= context.FrameRate)
            {
                errorCode = "TTML_INVALID_FRAME_COMPONENT";
                errorMessage = string.Create(CultureInfo.InvariantCulture, $"Frame component must be in [0, {context.FrameRate - 1}].");
                return false;
            }

            long subFrame = 0;
            if (dotIdx >= 0)
            {
                if (subFramePart.IsEmpty || !TryParseNonNegativeLong(subFramePart, out subFrame) || subFrame >= context.SubFrameRate)
                {
                    errorCode = "TTML_INVALID_SUBFRAME_COMPONENT";
                    errorMessage = string.Create(CultureInfo.InvariantCulture, $"Sub-frame component must be in [0, {context.SubFrameRate - 1}].");
                    return false;
                }
            }

            if (!TryComputeDroppedFrameIndex(hh, mm, ss, ff, context, out long linearFrame, out errorCode, out errorMessage))
                return false;

            checked
            {
                Int128 totalSubFrames = (Int128)linearFrame * context.SubFrameRate + subFrame;
                Int128 num = totalSubFrames * context.EffectiveFrameRateDenominator;
                Int128 den = context.EffectiveFrameRateNumerator * context.SubFrameRate;
                result = FromRational(num, den);
                return true;
            }
        }

        errorCode = "TTML_INVALID_CLOCK_TIME";
        errorMessage = $"Unexpected suffix in TTML clock time '{span.ToString()}'.";
        return false;
    }

    private static bool TryComputeDroppedFrameIndex(
        long hh,
        long mm,
        long ss,
        long ff,
        TtmlTimecodeContext context,
        out long linearFrame,
        out string? errorCode,
        out string? errorMessage)
    {
        linearFrame = 0;
        errorCode = null;
        errorMessage = null;

        checked
        {
            long nominal = context.FrameRate;
            long totalMinutes = hh * 60 + mm;
            long rawFrames = (totalMinutes * 60 + ss) * nominal + ff;

            if (context.DropMode == TtmlDropMode.NonDrop)
            {
                linearFrame = rawFrames;
                return true;
            }

            if (context.DropMode == TtmlDropMode.DropNtsc)
            {
                long dropPerMin = nominal / 15; // 2 for 30fps, 4 for 60fps
                if (ss == 0 && (mm % 10 != 0) && ff < dropPerMin)
                {
                    errorCode = "TTML_DROPPED_TIMECODE";
                    errorMessage = string.Create(CultureInfo.InvariantCulture, $"Timecode {hh:D2}:{mm:D2}:{ss:D2}:{ff:D2} is dropped under dropNTSC.");
                    return false;
                }
                long dropped = dropPerMin * (totalMinutes - totalMinutes / 10);
                linearFrame = rawFrames - dropped;
                return true;
            }

            if (context.DropMode == TtmlDropMode.DropPal)
            {
                // W3C TTML: drop frames 00..03 at second 00 of even minutes except 00, 20, 40.
                int minMod20 = (int)(mm % 20);
                if (ss == 0 && minMod20 != 0 && (minMod20 % 2 == 0) && ff < 4)
                {
                    errorCode = "TTML_DROPPED_TIMECODE";
                    errorMessage = string.Create(CultureInfo.InvariantCulture, $"Timecode {hh:D2}:{mm:D2}:{ss:D2}:{ff:D2} is dropped under dropPAL.");
                    return false;
                }
                long dropEvents = (totalMinutes / 20) * 9 + (totalMinutes % 20) / 2;
                linearFrame = rawFrames - 4 * dropEvents;
                return true;
            }

            errorCode = "TTML_INVALID_DROP_MODE";
            errorMessage = "Unsupported drop mode.";
            return false;
        }
    }

    private static long ApplyDropOffsetInverse(long frameIndex, TtmlTimecodeContext context)
    {
        if (context.DropMode == TtmlDropMode.NonDrop)
            return frameIndex;

        long fps = context.FrameRate;
        checked
        {
            if (context.DropMode == TtmlDropMode.DropNtsc)
            {
                long dropPerMin = fps / 15;
                long framesPer10Min = 10 * 60 * fps - 9 * dropPerMin;
                long framesPerMin = 60 * fps - dropPerMin;
                long d = frameIndex / framesPer10Min;
                long r = frameIndex % framesPer10Min;
                if (r < dropPerMin)
                    return frameIndex + 9 * dropPerMin * d;
                return frameIndex + 9 * dropPerMin * d + dropPerMin * ((r - dropPerMin) / framesPerMin);
            }

            if (context.DropMode == TtmlDropMode.DropPal)
            {
                long framesPer20Min = 20 * 60 * fps - 9 * 4;
                long framesPer2Min = 2 * 60 * fps - 4;
                long first2Min = 2 * 60 * fps;
                long d = frameIndex / framesPer20Min;
                long r = frameIndex % framesPer20Min;
                long baseDrop = d * 36;
                if (r < first2Min)
                    return frameIndex + baseDrop;
                return frameIndex + baseDrop + 4 * (1 + (r - first2Min) / framesPer2Min);
            }
        }

        return frameIndex;
    }

    private static bool TryParseExactDecimal(ReadOnlySpan<char> span, out Int128 num, out Int128 den)
    {
        num = 0;
        den = 1;
        if (span.IsEmpty)
            return false;

        bool sawIntDigit = false;
        bool sawFracDigit = false;
        bool sawDot = false;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (c == '.')
            {
                if (sawDot || !sawIntDigit)
                    return false;
                sawDot = true;
                continue;
            }
            if ((uint)(c - '0') > 9)
                return false;
            if (sawDot)
                sawFracDigit = true;
            else
                sawIntDigit = true;
            checked
            {
                num = num * 10 + (c - '0');
                if (sawDot)
                    den *= 10;
            }
        }

        return sawIntDigit && (!sawDot || sawFracDigit);
    }

    private static bool TryParseDigitsAsFraction(ReadOnlySpan<char> span, out Int128 num, out Int128 den)
    {
        num = 0;
        den = 1;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if ((uint)(c - '0') > 9)
                return false;
            checked
            {
                num = num * 10 + (c - '0');
                den *= 10;
            }
        }
        return true;
    }

    private static bool TryParseTwoDigits(ReadOnlySpan<char> span, out long value)
    {
        value = 0;
        if (span.Length != 2)
            return false;
        int d0 = span[0] - '0';
        int d1 = span[1] - '0';
        if ((uint)d0 > 9 || (uint)d1 > 9)
            return false;
        value = d0 * 10 + d1;
        return true;
    }

    private static bool TryParseNonNegativeLong(ReadOnlySpan<char> span, out long value)
    {
        value = 0;
        if (span.IsEmpty)
            return false;
        for (int i = 0; i < span.Length; i++)
        {
            int d = span[i] - '0';
            if ((uint)d > 9)
                return false;
            checked
            {
                value = value * 10 + d;
            }
        }
        return true;
    }
}
