using CoreXml.Fuzzing.Targets;

namespace CoreXml.Fuzzing;

/// <summary>
/// Public entry point dispatching framed fuzz inputs across all target modes.
/// Shared directly with <c>CoreXml.FuzzRegressions</c> for deterministic regression replay.
/// </summary>
public static class FuzzTargetRunner
{
    public static readonly string[] AllTargets =
    [
        "reader",
        "pipe",
        "c14n",
        "xsw",
        "zstd",
        "soap",
        "json",
        "serializer",
        "schema",
        "container",
        "encoding",
    ];

    public static void Run(string target, ReadOnlySpan<byte> rawInput)
    {
        if (!FuzzInput.TryParse(rawInput, out FuzzInput input))
            return;

        if (string.Equals(target, "reader", StringComparison.OrdinalIgnoreCase))
            ReaderFuzzTarget.Run(input);
        else if (string.Equals(target, "pipe", StringComparison.OrdinalIgnoreCase))
            PipeFuzzTarget.Run(input);
        else if (string.Equals(target, "c14n", StringComparison.OrdinalIgnoreCase))
            C14nFuzzTarget.Run(input);
        else if (string.Equals(target, "xsw", StringComparison.OrdinalIgnoreCase))
            XswFuzzTarget.Run(input);
        else if (string.Equals(target, "zstd", StringComparison.OrdinalIgnoreCase))
            ZstdFuzzTarget.Run(input);
        else if (string.Equals(target, "soap", StringComparison.OrdinalIgnoreCase))
            SoapFuzzTarget.Run(input);
        else if (string.Equals(target, "json", StringComparison.OrdinalIgnoreCase))
            JsonFuzzTarget.Run(input);
        else if (string.Equals(target, "serializer", StringComparison.OrdinalIgnoreCase))
            SerializerFuzzTarget.Run(input);
        else if (string.Equals(target, "schema", StringComparison.OrdinalIgnoreCase))
            SchemaValidationFuzzTarget.Run(input);
        else if (string.Equals(target, "container", StringComparison.OrdinalIgnoreCase))
            ContainerMtomFuzzTarget.Run(input);
        else if (string.Equals(target, "encoding", StringComparison.OrdinalIgnoreCase))
            EncodingTemporalFuzzTarget.Run(input);
        else
            throw new ArgumentException($"Unknown fuzz target '{target}'. Expected one of: {string.Join(", ", AllTargets)}.", nameof(target));
    }
}
