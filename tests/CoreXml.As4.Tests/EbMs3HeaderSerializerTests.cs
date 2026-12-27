using System.Text;
using CoreXml.As4;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.As4.Tests;

public sealed class EbMs3HeaderSerializerTests
{
    private static EbMs3UserMessage CreateSampleUserMessage(string messageId = "msg-1@sender.example.invalid") =>
        new(
            new EbMs3MessageInfo(new DateTimeOffset(2026, 12, 19, 4, 0, 0, TimeSpan.Zero), messageId, "ref-0@sender.example.invalid"),
            new EbMs3PartyInfo(
                new EbMs3Party([new EbMs3PartyId("urn:oasis:names:tc:ebcore:partyid-type:unregistered:sender", "sender-type")], "http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/initiator"),
                new EbMs3Party([new EbMs3PartyId("urn:oasis:names:tc:ebcore:partyid-type:unregistered:receiver", "receiver-type")], "http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/responder")),
            new EbMs3CollaborationInfo(
                new EbMs3Service("urn:example:as4:service", "svc-type"),
                "SubmitDocument",
                "conv-42",
                new EbMs3AgreementRef("urn:example:agreement:1", "agr-type", "pmode-1")),
            [
                new EbMs3Property("originalSender", "urn:example:orig-sender", "string"),
                new EbMs3Property("finalRecipient", "urn:example:final-recipient"),
            ],
            [
                new EbMs3PartInfo(
                    "cid:payload-1@sender.example.invalid",
                    [
                        new EbMs3Property(As4Namespaces.MimeTypeProperty, "application/xml"),
                        new EbMs3Property(As4Namespaces.CompressionTypeProperty, As4Namespaces.ApplicationGzip),
                    ]),
            ],
            Mpc: "http://example.invalid/mpc/invoices");

    [Test]
    public void UserMessage_RoundTrips_AllFields()
    {
        var input = new EbMs3Messaging(UserMessage: CreateSampleUserMessage(), WsuId: "msg-wsu-1");
        byte[] utf8 = EbMs3HeaderSerializer.SerializeToUtf8Bytes(input);
        EbMs3Messaging parsed = EbMs3HeaderSerializer.Parse(utf8);

        parsed.SignalMessage.ShouldBeNull();
        parsed.WsuId.ShouldBe("msg-wsu-1");
        parsed.UserMessage.ShouldNotBeNull();
        EbMs3UserMessage u = parsed.UserMessage!;
        u.Mpc.ShouldBe("http://example.invalid/mpc/invoices");
        u.MessageInfo.MessageId.ShouldBe("msg-1@sender.example.invalid");
        u.MessageInfo.RefToMessageId.ShouldBe("ref-0@sender.example.invalid");
        u.PartyInfo.From.PartyIds[0].Value.ShouldBe("urn:oasis:names:tc:ebcore:partyid-type:unregistered:sender");
        u.PartyInfo.From.PartyIds[0].Type.ShouldBe("sender-type");
        u.CollaborationInfo.AgreementRef!.Value.ShouldBe("urn:example:agreement:1");
        u.CollaborationInfo.AgreementRef.PMode.ShouldBe("pmode-1");
        u.CollaborationInfo.Service.Value.ShouldBe("urn:example:as4:service");
        u.CollaborationInfo.Action.ShouldBe("SubmitDocument");
        u.CollaborationInfo.ConversationId.ShouldBe("conv-42");
        u.MessageProperties!.Count.ShouldBe(2);
        (u.PayloadInfo!).ShouldHaveSingleItem();
        u.PayloadInfo![0].Href.ShouldBe("cid:payload-1@sender.example.invalid");
        u.PayloadInfo[0].PartProperties!.Count.ShouldBe(2);
    }

