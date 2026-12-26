using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CoreXml;
using CoreXml.AspNetCore;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.AspNetCore.Tests;

/// <summary>
/// Unit tests for <see cref="CoreXmlOutputFormatter"/> and
/// <see cref="CoreXmlInputFormatter"/>.
/// </summary>
public class SystemTextXmlFormatterTests
{
    [Test]
    public async Task OutputFormatter_SerializesFlatScalarObject_Utf8()
    {
        var formatter = new CoreXmlOutputFormatter();
        var model = new EchoModel { Name = "hello", Enabled = true, Count = 42 };
        var responseBody = new MemoryStream();
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = responseBody;
        var context = new OutputFormatterWriteContext(httpContext, (_, _) => new StringWriter(), typeof(EchoModel), model);

        await formatter.WriteResponseBodyAsync(context, Encoding.UTF8);

        responseBody.Position = 0;
        var body = await new StreamReader(responseBody, Encoding.UTF8).ReadToEndAsync();
        body.ShouldContain("hello",Case.Sensitive);
        body.ShouldContain("true",Case.Sensitive);
        body.ShouldContain("42",Case.Sensitive);
    }

    [Test]
    public async Task OutputFormatter_SerializesFlatScalarObject_Utf16()
    {
        var formatter = new CoreXmlOutputFormatter();
        var model = new EchoModel { Name = "hello", Enabled = true, Count = 42 };
        var responseBody = new MemoryStream();
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = responseBody;
        var context = new OutputFormatterWriteContext(httpContext, (_, _) => new StringWriter(), typeof(EchoModel), model);

        await formatter.WriteResponseBodyAsync(context, Encoding.Unicode);

        responseBody.Position = 0;
        var body = await new StreamReader(responseBody, Encoding.Unicode).ReadToEndAsync();
        body.ShouldContain("hello",Case.Sensitive);
        body.ShouldContain("true",Case.Sensitive);
        body.ShouldContain("42",Case.Sensitive);
    }

    [Test]
    public async Task InputFormatter_BindsScalar_Utf8()
    {
        var formatter = new CoreXmlInputFormatter();
        var body = new MemoryStream(Encoding.UTF8.GetBytes("<String>hello</String>"));
        var context = CreateInputContext(typeof(string), body, "application/xml");

        var result = await formatter.ReadRequestBodyAsync(context, Encoding.UTF8);

        result.HasError.ShouldBeFalse();
        result.IsModelSet.ShouldBeTrue();
        result.Model.ShouldBe("hello");
    }

    [Test]
    public async Task InputFormatter_BindsScalar_Utf16()
    {
        var formatter = new CoreXmlInputFormatter();
        var body = new MemoryStream(Encoding.Unicode.GetBytes("<String>hello</String>"));
        var context = CreateInputContext(typeof(string), body, "text/xml");

        var result = await formatter.ReadRequestBodyAsync(context, Encoding.Unicode);

        result.HasError.ShouldBeFalse();
        result.IsModelSet.ShouldBeTrue();
        result.Model.ShouldBe("hello");
    }

    [Test]
    public async Task InputFormatter_BindsNilScalar_ReturnsSuccessNull()
    {
        var formatter = new CoreXmlInputFormatter();
        var body = new MemoryStream(Encoding.UTF8.GetBytes("<String xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />"));
        var context = CreateInputContext(typeof(string), body, "application/xml");

        var result = await formatter.ReadRequestBodyAsync(context, Encoding.UTF8);

        result.HasError.ShouldBeFalse();
        result.IsModelSet.ShouldBeTrue();
        result.Model.ShouldBeNull();
    }

    [Test]
    public async Task InputFormatter_MapsUnsupportedTypeToError()
    {
        var formatter = new CoreXmlInputFormatter();
        var body = new MemoryStream(Encoding.UTF8.GetBytes("<name>hello</name>"));
        var context = CreateInputContext(typeof(EchoModel), body, "application/xml");

        var result = await formatter.ReadRequestBodyAsync(context, Encoding.UTF8);

        result.HasError.ShouldBeTrue();
        result.IsModelSet.ShouldBeFalse();
    }

