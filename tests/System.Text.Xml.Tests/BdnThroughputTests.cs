using P4Performance;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class BdnThroughputTests
{
    private const string Owned = "BDN-PREFLIGHT model=NullableItem bytes=185 nativeBytes=181 outputs=4/4 values=4/4";

    [Theory]
    [InlineData("NativeWrite", 181)]
    [InlineData("NativeRead", 185)]
    [InlineData("GeneratedDefaultWrite", 185)]
    [InlineData("ReflectionRead", 185)]
    public void Native_lexical_size_is_used_only_for_native_owned_write(string method, int units)
    {
        var rate = Assert.IsType<BdnThroughput.Rate>(BdnThroughput.Calculate(method, Owned, 1000, 1));
        Assert.Equal(units, rate.DocumentUnits);
        Assert.Equal("utf8-bytes", rate.Unit);
        Assert.Equal(1_000_000, rate.DocumentsPerSecond);
        Assert.Equal(1_000_000 * units / 1048576.0, rate.MebibytesPerSecond);
    }

    [Theory]
    [InlineData("BDN-STREAM-PREFLIGHT model=Flat bytes=69", 69)]
    [InlineData("BDN-ASYNC-PREFLIGHT model=String bytes=28", 28)]
    [InlineData("BDN-SUSPENDED-PREFLIGHT model=Flat bytes=69", 69)]
    [InlineData("BDN-TOKEN-PREFLIGHT items=160 bytes=4096", 4096)]
    [InlineData("BDN-DICTIONARY-PREFLIGHT entries=4 bytes=256", 256)]
    [InlineData("BDN-NULLABLE-ATTRIBUTE-PREFLIGHT nil=False bytes=34", 34)]
    public void Byte_carriers_use_their_own_preflight_length(string preflight, int bytes)
    {
        var rate = Assert.IsType<BdnThroughput.Rate>(BdnThroughput.Calculate("NativeWrite", preflight, 2000, 1));
        Assert.Equal(bytes, rate.DocumentUnits);
        Assert.Equal("utf8-bytes", rate.Unit);
        Assert.Equal(500_000, rate.DocumentsPerSecond);
        Assert.Equal(500_000.0 * bytes / 1048576, rate.MebibytesPerSecond);
    }

    [Fact]
    public void String_units_are_not_utf8_throughput()
    {
        var rate = Assert.IsType<BdnThroughput.Rate>(BdnThroughput.Calculate("NativeWrite",
            "BDN-STRING-PREFLIGHT model=Flat chars=68 utf8Bytes=69", 500, 1));
        Assert.Equal(68, rate.DocumentUnits);
        Assert.Equal("utf16-code-units", rate.Unit);
        Assert.Equal(2_000_000, rate.DocumentsPerSecond);
        Assert.Null(rate.MebibytesPerSecond);
    }

    [Fact]
    public void Failed_child_or_unavailable_statistics_are_serialized_without_rates()
    {
        var failed = BdnThroughput.Observe("NativeWrite", 1000, 1, [(true, new[] { Owned }), (false, new[] { Owned })]);
        Assert.Null(failed.Preflight);
        Assert.Null(failed.Rate);
        foreach (double? invalid in new double?[] { null, 0, -1, double.NaN, double.PositiveInfinity })
        {
            var observation = BdnThroughput.Observe("NativeWrite", invalid, 1, [(true, new[] { Owned })]);
            Assert.Equal(Owned, observation.Preflight);
            using var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(observation));
            Assert.Equal(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("MeanNanoseconds").ValueKind);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("Rate").ValueKind);
        }
    }

    [Fact]
    public void Incomplete_or_inconsistent_child_receipts_cannot_supply_rates()
    {
        Assert.Equal(Owned, BdnThroughput.Preflight([["setup", Owned], [Owned]]));
        Assert.Null(BdnThroughput.Preflight([]));
        Assert.Null(BdnThroughput.Preflight([[Owned], []]));
        Assert.Null(BdnThroughput.Preflight([[Owned], null]));
        Assert.Null(BdnThroughput.Preflight([[Owned, Owned]]));
        Assert.Null(BdnThroughput.Preflight([[Owned], [Owned.Replace("185", "186", StringComparison.Ordinal)]]));
        Assert.Null(BdnThroughput.Calculate("NativeWrite", null, 1000, 1));
        Assert.Null(BdnThroughput.Calculate("NativeWrite", "BDN-PREFLIGHT bytes=185", 1000, 1));
        Assert.Null(BdnThroughput.Calculate("NativeRead", Owned + " bytes=185", 1000, 1));
        Assert.Null(BdnThroughput.Calculate("NativeRead", "BDN-UNKNOWN-PREFLIGHT bytes=185", 1000, 1));
        Assert.Null(BdnThroughput.Calculate("NativeRead", "BDN-PREFLIGHT bytes=0", 1000, 1));
        Assert.Null(BdnThroughput.Calculate("NativeRead", Owned, 1000, 2));
        foreach (double invalid in new[] { 0, -1, double.NaN, double.PositiveInfinity, double.Epsilon })
            Assert.Null(BdnThroughput.Calculate("NativeRead", Owned, invalid, 1));
    }
}
