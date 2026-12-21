using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Healthcare.Contracts.Atna;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using Xunit;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Integration.Tests;

public sealed class AtnaAuditTests
{
    private static readonly XmlSerializerOptions s_stxOptions = new()
    {
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    };

    [Fact]
    public void Iti55_38_39_80_and_SecurityAlert_round_trip_with_fast_path_and_bcl_parity()
    {
        SamlAssertion xua = CreateSyntheticXuaAssertion(AtnaNamespaces.SamlHomeCommunityIdUri);
        VerifyDicomParity(AtnaSyntheticFixtures.CreateIti55Audit(AtnaGatewayRole.InitiatingGateway, xua), "ITI-55");
        VerifyDicomParity(AtnaSyntheticFixtures.CreateIti55Audit(AtnaGatewayRole.RespondingGateway), "ITI-55");
        VerifyDicomParity(AtnaSyntheticFixtures.CreateIti38Audit(AtnaGatewayRole.InitiatingGateway, xua), "ITI-38");
        VerifyDicomParity(AtnaSyntheticFixtures.CreateIti38Audit(AtnaGatewayRole.RespondingGateway), "ITI-38");
        VerifyDicomParity(AtnaSyntheticFixtures.CreateIti39Audit(AtnaGatewayRole.InitiatingGateway, documentCount: 1, xua), "ITI-39");
        VerifyDicomParity(AtnaSyntheticFixtures.CreateIti39Audit(AtnaGatewayRole.RespondingGateway, documentCount: 10), "ITI-39");
        VerifyDicomParity(AtnaSyntheticFixtures.CreateIti39Audit(AtnaGatewayRole.RespondingGateway, documentCount: 50), "ITI-39");
        VerifyDicomParity(AtnaSyntheticFixtures.CreateIti80Audit(AtnaGatewayRole.InitiatingGateway, xua), "ITI-80");
        VerifyDicomParity(AtnaSyntheticFixtures.CreateIti80Audit(AtnaGatewayRole.RespondingGateway), "ITI-80");

        AtnaAuditMessage alert = AtnaSyntheticFixtures.CreateSecurityAlertAudit(new AtnaSecurityAlertInput(
            Stage: "signature",
            FailureKind: "AuthenticationFailed",
            FailureCode: "STX_XUA_SIGNATURE",
            EndpointPath: "/ihe/iti55?debug=secret-phi",
            ReplayKeyHashSha256: "ABCDEF0123456789",
            SignerThumbprintSha256: "9876543210FEDCBA"));
        VerifyDicomParity(alert, "ITI-40");
        Assert.Equal(AtnaCodes.EventSecurityAlert, alert.EventIdentification.EventId.CsdCode);
        Assert.Equal(AtnaCodes.OutcomeSeriousFailure, alert.EventIdentification.EventOutcomeIndicator);
        string alertXml = StxSerializer.Serialize(alert, AtnaXmlContext.Default);
        Assert.DoesNotContain("secret-phi", alertXml, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-47", alertXml, StringComparison.Ordinal);
    }

    [Fact]
    public void Iti40_Xua_mapper_supports_both_homeCommunityId_uris()
    {
        foreach (string hcidUri in new[] { AtnaNamespaces.SamlHomeCommunityIdUri, AtnaNamespaces.NhinHomeCommunityIdUri })
        {
            SamlAssertion xua = CreateSyntheticXuaAssertion(hcidUri);
            AtnaActiveParticipant human = AtnaSyntheticFixtures.MapXuaParticipant(xua, out List<AtnaCodedValue> purposes, out string? hcid);
            Assert.True(human.UserIsRequestor);
            Assert.Equal("Dr. Zoë 李", human.UserName);
            Assert.Equal("urn:oid:2.16.840.1.113883.3.99999.1", hcid);
            Assert.Contains("synthetic-47@https://issuer.example.invalid/xua", human.UserId, StringComparison.Ordinal);
            Assert.NotNull(human.RoleIdCodes);
            Assert.Equal("46255001", human.RoleIdCodes![0].CsdCode);
            Assert.Single(purposes);
            Assert.Equal("TREAT", purposes[0].CsdCode);
        }
    }

    [Fact]
    public void Legacy_Rfc3881_AuditMessage_hits_fast_path_and_matches_bcl()
    {
        AtnaRfc3881AuditMessage msg = AtnaSyntheticFixtures.CreateRfc3881Iti38Audit();
        Assert.True(AtnaXmlContext.Default.TrySerialize(typeof(AtnaRfc3881AuditMessage), msg, out byte[]? genBytes));
        Assert.NotNull(genBytes);
        Assert.True(AtnaXmlContext.Default.TryDeserialize(typeof(AtnaRfc3881AuditMessage), genBytes!, out object? genObj));
        var roundTrip = Assert.IsType<AtnaRfc3881AuditMessage>(genObj);
        Assert.Equal("110112", roundTrip.EventIdentification.EventId.Code);

        string reflXml = StxSerializer.Serialize(msg, s_stxOptions);
        string bclXml = SerializeBcl(msg);
        AssertSemanticXmlEqual(bclXml, Encoding.UTF8.GetString(genBytes!));
        AssertSemanticXmlEqual(bclXml, reflXml);

        var bclParsed = DeserializeBcl<AtnaRfc3881AuditMessage>(Encoding.UTF8.GetString(genBytes!));
        Assert.Equal(TefcaSyntheticFixtures.SyntheticResponderCommunityOid,
            bclParsed.ParticipantObjectIdentifications![0].ParticipantObjectDetails![1].DecodeUtf8());
    }

    [Theory]
    [InlineData(4 * 1024)]
    [InlineData(64 * 1024)]
    public void Large_base64_query_utf8_names_and_escaped_outcome_round_trip(int payloadBytes)
    {
        byte[] query = new byte[payloadBytes];
        for (int i = 0; i < query.Length; i++)
            query[i] = unchecked((byte)((i * 37) + 13));

        AtnaAuditMessage msg = AtnaSyntheticFixtures.CreateIti38Audit(AtnaGatewayRole.RespondingGateway, queryPayloadUtf8: query);
        msg.ActiveParticipants[2].UserName = "Dr. Zoë 李";
        msg.EventIdentification.EventOutcomeDescription = "Check <tag> & \"quote\" 'apos'";

        byte[] utf8 = StxSerializer.SerializeToUtf8Bytes(msg, AtnaXmlContext.Default);
        AtnaAuditMessage? parsed = StxSerializer.Deserialize<AtnaAuditMessage>(utf8, AtnaXmlContext.Default);
        Assert.NotNull(parsed);
        Assert.Equal("Dr. Zoë 李", parsed!.ActiveParticipants[2].UserName);
        Assert.Equal("Check <tag> & \"quote\" 'apos'", parsed.EventIdentification.EventOutcomeDescription);
        Assert.Equal(query, parsed.ParticipantObjectIdentifications![1].ParticipantObjectQuery);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(17)]
    [InlineData(64)]
    public void Rfc5424_and_Rfc6587_framing_round_trips_multi_frame_chunked_streams(int chunkSize)
    {
        AtnaAuditMessage msg1 = AtnaSyntheticFixtures.CreateIti55Audit(AtnaGatewayRole.InitiatingGateway);
        msg1.ActiveParticipants[2].UserName = "Dr. Zoë 李";
        AtnaAuditMessage msg2 = AtnaSyntheticFixtures.CreateSecurityAlertAudit(new AtnaSecurityAlertInput(
            "replay", "AuthenticationFailed", "STX_XUA_REPLAY", "/ihe/iti38\r\n#frag?tok=secret"));

        var wire = new ArrayBufferWriter<byte>();
        AtnaSyslogFraming.WriteOctetCountedFrame(wire, msg1);
        AtnaSyslogFraming.WriteOctetCountedFrame(wire, msg2, new AtnaSyslogHeader(Facility: 10, Severity: 4, MsgId: "IHE+RFC-3881"));

        ReadOnlySequence<byte> chunked = SplitSequence(wire.WrittenSpan.ToArray(), chunkSize);
        var frames = new List<AtnaParsedSyslogFrame>();
        while (AtnaSyslogFraming.TryReadOctetCountedFrame(ref chunked, out AtnaParsedSyslogFrame f))
            frames.Add(f);

        Assert.True(chunked.IsEmpty);
        Assert.Equal(2, frames.Count);
        Assert.True(frames[0].HasUtf8Bom);
        Assert.Equal(85, frames[0].Priority);
        Assert.Equal(84, frames[1].Priority);
        Assert.Equal(AtnaNamespaces.Rfc5424MsgId, frames[0].MsgId);

        AtnaAuditMessage? back1 = StxSerializer.Deserialize<AtnaAuditMessage>(frames[0].XmlPayload.Span, AtnaXmlContext.Default);
        AtnaAuditMessage? back2 = StxSerializer.Deserialize<AtnaAuditMessage>(frames[1].XmlPayload.Span, AtnaXmlContext.Default);
        Assert.Equal("Dr. Zoë 李", back1!.ActiveParticipants[2].UserName);
        Assert.Equal(AtnaCodes.EventSecurityAlert, back2!.EventIdentification.EventId.CsdCode);
        Assert.Equal("/ihe/iti38", back2.ParticipantObjectIdentifications![0].ParticipantObjectId);
    }

    [Fact]
    public void Rfc6587_deframer_rejects_malformed_and_oversized_frames_and_waits_for_truncation()
    {
        // Truncated frame returns false without consuming bytes
        var partial = new ReadOnlySequence<byte>("50 <85>1 2026-04-01T12:00:00Z"u8.ToArray());
        Assert.False(AtnaSyslogFraming.TryReadOctetCountedFrame(ref partial, out _));
        Assert.Equal(29, partial.Length);

        // Bad prefixes & frame validation (asserting specific reasons so truncation cannot mask checks)
        (string Wire, string ExpectedSubstr)[] badInputs =
        [
            ("abc <85>1 x", "non-digit"),
            ("012 <85>1 x", "must not start with '0'"),
            ("0 ", "must not start with '0'"),
            ("2048 ", "exceeds configured maxFrameBytes"),
            ("17 <999>1 a b c d e ", "PRI"),
            ("16 <01>1 a b c d e ", "PRI"),
            ("16 <+5>1 a b c d e ", "ASCII digits"),
            ("17 <+05>1 a b c d e ", "ASCII digits"),
            ("16 <-0>1 a b c d e ", "ASCII digits"),
            ("52 <85>1 2026-04-01T12:00:00Z h a p m - <AuditMessage/>", "UTF-8 BOM"),
        ];
        foreach ((string bad, string expectedSubstr) in badInputs)
        {
            byte[] badBytes = Encoding.UTF8.GetBytes(bad);
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() =>
            {
                var seq = new ReadOnlySequence<byte>(badBytes);
                AtnaSyslogFraming.TryReadOctetCountedFrame(ref seq, out _, maxFrameBytes: 1024, requireUtf8Bom: true);
            });
            Assert.Contains(expectedSubstr, ex.Message, StringComparison.Ordinal);

            InvalidDataException spanEx = Assert.Throws<InvalidDataException>(() =>
                AtnaSyslogFraming.TryReadOctetCountedFrame(badBytes, out _, out _, maxFrameBytes: 1024, requireUtf8Bom: true));
            Assert.Contains(expectedSubstr, spanEx.Message, StringComparison.Ordinal);
        }

        // Prefix digit overflow (> 10 digits) even with int.MaxValue maxFrameBytes
        InvalidDataException prefixEx = Assert.Throws<InvalidDataException>(() =>
        {
            var seq = new ReadOnlySequence<byte>("10000000000 "u8.ToArray());
            AtnaSyslogFraming.TryReadOctetCountedFrame(ref seq, out _, maxFrameBytes: int.MaxValue, requireUtf8Bom: true);
        });
        Assert.Contains("maximum length", prefixEx.Message, StringComparison.Ordinal);

        // Partial header with explicit null TimestampUtc fails Validate() rather than silently resetting Facility
        var writer = new ArrayBufferWriter<byte>();
        Assert.Throws<ArgumentException>(() =>
            AtnaSyslogFraming.WriteOctetCountedFrame(writer, "<AuditMessage/>"u8, header: new AtnaSyslogHeader(Facility: 12, TimestampUtc: null!)));

        // Oversized write fails closed
        Assert.Throws<InvalidDataException>(() =>
            AtnaSyslogFraming.WriteOctetCountedFrame(writer, "<AuditMessage/>"u8, maxFrameBytes: 10));

        // Oversized header fails closed
        var badHeader = new AtnaSyslogHeader(Hostname: "bad host\r\n");
        Assert.Throws<ArgumentException>(() =>
            AtnaSyslogFraming.WriteOctetCountedFrame(writer, "<AuditMessage/>"u8, header: badHeader));
    }

