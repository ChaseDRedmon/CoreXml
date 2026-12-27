using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Numerics;
using System.Text;
using System.Xml.Linq;
using CoreXml;
using CoreXml.Dom;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ModernBclScalarsTests
{
    private const string XsiNs = "http://www.w3.org/2001/XMLSchema-instance";
    [TestCase("0","0")]
    [TestCase("-0","0")]
    [TestCase("+0","0")]
    [TestCase("+00000","0")]
    [TestCase("-00000","0")]
    [TestCase("1","1")]
    [TestCase("-1","-1")]
    [TestCase("+42","42")]
    [TestCase("-00042","-42")]
    [TestCase("  \t\r\n 1234567890123456789012345678901234567890 \r\n ","1234567890123456789012345678901234567890")]
    [TestCase(" -999999999999999999999999999999999999999999999999999 ","-999999999999999999999999999999999999999999999999999")]
    public void BigInteger_canonical_roundtrip_and_lexical_normalization(string input, string expectedCanonical)
    {
        BigInteger parsed = S.Deserialize<BigInteger>($"<BigInteger>{input}</BigInteger>");
        parsed.ShouldBe(BigInteger.Parse(expectedCanonical, CultureInfo.InvariantCulture));

        string wire = S.Serialize(parsed);
        wire.ShouldBe($"<BigInteger>{expectedCanonical}</BigInteger>");
        S.Deserialize<BigInteger>(wire).ShouldBe(parsed);
        S.Deserialize<BigInteger>(S.SerializeToUtf8Bytes(parsed)).ShouldBe(parsed);
    }

    [Test]
    public void BigInteger_exact_dos_bounds_accept_limits_and_reject_oversized()
    {
        // Exactly 10,000 significant digits (positive & negative) succeeds.
        string maxSig = new('9', 10_000);
        BigInteger bigPos = S.Deserialize<BigInteger>($"<BigInteger>{maxSig}</BigInteger>");
        XElement.Parse(S.Serialize(bigPos)).Value.ShouldBe(maxSig);

        BigInteger bigNeg = S.Deserialize<BigInteger>($"<BigInteger>-{maxSig}</BigInteger>");
        XElement.Parse(S.Serialize(bigNeg)).Value.ShouldBe("-" + maxSig);

        // Exactly 16,384 raw chars with 10,000 significant digits succeeds.
        string paddedMax = "-" + new string('0', 6_383) + maxSig;
        paddedMax.Length.ShouldBe(16_384);
        S.Deserialize<BigInteger>($"<BigInteger>{paddedMax}</BigInteger>").ShouldBe(bigNeg);

        // Exactly 16,384 zeros succeeds as BigInteger.Zero without invoking quadratic BigInteger parsing.
        string allZerosMax = new('0', 16_384);
        S.Deserialize<BigInteger>($"<BigInteger>{allZerosMax}</BigInteger>").ShouldBe(BigInteger.Zero);

        // Exceeding 16,384 raw chars is rejected BEFORE BigInteger.TryParse.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>{new string('0', 16_385)}</BigInteger>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>{new string(' ', 16_384)}1</BigInteger>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>-{new string('0', 6_384)}{maxSig}</BigInteger>"));

        // Exceeding 10,000 significant digits is rejected BEFORE BigInteger.TryParse.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>{new string('9', 10_001)}</BigInteger>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>-{new string('1', 10_001)}</BigInteger>"));
    }
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("+")]
    [TestCase("-")]
    [TestCase("12.34")]
    [TestCase("1e5")]
    [TestCase("1_000")]
    [TestCase("1,000")]
    [TestCase("12 34")]
    [TestCase("--5")]
    [TestCase("++5")]
    [TestCase("\u0661\u0662\u0663")] // Arabic-Indic digits
    [TestCase("\uFF11\uFF12\uFF13")] // Fullwidth digits
    [TestCase("SECRET_BIGINT_999")]
    public void BigInteger_invalid_lexicals_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<BigInteger>($"<BigInteger>{invalid}</BigInteger>"));
        if (invalid.Trim().Length > 0)
            ex.Message.ShouldNotContain(invalid.Trim(),Shouldly.Case.Sensitive);
    }
    [TestCase(0x41)]      // 'A'
    [TestCase(0x20)]      // ' ' (space - must not trim!)
    [TestCase(0x09)]      // '\t'
    [TestCase(0x0A)]      // '\n'
    [TestCase(0x0D)]      // '\r'
    [TestCase(0x3C)]      // '<'
    [TestCase(0x3E)]      // '>'
    [TestCase(0x26)]      // '&'
    [TestCase(0x22)]      // '"'
    [TestCase(0x27)]      // '\''
    [TestCase(0x00E9)]    // 'é'
    [TestCase(0x4E2D)]    // '中'
    [TestCase(0xFFFD)]    // U+FFFD replacement char (highest valid BMP XML 1.0 char)
    [TestCase(0x1F600)]   // 😀 (supplementary plane surrogate pair)
    [TestCase(0x10FFFF)]  // Maximum Unicode scalar value
    public async Task Rune_valid_xml10_scalars_roundtrip_sync_and_async_element_and_attribute(int scalarValue)
    {
        var rune = new Rune(scalarValue);

        // Root scalar sync string & UTF-8 bytes
        string rootXml = S.Serialize(rune);
        S.Deserialize<Rune>(rootXml).ShouldBe(rune);
        S.Deserialize<Rune>(S.SerializeToUtf8Bytes(rune)).ShouldBe(rune);

        // DTO with element, attribute, and nullable element
        var dto = new RuneDto { Elem = rune, Attr = rune, Optional = rune };
        string dtoXml = S.Serialize(dto);
        RuneDto roundTripped = S.Deserialize<RuneDto>(dtoXml)!;
        roundTripped.Elem.ShouldBe(rune);
        roundTripped.Attr.ShouldBe(rune);
        roundTripped.Optional.ShouldBe(rune);

        // UTF-8 byte reader path
        byte[] dtoUtf8 = S.SerializeToUtf8Bytes(dto);
        RuneDto fromBytes = S.Deserialize<RuneDto>(dtoUtf8)!;
        fromBytes.Elem.ShouldBe(rune);
        fromBytes.Attr.ShouldBe(rune);
        fromBytes.Optional.ShouldBe(rune);

        // Async Stream + PipeReader/PipeWriter path
        using var ms = new MemoryStream();
        await S.SerializeAsync(ms, dto);
        ms.Position = 0;
        RuneDto fromAsync = (await S.DeserializeAsync<RuneDto>(ms))!;
        fromAsync.Elem.ShouldBe(rune);
        fromAsync.Attr.ShouldBe(rune);
        fromAsync.Optional.ShouldBe(rune);
    }
    [TestCase(0x00)]
    [TestCase(0x01)]
    [TestCase(0x08)]
    [TestCase(0x0B)]
    [TestCase(0x0C)]
    [TestCase(0x0E)]
    [TestCase(0x1F)]
    [TestCase(0xFFFE)]
    [TestCase(0xFFFF)]
    public void Rune_disallowed_xml10_codepoints_throw_on_write_and_read(int disallowedScalar)
    {
        var rune = new Rune(disallowedScalar);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(rune));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(rune));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new RuneDto { Elem = rune, Attr = new Rune('A') }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new RuneDto { Elem = new Rune('A'), Attr = rune }));

        // Direct Scalar.Parse rejects XML 1.0 illegal code points even if passed in memory.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Scalar.Parse<Rune>(rune.ToString()));

        // XML 1.1 permits char refs U+0001..U+001F in markup, but Rune codec still rejects XML 1.0 disallowed code points.
        if (disallowedScalar is >= 0x01 and <= 0x1F)
        {
            var xml11 = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
            string xml = $"<?xml version=\"1.1\"?><Rune>&#x{disallowedScalar:X};</Rune>";
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<Rune>(xml, xml11));
        }
    }

    [Test]
    public void Rune_default_omits_under_WhenWritingDefault_and_throws_without_it()
    {
        var dto = new RuneDefaultDto(); // Elem = default(Rune) (U+0000), Attr = default(Rune)
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(dto));

        var omitOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        string wire = S.Serialize(dto, omitOpts);
        wire.ShouldBe("<RuneDefaultDto />");

        // Space is NOT default and MUST be emitted under WhenWritingDefault.
        var spaceDto = new RuneDefaultDto { Elem = new Rune(' '), Attr = new Rune('\t') };
        string spaceWire = S.Serialize(spaceDto, omitOpts);
        RuneDefaultDto back = S.Deserialize<RuneDefaultDto>(spaceWire, omitOpts)!;
        back.Elem.ShouldBe(new Rune(' '));
        back.Attr.ShouldBe(new Rune('\t'));
    }
    [TestCase("")]
    [TestCase("AB")]
    [TestCase(" A ")]
    [TestCase("  ")]
    [TestCase("\t\t")]
    [TestCase("\U0001F600\U0001F601")]
    [TestCase("SECRET_RUNE_BAD")]
    public void Rune_invalid_or_multi_scalar_lexicals_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<Rune>($"<Rune>{invalid}</Rune>"));
        if (invalid.Trim().Length > 0)
            ex.Message.ShouldNotContain(invalid.Trim(),Shouldly.Case.Sensitive);
    }

    [Test]
    public void Rune_nullable_and_dom_preserve_whitespace_scalar()
    {
        Scalar.Parse<Rune?>(" ").ShouldBe(new Rune(' '));
        Scalar.Parse<Rune?>("").ShouldBeNull();
        S.Deserialize<Rune?>("<Rune> </Rune>").ShouldBe(new Rune(' '));
        S.Deserialize<Rune?>($"<Rune xmlns:xsi=\"{XsiNs}\" xsi:nil=\"true\" />").ShouldBeNull();

        using XmlDocument doc = XmlDocument.Parse("<Root attr=\" \"><Val>\t</Val></Root>"u8);
        doc.RootElement.Element("Val")!.Value.GetValue<Rune>().ShouldBe(new Rune('\t'));
        doc.RootElement.Element("Val")!.Value.GetValue<Rune?>().ShouldBe(new Rune('\t'));
        doc.RootElement.Attribute("attr")!.Value.GetValue<Rune>().ShouldBe(new Rune(' '));
    }
    [TestCase("0.0.0.0","0.0.0.0")]
    [TestCase("127.0.0.1","127.0.0.1")]
    [TestCase("192.168.1.42","192.168.1.42")]
    [TestCase("255.255.255.255","255.255.255.255")]
    [TestCase("  10.20.30.40  ","10.20.30.40")]
    [TestCase("::","::")]
    [TestCase("::1","::1")]
    [TestCase("2001:db8::1","2001:db8::1")]
    [TestCase("2001:0db8:0000:0000:0000:0000:0000:0001","2001:db8::1")]
    [TestCase("2001:DB8::1","2001:db8::1")]
    [TestCase("::ffff:192.0.2.1","::ffff:192.0.2.1")]
    [TestCase("fe80::1%1","fe80::1%1")]
    [TestCase("fe80::1%0","fe80::1")]
    public void IPAddress_canonical_roundtrip(string input, string expectedCanonical)
    {
        IPAddress parsed = S.Deserialize<IPAddress>($"<IPAddress>{input}</IPAddress>")!;
        parsed.ShouldBe(IPAddress.Parse(expectedCanonical));

        string wire = S.Serialize(parsed);
        wire.ShouldBe($"<IPAddress>{expectedCanonical}</IPAddress>");
        S.Deserialize<IPAddress>(wire).ShouldBe(parsed);
        S.Deserialize<IPAddress>(S.SerializeToUtf8Bytes(parsed)).ShouldBe(parsed);
    }

    [Test]
    public void IPAddress_readonly_singletons_serialize_and_report_capabilities()
    {
        IPAddress[] singletons = [IPAddress.Any, IPAddress.Loopback, IPAddress.Broadcast, IPAddress.IPv6Any, IPAddress.IPv6Loopback];
        foreach (IPAddress ip in singletons)
        {
            S.CanSerialize(typeof(IPAddress), ip.GetType()).ShouldBeTrue();
            string wire = S.Serialize(ip);
            S.Deserialize<IPAddress>(wire).ShouldBe(ip);
            S.Deserialize<IPAddress>(S.SerializeToUtf8Bytes(ip)).ShouldBe(ip);
        }
    }
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("127.1")]
    [TestCase("10.1.2")]
    [TestCase("0177.0.0.1")]
    [TestCase("2130706433")]
    [TestCase("192.168.001.1")]
    [TestCase("192.168.01.1")]
    [TestCase("192.168.00.1")]
    [TestCase("0x7f000001")]
    [TestCase("0x7f.0.0.1")]
    [TestCase("256.0.0.1")]
    [TestCase("1.2.3.4.5")]
    [TestCase("1.2.3.")]
    [TestCase(".1.2.3")]
    [TestCase("+1.2.3.4")]
    [TestCase("-1.2.3.4")]
    [TestCase("[::1]")]
    [TestCase("[::1]:80")]
    [TestCase("[::1]:0x50")]
    [TestCase("127.0.0.1:80")]
    [TestCase("::ffff:192.168.001.1")]
    [TestCase("::ffff:127.1")]
    [TestCase("fe80::1%")]
    [TestCase("fe80::1%01")]
    [TestCase("fe80::1%99999999999")]
    [TestCase("fe80::1%nonexistent_zone")]
    [TestCase("fe80::1%a b")]
    [TestCase("fe80::1%a/b")]
    [TestCase("fe80::1%aaaaaaaaaaaaaaaaaaaaa")]
    [TestCase("SECRET_IP_ADDRESS_TOKEN")]
    public void IPAddress_noncanonical_and_invalid_inputs_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<IPAddress>($"<IPAddress>{invalid}</IPAddress>"));
        if (invalid.Trim().Length > 0)
            ex.Message.ShouldNotContain(invalid.Trim(),Shouldly.Case.Sensitive);
    }

    [Test]
    public void IPAddress_exceeding_max_length_is_rejected()
    {
        string oversized = "::" + new string('0', 63);
        oversized.Length.ShouldBe(65);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<IPAddress>($"<IPAddress>{oversized}</IPAddress>"));
    }
    [TestCase("0.0.0.0/0","0.0.0.0/0")]
    [TestCase("10.0.0.0/8","10.0.0.0/8")]
    [TestCase("192.168.1.0/24","192.168.1.0/24")]
    [TestCase("192.168.1.5/24","192.168.1.0/24")]
    [TestCase("127.0.0.1/32","127.0.0.1/32")]
    [TestCase("  172.16.0.0/12  ","172.16.0.0/12")]
    [TestCase("::/0","::/0")]
    [TestCase("2001:db8::/32","2001:db8::/32")]
    [TestCase("fe80::/10","fe80::/10")]
    [TestCase("::1/128","::1/128")]
    public void IPNetwork_canonical_roundtrip(string input, string expectedCanonical)
    {
        IPNetwork parsed = S.Deserialize<IPNetwork>($"<IPNetwork>{input}</IPNetwork>");
        parsed.ShouldBe(IPNetwork.Parse(expectedCanonical));

        string wire = S.Serialize(parsed);
        wire.ShouldBe($"<IPNetwork>{expectedCanonical}</IPNetwork>");
        S.Deserialize<IPNetwork>(wire).ShouldBe(parsed);
        S.Deserialize<IPNetwork>(S.SerializeToUtf8Bytes(parsed)).ShouldBe(parsed);
    }

    [Test]
    public void IPNetwork_default_serializes_cleanly_and_omits_under_WhenWritingDefault()
    {
        IPNetwork def = default;
        string wire = S.Serialize(def);
        wire.ShouldBe("<IPNetwork>0.0.0.0/0</IPNetwork>");
        S.Deserialize<IPNetwork>(wire).ShouldBe(def);
        S.Deserialize<IPNetwork>(S.SerializeToUtf8Bytes(def)).ShouldBe(def);

        var dto = new NetworkAndComplexDto(); // Net = default(IPNetwork), Value = default(Complex)
        var omitOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        S.Serialize(dto, omitOpts).ShouldBe("<NetworkAndComplexDto />");

        var nonDefault = new NetworkAndComplexDto
        {
            Net = new IPNetwork(IPAddress.Loopback, 32),
            Value = new Complex(3.5, -4.25),
            NetAttr = new IPNetwork(IPAddress.Parse("2001:db8::"), 32),
            ComplexAttr = new Complex(double.PositiveInfinity, -0.0)
        };
        string fullWire = S.Serialize(nonDefault, omitOpts);
        NetworkAndComplexDto back = S.Deserialize<NetworkAndComplexDto>(fullWire, omitOpts)!;
        back.Net.ShouldBe(nonDefault.Net);
        back.Value.ShouldBe(nonDefault.Value);
        back.NetAttr.ShouldBe(nonDefault.NetAttr);
        back.ComplexAttr.Real.ShouldBe(double.PositiveInfinity);
        (back.ComplexAttr.Imaginary == 0.0 && double.IsNegative(back.ComplexAttr.Imaginary)).ShouldBeTrue();

        // UTF-8 byte reader path (exercises TypedScalarSlot UTF-8 parsing)
        NetworkAndComplexDto fromBytes = S.Deserialize<NetworkAndComplexDto>(S.SerializeToUtf8Bytes(nonDefault, omitOpts), omitOpts)!;
        fromBytes.Net.ShouldBe(nonDefault.Net);
        fromBytes.Value.ShouldBe(nonDefault.Value);
        fromBytes.NetAttr.ShouldBe(nonDefault.NetAttr);
        (fromBytes.ComplexAttr.Imaginary == 0.0 && double.IsNegative(fromBytes.ComplexAttr.Imaginary)).ShouldBeTrue();
    }
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("10.0.0.0")]
    [TestCase("10.0.0.0/")]
    [TestCase("/24")]
    [TestCase("10.0.0.0/8/16")]
    [TestCase("127.1/8")]
    [TestCase("10.1.2/24")]
    [TestCase("0177.0.0.0/8")]
    [TestCase("192.168.001.0/24")]
    [TestCase("2130706433/32")]
    [TestCase("10.0.0.0/33")]
    [TestCase("::/129")]
    [TestCase("10.0.0.0/-1")]
    [TestCase("10.0.0.0/+24")]
    [TestCase("10.0.0.0/08")]
    [TestCase("10.0.0.0/00")]
    [TestCase("[::1]/128")]
    [TestCase("SECRET_CIDR/24")]
    public void IPNetwork_invalid_inputs_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<IPNetwork>($"<IPNetwork>{invalid}</IPNetwork>"));
        if (invalid.Trim().Length > 0)
            ex.Message.ShouldNotContain(invalid.Trim(),Shouldly.Case.Sensitive);
    }

    [Test]
    public void IPNetwork_exceeding_max_length_is_rejected()
    {
        string oversized = "::" + new string('0', 64) + "/64";
        (oversized.Length > 68).ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<IPNetwork>($"<IPNetwork>{oversized}</IPNetwork>"));
    }
    [TestCase("0.0.0.0:0","0.0.0.0:0")]
    [TestCase("127.0.0.1:80","127.0.0.1:80")]
    [TestCase("192.168.1.1:65535","192.168.1.1:65535")]
    [TestCase("  10.0.0.1:8080  ","10.0.0.1:8080")]
    [TestCase("[::]:0","[::]:0")]
    [TestCase("[::1]:443","[::1]:443")]
    [TestCase("[2001:db8::1]:8080","[2001:db8::1]:8080")]
    [TestCase("[fe80::1%1]:443","[fe80::1%1]:443")]
    [TestCase("[::ffff:192.0.2.1]:80","[::ffff:192.0.2.1]:80")]
    public void IPEndPoint_canonical_roundtrip(string input, string expectedCanonical)
    {
        IPEndPoint parsed = S.Deserialize<IPEndPoint>($"<IPEndPoint>{input}</IPEndPoint>")!;
        parsed.ShouldBe(IPEndPoint.Parse(expectedCanonical));

        string wire = S.Serialize(parsed);
        wire.ShouldBe($"<IPEndPoint>{expectedCanonical}</IPEndPoint>");
        S.Deserialize<IPEndPoint>(wire).ShouldBe(parsed);
        S.Deserialize<IPEndPoint>(S.SerializeToUtf8Bytes(parsed)).ShouldBe(parsed);
    }
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("127.0.0.1")]
    [TestCase("[::1]")]
    [TestCase("::1")]
    [TestCase("::1:80")]
    [TestCase("[127.0.0.1]:80")]
    [TestCase("127.1:80")]
    [TestCase("10.1.2:80")]
    [TestCase("0177.0.0.1:80")]
    [TestCase("192.168.001.1:80")]
    [TestCase("2130706433:80")]
    [TestCase("127.0.0.1:080")]
    [TestCase("127.0.0.1:00")]
    [TestCase("127.0.0.1:+80")]
    [TestCase("127.0.0.1:-1")]
    [TestCase("127.0.0.1:65536")]
    [TestCase("127.0.0.1:")]
    [TestCase("[::1]:0x50")]
    [TestCase("[::1]:080")]
    [TestCase("SECRET_ENDPOINT:80")]
    public void IPEndPoint_invalid_inputs_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<IPEndPoint>($"<IPEndPoint>{invalid}</IPEndPoint>"));
        if (invalid.Trim().Length > 0)
            ex.Message.ShouldNotContain(invalid.Trim(),Shouldly.Case.Sensitive);
    }

    [Test]
    public void IPEndPoint_exceeding_max_length_is_rejected()
    {
        string oversized = "[::" + new string('0', 66) + "]:80";
        (oversized.Length > 72).ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<IPEndPoint>($"<IPEndPoint>{oversized}</IPEndPoint>"));
    }

    // =========================================================================
    // 6. TimeZoneInfo
    // =========================================================================

    [Test]
    public void TimeZoneInfo_utc_and_system_zones_roundtrip()
    {
        string utcWire = S.Serialize(TimeZoneInfo.Utc);
        utcWire.ShouldBe("<TimeZoneInfo>UTC</TimeZoneInfo>");
        S.Deserialize<TimeZoneInfo>(utcWire)!.Id.ShouldBe(TimeZoneInfo.Utc.Id);
        S.Deserialize<TimeZoneInfo>("<TimeZoneInfo>  UTC  </TimeZoneInfo>")!.Id.ShouldBe(TimeZoneInfo.Utc.Id);

        if (TimeZoneInfo.TryFindSystemTimeZoneById("America/New_York", out TimeZoneInfo? ny))
        {
            string nyWire = S.Serialize(ny);
            nyWire.ShouldBe($"<TimeZoneInfo>{ny.Id}</TimeZoneInfo>");
            TimeZoneInfo back = S.Deserialize<TimeZoneInfo>(nyWire)!;
            back.Id.ShouldBe(ny.Id);
            back.BaseUtcOffset.ShouldBe(ny.BaseUtcOffset);
        }

        if (TimeZoneInfo.TryFindSystemTimeZoneById("Eastern Standard Time", out TimeZoneInfo? est))
        {
            TimeZoneInfo parsed = S.Deserialize<TimeZoneInfo>("<TimeZoneInfo>Eastern Standard Time</TimeZoneInfo>")!;
            parsed.Id.ShouldBe(est.Id);
        }
    }
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("/UTC")]
    [TestCase("/etc/passwd")]
    [TestCase("UTC/")]
    [TestCase("../UTC")]
    [TestCase("America/../UTC")]
    [TestCase("..")]
    [TestCase("America//New_York")]
    [TestCase("America\\New_York")]
    [TestCase("UTC\tZone")]
    [TestCase("America/New_York\nExtra")]
    [TestCase("Mars/Olympus_Mons")]
    [TestCase("Secret/Fake_Zone_Token")]
    public void TimeZoneInfo_invalid_and_traversal_inputs_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<TimeZoneInfo>($"<TimeZoneInfo>{invalid}</TimeZoneInfo>"));
        if (invalid.Trim().Length > 0)
            ex.Message.ShouldNotContain(invalid.Trim(),Shouldly.Case.Sensitive);
    }

    [Test]
    public void TimeZoneInfo_exceeding_max_length_is_rejected()
    {
        string oversized = new('A', 129);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<TimeZoneInfo>($"<TimeZoneInfo>{oversized}</TimeZoneInfo>"));
    }

    // =========================================================================
    // 7. CultureInfo
    // =========================================================================

    [Test]
    public void CultureInfo_invariant_empty_nil_and_predefined_cultures_roundtrip()
    {
        // InvariantCulture serializes as self-closing <CultureInfo /> and deserializes back to InvariantCulture.
        string invWire = S.Serialize(CultureInfo.InvariantCulture);
        invWire.ShouldBe("<CultureInfo />");
        S.Deserialize<CultureInfo>(invWire).ShouldBe(CultureInfo.InvariantCulture);
        S.Deserialize<CultureInfo>("<CultureInfo></CultureInfo>").ShouldBe(CultureInfo.InvariantCulture);

        // xsi:nil="true" deserializes as null (distinct from empty <CultureInfo />!).
        S.Deserialize<CultureInfo>($"<CultureInfo xmlns:xsi=\"{XsiNs}\" xsi:nil=\"true\" />").ShouldBeNull();

        // Standard predefined BCP-47 tags.
        foreach (string tag in new[] { "en", "en-US", "fr-FR", "de-DE", "ja-JP", "zh-Hans-CN", "es-419" })
        {
            CultureInfo expected = CultureInfo.GetCultureInfo(tag, predefinedOnly: true);
            string wire = S.Serialize(expected);
            wire.ShouldBe($"<CultureInfo>{expected.Name}</CultureInfo>");
            S.Deserialize<CultureInfo>(wire)!.Name.ShouldBe(expected.Name);
            S.Deserialize<CultureInfo>(S.SerializeToUtf8Bytes(expected))!.Name.ShouldBe(expected.Name);
        }

        // XML whitespace around valid tag trims cleanly.
        S.Deserialize<CultureInfo>("<CultureInfo> en-US </CultureInfo>")!.Name.ShouldBe("en-US");
    }
    [TestCase("   ")]
    [TestCase("-en")]
    [TestCase("en-")]
    [TestCase("en--US")]
    [TestCase("en_US")]
    [TestCase("en/US")]
    [TestCase("abcdefghi")]              // subtag length 9 > 8
    [TestCase("a-b-c-d-e-f-g-h-i")]      // 9 subtags > 8
    [TestCase("zz-ZZ")]                  // synthetic/unknown culture rejected by predefinedOnly: true
    [TestCase("x-custom")]               // private-use tag rejected (closes ICU predefinedOnly bypass)
    [TestCase("en-x-attacker")]          // private-use extension rejected (closes ICU cache DoS)
    [TestCase("en-u-ca-gregory")]        // Unicode extension rejected (closes ICU synthetic culture bypass)
    [TestCase("en-FAKE")]                // synthetic region rejected
    [TestCase("12-US")]                  // non-letter primary language subtag rejected
    [TestCase("zz-SECRET")]              // privacy check
    public void CultureInfo_invalid_or_synthetic_tags_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<CultureInfo>($"<CultureInfo>{invalid}</CultureInfo>"));
        if (invalid.Trim().Length > 0)
            ex.Message.ShouldNotContain(invalid.Trim(),Shouldly.Case.Sensitive);
    }

    [Test]
    public void CultureInfo_exceeding_max_length_is_rejected()
    {
        string oversized = string.Join('-', Enumerable.Repeat("abcdefgh", 10)); // 89 chars > 85
        (oversized.Length > 85).ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<CultureInfo>($"<CultureInfo>{oversized}</CultureInfo>"));
    }

    // =========================================================================
    // 8. Complex
    // =========================================================================

    [Test]
    public void Complex_canonical_roundtrip_special_values_and_culture_invariance()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            // French culture uses ',' as decimal separator — XML codec must remain strictly invariant!
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");

            var normal = new Complex(1.5, -2.25);
            S.Serialize(normal).ShouldBe("<Complex>1.5,-2.25</Complex>");
            S.Deserialize<Complex>("<Complex>1.5,-2.25</Complex>").ShouldBe(normal);
            S.Deserialize<Complex>("<Complex> 1.5 , -2.25 </Complex>").ShouldBe(normal);

            var zero = Complex.Zero;
            S.Serialize(zero).ShouldBe("<Complex>0,0</Complex>");
            S.Deserialize<Complex>("<Complex>0,0</Complex>").ShouldBe(zero);

            var infs = new Complex(double.PositiveInfinity, double.NegativeInfinity);
            S.Serialize(infs).ShouldBe("<Complex>INF,-INF</Complex>");
            S.Deserialize<Complex>("<Complex>INF,-INF</Complex>").ShouldBe(infs);

            var nanNegZero = new Complex(double.NaN, -0.0);
            S.Serialize(nanNegZero).ShouldBe("<Complex>NaN,-0</Complex>");
            Complex backNanNegZero = S.Deserialize<Complex>("<Complex>NaN,-0</Complex>");
            double.IsNaN(backNanNegZero.Real).ShouldBeTrue();
            (backNanNegZero.Imaginary == 0.0 && double.IsNegative(backNanNegZero.Imaginary)).ShouldBeTrue();

            var negZeroBoth = new Complex(-0.0, -0.0);
            S.Serialize(negZeroBoth).ShouldBe("<Complex>-0,-0</Complex>");
            Complex backNegZero = S.Deserialize<Complex>(S.SerializeToUtf8Bytes(negZeroBoth));
            (backNegZero.Real == 0.0 && double.IsNegative(backNegZero.Real)).ShouldBeTrue();
            (backNegZero.Imaginary == 0.0 && double.IsNegative(backNegZero.Imaginary)).ShouldBeTrue();
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("1.5")]
    [TestCase(",")]
    [TestCase("1.5,")]
    [TestCase(",2.5")]
    [TestCase("1.5,2.5,3.5")]
    [TestCase("(1.5, 2.5)")]
    [TestCase("Infinity,0")]
    [TestCase("0,-Infinity")]
    [TestCase("inf,0")]
    [TestCase("nan,0")]
    [TestCase("SECRET_COMPLEX,1.0")]
    public void Complex_invalid_inputs_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<Complex>($"<Complex>{invalid}</Complex>"));
        if (invalid.Trim().Length > 0)
            ex.Message.ShouldNotContain(invalid.Trim(),Shouldly.Case.Sensitive);
    }

    [Test]
    public void Complex_exceeding_max_length_is_rejected()
    {
        string oversized = new string('1', 65) + "," + new string('2', 65);
        (oversized.Length > 128).ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<Complex>($"<Complex>{oversized}</Complex>"));
    }
    [TestCase("","")]
    [TestCase("f","Zg==")]
    [TestCase("fo","Zm8=")]
    [TestCase("foo","Zm9v")]
    [TestCase("foob","Zm9vYg==")]
    [TestCase("fooba","Zm9vYmE=")]
    [TestCase("foobar","Zm9vYmFy")]
    public void ArraySegmentByte_rfc4648_vectors_and_slices_roundtrip(string text, string base64)
    {
        byte[] backing = Encoding.ASCII.GetBytes("!" + text + "?");
        var seg = new ArraySegment<byte>(backing, 1, text.Length);

        string wire = S.Serialize(seg);
        var elem = XElement.Parse(wire);
        elem.Name.LocalName.ShouldBe("ArraySegment");
        elem.Value.ShouldBe(base64);
        elem.Elements().ShouldBeEmpty();

        ArraySegment<byte> back = S.Deserialize<ArraySegment<byte>>(wire);
        back.Array.ShouldNotBeNull();
        back.ToArray().ShouldBe(Encoding.ASCII.GetBytes(text));
        backing.ShouldBe(Encoding.ASCII.GetBytes("!" + text + "?"));

        ArraySegment<byte> backBytes = S.Deserialize<ArraySegment<byte>>(S.SerializeToUtf8Bytes(seg));
        backBytes.Array.ShouldNotBeNull();
        backBytes.ToArray().ShouldBe(Encoding.ASCII.GetBytes(text));
    }

    [Test]
    public void ArraySegmentByte_default_empty_whitespace_and_nullable_semantics()
    {
        // default(ArraySegment<byte>) has Array == null -> omits under WhenWritingDefault, writes <Seg /> under Never.
        var defaultDto = new ArraySegmentDto();
        var omitOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        S.Serialize(defaultDto, omitOpts).ShouldBe("<ArraySegmentDto />");
        var defaultDoc = XElement.Parse(S.Serialize(defaultDto));
        defaultDoc.Element("Seg").ShouldNotBeNull();
        defaultDoc.Element("Seg")!.Value.ShouldBe("");
        ((string?)defaultDoc.Element("Opt")!.Attribute(XName.Get("nil", XsiNs))).ShouldBe("true");

        // new ArraySegment<byte>([]) has Array != null -> IsDefault == false -> written as <Seg /> even under WhenWritingDefault!
        var emptyNonDefaultDto = new ArraySegmentDto { Seg = new ArraySegment<byte>([]) };
        S.Serialize(emptyNonDefaultDto, omitOpts).ShouldBe("<ArraySegmentDto><Seg /></ArraySegmentDto>");

        // Empty <Seg /> reads as new ArraySegment<byte>([]) with non-null Array.
        ArraySegmentDto parsed = S.Deserialize<ArraySegmentDto>("<ArraySegmentDto><Seg /><Opt /></ArraySegmentDto>")!;
        parsed.Seg.Array.ShouldNotBeNull();
        parsed.Seg.Count.ShouldBe(0);
        parsed.Opt.HasValue.ShouldBeTrue();
        parsed.Opt.Value.Array.ShouldNotBeNull();
        parsed.Opt.Value.Count.ShouldBe(0);

        // XML whitespace inside Base64 is accepted.
        ArraySegment<byte> spaced = S.Deserialize<ArraySegment<byte>>("<ArraySegment> Z m\r\n9\tv </ArraySegment>");
        spaced.ToArray().ShouldBe("foo"u8.ToArray());
        ArraySegment<byte> wsOnly = S.Deserialize<ArraySegment<byte>>("<ArraySegment> \t\r\n </ArraySegment>");
        wsOnly.Array.ShouldNotBeNull();
        wsOnly.Count.ShouldBe(0);

        // xsi:nil on non-nullable throws, on nullable returns null.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ArraySegment<byte>>($"<ArraySegment xmlns:xsi=\"{XsiNs}\" xsi:nil=\"true\" />"));
        S.Deserialize<ArraySegment<byte>?>($"<ArraySegment xmlns:xsi=\"{XsiNs}\" xsi:nil=\"true\" />").ShouldBeNull();

        // [XmlText] nullable empty payload rejects write (matching Memory<byte>?), while null round-trips cleanly.
        S.Deserialize<NullableArraySegmentText>("<NullableArraySegmentText />")!.Data.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new NullableArraySegmentText { Data = new ArraySegment<byte>([]) }));
        S.Serialize(new NullableArraySegmentText { Data = new ArraySegment<byte>("foo"u8.ToArray()) }).ShouldBe("<NullableArraySegmentText>Zm9v</NullableArraySegmentText>");
    }
    [TestCase("Zh==")]       // Non-zero 4-bit unused padding (RFC 4648 §3.5)
    [TestCase("Zm9=")]       // Non-zero 2-bit unused padding (RFC 4648 §3.5)
    [TestCase("AB==")]       // Non-zero 4-bit unused padding
    [TestCase("AAB=")]       // Non-zero 2-bit unused padding
    [TestCase("A")]
    [TestCase("AA")]
    [TestCase("AAA")]
    [TestCase("A===")]
    [TestCase("====")]
    [TestCase("Zg=Z")]
    [TestCase("Zg==Zg==")]
    [TestCase("Zm9v!")]
    [TestCase("Zg==\u00A0")] // Non-XML whitespace NBSP
    [TestCase("SECRET_BAD_BASE64!")]
    public void ArraySegmentByte_noncanonical_pad_bits_and_malformed_base64_throw_privacy_safe_FormatException(string invalid)
    {
        FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<ArraySegment<byte>>($"<ArraySegment>{invalid}</ArraySegment>"));
        if (invalid.Trim().Length > 0)
            ex.Message.ShouldNotContain(invalid.Trim(),Shouldly.Case.Sensitive);
    }

    // =========================================================================
    // 10. Full Cross-Cutting Integration (Sync, Async, Pipe, Collections,
    //     Attributes, ReferenceHandler, Capabilities, DOM, Editions)
    // =========================================================================

    [Test]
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
            actual.Big.ShouldBe(original.Big);
            actual.BigAttr.ShouldBe(original.BigAttr);
            actual.BigOpt.ShouldBe(original.BigOpt);
            actual.Symbol.ShouldBe(original.Symbol);
            actual.SpaceRune.ShouldBe(original.SpaceRune);
            actual.RuneAttr.ShouldBe(original.RuneAttr);
            actual.RuneOpt.ShouldBe(original.RuneOpt);
            actual.Ip.ShouldBe(original.Ip);
            actual.IpAttr.ShouldBe(original.IpAttr);
            actual.IpNull.ShouldBeNull();
            actual.Net.ShouldBe(original.Net);
            actual.NetAttr.ShouldBe(original.NetAttr);
            actual.NetOpt.ShouldBe(original.NetOpt);
            actual.Endpoint.ShouldBe(original.Endpoint);
            actual.EndpointAttr.ShouldBe(original.EndpointAttr);
            actual.Zone!.Id.ShouldBe(original.Zone!.Id);
            actual.ZoneAttr!.Id.ShouldBe(original.ZoneAttr!.Id);
            actual.Culture!.Name.ShouldBe(original.Culture!.Name);
            actual.InvariantCulture.ShouldBe(CultureInfo.InvariantCulture);
            actual.CultureAttr.ShouldBe(CultureInfo.InvariantCulture);
            actual.CultureNull.ShouldBeNull();
            actual.Complex.ShouldBe(original.Complex);
            double.IsNaN(actual.ComplexAttr.Real).ShouldBeTrue();
            actual.ComplexAttr.Imaginary.ShouldBe(double.NegativeInfinity);
            actual.ComplexOpt.ShouldBe(original.ComplexOpt);
            actual.Segment.ToArray().ShouldBe("world"u8.ToArray());
            actual.SegmentAttr.ToArray().ShouldBe("abc"u8.ToArray());
            actual.SegmentEmpty.Array.ShouldNotBeNull();
            actual.SegmentEmpty.Count.ShouldBe(0);
            actual.SegmentOpt.ShouldBeNull();
            actual.IpList.ShouldBe(original.IpList);
            actual.NetDict.ShouldBe(original.NetDict);
            actual.ComplexDict!["a"].ShouldBe(original.ComplexDict["a"]);
            (actual.ComplexDict["b"].Real == 0.0 && double.IsNegative(actual.ComplexDict["b"].Real)).ShouldBeTrue();
            actual.ComplexDict["b"].Imaginary.ShouldBe(double.PositiveInfinity);
            actual.BigList.ShouldBe(original.BigList);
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

    [Test]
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
            S.CanSerialize(t).ShouldBeTrue($"CanSerialize failed for {t}");
            S.CanDeserialize(t).ShouldBeTrue($"CanDeserialize failed for {t}");
            S.CanDeserializeAsync(t).ShouldBeTrue($"CanDeserializeAsync failed for {t}");
            S.CanSerialize(t, fourthEd).ShouldBeTrue($"CanSerialize (4e) failed for {t}");
            S.CanDeserialize(t, fourthEd).ShouldBeTrue($"CanDeserialize (4e) failed for {t}");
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
        restored.Second.ShouldBeSameAs(restored.First);
        restored.First!.Ip.ShouldBe(shared.Ip);
        restored.First.Net.ShouldBe(shared.Net);
        restored.First.Endpoint.ShouldBe(shared.Endpoint);
        restored.First.Zone!.Id.ShouldBe(shared.Zone.Id);
        restored.First.Culture!.Name.ShouldBe(shared.Culture.Name);
        restored.First.Big.ShouldBe(shared.Big);
        restored.First.Symbol.ShouldBe(shared.Symbol);
        restored.First.Complex.ShouldBe(shared.Complex);
        restored.First.Segment.ToArray().ShouldBe("xyz"u8.ToArray());
        (restored.First.IpSet!).ShouldContain(IPAddress.Loopback);
        (restored.First.IpSet!).ShouldContain(IPAddress.IPv6Loopback);
    }

    [Test]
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
        root.Element("Big")!.Value.GetValue<BigInteger>().ShouldBe(BigInteger.Parse("-987654321098765432109876543210", CultureInfo.InvariantCulture));
        root.Element("R")!.Value.GetValue<Rune>().ShouldBe(new Rune(0x1F600));
        root.Element("Ip")!.Value.GetValue<IPAddress>().ShouldBe(IPAddress.Parse("192.0.2.10"));
        root.Element("Net")!.Value.GetValue<IPNetwork>().ShouldBe(IPNetwork.Parse("198.51.100.0/24"));
        root.Element("Ep")!.Value.GetValue<IPEndPoint>().ShouldBe(IPEndPoint.Parse("[::1]:9000"));
        root.Element("Tz")!.Value.GetValue<TimeZoneInfo>()!.Id.ShouldBe(TimeZoneInfo.Utc.Id);
        root.Element("Cul")!.Value.GetValue<CultureInfo>()!.Name.ShouldBe("fr-FR");
        root.Element("Inv")!.Value.GetValue<CultureInfo>().ShouldBe(CultureInfo.InvariantCulture);
        root.Element("Cx")!.Value.GetValue<Complex>().ShouldBe(new Complex(2.5, -3.5));
        root.Element("Seg")!.Value.GetValue<ArraySegment<byte>>().ToArray().ShouldBe("foo"u8.ToArray());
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
