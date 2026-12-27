using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using XmlConformance;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CatalogOverlayTests
{
    [Test]
    public void Overlay_changes_only_in_memory_base_and_records_affected_cases()
    {
        using var files = new CatalogFiles();
        var catalog = files.Load();
        var originalBytes = File.ReadAllBytes(files.Manifest);
        var originalTests = catalog.Descendants("TEST").Select(e => e.ToString()).ToArray();
        Base(catalog).ShouldBe("bad/"); // No overlay is implicit in catalog validation.
        Catalog.Validate(catalog);
        var applied = CatalogOverlay.Apply(catalog, files.Manifest, files.Overlay);
        Base(catalog).ShouldBe("good/");
        applied.CaseIds.ShouldBe(["one"]);
        applied.Correction.Reason.ShouldBe("test correction");
        catalog.Descendants("TEST").Select(e => e.ToString()).ToArray().ShouldBe(originalTests);
        File.ReadAllBytes(files.Manifest).ShouldBe(originalBytes);
        Base(files.Load()).ShouldBe("bad/"); // Original disk bytes were never changed.
    }
    [TestCase("../outside/")]
    [TestCase("/outside/")]
    [TestCase("file:///outside/")]
    [TestCase("https://example.invalid/")]
    [TestCase("good/../../")]
    [TestCase("good\\path/")]
    [TestCase("%2e%2e/")]
    [TestCase("good/?x/")]
    [TestCase("good/#x/")]
    [TestCase("good")]
    [TestCase("")]
    [TestCase(null)]
    public void Unsafe_or_missing_replacement_fails_without_mutating_catalog(string? replacement)
    {
        using var files = new CatalogFiles();
        files.WriteOverlay(to: replacement!);
        var catalog = files.Load();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => CatalogOverlay.Apply(catalog, files.Manifest, files.Overlay));
        Base(catalog).ShouldBe("bad/");
    }

    [Test]
    public void Hash_mismatch_and_same_path_are_rejected_before_mutation()
    {
        using var files = new CatalogFiles();
        files.WriteOverlay(hash: new string('0', 64));
        var catalog = files.Load();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => CatalogOverlay.Apply(catalog, files.Manifest, files.Overlay));
        files.WriteOverlay(to: "bad/");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => CatalogOverlay.Apply(catalog, files.Manifest, files.Overlay));
        Base(catalog).ShouldBe("bad/");
    }
    [TestCase("{}")]
    [TestCase("null")]
    [TestCase("{\"Reason\":")]
    public void Missing_null_or_malformed_overlay_is_not_applied(string json)
    {
        using var files = new CatalogFiles();
        File.WriteAllText(files.Overlay, json);
        var catalog = files.Load();
        Should.Throw<Exception>(() => CatalogOverlay.Apply(catalog, files.Manifest, files.Overlay));
        Base(catalog).ShouldBe("bad/");
    }

    [Test]
    public void Unknown_and_duplicate_json_properties_are_rejected()
    {
        using var files = new CatalogFiles();
        string json = File.ReadAllText(files.Overlay);
        var catalog = files.Load();
        File.WriteAllText(files.Overlay, json.Replace("\"Reason\":", "\"Extra\":1,\"Reason\":", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<JsonException>(() => CatalogOverlay.Apply(catalog, files.Manifest, files.Overlay));
        File.WriteAllText(files.Overlay, json.Replace("\"Reason\":", "\"Reason\":\"duplicate\",\"Reason\":", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<JsonException>(() => CatalogOverlay.Apply(catalog, files.Manifest, files.Overlay));
        Base(catalog).ShouldBe("bad/");
    }

    [Test]
    public void Zero_multiple_or_empty_targets_fail_before_any_mutation()
    {
        using var files = new CatalogFiles();
        var missing = files.Load();
        missing.Descendants("TESTCASES").Single().SetAttributeValue(XNamespace.Xml + "base", "other/");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => CatalogOverlay.Apply(missing, files.Manifest, files.Overlay));
        Base(missing).ShouldBe("other/");

        var duplicate = files.Load();
        duplicate.Root!.Add(new XElement(duplicate.Descendants("TESTCASES").Single()));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => CatalogOverlay.Apply(duplicate, files.Manifest, files.Overlay));
        duplicate.Descendants("TESTCASES").ShouldAllMatch(e => ((string?)e.Attribute(XNamespace.Xml + "base")).ShouldBe("bad/"));

        var empty = files.Load();
        empty.Descendants("TEST").Remove();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => CatalogOverlay.Apply(empty, files.Manifest, files.Overlay));
        Base(empty).ShouldBe("bad/");
    }

    [Test]
    public void Overlay_resolves_against_ancestor_base_and_rejects_links()
    {
        using var files = new CatalogFiles();
        var catalog = files.Load();
        catalog.Root!.SetAttributeValue(XNamespace.Xml + "base", "outer/");
        CatalogOverlay.Apply(catalog, files.Manifest, files.Overlay);
        Base(catalog).ShouldBe("good/");

        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(files.Link, Path.Combine(files.Root, "good"));
            files.WriteOverlay(to: "link/");
            var linked = files.Load();
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => CatalogOverlay.Apply(linked, files.Manifest, files.Overlay));
            Base(linked).ShouldBe("bad/");
        }
    }

    [Test]
    public void Missing_destination_and_escaping_ancestor_base_fail_closed()
    {
        using var files = new CatalogFiles();
        files.WriteOverlay(to: "missing/");
        var catalog = files.Load();
        Should.Throw<IOException>(() => CatalogOverlay.Apply(catalog, files.Manifest, files.Overlay));
        Base(catalog).ShouldBe("bad/");

        files.WriteOverlay();
        catalog.Root!.SetAttributeValue(XNamespace.Xml + "base", "../");
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => CatalogOverlay.Apply(catalog, files.Manifest, files.Overlay));
        Base(catalog).ShouldBe("bad/");
    }

    private static string? Base(XDocument catalog) => (string?)catalog.Descendants("TESTCASES").First().Attribute(XNamespace.Xml + "base");

    private sealed class CatalogFiles : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "stx-overlay-" + Guid.NewGuid().ToString("N"));
        public string Manifest => Path.Combine(Root, "manifest.xml");
        public string Overlay => Path.Combine(Root, "overlay.json");
        public string Link => Path.Combine(Root, "link");

        public CatalogFiles()
        {
            Directory.CreateDirectory(Path.Combine(Root, "good"));
            Directory.CreateDirectory(Path.Combine(Root, "outer", "good"));
            File.WriteAllText(Manifest, "<TESTSUITE><TESTCASES xml:base='bad/'><TEST ID='one' TYPE='valid' URI='one.xml'/></TESTCASES></TESTSUITE>");
            WriteOverlay();
        }

        public XDocument Load() => XDocument.Load(Manifest);

        public void WriteOverlay(string to = "good/", string? hash = null) =>
            File.WriteAllText(Overlay, JsonSerializer.Serialize(new CatalogOverlay(
                hash ?? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Manifest))), "bad/", to, "test correction")));

        public void Dispose()
        {
            // Only explicitly created paths; never recursive cleanup.
            File.Delete(Overlay);
            File.Delete(Manifest);
            if (Directory.Exists(Link)) Directory.Delete(Link);
            Directory.Delete(Path.Combine(Root, "outer", "good"));
            Directory.Delete(Path.Combine(Root, "outer"));
            Directory.Delete(Path.Combine(Root, "good"));
            Directory.Delete(Root);
        }
    }
}
