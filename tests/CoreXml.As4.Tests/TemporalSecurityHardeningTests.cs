using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.As4;
using CoreXml.Cryptography;
using Xunit;

namespace CoreXml.As4.Tests;

public sealed class TemporalSecurityHardeningTests
{
    private sealed class RecordingReplayCache : IAs4ReplayCache
    {
        public DateTimeOffset? LastExpiresAtUtc { get; private set; }
        public bool TryAccept(string messageId, DateTimeOffset timestampUtc, DateTimeOffset expiresAtUtc)
        {
            LastExpiresAtUtc = expiresAtUtc;
            return true;
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("11:59:59 GMT+00:00")]
    [InlineData("25 OCT 2026 12:00:00 Z")]
    [InlineData("23:59:59")]
    [InlineData("14:00:00Z")]
    [InlineData("2026-12-25")]
    [InlineData("12/25/2026 1:00 PM")]
    [InlineData("2026-06-15T12:00:00")]
    [InlineData("2026-06-15T12:00:00z")]
    [InlineData("2026-06-15T24:01:00Z")]
    [InlineData("2026-06-15T12:60:00Z")]
    [InlineData("2026-06-15T12:34:60Z")]
    [InlineData("2025-02-29T12:00:00Z")]
    [InlineData("2026-06-15T12:00:00+14:01")]
    [InlineData("2026-06-15T12:00:00+00:60")]
    [InlineData("9999-12-31T24:00:00Z")]
    [InlineData("0001-01-01T00:00:00+01:00")]
    [InlineData("9999-12-31T23:59:59-01:00")]
    public void As4_TryParseXsdDateTimeWithTimezone_RejectsMalformedAndAmbiguousFormats(string bad)
    {
        Assert.False(As4SoapEnvelopeReader.TryParseXsdDateTimeWithTimezone(bad, out _));
    }

    [Fact]
    public void As4_TryParseXsdDateTimeWithTimezone_AcceptsStrictForms()
    {
        Assert.True(As4SoapEnvelopeReader.TryParseXsdDateTimeWithTimezone(" \t2026-06-15T14:00:00+02:00\r\n", out DateTimeOffset dto));
        Assert.Equal(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero), dto);
        Assert.True(As4SoapEnvelopeReader.TryParseXsdDateTimeWithTimezone("2026-06-15T24:00:00.000Z", out DateTimeOffset mid));
        Assert.Equal(new DateTimeOffset(2026, 6, 16, 0, 0, 0, TimeSpan.Zero), mid);
    }

    [Fact]
    public async Task As4_ProtectAsync_RejectsNonPositiveOrOver24HourTimestampTtl()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        using RSA rsa = RSA.Create(3072);
        using X509Certificate2 cert = As4TestFixtures.CreateRsaCert("CN=as4-ttl.example.invalid", rsa, now);
        As4PMode pMode = new(
            "as4-ttl",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115StrictClassical,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlDigestAlgorithm.Sha384,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes256Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            RequireEncryption = false,
        };

        foreach (TimeSpan badTtl in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(-1), TimeSpan.FromHours(24).Add(TimeSpan.FromTicks(1)) })
        {
            As4Exception ex = await Assert.ThrowsAsync<As4Exception>(async () =>
                await As4MessageProtector.ProtectAsync(new As4ProtectRequest
                {
                    PMode = pMode,
                    Messaging = As4TestFixtures.CreateUserMessaging("ttl@example.invalid", timestamp: now),
                    SigningCredentials = XmlSigningCredentials.FromRsa(rsa, cert),
                    TimeProvider = new FixedTimeProvider(now),
                    TimestampTtl = badTtl,
                }));
            Assert.Equal(As4FailureKind.TimestampInvalid, ex.FailureKind);
            Assert.Equal("AS4_TIMESTAMP_WINDOW_TOO_LARGE", ex.FailureCode);
        }
    }

    [Fact]
    public async Task As4_Validator_Rejects9999PinningWindow_AndCapsReplayCacheExpiry()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);
        using RSA rsa = RSA.Create(3072);
        using X509Certificate2 cert = As4TestFixtures.CreateRsaCert("CN=as4-pin.example.invalid", rsa, now);
        As4PMode pMode = new(
            "as4-pin",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115StrictClassical,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlDigestAlgorithm.Sha384,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes256Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            RequireEncryption = false,
            MaxMessageAge = TimeSpan.FromMinutes(5),
            MaxTimestampSkew = TimeSpan.FromMinutes(2),
        };

        // 1. 9999-12-31 Expires window rejected as AS4_TIMESTAMP_WINDOW_TOO_LARGE
        const string pinnedXml = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"
                        xmlns:wsse="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"
                        xmlns:wsu="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd">
              <s:Header>
                <wsse:Security>
                  <wsu:Timestamp wsu:Id="ts-pin">
                    <wsu:Created>2026-06-15T12:00:00Z</wsu:Created>
                    <wsu:Expires>9999-12-31T23:59:59Z</wsu:Expires>
                  </wsu:Timestamp>
                </wsse:Security>
                <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/"
                              xmlns:wsu="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"
                              wsu:Id="msg-pin">
                  <eb:SignalMessage>
                    <eb:MessageInfo><eb:Timestamp>2026-06-15T12:00:00Z</eb:Timestamp><eb:MessageId>pin-1@example.invalid</eb:MessageId></eb:MessageInfo>
                    <eb:PullRequest/>
                  </eb:SignalMessage>
                </eb:Messaging>
              </s:Header>
              <s:Body wsu:Id="body-pin"/>
            </s:Envelope>
            """;

        As4PMode unsignedPMode = new(
            "as4-pin-unsigned",
            As4Mep.OneWayPull,
            As4SecurityProfile.EDelivery115StrictClassical,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlDigestAlgorithm.Sha384,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes256Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            RequireSignature = false,
            RequireEncryption = false,
            RequireTimestamp = true,
            MaxMessageAge = TimeSpan.FromMinutes(5),
            MaxTimestampSkew = TimeSpan.FromMinutes(2),
        };

        As4Exception pinEx = await Assert.ThrowsAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(Encoding.UTF8.GetBytes(pinnedXml), new As4ValidationOptions
            {
                PMode = unsignedPMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([cert], timeProvider: clock),
                TimeProvider = clock,
            }));
        Assert.Equal(As4FailureKind.TimestampInvalid, pinEx.FailureKind);
        Assert.Equal("AS4_TIMESTAMP_WINDOW_TOO_LARGE", pinEx.FailureCode);

        // 2. Valid message with 24h TTL has replay-cache expiry capped to createdUtc + MaxMessageAge + MaxTimestampSkew.
        var recorder = new RecordingReplayCache();
        await using As4ProtectedMessage msg = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            PMode = pMode,
            Messaging = As4TestFixtures.CreateUserMessaging("cap-1@example.invalid", timestamp: now),
            SigningCredentials = XmlSigningCredentials.FromRsa(rsa, cert),
            TimeProvider = clock,
            TimestampTtl = TimeSpan.FromHours(24),
        });

        using As4ValidatedMessage validated = await As4MessageValidator.ValidateEnvelopeAsync(msg.SoapEnvelopeUtf8, new As4ValidationOptions
        {
            PMode = pMode,
            TrustPolicy = new PinnedCertificateTrustPolicy([cert], timeProvider: clock),
            TimeProvider = clock,
            ReplayCache = recorder,
        });
        Assert.NotNull(recorder.LastExpiresAtUtc);
        Assert.Equal(now.Add(pMode.MaxMessageAge + pMode.MaxTimestampSkew), recorder.LastExpiresAtUtc!.Value);
    }
}
