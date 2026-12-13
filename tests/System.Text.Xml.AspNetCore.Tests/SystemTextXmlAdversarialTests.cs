using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace System.Text.Xml.AspNetCore.Tests;

public class SystemTextXmlAdversarialTests
{
    private static readonly MethodInfo s_deserializeAsyncMethod = typeof(XmlSerializer)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(m => string.Equals(m.Name, nameof(XmlSerializer.DeserializeAsync), StringComparison.Ordinal)
            && m.IsGenericMethodDefinition
            && m.GetParameters() is { Length: 3 } p
            && p[0].ParameterType == typeof(Stream)
            && p[1].ParameterType == typeof(XmlSerializerOptions));

    private static readonly MethodInfo s_serializeAsyncMethod = typeof(XmlSerializer)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(m => string.Equals(m.Name, nameof(XmlSerializer.SerializeAsync), StringComparison.Ordinal)
            && m.IsGenericMethodDefinition
            && m.GetParameters() is { Length: 4 } p
            && p[0].ParameterType == typeof(Stream)
            && p[2].ParameterType == typeof(XmlSerializerOptions));

    public static IEnumerable<object[]> AllScalarParityTypes()
    {
        Type[] types =
        [
            typeof(string), typeof(char), typeof(char?), typeof(bool), typeof(bool?),
            typeof(byte), typeof(byte?), typeof(sbyte), typeof(sbyte?),
            typeof(short), typeof(short?), typeof(ushort), typeof(ushort?),
            typeof(int), typeof(int?), typeof(uint), typeof(uint?),
            typeof(long), typeof(long?), typeof(ulong), typeof(ulong?),
            typeof(Int128), typeof(Int128?), typeof(UInt128), typeof(UInt128?),
            typeof(float), typeof(float?), typeof(double), typeof(double?),
            typeof(decimal), typeof(decimal?), typeof(Half), typeof(Half?),
            typeof(DateTime), typeof(DateTime?), typeof(DateTimeOffset), typeof(DateTimeOffset?),
            typeof(TimeSpan), typeof(TimeSpan?), typeof(Guid), typeof(Guid?),
            typeof(byte[]), typeof(Uri),
            typeof(Memory<byte>), typeof(Memory<byte>?),
            typeof(ReadOnlyMemory<byte>), typeof(ReadOnlyMemory<byte>?),
            typeof(DateOnly), typeof(DateOnly?), typeof(TimeOnly), typeof(TimeOnly?),
            typeof(Version), typeof(SampleKind), typeof(SampleKind?),
            typeof(EchoModel), typeof(NestedModel), typeof(List<int>), typeof(int[]),
            typeof(Dictionary<string, int>), typeof(IReadOnlySet<int>), typeof(ProblemDetails), typeof(ValidationProblemDetails),
            typeof(object), typeof(void), typeof(Span<byte>), typeof(CustomValueStruct)
        ];

        foreach (var t in types)
        {
            yield return [t];
        }
    }

    [Theory]
    [MemberData(nameof(AllScalarParityTypes))]
    public async Task InputFormatter_CanRead_ParityWithDeserializeAsync(Type modelType)
    {
        var options = new XmlSerializerOptions();
        var formatter = new SystemTextXmlInputFormatter(new SystemTextXmlOptions(options));
        var context = CreateInputContext(modelType, Stream.Null, "application/xml");

        bool canRead = formatter.CanRead(context);

        bool deserializeSupported = await CanDeserializeAsyncDirectly(modelType, options);
        Assert.Equal(deserializeSupported, canRead);
    }

    [Fact]
    public async Task InputFormatter_CanRead_DeclinesTypesMatchedByConverterFactory()
    {
        var options = new XmlSerializerOptions();
        options.Converters.Add(new ScalarIntConverterFactory());
        var formatter = new SystemTextXmlInputFormatter(new SystemTextXmlOptions(options));

        Assert.False(formatter.CanRead(CreateInputContext(typeof(int), Stream.Null, "application/xml")));
        Assert.False(await CanDeserializeAsyncDirectly(typeof(int), options));
        Assert.True(formatter.CanRead(CreateInputContext(typeof(int?), Stream.Null, "application/xml")));
        Assert.True(await CanDeserializeAsyncDirectly(typeof(int?), options));
    }

    public static IEnumerable<object[]> OutputParityTypes()
    {
        Type[] types =
        [
            typeof(EchoModel), typeof(NullableFlatModel), typeof(FlatRecord),
            typeof(IgnoredCollectionFlatModel), typeof(AttributedFlatModel),
            typeof(ConditionalIgnoreCollectionModel),
            typeof(string), typeof(int), typeof(int?), typeof(bool), typeof(byte[]),
            typeof(CustomValueStruct), typeof(object),
            typeof(List<int>), typeof(int[]), typeof(Dictionary<string, int>), typeof(IReadOnlySet<int>),
            typeof(NestedModel), typeof(DecimalModel), typeof(EnumPropertyModel),
            typeof(ProblemDetails), typeof(ValidationProblemDetails),
            typeof(AbstractModel), typeof(ITestContract), typeof(InternalFlatModel)
        ];

        foreach (var t in types)
        {
            yield return [t];
        }
    }