    [Test]
    public async Task InputFormatter_MapsMalformedXmlToError()
    {
        var formatter = new CoreXmlInputFormatter();
        var body = new MemoryStream(Encoding.UTF8.GetBytes("<String>hello"));
        var context = CreateInputContext(typeof(string), body, "application/xml");

        var result = await formatter.ReadRequestBodyAsync(context, Encoding.UTF8);

        result.HasError.ShouldBeTrue();
        result.IsModelSet.ShouldBeFalse();
        (context.ModelState.ErrorCount > 0).ShouldBeTrue();
    }

    [Test]
    public async Task InputFormatter_MapsInvalidScalarValueToError()
    {
        var formatter = new CoreXmlInputFormatter();
        var body = new MemoryStream(Encoding.UTF8.GetBytes("<Int32>not-a-number</Int32>"));
        var context = CreateInputContext(typeof(int), body, "application/xml");

        var result = await formatter.ReadRequestBodyAsync(context, Encoding.UTF8);

        result.HasError.ShouldBeTrue();
        result.IsModelSet.ShouldBeFalse();
        (context.ModelState.ErrorCount > 0).ShouldBeTrue();
    }

    [Test]
    public void InputFormatter_SupportsXmlMediaTypes()
    {
        var formatter = new CoreXmlInputFormatter();
        formatter.SupportedMediaTypes.Contains("application/xml", StringComparer.Ordinal).ShouldBeTrue();
        formatter.SupportedMediaTypes.Contains("text/xml", StringComparer.Ordinal).ShouldBeTrue();
        formatter.SupportedMediaTypes.Contains("application/*+xml", StringComparer.Ordinal).ShouldBeTrue();
        formatter.SupportedMediaTypes.Contains("application/json", StringComparer.Ordinal).ShouldBeFalse();
    }

    [Test]
    public void OutputFormatter_SupportsXmlMediaTypes()
    {
        var formatter = new CoreXmlOutputFormatter();
        formatter.SupportedMediaTypes.Contains("application/xml", StringComparer.Ordinal).ShouldBeTrue();
        formatter.SupportedMediaTypes.Contains("text/xml", StringComparer.Ordinal).ShouldBeTrue();
        formatter.SupportedMediaTypes.Contains("application/*+xml", StringComparer.Ordinal).ShouldBeTrue();
        formatter.SupportedMediaTypes.Contains("application/json", StringComparer.Ordinal).ShouldBeFalse();
    }
    [TestCase(typeof(string),true)]
    [TestCase(typeof(int),true)]
    [TestCase(typeof(int?),true)]
    [TestCase(typeof(bool),true)]
    [TestCase(typeof(bool?),true)]
    [TestCase(typeof(decimal),true)]
    [TestCase(typeof(DateTime),true)]
    [TestCase(typeof(Guid),true)]
    [TestCase(typeof(byte[]),true)]
    [TestCase(typeof(Uri),true)]
    [TestCase(typeof(SampleKind),true)]
    [TestCase(typeof(DateOnly),true)]
    [TestCase(typeof(TimeOnly),true)]
    [TestCase(typeof(ReadOnlyMemory<byte>),true)]
    [TestCase(typeof(EchoModel),true)]
    [TestCase(typeof(NestedModel),true)]
    [TestCase(typeof(List<int>),true)]
    [TestCase(typeof(int[]),true)]
    [TestCase(typeof(Dictionary<string, int>),true)]
    [TestCase(typeof(object),false)]
    [TestCase(typeof(void),false)]
    [TestCase(typeof(Span<byte>),false)]
    [TestCase(typeof(AbstractModel),false)]
    [TestCase(typeof(ITestContract),false)]
    [TestCase(typeof(InternalFlatModel),false)]
    public void InputFormatter_CanRead_MatchesDeserializeAsyncContract(Type modelType, bool expected)
    {
        var formatter = new CoreXmlInputFormatter();
        var context = CreateInputContext(modelType, Stream.Null, "application/xml");

        formatter.CanRead(context).ShouldBe(expected);
    }

