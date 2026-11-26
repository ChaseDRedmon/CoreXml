using System.Security.Cryptography;
using XmlConformance;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class DtdDependencyOrderTests
{
    [Theory]
    [InlineData(0, "second.ent")]
    [InlineData(1, "first.ent")]
    [InlineData(2, "second.ent")]
    [InlineData(0, "foreign.ent")]
    public void Rejected_request_returns_no_payload_and_cannot_resume(int served, string wrong)
    {
        byte[] bytes = [42];
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        DtdFilePin Pin(string path) => new(path, hash, 1);
        DtdFilePin[] dependencies = [Pin("first.ent"), Pin("second.ent")];
        var pin = new DtdCasePin("control", "valid", "order", Pin("doc.xml"), dependencies);
        var resolver = new DtdValidationComparison.FixtureResolver(new(pin,
            dependencies.ToDictionary(p => p.Path, _ => bytes)), 0);
        for (int i = 0; i < served; i++)
        {
            using var input = Assert.IsType<MemoryStream>(resolver.GetEntity(resolver.Origin(dependencies[i].Path), null, typeof(Stream)));
            Assert.False(input.CanWrite);
            Assert.Equal(42, input.ReadByte());
        }
        Uri bad = wrong == "foreign.ent" ? new Uri("https://dtd-fixture-1.invalid/first.ent") : resolver.Origin(wrong);
        Assert.ThrowsAny<IOException>(() => resolver.GetEntity(bad, null, typeof(Stream)));
        Assert.ThrowsAny<IOException>(() => resolver.GetEntity(resolver.Origin("first.ent"), null, typeof(Stream)));
        Assert.True(resolver.Rejected);
        Assert.False(resolver.Complete(dependencies));
        Assert.All(resolver.Requests.Skip(served), r => { Assert.Equal(0, r.Bytes); Assert.Null(r.Sha256); });
    }
}