    [Theory]
    [MemberData(nameof(OutputParityTypes))]
    public async Task OutputFormatter_CanWriteResult_ParityWithSerializeAsync(Type objectType)
    {
        var options = new XmlSerializerOptions();
        var formatter = new SystemTextXmlOutputFormatter(new SystemTextXmlOptions(options));
        var context = new OutputFormatterWriteContext(new DefaultHttpContext(), (_, _) => new StringWriter(), objectType, null);
        context.ContentType = "application/xml";

        bool canWrite = formatter.CanWriteResult(context);
        bool serializeSupported = await CanSerializeAsyncDirectly(objectType, options);

        Assert.Equal(serializeSupported, canWrite);
    }

    [Fact]
    public async Task OutputFormatter_CanWriteResult_AcceptsTypesMatchedByConverterFactory()
    {
        var rootFactoryOptions = new XmlSerializerOptions();
        rootFactoryOptions.Converters.Add(new EchoModelConverterFactory());
        var rootFormatter = new SystemTextXmlOutputFormatter(new SystemTextXmlOptions(rootFactoryOptions));
        var context = new OutputFormatterWriteContext(new DefaultHttpContext(), (_, _) => new StringWriter(), typeof(EchoModel), new EchoModel());
        context.ContentType = "application/xml";

        Assert.True(await CanSerializeAsyncDirectly(typeof(EchoModel), rootFactoryOptions));
        Assert.True(rootFormatter.CanWriteResult(context));

        var memberFactoryOptions = new XmlSerializerOptions();
        memberFactoryOptions.Converters.Add(new StringConverterFactory());
        var memberFormatter = new SystemTextXmlOutputFormatter(new SystemTextXmlOptions(memberFactoryOptions));
        Assert.True(await CanSerializeAsyncDirectly(typeof(EchoModel), memberFactoryOptions));
        Assert.True(memberFormatter.CanWriteResult(context));
    }

    [Fact]
    public async Task OutputFormatter_CanWriteResult_FourthEditionInvalidMemberAndTextNames_Parity()
    {
        var invalidAttrResolver = new SingleTypeResolver(new XmlTypeInfo<EchoModel>(
            "root",
            static () => new EchoModel(),
            [
                new XmlPropertyInfo("attr\u037F", typeof(string), o => ((EchoModel)o).Name, (o, v) => ((EchoModel)o).Name = (string)v!, XmlMemberKind.Attribute)
            ]));

        var fourthAttrOptions = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth, TypeInfoResolver = invalidAttrResolver };
        var fourthAttrFormatter = new SystemTextXmlOutputFormatter(new SystemTextXmlOptions(fourthAttrOptions));
        var attrCtx = new OutputFormatterWriteContext(new DefaultHttpContext(), (_, _) => new StringWriter(), typeof(EchoModel), new EchoModel { Name = "x" });
        attrCtx.ContentType = "application/xml";

        Assert.Equal(await CanSerializeAsyncDirectly(typeof(EchoModel), fourthAttrOptions), fourthAttrFormatter.CanWriteResult(attrCtx));
        Assert.False(fourthAttrFormatter.CanWriteResult(attrCtx));

