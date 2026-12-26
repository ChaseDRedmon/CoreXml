using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Numerics;
using System.Text;
using System.Xml.Linq;
using CoreXml;
using CoreXml.Dom;
using CoreXml.Serialization;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class ModernBclScalarsTests
{
    private const string XsiNs = "http://www.w3.org/2001/XMLSchema-instance";

    // =========================================================================
    // 1. BigInteger
    // =========================================================================

    [Theory]
    [InlineData("0", "0")]
    [InlineData("-0", "0")]
    [InlineData("+0", "0")]
    [InlineData("+00000", "0")]
    [InlineData("-00000", "0")]
    [InlineData("1", "1")]
    [InlineData("-1", "-1")]
    [InlineData("+42", "42")]
    [InlineData("-00042", "-42")]
    [InlineData("  \t\r\n 1234567890123456789012345678901234567890 \r\n ", "1234567890123456789012345678901234567890")]
    [InlineData(" -999999999999999999999999999999999999999999999999999 ", "-999999999999999999999999999999999999999999999999999")]
    public void BigInteger_canonical_roundtrip_and_lexical_normalization(string input, string expectedCanonical)
    {
        BigInteger parsed = S.Deserialize<BigInteger>($"<BigInteger>{input}</BigInteger>");
        Assert.Equal(BigInteger.Parse(expectedCanonical, CultureInfo.InvariantCulture), parsed);

        string wire = S.Serialize(parsed);
        Assert.Equal($"<BigInteger>{expectedCanonical}</BigInteger>", wire);
        Assert.Equal(parsed, S.Deserialize<BigInteger>(wire));
        Assert.Equal(parsed, S.Deserialize<BigInteger>(S.SerializeToUtf8Bytes(parsed)));
    }

    [Fact]
    public void BigInteger_exact_dos_bounds_accept_limits_and_reject_oversized()
    {
        // Exactly 10,000 significant digits (positive & negative) succeeds.
        string maxSig = new('9', 10_000);
        BigInteger bigPos = S.Deserialize<BigInteger>($"<BigInteger>{maxSig}</BigInteger>");
        Assert.Equal(maxSig, XElement.Parse(S.Serialize(bigPos)).Value);

        BigInteger bigNeg = S.Deserialize<BigInteger>($"<BigInteger>-{maxSig}</BigInteger>");
        Assert.Equal("-" + maxSig, XElement.Parse(S.Serialize(bigNeg)).Value);

        // Exactly 16,384 raw chars with 10,000 significant digits succeeds.
        string paddedMax = "-" + new string('0', 6_383) + maxSig;
        Assert.Equal(16_384, paddedMax.Length);
        Assert.Equal(bigNeg, S.Deserialize<BigInteger>($"<BigInteger>{paddedMax}</BigInteger>"));

        // Exactly 16,384 zeros succeeds as BigInteger.Zero without invoking quadratic BigInteger parsing.
        string allZerosMax = new('0', 16_384);
        Assert.Equal(BigInteger.Zero, S.Deserialize<BigInteger>($"<BigInteger>{allZerosMax}</BigInteger>"));

        // Exceeding 16,384 raw chars is rejected BEFORE BigInteger.TryParse.
        Assert.Throws<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>{new string('0', 16_385)}</BigInteger>"));
        Assert.Throws<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>{new string(' ', 16_384)}1</BigInteger>"));
        Assert.Throws<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>-{new string('0', 6_384)}{maxSig}</BigInteger>"));

        // Exceeding 10,000 significant digits is rejected BEFORE BigInteger.TryParse.
        Assert.Throws<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>{new string('9', 10_001)}</BigInteger>"));
        Assert.Throws<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>-{new string('1', 10_001)}</BigInteger>"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("+")]
    [InlineData("-")]
    [InlineData("12.34")]
    [InlineData("1e5")]
    [InlineData("1_000")]
    [InlineData("1,000")]
    [InlineData("12 34")]
    [InlineData("--5")]
    [InlineData("++5")]
    [InlineData("\u0661\u0662\u0663")] // Arabic-Indic digits
    [InlineData("\uFF11\uFF12\uFF13")] // Fullwidth digits
    [InlineData("SECRET_BIGINT_999")]
    public void BigInteger_invalid_lexicals_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = Assert.Throws<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>{invalid}</BigInteger>"));
        if (invalid.Trim().Length > 0)
            Assert.DoesNotContain(invalid.Trim(), ex.Message, StringComparison.Ordinal);
    }

    // =========================================================================
    // 2. Rune
    // =========================================================================

    [Theory]
    [InlineData(0x41)]      // 'A'
    [InlineData(0x20)]      // ' ' (space - must not trim!)
    [InlineData(0x09)]      // '\t'
    [InlineData(0x0A)]      // '\n'
    [InlineData(0x0D)]      // '\r'
    [InlineData(0x3C)]      // '<'
    [InlineData(0x3E)]      // '>'
    [InlineData(0x26)]      // '&'
    [InlineData(0x22)]      // '"'
    [InlineData(0x27)]      // '\''
    [InlineData(0x00E9)]    // 'é'
    [InlineData(0x4E2D)]    // '中'
    [InlineData(0xFFFD)]    // U+FFFD replacement char (highest valid BMP XML 1.0 char)
    [InlineData(0x1F600)]   // 😀 (supplementary plane surrogate pair)
    [InlineData(0x10FFFF)]  // Maximum Unicode scalar value
    public async Task Rune_valid_xml10_scalars_roundtrip_sync_and_async_element_and_attribute(int scalarValue)
    {
        var rune = new Rune(scalarValue);

        // Root scalar sync string & UTF-8 bytes
        string rootXml = S.Serialize(rune);
        Assert.Equal(rune, S.Deserialize<Rune>(rootXml));
        Assert.Equal(rune, S.Deserialize<Rune>(S.SerializeToUtf8Bytes(rune)));

        // DTO with element, attribute, and nullable element
        var dto = new RuneDto { Elem = rune, Attr = rune, Optional = rune };
        string dtoXml = S.Serialize(dto);
        RuneDto roundTripped = S.Deserialize<RuneDto>(dtoXml)!;
        Assert.Equal(rune, roundTripped.Elem);
        Assert.Equal(rune, roundTripped.Attr);
        Assert.Equal(rune, roundTripped.Optional);

        // UTF-8 byte reader path
        byte[] dtoUtf8 = S.SerializeToUtf8Bytes(dto);
        RuneDto fromBytes = S.Deserialize<RuneDto>(dtoUtf8)!;
        Assert.Equal(rune, fromBytes.Elem);
        Assert.Equal(rune, fromBytes.Attr);
        Assert.Equal(rune, fromBytes.Optional);

        // Async Stream + PipeReader/PipeWriter path
        using var ms = new MemoryStream();
        await S.SerializeAsync(ms, dto);
        ms.Position = 0;
        RuneDto fromAsync = (await S.DeserializeAsync<RuneDto>(ms))!;
        Assert.Equal(rune, fromAsync.Elem);
        Assert.Equal(rune, fromAsync.Attr);
        Assert.Equal(rune, fromAsync.Optional);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x01)]
    [InlineData(0x08)]
    [InlineData(0x0B)]
    [InlineData(0x0C)]
    [InlineData(0x0E)]
    [InlineData(0x1F)]
    [InlineData(0xFFFE)]
    [InlineData(0xFFFF)]
    public void Rune_disallowed_xml10_codepoints_throw_on_write_and_read(int disallowedScalar)
    {
        var rune = new Rune(disallowedScalar);
        Assert.Throws<XmlProcessingException>(() => S.Serialize(rune));
        Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(rune));
        Assert.Throws<XmlProcessingException>(() => S.Serialize(new RuneDto { Elem = rune, Attr = new Rune('A') }));
        Assert.Throws<XmlProcessingException>(() => S.Serialize(new RuneDto { Elem = new Rune('A'), Attr = rune }));

        // Direct Scalar.Parse rejects XML 1.0 illegal code points even if passed in memory.
        Assert.Throws<FormatException>(() => Scalar.Parse<Rune>(rune.ToString()));

        // XML 1.1 permits char refs U+0001..U+001F in markup, but Rune codec still rejects XML 1.0 disallowed code points.
        if (disallowedScalar is >= 0x01 and <= 0x1F)
        {
            var xml11 = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
            string xml = $"<?xml version=\"1.1\"?><Rune>&#x{disallowedScalar:X};</Rune>";
            Assert.Throws<FormatException>(() => S.Deserialize<Rune>(xml, xml11));
        }
    }

    [Fact]
    public void Rune_default_omits_under_WhenWritingDefault_and_throws_without_it()
    {
        var dto = new RuneDefaultDto(); // Elem = default(Rune) (U+0000), Attr = default(Rune)
        Assert.Throws<XmlProcessingException>(() => S.Serialize(dto));

        var omitOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        string wire = S.Serialize(dto, omitOpts);
        Assert.Equal("<RuneDefaultDto />", wire);

        // Space is NOT default and MUST be emitted under WhenWritingDefault.
        var spaceDto = new RuneDefaultDto { Elem = new Rune(' '), Attr = new Rune('\t') };
        string spaceWire = S.Serialize(spaceDto, omitOpts);
        RuneDefaultDto back = S.Deserialize<RuneDefaultDto>(spaceWire, omitOpts)!;
        Assert.Equal(new Rune(' '), back.Elem);
        Assert.Equal(new Rune('\t'), back.Attr);
    }

    [Theory]
    [InlineData("")]
    [InlineData("AB")]
    [InlineData(" A ")]
    [InlineData("  ")]
    [InlineData("\t\t")]
    [InlineData("\U0001F600\U0001F601")]
    [InlineData("SECRET_RUNE_BAD")]
    public void Rune_invalid_or_multi_scalar_lexicals_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = Assert.Throws<FormatException>(() => S.Deserialize<Rune>($"<Rune>{invalid}</Rune>"));
        if (invalid.Trim().Length > 0)
            Assert.DoesNotContain(invalid.Trim(), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rune_nullable_and_dom_preserve_whitespace_scalar()
    {
        Assert.Equal(new Rune(' '), Scalar.Parse<Rune?>(" "));
        Assert.Null(Scalar.Parse<Rune?>(""));
        Assert.Equal(new Rune(' '), S.Deserialize<Rune?>("<Rune> </Rune>"));
        Assert.Null(S.Deserialize<Rune?>($"<Rune xmlns:xsi=\"{XsiNs}\" xsi:nil=\"true\" />"));

        using XmlDocument doc = XmlDocument.Parse("<Root attr=\" \"><Val>\t</Val></Root>"u8);
        Assert.Equal(new Rune('\t'), doc.RootElement.Element("Val")!.Value.GetValue<Rune>());
        Assert.Equal(new Rune('\t'), doc.RootElement.Element("Val")!.Value.GetValue<Rune?>());
        Assert.Equal(new Rune(' '), doc.RootElement.Attribute("attr")!.Value.GetValue<Rune>());
    }

    // =========================================================================
    // 3. IPAddress
    // =========================================================================

    [Theory]
    [InlineData("0.0.0.0", "0.0.0.0")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("192.168.1.42", "192.168.1.42")]
    [InlineData("255.255.255.255", "255.255.255.255")]
    [InlineData("  10.20.30.40  ", "10.20.30.40")]
    [InlineData("::", "::")]
    [InlineData("::1", "::1")]
    [InlineData("2001:db8::1", "2001:db8::1")]
    [InlineData("2001:0db8:0000:0000:0000:0000:0000:0001", "2001:db8::1")]
    [InlineData("2001:DB8::1", "2001:db8::1")]
    [InlineData("::ffff:192.0.2.1", "::ffff:192.0.2.1")]
    [InlineData("fe80::1%1", "fe80::1%1")]
    [InlineData("fe80::1%0", "fe80::1")]
    public void IPAddress_canonical_roundtrip(string input, string expectedCanonical)
    {
        IPAddress parsed = S.Deserialize<IPAddress>($"<IPAddress>{input}</IPAddress>")!;
        Assert.Equal(IPAddress.Parse(expectedCanonical), parsed);

        string wire = S.Serialize(parsed);
        Assert.Equal($"<IPAddress>{expectedCanonical}</IPAddress>", wire);
        Assert.Equal(parsed, S.Deserialize<IPAddress>(wire));
        Assert.Equal(parsed, S.Deserialize<IPAddress>(S.SerializeToUtf8Bytes(parsed)));
    }

    [Fact]
    public void IPAddress_readonly_singletons_serialize_and_report_capabilities()
    {
        IPAddress[] singletons = [IPAddress.Any, IPAddress.Loopback, IPAddress.Broadcast, IPAddress.IPv6Any, IPAddress.IPv6Loopback];
        foreach (IPAddress ip in singletons)
        {
            Assert.True(S.CanSerialize(typeof(IPAddress), ip.GetType()));
            string wire = S.Serialize(ip);
            Assert.Equal(ip, S.Deserialize<IPAddress>(wire));
            Assert.Equal(ip, S.Deserialize<IPAddress>(S.SerializeToUtf8Bytes(ip)));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("127.1")]
    [InlineData("10.1.2")]
    [InlineData("0177.0.0.1")]
    [InlineData("2130706433")]
    [InlineData("192.168.001.1")]
    [InlineData("192.168.01.1")]
    [InlineData("192.168.00.1")]
    [InlineData("0x7f000001")]
    [InlineData("0x7f.0.0.1")]
    [InlineData("256.0.0.1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.2.3.")]
    [InlineData(".1.2.3")]
    [InlineData("+1.2.3.4")]
    [InlineData("-1.2.3.4")]
    [InlineData("[::1]")]
    [InlineData("[::1]:80")]
    [InlineData("[::1]:0x50")]
    [InlineData("127.0.0.1:80")]
    [InlineData("::ffff:192.168.001.1")]
    [InlineData("::ffff:127.1")]
    [InlineData("fe80::1%")]
    [InlineData("fe80::1%01")]
    [InlineData("fe80::1%99999999999")]
    [InlineData("fe80::1%nonexistent_zone")]
    [InlineData("fe80::1%a b")]
    [InlineData("fe80::1%a/b")]
    [InlineData("fe80::1%aaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("SECRET_IP_ADDRESS_TOKEN")]
    public void IPAddress_noncanonical_and_invalid_inputs_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = Assert.Throws<FormatException>(() => S.Deserialize<IPAddress>($"<IPAddress>{invalid}</IPAddress>"));
        if (invalid.Trim().Length > 0)
            Assert.DoesNotContain(invalid.Trim(), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IPAddress_exceeding_max_length_is_rejected()
    {
        string oversized = "::" + new string('0', 63);
        Assert.Equal(65, oversized.Length);
        Assert.Throws<FormatException>(() => S.Deserialize<IPAddress>($"<IPAddress>{oversized}</IPAddress>"));
    }

    // =========================================================================
    // 4. IPNetwork
    // =========================================================================

    [Theory]
    [InlineData("0.0.0.0/0", "0.0.0.0/0")]
    [InlineData("10.0.0.0/8", "10.0.0.0/8")]
    [InlineData("192.168.1.0/24", "192.168.1.0/24")]
    [InlineData("192.168.1.5/24", "192.168.1.0/24")]
    [InlineData("127.0.0.1/32", "127.0.0.1/32")]
    [InlineData("  172.16.0.0/12  ", "172.16.0.0/12")]
    [InlineData("::/0", "::/0")]
    [InlineData("2001:db8::/32", "2001:db8::/32")]
    [InlineData("fe80::/10", "fe80::/10")]
    [InlineData("::1/128", "::1/128")]
    public void IPNetwork_canonical_roundtrip(string input, string expectedCanonical)
    {
        IPNetwork parsed = S.Deserialize<IPNetwork>($"<IPNetwork>{input}</IPNetwork>");
        Assert.Equal(IPNetwork.Parse(expectedCanonical), parsed);

        string wire = S.Serialize(parsed);
        Assert.Equal($"<IPNetwork>{expectedCanonical}</IPNetwork>", wire);
        Assert.Equal(parsed, S.Deserialize<IPNetwork>(wire));
        Assert.Equal(parsed, S.Deserialize<IPNetwork>(S.SerializeToUtf8Bytes(parsed)));
    }

    [Fact]
    public void IPNetwork_default_serializes_cleanly_and_omits_under_WhenWritingDefault()
    {
        IPNetwork def = default;
        string wire = S.Serialize(def);
        Assert.Equal("<IPNetwork>0.0.0.0/0</IPNetwork>", wire);
        Assert.Equal(def, S.Deserialize<IPNetwork>(wire));
        Assert.Equal(def, S.Deserialize<IPNetwork>(S.SerializeToUtf8Bytes(def)));

        var dto = new NetworkAndComplexDto(); // Net = default(IPNetwork), Value = default(Complex)
        var omitOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        Assert.Equal("<NetworkAndComplexDto />", S.Serialize(dto, omitOpts));

        var nonDefault = new NetworkAndComplexDto
        {
            Net = new IPNetwork(IPAddress.Loopback, 32),
            Value = new Complex(3.5, -4.25),
            NetAttr = new IPNetwork(IPAddress.Parse("2001:db8::"), 32),
            ComplexAttr = new Complex(double.PositiveInfinity, -0.0)
        };
        string fullWire = S.Serialize(nonDefault, omitOpts);
        NetworkAndComplexDto back = S.Deserialize<NetworkAndComplexDto>(fullWire, omitOpts)!;
        Assert.Equal(nonDefault.Net, back.Net);
        Assert.Equal(nonDefault.Value, back.Value);
        Assert.Equal(nonDefault.NetAttr, back.NetAttr);
        Assert.Equal(double.PositiveInfinity, back.ComplexAttr.Real);
        Assert.True(back.ComplexAttr.Imaginary == 0.0 && double.IsNegative(back.ComplexAttr.Imaginary));

        // UTF-8 byte reader path (exercises TypedScalarSlot UTF-8 parsing)
        NetworkAndComplexDto fromBytes = S.Deserialize<NetworkAndComplexDto>(S.SerializeToUtf8Bytes(nonDefault, omitOpts), omitOpts)!;
        Assert.Equal(nonDefault.Net, fromBytes.Net);
        Assert.Equal(nonDefault.Value, fromBytes.Value);
        Assert.Equal(nonDefault.NetAttr, fromBytes.NetAttr);
        Assert.True(fromBytes.ComplexAttr.Imaginary == 0.0 && double.IsNegative(fromBytes.ComplexAttr.Imaginary));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("10.0.0.0")]
    [InlineData("10.0.0.0/")]
    [InlineData("/24")]
    [InlineData("10.0.0.0/8/16")]
    [InlineData("127.1/8")]
    [InlineData("10.1.2/24")]
    [InlineData("0177.0.0.0/8")]
    [InlineData("192.168.001.0/24")]
    [InlineData("2130706433/32")]
    [InlineData("10.0.0.0/33")]
    [InlineData("::/129")]
    [InlineData("10.0.0.0/-1")]
    [InlineData("10.0.0.0/+24")]
    [InlineData("10.0.0.0/08")]
    [InlineData("10.0.0.0/00")]
    [InlineData("[::1]/128")]
    [InlineData("SECRET_CIDR/24")]
    public void IPNetwork_invalid_inputs_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = Assert.Throws<FormatException>(() => S.Deserialize<IPNetwork>($"<IPNetwork>{invalid}</IPNetwork>"));
        if (invalid.Trim().Length > 0)
            Assert.DoesNotContain(invalid.Trim(), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IPNetwork_exceeding_max_length_is_rejected()
    {
        string oversized = "::" + new string('0', 64) + "/64";
        Assert.True(oversized.Length > 68);
        Assert.Throws<FormatException>(() => S.Deserialize<IPNetwork>($"<IPNetwork>{oversized}</IPNetwork>"));
    }

    // =========================================================================
    // 5. IPEndPoint
    // =========================================================================

    [Theory]
    [InlineData("0.0.0.0:0", "0.0.0.0:0")]
    [InlineData("127.0.0.1:80", "127.0.0.1:80")]
    [InlineData("192.168.1.1:65535", "192.168.1.1:65535")]
    [InlineData("  10.0.0.1:8080  ", "10.0.0.1:8080")]
    [InlineData("[::]:0", "[::]:0")]
    [InlineData("[::1]:443", "[::1]:443")]
    [InlineData("[2001:db8::1]:8080", "[2001:db8::1]:8080")]
    [InlineData("[fe80::1%1]:443", "[fe80::1%1]:443")]
    [InlineData("[::ffff:192.0.2.1]:80", "[::ffff:192.0.2.1]:80")]
    public void IPEndPoint_canonical_roundtrip(string input, string expectedCanonical)
    {
        IPEndPoint parsed = S.Deserialize<IPEndPoint>($"<IPEndPoint>{input}</IPEndPoint>")!;
        Assert.Equal(IPEndPoint.Parse(expectedCanonical), parsed);

        string wire = S.Serialize(parsed);
        Assert.Equal($"<IPEndPoint>{expectedCanonical}</IPEndPoint>", wire);
        Assert.Equal(parsed, S.Deserialize<IPEndPoint>(wire));
        Assert.Equal(parsed, S.Deserialize<IPEndPoint>(S.SerializeToUtf8Bytes(parsed)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("127.0.0.1")]
    [InlineData("[::1]")]
    [InlineData("::1")]
    [InlineData("::1:80")]
    [InlineData("[127.0.0.1]:80")]
    [InlineData("127.1:80")]
    [InlineData("10.1.2:80")]
    [InlineData("0177.0.0.1:80")]
    [InlineData("192.168.001.1:80")]
    [InlineData("2130706433:80")]
    [InlineData("127.0.0.1:080")]
    [InlineData("127.0.0.1:00")]
    [InlineData("127.0.0.1:+80")]
    [InlineData("127.0.0.1:-1")]
    [InlineData("127.0.0.1:65536")]
    [InlineData("127.0.0.1:")]
    [InlineData("[::1]:0x50")]
    [InlineData("[::1]:080")]
    [InlineData("SECRET_ENDPOINT:80")]
    public void IPEndPoint_invalid_inputs_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = Assert.Throws<FormatException>(() => S.Deserialize<IPEndPoint>($"<IPEndPoint>{invalid}</IPEndPoint>"));
        if (invalid.Trim().Length > 0)
            Assert.DoesNotContain(invalid.Trim(), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IPEndPoint_exceeding_max_length_is_rejected()
    {
        string oversized = "[::" + new string('0', 66) + "]:80";
        Assert.True(oversized.Length > 72);
        Assert.Throws<FormatException>(() => S.Deserialize<IPEndPoint>($"<IPEndPoint>{oversized}</IPEndPoint>"));
    }

    // =========================================================================
    // 6. TimeZoneInfo
    // =========================================================================

    [Fact]
    public void TimeZoneInfo_utc_and_system_zones_roundtrip()
    {
        string utcWire = S.Serialize(TimeZoneInfo.Utc);
        Assert.Equal("<TimeZoneInfo>UTC</TimeZoneInfo>", utcWire);
        Assert.Equal(TimeZoneInfo.Utc.Id, S.Deserialize<TimeZoneInfo>(utcWire)!.Id);
        Assert.Equal(TimeZoneInfo.Utc.Id, S.Deserialize<TimeZoneInfo>("<TimeZoneInfo>  UTC  </TimeZoneInfo>")!.Id);

        if (TimeZoneInfo.TryFindSystemTimeZoneById("America/New_York", out TimeZoneInfo? ny))
        {
            string nyWire = S.Serialize(ny);
            Assert.Equal($"<TimeZoneInfo>{ny.Id}</TimeZoneInfo>", nyWire);
            TimeZoneInfo back = S.Deserialize<TimeZoneInfo>(nyWire)!;
            Assert.Equal(ny.Id, back.Id);
            Assert.Equal(ny.BaseUtcOffset, back.BaseUtcOffset);
        }

        if (TimeZoneInfo.TryFindSystemTimeZoneById("Eastern Standard Time", out TimeZoneInfo? est))
        {
            TimeZoneInfo parsed = S.Deserialize<TimeZoneInfo>("<TimeZoneInfo>Eastern Standard Time</TimeZoneInfo>")!;
            Assert.Equal(est.Id, parsed.Id);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/UTC")]
    [InlineData("/etc/passwd")]
    [InlineData("UTC/")]
    [InlineData("../UTC")]
    [InlineData("America/../UTC")]
    [InlineData("..")]
    [InlineData("America//New_York")]
    [InlineData("America\\New_York")]
    [InlineData("UTC\tZone")]
    [InlineData("America/New_York\nExtra")]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("Secret/Fake_Zone_Token")]
    public void TimeZoneInfo_invalid_and_traversal_inputs_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = Assert.Throws<FormatException>(() => S.Deserialize<TimeZoneInfo>($"<TimeZoneInfo>{invalid}</TimeZoneInfo>"));
        if (invalid.Trim().Length > 0)
            Assert.DoesNotContain(invalid.Trim(), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TimeZoneInfo_exceeding_max_length_is_rejected()
    {
        string oversized = new('A', 129);
        Assert.Throws<FormatException>(() => S.Deserialize<TimeZoneInfo>($"<TimeZoneInfo>{oversized}</TimeZoneInfo>"));
    }

    // =========================================================================
    // 7. CultureInfo
    // =========================================================================

    [Fact]
    public void CultureInfo_invariant_empty_nil_and_predefined_cultures_roundtrip()
    {
        // InvariantCulture serializes as self-closing <CultureInfo /> and deserializes back to InvariantCulture.
        string invWire = S.Serialize(CultureInfo.InvariantCulture);
        Assert.Equal("<CultureInfo />", invWire);
        Assert.Equal(CultureInfo.InvariantCulture, S.Deserialize<CultureInfo>(invWire));
        Assert.Equal(CultureInfo.InvariantCulture, S.Deserialize<CultureInfo>("<CultureInfo></CultureInfo>"));

        // xsi:nil="true" deserializes as null (distinct from empty <CultureInfo />!).
        Assert.Null(S.Deserialize<CultureInfo>($"<CultureInfo xmlns:xsi=\"{XsiNs}\" xsi:nil=\"true\" />"));

        // Standard predefined BCP-47 tags.
        foreach (string tag in new[] { "en", "en-US", "fr-FR", "de-DE", "ja-JP", "zh-Hans-CN", "es-419" })
        {
            CultureInfo expected = CultureInfo.GetCultureInfo(tag, predefinedOnly: true);
            string wire = S.Serialize(expected);
            Assert.Equal($"<CultureInfo>{expected.Name}</CultureInfo>", wire);
            Assert.Equal(expected.Name, S.Deserialize<CultureInfo>(wire)!.Name);
            Assert.Equal(expected.Name, S.Deserialize<CultureInfo>(S.SerializeToUtf8Bytes(expected))!.Name);
        }

        // XML whitespace around valid tag trims cleanly.
        Assert.Equal("en-US", S.Deserialize<CultureInfo>("<CultureInfo> en-US </CultureInfo>")!.Name);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("-en")]
    [InlineData("en-")]
    [InlineData("en--US")]
    [InlineData("en_US")]
    [InlineData("en/US")]
    [InlineData("abcdefghi")]              // subtag length 9 > 8
    [InlineData("a-b-c-d-e-f-g-h-i")]      // 9 subtags > 8
    [InlineData("zz-ZZ")]                  // synthetic/unknown culture rejected by predefinedOnly: true
    [InlineData("x-custom")]               // private-use tag rejected (closes ICU predefinedOnly bypass)
    [InlineData("en-x-attacker")]          // private-use extension rejected (closes ICU cache DoS)
    [InlineData("en-u-ca-gregory")]        // Unicode extension rejected (closes ICU synthetic culture bypass)
    [InlineData("en-FAKE")]                // synthetic region rejected
    [InlineData("12-US")]                  // non-letter primary language subtag rejected
    [InlineData("zz-SECRET")]              // privacy check
    public void CultureInfo_invalid_or_synthetic_tags_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = Assert.Throws<FormatException>(() => S.Deserialize<CultureInfo>($"<CultureInfo>{invalid}</CultureInfo>"));
        if (invalid.Trim().Length > 0)
            Assert.DoesNotContain(invalid.Trim(), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CultureInfo_exceeding_max_length_is_rejected()
    {
        string oversized = string.Join('-', Enumerable.Repeat("abcdefgh", 10)); // 89 chars > 85
        Assert.True(oversized.Length > 85);
        Assert.Throws<FormatException>(() => S.Deserialize<CultureInfo>($"<CultureInfo>{oversized}</CultureInfo>"));
    }

    // =========================================================================
    // 8. Complex
    // =========================================================================

    [Fact]
    public void Complex_canonical_roundtrip_special_values_and_culture_invariance()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            // French culture uses ',' as decimal separator — XML codec must remain strictly invariant!
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");

            var normal = new Complex(1.5, -2.25);
            Assert.Equal("<Complex>1.5,-2.25</Complex>", S.Serialize(normal));
            Assert.Equal(normal, S.Deserialize<Complex>("<Complex>1.5,-2.25</Complex>"));
            Assert.Equal(normal, S.Deserialize<Complex>("<Complex> 1.5 , -2.25 </Complex>"));

            var zero = Complex.Zero;
            Assert.Equal("<Complex>0,0</Complex>", S.Serialize(zero));
            Assert.Equal(zero, S.Deserialize<Complex>("<Complex>0,0</Complex>"));

            var infs = new Complex(double.PositiveInfinity, double.NegativeInfinity);
            Assert.Equal("<Complex>INF,-INF</Complex>", S.Serialize(infs));
            Assert.Equal(infs, S.Deserialize<Complex>("<Complex>INF,-INF</Complex>"));

            var nanNegZero = new Complex(double.NaN, -0.0);
            Assert.Equal("<Complex>NaN,-0</Complex>", S.Serialize(nanNegZero));
            Complex backNanNegZero = S.Deserialize<Complex>("<Complex>NaN,-0</Complex>");
            Assert.True(double.IsNaN(backNanNegZero.Real));
            Assert.True(backNanNegZero.Imaginary == 0.0 && double.IsNegative(backNanNegZero.Imaginary));

            var negZeroBoth = new Complex(-0.0, -0.0);
            Assert.Equal("<Complex>-0,-0</Complex>", S.Serialize(negZeroBoth));
            Complex backNegZero = S.Deserialize<Complex>(S.SerializeToUtf8Bytes(negZeroBoth));
            Assert.True(backNegZero.Real == 0.0 && double.IsNegative(backNegZero.Real));
            Assert.True(backNegZero.Imaginary == 0.0 && double.IsNegative(backNegZero.Imaginary));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1.5")]
    [InlineData(",")]
    [InlineData("1.5,")]
    [InlineData(",2.5")]
    [InlineData("1.5,2.5,3.5")]
    [InlineData("(1.5, 2.5)")]
    [InlineData("Infinity,0")]
    [InlineData("0,-Infinity")]
    [InlineData("inf,0")]
    [InlineData("nan,0")]
    [InlineData("SECRET_COMPLEX,1.0")]
    public void Complex_invalid_inputs_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = Assert.Throws<FormatException>(() => S.Deserialize<Complex>($"<Complex>{invalid}</Complex>"));
        if (invalid.Trim().Length > 0)
            Assert.DoesNotContain(invalid.Trim(), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Complex_exceeding_max_length_is_rejected()
    {
        string oversized = new string('1', 65) + "," + new string('2', 65);
        Assert.True(oversized.Length > 128);
        Assert.Throws<FormatException>(() => S.Deserialize<Complex>($"<Complex>{oversized}</Complex>"));
    }

    // =========================================================================
    // 9. ArraySegment<byte>
    // =========================================================================

    [Theory]
    [InlineData("", "")]
    [InlineData("f", "Zg==")]
    [InlineData("fo", "Zm8=")]
    [InlineData("foo", "Zm9v")]
    [InlineData("foob", "Zm9vYg==")]
    [InlineData("fooba", "Zm9vYmE=")]
    [InlineData("foobar", "Zm9vYmFy")]
    public void ArraySegmentByte_rfc4648_vectors_and_slices_roundtrip(string text, string base64)
    {
        byte[] backing = Encoding.ASCII.GetBytes("!" + text + "?");
        var seg = new ArraySegment<byte>(backing, 1, text.Length);

        string wire = S.Serialize(seg);
        var elem = XElement.Parse(wire);
        Assert.Equal("ArraySegment", elem.Name.LocalName);
        Assert.Equal(base64, elem.Value);
        Assert.Empty(elem.Elements());

        ArraySegment<byte> back = S.Deserialize<ArraySegment<byte>>(wire);
        Assert.NotNull(back.Array);
        Assert.Equal(Encoding.ASCII.GetBytes(text), back.ToArray());
        Assert.Equal(Encoding.ASCII.GetBytes("!" + text + "?"), backing);

        ArraySegment<byte> backBytes = S.Deserialize<ArraySegment<byte>>(S.SerializeToUtf8Bytes(seg));
        Assert.NotNull(backBytes.Array);
        Assert.Equal(Encoding.ASCII.GetBytes(text), backBytes.ToArray());
    }

    [Fact]
    public void ArraySegmentByte_default_empty_whitespace_and_nullable_semantics()
    {
        // default(ArraySegment<byte>) has Array == null -> omits under WhenWritingDefault, writes <Seg /> under Never.
        var defaultDto = new ArraySegmentDto();
        var omitOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        Assert.Equal("<ArraySegmentDto />", S.Serialize(defaultDto, omitOpts));
        var defaultDoc = XElement.Parse(S.Serialize(defaultDto));
        Assert.NotNull(defaultDoc.Element("Seg"));
        Assert.Equal("", defaultDoc.Element("Seg")!.Value);
        Assert.Equal("true", (string?)defaultDoc.Element("Opt")!.Attribute(XName.Get("nil", XsiNs)));

        // new ArraySegment<byte>([]) has Array != null -> IsDefault == false -> written as <Seg /> even under WhenWritingDefault!
        var emptyNonDefaultDto = new ArraySegmentDto { Seg = new ArraySegment<byte>([]) };
        Assert.Equal("<ArraySegmentDto><Seg /></ArraySegmentDto>", S.Serialize(emptyNonDefaultDto, omitOpts));

        // Empty <Seg /> reads as new ArraySegment<byte>([]) with non-null Array.
        ArraySegmentDto parsed = S.Deserialize<ArraySegmentDto>("<ArraySegmentDto><Seg /><Opt /></ArraySegmentDto>")!;
        Assert.NotNull(parsed.Seg.Array);
        Assert.Equal(0, parsed.Seg.Count);
        Assert.True(parsed.Opt.HasValue);
        Assert.NotNull(parsed.Opt.Value.Array);
        Assert.Equal(0, parsed.Opt.Value.Count);

        // XML whitespace inside Base64 is accepted.
        ArraySegment<byte> spaced = S.Deserialize<ArraySegment<byte>>("<ArraySegment> Z m\r\n9\tv </ArraySegment>");
        Assert.Equal("foo"u8.ToArray(), spaced.ToArray());
        ArraySegment<byte> wsOnly = S.Deserialize<ArraySegment<byte>>("<ArraySegment> \t\r\n </ArraySegment>");
        Assert.NotNull(wsOnly.Array);
        Assert.Equal(0, wsOnly.Count);

        // xsi:nil on non-nullable throws, on nullable returns null.
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ArraySegment<byte>>($"<ArraySegment xmlns:xsi=\"{XsiNs}\" xsi:nil=\"true\" />"));
        Assert.Null(S.Deserialize<ArraySegment<byte>?>($"<ArraySegment xmlns:xsi=\"{XsiNs}\" xsi:nil=\"true\" />"));

        // [XmlText] nullable empty payload rejects write (matching Memory<byte>?), while null round-trips cleanly.
        Assert.Null(S.Deserialize<NullableArraySegmentText>("<NullableArraySegmentText />")!.Data);
        Assert.Throws<XmlProcessingException>(() => S.Serialize(new NullableArraySegmentText { Data = new ArraySegment<byte>([]) }));
        Assert.Equal("<NullableArraySegmentText>Zm9v</NullableArraySegmentText>", S.Serialize(new NullableArraySegmentText { Data = new ArraySegment<byte>("foo"u8.ToArray()) }));
    }

    [Theory]
    [InlineData("Zh==")]       // Non-zero 4-bit unused padding (RFC 4648 §3.5)
    [InlineData("Zm9=")]       // Non-zero 2-bit unused padding (RFC 4648 §3.5)
    [InlineData("AB==")]       // Non-zero 4-bit unused padding
    [InlineData("AAB=")]       // Non-zero 2-bit unused padding
    [InlineData("A")]
    [InlineData("AA")]
    [InlineData("AAA")]
    [InlineData("A===")]
    [InlineData("====")]
    [InlineData("Zg=Z")]
    [InlineData("Zg==Zg==")]
    [InlineData("Zm9v!")]
    [InlineData("Zg==\u00A0")] // Non-XML whitespace NBSP
    [InlineData("SECRET_BAD_BASE64!")]
    public void ArraySegmentByte_noncanonical_pad_bits_and_malformed_base64_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = Assert.Throws<FormatException>(() => S.Deserialize<ArraySegment<byte>>($"<ArraySegment>{invalid}</ArraySegment>"));
        if (invalid.Trim().Length > 0)
            Assert.DoesNotContain(invalid.Trim(), ex.Message, StringComparison.Ordinal);
    }

    // =========================================================================
    // 10. Full Cross-Cutting Integration (Sync, Async, Pipe, Collections,
    //     Attributes, ReferenceHandler, Capabilities, DOM, Editions)
    // =========================================================================

    [Fact]
    public async Task All_nine_modern_bcl_scalars_roundtrip_sync_async_pipe_and_collections()
    {
        var original = new AllModernScalarsDto
        {
            Big = BigInteger.Parse("-1234567890123456789012345678901234567890", CultureInfo.InvariantCulture),
            BigAttr = BigInteger.Parse("987654321098765432109876543210", CultureInfo.InvariantCulture),
            BigOpt = BigInteger.Zero,
            Symbol = new Rune(0x1F680), // 🚀
            SpaceRune = new Rune(' '),
            RuneAttr = new Rune('\t'),
            RuneOpt = new Rune('<'),
            Ip = IPAddress.Loopback,
            IpAttr = IPAddress.Parse("2001:db8::1"),
            IpNull = null,
            Net = new IPNetwork(IPAddress.Parse("192.168.10.0"), 24),
            NetAttr = new IPNetwork(IPAddress.Parse("2001:db8::"), 32),
            NetOpt = default(IPNetwork),
            Endpoint = new IPEndPoint(IPAddress.Parse("10.0.0.5"), 8443),
            EndpointAttr = new IPEndPoint(IPAddress.IPv6Loopback, 443),
            Zone = TimeZoneInfo.Utc,
            ZoneAttr = TimeZoneInfo.Utc,
            Culture = CultureInfo.GetCultureInfo("en-US", predefinedOnly: true),
            InvariantCulture = CultureInfo.InvariantCulture,
            CultureAttr = CultureInfo.InvariantCulture,
            CultureNull = null,
            Complex = new Complex(3.25, -7.5),
            ComplexAttr = new Complex(double.NaN, double.NegativeInfinity),
            ComplexOpt = Complex.Zero,
            Segment = new ArraySegment<byte>("hello-world"u8.ToArray(), 6, 5),
            SegmentAttr = new ArraySegment<byte>("abc"u8.ToArray()),
            SegmentEmpty = new ArraySegment<byte>([]),
            SegmentOpt = null,
            IpList = [IPAddress.Loopback, IPAddress.IPv6Loopback],
            NetDict = new Dictionary<string, IPNetwork>(StringComparer.Ordinal)
            {
                ["v4"] = new IPNetwork(IPAddress.Parse("10.0.0.0"), 8),
                ["v6"] = new IPNetwork(IPAddress.Parse("fe80::"), 10),
            },
            ComplexDict = new Dictionary<string, Complex>(StringComparer.Ordinal)
            {
                ["a"] = new Complex(1.0, 2.0),
                ["b"] = new Complex(-0.0, double.PositiveInfinity),
            },
            BigList = [BigInteger.Zero, BigInteger.Parse("1000000000000000000000000000000", CultureInfo.InvariantCulture)],
        };

        void AssertEqualDto(AllModernScalarsDto actual)
        {
            Assert.Equal(original.Big, actual.Big);
            Assert.Equal(original.BigAttr, actual.BigAttr);
            Assert.Equal(original.BigOpt, actual.BigOpt);
            Assert.Equal(original.Symbol, actual.Symbol);
            Assert.Equal(original.SpaceRune, actual.SpaceRune);
            Assert.Equal(original.RuneAttr, actual.RuneAttr);
            Assert.Equal(original.RuneOpt, actual.RuneOpt);
            Assert.Equal(original.Ip, actual.Ip);
            Assert.Equal(original.IpAttr, actual.IpAttr);
            Assert.Null(actual.IpNull);
            Assert.Equal(original.Net, actual.Net);
            Assert.Equal(original.NetAttr, actual.NetAttr);
            Assert.Equal(original.NetOpt, actual.NetOpt);
            Assert.Equal(original.Endpoint, actual.Endpoint);
            Assert.Equal(original.EndpointAttr, actual.EndpointAttr);
            Assert.Equal(original.Zone!.Id, actual.Zone!.Id);
            Assert.Equal(original.ZoneAttr!.Id, actual.ZoneAttr!.Id);
            Assert.Equal(original.Culture!.Name, actual.Culture!.Name);
            Assert.Equal(CultureInfo.InvariantCulture, actual.InvariantCulture);
            Assert.Equal(CultureInfo.InvariantCulture, actual.CultureAttr);
            Assert.Null(actual.CultureNull);
            Assert.Equal(original.Complex, actual.Complex);
            Assert.True(double.IsNaN(actual.ComplexAttr.Real));
            Assert.Equal(double.NegativeInfinity, actual.ComplexAttr.Imaginary);
            Assert.Equal(original.ComplexOpt, actual.ComplexOpt);
            Assert.Equal("world"u8.ToArray(), actual.Segment.ToArray());
            Assert.Equal("abc"u8.ToArray(), actual.SegmentAttr.ToArray());
            Assert.NotNull(actual.SegmentEmpty.Array);
            Assert.Equal(0, actual.SegmentEmpty.Count);
            Assert.Null(actual.SegmentOpt);
            Assert.Equal(original.IpList, actual.IpList);
            Assert.Equal(original.NetDict, actual.NetDict);
            Assert.Equal(original.ComplexDict["a"], actual.ComplexDict!["a"]);
            Assert.True(actual.ComplexDict["b"].Real == 0.0 && double.IsNegative(actual.ComplexDict["b"].Real));
            Assert.Equal(double.PositiveInfinity, actual.ComplexDict["b"].Imaginary);
            Assert.Equal(original.BigList, actual.BigList);
        }

        // 1. Sync string (UTF-16 writer/reader)
        string xml = S.Serialize(original);
        AssertEqualDto(S.Deserialize<AllModernScalarsDto>(xml)!);

        // 2. Sync UTF-8 bytes (CoreUtf8XmlWriter + XmlByteReader)
        byte[] utf8 = S.SerializeToUtf8Bytes(original);
        AssertEqualDto(S.Deserialize<AllModernScalarsDto>(utf8)!);

        // 3. Sync indented
        var indented = new XmlSerializerOptions { WriteIndented = true };
        AssertEqualDto(S.Deserialize<AllModernScalarsDto>(S.Serialize(original, indented), indented)!);
        AssertEqualDto(S.Deserialize<AllModernScalarsDto>(S.SerializeToUtf8Bytes(original, indented), indented)!);

        // 4. Async Stream
        using (var ms = new MemoryStream())
        {
            await S.SerializeAsync(ms, original);
            ms.Position = 0;
            AssertEqualDto((await S.DeserializeAsync<AllModernScalarsDto>(ms))!);
        }

        // 5. Async PipeWriter / PipeReader
        var pipe = new Pipe();
        await S.SerializeAsync(pipe.Writer, original);
        await pipe.Writer.CompleteAsync();
        AssertEqualDto((await S.DeserializeAsync<AllModernScalarsDto>(pipe.Reader))!);
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public void Capabilities_and_reference_preservation_support_all_nine_scalars()
    {
        Type[] scalarTypes =
        [
            typeof(BigInteger), typeof(BigInteger?),
            typeof(Rune), typeof(Rune?),
            typeof(IPAddress),
            typeof(IPNetwork), typeof(IPNetwork?),
            typeof(IPEndPoint),
            typeof(TimeZoneInfo),
            typeof(CultureInfo),
            typeof(Complex), typeof(Complex?),
            typeof(ArraySegment<byte>), typeof(ArraySegment<byte>?),
        ];

        var fourthEd = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        foreach (Type t in scalarTypes)
        {
            Assert.True(S.CanSerialize(t), $"CanSerialize failed for {t}");
            Assert.True(S.CanDeserialize(t), $"CanDeserialize failed for {t}");
            Assert.True(S.CanDeserializeAsync(t), $"CanDeserializeAsync failed for {t}");
            Assert.True(S.CanSerialize(t, fourthEd), $"CanSerialize (4e) failed for {t}");
            Assert.True(S.CanDeserialize(t, fourthEd), $"CanDeserialize (4e) failed for {t}");
        }

        // Reference preservation with hashed collections and shared node containing modern scalars.
        var refOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        var shared = new SharedScalarNode
        {
            Ip = IPAddress.Loopback,
            Net = new IPNetwork(IPAddress.Parse("10.0.0.0"), 8),
            Endpoint = new IPEndPoint(IPAddress.Loopback, 8080),
            Zone = TimeZoneInfo.Utc,
            Culture = CultureInfo.GetCultureInfo("en-US", predefinedOnly: true),
            Big = BigInteger.Parse("123456789012345678901234567890", CultureInfo.InvariantCulture),
            Symbol = new Rune('Z'),
            Complex = new Complex(1.0, -2.0),
            Segment = new ArraySegment<byte>("xyz"u8.ToArray()),
            IpSet = [IPAddress.Loopback, IPAddress.IPv6Loopback],
            BigSet = [BigInteger.One, BigInteger.MinusOne],
        };
        var graph = new SharedGraph { First = shared, Second = shared };
        string refWire = S.Serialize(graph, refOpts);
        SharedGraph restored = S.Deserialize<SharedGraph>(refWire, refOpts)!;
        Assert.Same(restored.First, restored.Second);
        Assert.Equal(shared.Ip, restored.First!.Ip);
        Assert.Equal(shared.Net, restored.First.Net);
        Assert.Equal(shared.Endpoint, restored.First.Endpoint);
        Assert.Equal(shared.Zone.Id, restored.First.Zone!.Id);
        Assert.Equal(shared.Culture.Name, restored.First.Culture!.Name);
        Assert.Equal(shared.Big, restored.First.Big);
        Assert.Equal(shared.Symbol, restored.First.Symbol);
        Assert.Equal(shared.Complex, restored.First.Complex);
        Assert.Equal("xyz"u8.ToArray(), restored.First.Segment.ToArray());
        Assert.Contains(IPAddress.Loopback, restored.First.IpSet!);
        Assert.Contains(IPAddress.IPv6Loopback, restored.First.IpSet!);
    }

    [Fact]
    public void XmlElementView_GetValue_parses_all_nine_modern_scalars()
    {
        byte[] xml = """
            <Root>
              <Big>-987654321098765432109876543210</Big>
              <R>😀</R>
              <Ip>192.0.2.10</Ip>
              <Net>198.51.100.0/24</Net>
              <Ep>[::1]:9000</Ep>
              <Tz>UTC</Tz>
              <Cul>fr-FR</Cul>
              <Inv />
              <Cx>2.5,-3.5</Cx>
              <Seg>Zm9v</Seg>
            </Root>
            """u8.ToArray();

        using XmlDocument doc = XmlDocument.Parse(xml);
        XmlElementView root = doc.RootElement;
        Assert.Equal(BigInteger.Parse("-987654321098765432109876543210", CultureInfo.InvariantCulture), root.Element("Big")!.Value.GetValue<BigInteger>());
        Assert.Equal(new Rune(0x1F600), root.Element("R")!.Value.GetValue<Rune>());
        Assert.Equal(IPAddress.Parse("192.0.2.10"), root.Element("Ip")!.Value.GetValue<IPAddress>());
        Assert.Equal(IPNetwork.Parse("198.51.100.0/24"), root.Element("Net")!.Value.GetValue<IPNetwork>());
        Assert.Equal(IPEndPoint.Parse("[::1]:9000"), root.Element("Ep")!.Value.GetValue<IPEndPoint>());
        Assert.Equal(TimeZoneInfo.Utc.Id, root.Element("Tz")!.Value.GetValue<TimeZoneInfo>()!.Id);
        Assert.Equal("fr-FR", root.Element("Cul")!.Value.GetValue<CultureInfo>()!.Name);
        Assert.Equal(CultureInfo.InvariantCulture, root.Element("Inv")!.Value.GetValue<CultureInfo>());
        Assert.Equal(new Complex(2.5, -3.5), root.Element("Cx")!.Value.GetValue<Complex>());
        Assert.Equal("foo"u8.ToArray(), root.Element("Seg")!.Value.GetValue<ArraySegment<byte>>().ToArray());
    }

    // ---- Test models ----

    public sealed class RuneDto
    {
        public Rune Elem { get; set; }
        [XmlAttribute("Attr")] public Rune Attr { get; set; }
        public Rune? Optional { get; set; }
    }

    public sealed class RuneDefaultDto
    {
        public Rune Elem { get; set; }
        [XmlAttribute("Attr")] public Rune Attr { get; set; }
    }

    public sealed class NetworkAndComplexDto
    {
        public IPNetwork Net { get; set; }
        public Complex Value { get; set; }
        [XmlAttribute("NetAttr")] public IPNetwork NetAttr { get; set; }
        [XmlAttribute("ComplexAttr")] public Complex ComplexAttr { get; set; }
    }

    public sealed class ArraySegmentDto
    {
        public ArraySegment<byte> Seg { get; set; }
        public ArraySegment<byte>? Opt { get; set; }
    }

    public sealed class NullableArraySegmentText
    {
        [XmlText] public ArraySegment<byte>? Data { get; set; }
    }

    public sealed class AllModernScalarsDto
    {
        public BigInteger Big { get; set; }
        [XmlAttribute("BigAttr")] public BigInteger BigAttr { get; set; }
        public BigInteger? BigOpt { get; set; }

        public Rune Symbol { get; set; }
        public Rune SpaceRune { get; set; }
        [XmlAttribute("RuneAttr")] public Rune RuneAttr { get; set; }
        public Rune? RuneOpt { get; set; }

        public IPAddress? Ip { get; set; }
        [XmlAttribute("IpAttr")] public IPAddress? IpAttr { get; set; }
        public IPAddress? IpNull { get; set; }

        public IPNetwork Net { get; set; }
        [XmlAttribute("NetAttr")] public IPNetwork NetAttr { get; set; }
        public IPNetwork? NetOpt { get; set; }

        public IPEndPoint? Endpoint { get; set; }
        [XmlAttribute("EndpointAttr")] public IPEndPoint? EndpointAttr { get; set; }

        public TimeZoneInfo? Zone { get; set; }
        [XmlAttribute("ZoneAttr")] public TimeZoneInfo? ZoneAttr { get; set; }

        public CultureInfo? Culture { get; set; }
        public CultureInfo? InvariantCulture { get; set; }
        [XmlAttribute("CultureAttr")] public CultureInfo? CultureAttr { get; set; }
        public CultureInfo? CultureNull { get; set; }

        public Complex Complex { get; set; }
        [XmlAttribute("ComplexAttr")] public Complex ComplexAttr { get; set; }
        public Complex? ComplexOpt { get; set; }

        public ArraySegment<byte> Segment { get; set; }
        [XmlAttribute("SegmentAttr")] public ArraySegment<byte> SegmentAttr { get; set; }
        public ArraySegment<byte> SegmentEmpty { get; set; }
        public ArraySegment<byte>? SegmentOpt { get; set; }

        public List<IPAddress>? IpList { get; set; }
        public Dictionary<string, IPNetwork>? NetDict { get; set; }
        public Dictionary<string, Complex>? ComplexDict { get; set; }
        public List<BigInteger>? BigList { get; set; }
    }

    public sealed class SharedScalarNode
    {
        public IPAddress? Ip { get; set; }
        public IPNetwork Net { get; set; }
        public IPEndPoint? Endpoint { get; set; }
        public TimeZoneInfo? Zone { get; set; }
        public CultureInfo? Culture { get; set; }
        public BigInteger Big { get; set; }
        public Rune Symbol { get; set; }
        public Complex Complex { get; set; }
        public ArraySegment<byte> Segment { get; set; }
        public HashSet<IPAddress>? IpSet { get; set; }
        public HashSet<BigInteger>? BigSet { get; set; }
    }

    public sealed class SharedGraph
    {
        public SharedScalarNode? First { get; set; }
        public SharedScalarNode? Second { get; set; }
    }
}
