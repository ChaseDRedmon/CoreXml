using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using CoreXml.Analyzers.Core;
using Xunit;

namespace CoreXml.Analyzers.Tests;

public sealed class DocumentationAndReleaseTrackingTests
{
    private const string ExpectedHelpLinkPrefix =
        "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/analyzers/";

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CoreXml.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root containing CoreXml.slnx.");
    }

    private static Dictionary<string, DiagnosticDescriptor> LoadAllAnalyzerDescriptors()
    {
        Assembly analyzerAssembly = typeof(CoreOptionsAnalyzer).Assembly;
        var descriptors = new Dictionary<string, DiagnosticDescriptor>(StringComparer.Ordinal);

        foreach (Type type in analyzerAssembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(DiagnosticAnalyzer).IsAssignableFrom(type))
            {
                continue;
            }

            var analyzer = (DiagnosticAnalyzer)Activator.CreateInstance(type)!;
            foreach (DiagnosticDescriptor descriptor in analyzer.SupportedDiagnostics)
            {
                if (descriptors.TryGetValue(descriptor.Id, out DiagnosticDescriptor? existing))
                {
                    Assert.Equal(existing.Category, descriptor.Category);
                    Assert.Equal(existing.DefaultSeverity, descriptor.DefaultSeverity);
                    Assert.Equal(existing.HelpLinkUri, descriptor.HelpLinkUri);
                }
                else
                {
                    descriptors[descriptor.Id] = descriptor;
                }
            }
        }

        return descriptors;
    }

    private static Dictionary<string, (string Category, string Severity)> ParseAnalyzerReleases(params string[] releasePaths)
    {
        var entries = new Dictionary<string, (string Category, string Severity)>(StringComparer.Ordinal);
        foreach (string releasesPath in releasePaths)
        {
            string fileName = Path.GetFileName(releasesPath);
            foreach (string line in File.ReadAllLines(releasesPath))
            {
                Match match = Regex.Match(
                    line,
                    @"^(?<id>CXML\d{4})\s*\|\s*(?<category>[^|]+?)\s*\|\s*(?<severity>[^|]+?)\s*\|\s*.+?\s*$",
                    RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
                    TimeSpan.FromSeconds(1));
                if (match.Success)
                {
                    string id = match.Groups["id"].Value;
                    string category = match.Groups["category"].Value;
                    string severity = match.Groups["severity"].Value;
                    Assert.True(entries.TryAdd(id, (category, severity)), $"Duplicate rule {id} in {fileName}.");
                }
            }
        }

        return entries;
    }

    [Fact]
    public void AllAnalyzerRules_MatchReleaseTracking_HelpLinkUri_AndMarkdownDocs()
    {
        string repoRoot = FindRepoRoot();
        string shippedReleasesPath = Path.Combine(repoRoot, "src", "CoreXml.Analyzers", "AnalyzerReleases.Shipped.md");
        string unshippedReleasesPath = Path.Combine(repoRoot, "src", "CoreXml.Analyzers", "AnalyzerReleases.Unshipped.md");
        string docsDir = Path.Combine(repoRoot, "docs", "analyzers");
        string indexPath = Path.Combine(docsDir, "README.md");

        Assert.True(File.Exists(shippedReleasesPath), $"Missing {shippedReleasesPath}");
        Assert.True(File.Exists(unshippedReleasesPath), $"Missing {unshippedReleasesPath}");
        Assert.True(Directory.Exists(docsDir), $"Missing {docsDir}");
        Assert.True(File.Exists(indexPath), $"Missing {indexPath}");

        Dictionary<string, DiagnosticDescriptor> descriptors = LoadAllAnalyzerDescriptors();
        Dictionary<string, (string Category, string Severity)> tracked = ParseAnalyzerReleases(shippedReleasesPath, unshippedReleasesPath);
        string indexContent = File.ReadAllText(indexPath);

        Assert.NotEmpty(descriptors);
        Assert.Equal(tracked.Keys.OrderBy(static k => k, StringComparer.Ordinal), descriptors.Keys.OrderBy(static k => k, StringComparer.Ordinal), StringComparer.Ordinal);

        foreach ((string id, DiagnosticDescriptor descriptor) in descriptors)
        {
            // 1. HelpLinkUri matches docs/analyzers/<ID>.md
            string expectedHelpLink = $"{ExpectedHelpLinkPrefix}{id}.md";
            Assert.Equal(expectedHelpLink, descriptor.HelpLinkUri);

            // 2. Category and DefaultSeverity match AnalyzerReleases.Shipped.md / AnalyzerReleases.Unshipped.md
            (string trackedCategory, string trackedSeverity) = tracked[id];
            Assert.Equal(trackedCategory, descriptor.Category);
            Assert.Equal(trackedSeverity, descriptor.IsEnabledByDefault ? descriptor.DefaultSeverity.ToString() : "Disabled");

            // 3. Matching per-rule markdown doc exists, is non-empty, and starts with '# <ID>:'
            string docFile = Path.Combine(docsDir, $"{id}.md");
            Assert.True(File.Exists(docFile), $"Missing documentation file: {docFile}");
            string docContent = File.ReadAllText(docFile);
            Assert.StartsWith($"# {id}:", docContent, StringComparison.Ordinal);
            Assert.Contains("## Examples", docContent, StringComparison.Ordinal);
            Assert.Contains("## Configuration", docContent, StringComparison.Ordinal);
            AssertValidEditorConfigSeverityLines(docFile, docContent);

            // 4. Linked from docs/analyzers/README.md
            Assert.Contains($"[{id}]({id}.md)", indexContent, StringComparison.Ordinal);
        }

        AssertValidEditorConfigSeverityLines(indexPath, indexContent);

        // 5. No orphan docs/analyzers/CXML*.md files outside tracked rules
        string[] docFiles = Directory.GetFiles(docsDir, "CXML*.md");
        var docRuleIds = docFiles
            .Select(static f => Path.GetFileNameWithoutExtension(f))
            .OrderBy(static k => k, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(tracked.Keys.OrderBy(static k => k, StringComparer.Ordinal), docRuleIds, StringComparer.Ordinal);
    }

    private static void AssertValidEditorConfigSeverityLines(string filePath, string content)
    {
        foreach (string rawLine in content.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith("dotnet_diagnostic.", StringComparison.Ordinal)
                && !line.StartsWith("dotnet_analyzer_diagnostic.", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.DoesNotContain("#", line, StringComparison.Ordinal);
            int eqIndex = line.IndexOf('=', StringComparison.Ordinal);
            Assert.True(eqIndex > 0, $"Malformed .editorconfig line in {filePath}: {line}");
            string value = line[(eqIndex + 1)..].Trim();
            Assert.True(
                value is "none" or "silent" or "suggestion" or "warning" or "error" or "default",
                $"Invalid .editorconfig severity '{value}' in {filePath}: {line}");
        }
    }
}
