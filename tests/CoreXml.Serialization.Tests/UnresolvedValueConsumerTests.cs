using System.Text;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Serializer = CoreXml.XmlSerializer;
using ShippingCandidateXmlReader = CoreXml.Internal.Reader.Utf16ConformanceXmlReader;
using ShippingParserErrorCode = CoreXml.Internal.Reader.ParserErrorCode;
using ShippingParserFailure = CoreXml.Internal.Reader.ParserFailure;
using ShippingUnresolvedEntityReference = CoreXml.Internal.Reader.UnresolvedEntityReference;
using ShippingEntityReferenceContext = CoreXml.Internal.Reader.EntityReferenceContext;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class UnresolvedValueConsumerTests
{
    [Test]
    public void Shared_root_rejects_unresolved_values_before_flattening_and_preserves_native_controls()
    {
        foreach (int size in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            Reject<ConsumerText>("<!DOCTYPE ConsumerText [<!ENTITY % p ''>%p;]><ConsumerText>left&missing;right</ConsumerText>", size, bytes);
            Reject<ConsumerText>("<?xml version='1.0' standalone='no'?><!DOCTYPE ConsumerText [<!ENTITY % p ''>%p;]><ConsumerText>left&missing;right</ConsumerText>", size, bytes);
            Reject<ConsumerText>("<!DOCTYPE ConsumerText [<!ENTITY % p ''>%p;]><ConsumerText><unknown>skip&missing;</unknown></ConsumerText>", size, bytes);
            Reject<ConsumerAttribute>("<!DOCTYPE ConsumerAttribute [<!ENTITY % p ''>%p;]><ConsumerAttribute a='&missing;'/>", size, bytes);
            Reject<ConsumerAttribute>("<!DOCTYPE ConsumerAttribute [<!ENTITY % p ''>%p;<!ATTLIST ConsumerAttribute a CDATA '&missing;'>]><ConsumerAttribute/>", size, bytes);
            Reject<ConsumerAttribute>("<!DOCTYPE ConsumerAttribute [<!ENTITY % p ''>%p;]><ConsumerAttribute a='known' b='&missing;'/>", size, bytes);
            Reject<ConsumerAttribute>("<!DOCTYPE ConsumerAttribute [<!ENTITY % p ''>%p;]><ConsumerAttribute b='&missing;' a='known'/>", size, bytes);
            Reject<int>("<!DOCTYPE Int32 [<!ENTITY % p ''>%p;]><Int32>1&missing;2</Int32>", size, bytes);
            Reject<int?>("<!DOCTYPE Int32 [<!ENTITY % p ''>%p;]><Int32 xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'>&missing;</Int32>", size, bytes);
            Reject<Dictionary<string, int>>("<!DOCTYPE Dictionary [<!ENTITY % p ''>%p;]><Dictionary><Entry key='a&missing;b'><Value>1</Value></Entry></Dictionary>", size, bytes);
            Reject<Dictionary<string, int>>("<!DOCTYPE Dictionary [<!ENTITY % p ''>%p;<!ATTLIST Entry key CDATA 'a&missing;b'>]><Dictionary><Entry><Value>1</Value></Entry></Dictionary>", size, bytes);
            Reject<ConsumerUnknownAttribute>("<!DOCTYPE ConsumerUnknownAttribute [<!ENTITY % p ''>%p;]><ConsumerUnknownAttribute ignored='&missing;'/>", size, bytes);
            Reject<ConsumerUnknownAttribute>("<!DOCTYPE ConsumerUnknownAttribute [<!ENTITY % p ''>%p;]><ConsumerUnknownAttribute>&missing;</ConsumerUnknownAttribute>", size, bytes);

            // Character references and predefined references are text, not unresolved events.
            EqualPublicAndGuarded<ConsumerText>("<!DOCTYPE ConsumerText [<!ENTITY % p ''>%p;]><ConsumerText>left&#38;missing;&amp;right</ConsumerText>", size, bytes, "left&missing;&right");
            EqualPublicAndGuarded<ConsumerAttribute>("<ConsumerAttribute a='&amp;missing;' b='' />", size, bytes, "&missing;|");
            EqualPublicAndGuarded<ConsumerAttribute>("<ConsumerAttribute a='A' b='B'/>", size, bytes, "A|B");
            EqualPublicAndGuarded<ConsumerAttribute>("<!DOCTYPE ConsumerAttribute [<!ATTLIST ConsumerAttribute a CDATA 'default'>]><ConsumerAttribute b='B'/>", size, bytes, "default|B");
            EqualPublicAndGuarded<int?>("<Int32 xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", size, bytes, "");
            EqualPublicAndGuarded<Dictionary<string, int>>("<Dictionary><Entry key='a&amp;b'><Value>1</Value></Entry></Dictionary>", size, bytes, "a&b=1");
            EqualPublicAndGuarded<Dictionary<string, int>>("<!DOCTYPE Dictionary [<!ATTLIST Entry key CDATA 'a&amp;b'>]><Dictionary><Entry><Value>1</Value></Entry></Dictionary>", size, bytes, "a&b=1");
            EqualPublicAndGuarded<int>("<Int32>42</Int32>", size, bytes, "42");
            EqualPublicAndGuarded<int>("<!DOCTYPE Int32 [<!ENTITY e '42'>]><Int32>&e;</Int32>", size, bytes, "42");
        }

        var factoryOptions = new XmlSerializerOptions { AllowDtd = true };
        int factories = 0, after = 0;
        var info = new XmlTypeInfo(typeof(ConsumerAttribute), "ConsumerAttribute", () => { factories++; return new ConsumerAttribute(); },
            [new XmlPropertyInfo("a", typeof(string), x => ((ConsumerAttribute)x).A, (x, v) => ((ConsumerAttribute)x).A = (string?)v, XmlMemberKind.Attribute)],
            "", null, null, null, _ => after++);
        foreach (int size in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            AssertGuardFailure<ConsumerAttribute>("<!DOCTYPE ConsumerAttribute [<!ENTITY % p ''>%p;]><ConsumerAttribute a='&missing;'/>", factoryOptions, info, size, bytes);
            AssertGuardFailure<ConsumerAttribute>("<!DOCTYPE ConsumerAttribute [<!ENTITY % p ''>%p;<!ATTLIST ConsumerAttribute a CDATA '&missing;'>]><ConsumerAttribute/>", factoryOptions, info, size, bytes);
        }
        factories.ShouldBe(0);
        after.ShouldBe(0);

        var generated = new ConsumerGeneratedContext(new XmlSerializerOptions { AllowDtd = true });
        XmlTypeInfo generatedText = generated.GetTypeInfo(typeof(ConsumerText)).ShouldBeAssignableTo<XmlTypeInfo>()!;
        XmlTypeInfo generatedAttribute = generated.GetTypeInfo(typeof(ConsumerAttribute)).ShouldBeAssignableTo<XmlTypeInfo>()!;
        foreach (int size in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            AssertGuardFailure<ConsumerText>("<!DOCTYPE ConsumerText [<!ENTITY % p ''>%p;]><ConsumerText>left&missing;right</ConsumerText>", generated.Options, generatedText, size, bytes);
            AssertGuardFailure<ConsumerAttribute>("<!DOCTYPE ConsumerAttribute [<!ENTITY % p ''>%p;]><ConsumerAttribute a='&missing;'/>", generated.Options, generatedAttribute, size, bytes);
            AssertGuardFailure<ConsumerAttribute>("<!DOCTYPE ConsumerAttribute [<!ENTITY % p ''>%p;<!ATTLIST ConsumerAttribute a CDATA '&missing;'>]><ConsumerAttribute/>", generated.Options, generatedAttribute, size, bytes);
        }

        var effects = new List<string>();
        var contentInfo = new XmlTypeInfo(typeof(ConsumerText), "ConsumerText", () => { effects.Add("factory"); return new ConsumerText(); },
            [new XmlPropertyInfo("text", typeof(string), x => ((ConsumerText)x).Text, (x, v) => { effects.Add("assign"); ((ConsumerText)x).Text = (string?)v; }, XmlMemberKind.Text)],
            "", null, null, _ => effects.Add("before"), _ => effects.Add("after"));
        foreach (int size in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
            AssertGuardFailure<ConsumerText>("<!DOCTYPE ConsumerText [<!ENTITY % p ''>%p;]><ConsumerText>left&missing;right</ConsumerText>", new() { AllowDtd = true }, contentInfo, size, bytes);
        NUnit.Framework.Assert.That(effects, Is.EqualTo(new[] { "factory", "before", "factory", "before", "factory", "before", "factory", "before", "factory", "before", "factory", "before" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        foreach (string name in new[] { "xmlns", "xml:lang", "xml:space" })
        {
            string xml = "<!DOCTYPE r [<!ENTITY % p ''>%p;]><r " + name + "='&missing;'/>";
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } }).Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile);
            using var rootReader = new ShippingCandidateXmlReader(new StringReader(xml), allowDtd: true, bufferSize: 1);
            var rootOptions = new XmlSerializerOptions { AllowDtd = true };
            rootOptions.MakeReadOnly();
            using var rootGuard = new DepthLimitedXmlReader(rootReader, rootOptions);
            ShouldlyTestExtensions.ShouldThrowExact<ShippingParserFailure>(() => Serializer.ReadRoot(rootGuard, typeof(ConsumerAttribute), rootOptions)).Code.ShouldBe(ShippingParserErrorCode.UnsupportedDtdProfile);
        }

        foreach (string mode in new[] { "consume", "close", "dispose" })
        foreach (int size in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            var convertedOptions = new XmlSerializerOptions { AllowDtd = true };
            var converter = new SwallowingConsumerConverter(mode);
            convertedOptions.Converters.Add(converter);
            AssertGuardFailure<int>("<!DOCTYPE Int32 [<!ENTITY % p ''>%p;]><Int32>1&missing;</Int32>", convertedOptions, null, size, bytes);
            converter.Calls.ShouldBe(1);
            var attributeOptions = new XmlSerializerOptions { AllowDtd = true };
            var attributeConverter = new SwallowingConsumerConverter(mode);
            attributeOptions.Converters.Add(attributeConverter);
            AssertGuardFailure<int>("<!DOCTYPE Int32 [<!ENTITY % p ''>%p;]><Int32 a='&missing;'/>", attributeOptions, null, size, bytes);
            attributeConverter.Calls.ShouldBe(0);
        }

        // Existing Admission_quota_failure_precedes_a_possible_unresolved_replacement covers document/entity/depth quotas
        // in DtdUnresolvedReferenceTests; ConverterTerminalFailureTests retains production reader-guard quota checks.
        // Separate parser/profile failure: it is not misreported as the consumer guard.
        var unsupported = new Utf16ConformanceXmlReader(new StringReader("<!DOCTYPE r [<!ENTITY % p SYSTEM 'urn:blocked'>%p;]><r/>"), allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
        var parserError = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (unsupported.Read()) { } });
        parserError.Code.ShouldBe(ParserErrorCode.ExternalResource);
        parserError.Message.ShouldNotContain("Unexpanded XML entity references cannot be consumed as complete values.",Shouldly.Case.Sensitive);
        unsupported.Close();
    }

    private static void Reject<T>(string xml, int size, bool bytes)
    {
        var options = new XmlSerializerOptions { AllowDtd = true };
        options.MakeReadOnly();
        ShippingCandidateXmlReader candidate;
        TextReader? text = null;
        Stream? stream = null;
        if (bytes)
        {
            stream = new ChunkInput(Encoding.UTF8.GetBytes(xml), size);
            candidate = new ShippingCandidateXmlReader(stream, allowDtd: true, bufferSize: size, baseUri: "urn:consumer");
        }
        else
        {
            text = new ChunkText(xml, size);
            candidate = new ShippingCandidateXmlReader(text, allowDtd: true, bufferSize: size, baseUri: "urn:consumer");
        }
        var guarded = new DepthLimitedXmlReader(candidate, options);
        XmlProcessingException error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.ReadRoot(guarded, typeof(T), options));
        error.Message.ShouldStartWith("Unexpanded XML entity references cannot be consumed as complete values.",Shouldly.Case.Sensitive);
        var reference = candidate.UnresolvedReference.ShouldBeOfType<ShippingUnresolvedEntityReference>();
        reference.Name.ShouldBe("missing");
        reference.Context.ShouldBe(xml.Contains("<!ATTLIST", StringComparison.Ordinal) ? ShippingEntityReferenceContext.AttributeDefault : typeof(T) == typeof(ConsumerAttribute) || xml.Contains(" key=", StringComparison.Ordinal) || xml.Contains("='&missing;'", StringComparison.Ordinal) ? ShippingEntityReferenceContext.AttributeValue : ShippingEntityReferenceContext.Content);
        reference.Location.EntityId.ShouldBe(0);
        reference.HasParameterEntityReferences.ShouldBeTrue();
        reference.IsInParameterEntity.ShouldBeFalse();
        reference.IsInParameterEntityExpansion.ShouldBeFalse();
        reference.Location.BaseUri.ShouldBe("urn:consumer");
        error.LineNumber.ShouldBe(reference.Location.Line);
        error.LinePosition.ShouldBe(reference.Location.Column);
        (error.LineNumber > 0).ShouldBeTrue();
        guarded.ReadState.ShouldBe(CoreXmlReadState.Error);
        var charged = (candidate.Input.Budget.DocumentCharacters, candidate.Input.Budget.EntityCharacters);
        int reads = bytes ? ((ChunkInput)stream!).Calls : ((ChunkText)text!).Calls;
        guarded.Read().ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(guarded.ThrowIfFailed).ShouldBeSameAs(error);
        (bytes ? ((ChunkInput)stream!).Calls : ((ChunkText)text!).Calls).ShouldBe(reads);
        guarded.Close();
        guarded.ReadState.ShouldBe(CoreXmlReadState.Closed);
        ((candidate.Input.Budget.DocumentCharacters, candidate.Input.Budget.EntityCharacters)).ShouldBe(charged);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(guarded.ThrowIfFailed).ShouldBeSameAs(error);
        guarded.Read().ShouldBeFalse();
        (bytes ? ((ChunkInput)stream!).Calls : ((ChunkText)text!).Calls).ShouldBe(reads);
        candidate.Close();
        candidate.UnresolvedReference.ShouldBeNull();
        (bytes ? ((ChunkInput)stream!).Disposals : ((ChunkText)text!).Disposals).ShouldBe(0);
        if (bytes) stream!.Dispose(); else text!.Dispose();
    }

    private static void AssertGuardFailure<T>(string xml, XmlSerializerOptions options, XmlTypeInfo? info, int size = 1, bool bytes = false)
    {
        options.MakeReadOnly();
        TextReader? text = bytes ? null : new ChunkText(xml, size);
        Stream? stream = bytes ? new ChunkInput(Encoding.UTF8.GetBytes(xml), size) : null;
        using var candidate = bytes
            ? new ShippingCandidateXmlReader(stream!, allowDtd: true, bufferSize: size, baseUri: "urn:consumer")
            : new ShippingCandidateXmlReader(text!, allowDtd: true, bufferSize: size, baseUri: "urn:consumer");
        using var guarded = new DepthLimitedXmlReader(candidate, options);
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.ReadRoot(guarded, typeof(T), options, info));
        error.Message.ShouldStartWith("Unexpanded XML entity references cannot be consumed as complete values.",Shouldly.Case.Sensitive);
        var reference = candidate.UnresolvedReference.ShouldBeOfType<ShippingUnresolvedEntityReference>();
        reference.Name.ShouldBe("missing");
        reference.Context.ShouldBe(xml.Contains("<!ATTLIST", StringComparison.Ordinal) ? ShippingEntityReferenceContext.AttributeDefault : typeof(T) == typeof(ConsumerAttribute) || xml.Contains(" key=", StringComparison.Ordinal) || xml.Contains("='&missing;'", StringComparison.Ordinal) ? ShippingEntityReferenceContext.AttributeValue : ShippingEntityReferenceContext.Content);
        reference.Location.EntityId.ShouldBe(0);
        reference.IsInParameterEntity.ShouldBeFalse();
        reference.Location.BaseUri.ShouldBe("urn:consumer");
        error.LineNumber.ShouldBe(reference.Location.Line);
        error.LinePosition.ShouldBe(reference.Location.Column);
        reference.IsInParameterEntityExpansion.ShouldBeFalse();
        var charged = (candidate.Input.Budget.DocumentCharacters, candidate.Input.Budget.EntityCharacters);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(guarded.ThrowIfFailed).ShouldBeSameAs(error);
        int reads = bytes ? ((ChunkInput)stream!).Calls : ((ChunkText)text!).Calls;
        guarded.Read().ShouldBeFalse();
        (bytes ? ((ChunkInput)stream!).Calls : ((ChunkText)text!).Calls).ShouldBe(reads);
        guarded.Close();
        ((candidate.Input.Budget.DocumentCharacters, candidate.Input.Budget.EntityCharacters)).ShouldBe(charged);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(guarded.ThrowIfFailed).ShouldBeSameAs(error);
        guarded.Read().ShouldBeFalse();
        (bytes ? ((ChunkInput)stream!).Calls : ((ChunkText)text!).Calls).ShouldBe(reads);
        candidate.Close();
        candidate.UnresolvedReference.ShouldBeNull();
        (bytes ? ((ChunkInput)stream!).Disposals : ((ChunkText)text!).Disposals).ShouldBe(0);
        if (bytes) stream!.Dispose(); else text!.Dispose();
    }

    private static void EqualPublicAndGuarded<T>(string xml, int size, bool bytes, string expected)
    {
        XmlSerializerOptions options = new() { AllowDtd = xml.Contains("<!DOCTYPE", StringComparison.Ordinal) };
        object? result;
        if (bytes)
        {
            using var stream = new ChunkInput(Encoding.UTF8.GetBytes(xml), size);
            result = Serializer.Deserialize<T>(stream, options);
            stream.Disposals.ShouldBe(0);
        }
        else result = Serializer.Deserialize<T>(xml, options);
        string actual = Value(result);
        actual.ShouldBe(expected);
        using var input = new ChunkInput(Encoding.UTF8.GetBytes(xml), size);
        using var text = new ChunkText(xml, size);
        using var candidate = bytes
            ? new ShippingCandidateXmlReader(input, allowDtd: options.AllowDtd, bufferSize: size)
            : new ShippingCandidateXmlReader(text, allowDtd: options.AllowDtd, bufferSize: size);
        using var guarded = new DepthLimitedXmlReader(candidate, options);
        var bound = Serializer.ReadRoot(guarded, typeof(T), options);
        string candidateValue = Value(bound);
        candidateValue.ShouldBe(expected);
    }

    private static string Value(object? value) => value switch
    {
        ConsumerText model => model.Text ?? "",
        ConsumerAttribute model => (model.A ?? "") + "|" + (model.B ?? ""),
        int number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Dictionary<string, int> dictionary => string.Join(",", dictionary.Select(pair => pair.Key + "=" + pair.Value)),
        _ => value?.ToString() ?? ""
    };

    private sealed class SwallowingConsumerConverter(string mode) : XmlConverter<int>
    {
        internal int Calls { get; private set; }
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            Calls++;
            if (string.Equals(mode, "consume", StringComparison.Ordinal)) { try { while (reader.Read()) { } } catch (XmlProcessingException) { } }
            if (string.Equals(mode, "dispose", StringComparison.Ordinal)) reader.Dispose(); else reader.Close();
            return 7;
        }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }

    private sealed class ChunkText(string value, int size) : TextReader
    {
        private int _position;
        internal int Calls { get; private set; }
        internal int Disposals { get; private set; }
        public override int Read(char[] buffer, int index, int count) { Calls++; int n = Math.Min(Math.Min(count, size), value.Length - _position); value.CopyTo(_position, buffer, index, n); _position += n; return n; }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
    }

    private sealed class ChunkInput(byte[] value, int size) : MemoryStream(value)
    {
        internal int Calls { get; private set; }
        internal int Disposals { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { Calls++; return base.Read(buffer, offset, Math.Min(count, size)); }
        public override int Read(Span<byte> buffer) { Calls++; return base.Read(buffer[..Math.Min(buffer.Length, size)]); }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
    }
}

public sealed class ConsumerText { [XmlText] public string? Text { get; set; } }
public sealed class ConsumerAttribute { [XmlAttribute("a")] public string? A { get; set; } [XmlAttribute("b")] public string? B { get; set; } }
public sealed class ConsumerUnknownAttribute { }

[XmlSerializable(typeof(ConsumerText))]
[XmlSerializable(typeof(ConsumerAttribute))]
public partial class ConsumerGeneratedContext : XmlSerializerContext;
