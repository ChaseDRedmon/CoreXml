using System.Globalization;
using System.Text.Json;
using CoreXml.Healthcare.Contracts.Tefca;
using System.Xml.Linq;
using static CoreXml.Healthcare.Contracts.Tefca.TefcaNamespaces;
using static CoreXml.Healthcare.Contracts.Tefca.XdsMetadataFixtures;
using static CoreXml.CoreWCF.Tests.XdsWire;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests;

public sealed class XdsMetadataTests
{
    private static readonly string[] Modes = ["stock", "reflection", "generated"];
    private static readonly XNamespace Rim = EbXmlRim;
    private static readonly XNamespace Rs = EbXmlRs;
    [TestCase("stock")]
    [TestCase("reflection")]
    [TestCase("generated")]
    public async Task Xca_and_xcdr_preserve_metadata_and_attachments_through_the_gateway(string mode)
    {
        var gateway = new XdsGateway();
        using var host = gateway.Open(mode);
        using var client = XdsGateway.Connect(host);
        int sent = 0;
        foreach (string scenario in new[] { "query", "all-dates", "retrieve", "provide", "queued", "unavailable", "bad-size", "bad-hash" })
        {
            string id = "urn:uuid:" + Guid.NewGuid().ToString("D");
            var (path, action, expected, body) = Case(scenario, mode);
            gateway.DeliveryCode = scenario switch
            {
                "queued" => "DocumentQueued",
                "unavailable" => "XDSUnavailableCommunity",
                _ => null,
            };
            var request = Encode(new Uri(client.BaseAddress, path), action, id, body);
            var reply = await request.SendAsync(client, path, CancellationToken.None);
            XElement result = await reply.BodyAsync(expected, id);
            gateway.Calls.ShouldBe(++sent);
            switch (action)
            {
                case Iti38Action:
                    var slots = gateway.LastQuery.AdhocQuery.Slots;
                    XdsGateway.Value(slots, "$XDSDocumentEntryType").ShouldBe($"('{Stable}','{OnDemand}')");
                    slots.Count.ShouldBe(scenario is "query" ? 5 : 3);
                    if (scenario is "query")
                    {
                        XdsGateway.Value(slots, "$XDSDocumentEntryServiceStartTimeTo").ShouldBe("20261202000000");
                        XdsGateway.Value(slots, "$XDSDocumentEntryServiceStopTimeFrom").ShouldBe("20261201000000");
                    }
                    foreach (var reader in Modes)
                    {
                        var query = Read<Iti38AdhocQueryResponse>(result, reader);
                        query.RequestId.ShouldBe(gateway.LastQuery.Id);
                        query.StartIndex.ShouldBe("0");
                        query.TotalResultCount.ShouldBe("2");
                        var entries = query.RegistryObjectList.ExtrinsicObjects;
                        NUnit.Framework.Assert.That(entries.Select(e => e.ObjectType), Is.EqualTo([Stable, OnDemand]).Using((IEqualityComparer<string>)StringComparer.Ordinal));
                        foreach (var entry in entries)
                        {
                            entry.Classifications.ShouldAllMatch(item => item.ObjectType.ShouldBe(                                "urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:Classification"));
                            entry.ExternalIdentifiers.ShouldAllMatch(item => item.ObjectType.ShouldBe(                                "urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:ExternalIdentifier"));
                        }
                        XdsGateway.Value(entries[0].Slots, "hash").Length.ShouldBe(40);
                        entries[1].Slots.Any(s => s.Name is "hash" or "size" or "creationTime").ShouldBeFalse();
                        entries[1].Name.LocalizedStrings.ShouldHaveSingleItem().Language.ShouldBe("en-US");
                    }
                    break;
                case Iti39Action:
                    var source = gateway.LastRetrieve.DocumentRequests.ShouldHaveSingleItem();
                    source.HomeCommunityId.ShouldBe(TefcaSyntheticFixtures.SyntheticResponderCommunityOid);
                    foreach (var reader in Modes)
                    {
                        var doc = Read<Iti39RetrieveDocumentSetResponse>(result, reader).DocumentResponses.ShouldHaveSingleItem();
                        doc.HomeCommunityId.ShouldBe(source.HomeCommunityId);
                        doc.DocumentUniqueId.ShouldBe(source.DocumentUniqueId);
                        doc.RepositoryUniqueId.ShouldBe(source.RepositoryUniqueId);
                        doc.NewRepositoryUniqueId.ShouldBe(TefcaSyntheticFixtures.SyntheticRepositoryOid + ".1");
                        doc.NewDocumentUniqueId.ShouldBe(TefcaSyntheticFixtures.SyntheticRepositoryOid + ".3000.1");
                        doc.Document.ShouldBe(TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(8192));
                    }
                    break;
                case Iti80Action:
                    var delivery = gateway.LastDelivery.Request;
                    AssertDelivery(delivery, scenario);
                    // IHE TF-3 4.2.4.1 narrows ebRS simple content to an empty body.
                    result.Descendants(Rs + "RegistryError").ShouldAllMatch(error => error.Nodes().ShouldBeEmpty());
                    foreach (var reader in Modes)
                    {
                        var response = Read<EbXmlRegistryResponse>(result, reader);
                        response.RequestId.ShouldBe(delivery.SubmitObjectsRequest.Id);
                        string code = scenario is "bad-size" or "bad-hash" ? "XDSRepositoryMetadataError" : gateway.DeliveryCode;
                        AssertDeliveryResult(response, code);
                    }
                    break;
                default: throw new InvalidDataException(action);
            }
            Capture(mode, scenario, request, reply);
        }
    }