    private static void VerifyDicomParity(AtnaAuditMessage message, string expectedTransaction)
    {
        Assert.True(AtnaXmlContext.Default.TrySerialize(typeof(AtnaAuditMessage), message, out byte[]? genBytes));
        Assert.NotNull(genBytes);
        Assert.True(AtnaXmlContext.Default.TryDeserialize(typeof(AtnaAuditMessage), genBytes!, out object? genObj));
        var genParsed = Assert.IsType<AtnaAuditMessage>(genObj);
        Assert.Equal(expectedTransaction, genParsed.EventIdentification.EventTypeCodes![0].CsdCode);

        string genXml = Encoding.UTF8.GetString(genBytes!);
        string reflXml = StxSerializer.Serialize(message, s_stxOptions);
        string bclXml = SerializeBcl(message);
        AssertSemanticXmlEqual(bclXml, genXml);
        AssertSemanticXmlEqual(bclXml, reflXml);

        AtnaAuditMessage bclFromGen = DeserializeBcl<AtnaAuditMessage>(genXml);
        Assert.Equal(message.EventIdentification.EventId.CsdCode, bclFromGen.EventIdentification.EventId.CsdCode);
        Assert.Equal(message.ActiveParticipants.Count, bclFromGen.ActiveParticipants.Count);
        Assert.Equal(message.ParticipantObjectIdentifications?.Count ?? 0, bclFromGen.ParticipantObjectIdentifications?.Count ?? 0);
    }

