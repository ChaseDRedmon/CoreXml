// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net;
using System.Xml.Linq;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests;

public sealed class SoapBoundaryTests
{
    private static readonly XNamespace App = SoapBoundaryHost.Namespace;
    private static readonly XNamespace Xsd = "http://www.w3.org/2001/XMLSchema";
    private static readonly XName Nil = XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance");

    [Theory]
    [InlineData(11, false)]
    [InlineData(11, true)]
    [InlineData(12, false)]
    [InlineData(12, true)]
    public async Task Metadata_nulls_body_order_and_typed_faults_over_http(int soap, bool adapter)
    {
        var host = new SoapBoundaryHost(soap, adapter);
        XNamespace env = host.Version.Envelope.Namespace;
        await using var app = host.Create();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        async Task<XElement> Send(HttpRequestMessage request, HttpStatusCode status, int calls = 1)
        {
            using (request)
            {
                int before = host.Service.Calls;
                using var response = await client.SendAsync(request);
                string raw = await response.Content.ReadAsStringAsync();
                Assert.True(response.StatusCode == status, $"Expected {status}, got {response.StatusCode} for {await request.Content.ReadAsStringAsync()}. Reply {raw}");
                Assert.Equal(before + calls, host.Service.Calls);
                var root = XElement.Parse(raw);
                Assert.Equal(env + "Envelope", root.Name);
                return root;
            }
        }

        XElement Body(XElement document, XName expected)
        {
            var part = Assert.Single(document.Element(env + "Body").Elements());
            Assert.Equal(expected, part.Name);
            return part;
        }

        // Use the exposed service metadata. Constructing a schema from STX attributes
        // would miss differences between CoreWCF's exporter and the active formatter.
        string rawWsdl = await client.GetStringAsync("/boundary?singleWsdl");
        var wsdl = XElement.Parse(rawWsdl);
        Assert.Equal(XName.Get("definitions", "http://schemas.xmlsoap.org/wsdl/"), wsdl.Name);
        var declarations = wsdl.Descendants(Xsd + "schema")
            .Where(s => string.Equals((string)s.Attribute("targetNamespace"), App.NamespaceName, StringComparison.Ordinal)).Elements(Xsd + "element");
        void Schema(string wrapper, string part, bool nillable)
        {
            var root = Assert.Single(declarations, e => string.Equals((string)e.Attribute("name"), wrapper, StringComparison.Ordinal));
            var field = Assert.Single(root.Descendants(Xsd + "element"), e => string.Equals((string)e.Attribute("name"), part, StringComparison.Ordinal));
            Assert.Equal(nillable, (bool?)field.Attribute("nillable") ?? false);
            if (!nillable) Assert.Equal("0", (string)field.Attribute("minOccurs"));
        }
        Schema("Echo", "text", false);
        Schema("Echo", "count", true);
        Schema("EchoResponse", "EchoResult", false);
        Schema("Number", "value", true);
        Schema("NumberResponse", "NumberResult", true);
        Assert.DoesNotContain("AdapterCode", rawWsdl, StringComparison.Ordinal);
        Assert.Contains("XmlCode", rawWsdl, StringComparison.Ordinal);

        static void CheckNull(XElement parent, XName name, bool emitted)
        {
            if (!emitted)
            {
                Assert.Empty(parent.Elements(name));
                return;
            }
            var part = Assert.Single(parent.Elements(name));
            Assert.True((bool)part.Attribute(Nil));
            Assert.Empty(part.Nodes());
        }

        // The dispatch formatter also implements IClientMessageFormatter. Send its
        // request XML through Kestrel and inspect the service's actual reply.
        var echo = host.Serialize("Echo", null, null);
        var request = Body(XElement.Parse(echo), App + "Echo");
        CheckNull(request, App + "text", adapter);
        CheckNull(request, App + "count", true);
        var reply = await Send(host.Post("Echo", echo), HttpStatusCode.OK);
        CheckNull(Body(reply, App + "EchoResponse"), App + "EchoResult", adapter);

        var number = host.Serialize("Number", (object)null);
        CheckNull(Body(XElement.Parse(number), App + "Number"), App + "value", true);
        reply = await Send(host.Post("Number", number), HttpStatusCode.OK);
        CheckNull(Body(reply, App + "NumberResponse"), App + "NumberResult", true);

        var header = host.Serialize("Header", new BoundaryHeader { Id = 7 });
        CheckNull(XElement.Parse(header).Element(env + "Header") ?? new XElement("absent"), App + "Ticket", adapter);
        reply = await Send(host.Post("Header", header), HttpStatusCode.OK);
        Assert.Equal(7, (int)Body(reply, App + "Packet").Element(App + "Id"));
        CheckNull(reply.Element(env + "Header") ?? new XElement("absent"), App + "Ticket", adapter);

        foreach (var (parts, result, invalid) in new[]
        {
            ("<text>A</text><count>7</count>", "A|7", false),
            ("<count>7</count>", "-|7", false),
            ("<count>7</count><text>A</text>", "A|7", true),
            ("<text>A</text><later/><count>7</count>", "A|7", true)
        })
        {
            bool reject = adapter && invalid;
            reply = await Send(host.Request("Echo", parts),
                reject ? HttpStatusCode.InternalServerError : HttpStatusCode.OK, reject ? 0 : 1);
            if (reject)
            {
                var fault = Body(reply, env + "Fault");
                var code = soap == 11 ? fault.Element("faultcode") : fault.Element(env + "Code").Element(env + "Value");
                Assert.Equal(env + (soap == 11 ? "Client" : "Sender"), Resolve(code));
            }
            else
            {
                Assert.Equal(result, (string)Body(reply, App + "EchoResponse").Element(App + "EchoResult"));
            }
        }

        foreach (var (op, detail, name, value) in new[]
        {
            ("Fail", "DataIssue", "DataCode", 41),
            ("FailXml", "XmlIssue", "XmlCode", 42)
        })
        {
            host.Formatter(op);
            reply = await Send(host.Request(op, ""), HttpStatusCode.InternalServerError);
            var fault = Body(reply, env + "Fault");
            var issue = Assert.Single(fault.Element(soap == 11 ? "detail" : env + "Detail").Elements());
            Assert.Equal(App + detail, issue.Name);
            var member = Assert.Single(issue.Elements());
            Assert.Equal(App + name, member.Name);
            Assert.Equal(value, (int)member);
        }
        await app.StopAsync();
    }

    private static XName Resolve(XElement value)
    {
        string text = value.Value.Trim();
        int colon = text.IndexOf(':');
        XNamespace ns = colon < 0 ? value.GetDefaultNamespace() : value.GetNamespaceOfPrefix(text[..colon]);
        return ns + text[(colon + 1)..];
    }
}
