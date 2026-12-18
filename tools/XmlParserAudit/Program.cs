using System.Text.Json;
using XmlParserAudit;

bool inventoryMode = args.Length > 0 && string.Equals(args[0], "--api-inventory", StringComparison.Ordinal);
if (inventoryMode ? args.Length != 3 : args.Length is < 3 or > 4 || (args.Length == 4 && !string.Equals(args[3], "--fetch", StringComparison.Ordinal)))
{
    Console.Error.WriteLine("Usage: XmlParserAudit <source-directory> <net10-reference-directory> <report.json> [--fetch]");
    Console.Error.WriteLine("   or: XmlParserAudit --api-inventory <net10-reference-directory> <fresh-report.json>");
    return 2;
}
try
{
    if (inventoryMode)
    {
        var inventory = ApiInventory.Write(args[1], args[2]);
        Console.WriteLine(JsonSerializer.Serialize(new { inventory.Surface.AssemblyIdentity, ApiCount = inventory.Surface.Entries.Length, ForwardedTypeCount = inventory.Surface.ForwardedTypes.Length }));
        Console.WriteLine($"Report: {Path.GetFullPath(args[2])}");
        return 0;
    }
    string reportPath = Path.GetFullPath(args[2]);
    foreach (string input in args.Take(2))
        if (Auditor.IsWithin(input, reportPath))
            throw new ArgumentException("The report must be outside both input directories.");
    if (args.Length == 4) await Auditor.FetchAsync(args[0]);
    var report = Auditor.Run(args[0], args[1]);
    Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
    File.WriteAllText(reportPath, JsonSerializer.Serialize(report, s_indentedJson));
    Console.WriteLine(JsonSerializer.Serialize(new { report.EmitSuccess, report.ErrorCount, report.WarningCount, report.DiagnosticCounts }));
    Console.WriteLine($"Report: {reportPath}");
    return report.EmitSuccess && report.WarningCount == 0 ? 0 : 1;
}
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException or HttpRequestException or BadImageFormatException or OperationCanceledException)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

internal static partial class Program
{
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };
}
