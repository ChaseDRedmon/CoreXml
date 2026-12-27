// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests;

// CoreWCF's ServiceMetadataBehavior/WSDL exporter is not safe when multiple parameterized cases export concurrently.
[NonParallelizable]
public sealed class SoapBoundaryTests
{
    private static readonly XNamespace App = SoapBoundaryHost.Namespace;
    private static readonly XNamespace Xsd = "http://www.w3.org/2001/XMLSchema";
    private static readonly XName Nil = XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance");
    [TestCase(11,false)]
    [TestCase(11,true)]
    [TestCase(12,false)]
    [TestCase(12,true)]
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
                (response.StatusCode == status).ShouldBeTrue($"Expected {status}, got {response.StatusCode} for {await request.Content.ReadAsStringAsync()}. Reply {raw}");
                host.Service.Calls.ShouldBe(before + calls);
                var root = XElement.Parse(raw);
                root.Name.ShouldBe(env + "Envelope");
                return root;
            }
        }

        XElement Body(XElement document, XName expected)
        {
            var part = document.Element(env + "Body").Elements().ShouldHaveSingleItem();
            part.Name.ShouldBe(expected);
            return part;
        }

        // Use the exposed service metadata. Constructing a schema from STX attributes
        // would miss differences between CoreWCF's exporter and the active formatter.
        string rawWsdl = await client.GetStringAsync("/boundary?singleWsdl");
        var wsdl = XElement.Parse(rawWsdl);
        wsdl.Name.ShouldBe(XName.Get("definitions", "http://schemas.xmlsoap.org/wsdl/"));
        var declarations = wsdl.Descendants(Xsd + "schema")
            .Where(s => string.Equals((string)s.Attribute("targetNamespace"), App.NamespaceName, StringComparison.Ordinal)).Elements(Xsd + "element");
        void Schema(string wrapper, string part, bool nillable)
        {
            var root = declarations.Where(e => string.Equals((string)e.Attribute("name"), wrapper, StringComparison.Ordinal)).ShouldHaveSingleItem();
            var field = root.Descendants(Xsd + "element").Where(e => string.Equals((string)e.Attribute("name"), part, StringComparison.Ordinal)).ShouldHaveSingleItem();
            ((bool?)field.Attribute("nillable") ?? false).ShouldBe(nillable);
            if (!nillable) ((string)field.Attribute("minOccurs")).ShouldBe("0");
        }
        Schema("Echo", "text", false);
        Schema("Echo", "count", true);
        Schema("EchoResponse", "EchoResult", false);
        Schema("Number", "value", true);
        Schema("NumberResponse", "NumberResult", true);
        rawWsdl.ShouldNotContain("AdapterCode",Case.Sensitive);
        rawWsdl.ShouldContain("XmlCode",Case.Sensitive);

        static void CheckNull(XElement parent, XName name, bool emitted)
        {
            if (!emitted)
            {
                parent.Elements(name).ShouldBeEmpty();
                return;
            }
            var part = parent.Elements(name).ShouldHaveSingleItem();
            ((bool)part.Attribute(Nil)).ShouldBeTrue();
            part.Nodes().ShouldBeEmpty();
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
        ((int)Body(reply, App + "Packet").Element(App + "Id")).ShouldBe(7);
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
                Resolve(code).ShouldBe(env + (soap == 11 ? "Client" : "Sender"));
            }
            else
            {
                ((string)Body(reply, App + "EchoResponse").Element(App + "EchoResult")).ShouldBe(result);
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
            var issue = fault.Element(soap == 11 ? "detail" : env + "Detail").Elements().ShouldHaveSingleItem();
            issue.Name.ShouldBe(App + detail);
            var member = issue.Elements().ShouldHaveSingleItem();
            member.Name.ShouldBe(App + name);
            ((int)member).ShouldBe(value);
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