    [Test]
    public void SignalMessage_Receipt_RoundTrips_NrrInformation()
    {
        string digestB64 = Convert.ToBase64String(new byte[32]);
        var receipt = new EbMs3Messaging(SignalMessage: new EbMs3SignalMessage(
            new EbMs3MessageInfo(DateTimeOffset.UtcNow, "rcpt-1@rx.example.invalid", "msg-1@tx.example.invalid"),
            Receipt: new EbMs3Receipt([
                new EbMs3NonRepudiationReference(
                    "#msg-1",
                    XmlSecurityAlgorithmUris.Sha256,
                    digestB64,
                    [XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments],
                    "eb"),
                new EbMs3NonRepudiationReference(
                    "cid:att-1@tx.example.invalid",
                    XmlSecurityAlgorithmUris.Sha256,
                    digestB64),
            ])));

        byte[] utf8 = EbMs3HeaderSerializer.SerializeToUtf8Bytes(receipt);
        EbMs3Messaging parsed = EbMs3HeaderSerializer.Parse(utf8);

        parsed.UserMessage.ShouldBeNull();
        (parsed.SignalMessage?.Receipt).ShouldNotBeNull();
        parsed.SignalMessage!.MessageInfo.RefToMessageId.ShouldBe("msg-1@tx.example.invalid");
        parsed.SignalMessage.Receipt!.References.Count.ShouldBe(2);
        parsed.SignalMessage.Receipt.References[0].Uri.ShouldBe("#msg-1");
        parsed.SignalMessage.Receipt.References[0].InclusiveNamespacesPrefixList.ShouldBe("eb");
        parsed.SignalMessage.Receipt.References[1].Uri.ShouldBe("cid:att-1@tx.example.invalid");
    }