    [Test]
    public void InputFormatter_CanRead_DeclinesTypesWithConverterOrAllowDtd()
    {
        var converterOptions = new XmlSerializerOptions();
        converterOptions.Converters.Add(new SampleStringConverter());
        var converterFormatter = new CoreXmlInputFormatter(new CoreXmlOptions(converterOptions));

        converterFormatter.CanRead(CreateInputContext(typeof(string), Stream.Null, "application/xml")).ShouldBeFalse();
        converterFormatter.CanRead(CreateInputContext(typeof(int), Stream.Null, "application/xml")).ShouldBeTrue();

        var dtdOptions = new XmlSerializerOptions { AllowDtd = true };
        var dtdFormatter = new CoreXmlInputFormatter(new CoreXmlOptions(dtdOptions));

        dtdFormatter.CanRead(CreateInputContext(typeof(string), Stream.Null, "application/xml")).ShouldBeFalse();
    }
    [TestCase(typeof(EchoModel),true)]
    [TestCase(typeof(NullableFlatModel),true)]
    [TestCase(typeof(string),true)]
    [TestCase(typeof(int),true)]
    [TestCase(typeof(List<int>),true)]
    [TestCase(typeof(EchoModel[]),true)]
    [TestCase(typeof(NestedModel),true)]
    [TestCase(typeof(DecimalModel),true)]
    [TestCase(typeof(Dictionary<string, int>),true)]
    [TestCase(typeof(object),false)]
    [TestCase(typeof(ProblemDetails),false)]
    [TestCase(typeof(ValidationProblemDetails),false)]
    [TestCase(typeof(AbstractModel),false)]
    [TestCase(typeof(ITestContract),false)]
    [TestCase(typeof(InternalFlatModel),false)]
    public void OutputFormatter_CanWriteResult_MatchesStreamingSerializeAsyncContract(Type objectType, bool expected)
    {
        var formatter = new CoreXmlOutputFormatter();
        var context = new OutputFormatterWriteContext(new DefaultHttpContext(), (_, _) => new StringWriter(), objectType, null);
        context.ContentType = "application/xml";

        formatter.CanWriteResult(context).ShouldBe(expected);
    }

    [Test]
    public void OutputFormatter_CanWriteResult_DeclinesNullObjectType()
    {
        var formatter = new CoreXmlOutputFormatter();
        var context = new OutputFormatterWriteContext(new DefaultHttpContext(), (_, _) => new StringWriter(), null, null);
        context.ContentType = "application/xml";

        formatter.CanWriteResult(context).ShouldBeFalse();
    }

    [Test]
    public async Task OutputFormatter_CanWriteResult_AcceptsConverterRegisteredRootAndMember()
    {
        var rootConverterOptions = new XmlSerializerOptions();
        rootConverterOptions.Converters.Add(new EchoModelConverter());
        var rootFormatter = new CoreXmlOutputFormatter(new CoreXmlOptions(rootConverterOptions));
        var rootBody = new MemoryStream();
        var rootHttp = new DefaultHttpContext();
        rootHttp.Response.Body = rootBody;
        var rootContext = new OutputFormatterWriteContext(rootHttp, (_, _) => new StringWriter(), typeof(EchoModel), new EchoModel { Name = "conv" });
        rootContext.ContentType = "application/xml";
        rootFormatter.CanWriteResult(rootContext).ShouldBeTrue();
        await rootFormatter.WriteResponseBodyAsync(rootContext, Encoding.UTF8);
        rootBody.Position = 0;
        (await new StreamReader(rootBody, Encoding.UTF8).ReadToEndAsync()).ShouldBe("<EchoModel>conv</EchoModel>");

        var memberConverterOptions = new XmlSerializerOptions();
        memberConverterOptions.Converters.Add(new SampleStringConverter());
        var memberFormatter = new CoreXmlOutputFormatter(new CoreXmlOptions(memberConverterOptions));
        var memberBody = new MemoryStream();
        var memberHttp = new DefaultHttpContext();
        memberHttp.Response.Body = memberBody;
        var memberContext = new OutputFormatterWriteContext(memberHttp, (_, _) => new StringWriter(), typeof(EchoModel), new EchoModel { Name = "mconv", Enabled = true, Count = 3 });
        memberContext.ContentType = "application/xml";
        memberFormatter.CanWriteResult(memberContext).ShouldBeTrue();
        await memberFormatter.WriteResponseBodyAsync(memberContext, Encoding.UTF8);
        memberBody.Position = 0;
        (await new StreamReader(memberBody, Encoding.UTF8).ReadToEndAsync()).ShouldContain("mconv",Case.Sensitive);
    }

