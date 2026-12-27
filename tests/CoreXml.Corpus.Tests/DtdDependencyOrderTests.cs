using System.Security.Cryptography;
using XmlConformance;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DtdDependencyOrderTests
{
    [CorpusFact, Category("Corpus")]
    public void Derived_dependency_cannot_be_relabelled_or_changed_before_delivery()
    {
        var pin = DtdValidationOracle.Cases.Single(p => string.Equals(p.Id, "ibm-invalid-P49-ibm49i01.xml", StringComparison.Ordinal)) with { Expected = "valid" };
        var dep = pin.Dependencies.ShouldHaveSingleItem();
        string root = CorpusRepository.CorpusRoot;
        var files = new[] { pin.Input, dep }.ToDictionary(p => p.Path,
            p => File.ReadAllBytes(Path.Combine(root, p.Path["xmlconf/".Length..])), StringComparer.Ordinal);
        var fixture = new DtdValidationComparison.Fixture(pin, files, RepairedDependency: true);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => new DtdValidationComparison.FixtureResolver(fixture, 16));
        var utf8 = System.Text.Encoding.UTF8;
        files[dep.Path] = utf8.GetBytes(utf8.GetString(files[dep.Path]).Replace(
            "choice1 \"(a|b\">\r\n<!ENTITY % choice2 \"|c)\"", "choice1 \"(a|b|c)\">\r\n<!ENTITY % choice2 \"\"", StringComparison.Ordinal));
        var resolver = new DtdValidationComparison.FixtureResolver(fixture, 16);
        files[dep.Path][0] ^= 1;
        Should.Throw<IOException>(() => resolver.GetEntity(resolver.Origin(dep.Path), null, typeof(Stream)));
        var rejected = (resolver.Requests).ShouldHaveSingleItem();
        rejected.Bytes.ShouldBe(0);
        rejected.Sha256.ShouldBeNull();
        resolver.Complete(pin.Dependencies).ShouldBeFalse();
    }
    [TestCase(0,"second.ent")]
    [TestCase(1,"first.ent")]
    [TestCase(2,"second.ent")]
    [TestCase(0,"foreign.ent")]
    public void Rejected_request_returns_no_payload_and_cannot_resume(int served, string wrong)
    {
        byte[] bytes = [42];
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        DtdFilePin Pin(string path) => new(path, hash, 1);
        DtdFilePin[] dependencies = [Pin("first.ent"), Pin("second.ent")];
        var pin = new DtdCasePin("control", "valid", "order", Pin("doc.xml"), dependencies);
        var resolver = new DtdValidationComparison.FixtureResolver(new(pin,
            dependencies.ToDictionary(p => p.Path, _ => bytes, StringComparer.Ordinal)), 0);
        for (int i = 0; i < served; i++)
        {
            using var input = resolver.GetEntity(resolver.Origin(dependencies[i].Path), null, typeof(Stream)).ShouldBeOfType<MemoryStream>();
            input.CanWrite.ShouldBeFalse();
            input.ReadByte().ShouldBe(42);
        }
        Uri bad = string.Equals(wrong, "foreign.ent", StringComparison.Ordinal) ? new Uri("https://dtd-fixture-1.invalid/first.ent") : resolver.Origin(wrong);
        Should.Throw<IOException>(() => resolver.GetEntity(bad, null, typeof(Stream)));
        Should.Throw<IOException>(() => resolver.GetEntity(resolver.Origin("first.ent"), null, typeof(Stream)));
        resolver.Rejected.ShouldBeTrue();
        resolver.Complete(dependencies).ShouldBeFalse();
        resolver.Requests.Skip(served).ShouldAllMatch(r => { r.Bytes.ShouldBe(0); r.Sha256.ShouldBeNull(); });
    }
}
