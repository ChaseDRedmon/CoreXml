using System.Globalization;

namespace P4Performance;

// The current fixture families process exactly one complete document per invocation.
// Do not guess a byte count from the benchmark name, payload shape or another child.
internal static class BdnThroughput
{
    internal sealed record Rate(int DocumentUnits, string Unit, double DocumentsPerSecond, double? MebibytesPerSecond);
    internal sealed record Observation(double? MeanNanoseconds, string? Preflight, Rate? Rate);

    internal static Observation Observe(string method, double? mean, int operationsPerInvoke,
        IEnumerable<(bool Completed, IEnumerable<string>? Output)> children)
    {
        if (mean is double value && (!double.IsFinite(value) || value <= 0)) mean = null;
        string? preflight = Preflight(children.Select(child => child.Completed ? child.Output : null));
        return new Observation(mean, preflight, Calculate(method, preflight, mean ?? double.NaN, operationsPerInvoke));
    }

    internal static string? Preflight(IEnumerable<IEnumerable<string>?> childOutputs)
    {
        string? expected = null;
        foreach (var output in childOutputs)
        {
            var receipts = output?.Where(line => line.StartsWith("BDN-", StringComparison.Ordinal) &&
                line.Split(' ', 2)[0].EndsWith("-PREFLIGHT", StringComparison.Ordinal)).ToArray();
            if (receipts is not { Length: 1 } || (expected is not null && !string.Equals(expected, receipts[0], StringComparison.Ordinal))) return null;
            expected = receipts[0];
        }
        return expected;
    }

    internal static Rate? Calculate(string method, string? preflight, double meanNanoseconds, int operationsPerInvoke)
    {
        if (preflight is null || operationsPerInvoke != 1 || !double.IsFinite(meanNanoseconds) || meanNanoseconds <= 0)
            return null;
        string[] fields = preflight.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length == 0) return null;
        bool text = string.Equals(fields[0], "BDN-STRING-PREFLIGHT", StringComparison.Ordinal);
        if (!text && fields[0] is not ("BDN-PREFLIGHT" or "BDN-STREAM-PREFLIGHT" or "BDN-ASYNC-PREFLIGHT" or
            "BDN-SUSPENDED-PREFLIGHT" or "BDN-TOKEN-PREFLIGHT" or "BDN-DICTIONARY-PREFLIGHT" or "BDN-NULLABLE-ATTRIBUTE-PREFLIGHT"))
            return null;

        // All owned reads, including NativeRead, consume the library's independent
        // input literal. Only the native owned write can use a different lexical size.
        string key = text ? "chars=" : string.Equals(fields[0], "BDN-PREFLIGHT", StringComparison.Ordinal) && string.Equals(method, "NativeWrite", StringComparison.Ordinal) ? "nativeBytes=" : "bytes=";
        var lengths = fields.Where(field => field.StartsWith(key, StringComparison.Ordinal)).ToArray();
        if (lengths.Length != 1 || !int.TryParse(lengths[0].AsSpan(key.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int units) || units <= 0)
            return null;
        double docs = 1_000_000_000.0 / meanNanoseconds;
        double? mib = text ? null : docs * units / (1024.0 * 1024.0);
        if (!double.IsFinite(docs) || (mib.HasValue && !double.IsFinite(mib.Value))) return null;
        return new Rate(units, text ? "utf16-code-units" : "utf8-bytes", docs, mib);
    }
}