    [Test]
    public async Task InputAndOutputFormatters_RoundTripComplexGraphsCollectionsAndContext()
    {
        var inputFormatter = new CoreXmlInputFormatter();
        var outputFormatter = new CoreXmlOutputFormatter();

        // Nested model round-trip via PipeWriter -> PipeReader
        var nested = new NestedModel { Child = new EchoModel { Name = "inner", Enabled = true, Count = 7 } };
        var buffer = new MemoryStream();
        var outHttp = new DefaultHttpContext();
        outHttp.Response.Body = buffer;
        var outCtx = new OutputFormatterWriteContext(outHttp, (_, _) => new StringWriter(), typeof(NestedModel), nested);
        await outputFormatter.WriteResponseBodyAsync(outCtx, Encoding.UTF8);

        buffer.Position = 0;
        var inCtx = CreateInputContext(typeof(NestedModel), buffer, "application/xml");
        var inRes = await inputFormatter.ReadRequestBodyAsync(inCtx, Encoding.UTF8);
        inRes.HasError.ShouldBeFalse();
        var roundNested = inRes.Model.ShouldBeOfType<NestedModel>();
        roundNested.Child.ShouldNotBeNull();
        ((roundNested.Child.Name, roundNested.Child.Enabled, roundNested.Child.Count)).ShouldBe(("inner", true, 7));

        // Source-generated XmlSerializerContext round-trip (PipeWriter -> PipeReader)
        var ctxOptions = new CoreXmlOptions(TestAspNetCoreXmlContext.Default);
        ctxOptions.SerializerContext.ShouldBeSameAs(TestAspNetCoreXmlContext.Default);
        var ctxIn = new CoreXmlInputFormatter(ctxOptions);
        var ctxOut = new CoreXmlOutputFormatter(ctxOptions);
        var genModel = new GeneratedFlatModel { Title = "pipe-gen", Flag = true, Code = 42 };
        var genBuffer = new MemoryStream();
        var genHttp = new DefaultHttpContext();
        genHttp.Response.Body = genBuffer;
        await ctxOut.WriteResponseBodyAsync(new OutputFormatterWriteContext(genHttp, (_, _) => new StringWriter(), typeof(GeneratedFlatModel), genModel), Encoding.UTF8);

        genBuffer.Position = 0;
        var genRes = await ctxIn.ReadRequestBodyAsync(CreateInputContext(typeof(GeneratedFlatModel), genBuffer, "application/xml"), Encoding.UTF8);
        genRes.HasError.ShouldBeFalse();
        var roundGen = genRes.Model.ShouldBeOfType<GeneratedFlatModel>();
        ((roundGen.Title, roundGen.Flag, roundGen.Code)).ShouldBe(("pipe-gen", true, 42));

        // Non-null Nullable<T> scalar (ObjectType = typeof(int?), Object.GetType() = typeof(int))
        var nullableBuf = new MemoryStream();
        var nullableHttp = new DefaultHttpContext();
        nullableHttp.Response.Body = nullableBuf;
        var nullableCtx = new OutputFormatterWriteContext(nullableHttp, (_, _) => new StringWriter(), typeof(int?), (int?)99);
        nullableCtx.ContentType = "application/xml";
        outputFormatter.CanWriteResult(nullableCtx).ShouldBeTrue();
        await outputFormatter.WriteResponseBodyAsync(nullableCtx, Encoding.UTF8);
        nullableBuf.Position = 0;
        (await new StreamReader(nullableBuf, Encoding.UTF8).ReadToEndAsync()).ShouldBe("<Int32>99</Int32>");
    }

