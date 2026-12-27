using P4Performance;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class BdnThroughputTests
{
    private const string Owned = "BDN-PREFLIGHT model=NullableItem bytes=185 nativeBytes=181 outputs=4/4 values=4/4";
    [TestCase("NativeWrite",181)]
    [TestCase("NativeRead",185)]
    [TestCase("GeneratedDefaultWrite",185)]
    [TestCase("ReflectionRead",185)]
    public void Native_lexical_size_is_used_only_for_native_owned_write(string method, int units)
    {
        var rate = BdnThroughput.Calculate(method, Owned, 1000, 1).ShouldBeOfType<BdnThroughput.Rate>();
        rate.DocumentUnits.ShouldBe(units);
        rate.Unit.ShouldBe("utf8-bytes");
        rate.DocumentsPerSecond.ShouldBe(1_000_000);
        rate.MebibytesPerSecond.ShouldBe(1_000_000 * units / 1048576.0);
    }
    [TestCase("BDN-STREAM-PREFLIGHT model=Flat bytes=69",69)]
    [TestCase("BDN-ASYNC-PREFLIGHT model=String bytes=28",28)]
    [TestCase("BDN-SUSPENDED-PREFLIGHT model=Flat bytes=69",69)]
    [TestCase("BDN-TOKEN-PREFLIGHT items=160 bytes=4096",4096)]
    [TestCase("BDN-DICTIONARY-PREFLIGHT entries=4 bytes=256",256)]
    [TestCase("BDN-NULLABLE-ATTRIBUTE-PREFLIGHT nil=False bytes=34",34)]
    public void Byte_carriers_use_their_own_preflight_length(string preflight, int bytes)
    {
        var rate = BdnThroughput.Calculate("NativeWrite", preflight, 2000, 1).ShouldBeOfType<BdnThroughput.Rate>();
        rate.DocumentUnits.ShouldBe(bytes);
        rate.Unit.ShouldBe("utf8-bytes");
        rate.DocumentsPerSecond.ShouldBe(500_000);
        rate.MebibytesPerSecond.ShouldBe(500_000.0 * bytes / 1048576);
    }

    [Test]
    public void String_units_are_not_utf8_throughput()
    {
        var rate = BdnThroughput.Calculate("NativeWrite",
            "BDN-STRING-PREFLIGHT model=Flat chars=68 utf8Bytes=69", 500, 1).ShouldBeOfType<BdnThroughput.Rate>();
        rate.DocumentUnits.ShouldBe(68);
        rate.Unit.ShouldBe("utf16-code-units");
        rate.DocumentsPerSecond.ShouldBe(2_000_000);
        rate.MebibytesPerSecond.ShouldBeNull();
    }

    [Test]
    public void Failed_child_or_unavailable_statistics_are_serialized_without_rates()
    {
        var failed = BdnThroughput.Observe("NativeWrite", 1000, 1, [(true, new[] { Owned }), (false, new[] { Owned })]);
        failed.Preflight.ShouldBeNull();
        failed.Rate.ShouldBeNull();
        foreach (double? invalid in new double?[] { null, 0, -1, double.NaN, double.PositiveInfinity })
        {
            var observation = BdnThroughput.Observe("NativeWrite", invalid, 1, [(true, new[] { Owned })]);
            observation.Preflight.ShouldBe(Owned);
            using var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(observation));
            json.RootElement.GetProperty("MeanNanoseconds").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
            json.RootElement.GetProperty("Rate").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        }
    }

    [Test]
    public void Incomplete_or_inconsistent_child_receipts_cannot_supply_rates()
    {
        BdnThroughput.Preflight([["setup", Owned], [Owned]]).ShouldBe(Owned);
        BdnThroughput.Preflight([]).ShouldBeNull();
        BdnThroughput.Preflight([[Owned], []]).ShouldBeNull();
        BdnThroughput.Preflight([[Owned], null]).ShouldBeNull();
        BdnThroughput.Preflight([[Owned, Owned]]).ShouldBeNull();
        BdnThroughput.Preflight([[Owned], [Owned.Replace("185", "186", StringComparison.Ordinal)]]).ShouldBeNull();
        BdnThroughput.Calculate("NativeWrite", null, 1000, 1).ShouldBeNull();
        BdnThroughput.Calculate("NativeWrite", "BDN-PREFLIGHT bytes=185", 1000, 1).ShouldBeNull();
        BdnThroughput.Calculate("NativeRead", Owned + " bytes=185", 1000, 1).ShouldBeNull();
        BdnThroughput.Calculate("NativeRead", "BDN-UNKNOWN-PREFLIGHT bytes=185", 1000, 1).ShouldBeNull();
        BdnThroughput.Calculate("NativeRead", "BDN-PREFLIGHT bytes=0", 1000, 1).ShouldBeNull();
        BdnThroughput.Calculate("NativeRead", Owned, 1000, 2).ShouldBeNull();
        foreach (double invalid in new[] { 0, -1, double.NaN, double.PositiveInfinity, double.Epsilon })
            BdnThroughput.Calculate("NativeRead", Owned, invalid, 1).ShouldBeNull();
    }
}