    private static void AssertDelivery(Iti80ProvideAndRegisterDocumentSetRequest model, string scenario)
    {
        var list = model.SubmitObjectsRequest.RegistryObjectList;
        var package = list.RegistryPackages.ShouldHaveSingleItem();
        var identity = list.Classifications.ShouldHaveSingleItem();
        identity.ClassificationNode.ShouldBe(SubmissionNode);
        identity.ClassificationScheme.ShouldBeNull();
        identity.ClassifiedObject.ShouldBe(package.Id);
        package.Status.ShouldBe(Approved);
        identity.ObjectType.ShouldBe("urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:Classification");
        package.ObjectType.ShouldBe("urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:RegistryPackage");
        package.Description.LocalizedStrings.ShouldHaveSingleItem().Language.ShouldBe("en-US");
        package.ExternalIdentifiers.Count.ShouldBe(3);
        list.ExtrinsicObjects.Count.ShouldBe(2);
        model.Documents.Count.ShouldBe(2);
        for (int i = 0; i < 2; i++)
        {
            var entry = list.ExtrinsicObjects[i];
            var payload = model.Documents[i];
            var expected = TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(4096 * (i + 1));
            payload.Content.ShouldBe(expected);
            entry.Id.ShouldBe(payload.Id);
            entry.Classifications.Count.ShouldBe(7);
            entry.ExternalIdentifiers.Count.ShouldBe(2);
            list.Associations[i].SourceObject.ShouldBe(package.Id);
            list.Associations[i].TargetObject.ShouldBe(payload.Id);
            XdsGateway.Value(entry.Slots, "size").ShouldBe(i == 1 && scenario is "bad-size" ? "1" : expected.Length.ToString(CultureInfo.InvariantCulture));
            XdsGateway.Value(entry.Slots, "hash").ShouldBe(i == 1 && scenario is "bad-hash" ? new string('0', 40) : DocumentHash(expected));
        }
    }

    private static void AssertDeliveryResult(EbXmlRegistryResponse response, string code)
    {
        string suffix = code is null or "DocumentQueued" ? ":Success" : ":Failure";
        response.Status.ShouldEndWith(suffix, Shouldly.Case.Sensitive);
        if (code is null)
        {
            response.RegistryErrorList.ShouldBeNull();
            return;
        }
        var error = response.RegistryErrorList.Errors.ShouldHaveSingleItem();
        error.ErrorCode.ShouldBe(code);
        response.RegistryErrorList.HighestSeverity.ShouldBe(code is "DocumentQueued" ? Warning : Error);
        error.Severity.ShouldBe(response.RegistryErrorList.HighestSeverity);
        string.IsNullOrWhiteSpace(error.CodeContext).ShouldBeFalse();
        string.IsNullOrEmpty(error.Text).ShouldBeTrue();
        error.Location.ShouldBe(TefcaSyntheticFixtures.SyntheticResponderCommunityOid);
    }