    [Test]
    public void OutputFormatter_CanWriteResult_DeclinesFifthEditionOnlyNamesInFourthEdition()
    {
        var resolver = new SingleTypeResolver(new XmlTypeInfo<EchoModel>(
            "root\u037F",
            static () => new EchoModel(),
            [
                new XmlPropertyInfo("Name", typeof(string), o => ((EchoModel)o).Name, (o, v) => ((EchoModel)o).Name = (string)v!)
            ]));

        var fourthOptions = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth, TypeInfoResolver = resolver };
        var fourthFormatter = new CoreXmlOutputFormatter(new CoreXmlOptions(fourthOptions));
        var fifthOptions = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth, TypeInfoResolver = resolver };
        var fifthFormatter = new CoreXmlOutputFormatter(new CoreXmlOptions(fifthOptions));

        var context = new OutputFormatterWriteContext(new DefaultHttpContext(), (_, _) => new StringWriter(), typeof(EchoModel), new EchoModel());
        context.ContentType = "application/xml";

        fourthFormatter.CanWriteResult(context).ShouldBeFalse();
        fifthFormatter.CanWriteResult(context).ShouldBeTrue();
    }

    [Test]
    public async Task OutputFormatter_FlatXmlTextSourceGen_MatchesBytes_AndCancelsOnRequestAborted()
    {
        var formatter = new CoreXmlOutputFormatter(new CoreXmlOptions(TestAspNetCoreXmlContext.Default));
        var model = new GeneratedCompactHelloModel { Message = "Hello, ASP.NET!" };
        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(model, TestAspNetCoreXmlContext.Default);

        var responseBody = new MemoryStream();
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = responseBody;
        var writeContext = new OutputFormatterWriteContext(httpContext, (_, _) => new StringWriter(), typeof(GeneratedCompactHelloModel), model)
        {
            ContentType = "application/xml"
        };

        await formatter.WriteResponseBodyAsync(writeContext, Encoding.UTF8);
        responseBody.ToArray().ShouldBe(expected);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var abortedBody = new MemoryStream();
        var abortedHttp = new DefaultHttpContext { RequestAborted = cts.Token };
        abortedHttp.Response.Body = abortedBody;
        var abortedContext = new OutputFormatterWriteContext(abortedHttp, (_, _) => new StringWriter(), typeof(GeneratedCompactHelloModel), model)
        {
            ContentType = "application/xml"
        };

        await Should.ThrowAsync<OperationCanceledException>(() => formatter.WriteResponseBodyAsync(abortedContext, Encoding.UTF8));
        abortedBody.ToArray().ShouldBeEmpty();
    }

    [Test]
    public async Task OutputFormatter_UsesXmlSerializerContext_AndDeclinesUnregisteredTypes()
    {
        var formatter = new CoreXmlOutputFormatter(new CoreXmlOptions(TestAspNetCoreXmlContext.Default));

        var validContext = new OutputFormatterWriteContext(
            new DefaultHttpContext(), (_, _) => new StringWriter(), typeof(GeneratedFlatModel),
            new GeneratedFlatModel { Title = "from-context", Flag = true, Code = 99 });
        validContext.ContentType = "application/xml";

        var invalidContext = new OutputFormatterWriteContext(
            new DefaultHttpContext(), (_, _) => new StringWriter(), typeof(EchoModel), new EchoModel());
        invalidContext.ContentType = "application/xml";

        formatter.CanWriteResult(validContext).ShouldBeTrue();
        formatter.CanWriteResult(invalidContext).ShouldBeFalse();

        var responseBody = new MemoryStream();
        validContext.HttpContext.Response.Body = responseBody;
        await formatter.WriteResponseBodyAsync(validContext, Encoding.UTF8);

        responseBody.Position = 0;
        var xml = await new StreamReader(responseBody, Encoding.UTF8).ReadToEndAsync();
        xml.ShouldContain("from-context",Case.Sensitive);
        xml.ShouldContain("true",Case.Sensitive);
        xml.ShouldContain("99",Case.Sensitive);
    }

    [Test]
    public async Task InputAndOutputFormatters_SupportApplicationFhirXmlMediaType()
    {
        var inputFormatter = new CoreXmlInputFormatter();
        var outputFormatter = new CoreXmlOutputFormatter();

        var writeHttp = new DefaultHttpContext();
        writeHttp.Request.Headers.Accept = "application/fhir+xml";
        using var responseBody = new MemoryStream();
        writeHttp.Response.Body = responseBody;

        var sample = new EchoModel { Name = "SyntheticClinic", Enabled = true, Count = 42 };
        IReadOnlyList<string>? supported = outputFormatter.GetSupportedContentTypes("application/fhir+xml", typeof(EchoModel));
        supported.ShouldNotBeNull();
        supported.Contains("application/fhir+xml", StringComparer.Ordinal).ShouldBeTrue();

        var writeContext = new OutputFormatterWriteContext(writeHttp, (_, _) => new StringWriter(), typeof(EchoModel), sample)
        {
            ContentType = "application/fhir+xml",
            ContentTypeIsServerDefined = true,
        };
        outputFormatter.CanWriteResult(writeContext).ShouldBeTrue();
        await outputFormatter.WriteResponseBodyAsync(writeContext, Encoding.UTF8);

        responseBody.Position = 0;
        var readHttp = new DefaultHttpContext();
        readHttp.Request.ContentType = "application/fhir+xml; charset=utf-8";
        readHttp.Request.Body = responseBody;

        var provider = new EmptyModelMetadataProvider();
        var readContext = new InputFormatterContext(
            readHttp,
            modelName: "",
            modelState: new ModelStateDictionary(),
            metadata: provider.GetMetadataForType(typeof(EchoModel)),
            readerFactory: (s, e) => new StreamReader(s, e),
            treatEmptyInputAsDefaultValue: false);
        inputFormatter.CanRead(readContext).ShouldBeTrue();
        InputFormatterResult result = await inputFormatter.ReadRequestBodyAsync(readContext, Encoding.UTF8);
        result.HasError.ShouldBeFalse();
        var roundTripped = result.Model.ShouldBeOfType<EchoModel>();
        roundTripped.Name.ShouldBe("SyntheticClinic");
        roundTripped.Enabled.ShouldBeTrue();
        roundTripped.Count.ShouldBe(42);
    }

    [Test]
    public async Task OutputFormatter_UsesCustomNonGenericXmlTypeInfoResolver()
    {
        var info = new XmlTypeInfo(
            typeof(EchoModel),
            "custom-root",
            static () => new EchoModel(),
            [
                new XmlPropertyInfo("label", typeof(string), o => ((EchoModel)o).Name, (o, v) => ((EchoModel)o).Name = (string)v!),
                new XmlPropertyInfo("active", typeof(bool), o => ((EchoModel)o).Enabled, (o, v) => ((EchoModel)o).Enabled = (bool)v!),
                new XmlPropertyInfo("num", typeof(int), o => ((EchoModel)o).Count, (o, v) => ((EchoModel)o).Count = (int)v!),
            ]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new SingleTypeResolver(info) };
        var formatter = new CoreXmlOutputFormatter(new CoreXmlOptions(options));
        var responseBody = new MemoryStream();
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = responseBody;
        var context = new OutputFormatterWriteContext(
            httpContext, (_, _) => new StringWriter(), typeof(EchoModel),
            new EchoModel { Name = "abc", Enabled = false, Count = 12 });

        await formatter.WriteResponseBodyAsync(context, Encoding.UTF8);

        responseBody.Position = 0;
        var xml = await new StreamReader(responseBody, Encoding.UTF8).ReadToEndAsync();
        xml.ShouldBe("<custom-root><label>abc</label><active>false</active><num>12</num></custom-root>");
    }
    [TestCase(true)]
    [TestCase(false)]
    public async Task OutputFormatter_WriteResponseBodyAsync_PropagatesOperationCanceledException(bool useUtf16)
    {
        var formatter = new CoreXmlOutputFormatter();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var httpContext = new DefaultHttpContext { RequestAborted = cts.Token };
        httpContext.Response.Body = new AsyncOnlyStream(new MemoryStream());
        var model = new EchoModel { Name = "hello", Enabled = true, Count = 1 };
        var context = new OutputFormatterWriteContext(httpContext, (_, _) => new StringWriter(), typeof(EchoModel), model);
        var encoding = useUtf16 ? Encoding.Unicode : Encoding.UTF8;

        await Should.ThrowAsync<OperationCanceledException>(            () => formatter.WriteResponseBodyAsync(context, encoding));
    }
    [TestCase(true)]
    [TestCase(false)]
    public async Task InputFormatter_ReadRequestBodyAsync_PropagatesOperationCanceledException(bool useUtf16)
    {
        var formatter = new CoreXmlInputFormatter();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var encoding = useUtf16 ? Encoding.Unicode : Encoding.UTF8;
        var body = new AsyncOnlyStream(new MemoryStream(encoding.GetBytes("<String>hello</String>")));
        var context = CreateInputContext(typeof(string), body, "application/xml");
        context.HttpContext.RequestAborted = cts.Token;

        await Should.ThrowAsync<OperationCanceledException>(            () => formatter.ReadRequestBodyAsync(context, encoding));
    }
    [TestCase(true)]
    [TestCase(false)]
    public async Task Formatters_NeverUseSynchronousIO_WithAsyncOnlyStreams(bool useUtf16)
    {
        var encoding = useUtf16 ? Encoding.Unicode : Encoding.UTF8;

        var inputFormatter = new CoreXmlInputFormatter();
        var inputStream = new AsyncOnlyStream(new MemoryStream(encoding.GetBytes("<Int32>123</Int32>")));
        var inputContext = CreateInputContext(typeof(int), inputStream, "application/xml");

        var readResult = await inputFormatter.ReadRequestBodyAsync(inputContext, encoding);
        readResult.HasError.ShouldBeFalse();
        readResult.Model.ShouldBe(123);

        var outputFormatter = new CoreXmlOutputFormatter();
        var backing = new MemoryStream();
        var outputStream = new AsyncOnlyStream(backing);
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = outputStream;
        var outputContext = new OutputFormatterWriteContext(
            httpContext, (_, _) => new StringWriter(), typeof(EchoModel),
            new EchoModel { Name = "async-only", Enabled = true, Count = 7 });

        await outputFormatter.WriteResponseBodyAsync(outputContext, encoding);

        backing.Position = 0;
        var xml = await new StreamReader(backing, encoding).ReadToEndAsync();
        xml.ShouldContain("async-only",Case.Sensitive);
        xml.ShouldContain("true",Case.Sensitive);
        xml.ShouldContain("7",Case.Sensitive);
    }

    [Test]
    public async Task Formatters_CachedDelegates_WorkConcurrentlyAcrossRepeatedCalls()
    {
        var inputFormatter = new CoreXmlInputFormatter();
        var outputFormatter = new CoreXmlOutputFormatter();

        var tasks = new List<Task>();
        for (int i = 0; i < 16; i++)
        {
            int index = i;
            tasks.Add(Task.Run(async () =>
            {
                var inputBody = new MemoryStream(Encoding.UTF8.GetBytes($"<Int32>{index}</Int32>"));
                var inputContext = CreateInputContext(typeof(int), inputBody, "application/xml");
                var inputResult = await inputFormatter.ReadRequestBodyAsync(inputContext, Encoding.UTF8);
                inputResult.HasError.ShouldBeFalse();
                inputResult.Model.ShouldBe(index);

                var outputBody = new MemoryStream();
                var httpContext = new DefaultHttpContext();
                httpContext.Response.Body = outputBody;
                var outputContext = new OutputFormatterWriteContext(
                    httpContext, (_, _) => new StringWriter(), typeof(EchoModel),
                    new EchoModel { Name = $"item-{index}", Enabled = index % 2 == 0, Count = index });
                await outputFormatter.WriteResponseBodyAsync(outputContext, Encoding.UTF8);
                outputBody.Position = 0;
                var xml = await new StreamReader(outputBody, Encoding.UTF8).ReadToEndAsync();
                xml.ShouldContain($"item-{index}",Case.Sensitive);
            }));
        }

        await Task.WhenAll(tasks);
    }


    [Test]
    public void Options_And_BuilderExtensions_ValidateNullArguments()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new CoreXmlOptions((Serialization.XmlSerializerContext)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => ((Microsoft.Extensions.DependencyInjection.IMvcBuilder)null!).AddCoreXmlFormatters());
        Assert.Throws<ArgumentNullException>(() => ((Microsoft.Extensions.DependencyInjection.IMvcBuilder)null!).AddCoreXmlFormatters(TestAspNetCoreXmlContext.Default));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => ((Microsoft.Extensions.DependencyInjection.IMvcCoreBuilder)null!).AddCoreXmlFormatters());
        Assert.Throws<ArgumentNullException>(() => ((Microsoft.Extensions.DependencyInjection.IMvcCoreBuilder)null!).AddCoreXmlFormatters(TestAspNetCoreXmlContext.Default));
    }

    private sealed class ProbeFactory : XmlConverterFactory
    {
        public int Calls { get; private set; }
        public override bool CanConvert(Type typeToConvert)
        {
            Calls++;
            return false;
        }

        public override XmlConverter? CreateConverter(Type typeToConvert, XmlSerializerOptions options) =>
            throw new InvalidOperationException();
    }
    [TestCase(typeof(Dictionary<string, int>),true)]
    [TestCase(typeof(Dictionary<int, string>),false)]
    [TestCase(typeof(IReadOnlyDictionary<string, int>),true)]
    [TestCase(typeof(EchoModel),true)]
    public void RepeatedNegotiationChecksConvertersAndPreservesDictionaryPriority(Type type, bool accepted)
    {
        var factory = new ProbeFactory();
        var settings = new CoreXmlOptions();
        settings.SerializerOptions.Converters.Add(factory);
        var input = new CoreXmlInputFormatter(settings);
        var output = new CoreXmlOutputFormatter(settings);
        var read = CreateInputContext(type, Stream.Null, "application/xml");
        var write = new OutputFormatterWriteContext(new DefaultHttpContext(), (_, _) => new StringWriter(), type, null)
        {
            ContentType = "application/xml"
        };
        for (int i = 0; i < 3; i++)
        {
            int before = factory.Calls;
            input.CanRead(read).ShouldBe(accepted);
            (factory.Calls > before).ShouldBeTrue();
            before = factory.Calls;
            output.CanWriteResult(write).ShouldBe(accepted);
            (factory.Calls > before).ShouldBeTrue();
        }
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

    private sealed class SingleTypeResolver(XmlTypeInfo info) : IXmlTypeInfoResolver
    {
        public XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null;
    }

    private sealed class SampleStringConverter : XmlConverter<string>
    {
        public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) => writer.WriteString(value);
    }

    private sealed class EchoModelConverter : XmlConverter<EchoModel>
    {
        public override EchoModel? Read(CoreXmlReader reader, XmlSerializerOptions options) => new();
        public override void Write(CoreXmlWriter writer, EchoModel value, XmlSerializerOptions options) => writer.WriteString(value.Name);
    }

    /// <summary>A minimal <see cref="ModelMetadata"/> for unit tests.</summary>
    private sealed class TestModelMetadata : ModelMetadata
    {
        public TestModelMetadata(Type modelType)
            : base(ModelMetadataIdentity.ForType(modelType))
        {
        }

        public override IReadOnlyDictionary<object, object> AdditionalValues => new Dictionary<object, object>();
        public override ModelPropertyCollection Properties => new ModelPropertyCollection(Array.Empty<ModelMetadata>());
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

    /// <summary>Provides empty validation messages (unused by these tests).</summary>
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

public enum SampleKind { Alpha, Beta }

/// <summary>A flat-scalar model (string, bool, int members) suitable for the async write path.</summary>
public class EchoModel
{
    public string Name { get; set; } = null!;
    public bool Enabled { get; set; }
    public int Count { get; set; }
}

public class NullableFlatModel
{
    public string? Title { get; set; }
    public bool? Flag { get; set; }
    public int? Number { get; set; }
}

public class NestedModel
{
    public EchoModel? Child { get; set; }
}

public class DecimalModel
{
    public decimal Amount { get; set; }
}

public abstract class AbstractModel
{
    public string Name { get; set; } = "";
}

public interface ITestContract
{
    string Name { get; }
}

internal sealed class InternalFlatModel
{
    public string Name { get; set; } = "";
}

public sealed class GeneratedFlatModel
{
    public string Title { get; set; } = "";
    public bool Flag { get; set; }
    public int Code { get; set; }
}

[XmlRoot("CompactHello")]
public sealed class GeneratedCompactHelloModel
{
    [XmlText]
    public string Message { get; set; } = "";
}

[XmlSerializable(typeof(GeneratedFlatModel))]
[XmlSerializable(typeof(GeneratedCompactHelloModel))]
public partial class TestAspNetCoreXmlContext : XmlSerializerContext;