    [Test]
    public void SignalMessage_PullRequest_And_Error_RoundTrip()
    {
        var pull = new EbMs3Messaging(SignalMessage: new EbMs3SignalMessage(
            new EbMs3MessageInfo(DateTimeOffset.UtcNow, "pull-1@rx.example.invalid"),
            PullRequest: new EbMs3PullRequest("http://example.invalid/mpc/pull")));
        EbMs3Messaging parsedPull = EbMs3HeaderSerializer.Parse(EbMs3HeaderSerializer.SerializeToUtf8Bytes(pull));
        parsedPull.SignalMessage!.PullRequest!.Mpc.ShouldBe("http://example.invalid/mpc/pull");

        var err = new EbMs3Messaging(SignalMessage: new EbMs3SignalMessage(
            new EbMs3MessageInfo(DateTimeOffset.UtcNow, "err-1@rx.example.invalid", "msg-9@tx.example.invalid"),
            Errors: [
                new EbMs3Error(
                    "EBMS:0004",
                    "failure",
                    "Other",
                    "Invalid signature",
                    "msg-9@tx.example.invalid",
                    "Content",
                    "Security",
                    "en")
            ]));
        EbMs3Messaging parsedErr = EbMs3HeaderSerializer.Parse(EbMs3HeaderSerializer.SerializeToUtf8Bytes(err));
        EbMs3Error e = (parsedErr.SignalMessage!.Errors!).ShouldHaveSingleItem();
        e.ErrorCode.ShouldBe("EBMS:0004");
        e.Severity.ShouldBe("failure");
        e.ShortDescription.ShouldBe("Other");
        e.Description.ShouldBe("Invalid signature");
        e.RefToMessageInError.ShouldBe("msg-9@tx.example.invalid");
        e.DescriptionLanguage.ShouldBe("en");
    }
    [TestCase("AS4_DUPLICATE_MSGID","""
        <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/">
          <eb:UserMessage>
            <eb:MessageInfo>
              <eb:Timestamp>2026-12-19T04:00:00Z</eb:Timestamp>
              <eb:MessageId>a</eb:MessageId>
              <eb:MessageId>b</eb:MessageId>
            </eb:MessageInfo>
            <eb:PartyInfo>
              <eb:From><eb:PartyId>s</eb:PartyId><eb:Role>r</eb:Role></eb:From>
              <eb:To><eb:PartyId>t</eb:PartyId><eb:Role>r</eb:Role></eb:To>
            </eb:PartyInfo>
            <eb:CollaborationInfo><eb:Service>S</eb:Service><eb:Action>A</eb:Action><eb:ConversationId>C</eb:ConversationId></eb:CollaborationInfo>
          </eb:UserMessage>
        </eb:Messaging>
        """,As4FailureKind.DuplicateElement)]
    [TestCase("AS4_DUPLICATE_CID","""
        <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/">
          <eb:UserMessage>
            <eb:MessageInfo><eb:Timestamp>2026-12-19T04:00:00Z</eb:Timestamp><eb:MessageId>m1</eb:MessageId></eb:MessageInfo>
            <eb:PartyInfo>
              <eb:From><eb:PartyId>s</eb:PartyId><eb:Role>r</eb:Role></eb:From>
              <eb:To><eb:PartyId>t</eb:PartyId><eb:Role>r</eb:Role></eb:To>
            </eb:PartyInfo>
            <eb:CollaborationInfo><eb:Service>S</eb:Service><eb:Action>A</eb:Action><eb:ConversationId>C</eb:ConversationId></eb:CollaborationInfo>
            <eb:PayloadInfo>
              <eb:PartInfo href="cid:dup@example.invalid"/>
              <eb:PartInfo href="cid:dup@example.invalid"/>
            </eb:PayloadInfo>
          </eb:UserMessage>
        </eb:Messaging>
        """,As4FailureKind.DuplicateContentId)]
    [TestCase("AS4_COMMENT_IN_ID","""
        <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/">
          <eb:UserMessage>
            <eb:MessageInfo><eb:Timestamp>2026-12-19T04:00:00Z</eb:Timestamp><eb:MessageId>m<!--evil-->1</eb:MessageId></eb:MessageInfo>
            <eb:PartyInfo>
              <eb:From><eb:PartyId>s</eb:PartyId><eb:Role>r</eb:Role></eb:From>
              <eb:To><eb:PartyId>t</eb:PartyId><eb:Role>r</eb:Role></eb:To>
            </eb:PartyInfo>
            <eb:CollaborationInfo><eb:Service>S</eb:Service><eb:Action>A</eb:Action><eb:ConversationId>C</eb:ConversationId></eb:CollaborationInfo>
          </eb:UserMessage>
        </eb:Messaging>
        """,As4FailureKind.InvalidMessage)]
    [TestCase("AS4_DTD","""
        <!DOCTYPE foo [<!ENTITY xxe "bar">]>
        <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/"/>
        """,As4FailureKind.InvalidMessage)]
    [TestCase("AS4_BOTH_USER_AND_SIGNAL","""
        <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/">
          <eb:UserMessage>
            <eb:MessageInfo><eb:Timestamp>2026-12-19T04:00:00Z</eb:Timestamp><eb:MessageId>m1</eb:MessageId></eb:MessageInfo>
            <eb:PartyInfo>
              <eb:From><eb:PartyId>s</eb:PartyId><eb:Role>r</eb:Role></eb:From>
              <eb:To><eb:PartyId>t</eb:PartyId><eb:Role>r</eb:Role></eb:To>
            </eb:PartyInfo>
            <eb:CollaborationInfo><eb:Service>S</eb:Service><eb:Action>A</eb:Action><eb:ConversationId>C</eb:ConversationId></eb:CollaborationInfo>
          </eb:UserMessage>
          <eb:SignalMessage>
            <eb:MessageInfo><eb:Timestamp>2026-12-19T04:00:00Z</eb:Timestamp><eb:MessageId>s1</eb:MessageId></eb:MessageInfo>
            <eb:PullRequest/>
          </eb:SignalMessage>
        </eb:Messaging>
        """,As4FailureKind.DuplicateElement)]
    public void Parse_Rejects_Invalid_Or_Duplicate_Structures(string _, string xml, As4FailureKind expectedKind)
    {
        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() => EbMs3HeaderSerializer.Parse(Encoding.UTF8.GetBytes(xml)));
        ex.FailureKind.ShouldBe(expectedKind);
    }

    [Test]
    public void Parse_Rejects_Banned_Sha1_Digest_In_Receipt()
    {
        string xml = $"""
            <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/">
              <eb:SignalMessage>
                <eb:MessageInfo><eb:Timestamp>2026-12-19T04:00:00Z</eb:Timestamp><eb:MessageId>r1</eb:MessageId></eb:MessageInfo>
                <eb:Receipt>
                  <ebbp:NonRepudiationInformation xmlns:ebbp="http://docs.oasis-open.org/ebxml-bp/ebbp-signals-2.0">
                    <ebbp:MessagePartNRInformation>
                      <ds:Reference xmlns:ds="http://www.w3.org/2000/09/xmldsig#" URI="#body">
                        <ds:DigestMethod Algorithm="http://www.w3.org/2000/09/xmldsig#sha1"/>
                        <ds:DigestValue>{Convert.ToBase64String(new byte[20])}</ds:DigestValue>
                      </ds:Reference>
                    </ebbp:MessagePartNRInformation>
                  </ebbp:NonRepudiationInformation>
                </eb:Receipt>
              </eb:SignalMessage>
            </eb:Messaging>
            """;

        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() => EbMs3HeaderSerializer.Parse(Encoding.UTF8.GetBytes(xml)));
        ex.FailureKind.ShouldBe(As4FailureKind.AlgorithmNotAllowed);
    }
    [TestCase("undeclared-elem","""<eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/"><x:Bad/></eb:Messaging>""","AS4_UNDECLARED_NAMESPACE")]
    [TestCase("undeclared-attr","""<eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/" x:bad="1"/>""","AS4_UNDECLARED_NAMESPACE")]
    [TestCase("bad-xml-prefix","""<eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/" xmlns:xml="http://wrong.invalid"/>""","AS4_MALFORMED_XML")]
    [TestCase("reserved-xmlns","""<eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/" xmlns:xmlns="http://www.w3.org/2000/xmlns/"/>""","AS4_MALFORMED_XML")]
    [TestCase("prefix-undeclare-xml10","""<eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/" xmlns:p="urn:p"><eb:SignalMessage xmlns:p=""/></eb:Messaging>""","AS4_MALFORMED_XML")]
    public void Parse_Enforces_Namespaces10_Rules(string _, string xml, string expectedCode)
    {
        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() => EbMs3HeaderSerializer.Parse(Encoding.UTF8.GetBytes(xml)));
        ex.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        ex.FailureCode.ShouldBe(expectedCode);
    }

    [Test]
    public void Parse_Handles_DefaultNamespace_UnprefixedAttr_XmlPrefix_And_DuplicateExpandedAttr()
    {
        const string validXml = """
            <Messaging xmlns="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/">
              <SignalMessage>
                <MessageInfo><Timestamp>2026-12-19T04:00:00Z</Timestamp><MessageId>s-ns-1</MessageId></MessageInfo>
                <PullRequest mpc="urn:mpc"/>
                <Error errorCode="EBMS:0001" severity="warning">
                  <Description xml:lang="en">ok</Description>
                </Error>
              </SignalMessage>
            </Messaging>
            """;
        EbMs3Messaging parsed = EbMs3HeaderSerializer.Parse(Encoding.UTF8.GetBytes(validXml));
        parsed.SignalMessage!.PullRequest!.Mpc.ShouldBe("urn:mpc");
        parsed.SignalMessage.Errors![0].DescriptionLanguage.ShouldBe("en");

        const string dupExpandedXml = """
            <eb:Messaging xmlns:eb="http://docs.oasis-open.org/ebxml-msg/ebms/v3.0/ns/core/200704/"
                          xmlns:a="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"
                          xmlns:b="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"
                          a:Id="id1" b:Id="id2"/>
            """;
        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() => EbMs3HeaderSerializer.Parse(Encoding.UTF8.GetBytes(dupExpandedXml)));
        ex.FailureKind.ShouldBe(As4FailureKind.DuplicateElement);
        ex.FailureCode.ShouldBe("AS4_DUPLICATE_ATTRIBUTE");
    }
}
