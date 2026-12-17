namespace System.Text.Xml.Fuzzing.Targets;

internal static class ZstdFuzzTarget
{
    public static void Run(FuzzInput input)
    {
        // System.Text.Xml.Compression targets net11.0 exclusively.
        _ = input;
    }
}
