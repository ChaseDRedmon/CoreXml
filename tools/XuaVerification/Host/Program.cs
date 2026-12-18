using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Json;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml;
using System.Xml.Linq;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;
using Xua;

if (args is not [string path] || !Directory.Exists(path)) throw new ArgumentException("Expected a fixture directory.");
string[] cases = ["intact", "changed", "untrusted", "expired", "audience"];
var hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(Path.Combine(path, "sha256.json")))!;
foreach (string file in cases.Select(name => name + ".xml").Append("trusted.pem").Append("unknown.pem"))
{
    string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(path, file))));
    if (!string.Equals(hashes[file], hash, StringComparison.Ordinal)) throw new InvalidDataException("Fixture mismatch");
}

using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(path, "trusted.pem")));
var receiver = new Receiver(certificate);
var observations = new Observations();
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(o =>
{
    o.Listen(IPAddress.Loopback, 0);
    o.Limits.MaxRequestBodySize = Receiver.Maximum;
});
builder.Services.AddSingleton(observations);
builder.Services.AddHttpContextAccessor();
builder.Services.AddTransient<Service>();
builder.Services.AddServiceModelServices();
await using var app = builder.Build();
app.Use(async (http, next) =>
{
    if (!HttpMethods.IsPost(http.Request.Method))
    {
        http.Response.StatusCode = 405;
        return;
    }
    await using var input = new MemoryStream();
    await http.Request.Body.CopyToAsync(input, http.RequestAborted);
    input.Position = 0;
    Verified? verified = null;
    string stage;
    try
    {
        verified = receiver.Verify(input);
        stage = "accepted";
    }
    catch (Rejection error) { stage = error.Message; }
    catch (SecurityTokenInvalidLifetimeException) { stage = "lifetime"; }
    catch (SecurityTokenInvalidAudienceException) { stage = "audience"; }
    catch (Exception error) when (error is XmlException or SecurityTokenException or CryptographicException or FormatException)
    {
        stage = "invalid";
        Console.Error.WriteLine(error.GetType().FullName);
    }
    // Test-only observation for this synthetic, loopback-only receiver.
    http.Response.Headers["X-Fixture-Stage"] = stage;
    if (verified is null)
    {
        http.Response.StatusCode = 401;
        return;
    }
    Stream transport = http.Request.Body;
    try
    {
        input.Position = 0;
        http.Request.Body = input;
        http.User = verified.User;
        http.Features.Set(verified);
        await next(http);
    }
    finally { http.Request.Body = transport; }
});
((IApplicationBuilder)app).UseServiceModel(services =>
{
    var binding = new CustomBinding(
        new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
        new HttpTransportBindingElement { MaxReceivedMessageSize = Receiver.Maximum });
    services.AddService<Service>();
    services.AddServiceEndpoint<Service, IStock>(binding, "/stock");
    services.AddServiceEndpoint<Service, IReflection>(binding, "/reflection");
    services.AddServiceEndpoint<Service, IGenerated>(binding, "/generated");
});

await app.StartAsync();
try
{
    Console.WriteLine($"Runtime {Environment.Version}, CoreWCF {typeof(BasicHttpBinding).Assembly.GetName().Version}, " +
        $"IdentityModel {typeof(Saml2SecurityTokenHandler).Assembly.GetName().Version}, SignedXml {typeof(SignedXml).Assembly.GetName().Version}");
    Console.WriteLine($"Trusted test certificate SHA-256 {certificate.GetCertHashString(HashAlgorithmName.SHA256)}");
    string body = System.Text.Xml.XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);
    XNamespace soap = Receiver.Soap;
    XNamespace address = "http://www.w3.org/2005/08/addressing";
    foreach (string mode in new[] { "stock", "reflection", "generated" })
    foreach (bool extra in new[] { false, true })
    foreach (string name in cases.Append("missing").Append("double"))
    {
        var endpoint = new Uri(new Uri(app.Urls.Single()), mode);
        string expected = name switch
        {
            "intact" => "accepted",
            "changed" => "signature",
            "untrusted" => "trust",
            "expired" => "lifetime",
            "audience" => "audience",
            _ => "profile",
        };
        string fixture = name is "missing" or "double" ? "intact" : name;
        string assertion = File.ReadAllText(Path.Combine(path, fixture + ".xml"), new UTF8Encoding(false, true));
        string id = "urn:uuid:" + Guid.NewGuid().ToString("D");
        string context = extra ? """ xmlns:alternate="urn:example:outer" xmlns="urn:example:unused" """ : "";
        string security = $"""<w:Security xmlns:w="{CarequalityNamespaces.Wsse}" env:mustUnderstand="1">{assertion}</w:Security>""";
        if (string.Equals(name, "missing", StringComparison.Ordinal)) security = "";
        if (string.Equals(name, "double", StringComparison.Ordinal)) security += security;
        string envelope = $"""
            <env:Envelope xmlns:env="{soap}" xmlns:a="{address}"{context}>
              <env:Header>
                <a:Action env:mustUnderstand="1">{Names.Read}</a:Action>
                <a:To env:mustUnderstand="1">{endpoint}</a:To>
                <a:MessageID>{id}</a:MessageID>
                <a:ReplyTo><a:Address>{address}/anonymous</a:Address></a:ReplyTo>
                {security}
              </env:Header>
              <env:Body>{body}</env:Body>
            </env:Envelope>
            """;
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(envelope, Encoding.UTF8, "application/soap+xml"),
        };
        request.Content.Headers.ContentType!.Parameters.Add(new NameValueHeaderValue("action", $"\"{Names.Read}\""));
        int before = Volatile.Read(ref observations.Calls);
        observations.Last = null;
        using var response = await s_client.SendAsync(request);
        int calls = Volatile.Read(ref observations.Calls) - before;
        string stage = response.Headers.GetValues("X-Fixture-Stage").Single();
        bool accepted = string.Equals(name, "intact", StringComparison.Ordinal);
        Console.WriteLine($"{mode} {extra} {name} {stage} {(int)response.StatusCode} {calls} {observations.Last ?? "-"}");
        if (calls != (accepted ? 1 : 0) || !string.Equals(stage, expected, StringComparison.Ordinal) ||
            response.StatusCode != (accepted ? HttpStatusCode.OK : HttpStatusCode.Unauthorized))
            throw new InvalidDataException("Unexpected security or dispatch result.");
        if (!accepted) continue;
        var result = XElement.Parse(await response.Content.ReadAsStringAsync());
        if (!string.Equals(observations.Last, "_example_intact", StringComparison.Ordinal) ||
            !string.Equals(result.Element(soap + "Header")?.Element(address + "Action")?.Value, Names.Reply, StringComparison.Ordinal) ||
            !string.Equals(result.Element(soap + "Header")?.Element(address + "RelatesTo")?.Value, id, StringComparison.Ordinal) ||
            !string.Equals(result.Element(soap + "Body")?.Element(XName.Get("Receipt", Names.Application))?.Value, observations.Last, StringComparison.Ordinal))
            throw new InvalidDataException("Wrong protected operation receipt.");
    }
}
finally { await app.StopAsync(); }

internal static partial class Program
{
    private static readonly HttpClient s_client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    { Timeout = TimeSpan.FromSeconds(15) };
}
