using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Healthcare.Contracts.Atna;
using CoreXml.Healthcare.Contracts.Carequality;
using CoreXml.Healthcare.Contracts.Tefca;
using CoreXml.Serialization;
using System.Xml.Linq;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Integration.Tests;

public sealed class AtnaAuditTests
{
    private static readonly XmlSerializerOptions s_stxOptions = new()
    {
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    };

    [Test]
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
            FailureCode: "CXML_XUA_SIGNATURE",
            EndpointPath: "/ihe/iti55?debug=secret-phi",
            ReplayKeyHashSha256: "ABCDEF0123456789",
            SignerThumbprintSha256: "9876543210FEDCBA"));
        VerifyDicomParity(alert, "ITI-40");
        alert.EventIdentification.EventId.CsdCode.ShouldBe(AtnaCodes.EventSecurityAlert);
        alert.EventIdentification.EventOutcomeIndicator.ShouldBe(AtnaCodes.OutcomeSeriousFailure);
        string alertXml = StxSerializer.Serialize(alert, AtnaXmlContext.Default);
        alertXml.ShouldNotContain("secret-phi",Case.Sensitive);
        alertXml.ShouldNotContain("synthetic-47",Case.Sensitive);
    }

    [Test]
    public void Iti40_Xua_mapper_supports_both_homeCommunityId_uris()
    {
        foreach (string hcidUri in new[] { AtnaNamespaces.SamlHomeCommunityIdUri, AtnaNamespaces.NhinHomeCommunityIdUri })
        {
            SamlAssertion xua = CreateSyntheticXuaAssertion(hcidUri);
            AtnaActiveParticipant human = AtnaSyntheticFixtures.MapXuaParticipant(xua, out List<AtnaCodedValue> purposes, out string? hcid);
            human.UserIsRequestor.ShouldBeTrue();
            human.UserName.ShouldBe("Dr. Zoë 李");
            hcid.ShouldBe("urn:oid:2.16.840.1.113883.3.99999.1");
            human.UserId.ShouldContain("synthetic-47@https://issuer.example.invalid/xua",Case.Sensitive);
            human.RoleIdCodes.ShouldNotBeNull();
            human.RoleIdCodes![0].CsdCode.ShouldBe("46255001");
            purposes.ShouldHaveSingleItem();
            purposes[0].CsdCode.ShouldBe("TREAT");
        }
    }

    [Test]
    public void Legacy_Rfc3881_AuditMessage_hits_fast_path_and_matches_bcl()
    {
        AtnaRfc3881AuditMessage msg = AtnaSyntheticFixtures.CreateRfc3881Iti38Audit();
        AtnaXmlContext.Default.TrySerialize(typeof(AtnaRfc3881AuditMessage), msg, out byte[]? genBytes).ShouldBeTrue();
        genBytes.ShouldNotBeNull();
        AtnaXmlContext.Default.TryDeserialize(typeof(AtnaRfc3881AuditMessage), genBytes!, out object? genObj).ShouldBeTrue();
        var roundTrip = genObj.ShouldBeOfType<AtnaRfc3881AuditMessage>();
        roundTrip.EventIdentification.EventId.Code.ShouldBe("110112");

        string reflXml = StxSerializer.Serialize(msg, s_stxOptions);
        string bclXml = SerializeBcl(msg);
        AssertSemanticXmlEqual(bclXml, Encoding.UTF8.GetString(genBytes!));
        AssertSemanticXmlEqual(bclXml, reflXml);

        var bclParsed = DeserializeBcl<AtnaRfc3881AuditMessage>(Encoding.UTF8.GetString(genBytes!));
        bclParsed.ParticipantObjectIdentifications![0].ParticipantObjectDetails![1].DecodeUtf8().ShouldBe(TefcaSyntheticFixtures.SyntheticResponderCommunityOid);
    }
    [TestCase(4 * 1024)]
    [TestCase(64 * 1024)]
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
        parsed.ShouldNotBeNull();
        parsed!.ActiveParticipants[2].UserName.ShouldBe("Dr. Zoë 李");
        parsed.EventIdentification.EventOutcomeDescription.ShouldBe("Check <tag> & \"quote\" 'apos'");
        parsed.ParticipantObjectIdentifications![1].ParticipantObjectQuery.ShouldBe(query);
    }
    [TestCase(1)]
    [TestCase(3)]
    [TestCase(7)]
    [TestCase(17)]
    [TestCase(64)]
    public void Rfc5424_and_Rfc6587_framing_round_trips_multi_frame_chunked_streams(int chunkSize)
    {
        AtnaAuditMessage msg1 = AtnaSyntheticFixtures.CreateIti55Audit(AtnaGatewayRole.InitiatingGateway);
        msg1.ActiveParticipants[2].UserName = "Dr. Zoë 李";
        AtnaAuditMessage msg2 = AtnaSyntheticFixtures.CreateSecurityAlertAudit(new AtnaSecurityAlertInput(
            "replay", "AuthenticationFailed", "CXML_XUA_REPLAY", "/ihe/iti38\r\n#frag?tok=secret"));

        var wire = new ArrayBufferWriter<byte>();
        AtnaSyslogFraming.WriteOctetCountedFrame(wire, msg1);
        AtnaSyslogFraming.WriteOctetCountedFrame(wire, msg2, new AtnaSyslogHeader(Facility: 10, Severity: 4, MsgId: "IHE+RFC-3881"));

        ReadOnlySequence<byte> chunked = SplitSequence(wire.WrittenSpan.ToArray(), chunkSize);
        var frames = new List<AtnaParsedSyslogFrame>();
        while (AtnaSyslogFraming.TryReadOctetCountedFrame(ref chunked, out AtnaParsedSyslogFrame f))
            frames.Add(f);

        chunked.IsEmpty.ShouldBeTrue();
        frames.Count.ShouldBe(2);
        frames[0].HasUtf8Bom.ShouldBeTrue();
        frames[0].Priority.ShouldBe(85);
        frames[1].Priority.ShouldBe(84);
        frames[0].MsgId.ShouldBe(AtnaNamespaces.Rfc5424MsgId);

        AtnaAuditMessage? back1 = StxSerializer.Deserialize<AtnaAuditMessage>(frames[0].XmlPayload.Span, AtnaXmlContext.Default);
        AtnaAuditMessage? back2 = StxSerializer.Deserialize<AtnaAuditMessage>(frames[1].XmlPayload.Span, AtnaXmlContext.Default);
        back1!.ActiveParticipants[2].UserName.ShouldBe("Dr. Zoë 李");
        back2!.EventIdentification.EventId.CsdCode.ShouldBe(AtnaCodes.EventSecurityAlert);
        back2.ParticipantObjectIdentifications![0].ParticipantObjectId.ShouldBe("/ihe/iti38");
    }

    [Test]
    public void Rfc6587_deframer_rejects_malformed_and_oversized_frames_and_waits_for_truncation()
    {
        // Truncated frame returns false without consuming bytes
        var partial = new ReadOnlySequence<byte>("50 <85>1 2026-04-01T12:00:00Z"u8.ToArray());
        AtnaSyslogFraming.TryReadOctetCountedFrame(ref partial, out _).ShouldBeFalse();
        partial.Length.ShouldBe(29);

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
            InvalidDataException ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() =>
            {
                var seq = new ReadOnlySequence<byte>(badBytes);
                AtnaSyslogFraming.TryReadOctetCountedFrame(ref seq, out _, maxFrameBytes: 1024, requireUtf8Bom: true);
            });
            ex.Message.ShouldContain(expectedSubstr,Case.Sensitive);

            InvalidDataException spanEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() =>
                AtnaSyslogFraming.TryReadOctetCountedFrame(badBytes, out _, out _, maxFrameBytes: 1024, requireUtf8Bom: true));
            spanEx.Message.ShouldContain(expectedSubstr,Case.Sensitive);
        }

        // Prefix digit overflow (> 10 digits) even with int.MaxValue maxFrameBytes
        InvalidDataException prefixEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() =>
        {
            var seq = new ReadOnlySequence<byte>("10000000000 "u8.ToArray());
            AtnaSyslogFraming.TryReadOctetCountedFrame(ref seq, out _, maxFrameBytes: int.MaxValue, requireUtf8Bom: true);
        });
        prefixEx.Message.ShouldContain("maximum length",Case.Sensitive);

        // Partial header with explicit null TimestampUtc fails Validate() rather than silently resetting Facility
        var writer = new ArrayBufferWriter<byte>();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            AtnaSyslogFraming.WriteOctetCountedFrame(writer, "<AuditMessage/>"u8, header: new AtnaSyslogHeader(Facility: 12, TimestampUtc: null!)));

        // Oversized write fails closed
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() =>
            AtnaSyslogFraming.WriteOctetCountedFrame(writer, "<AuditMessage/>"u8, maxFrameBytes: 10));

        // Oversized header fails closed
        var badHeader = new AtnaSyslogHeader(Hostname: "bad host\r\n");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            AtnaSyslogFraming.WriteOctetCountedFrame(writer, "<AuditMessage/>"u8, header: badHeader));
    }

    private static void VerifyDicomParity(AtnaAuditMessage message, string expectedTransaction)
    {
        AtnaXmlContext.Default.TrySerialize(typeof(AtnaAuditMessage), message, out byte[]? genBytes).ShouldBeTrue();
        genBytes.ShouldNotBeNull();
        AtnaXmlContext.Default.TryDeserialize(typeof(AtnaAuditMessage), genBytes!, out object? genObj).ShouldBeTrue();
        var genParsed = genObj.ShouldBeOfType<AtnaAuditMessage>();
        genParsed.EventIdentification.EventTypeCodes![0].CsdCode.ShouldBe(expectedTransaction);

        string genXml = Encoding.UTF8.GetString(genBytes!);
        string reflXml = StxSerializer.Serialize(message, s_stxOptions);
        string bclXml = SerializeBcl(message);
        AssertSemanticXmlEqual(bclXml, genXml);
        AssertSemanticXmlEqual(bclXml, reflXml);

        AtnaAuditMessage bclFromGen = DeserializeBcl<AtnaAuditMessage>(genXml);
        bclFromGen.EventIdentification.EventId.CsdCode.ShouldBe(message.EventIdentification.EventId.CsdCode);
        bclFromGen.ActiveParticipants.Count.ShouldBe(message.ActiveParticipants.Count);
        (bclFromGen.ParticipantObjectIdentifications?.Count ?? 0).ShouldBe(message.ParticipantObjectIdentifications?.Count ?? 0);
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
        XNode.DeepEquals(e, a).ShouldBeTrue($"XML mismatch.\nExpected:\n{e}\nActual:\n{a}");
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