    private static SamlAssertion CreateSyntheticXuaAssertion(string hcidUri) => new()
    {
        Id = "_synth_xua_1",
        IssueInstant = "2026-04-01T12:00:00Z",
        Issuer = new SamlFormattedValue { Value = "https://issuer.example.invalid/xua" },
        Subject = new SamlSubject { NameId = new SamlFormattedValue { Value = "synthetic-47" } },
        AttributeStatements =
        [
            new SamlAttributeStatement
            {
                Attributes =
                [
                    new SamlAttributeEntry
                    {
                        Name = AtnaNamespaces.XspaSubjectIdUri,
                        AttributeValues = [new SamlAttributeValue { StringValue = "Dr. Zoë 李" }],
                    },
                    new SamlAttributeEntry
                    {
                        Name = AtnaNamespaces.XspaOrganizationIdUri,
                        AttributeValues = [new SamlAttributeValue { StringValue = TefcaSyntheticFixtures.SyntheticHomeCommunityOid }],
                    },
                    new SamlAttributeEntry
                    {
                        Name = hcidUri,
                        AttributeValues = [new SamlAttributeValue { StringValue = TefcaSyntheticFixtures.SyntheticHomeCommunityOid }],
                    },
                    new SamlAttributeEntry
                    {
                        Name = AtnaNamespaces.XacmlSubjectRoleUri,
                        AttributeValues =
                        [
                            new SamlAttributeValue
                            {
                                Role = new SamlHl7CodedElement
                                {
                                    Code = "46255001",
                                    CodeSystem = "2.16.840.1.113883.6.96",
                                    CodeSystemName = "SNOMED CT",
                                    DisplayName = "Pharmacist",
                                },
                            },
                        ],
                    },
                    new SamlAttributeEntry
                    {
                        Name = AtnaNamespaces.XspaPurposeOfUseUri,
                        AttributeValues =
                        [
                            new SamlAttributeValue
                            {
                                PurposeOfUse = new SamlHl7CodedElement
                                {
                                    Code = "TREAT",
                                    CodeSystem = "2.16.840.1.113883.3.18.7.1",
                                    CodeSystemName = "nhin-purpose",
                                    DisplayName = "Treatment",
                                },
                            },
                        ],
                    },
                ],
            },
        ],
    };

