using System.Net;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.ServiceModel;
using System.Text;
using CoreXml.CoreWCF;
using CoreXml.CoreWCF.Security;
using CoreXml.Cryptography;
using CoreXml.Serialization;
using global::CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace CoreXml.CoreWCF.WsSecurity.Sample;

[DataContract(Name = "SoapOrder", Namespace = "urn:corexml:samples:soap")]
public sealed class SoapOrder
{
    [DataMember(Order = 1)]
    public int Id { get; set; }

    [DataMember(Order = 2)]
    public string Reference { get; set; } = string.Empty;
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(SoapOrder))]
public sealed partial class SoapOrderContext : XmlSerializerContext;

[global::CoreWCF.ServiceContract(Namespace = "urn:corexml:samples:soapsvc")]
public interface IOrderSoapService
{
    [UseCoreXml(typeof(SoapOrderContext))]
    [global::CoreWCF.OperationContract(Action = "urn:corexml:samples:soapsvc/IOrderSoapService/Echo", ReplyAction = "urn:corexml:samples:soapsvc/IOrderSoapService/EchoResponse")]
    SoapOrder Echo(SoapOrder order);
}

public sealed class OrderSoapService : IOrderSoapService
{
    public SoapOrder Echo(SoapOrder order) => new() { Id = order.Id, Reference = order.Reference };
}

[System.ServiceModel.ServiceContract(Namespace = "urn:corexml:samples:soapsvc")]
public interface IOrderSoapClient
{
    [System.ServiceModel.OperationContract(Action = "urn:corexml:samples:soapsvc/IOrderSoapService/Echo", ReplyAction = "urn:corexml:samples:soapsvc/IOrderSoapService/EchoResponse")]
    SoapOrder Echo(SoapOrder order);
}

public static class Program
{
    private const string SoapAction = "urn:corexml:samples:soapsvc/IOrderSoapService/Echo";

    public static async Task<int> Main()
    {
        using RSA rsa = RSA.Create(3072);
        var req = new CertificateRequest("CN=corexml-soap-sample.example.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        IWebHost host = new WebHostBuilder()
            .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
            .ConfigureServices(services =>
            {
                services.AddServiceModelServices();
            })
            .Configure(app =>
            {
                // Register WS-Security middleware BEFORE UseServiceModel so wire bytes are verified pre-dispatch.
                app.UseCoreXmlWsSecurity(new WsSecuritySoapValidationOptions
                {
                    Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampStrictClassicalV1,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert], requireDigitalSignatureKeyUsage: true),
                    ReplayCache = new AsyncXmlReplayCacheAdapter(new BoundedXmlReplayCache(maxEntries: 1024)),
                    AllowedActions = [SoapAction],
                    AllowedRecipients = ["http://127.0.0.1/soap12"],
                    ProtectedPathPrefixes = ["/soap12"],
                    RequireXuaAssertion = false,
                });

                app.UseServiceModel(builder =>
                {
                    builder.AddService<OrderSoapService>();
                    builder.AddServiceEndpoint<OrderSoapService, IOrderSoapService>(
                        new global::CoreWCF.BasicHttpBinding(),
                        "/soap11");
                    builder.AddServiceEndpoint<OrderSoapService, IOrderSoapService>(
                        new global::CoreWCF.Channels.CustomBinding(
                            new global::CoreWCF.Channels.TextMessageEncodingBindingElement(
                                global::CoreWCF.Channels.MessageVersion.Soap12WSAddressing10,
                                Encoding.UTF8),
                            new global::CoreWCF.Channels.HttpTransportBindingElement()),
                        "/soap12");
                });
            })
            .Build();

        await host.StartAsync();
        try
        {
            string baseUrl = host.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.Single();

            // 1. SOAP 1.1 call using stock WCF client against [UseCoreXml(typeof(SoapOrderContext))] DataContract service.
            var factory = new ChannelFactory<IOrderSoapClient>(
                new BasicHttpBinding(),
                new EndpointAddress($"{baseUrl}/soap11"));
            try
            {
                IOrderSoapClient client = factory.CreateChannel();
                SoapOrder echoed = client.Echo(new SoapOrder { Id = 77, Reference = "PO-2026-0077" });
                ((IClientChannel)client).Close();
                if (echoed.Id != 77 || !string.Equals(echoed.Reference, "PO-2026-0077", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("SOAP 1.1 DataContract round-trip mismatch.");
                }
            }
            finally
            {
                factory.Abort();
            }

            // 2. SOAP 1.2 unsigned request to /soap12 must be rejected pre-dispatch with a SOAP fault.
            const string unsignedEnvelope =
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                "<s:Header>" +
                "<a:Action s:mustUnderstand=\"1\">urn:corexml:samples:soapsvc/IOrderSoapService/Echo</a:Action>" +
                "<a:MessageID>urn:uuid:11111111-1111-4111-8111-111111111111</a:MessageID>" +
                "<a:To s:mustUnderstand=\"1\">http://127.0.0.1/soap12</a:To>" +
                "</s:Header>" +
                "<s:Body><Echo xmlns=\"urn:corexml:samples:soapsvc\"><order xmlns:d=\"urn:corexml:samples:soap\"><d:Id>88</d:Id><d:Reference>PO-SIGNED</d:Reference></order></Echo></s:Body>" +
                "</s:Envelope>";

            using var http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(15) };
            using (var unsignedReq = new StringContent(unsignedEnvelope, Encoding.UTF8, "application/soap+xml"))
            {
                unsignedReq.Headers.ContentType!.Parameters.Add(new System.Net.Http.Headers.NameValueHeaderValue("action", $"\"{SoapAction}\""));
                using HttpResponseMessage unsignedResp = await http.PostAsync("/soap12", unsignedReq);
                if (unsignedResp.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException("Unsigned SOAP 1.2 request should have been rejected by WS-Security middleware.");
                }
            }

            // 3. SOAP 1.2 request signed with strict classical profile succeeds end-to-end.
            byte[] protectedEnvelope = await WsSecuritySoapProtector.ProtectAsync(
                Encoding.UTF8.GetBytes(unsignedEnvelope),
                new WsSecuritySoapProtectionOptions
                {
                    Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampStrictClassicalV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(cert),
                });

            using (var signedContent = new ByteArrayContent(protectedEnvelope))
            {
                signedContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/soap+xml")
                {
                    CharSet = "utf-8",
                };
                signedContent.Headers.ContentType.Parameters.Add(new System.Net.Http.Headers.NameValueHeaderValue("action", $"\"{SoapAction}\""));
                using HttpResponseMessage signedResp = await http.PostAsync("/soap12", signedContent);
                signedResp.EnsureSuccessStatusCode();
                string responseXml = await signedResp.Content.ReadAsStringAsync();
                if (!responseXml.Contains("PO-SIGNED", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Unexpected SOAP 1.2 signed response: {responseXml}");
                }
            }

            Console.WriteLine("PASS CoreXml.CoreWCF.WsSecurity.Sample");
            return 0;
        }
        finally
        {
            await host.StopAsync();
            host.Dispose();
        }
    }
}