        // XmlMemberKind.Text ignores property.Name in Fourth Edition checks
        var textResolver = new SingleTypeResolver(new XmlTypeInfo<EchoModel>(
            "root",
            static () => new EchoModel(),
            [
                new XmlPropertyInfo("text\u037F", typeof(string), o => ((EchoModel)o).Name, (o, v) => ((EchoModel)o).Name = (string)v!, XmlMemberKind.Text)
            ]));
        var fourthTextOptions = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth, TypeInfoResolver = textResolver };
        var fourthTextFormatter = new SystemTextXmlOutputFormatter(new SystemTextXmlOptions(fourthTextOptions));

        Assert.Equal(await CanSerializeAsyncDirectly(typeof(EchoModel), fourthTextOptions), fourthTextFormatter.CanWriteResult(attrCtx));
        Assert.True(fourthTextFormatter.CanWriteResult(attrCtx));
    }

    [Fact]
    public async Task OutputFormatter_CanWriteResult_AcceptsPolymorphicBaseAndRegisteredDerived()
    {
        var baseInfo = new XmlTypeInfo<BaseFlatModel>(
            "Base",
            static () => new BaseFlatModel(),
            [
                new XmlPropertyInfo("Title", typeof(string), o => ((BaseFlatModel)o).Title, (o, v) => ((BaseFlatModel)o).Title = (string)v!)
            ]);
        var derivedInfo = new XmlTypeInfo<DerivedFlatModel>(
            "Derived",
            static () => new DerivedFlatModel(),
            [
                new XmlPropertyInfo("Title", typeof(string), o => ((DerivedFlatModel)o).Title, (o, v) => ((DerivedFlatModel)o).Title = (string)v!),
                new XmlPropertyInfo("Extra", typeof(int), o => ((DerivedFlatModel)o).Extra, (o, v) => ((DerivedFlatModel)o).Extra = (int)v!)
            ]);
        var polyBase = baseInfo.WithDerivedTypes([new KeyValuePair<string, XmlTypeInfo>("d", derivedInfo)]);

        var options = new XmlSerializerOptions { TypeInfoResolver = new SingleTypeResolver(polyBase) };
        var formatter = new SystemTextXmlOutputFormatter(new SystemTextXmlOptions(options));
        var baseContext = new OutputFormatterWriteContext(
            new DefaultHttpContext(), (_, _) => new StringWriter(), typeof(BaseFlatModel), new BaseFlatModel { Title = "base" });
        baseContext.ContentType = "application/xml";

        bool serializeSupported = await CanSerializeAsyncDirectly(typeof(BaseFlatModel), options);
        Assert.True(serializeSupported);
        Assert.True(formatter.CanWriteResult(baseContext));

        // Registered derived runtime instance is also accepted and writes discriminator
        var derivedBody = new MemoryStream();
        var derivedHttp = new DefaultHttpContext();
        derivedHttp.Response.Body = derivedBody;
        var derivedContext = new OutputFormatterWriteContext(
            derivedHttp, (_, _) => new StringWriter(), typeof(BaseFlatModel), new DerivedFlatModel { Title = "derived", Extra = 9 });
        derivedContext.ContentType = "application/xml";
        Assert.True(formatter.CanWriteResult(derivedContext));
        await formatter.WriteResponseBodyAsync(derivedContext, Encoding.UTF8);
        derivedBody.Position = 0;
        string xml = await new StreamReader(derivedBody, Encoding.UTF8).ReadToEndAsync();
        Assert.Contains("derived", xml);
        Assert.Contains("9", xml);
    }

    // BUG REPRO 2: SystemTextXmlOutputFormatter does not override CanWriteResult to decline
    // when declared ObjectType differs from runtime Object.GetType() (e.g. ActionResult<Base> returning Derived),
    // causing WriteFlatRootAsync to throw NotSupportedException -> 500 Internal Server Error.
    [Fact]
    public void OutputFormatter_CanWriteResult_ObjectDeclaredTypeVsDerivedRuntimeValue()
    {
        var formatter = new SystemTextXmlOutputFormatter();

        // Declared typeof(object) with runtime EchoModel -> declined cleanly
        var objectDeclaredContext = new OutputFormatterWriteContext(
            new DefaultHttpContext(), (_, _) => new StringWriter(), typeof(object), new EchoModel { Name = "x" });
        objectDeclaredContext.ContentType = "application/xml";
        Assert.False(formatter.CanWriteResult(objectDeclaredContext));

        // Declared typeof(BaseFlatModel) with runtime DerivedFlatModel -> SerializeAsync rejects runtime type mismatch!
        var derivedRuntimeContext = new OutputFormatterWriteContext(
            new DefaultHttpContext(), (_, _) => new StringWriter(), typeof(BaseFlatModel), new DerivedFlatModel { Title = "x", Extra = 5 });
        derivedRuntimeContext.ContentType = "application/xml";
        Assert.False(formatter.CanWriteResult(derivedRuntimeContext));
    }

    [Fact]
    public async Task Mvc_ObjectResult_DeclaredBaseWithDerivedRuntimeValue_DoesNotReturn500()
    {
        using var server = CreateServer(services =>
        {
            services.AddMvc(o => o.ReturnHttpNotAcceptable = true).AddSystemTextXmlFormatters();
        });
        var client = server.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Get, "adv/derived-from-base");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

        var resp = await client.SendAsync(req);

        Assert.NotEqual(HttpStatusCode.InternalServerError, resp.StatusCode);
    }

    [Fact]
    public async Task Mvc_ObjectResult_DeclaredObjectWithRuntimeEchoModel_SerializesRuntimeTypeCleanly()
    {
        using var server = CreateServer(services =>
        {
            services.AddMvc(o => o.ReturnHttpNotAcceptable = true).AddSystemTextXmlFormatters();
        });
        var client = server.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Get, "adv/object-declared");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

        var resp = await client.SendAsync(req);

        resp.EnsureSuccessStatusCode();
        Assert.Equal("application/xml", resp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("hello", await resp.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Mvc_BadRequestModelState_WithoutJsonFormatter_DoesNotReturn500()
    {
        using var server = CreateServer(services =>
        {
            services.AddMvcCore()
                .AddDataAnnotations()
                .AddApplicationPart(typeof(AdversarialController).Assembly)
                .AddSystemTextXmlFormatters();
        });
        var client = server.CreateClient();

        using var req = new HttpRequestMessage(HttpMethod.Post, "adv/echo-string");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        req.Content = new StringContent("<String>broken", Encoding.UTF8, "application/xml");
        var resp = await client.SendAsync(req);

        Assert.NotEqual(HttpStatusCode.InternalServerError, resp.StatusCode);
        Assert.True(resp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotAcceptable);

        using var badModelReq = new HttpRequestMessage(HttpMethod.Get, "adv/bad-request-modelstate");
        badModelReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        var badModelResp = await client.SendAsync(badModelReq);

        Assert.NotEqual(HttpStatusCode.InternalServerError, badModelResp.StatusCode);
        Assert.True(badModelResp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotAcceptable);
    }

    [Fact]
    public async Task Mvc_BadRequestModelState_WithJsonFormatter_Returns400ValidationProblemDetails()
    {
        using var server = CreateServer(services =>
        {
            services.AddMvc().AddSystemTextXmlFormatters();
        });
        var client = server.CreateClient();

        using var req = new HttpRequestMessage(HttpMethod.Post, "adv/echo-string");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        req.Content = new StringContent("<String>broken", Encoding.UTF8, "application/xml");
        var resp = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("XmlProcessingException", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ParserFailure", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("<!DOCTYPE foo><String>hello</String>")]
    [InlineData("<String>unclosed")]
    [InlineData("<String>ok</String><Extra/>")]
    [InlineData("")]
    public async Task Mvc_DtdMalformedAndEmptyXml_MapTo400WithoutLeakingInternalDetails(string payload)
    {
        using var server = CreateServer(services =>
        {
            services.AddMvc().AddSystemTextXmlFormatters();
        });
        var client = server.CreateClient();

        using var req = new HttpRequestMessage(HttpMethod.Post, "adv/echo-string");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        req.Content = new StringContent(payload, Encoding.UTF8, "application/xml");
        var resp = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("ParserFailure", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("System.Text.Xml.Internal", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Mvc_ScalarParseOverflowAndFormatErrors_MapTo400Cleanly()
    {
        using var server = CreateServer(services =>
        {
            services.AddMvc().AddSystemTextXmlFormatters();
        });
        var client = server.CreateClient();

        var overflowResp = await client.PostAsync("adv/echo-int", new StringContent("<Int32>999999999999999999999</Int32>", Encoding.UTF8, "application/xml"));
        Assert.Equal(HttpStatusCode.BadRequest, overflowResp.StatusCode);

        var guidResp = await client.PostAsync("adv/echo-guid", new StringContent("<Guid>not-a-guid</Guid>", Encoding.UTF8, "application/xml"));
        Assert.Equal(HttpStatusCode.BadRequest, guidResp.StatusCode);
    }

    [Fact]
    public async Task Mvc_MaxCharactersInDocumentExceeded_MapsTo400WithoutLeakingInternalDetails()
    {
        using var server = CreateServer(services =>
        {
            var opts = new XmlSerializerOptions { MaxCharactersInDocument = 64 };
            services.AddMvc().AddSystemTextXmlFormatters(new SystemTextXmlOptions(opts));
        });
        var client = server.CreateClient();

        string payload = $"<String>{new string('a', 200)}</String>";
        using var req = new HttpRequestMessage(HttpMethod.Post, "adv/echo-string");
        req.Content = new StringContent(payload, Encoding.UTF8, "application/xml");
        var resp = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("ParserFailure", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InputFormatter_MidStreamCancellation_PropagatesOperationCanceledException(bool useUtf16)
    {
        var encoding = useUtf16 ? Encoding.Unicode : Encoding.UTF8;
        var formatter = new SystemTextXmlInputFormatter();
        using var cts = new CancellationTokenSource();

        var stream = new CancelAfterFirstReadStream(encoding.GetBytes($"<String>{new string('a', 32_768)}</String>"), cts);
        var ctx = CreateInputContext(typeof(string), stream, "application/xml");
        ctx.HttpContext.RequestAborted = cts.Token;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => formatter.ReadRequestBodyAsync(ctx, encoding));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OutputFormatter_MidStreamCancellation_PropagatesOperationCanceledException(bool useUtf16)
    {
        var encoding = useUtf16 ? Encoding.Unicode : Encoding.UTF8;
        var formatter = new SystemTextXmlOutputFormatter();
        using var cts = new CancellationTokenSource();

        var httpContext = new DefaultHttpContext { RequestAborted = cts.Token };
        httpContext.Response.Body = new CancelAfterFirstWriteStream(cts);
        var model = new EchoModel { Name = new string('b', 32_768), Enabled = true, Count = 1 };
        var ctx = new OutputFormatterWriteContext(httpContext, (_, _) => new StringWriter(), typeof(EchoModel), model);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => formatter.WriteResponseBodyAsync(ctx, encoding));
    }

    [Fact]
    public async Task InputFormatter_TransportIOException_IsNotSwallowedIntoModelState()
    {
        var formatter = new SystemTextXmlInputFormatter();

        // UTF-8 mid-stream IOException
        var utf8Stream = new ThrowingReadStream(Encoding.UTF8.GetBytes("<String>hello"), throwAfterBytes: 8);
        var utf8Ctx = CreateInputContext(typeof(string), utf8Stream, "application/xml");
        await Assert.ThrowsAsync<IOException>(() => formatter.ReadRequestBodyAsync(utf8Ctx, Encoding.UTF8));
        Assert.Equal(0, utf8Ctx.ModelState.ErrorCount);

        // UTF-16 mid-stream IOException (inside CreateTranscodingStream)
        var utf16Stream = new ThrowingReadStream(Encoding.Unicode.GetBytes("<String>hello"), throwAfterBytes: 10);
        var utf16Ctx = CreateInputContext(typeof(string), utf16Stream, "application/xml");
        await Assert.ThrowsAsync<IOException>(() => formatter.ReadRequestBodyAsync(utf16Ctx, Encoding.Unicode));
        Assert.Equal(0, utf16Ctx.ModelState.ErrorCount);
    }

    [Fact]
    public async Task OutputFormatter_TransportIOException_PropagatesOnUtf8AndUtf16()
    {
        var formatter = new SystemTextXmlOutputFormatter();
        var model = new EchoModel { Name = new string('z', 32_768), Enabled = true, Count = 1 };

        var utf8Http = new DefaultHttpContext();
        utf8Http.Response.Body = new ThrowingWriteStream(throwAfterBytes: 128);
        var utf8Ctx = new OutputFormatterWriteContext(utf8Http, (_, _) => new StringWriter(), typeof(EchoModel), model);
        await Assert.ThrowsAsync<IOException>(() => formatter.WriteResponseBodyAsync(utf8Ctx, Encoding.UTF8));

        var utf16Http = new DefaultHttpContext();
        utf16Http.Response.Body = new ThrowingWriteStream(throwAfterBytes: 128);
        var utf16Ctx = new OutputFormatterWriteContext(utf16Http, (_, _) => new StringWriter(), typeof(EchoModel), model);
        await Assert.ThrowsAsync<IOException>(() => formatter.WriteResponseBodyAsync(utf16Ctx, Encoding.Unicode));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AsyncOnlyStream_LargeOver64Kb_RoundTripsWithoutSyncIO(bool useUtf16)
    {
        var encoding = useUtf16 ? Encoding.Unicode : Encoding.UTF8;
        string big = new('K', 80_000);

        var inputFormatter = new SystemTextXmlInputFormatter();
        var inStream = new AsyncOnlyStream(new MemoryStream(encoding.GetBytes($"<String>{big}</String>")));
        var inCtx = CreateInputContext(typeof(string), inStream, "application/xml");
        var inResult = await inputFormatter.ReadRequestBodyAsync(inCtx, encoding);
        Assert.False(inResult.HasError);
        Assert.Equal(big, inResult.Model);

        var outputFormatter = new SystemTextXmlOutputFormatter();
        var backing = new MemoryStream();
        var outStream = new AsyncOnlyStream(backing);
        var outHttp = new DefaultHttpContext();
        outHttp.Response.Body = outStream;
        var outCtx = new OutputFormatterWriteContext(
            outHttp, (_, _) => new StringWriter(), typeof(EchoModel),
            new EchoModel { Name = big, Enabled = true, Count = 999 });

        await outputFormatter.WriteResponseBodyAsync(outCtx, encoding);

        backing.Position = 0;
        string xml = await new StreamReader(backing, encoding).ReadToEndAsync();
        Assert.Contains(big, xml);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InputFormatter_BomHandling_WithAsyncOnlyStream(bool withExplicitUtf16Charset)
    {
        var formatter = new SystemTextXmlInputFormatter();

        // UTF-8 with BOM
        byte[] utf8Bom = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("<String>bom-utf8</String>")];
        var utf8Ctx = CreateInputContext(typeof(string), new AsyncOnlyStream(new MemoryStream(utf8Bom)), "application/xml");
        var utf8Res = await formatter.ReadRequestBodyAsync(utf8Ctx, Encoding.UTF8);
        Assert.False(utf8Res.HasError);
        Assert.Equal("bom-utf8", utf8Res.Model);

        // UTF-16LE with BOM (with explicit charset=utf-16 via TranscodingStream, or auto-detected without charset)
        byte[] utf16Bom = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<String>bom-utf16</String>")];
        var selectedEnc = withExplicitUtf16Charset ? Encoding.Unicode : Encoding.UTF8;
        var utf16Ctx = CreateInputContext(typeof(string), new AsyncOnlyStream(new MemoryStream(utf16Bom)), "application/xml");
        var utf16Res = await formatter.ReadRequestBodyAsync(utf16Ctx, selectedEnc);
        Assert.False(utf16Res.HasError);
        Assert.Equal("bom-utf16", utf16Res.Model);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Kestrel_AllowSynchronousIOFalse_LargeOver64Kb_Utf8AndUtf16_RoundTrips(bool useUtf16)
    {
        var encoding = useUtf16 ? Encoding.Unicode : Encoding.UTF8;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(options =>
        {
            options.AllowSynchronousIO = false;
            options.Listen(IPAddress.Loopback, 0);
        });
        builder.Services.AddMvcCore()
            .AddApplicationPart(typeof(AdversarialController).Assembly)
            .AddSystemTextXmlFormatters();

        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        string large = new('M', 80_000);

        // Large input
        var inResp = await client.PostAsync("adv/echo-string", new StringContent($"<String>{large}</String>", encoding, "application/xml"));
        inResp.EnsureSuccessStatusCode();
        Assert.Equal($"got:{large}", await inResp.Content.ReadAsStringAsync());

        // Large output
        using var outReq = new HttpRequestMessage(HttpMethod.Get, "adv/large-out");
        outReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        outReq.Headers.AcceptCharset.Add(new StringWithQualityHeaderValue(useUtf16 ? "utf-16" : "utf-8"));
        var outResp = await client.SendAsync(outReq);
        outResp.EnsureSuccessStatusCode();
        var bytes = await outResp.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 65_536);
        string outXml = encoding.GetString(bytes);
        Assert.Contains(large, outXml);
    }

    [Theory]
    [InlineData("application/xml")]
    [InlineData("text/xml")]
    [InlineData("application/problem+xml")]
    [InlineData("application/vnd.foo+xml")]
    public async Task MediaTypes_ContentNegotiation_InputAccepted_AndOutputExplicitOrWildcard(string mediaType)
    {
        using var server = CreateServer(services =>
        {
            services.AddMvc(o => o.ReturnHttpNotAcceptable = true).AddSystemTextXmlFormatters();
        });
        var client = server.CreateClient();

        // Input accepts all XML and +xml media types
        var inResp = await client.PostAsync("adv/echo-string", new StringContent("<String>mt-ok</String>", Encoding.UTF8, mediaType));
        inResp.EnsureSuccessStatusCode();
        Assert.Equal("got:mt-ok", await inResp.Content.ReadAsStringAsync());

        // Output negotiates application/xml, text/xml, and explicit [Produces] +xml media types
        string endpoint = string.Equals(mediaType, "application/problem+xml", StringComparison.Ordinal) ? "adv/produces-problem-xml"
            : string.Equals(mediaType, "application/vnd.foo+xml", StringComparison.Ordinal) ? "adv/produces-vnd-xml"
            : "adv/flat-out";
        using var outReq = new HttpRequestMessage(HttpMethod.Get, endpoint);
        outReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(mediaType));
        var outResp = await client.SendAsync(outReq);
        outResp.EnsureSuccessStatusCode();
        Assert.Equal(mediaType, outResp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("hello", await outResp.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("windows-1252")]
    [InlineData("iso-8859-1")]
    [InlineData("invalid-charset")]
    public async Task UnsupportedOrInvalidInputCharset_Returns415UnsupportedMediaType(string charset)
    {
        using var server = CreateServer(services =>
        {
            services.AddMvc(o => o.ReturnHttpNotAcceptable = true).AddSystemTextXmlFormatters();
        });
        var client = server.CreateClient();

        using var inReq = new HttpRequestMessage(HttpMethod.Post, "adv/echo-string");
        var raw = new ByteArrayContent(Encoding.UTF8.GetBytes("<String>hi</String>"));
        raw.Headers.TryAddWithoutValidation("Content-Type", $"application/xml; charset={charset}");
        inReq.Content = raw;
        var inResp = await client.SendAsync(inReq);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, inResp.StatusCode);
    }

    [Fact]
    public async Task ContextResolver_UsesSourceGeneratedTypeInfoWithoutReflectionFallback()
    {
        var spyResolver = new SpyTypeInfoResolver(TestAspNetCoreXmlContext.Default);
        var options = new XmlSerializerOptions { TypeInfoResolver = spyResolver };

        using var server = CreateServer(services =>
        {
            services.AddMvcCore()
                .AddApplicationPart(typeof(AdversarialController).Assembly)
                .AddSystemTextXmlFormatters(new SystemTextXmlOptions(options));
        });
        var client = server.CreateClient();

        // GeneratedFlatModel works via context without reflection
        using var okReq = new HttpRequestMessage(HttpMethod.Get, "adv/generated-out");
        okReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        var okResp = await client.SendAsync(okReq);
        okResp.EnsureSuccessStatusCode();
        Assert.Contains("gen-title", await okResp.Content.ReadAsStringAsync());
        Assert.Contains(typeof(GeneratedFlatModel), spyResolver.QueriedTypes);

        // Scalar input still works with context-configured formatter
        var scalarResp = await client.PostAsync("adv/echo-bytes", new StringContent("<Array>AQID</Array>", Encoding.UTF8, "application/xml"));
        scalarResp.EnsureSuccessStatusCode();
        Assert.Equal("3", await scalarResp.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AttributedAndIgnoredFlatModels_RoundTripThroughOutputFormatter()
    {
        var formatter = new SystemTextXmlOutputFormatter();
        var backing = new MemoryStream();
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = backing;

        var attrModel = new AttributedFlatModel { Id = 7, Body = "content" };
        var ctx = new OutputFormatterWriteContext(httpContext, (_, _) => new StringWriter(), typeof(AttributedFlatModel), attrModel);
        Assert.True(formatter.CanWriteResult(ctx));
        await formatter.WriteResponseBodyAsync(ctx, Encoding.UTF8);

        backing.Position = 0;
        string xml = await new StreamReader(backing, Encoding.UTF8).ReadToEndAsync();
        Assert.Contains("Id=\"7\"", xml);
        Assert.Contains(">content<", xml);
    }

    private static TestServer CreateServer(Action<IServiceCollection> configureServices)
    {
        #pragma warning disable ASPDEPR004, ASPDEPR008
        return new TestServer(new WebHostBuilder()
            .ConfigureServices(configureServices)
            .Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints => endpoints.MapControllers());
            }))
        {
            AllowSynchronousIO = false
        };
        #pragma warning restore ASPDEPR004, ASPDEPR008
    }

    private static async Task<bool> CanDeserializeAsyncDirectly(Type type, XmlSerializerOptions options)
    {
        if (type == typeof(void) || type.IsByRef || type.IsPointer || type.IsByRefLike || type.IsFunctionPointer || type.ContainsGenericParameters)
        {
            return false;
        }

        try
        {
            var method = s_deserializeAsyncMethod.MakeGenericMethod(type);
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes("<Dummy />"));
            var vt = method.Invoke(null, [ms, options, CancellationToken.None]);
            var asTask = vt!.GetType().GetMethod("AsTask")!.Invoke(vt, null)!;
            await (Task)asTask;
            return true;
        }
        catch (TargetInvocationException tie) when (tie.InnerException is NotSupportedException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
        catch (XmlProcessingException)
        {
            // Type was admitted by DeserializeAsync and failed only on XML payload mismatch (<Dummy />).
            return true;
        }
    }

    private static async Task<bool> CanSerializeAsyncDirectly(Type type, XmlSerializerOptions options)
    {
        if (type == typeof(void) || type.IsByRef || type.IsPointer || type.IsByRefLike || type.IsFunctionPointer || type.ContainsGenericParameters)
        {
            return false;
        }

        try
        {
            var method = s_serializeAsyncMethod.MakeGenericMethod(type);
            using var ms = new MemoryStream();
            object? sample = CreateSampleForParity(type);
            var task = (Task)method.Invoke(null, [ms, sample, options, CancellationToken.None])!;
            await task;
            return true;
        }
        catch (TargetInvocationException tie) when (tie.InnerException is NotSupportedException or XmlProcessingException)
        {
            return false;
        }
        catch (Exception ex) when (ex is NotSupportedException or XmlProcessingException)
        {
            return false;
        }
    }

    private static object? CreateSampleForParity(Type type)
    {
        if (type == typeof(ProblemDetails))
        {
            var pd = new ProblemDetails { Title = "Bad Request", Status = 400 };
            pd.Extensions["traceId"] = "trace-1";
            return pd;
        }
        if (type == typeof(ValidationProblemDetails))
        {
            var vpd = new ValidationProblemDetails { Title = "Validation failed", Status = 400 };
            vpd.Extensions["traceId"] = "trace-1";
            return vpd;
        }
        if (type == typeof(SerializableError))
        {
            return new SerializableError { ["key"] = new[] { "err" } };
        }
        if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
        {
            return Activator.CreateInstance(type);
        }
        return null;
    }

    private static InputFormatterContext CreateInputContext(Type modelType, Stream body, string contentType)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Body = body;
        httpContext.Request.ContentType = contentType;
        return new InputFormatterContext(
            httpContext, "value", new ModelStateDictionary(),
            new TestModelMetadata(modelType),
            (_, encoding) => new StreamReader(_, encoding));
    }

    private sealed class SpyTypeInfoResolver(IXmlTypeInfoResolver inner) : IXmlTypeInfoResolver
    {
        public List<Type> QueriedTypes { get; } = [];
        public XmlTypeInfo? GetTypeInfo(Type type)
        {
            QueriedTypes.Add(type);
            return inner.GetTypeInfo(type);
        }
    }

    private sealed class SingleTypeResolver(XmlTypeInfo info) : IXmlTypeInfoResolver
    {
        public XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null;
    }

    private sealed class ScalarIntConverterFactory : XmlConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(int);
        public override XmlConverter CreateConverter(Type typeToConvert, XmlSerializerOptions options) => new IntConverter();
        private sealed class IntConverter : XmlConverter<int>
        {
            public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => 0;
            public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteString("0");
        }
    }

    private sealed class EchoModelConverterFactory : XmlConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(EchoModel);
        public override XmlConverter CreateConverter(Type typeToConvert, XmlSerializerOptions options) => new EchoConverter();
        private sealed class EchoConverter : XmlConverter<EchoModel>
        {
            public override EchoModel? Read(CoreXmlReader reader, XmlSerializerOptions options) => new();
            public override void Write(CoreXmlWriter writer, EchoModel value, XmlSerializerOptions options) => writer.WriteString(value.Name);
        }
    }

    private sealed class StringConverterFactory : XmlConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(string);
        public override XmlConverter CreateConverter(Type typeToConvert, XmlSerializerOptions options) => new StrConverter();
        private sealed class StrConverter : XmlConverter<string>
        {
            public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
            public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) => writer.WriteString(value);
        }
    }

    private sealed class AsyncOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => throw new InvalidOperationException("Synchronous Flush is disallowed.");
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous Read is disallowed.");
        public override int ReadByte() => throw new InvalidOperationException("Synchronous ReadByte is disallowed.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous Write is disallowed.");
        public override void WriteByte(byte value) => throw new InvalidOperationException("Synchronous WriteByte is disallowed.");

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.WriteAsync(buffer, offset, count, cancellationToken);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(buffer, cancellationToken);
    }

    private sealed class CancelAfterFirstReadStream(byte[] data, CancellationTokenSource cts) : Stream
    {
        private int _pos;
        private int _reads;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Sync Read disallowed.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_reads++ > 0)
            {
                cts.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }
            int chunk = Math.Min(buffer.Length, Math.Min(16, data.Length - _pos));
            data.AsSpan(_pos, chunk).CopyTo(buffer.Span);
            _pos += chunk;
            return ValueTask.FromResult(chunk);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    private sealed class CancelAfterFirstWriteStream(CancellationTokenSource cts) : Stream
    {
        private int _writes;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new InvalidOperationException("Sync Flush disallowed.");
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Sync Write disallowed.");

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_writes++ > 0)
            {
                cts.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ThrowingReadStream(byte[] initial, int throwAfterBytes) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Sync Read disallowed.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos >= throwAfterBytes)
            {
                throw new IOException("Simulated mid-stream transport failure.");
            }
            int toCopy = Math.Min(buffer.Length, throwAfterBytes - _pos);
            toCopy = Math.Min(toCopy, initial.Length - _pos);
            initial.AsSpan(_pos, toCopy).CopyTo(buffer.Span);
            _pos += toCopy;
            return ValueTask.FromResult(toCopy);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    private sealed class ThrowingWriteStream(int throwAfterBytes) : Stream
    {
        private int _written;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new InvalidOperationException("Sync Flush disallowed.");
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Sync Write disallowed.");

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _written += buffer.Length;
            if (_written > throwAfterBytes)
            {
                throw new IOException("Simulated mid-stream write transport failure.");
            }
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestModelMetadata : ModelMetadata
    {
        public TestModelMetadata(Type modelType) : base(ModelMetadataIdentity.ForType(modelType)) { }
        public override IReadOnlyDictionary<object, object> AdditionalValues => new Dictionary<object, object>();
        public override ModelPropertyCollection Properties => new(Array.Empty<ModelMetadata>());
        public override string? BinderModelName => null;
        public override Type? BinderType => null;
        public override BindingSource? BindingSource => null;
        public override bool ConvertEmptyStringToNull => false;
        public override string? DataTypeName => null;
        public override string? Description => null;
        public override string? DisplayFormatString => null;
        public override string? DisplayName => null;
        public override string? EditFormatString => null;
        public override ModelMetadata? ElementMetadata => null;
        public override IEnumerable<KeyValuePair<EnumGroupAndName, string>>? EnumGroupedDisplayNamesAndValues => null;
        public override IReadOnlyDictionary<string, string>? EnumNamesAndValues => null;
        public override bool HasNonDefaultEditFormat => false;
        public override bool HtmlEncode => false;
        public override bool HideSurroundingHtml => false;
        public override bool IsBindingAllowed => true;
        public override bool IsBindingRequired => false;
        public override bool IsEnum => false;
        public override bool IsFlagsEnum => false;
        public override bool IsReadOnly => false;
        public override bool IsRequired => false;
        public override ModelBindingMessageProvider ModelBindingMessageProvider => new TestMessageProvider();
        public override int Order => 0;
        public override string? Placeholder => null;
        public override string? NullDisplayText => null;
        public override IPropertyFilterProvider? PropertyFilterProvider => null;
        public override bool ShowForDisplay => true;
        public override bool ShowForEdit => true;
        public override string? SimpleDisplayProperty => null;
        public override string? TemplateHint => null;
        public override bool ValidateChildren => false;
        public override IReadOnlyList<object> ValidatorMetadata => Array.Empty<object>();
        public override Func<object, object?>? PropertyGetter => null;
        public override Action<object, object?>? PropertySetter => null;
    }

    private sealed class TestMessageProvider : ModelBindingMessageProvider
    {
        public override Func<string, string> MissingBindRequiredValueAccessor => _ => string.Empty;
        public override Func<string> MissingKeyOrValueAccessor => () => string.Empty;
        public override Func<string> MissingRequestBodyRequiredValueAccessor => () => string.Empty;
        public override Func<string, string> ValueMustNotBeNullAccessor => _ => string.Empty;
        public override Func<string, string, string> AttemptedValueIsInvalidAccessor => (_, _) => string.Empty;
        public override Func<string, string> NonPropertyAttemptedValueIsInvalidAccessor => _ => string.Empty;
        public override Func<string, string> UnknownValueIsInvalidAccessor => _ => string.Empty;
        public override Func<string> NonPropertyUnknownValueIsInvalidAccessor => () => string.Empty;
        public override Func<string, string> ValueIsInvalidAccessor => _ => string.Empty;
        public override Func<string, string> ValueMustBeANumberAccessor => _ => string.Empty;
        public override Func<string> NonPropertyValueMustBeANumberAccessor => () => string.Empty;
    }
}

[ApiController]
[Route("adv")]
public class AdversarialController : ControllerBase
{
    [HttpPost("echo-string")]
    public IActionResult EchoString([FromBody] string value) => Content($"got:{value}", "text/plain");

    [HttpPost("echo-int")]
    public IActionResult EchoInt([FromBody] int value) => Content($"got:{value}", "text/plain");

    [HttpPost("echo-guid")]
    public IActionResult EchoGuid([FromBody] Guid value) => Content($"got:{value}", "text/plain");

    [HttpPost("echo-bytes")]
    public IActionResult EchoBytes([FromBody] byte[] value) => Content(value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), "text/plain");

    [HttpGet("flat-out")]
    public IActionResult FlatOut() => Ok(new EchoModel { Name = "hello", Enabled = true, Count = 42 });

    [HttpGet("produces-problem-xml")]
    [Produces("application/problem+xml")]
    public IActionResult ProducesProblemXml() => Ok(new EchoModel { Name = "hello", Enabled = true, Count = 42 });

    [HttpGet("produces-vnd-xml")]
    [Produces("application/vnd.foo+xml")]
    public IActionResult ProducesVndXml() => Ok(new EchoModel { Name = "hello", Enabled = true, Count = 42 });

    [HttpGet("large-out")]
    public IActionResult LargeOut() => Ok(new EchoModel { Name = new string('M', 80_000), Enabled = true, Count = 42 });

    [HttpGet("generated-out")]
    public IActionResult GeneratedOut() => Ok(new GeneratedFlatModel { Title = "gen-title", Flag = true, Code = 7 });

    [HttpGet("derived-from-base")]
    public ActionResult<BaseFlatModel> DerivedFromBase() => new DerivedFlatModel { Title = "derived", Extra = 5 };

    [HttpGet("object-declared")]
    public IActionResult ObjectDeclared() => new ObjectResult(new EchoModel { Name = "hello", Enabled = true, Count = 42 })
    {
        DeclaredType = typeof(object)
    };

    [HttpGet("bad-request-modelstate")]
    public IActionResult BadRequestModelState()
    {
        ModelState.AddModelError("key", "invalid");
        return BadRequest(ModelState);
    }
}

public class BaseFlatModel
{
    public string Title { get; set; } = "";
}

public class DerivedFlatModel : BaseFlatModel
{
    public int Extra { get; set; }
}

public record FlatRecord(string Name, int Count);

public class IgnoredCollectionFlatModel
{
    public string Name { get; set; } = "";
    [XmlIgnore]
    public List<int> Ignored { get; set; } = [];
}

public class ConditionalIgnoreCollectionModel
{
    public string Name { get; set; } = "";
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)]
    public List<int> IgnoredOnWrite { get; set; } = [];
}

public class AttributedFlatModel
{
    [XmlAttribute("Id")]
    public int Id { get; set; }
    [XmlText]
    public string Body { get; set; } = "";
}

public class EnumPropertyModel
{
    public SampleKind Kind { get; set; }
}

public struct CustomValueStruct
{
    public int X { get; set; }
}
