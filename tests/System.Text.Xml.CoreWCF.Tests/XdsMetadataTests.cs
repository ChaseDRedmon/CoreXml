using System.Globalization;
using System.Text.Json;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml.Linq;
using Xunit;
using static System.Text.Xml.Healthcare.Contracts.Tefca.TefcaNamespaces;
using static System.Text.Xml.Healthcare.Contracts.Tefca.XdsMetadataFixtures;
using static System.Text.Xml.CoreWCF.Tests.XdsWire;

namespace System.Text.Xml.CoreWCF.Tests;

public sealed class XdsMetadataTests
{
    private static readonly string[] Modes = ["stock", "reflection", "generated"];
    private static readonly XNamespace Rim = EbXmlRim;
    private static readonly XNamespace Rs = EbXmlRs;

    [Theory]
    [InlineData("stock")]
    [InlineData("reflection")]
    [InlineData("generated")]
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
            Assert.Equal(++sent, gateway.Calls);
            switch (action)
            {
                case Iti38Action:
                    var slots = gateway.LastQuery.AdhocQuery.Slots;
                    Assert.Equal($"('{Stable}','{OnDemand}')", XdsGateway.Value(slots, "$XDSDocumentEntryType"));
                    Assert.Equal(scenario is "query" ? 5 : 3, slots.Count);
                    if (scenario is "query")
                    {
                        Assert.Equal("20261202000000", XdsGateway.Value(slots, "$XDSDocumentEntryServiceStartTimeTo"));
                        Assert.Equal("20261201000000", XdsGateway.Value(slots, "$XDSDocumentEntryServiceStopTimeFrom"));
                    }
                    foreach (var reader in Modes)
                    {
                        var query = Read<Iti38AdhocQueryResponse>(result, reader);
                        Assert.Equal(gateway.LastQuery.Id, query.RequestId);
                        Assert.Equal("0", query.StartIndex);
                        Assert.Equal("2", query.TotalResultCount);
                        var entries = query.RegistryObjectList.ExtrinsicObjects;
                        Assert.Equal([Stable, OnDemand], entries.Select(e => e.ObjectType), StringComparer.Ordinal);
                        foreach (var entry in entries)
                        {
                            Assert.All(entry.Classifications, item => Assert.Equal(
                                "urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:Classification", item.ObjectType));
                            Assert.All(entry.ExternalIdentifiers, item => Assert.Equal(
                                "urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:ExternalIdentifier", item.ObjectType));
                        }
                        Assert.Equal(40, XdsGateway.Value(entries[0].Slots, "hash").Length);
                        Assert.DoesNotContain(entries[1].Slots, s => s.Name is "hash" or "size" or "creationTime");
                        Assert.Equal("en-US", Assert.Single(entries[1].Name.LocalizedStrings).Language);
                    }
                    break;
                case Iti39Action:
                    var source = Assert.Single(gateway.LastRetrieve.DocumentRequests);
                    Assert.Equal(TefcaSyntheticFixtures.SyntheticResponderCommunityOid, source.HomeCommunityId);
                    foreach (var reader in Modes)
                    {
                        var doc = Assert.Single(Read<Iti39RetrieveDocumentSetResponse>(result, reader).DocumentResponses);
                        Assert.Equal(source.HomeCommunityId, doc.HomeCommunityId);
                        Assert.Equal(source.DocumentUniqueId, doc.DocumentUniqueId);
                        Assert.Equal(source.RepositoryUniqueId, doc.RepositoryUniqueId);
                        Assert.Equal(TefcaSyntheticFixtures.SyntheticRepositoryOid + ".1", doc.NewRepositoryUniqueId);
                        Assert.Equal(TefcaSyntheticFixtures.SyntheticRepositoryOid + ".3000.1", doc.NewDocumentUniqueId);
                        Assert.Equal(TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(8192), doc.Document);
                    }
                    break;
                case Iti80Action:
                    var delivery = gateway.LastDelivery.Request;
                    AssertDelivery(delivery, scenario);
                    // IHE TF-3 4.2.4.1 narrows ebRS simple content to an empty body.
                    Assert.All(result.Descendants(Rs + "RegistryError"), error => Assert.Empty(error.Nodes()));
                    foreach (var reader in Modes)
                    {
                        var response = Read<EbXmlRegistryResponse>(result, reader);
                        Assert.Equal(delivery.SubmitObjectsRequest.Id, response.RequestId);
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
        var package = Assert.Single(list.RegistryPackages);
        var identity = Assert.Single(list.Classifications);
        Assert.Equal(SubmissionNode, identity.ClassificationNode);
        Assert.Null(identity.ClassificationScheme);
        Assert.Equal(package.Id, identity.ClassifiedObject);
        Assert.Equal(Approved, package.Status);
        Assert.Equal("urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:Classification", identity.ObjectType);
        Assert.Equal("urn:oasis:names:tc:ebxml-regrep:ObjectType:RegistryObject:RegistryPackage", package.ObjectType);
        Assert.Equal("en-US", Assert.Single(package.Description.LocalizedStrings).Language);
        Assert.Equal(3, package.ExternalIdentifiers.Count);
        Assert.Equal(2, list.ExtrinsicObjects.Count);
        Assert.Equal(2, model.Documents.Count);
        for (int i = 0; i < 2; i++)
        {
            var entry = list.ExtrinsicObjects[i];
            var payload = model.Documents[i];
            var expected = TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(4096 * (i + 1));
            Assert.Equal(expected, payload.Content);
            Assert.Equal(payload.Id, entry.Id);
            Assert.Equal(7, entry.Classifications.Count);
            Assert.Equal(2, entry.ExternalIdentifiers.Count);
            Assert.Equal(package.Id, list.Associations[i].SourceObject);
            Assert.Equal(payload.Id, list.Associations[i].TargetObject);
            Assert.Equal(i == 1 && scenario is "bad-size" ? "1" : expected.Length.ToString(CultureInfo.InvariantCulture),
                XdsGateway.Value(entry.Slots, "size"));
            Assert.Equal(i == 1 && scenario is "bad-hash" ? new string('0', 40) : DocumentHash(expected),
                XdsGateway.Value(entry.Slots, "hash"));
        }
    }

    private static void AssertDeliveryResult(EbXmlRegistryResponse response, string code)
    {
        string suffix = code is null or "DocumentQueued" ? ":Success" : ":Failure";
        Assert.EndsWith(suffix, response.Status, StringComparison.Ordinal);
        if (code is null)
        {
            Assert.Null(response.RegistryErrorList);
            return;
        }
        var error = Assert.Single(response.RegistryErrorList.Errors);
        Assert.Equal(code, error.ErrorCode);
        Assert.Equal(code is "DocumentQueued" ? Warning : Error, response.RegistryErrorList.HighestSeverity);
        Assert.Equal(response.RegistryErrorList.HighestSeverity, error.Severity);
        Assert.False(string.IsNullOrWhiteSpace(error.CodeContext));
        Assert.True(string.IsNullOrEmpty(error.Text));
        Assert.Equal(TefcaSyntheticFixtures.SyntheticResponderCommunityOid, error.Location);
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

    [Theory]
    [InlineData("stock")]
    [InlineData("reflection")]
    [InlineData("generated")]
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
        Assert.Equal(Rs + "RequestSlotList", query.Elements().First().Name);
        Assert.Equal(Rs + "ResponseSlotList", results.Elements().First().Name);
        Assert.All(results.Descendants(Rim + "LocalizedString"), text =>
        {
            Assert.Equal("en-US", (string)text.Attribute(XNamespace.Xml + "lang"));
            Assert.Null(text.Attribute("lang"));
        });

        var generic = Retrieve();
        generic.DocumentRequests[0].HomeCommunityId = null;
        var genericReply = RetrievalResult();
        var doc = genericReply.DocumentResponses[0];
        doc.HomeCommunityId = doc.NewRepositoryUniqueId = doc.NewDocumentUniqueId = null;
        XElement retrieve = Write(generic, writer);
        XElement retrieved = Write(genericReply, writer);
        Assert.Empty(retrieve.Descendants(XName.Get("HomeCommunityId", XdsB)));
        Assert.DoesNotContain(retrieved.Descendants(), x => x.Name.LocalName is "HomeCommunityId" or "NewRepositoryUniqueId" or "NewDocumentUniqueId");
        // Generic ebRS allows text and an omitted highestSeverity. Keep this separate
        // from the IHE receiver and never send this generic example as an XCDR reply.
        var warning = DeliveryResult("DocumentQueued");
        warning.RegistryErrorList.Errors.Single().Text = "Generic ebRS text & detail";
        warning.RegistryErrorList.HighestSeverity = null;
        warning.ResponseSlotList = request.RequestSlotList;
        var delivery = Write(warning, writer);
        Assert.Null(delivery.Element(Rs + "RegistryErrorList").Attribute("highestSeverity"));

        foreach (var reader in Modes)
        {
            var input = Read<Iti38AdhocQueryRequest>(query, reader);
            Assert.Equal("04", input.StartIndex);
            Assert.Equal("10", input.MaxResults);
            Assert.Equal("option", XdsGateway.Value(input.RequestSlotList.Slots, "test"));
            var output = Read<Iti38AdhocQueryResponse>(results, reader);
            Assert.Equal("option", XdsGateway.Value(output.ResponseSlotList.Slots, "test"));
            var items = output.RegistryObjectList;
            Assert.Equal(list.ExternalIdentifiers[0].Value, Assert.Single(items.ExternalIdentifiers).Value);
            Assert.Equal(list.Classifications[0].ClassificationScheme, Assert.Single(items.Classifications).ClassificationScheme);
            Assert.Null(Assert.Single(Read<Iti39RetrieveDocumentSetRequest>(retrieve, reader).DocumentRequests).HomeCommunityId);
            var readDoc = Assert.Single(Read<Iti39RetrieveDocumentSetResponse>(retrieved, reader).DocumentResponses);
            Assert.Null(readDoc.HomeCommunityId);
            Assert.Null(readDoc.NewRepositoryUniqueId);
            Assert.Null(readDoc.NewDocumentUniqueId);
            var accepted = Read<EbXmlRegistryResponse>(delivery, reader);
            Assert.Equal("option", XdsGateway.Value(accepted.ResponseSlotList.Slots, "test"));
            Assert.Null(accepted.RegistryErrorList.HighestSeverity);
            var error = Assert.Single(accepted.RegistryErrorList.Errors);
            Assert.Equal(Warning, error.Severity);
            Assert.Equal("Generic ebRS text & detail", error.Text);
        }
    }

    [Theory]
    [InlineData("reflection")]
    [InlineData("generated")]
    public void Missing_code_context_is_rejected_by_the_library(string mode)
    {
        XElement bad = Write(DeliveryResult("DocumentQueued"), "stock");
        bad.Descendants(Rs + "RegistryError").Single().Attribute("codeContext").Remove();
        Assert.Throws<XmlProcessingException>(() => Read<EbXmlRegistryResponse>(bad, mode));
        var model = DeliveryResult("DocumentQueued");
        model.RegistryErrorList.Errors.Single().CodeContext = null;
        Assert.Throws<XmlProcessingException>(() => Write(model, mode));
    }

    [Fact]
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
            Assert.True(context.TrySerialize(typeof(T), model, out byte[] wire), typeof(T).Name);
            Assert.True(context.TryDeserialize(typeof(T), wire, out object result), typeof(T).Name);
            Assert.IsType<T>(result);
        }
    }

    [Fact]
    public void Different_documents_and_submissions_have_distinct_repeatable_identifiers()
    {
        var query = QueryResult().RegistryObjectList.ExtrinsicObjects[0];
        var small = TefcaSyntheticFixtures.CreateIti80Request(4096).SubmitObjectsRequest.RegistryObjectList;
        var large = TefcaSyntheticFixtures.CreateIti80Request(8192).SubmitObjectsRequest.RegistryObjectList;
        var repeat = TefcaSyntheticFixtures.CreateIti80Request(4096).SubmitObjectsRequest.RegistryObjectList;
        var multiple = TefcaSyntheticFixtures.CreateIti80Request(4096, 2).SubmitObjectsRequest.RegistryObjectList;
        Assert.Equal(DocumentUid(query), DocumentUid(large.ExtrinsicObjects[0]));
        Assert.Equal(XdsGateway.Value(query.Slots, "hash"), XdsGateway.Value(large.ExtrinsicObjects[0].Slots, "hash"));
        Assert.NotEqual(DocumentUid(query), DocumentUid(small.ExtrinsicObjects[0]), StringComparer.Ordinal);
        Assert.Equal(DocumentUid(repeat.ExtrinsicObjects[0]), DocumentUid(small.ExtrinsicObjects[0]));
        Assert.NotEqual(DocumentUid(multiple.ExtrinsicObjects[0]), DocumentUid(multiple.ExtrinsicObjects[1]), StringComparer.Ordinal);
        Assert.NotEqual(SubmissionUid(multiple), SubmissionUid(small), StringComparer.Ordinal);
        Assert.NotEqual(SubmissionUid(large), SubmissionUid(small), StringComparer.Ordinal);
        Assert.Equal(SubmissionUid(repeat), SubmissionUid(small));

        static string DocumentUid(EbXmlExtrinsicObject item) =>
            item.ExternalIdentifiers.Single(id => id.IdentificationScheme is "urn:uuid:2e82c1f6-a085-4c72-9da3-8640a32e42ab").Value;
        static string SubmissionUid(EbXmlRegistryObjectList objects) =>
            objects.RegistryPackages.Single().ExternalIdentifiers.Single(id =>
                id.IdentificationScheme is "urn:uuid:96fdda7c-d067-4183-912e-bf5ee74998a8").Value;
    }

    [Fact]
    public void Hash_uses_the_submitted_bytes()
    {
        // & and its XML escape have different byte sequences. No text normalization or re-encoding.
        byte[] document = "<a>café &amp; thé</a>\r\n"u8.ToArray();
        var request = Provide(document);
        var entry = Assert.Single(request.SubmitObjectsRequest.RegistryObjectList.ExtrinsicObjects);
        Assert.Equal("f3ce46d6c3114b9770cb8cc748535f3db2b0e600", XdsGateway.Value(entry.Slots, "hash"));
        Assert.Equal(document.Length.ToString(CultureInfo.InvariantCulture), XdsGateway.Value(entry.Slots, "size"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Provide());
        Assert.Throws<ArgumentException>(() => Provide(Array.Empty<byte>()));
    }
}
