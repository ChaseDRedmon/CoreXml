using System.Text.Json;
using XmlParserAudit;

if (args.Length is < 3 or > 4 || (args.Length == 4 && args[3] != "--fetch"))
{
    Console.Error.WriteLine("Usage: XmlParserAudit <source-directory> <net10-reference-directory> <report.json> [--fetch]");
    return 2;
}
try
{
    string reportPath = Path.GetFullPath(args[2]);
    foreach (string input in args.Take(2))
        if (Auditor.IsWithin(input, reportPath))
            throw new ArgumentException("The report must be outside both input directories.");
    if (args.Length == 4) await Auditor.FetchAsync(args[0]);
    var report = Auditor.Run(args[0], args[1]);
    Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
    File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine(JsonSerializer.Serialize(new { report.EmitSuccess, report.ErrorCount, report.WarningCount, report.DiagnosticCounts }));
    Console.WriteLine($"Report: {reportPath}");
    return report.EmitSuccess && report.WarningCount == 0 ? 0 : 1;
}
catch (Exception error) when (error is IOException or ArgumentException or JsonException or HttpRequestException or BadImageFormatException or OperationCanceledException)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}
