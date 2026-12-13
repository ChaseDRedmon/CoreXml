namespace System.Text.Xml.IntegrationBenchmarks;

// Leave the default integration benchmark and its historical CSV on .NET 10.
internal static class ZstdDirectorySuite
{
    internal static bool Enabled => false;

    internal static Task<int> RunChildAsync(string[] args) => throw new NotSupportedException();

    internal static Task<int> RunAsync(bool verify, string? csvPath, string revision) => throw new NotSupportedException();
}
