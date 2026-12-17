using System.Text.Xml.Fuzzing.Targets;

namespace System.Text.Xml.Fuzzing;

/// <summary>
/// Public entry point dispatching framed fuzz inputs across all target modes.
/// Shared directly with <c>System.Text.Xml.FuzzRegressions</c> for deterministic regression replay.
/// </summary>
public static class FuzzTargetRunner
{
    public static readonly string[] AllTargets = ["reader", "pipe", "c14n", "xsw", "zstd", "soap", "json"];

    public static void Run(string target, ReadOnlySpan<byte> rawInput)
    {
        if (!FuzzInput.TryParse(rawInput, out FuzzInput input))
            return;

        switch (target.ToLowerInvariant())
        {
            case "reader":
                ReaderFuzzTarget.Run(input);
                break;
            case "pipe":
                PipeFuzzTarget.Run(input);
                break;
            case "c14n":
                C14nFuzzTarget.Run(input);
                break;
            case "xsw":
                XswFuzzTarget.Run(input);
                break;
            case "zstd":
                ZstdFuzzTarget.Run(input);
                break;
            case "soap":
                SoapFuzzTarget.Run(input);
                break;
            case "json":
                JsonFuzzTarget.Run(input);
                break;
            default:
                throw new ArgumentException($"Unknown fuzz target '{target}'. Expected one of: {string.Join(", ", AllTargets)}.", nameof(target));
        }
    }
}
