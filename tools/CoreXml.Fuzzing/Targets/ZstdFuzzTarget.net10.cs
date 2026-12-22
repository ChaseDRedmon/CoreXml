namespace CoreXml.Fuzzing.Targets;

internal static class ZstdFuzzTarget
{
    public static void Run(FuzzInput input)
    {
        // CoreXml.Compression targets net11.0 exclusively.
        _ = input;
    }
}
