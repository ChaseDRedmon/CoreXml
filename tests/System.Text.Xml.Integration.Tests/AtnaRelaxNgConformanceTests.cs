using System.Text;
using System.Text.Xml.Healthcare.Contracts.Atna;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.RelaxNg;
using Xunit;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Integration.Tests;

public sealed class AtnaRelaxNgConformanceTests
{
    private static readonly RelaxNgSchema s_dicomSchema = CompileEmbeddedSchema();

    [Fact]
    public void All_positive_ATNA_fixtures_validate_against_DICOM_PS315_RNC_from_STX_and_BCL()
    {
        SamlAssertion xua = new()
        {
            Id = "_synth_xua",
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
                            Name = AtnaNamespaces.XspaPurposeOfUseUri,
                            AttributeValues =
                            [
                                new SamlAttributeValue
                                {
                                    PurposeOfUse = new SamlHl7CodedElement
                                    {
                                        Code = "TREAT",
                                        CodeSystem = "2.16.840.1.113883.3.18.7.1",
                                        DisplayName = "Treatment",
                                    },
                                },
                            ],
                        },
                    ],
                },
            ],
        };

        AtnaAuditMessage[] messages =
        [
            AtnaSyntheticFixtures.CreateIti55Audit(AtnaGatewayRole.InitiatingGateway, xua),
            AtnaSyntheticFixtures.CreateIti55Audit(AtnaGatewayRole.RespondingGateway),
            AtnaSyntheticFixtures.CreateIti38Audit(AtnaGatewayRole.InitiatingGateway, xua),
            AtnaSyntheticFixtures.CreateIti38Audit(AtnaGatewayRole.RespondingGateway),
            AtnaSyntheticFixtures.CreateIti39Audit(AtnaGatewayRole.InitiatingGateway, 1, xua),
            AtnaSyntheticFixtures.CreateIti39Audit(AtnaGatewayRole.RespondingGateway, 10),
            AtnaSyntheticFixtures.CreateIti39Audit(AtnaGatewayRole.RespondingGateway, 50),
            AtnaSyntheticFixtures.CreateIti80Audit(AtnaGatewayRole.InitiatingGateway, xua),
            AtnaSyntheticFixtures.CreateIti80Audit(AtnaGatewayRole.RespondingGateway),
            AtnaSyntheticFixtures.CreateSecurityAlertAudit(new AtnaSecurityAlertInput(
                "signature", "AuthenticationFailed", "STX_XUA_SIGNATURE", "/ihe/iti55")),
        ];

        var bcl = new BclSerializer(typeof(AtnaAuditMessage));
        foreach (AtnaAuditMessage msg in messages)
        {
            byte[] stxBytes = StxSerializer.SerializeToUtf8Bytes(msg, AtnaXmlContext.Default);
            RelaxNgValidationResult stxResult = s_dicomSchema.Validate(stxBytes);
            Assert.True(stxResult.IsValid, string.Join("; ", stxResult.Diagnostics.Select(static d => d.Message)));

            using var ms = new MemoryStream();
            bcl.Serialize(ms, msg);
            RelaxNgValidationResult bclResult = s_dicomSchema.Validate(ms.ToArray());
            Assert.True(bclResult.IsValid, string.Join("; ", bclResult.Diagnostics.Select(static d => d.Message)));
        }
    }

    [Theory]
    [InlineData("wrong-order", "<AuditMessage><AuditSourceIdentification AuditSourceID=\"S\"/><EventIdentification EventDateTime=\"2026-04-01T12:00:00Z\" EventOutcomeIndicator=\"0\"><EventID csd-code=\"110112\"/></EventIdentification><ActiveParticipant UserID=\"u\" UserIsRequestor=\"true\"/></AuditMessage>")]
    [InlineData("missing-outcome", "<AuditMessage><EventIdentification EventDateTime=\"2026-04-01T12:00:00Z\"><EventID csd-code=\"110112\"/></EventIdentification><ActiveParticipant UserID=\"u\" UserIsRequestor=\"true\"/><AuditSourceIdentification AuditSourceID=\"S\"/></AuditMessage>")]
    [InlineData("missing-userid", "<AuditMessage><EventIdentification EventDateTime=\"2026-04-01T12:00:00Z\" EventOutcomeIndicator=\"0\"><EventID csd-code=\"110112\"/></EventIdentification><ActiveParticipant UserIsRequestor=\"true\"/><AuditSourceIdentification AuditSourceID=\"S\"/></AuditMessage>")]
    [InlineData("bad-datetime", "<AuditMessage><EventIdentification EventDateTime=\"not-a-date\" EventOutcomeIndicator=\"0\"><EventID csd-code=\"110112\"/></EventIdentification><ActiveParticipant UserID=\"u\" UserIsRequestor=\"true\"/><AuditSourceIdentification AuditSourceID=\"S\"/></AuditMessage>")]
    [InlineData("bad-base64", "<AuditMessage><EventIdentification EventDateTime=\"2026-04-01T12:00:00Z\" EventOutcomeIndicator=\"0\"><EventID csd-code=\"110112\"/></EventIdentification><ActiveParticipant UserID=\"u\" UserIsRequestor=\"true\"/><AuditSourceIdentification AuditSourceID=\"S\"/><ParticipantObjectIdentification ParticipantObjectID=\"P\"><ParticipantObjectIDTypeCode csd-code=\"2\"/><ParticipantObjectDetail type=\"x\" value=\"!!!NOT_BASE64!!!\"/></ParticipantObjectIdentification></AuditMessage>")]
    [InlineData("unexpected-child", "<AuditMessage><EventIdentification EventDateTime=\"2026-04-01T12:00:00Z\" EventOutcomeIndicator=\"0\"><EventID csd-code=\"110112\"/></EventIdentification><ActiveParticipant UserID=\"u\" UserIsRequestor=\"true\"/><AuditSourceIdentification AuditSourceID=\"S\"/><Surprise/></AuditMessage>")]
    public void Negative_fixtures_are_rejected_by_DICOM_PS315_RNC(string caseName, string xml)
    {
        RelaxNgValidationResult result = s_dicomSchema.Validate(Encoding.UTF8.GetBytes(xml));
        Assert.False(result.IsValid, $"Expected negative case '{caseName}' to fail RELAX NG validation.");
        Assert.NotEmpty(result.Diagnostics);
    }

    private static RelaxNgSchema CompileEmbeddedSchema()
    {
        using Stream stream = typeof(AtnaRelaxNgConformanceTests).Assembly.GetManifestResourceStream("Atna.dicom-ps315-a51.rnc")
            ?? throw new InvalidOperationException("Missing embedded Atna.dicom-ps315-a51.rnc resource.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return RelaxNgSchema.CompileCompact(reader.ReadToEnd());
    }
}
