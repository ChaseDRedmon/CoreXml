using System.Text.RegularExpressions;
using System.Text.Xml.Internal.Platform;
using Xunit;

namespace SystemTextXml.Tests;

public sealed partial class PlatformMultiTargetingLayoutTests
{
    private static readonly Regex s_preprocessorIfOrElif = new(
        @"^\s*#\s*(?:if|elif)\b(?<expr>[^\r\n]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(2));

    private static readonly Regex s_tfmSymbol = new(
        @"\bNET(?:[0-9]+_[0-9]+(?:_OR_GREATER)?|COREAPP\w*|STANDARD\w*|FRAMEWORK\w*)?\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(2));

    [Fact]
    public void PlatformCapabilities_matches_active_target_framework_without_CS0162()
    {
        AssertExpectedPlatformCapabilities();

        // Directly branch on PlatformCapabilities.IsNet11OrGreater in shared code to prove
        // callers compile cleanly under TreatWarningsAsErrors=true without CS0162.
        string branchProfile;
        if (PlatformCapabilities.IsNet11OrGreater)
        {
            branchProfile = "net11.0";
        }
        else
        {
            branchProfile = "net10.0";
        }

        Assert.Equal(PlatformCapabilities.GetTargetFrameworkProfile(), branchProfile);
    }

    [Fact]
    public void Source_libraries_contain_no_tfm_preprocessor_directives()
    {
        string? repoRoot = FindRepoRoot();
        Assert.NotNull(repoRoot);

        string srcRoot = Path.Combine(repoRoot, "src");
        Assert.True(Directory.Exists(srcRoot), $"Expected src directory at '{srcRoot}'.");

        int scannedFiles = 0;
        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            string relativeFromSrc = Path.GetRelativePath(srcRoot, file).Replace('\\', '/');
            string guardedRelative = "/" + relativeFromSrc;
            if (guardedRelative.Contains("/obj/", StringComparison.Ordinal) ||
                guardedRelative.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }

            scannedFiles++;
            string text = File.ReadAllText(file);
            foreach (Match directiveMatch in s_preprocessorIfOrElif.Matches(text))
            {
                string expr = StripDirectiveComments(directiveMatch.Groups["expr"].Value);
                if (s_tfmSymbol.IsMatch(expr))
                {
                    string relative = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
                    violations.Add($"{relative}: {directiveMatch.Value.Trim()}");
                }
            }
        }

        Assert.True(scannedFiles > 0, $"Expected at least one source file under '{srcRoot}'.");
        Assert.True(
            violations.Count == 0,
            "Production sources under src/ must use file-suffixed TFM partials (*.net10.cs / *.net11.cs) " +
            "instead of #if NET* preprocessor directives. Violations:" + Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    private static partial void AssertExpectedPlatformCapabilities();

    private static string StripDirectiveComments(string expression)
    {
        int lineComment = expression.IndexOf("//", StringComparison.Ordinal);
        if (lineComment >= 0)
        {
            expression = expression[..lineComment];
        }

        int blockComment = expression.IndexOf("/*", StringComparison.Ordinal);
        if (blockComment >= 0)
        {
            expression = expression[..blockComment];
        }

        return expression;
    }

    private static string? FindRepoRoot()
    {
        string? configuredRoot = Environment.GetEnvironmentVariable("STX_XML_TEST_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(configuredRoot))
        {
            string fullRoot = Path.GetFullPath(configuredRoot);
            if (File.Exists(Path.Combine(fullRoot, "Directory.Build.targets")) &&
                Directory.Exists(Path.Combine(fullRoot, "src")))
            {
                return fullRoot;
            }
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.targets")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }
}
