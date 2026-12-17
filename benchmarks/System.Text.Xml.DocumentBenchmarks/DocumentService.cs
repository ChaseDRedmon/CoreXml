using System.Net;
using System.Security.Cryptography;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace System.Text.Xml.DocumentBenchmarks;

internal static class Xds
{
    internal const string Get = "urn:ihe:iti:2007:RetrieveDocumentSet";
    internal const string Put = "urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-b";
    internal const string Success = "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success";
    internal const string Addressing = "http://www.w3.org/2005/08/addressing";
    internal const string Soap = "http://www.w3.org/2003/05/soap-envelope";
    internal const string Xop = "http://www.w3.org/2004/08/xop/include";
    internal const string Media = "application/soap+xml";
    internal const string Mime = "application/xop+xml";

    internal static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }
}

[MessageContract(IsWrapped = false)]
public sealed class RetrieveRequest
{
    [MessageBodyMember(Name = "RetrieveDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
    public Iti39RetrieveDocumentSetRequest Body { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class RetrieveReply
{
    [MessageBodyMember(Name = "RetrieveDocumentSetResponse", Namespace = TefcaNamespaces.XdsB)]
    public Iti39RetrieveDocumentSetResponse Body { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class SubmitRequest
{
    [MessageBodyMember(Name = "ProvideAndRegisterDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
    public Iti80ProvideAndRegisterDocumentSetRequest Body { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class SubmitReply
{
    [MessageBodyMember(Name = "RegistryResponse", Namespace = TefcaNamespaces.EbXmlRs)]
    public EbXmlRegistryResponse Body { get; set; } = null!;
}

[ServiceContract(Namespace = TefcaNamespaces.XdsB), XmlSerializerFormat]
public interface IStockRepository
{
    [OperationContract(Action = Xds.Get, ReplyAction = Xds.Get + "Response")]
    RetrieveReply Retrieve(RetrieveRequest request);

    [OperationContract(Action = Xds.Put, ReplyAction = Xds.Put + "Response")]
    SubmitReply Submit(SubmitRequest request);
}

[ServiceContract(Namespace = TefcaNamespaces.XdsB), XmlSerializerFormat]
public interface IReflectionRepository
{
    [UseSystemTextXml]
    [OperationContract(Action = Xds.Get, ReplyAction = Xds.Get + "Response")]
    RetrieveReply Retrieve(RetrieveRequest request);

    [UseSystemTextXml]
    [OperationContract(Action = Xds.Put, ReplyAction = Xds.Put + "Response")]
    SubmitReply Submit(SubmitRequest request);
}

[ServiceContract(Namespace = TefcaNamespaces.XdsB), XmlSerializerFormat]
public interface IGeneratedRepository
{
    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = Xds.Get, ReplyAction = Xds.Get + "Response")]
    RetrieveReply Retrieve(RetrieveRequest request);

    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = Xds.Put, ReplyAction = Xds.Put + "Response")]
    SubmitReply Submit(SubmitRequest request);
}

public sealed class Documents
{
    public Documents(int size, int count) : this(size, count, includeContent: true) { }

    internal Documents(int size, int count, bool includeContent)
    {
        Size = size;
        Count = count;
        Content = includeContent ? Enumerable.Range(0, count).Select(index => Create(size, index)).ToArray() : [];
        ExpectedHashes = Content.Select(octets => Convert.ToHexStringLower(SHA256.HashData(octets))).ToArray();
    }

    public int Size { get; }
    public int Count { get; }
    internal string[] ExpectedHashes { get; }
    internal long? ReceivedLength;
    internal MemoryStream? Capture;
    internal int Invocations;
    internal Action<byte[]>? Observe;
    internal bool Chunked;
    internal string? ReceivedContentType;
    public bool VerifyHash { get; set; } = true;
    public byte[][] Content { get; }
    public static string DocumentId(int index) => FormattableString.Invariant($"Document{index + 1:D3}");
    public static string UniqueId(int index) => FormattableString.Invariant($"2.16.840.1.113883.3.99999.42.{index + 1}");
    public const string Repository = "2.16.840.1.113883.3.99999.42";

    private static byte[] Create(int length, int index)
    {
        byte[] content = new byte[length];
        for (int i = 0; i < length; ++i) content[i] = (byte)((i * 31) ^ (i >> 9) ^ (index * 177));
        return content;
    }
}

public sealed class DocumentService(Documents docs) : IStockRepository, IReflectionRepository, IGeneratedRepository
{
    public RetrieveReply Retrieve(RetrieveRequest request)
    {
        Interlocked.Increment(ref docs.Invocations);
        var requested = request.Body.DocumentRequests!;
        Xds.Check(requested.Count == docs.Count, "Wrong retrieval count.");
        var replies = new List<Iti39DocumentResponse>(requested.Count);
        for (int i = 0; i < requested.Count; ++i)
        {
            var item = requested[i];
            Xds.Check(string.Equals(item.DocumentUniqueId, Documents.UniqueId(i), StringComparison.Ordinal) &&
                string.Equals(item.RepositoryUniqueId, Documents.Repository, StringComparison.Ordinal),
                "Wrong document identifiers.");
            docs.Observe?.Invoke(docs.Content[i]);
            replies.Add(new()
            {
                DocumentUniqueId = item.DocumentUniqueId,
                RepositoryUniqueId = item.RepositoryUniqueId,
                HomeCommunityId = item.HomeCommunityId,
                MimeType = "application/octet-stream",
                Document = docs.Content[i],
            });
        }
        return new() { Body = new() { RegistryResponse = new() { Status = Xds.Success }, DocumentResponses = replies } };
    }

    public SubmitReply Submit(SubmitRequest request)
    {
        Interlocked.Increment(ref docs.Invocations);
        var metadata = request.Body.SubmitObjectsRequest!.RegistryObjectList!;
        var documents = request.Body.Documents!;
        Xds.Check(metadata.ExtrinsicObjects?.Count == docs.Count && documents.Count == docs.Count &&
            metadata.Associations?.Count == docs.Count && metadata.RegistryPackages?.Count == 1, "Incomplete submission.");
        for (int i = 0; i < docs.Count; i++)
        {
            var doc = documents[i];
            var entry = metadata.ExtrinsicObjects![i];
            var membership = metadata.Associations![i];
            Xds.Check(string.Equals(doc.Id, Documents.DocumentId(i), StringComparison.Ordinal) &&
                string.Equals(doc.Id, entry.Id, StringComparison.Ordinal) &&
                string.Equals(entry.MimeType, "application/octet-stream", StringComparison.Ordinal) &&
                string.Equals(membership.SourceObject, metadata.RegistryPackages![0].Id, StringComparison.Ordinal) &&
                string.Equals(membership.TargetObject, entry.Id, StringComparison.Ordinal),
                "Submission metadata does not match.");
            Xds.Check(doc.Content?.Length == docs.Size, "Wrong document size.");
            docs.Observe?.Invoke(doc.Content!);
            if (docs.VerifyHash)
            {
                Xds.Check(string.Equals(Convert.ToHexStringLower(SHA256.HashData(doc.Content!)), docs.ExpectedHashes[i], StringComparison.Ordinal) &&
                    doc.Content.AsSpan().SequenceEqual(docs.Content[i]), "Wrong submission bytes.");
            }
        }
        return new() { Body = new() { Status = Xds.Success } };
    }

    internal static async Task<WebApplication> StartAsync(Documents docs, string mode, bool mtom, int limit = 8 * 1024 * 1024,
        Func<Documents>? select = null, Action<WebApplication, CustomBinding>? observe = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0);
            if (select is not null) k.Limits.MaxRequestBodySize = limit;
        });
        if (select is null) builder.Services.AddSingleton(docs);
        else builder.Services.AddTransient(_ => select());
        builder.Services.AddTransient<DocumentService>();
        builder.Services.AddServiceModelServices();
        var app = builder.Build();
        if (docs.VerifyHash)
        {
            app.Use(async (http, next) =>
            {
                docs.Chunked = string.Equals(http.Request.Headers.TransferEncoding, "chunked", StringComparison.OrdinalIgnoreCase);
                docs.ReceivedContentType = http.Request.ContentType;
                docs.ReceivedLength = http.Request.ContentLength;
                Stream source = http.Request.Body;
                if (docs.Capture is { } capture) http.Request.Body = new CapturingStream(source, capture);
                try
                {
                    await next(http);
                }
                finally
                {
                    http.Request.Body = source;
                }
            });
        }
        var quotas = new XmlDictionaryReaderQuotas { MaxArrayLength = limit, MaxStringContentLength = limit };
        MessageVersion version = MessageVersion.Soap12WSAddressing10;
        MessageEncodingBindingElement encoder = mtom
            ? new MtomMessageEncodingBindingElement(version, Encoding.UTF8) { MaxBufferSize = limit }
            : new TextMessageEncodingBindingElement(version, Encoding.UTF8);
        quotas.CopyTo(encoder is MtomMessageEncodingBindingElement multipart ? multipart.ReaderQuotas
            : ((TextMessageEncodingBindingElement)encoder).ReaderQuotas);
        var binding = new CustomBinding(encoder, new HttpTransportBindingElement
        {
            TransferMode = TransferMode.Buffered,
            MaxReceivedMessageSize = limit,
            MaxBufferSize = limit,
        });
        observe?.Invoke(app, binding);
        app.UseServiceModel(services =>
        {
            services.AddService<DocumentService>();
            switch (mode)
            {
                case "stock":
                    services.AddServiceEndpoint<DocumentService, IStockRepository>(binding, "/stock");
                    break;
                case "reflection":
                    services.AddServiceEndpoint<DocumentService, IReflectionRepository>(binding, "/reflection");
                    break;
                case "generated":
                    services.AddServiceEndpoint<DocumentService, IGeneratedRepository>(binding, "/generated");
                    break;
                default: throw new ArgumentException("Unknown endpoint.", nameof(mode));
            }
        });
        await app.StartAsync();
        return app;
    }
}