    private static string SerializeBcl<T>(T value)
    {
        var serializer = new BclSerializer(typeof(T));
        using var sw = new StringWriter();
        serializer.Serialize(sw, value);
        return sw.ToString();
    }

    private static T DeserializeBcl<T>(string xml)
    {
        var serializer = new BclSerializer(typeof(T));
        using var sr = new StringReader(xml);
        return (T)serializer.Deserialize(sr)!;
    }

    private static void AssertSemanticXmlEqual(string expectedXml, string actualXml)
    {
        XElement e = Normalize(XElement.Parse(expectedXml));
        XElement a = Normalize(XElement.Parse(actualXml));
        Assert.True(XNode.DeepEquals(e, a), $"XML mismatch.\nExpected:\n{e}\nActual:\n{a}");
    }

    private static XElement Normalize(XElement element)
    {
        var attrs = element.Attributes()
            .Where(static attr => !attr.IsNamespaceDeclaration)
            .OrderBy(static attr => attr.Name.NamespaceName, StringComparer.Ordinal)
            .ThenBy(static attr => attr.Name.LocalName, StringComparer.Ordinal)
            .Select(static attr => new XAttribute(attr.Name, attr.Value));

        object[] children = element.Nodes()
            .Where(static n => n is not XText t || !string.IsNullOrWhiteSpace(t.Value))
            .Select(static n => n is XElement child ? (object)Normalize(child) : n)
            .ToArray();

        return new XElement(element.Name, attrs, children);
    }

    private static ReadOnlySequence<byte> SplitSequence(byte[] data, int chunkSize)
    {
        if (data.Length == 0)
            return ReadOnlySequence<byte>.Empty;

        ByteSegment? head = null;
        ByteSegment? tail = null;
        int offset = 0;
        while (offset < data.Length)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            var seg = new ByteSegment(data.AsMemory(offset, len), offset);
            if (head is null) head = seg;
            else tail!.SetNext(seg);
            tail = seg;
            offset += len;
        }
        return new ReadOnlySequence<byte>(head!, 0, tail!, tail!.Memory.Length);
    }

    private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
    {
        public ByteSegment(ReadOnlyMemory<byte> memory, long runningIndex)
        {
            Memory = memory;
            RunningIndex = runningIndex;
        }

        public void SetNext(ByteSegment next) => Next = next;
    }
}