    private static void Capture(string mode, string scenario, XdsWire request, XdsWire reply)
    {
        if (Environment.GetEnvironmentVariable("STX_XDS_WIRE_DIR") is not { Length: > 0 } root) return;
#if DEBUG
        const string config = "Debug";
#else
        const string config = "Release";
#endif
        string directory = Path.Combine(root, config, Environment.Version.ToString());
        Directory.CreateDirectory(directory);
        using var output = File.Open(Path.Combine(directory, mode + "-" + scenario + ".json"), FileMode.CreateNew);
        JsonSerializer.Serialize(output, new { Request = request, Reply = reply });
    }
    [TestCase("stock")]
    [TestCase("reflection")]
    [TestCase("generated")]
    public void Models_preserve_optional_members_and_expanded_names(string writer)
    {
        var request = FindDocuments();
        request.StartIndex = "04";
        request.MaxResults = "10";
        request.RequestSlotList = new() { Slots = [new() { Name = "test", ValueList = new() { Values = ["option"] } }] };
        var response = QueryResult();
        response.ResponseSlotList = request.RequestSlotList;
        var list = response.RegistryObjectList;
        list.ExternalIdentifiers = [list.ExtrinsicObjects[0].ExternalIdentifiers[0]];
        list.ExtrinsicObjects[0].ExternalIdentifiers.RemoveAt(0);
        list.Classifications = [list.ExtrinsicObjects[0].Classifications[0]];
        list.ExtrinsicObjects[0].Classifications.RemoveAt(0);
        var query = Write(request, writer);
        var results = Write(response, writer);
        query.Elements().First().Name.ShouldBe(Rs + "RequestSlotList");
        results.Elements().First().Name.ShouldBe(Rs + "ResponseSlotList");
        results.Descendants(Rim + "LocalizedString").ShouldAllMatch(text =>
        {
            ((string)text.Attribute(XNamespace.Xml + "lang")).ShouldBe("en-US");
            text.Attribute("lang").ShouldBeNull();
        });

        var generic = Retrieve();
        generic.DocumentRequests[0].HomeCommunityId = null;
        var genericReply = RetrievalResult();
        var doc = genericReply.DocumentResponses[0];
        doc.HomeCommunityId = doc.NewRepositoryUniqueId = doc.NewDocumentUniqueId = null;
        XElement retrieve = Write(generic, writer);
        XElement retrieved = Write(genericReply, writer);
        retrieve.Descendants(XName.Get("HomeCommunityId", XdsB)).ShouldBeEmpty();
        retrieved.Descendants().Any(x => x.Name.LocalName is "HomeCommunityId" or "NewRepositoryUniqueId" or "NewDocumentUniqueId").ShouldBeFalse();
        // Generic ebRS allows text and an omitted highestSeverity. Keep this separate
        // from the IHE receiver and never send this generic example as an XCDR reply.
        var warning = DeliveryResult("DocumentQueued");
        warning.RegistryErrorList.Errors.Single().Text = "Generic ebRS text & detail";
        warning.RegistryErrorList.HighestSeverity = null;
        warning.ResponseSlotList = request.RequestSlotList;
        var delivery = Write(warning, writer);
        delivery.Element(Rs + "RegistryErrorList").Attribute("highestSeverity").ShouldBeNull();

        foreach (var reader in Modes)
        {
            var input = Read<Iti38AdhocQueryRequest>(query, reader);
            input.StartIndex.ShouldBe("04");
            input.MaxResults.ShouldBe("10");
            XdsGateway.Value(input.RequestSlotList.Slots, "test").ShouldBe("option");
            var output = Read<Iti38AdhocQueryResponse>(results, reader);
            XdsGateway.Value(output.ResponseSlotList.Slots, "test").ShouldBe("option");
            var items = output.RegistryObjectList;
            items.ExternalIdentifiers.ShouldHaveSingleItem().Value.ShouldBe(list.ExternalIdentifiers[0].Value);
            items.Classifications.ShouldHaveSingleItem().ClassificationScheme.ShouldBe(list.Classifications[0].ClassificationScheme);
            Read<Iti39RetrieveDocumentSetRequest>(retrieve, reader).DocumentRequests.ShouldHaveSingleItem().HomeCommunityId.ShouldBeNull();
            var readDoc = Read<Iti39RetrieveDocumentSetResponse>(retrieved, reader).DocumentResponses.ShouldHaveSingleItem();
            readDoc.HomeCommunityId.ShouldBeNull();
            readDoc.NewRepositoryUniqueId.ShouldBeNull();
            readDoc.NewDocumentUniqueId.ShouldBeNull();
            var accepted = Read<EbXmlRegistryResponse>(delivery, reader);
            XdsGateway.Value(accepted.ResponseSlotList.Slots, "test").ShouldBe("option");
            accepted.RegistryErrorList.HighestSeverity.ShouldBeNull();
            var error = accepted.RegistryErrorList.Errors.ShouldHaveSingleItem();
            error.Severity.ShouldBe(Warning);
            error.Text.ShouldBe("Generic ebRS text & detail");
        }
    }
    [TestCase("reflection")]
    [TestCase("generated")]
    public void Missing_code_context_is_rejected_by_the_library(string mode)
    {
        XElement bad = Write(DeliveryResult("DocumentQueued"), "stock");
        bad.Descendants(Rs + "RegistryError").Single().Attribute("codeContext").Remove();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<EbXmlRegistryResponse>(bad, mode));
        var model = DeliveryResult("DocumentQueued");
        model.RegistryErrorList.Errors.Single().CodeContext = null;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Write(model, mode));
    }

    [Test]
    public void Generated_dispatch_accepts_all_six_messages()
    {
        Check(FindDocuments());
        Check(QueryResult());
        Check(Retrieve());
        Check(RetrievalResult());
        Check(Submission("provide"));
        Check(DeliveryResult("XDSUnavailableCommunity"));

        static void Check<T>(T model)
        {
            var context = TefcaXmlContext.Default;
            context.TrySerialize(typeof(T), model, out byte[] wire).ShouldBeTrue(typeof(T).Name);
            context.TryDeserialize(typeof(T), wire, out object result).ShouldBeTrue(typeof(T).Name);
            result.ShouldBeOfType<T>();
        }
    }

    [Test]
    public void Different_documents_and_submissions_have_distinct_repeatable_identifiers()
    {
        var query = QueryResult().RegistryObjectList.ExtrinsicObjects[0];
        var small = TefcaSyntheticFixtures.CreateIti80Request(4096).SubmitObjectsRequest.RegistryObjectList;
        var large = TefcaSyntheticFixtures.CreateIti80Request(8192).SubmitObjectsRequest.RegistryObjectList;
        var repeat = TefcaSyntheticFixtures.CreateIti80Request(4096).SubmitObjectsRequest.RegistryObjectList;
        var multiple = TefcaSyntheticFixtures.CreateIti80Request(4096, 2).SubmitObjectsRequest.RegistryObjectList;
        DocumentUid(large.ExtrinsicObjects[0]).ShouldBe(DocumentUid(query));
        XdsGateway.Value(large.ExtrinsicObjects[0].Slots, "hash").ShouldBe(XdsGateway.Value(query.Slots, "hash"));
        Assert.That(DocumentUid(small.ExtrinsicObjects[0]), Is.Not.EqualTo(DocumentUid(query)));
        DocumentUid(small.ExtrinsicObjects[0]).ShouldBe(DocumentUid(repeat.ExtrinsicObjects[0]));
        Assert.That(DocumentUid(multiple.ExtrinsicObjects[1]), Is.Not.EqualTo(DocumentUid(multiple.ExtrinsicObjects[0])));
        Assert.That(SubmissionUid(small), Is.Not.EqualTo(SubmissionUid(multiple)));
        Assert.That(SubmissionUid(small), Is.Not.EqualTo(SubmissionUid(large)));
        SubmissionUid(small).ShouldBe(SubmissionUid(repeat));

        static string DocumentUid(EbXmlExtrinsicObject item) =>
            item.ExternalIdentifiers.Single(id => id.IdentificationScheme is "urn:uuid:2e82c1f6-a085-4c72-9da3-8640a32e42ab").Value;
        static string SubmissionUid(EbXmlRegistryObjectList objects) =>
            objects.RegistryPackages.Single().ExternalIdentifiers.Single(id =>
                id.IdentificationScheme is "urn:uuid:96fdda7c-d067-4183-912e-bf5ee74998a8").Value;
    }

    [Test]
    public void Hash_uses_the_submitted_bytes()
    {
        // & and its XML escape have different byte sequences. No text normalization or re-encoding.
        byte[] document = "<a>café &amp; thé</a>\r\n"u8.ToArray();
        var request = Provide(document);
        var entry = request.SubmitObjectsRequest.RegistryObjectList.ExtrinsicObjects.ShouldHaveSingleItem();
        XdsGateway.Value(entry.Slots, "hash").ShouldBe("f3ce46d6c3114b9770cb8cc748535f3db2b0e600");
        XdsGateway.Value(entry.Slots, "size").ShouldBe(document.Length.ToString(CultureInfo.InvariantCulture));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => Provide());
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Provide(Array.Empty<byte>()));
    }
}
