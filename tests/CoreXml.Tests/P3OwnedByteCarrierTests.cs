using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Actual generated contracts against the current Core, not a lookalike capability surface.
public sealed class P3OwnedByteCarrierTests
{
    private const string Wire = "<owned><Number>-7</Number><Flag>true</Flag><Text>é&lt;&amp;😀&#xD;</Text><Missing xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></owned>";
    private static readonly string[] Order = ["Number", "Flag", "Text", "Missing"];
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void Six_owned_byte_forms_keep_literal_UTF8_order_and_single_getters(int profile)
    {
        XmlSerializerContext? context = profile switch
        {
            0 => new P3OwnedDefaultContext(),
            1 => new P3OwnedMetadataContext(),
            _ => null
        };
        var options = context?.Options ?? new XmlSerializerOptions();
        XmlTypeInfo info = profile == 2
            ? ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(P3OwnedPayload)).ShouldBeOfType<XmlTypeInfo>()
            : context!.GetTypeInfo(typeof(P3OwnedPayload)).ShouldBeOfType<XmlTypeInfo<P3OwnedPayload>>();
        if (profile == 0) info.SerializeHandler.ShouldNotBeNull();
        else info.SerializeHandler.ShouldBeNull();

        // Reflection returns base metadata, not typed metadata or a generated context.
        int[] routes = profile == 2 ? [0, 1, 3] : [0, 1, 2, 3, 4, 5];
        foreach (int route in routes)
        {
            var value = new P3OwnedPayload();
            byte[] bytes = Write(route, value, options, info, context);
            bytes.ShouldBe(Encoding.UTF8.GetBytes(Wire));
            NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(Order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            options.IsReadOnly.ShouldBeTrue();
            bytes[0] = 0; // Returned storage belongs to this call, not metadata or a shared buffer.
            var next = new P3OwnedPayload();
            Write(route, next, options, info, context).ShouldBe(Encoding.UTF8.GetBytes(Wire));
            NUnit.Framework.Assert.That(next.Calls, Is.EqualTo(Order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
    }

    [Test]
    public void Native_UTF8_control_is_distinct_from_the_generated_handler()
    {
        var context = new P3OwnedDefaultContext();
        context.P3OwnedPayload.SerializeHandler.ShouldNotBeNull();
        var options = P3PublicWriterProfileTests.NativeOptions();
        var value = new P3OwnedPayload();
        S.SerializeToUtf8Bytes(value, options, context.P3OwnedPayload).ShouldBe(Encoding.UTF8.GetBytes(Wire));
        NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(Order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        options.IsReadOnly.ShouldBeTrue();

        // Historical name retained: registration now selects owned metadata fallback,
        // but must still exclude the actual generated direct handler, even when unrelated.
        int handlers = 0;
        var generated = context.P3OwnedPayload;
        var observed = new XmlTypeInfo<P3OwnedPayload>(generated.RootName.Name, () => new(),
            generated.Properties, generated.RootName.Namespace, (writer, payload) =>
            {
                handlers++;
                generated.SerializeHandler!(writer, payload);
            });
        var direct = new P3OwnedPayload();
        S.SerializeToUtf8Bytes(direct, new XmlSerializerOptions(), observed).ShouldBe(Encoding.UTF8.GetBytes(Wire));
        NUnit.Framework.Assert.That(direct.Calls, Is.EqualTo(Order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        handlers.ShouldBe(1);
        var fallback = new P3OwnedPayload();
        S.SerializeToUtf8Bytes(fallback, options, observed).ShouldBe(Encoding.UTF8.GetBytes(Wire));
        NUnit.Framework.Assert.That(fallback.Calls, Is.EqualTo(Order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        handlers.ShouldBe(1);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Ordinary_getter_failure_remains_primary_without_retry(bool metadataOnly)
    {
        XmlSerializerContext context = metadataOnly ? new P3OwnedMetadataContext() : new P3OwnedDefaultContext();
        var info = (XmlTypeInfo<P3OwnedPayload>)context.GetTypeInfo(typeof(P3OwnedPayload))!;
        for (int route = 0; route < 6; route++)
        {
            var primary = new InvalidOperationException("ordinary getter failure");
            var value = new P3OwnedPayload { Failure = primary };
            TestRecord.Exception(() => Write(route, value, context.Options, info, context)).ShouldBeSameAs(primary);
            NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(new[] { "Number", "Flag", "Text" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            context.Options.IsReadOnly.ShouldBeTrue();
        }
    }
    [TestCase(Xml10Edition.Fourth)]
    [TestCase(Xml10Edition.Fifth)]
    public void Generated_attributes_keep_literal_bytes_and_attribute_first_getter_order(Xml10Edition edition)
    {
        const string wire = "<mixed enabled=\"true\" count=\"-7\" label=\"é&lt;&amp;&quot;&#xD;&#xA;&#x9;\"><Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></mixed>";
        string[] order = ["Enabled", "Count", "Label", "Missing", "Value"];
        var generated = new P4AttributeDefaultContext().P4MixedAttributes;
        var metadata = new P4AttributeMetadataContext().P4MixedAttributes;
        generated.SerializeHandler.ShouldNotBeNull();
        metadata.SerializeHandler.ShouldBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4MixedAttributes>(generated.RootName.Name, () => new(), generated.Properties,
            generated.RootName.Namespace, (writer, value) =>
            {
                handlers++;
                generated.SerializeHandler!(writer, value);
            });
        foreach (var info in new[] { observed, metadata })
        {
            var value = new P4MixedAttributes();
            var options = new XmlSerializerOptions { XmlEdition = edition };
            S.SerializeToUtf8Bytes(value, options, info).ShouldBe(Encoding.UTF8.GetBytes(wire));
            NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        var fallback = new P4MixedAttributes();
        var fallbackOptions = P3PublicWriterProfileTests.NativeOptions(new XmlSerializerOptions { XmlEdition = edition });
        S.SerializeToUtf8Bytes(fallback, fallbackOptions, observed).ShouldBe(Encoding.UTF8.GetBytes(wire));
        NUnit.Framework.Assert.That(fallback.Calls, Is.EqualTo(order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        handlers.ShouldBe(1);
        var context = new P4AttributeDefaultContext(new XmlSerializerOptions { XmlEdition = edition });
        var contextual = new P4MixedAttributes();
        S.SerializeToUtf8Bytes(contextual, context).ShouldBe(Encoding.UTF8.GetBytes(wire));
        NUnit.Framework.Assert.That(contextual.Calls, Is.EqualTo(order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var reflected = new P4MixedAttributes();
        S.SerializeToUtf8Bytes(reflected, new XmlSerializerOptions { XmlEdition = edition }).ShouldBe(Encoding.UTF8.GetBytes(wire));
        NUnit.Framework.Assert.That(reflected.Calls, Is.EqualTo(order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [TestCase(Xml10Edition.Fourth,false)] [TestCase(Xml10Edition.Fourth,true)]
    [TestCase(Xml10Edition.Fifth,false)] [TestCase(Xml10Edition.Fifth,true)]
    public void Generated_wide_numerics_preserve_scale_nil_omission_and_getter_order(Xml10Edition edition, bool nil)
    {
        const string nilTag = " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />";
        string wire = "<wide id=\"9223372036854775807\" rate=\"1.2300\"><Number>-9223372036854775808</Number><Amount>-79228162514264337593543950335</Amount>" +
            (nil ? "<OptionalLong" + nilTag + "<OptionalDecimal" + nilTag :
                "<OptionalLong>0</OptionalLong><OptionalDecimal>0.000</OptionalDecimal><OmitLong>-7</OmitLong><OmitDecimal>2.500</OmitDecimal>") + "</wide>";
        var generated = new P4WideDefaultContext().P4WideNumericPayload;
        var metadata = new P4WideMetadataContext().P4WideNumericPayload;
        generated.SerializeHandler.ShouldNotBeNull(); metadata.SerializeHandler.ShouldBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4WideNumericPayload>(generated.RootName.Name, () => new(), generated.Properties, "", (writer, value) =>
        { handlers++; generated.SerializeHandler!(writer, value); });
        string[] order = ["Id", "Rate", "Number", "Amount", "OptionalLong", "OptionalDecimal", "OmitLong", "OmitDecimal"];
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var culture = (System.Globalization.CultureInfo)new System.Globalization.CultureInfo("fr-FR").Clone();
            culture.NumberFormat.NegativeSign = "~";
            System.Globalization.CultureInfo.CurrentCulture = culture;
            foreach (var (info, respect) in new[] { (observed, false), (metadata, false), (observed, true) })
            {
                var value = NewValue();
                S.SerializeToUtf8Bytes(value, new XmlSerializerOptions { XmlEdition = edition, RespectNullableAnnotations = respect }, info).ShouldBe(Encoding.UTF8.GetBytes(wire));
                NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            var reflected = NewValue();
            S.SerializeToUtf8Bytes(reflected, new XmlSerializerOptions { XmlEdition = edition }).ShouldBe(Encoding.UTF8.GetBytes(wire));
            NUnit.Framework.Assert.That(reflected.Calls, Is.EqualTo(order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); handlers.ShouldBe(1);
            var failed = NewValue(); failed.Failure = new InvalidOperationException("numeric getter");
            TestRecord.Exception(() => S.SerializeToUtf8Bytes(failed, new XmlSerializerOptions { XmlEdition = edition }, observed)).ShouldBeSameAs(failed.Failure);
            NUnit.Framework.Assert.That(failed.Calls, Is.EqualTo(order[..4]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); handlers.ShouldBe(2);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
        P4WideNumericPayload NewValue() => new() { OptionalLong = nil ? null : 0, OptionalDecimal = nil ? null : 0.000m,
            OmitLong = nil ? null : -7, OmitDecimal = nil ? null : 2.500m };
    }

    [Test]
    public void Each_wide_nullable_type_independently_admits_nil_and_respects_actual_annotation_options()
    {
        const string nil = " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />";
        var context = new P4WideDefaultContext();
        Check(context.P4WideNullableLong, new P4WideNullableLong(), "<WideLong><Value" + nil + "</WideLong>");
        Check(context.P4WideNullableDecimal, new P4WideNullableDecimal(), "<WideDecimal><Value" + nil + "</WideDecimal>");
        static void Check<T>(XmlTypeInfo<T> generated, T value, string wire) where T : class, new()
        {
            generated.SerializeHandler.ShouldNotBeNull();
            int handlers = 0;
            var observed = new XmlTypeInfo<T>(generated.RootName.Name, () => new T(), generated.Properties, "", (writer, item) =>
            { handlers++; generated.SerializeHandler!(writer, item); });
            Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, new XmlSerializerOptions(), observed)).ShouldBe(wire);
            Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, new XmlSerializerOptions { RespectNullableAnnotations = true }, observed)).ShouldBe(wire);
            handlers.ShouldBe(1);
        }
    }

    [Test]
    public void Generated_wide_numeric_indentation_and_excluded_profiles_use_actual_metadata()
    {
        var generated = new P4WideDefaultContext().P4WideIndentPayload;
        generated.SerializeHandler.ShouldNotBeNull();
        (new P4WideDefaultContext().P4WideNamespacedPayload.SerializeHandler).ShouldBeNull();
        (new P4WideDefaultContext().P4WideTextPayload.SerializeHandler).ShouldBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4WideIndentPayload>(generated.RootName.Name, () => new(), generated.Properties, "", (writer, value) =>
        { handlers++; generated.SerializeHandler!(writer, value); });
        var options = new XmlSerializerOptions { WriteIndented = true, NewLine = "\n", IndentSize = 3 };
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(new P4WideIndentPayload(), options, observed)).ShouldBe("<wide-indent>\n   <Number>9223372036854775807</Number>\n   <Amount>1.2300</Amount>\n</wide-indent>");
        handlers.ShouldBe(1);
    }
    [TestCase(Xml10Edition.Fourth)] [TestCase(Xml10Edition.Fifth)]
    public void Generated_integral_widths_preserve_invariant_extremes_and_getter_order(Xml10Edition edition)
    {
        const string start = "<widths code=\"4294967295\" id=\"18446744073709551615\">";
        const string wire = start + "<SignedByte>-128</SignedByte><Byte>255</Byte><Short>-32768</Short><UnsignedShort>65535</UnsignedShort></widths>";
        const string indented = start + "\n   <SignedByte>-128</SignedByte>\n   <Byte>255</Byte>\n   <Short>-32768</Short>\n   <UnsignedShort>65535</UnsignedShort>\n</widths>";
        var generated = new P4IntegralDefaultContext().P4IntegralWidthPayload;
        var metadata = new P4IntegralMetadataContext().P4IntegralWidthPayload;
        generated.SerializeHandler.ShouldNotBeNull(); metadata.SerializeHandler.ShouldBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4IntegralWidthPayload>(generated.RootName.Name, () => new(), generated.Properties, "", (writer, value) =>
        { handlers++; generated.SerializeHandler!(writer, value); });
        string[] order = ["Code", "Id", "SignedByte", "Byte", "Short", "UnsignedShort"];
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var culture = (System.Globalization.CultureInfo)new System.Globalization.CultureInfo("fr-FR").Clone();
            culture.NumberFormat.NegativeSign = "minus";
            System.Globalization.CultureInfo.CurrentCulture = culture;
            foreach (var info in new[] { observed, metadata })
            {
                var value = new P4IntegralWidthPayload();
                Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, new XmlSerializerOptions { XmlEdition = edition }, info)).ShouldBe(wire);
                NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            var reflected = new P4IntegralWidthPayload();
            Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(reflected, new XmlSerializerOptions { XmlEdition = edition })).ShouldBe(wire);
            NUnit.Framework.Assert.That(reflected.Calls, Is.EqualTo(order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            var pretty = new P4IntegralWidthPayload();
            Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(pretty, new XmlSerializerOptions { XmlEdition = edition, WriteIndented = true, NewLine = "\n", IndentSize = 3 }, observed)).ShouldBe(indented);
            NUnit.Framework.Assert.That(pretty.Calls, Is.EqualTo(order).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); handlers.ShouldBe(1);
            var failed = new P4IntegralWidthPayload { Failure = new InvalidOperationException("integral getter") };
            TestRecord.Exception(() => S.SerializeToUtf8Bytes(failed, new XmlSerializerOptions { XmlEdition = edition }, observed)).ShouldBeSameAs(failed.Failure);
            NUnit.Framework.Assert.That(failed.Calls, Is.EqualTo(order[..4]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); handlers.ShouldBe(2);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Test]
    public void Integral_width_unsupported_profiles_keep_metadata()
    {
        var context = new P4IntegralDefaultContext();
        Reject(context.P4IntegralNullablePayload);
        Reject(context.P4IntegralNamespacedPayload);
        Reject(context.P4IntegralTextPayload);
        static void Reject<T>(XmlTypeInfo<T> info) where T : class, new()
        {
            info.SerializeHandler.ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo<T>(info.RootName.Name, () => new(), info.Properties,
                info.RootName.Namespace, (writer, value) => { }));
        }
    }
    [TestCase(Xml10Edition.Fourth,-7,false)] [TestCase(Xml10Edition.Fourth,null,null)]
    [TestCase(Xml10Edition.Fifth,-7,null)] [TestCase(Xml10Edition.Fifth,null,true)]
    public void Generated_nullable_elements_keep_values_nil_spelling_and_getter_order(Xml10Edition edition, int? number, bool? flag)
    {
        const string nilAttribute = " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />";
        string numberXml = number is null ? "<Number" + nilAttribute : "<Number>-7</Number>";
        string flagXml = flag is null ? "<Flag" + nilAttribute : flag.Value ? "<Flag>true</Flag>" : "<Flag>false</Flag>";
        string wire = "<optional count=\"3\">" + numberXml + flagXml + "</optional>";
        var generated = new P4NullableDefaultContext().P4NullableElements;
        var metadata = new P4NullableMetadataContext().P4NullableElements;
        generated.SerializeHandler.ShouldNotBeNull();
        metadata.SerializeHandler.ShouldBeNull();
        (new P4NullableDefaultContext().P4NullableAttributes.SerializeHandler).ShouldNotBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4NullableElements>(generated.RootName.Name, () => new(), generated.Properties, "", (writer, value) =>
        {
            handlers++;
            generated.SerializeHandler!(writer, value);
        });
        foreach (var (info, respect) in new[] { (observed, false), (metadata, false), (observed, true) })
        {
            var value = new P4NullableElements { Number = number, Flag = flag };
            var options = new XmlSerializerOptions { XmlEdition = edition, RespectNullableAnnotations = respect };
            S.SerializeToUtf8Bytes(value, options, info).ShouldBe(Encoding.UTF8.GetBytes(wire));
            NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(new[] { "Count", "Number", "Flag" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        var omitted = new P4NullableElements();
        S.SerializeToUtf8Bytes(omitted,
            new XmlSerializerOptions { XmlEdition = edition, IgnoreNullValues = true }, observed).ShouldBe(Encoding.UTF8.GetBytes("<optional count=\"3\" />"));
        NUnit.Framework.Assert.That(omitted.Calls, Is.EqualTo(new[] { "Count", "Number", "Flag" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        handlers.ShouldBe(1);
        var contextual = new P4NullableElements { Number = number, Flag = flag };
        S.SerializeToUtf8Bytes(contextual,
            new P4NullableDefaultContext(new XmlSerializerOptions { XmlEdition = edition })).ShouldBe(Encoding.UTF8.GetBytes(wire));
        NUnit.Framework.Assert.That(contextual.Calls, Is.EqualTo(new[] { "Count", "Number", "Flag" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [TestCase(Xml10Edition.Fourth,-7,false)] [TestCase(Xml10Edition.Fourth,null,null)]
    [TestCase(Xml10Edition.Fifth,-7,null)] [TestCase(Xml10Edition.Fifth,null,true)]
    public void Generated_nullable_attributes_omit_nulls_and_preserve_getter_order(Xml10Edition edition, int? count, bool? flag)
    {
        var generated = new P4NullableDefaultContext().P4NullableAttributes;
        var metadata = new P4NullableMetadataContext().P4NullableAttributes;
        generated.SerializeHandler.ShouldNotBeNull();
        metadata.SerializeHandler.ShouldBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4NullableAttributes>(generated.RootName.Name, () => new(), generated.Properties, "", (writer, value) =>
        { handlers++; generated.SerializeHandler!(writer, value); });
        var wire = "<P4NullableAttributes" + (count is null ? "" : " count=\"-7\"") +
            (flag is null ? "" : flag.Value ? " flag=\"true\"" : " flag=\"false\"") + " />";
        foreach (var (info, respect, indent) in new[] { (observed, false, false), (metadata, false, false), (observed, true, false), (observed, false, true) })
        {
            var value = new P4NullableAttributes { Count = count, Flag = flag };
            var options = new XmlSerializerOptions { XmlEdition = edition, RespectNullableAnnotations = respect, WriteIndented = indent };
            S.SerializeToUtf8Bytes(value, options, info).ShouldBe(Encoding.UTF8.GetBytes(wire));
            NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(new[] { "Count", "Flag" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        handlers.ShouldBe(1);
        var contextual = new P4NullableAttributes { Count = count, Flag = flag };
        S.SerializeToUtf8Bytes(contextual,
            new P4NullableDefaultContext(new XmlSerializerOptions { XmlEdition = edition })).ShouldBe(Encoding.UTF8.GetBytes(wire));
        NUnit.Framework.Assert.That(contextual.Calls, Is.EqualTo(new[] { "Count", "Flag" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Nullable_attribute_and_element_getters_are_ordered_and_invariant()
    {
        var prior = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var culture = (System.Globalization.CultureInfo)new System.Globalization.CultureInfo("fr-FR").Clone();
            culture.NumberFormat.NegativeSign = "minus";
            System.Globalization.CultureInfo.CurrentCulture = culture;
            var direct = new P4NullableDefaultContext().P4NullableAttributeWithElement;
            var metadata = new P4NullableMetadataContext().P4NullableAttributeWithElement;
            direct.SerializeHandler.ShouldNotBeNull();
            foreach (var info in new[] { direct, metadata })
            {
                var item = new P4NullableAttributeWithElement();
                Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(item, new XmlSerializerOptions(), info)).ShouldBe("<P4NullableAttributeWithElement count=\"-7\"><Value>17</Value></P4NullableAttributeWithElement>");
                NUnit.Framework.Assert.That(item.Calls, Is.EqualTo(new[] { "Count", "Value" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = prior; }
    }

    [Test]
    public void Direct_nullable_attribute_admission_retains_required_metadata_authority()
    {
        var info = new P4NullableDefaultContext().P4RequiredNullableAttribute;
        info.SerializeHandler.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo<P4RequiredNullableAttribute>(info.RootName.Name,
            () => new(), info.Properties, "", (writer, value) => { }));
        Encoding.UTF8.GetString(
            S.SerializeToUtf8Bytes(new P4RequiredNullableAttribute { Count = 3 }, new XmlSerializerOptions(), info)).ShouldBe("<P4RequiredNullableAttribute count=\"3\" />");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(new P4RequiredNullableAttribute(), new XmlSerializerOptions(), info));
    }
    [TestCase(Xml10Edition.Fourth,"Ω & <😀\r")] [TestCase(Xml10Edition.Fourth,null)]
    [TestCase(Xml10Edition.Fifth,"")] [TestCase(Xml10Edition.Fifth,null)]
    public void Generated_string_text_matches_metadata_bytes_null_error_and_getter_order(Xml10Edition edition, string? text)
    {
        var generated = new P4TextDefaultContext().P4TextPayload;
        var metadata = new P4TextMetadataContext().P4TextPayload;
        generated.SerializeHandler.ShouldNotBeNull();
        metadata.SerializeHandler.ShouldBeNull();
        (new P4TextDefaultContext().P4TextWithStringAttribute.SerializeHandler).ShouldBeNull();
        (new P4TextDefaultContext().P4TextWithNullableAttribute.SerializeHandler).ShouldBeNull();
        (new P4TextDefaultContext().P4NumericTextPayload.SerializeHandler).ShouldBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4TextPayload>(generated.RootName.Name, () => new(), generated.Properties, "", (writer, value) =>
        {
            handlers++;
            generated.SerializeHandler!(writer, value);
        });
        foreach (var (info, respect) in new[] { (observed, false), (metadata, false), (observed, true) })
        {
            var options = new XmlSerializerOptions { XmlEdition = edition, RespectNullableAnnotations = respect };
            var model = new P4TextPayload { Value = text };
            if (text is null)
            {
                var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(model, options, info));
                error.Message.ShouldBe("Null text 'Value' has no unambiguous XML representation; use an element member.");
                error.LineNumber.ShouldBe(0);
                error.LinePosition.ShouldBe(0);
            }
            else
            {
                string content = text.Length == 0 ? "" : "Ω &amp; &lt;😀&#xD;";
                S.SerializeToUtf8Bytes(model, options, info).ShouldBe(Encoding.UTF8.GetBytes("<message enabled=\"true\" count=\"-7\">" + content + "</message>"));
            }
            NUnit.Framework.Assert.That(model.Calls, Is.EqualTo(new[] { "Enabled", "Count", "Value" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            var failure = new InvalidOperationException("ordinary text getter failure");
            var failed = new P4TextPayload { Failure = failure };
            TestRecord.Exception(() => S.SerializeToUtf8Bytes(failed, options, info)).ShouldBeSameAs(failure);
            NUnit.Framework.Assert.That(failed.Calls, Is.EqualTo(new[] { "Enabled", "Count", "Value" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        handlers.ShouldBe(2);
    }

    [Test]
    public void Nonnullable_text_annotation_failure_falls_back_before_getter_effects()
    {
        var generated = new P4TextDefaultContext().P4NonNullableTextPayload;
        generated.SerializeHandler.ShouldNotBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4NonNullableTextPayload>(generated.RootName.Name, () => new(), generated.Properties, "", (writer, value) =>
        {
            handlers++;
            generated.SerializeHandler!(writer, value);
        });
        var value = new P4NonNullableTextPayload();
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(value,
            new XmlSerializerOptions { RespectNullableAnnotations = true }, observed));
        error.Message.ShouldBe("Member 'Value' does not allow a null getter result.");
        value.Calls.ShouldBe(1);
        handlers.ShouldBe(0);
        error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(value, new XmlSerializerOptions(), observed));
        error.Message.ShouldBe("Null text 'Value' has no unambiguous XML representation; use an element member.");
        value.Calls.ShouldBe(2);
        handlers.ShouldBe(1);
    }
    [TestCase(Xml10Edition.Fourth)] [TestCase(Xml10Edition.Fifth)]
    public void Generated_default_namespace_siblings_inherit_switch_reset_and_nil_in_order(Xml10Edition edition)
    {
        const string nil = " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";
        const string wire = "<r a=\"7\" xmlns=\"urn:r&amp;x\"><Same>1</Same><Other xmlns=\"urn:o&amp;x\">true</Other><Reset" + nil + " xmlns=\"\" /><NilOther" + nil + " xmlns=\"urn:nil\" /><Content>a&lt;&amp;</Content><Again /></r>";
        var generated = new P4NamespaceDefaultContext().P4NamespacePayload;
        var metadata = new P4NamespaceMetadataContext().P4NamespacePayload;
        generated.SerializeHandler.ShouldNotBeNull();
        metadata.SerializeHandler.ShouldBeNull();
        (new P4NamespaceDefaultContext().P4QualifiedAttributePayload.SerializeHandler).ShouldBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4NamespacePayload>(generated.RootName.Name, () => new(), generated.Properties,
            generated.RootName.Namespace, (writer, value) => { handlers++; generated.SerializeHandler!(writer, value); });
        foreach (var (info, respect) in new[] { (observed, false), (metadata, false), (observed, true) })
        {
            var options = new XmlSerializerOptions { XmlEdition = edition, RespectNullableAnnotations = respect };
            var value = new P4NamespacePayload { OperationOptions = options };
            S.SerializeToUtf8Bytes(value, options, info).ShouldBe(Encoding.UTF8.GetBytes(wire));
            NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(new[] { "Count", "Same", "Other", "Reset", "NilOther", "Content", "Again" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            var failure = new InvalidOperationException("ordinary namespace getter failure");
            var failed = new P4NamespacePayload { Failure = failure, OperationOptions = options };
            TestRecord.Exception(() => S.SerializeToUtf8Bytes(failed, options, info)).ShouldBeSameAs(failure);
            NUnit.Framework.Assert.That(failed.Calls, Is.EqualTo(new[] { "Count", "Same", "Other" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        handlers.ShouldBe(2);
        var context = new P4NamespaceDefaultContext(new XmlSerializerOptions { XmlEdition = edition });
        var numericInfo = context.P4NumericNamespacePayload;
        numericInfo.SerializeHandler.ShouldNotBeNull();
        int numericHandlers = 0;
        var observedNumeric = new XmlTypeInfo<P4NumericNamespacePayload>(numericInfo.RootName.Name, () => new(), numericInfo.Properties,
            numericInfo.RootName.Namespace, (writer, value) => { numericHandlers++; numericInfo.SerializeHandler!(writer, value); });
        var numeric = new P4NumericNamespacePayload { Value = 3, Flag = false };
        S.SerializeToUtf8Bytes(numeric, context.Options, observedNumeric).ShouldBe(Encoding.UTF8.GetBytes("<r a=\"1\" b=\"2\" c=\"3\" d=\"4\" xmlns=\"urn:r\"><v>3</v><n xmlns=\"\">false</n></r>"));
        numericHandlers.ShouldBe(1);
        var reflectionOptions = new XmlSerializerOptions { XmlEdition = edition };
        var reflected = new P4NamespacePayload { OperationOptions = reflectionOptions };
        S.SerializeToUtf8Bytes(reflected, reflectionOptions).ShouldBe(Encoding.UTF8.GetBytes(wire));
        NUnit.Framework.Assert.That(reflected.Calls, Is.EqualTo(new[] { "Count", "Same", "Other", "Reset", "NilOther", "Content", "Again" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Namespace_handler_respects_nonnullable_runtime_null_annotation_before_effects()
    {
        var generated = new P4NamespaceDefaultContext().P4NamespaceNonNullablePayload;
        generated.SerializeHandler.ShouldNotBeNull();
        int handlers = 0;
        var info = new XmlTypeInfo<P4NamespaceNonNullablePayload>(generated.RootName.Name, () => new(), generated.Properties,
            generated.RootName.Namespace, (writer, value) => { handlers++; generated.SerializeHandler!(writer, value); });
        var value = new P4NamespaceNonNullablePayload();
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(value, new XmlSerializerOptions { RespectNullableAnnotations = true }, info));
        error.Message.ShouldBe("Member 'Value' does not allow a null getter result.");
        value.Calls.ShouldBe(1);
        handlers.ShouldBe(0);
        S.SerializeToUtf8Bytes(value, new XmlSerializerOptions(), info).ShouldBe(Encoding.UTF8.GetBytes("<r xmlns=\"urn:r\"><Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></r>"));
        value.Calls.ShouldBe(2);
        handlers.ShouldBe(1);
    }
    [TestCase(Xml10Edition.Fourth,'\t',1,"\r\n")]
    [TestCase(Xml10Edition.Fifth,' ',2,"\n")]
    [TestCase(Xml10Edition.Fourth,' ',0,"\r\n")]
    [TestCase(Xml10Edition.Fifth,'\t',127,"\n")]
    public void Generated_flat_numeric_indent_uses_actual_options_and_once_getters(Xml10Edition edition, char character, int size, string newline)
    {
        string indent = new(character, size);
        byte[] expected = Encoding.UTF8.GetBytes("<r>" + newline + indent + "<A>1</A>" + newline + indent + "<B>true</B>" + newline + "</r>");
        var generated = new P4IndentDefaultContext().P4IndentPayload;
        var metadata = new P4IndentMetadataContext().P4IndentPayload;
        generated.SerializeHandler.ShouldNotBeNull();
        metadata.SerializeHandler.ShouldBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4IndentPayload>(generated.RootName.Name, () => new(), generated.Properties,
            generated.RootName.Namespace, (writer, value) => { handlers++; generated.SerializeHandler!(writer, value); });
        XmlSerializerOptions Options() => new() { XmlEdition = edition, WriteIndented = true, IndentCharacter = character, IndentSize = size, NewLine = newline };
        string[] calls = ["A", "B"];
        foreach (var info in new[] { observed, metadata })
        {
            var options = Options();
            var value = new P4IndentPayload { OperationOptions = options };
            S.SerializeToUtf8Bytes(value, options, info).ShouldBe(expected);
            NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(calls).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        handlers.ShouldBe(1);
        var context = new P4IndentDefaultContext(Options());
        S.SerializeToUtf8Bytes(new P4IndentPayload { OperationOptions = context.Options }, context).ShouldBe(expected);
        var fallbackOptions = P3PublicWriterProfileTests.NativeOptions(Options());
        var fallback = new P4IndentPayload { OperationOptions = fallbackOptions };
        S.SerializeToUtf8Bytes(fallback, fallbackOptions, observed).ShouldBe(expected);
        NUnit.Framework.Assert.That(fallback.Calls, Is.EqualTo(calls).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        handlers.ShouldBe(1);
        var failure = new InvalidOperationException("ordinary indent getter failure");
        var failed = new P4IndentPayload { Failure = failure };
        TestRecord.Exception(() => S.SerializeToUtf8Bytes(failed, Options(), observed)).ShouldBeSameAs(failure);
        NUnit.Framework.Assert.That(failed.Calls, Is.EqualTo(calls).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        handlers.ShouldBe(2);
        var compact = new P4IndentPayload();
        S.SerializeToUtf8Bytes(compact, new XmlSerializerOptions(), observed).ShouldBe(Encoding.UTF8.GetBytes("<r><A>1</A><B>true</B></r>"));
        NUnit.Framework.Assert.That(compact.Calls, Is.EqualTo(calls).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        handlers.ShouldBe(3);
    }

    [Test]
    public void Indented_custom_resolver_keeps_ordinary_metadata_and_effect_order()
    {
        var generated = new P4IndentDefaultContext().P4IndentPayload;
        generated.SerializeHandler.ShouldNotBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4IndentPayload>(generated.RootName.Name, () => new(), generated.Properties,
            generated.RootName.Namespace, (writer, value) => { handlers++; generated.SerializeHandler!(writer, value); });
        var value = new P4IndentPayload();
        var options = new XmlSerializerOptions { WriteIndented = true, NewLine = "\n", TypeInfoResolver = new IndentResolver(type =>
        {
            type.ShouldBe(typeof(P4IndentPayload));
            value.Calls.Add("resolve");
            return observed;
        }) };
        value.OperationOptions = options;
        S.SerializeToUtf8Bytes(value, options).ShouldBe(Encoding.UTF8.GetBytes("<r>\n  <A>1</A>\n  <B>true</B>\n</r>"));
        NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(new[] { "resolve", "A", "B" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        handlers.ShouldBe(0);
    }

    private sealed class IndentResolver(Func<Type, XmlTypeInfo?> query) : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => query(type); }

    [Test]
    public void Indented_excluded_direct_shapes_keep_ordinary_metadata_spelling()
    {
        void Check<T>(XmlTypeInfo<T> generated, T value, string wire) where T : class
        {
            generated.SerializeHandler.ShouldNotBeNull();
            int handlers = 0;
            var observed = new XmlTypeInfo<T>(generated.RootName.Name, () => throw new InvalidOperationException(), generated.Properties,
                generated.RootName.Namespace, (writer, payload) => { handlers++; generated.SerializeHandler!(writer, payload); });
            S.SerializeToUtf8Bytes(value, new XmlSerializerOptions { WriteIndented = true, NewLine = "\n" }, observed).ShouldBe(Encoding.UTF8.GetBytes(wire));
            handlers.ShouldBe(0);
        }
        Check(new P4AttributeDefaultContext().P4NumericAttributes, new P4NumericAttributes { Count = -7, Enabled = true }, "<numbers Count=\"-7\" Enabled=\"true\" />");
        Check(new P4TextDefaultContext().P4TextPayload, new P4TextPayload { Value = "a&<" }, "<message enabled=\"true\" count=\"-7\">a&amp;&lt;</message>");
        Check(new P4NullableDefaultContext().P4NullableElements, new P4NullableElements { Number = null, Flag = true },
            "<optional count=\"3\">\n  <Number xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />\n  <Flag>true</Flag>\n</optional>");
        Check(new P4NamespaceDefaultContext().P4NumericNamespacePayload, new P4NumericNamespacePayload { Value = 3, Flag = false },
            "<r a=\"1\" b=\"2\" c=\"3\" d=\"4\" xmlns=\"urn:r\">\n  <v>3</v>\n  <n xmlns=\"\">false</n>\n</r>");
    }
    [TestCase(Xml10Edition.Fourth,null,null,null,"<omit />")]
    [TestCase(Xml10Edition.Fifth,"",0,false,"<omit><Name /><Count>0</Count><Enabled>false</Enabled></omit>")]
    [TestCase(Xml10Edition.Fourth,"a&<",null,true,"<omit><Name>a&amp;&lt;</Name><Enabled>true</Enabled></omit>")]
    [TestCase(Xml10Edition.Fifth,null,-7,null,"<omit><Count>-7</Count></omit>")]
    public void Generated_optional_null_omission_keeps_literal_bytes_and_once_getters(Xml10Edition edition, string? name, int? count, bool? enabled, string wire)
    {
        var generated = new P4OmissionDefaultContext().P4NullOmissionPayload;
        var metadata = new P4OmissionMetadataContext().P4NullOmissionPayload;
        generated.SerializeHandler.ShouldNotBeNull(); metadata.SerializeHandler.ShouldBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4NullOmissionPayload>(generated.RootName.Name, () => new(), generated.Properties,
            generated.RootName.Namespace, (writer, value) => { handlers++; generated.SerializeHandler!(writer, value); });
        foreach (var (info, respect, global) in new[] { (observed, false, XmlIgnoreCondition.Never), (metadata, false, XmlIgnoreCondition.Never),
            (observed, true, XmlIgnoreCondition.Never), (observed, false, XmlIgnoreCondition.WhenWritingNull) })
        {
            var options = new XmlSerializerOptions { XmlEdition = edition, RespectNullableAnnotations = respect, DefaultIgnoreCondition = global };
            var value = new P4NullOmissionPayload { Name = name, Count = count, Enabled = enabled, OperationOptions = options };
            S.SerializeToUtf8Bytes(value, options, info).ShouldBe(Encoding.UTF8.GetBytes(wire));
            NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(new[] { "Name", "Count", "Enabled" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        handlers.ShouldBe(1);
        var context = new P4OmissionDefaultContext(new XmlSerializerOptions { XmlEdition = edition });
        S.SerializeToUtf8Bytes(new P4NullOmissionPayload { Name = name, Count = count, Enabled = enabled }, context).ShouldBe(Encoding.UTF8.GetBytes(wire));
        var failure = new InvalidOperationException("ordinary omission getter failure");
        var failed = new P4NullOmissionPayload { Name = name, Failure = failure };
        TestRecord.Exception(() => S.SerializeToUtf8Bytes(failed, new XmlSerializerOptions { XmlEdition = edition }, observed)).ShouldBeSameAs(failure);
        NUnit.Framework.Assert.That(failed.Calls, Is.EqualTo(new[] { "Name", "Count" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); handlers.ShouldBe(2);
    }

    [Test]
    public void Generated_null_omission_keeps_attributes_first_and_excluded_metadata()
    {
        var context = new P4OmissionDefaultContext();
        var generated = context.P4OmissionAttributes;
        generated.SerializeHandler.ShouldNotBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4OmissionAttributes>(generated.RootName.Name, () => new(), generated.Properties,
            generated.RootName.Namespace, (writer, value) => { handlers++; generated.SerializeHandler!(writer, value); });
        foreach (var (name, wire) in new (string?, string)[] { (null, "<attr id=\"7\" />"), ("", "<attr id=\"7\"><Name /></attr>") })
        {
            var value = new P4OmissionAttributes { Name = name };
            S.SerializeToUtf8Bytes(value, new XmlSerializerOptions(), observed).ShouldBe(Encoding.UTF8.GetBytes(wire));
            NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(new[] { "Id", "Name" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            var reflected = new P4OmissionAttributes { Name = name };
            S.SerializeToUtf8Bytes(reflected).ShouldBe(Encoding.UTF8.GetBytes(wire));
            NUnit.Framework.Assert.That(reflected.Calls, Is.EqualTo(new[] { "Id", "Name" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        handlers.ShouldBe(2);
        context.P4RequiredOmission.SerializeHandler.ShouldBeNull();
        context.P4AttributeOmission.SerializeHandler.ShouldBeNull();
        S.SerializeToUtf8Bytes(new P4RequiredOmission { Value = "present" }, context).ShouldBe(Encoding.UTF8.GetBytes("<required><Value>present</Value></required>"));
        S.SerializeToUtf8Bytes(new P4AttributeOmission(), context).ShouldBe(Encoding.UTF8.GetBytes("<attribute />"));
        context.P4NamespacedOmission.SerializeHandler.ShouldBeNull();
        S.SerializeToUtf8Bytes(new P4NamespacedOmission(), context).ShouldBe(Encoding.UTF8.GetBytes("<namespaced xmlns=\"urn:r\" />"));
        Reject(context.P4RequiredOmission); Reject(context.P4AttributeOmission); Reject(context.P4NamespacedOmission);

        static void Reject<T>(XmlTypeInfo<T> info) where T : class =>
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo<T>(info.RootName.Name, null, info.Properties, info.RootName.Namespace, (_, _) => { }));
    }

    [Test]
    public void Generated_omission_keeps_unannotated_nil_and_nullability_precedence()
    {
        var generated = new P4OmissionDefaultContext().P4MixedOmission;
        generated.SerializeHandler.ShouldNotBeNull();
        int handlers = 0;
        var observed = new XmlTypeInfo<P4MixedOmission>(generated.RootName.Name, () => new(), generated.Properties,
            generated.RootName.Namespace, (writer, value) => { handlers++; generated.SerializeHandler!(writer, value); });
        byte[] expected = Encoding.UTF8.GetBytes("<mixed><Keep xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></mixed>");
        foreach (bool respect in new[] { false, true })
        {
            var value = new P4MixedOmission();
            S.SerializeToUtf8Bytes(value, new XmlSerializerOptions { RespectNullableAnnotations = respect }, observed).ShouldBe(expected);
            NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(new[] { "Omit", "Keep" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        handlers.ShouldBe(1);
    }

    [Test]
    public void Generated_numeric_attribute_only_root_preserves_empty_element_spelling()
    {
        var context = new P4AttributeDefaultContext();
        context.P4NumericAttributes.SerializeHandler.ShouldNotBeNull();
        var value = new P4NumericAttributes { Count = -7, Enabled = true };
        byte[] expected = Encoding.UTF8.GetBytes("<numbers Count=\"-7\" Enabled=\"true\" />");
        S.SerializeToUtf8Bytes(value, context).ShouldBe(expected);
        S.SerializeToUtf8Bytes(value).ShouldBe(expected);
    }

    private static byte[] Write(int route, P3OwnedPayload value, XmlSerializerOptions options,
        XmlTypeInfo info, XmlSerializerContext? context) => route switch
    {
        0 => S.SerializeToUtf8Bytes(value, options),
        1 => S.SerializeToUtf8Bytes(value, typeof(P3OwnedPayload), options),
        2 => S.SerializeToUtf8Bytes(value, options, (XmlTypeInfo<P3OwnedPayload>)info),
        3 => S.SerializeToUtf8Bytes((object)value, options, info),
        4 => S.SerializeToUtf8Bytes(value, context!),
        _ => S.SerializeToUtf8Bytes(value, typeof(P3OwnedPayload), context!)
    };
}

[XmlRoot("owned")]
public sealed class P3OwnedPayload
{
    internal readonly List<string> Calls = [];
    internal Exception? Failure;
    [XmlPropertyOrder(2)]
    public string? Missing { get { Calls.Add(nameof(Missing)); return null; } set { } }
    [XmlPropertyOrder(-2)]
    public int Number { get { Calls.Add(nameof(Number)); return -7; } set { } }
    [XmlPropertyOrder(1)]
    public string Text { get { Calls.Add(nameof(Text)); if (Failure is not null) throw Failure; return "é<&😀\r"; } set { } }
    [XmlPropertyOrder(-1)]
    public bool Flag { get { Calls.Add(nameof(Flag)); return true; } set { } }
}

[XmlSerializable(typeof(P3OwnedPayload))]
public partial class P3OwnedDefaultContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(P3OwnedPayload))]
public partial class P3OwnedMetadataContext : XmlSerializerContext;

[XmlRoot("mixed")]
public sealed class P4MixedAttributes
{
    internal readonly List<string> Calls = [];
    [XmlPropertyOrder(-5)]
    public string? Value { get { Calls.Add(nameof(Value)); return null; } set { } }
    [XmlAttribute("count"), XmlPropertyOrder(0)]
    public int Count { get { Calls.Add(nameof(Count)); return -7; } set { } }
    [XmlAttribute("label")]
    public string Label { get { Calls.Add(nameof(Label)); return "é<&\"\r\n\t"; } set { } }
    [XmlAttribute("enabled"), XmlPropertyOrder(-1)]
    public bool Enabled { get { Calls.Add(nameof(Enabled)); return true; } set { } }
    [XmlAttribute("missing"), XmlPropertyOrder(2)]
    public string? Missing { get { Calls.Add(nameof(Missing)); return null; } set { } }
}

[XmlRoot("numbers")]
public sealed class P4NumericAttributes
{
    [XmlAttribute("Count")] public int Count { get; set; }
    [XmlAttribute("Enabled")] public bool Enabled { get; set; }
}

[XmlSerializable(typeof(P4MixedAttributes)), XmlSerializable(typeof(P4NumericAttributes))]
public partial class P4AttributeDefaultContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(P4MixedAttributes))]
public partial class P4AttributeMetadataContext : XmlSerializerContext;

[XmlRoot("widths")]
public sealed class P4IntegralWidthPayload
{
    internal readonly List<string> Calls = [];
    internal Exception? Failure;
    [XmlPropertyOrder(-4)] public sbyte SignedByte { get { Calls.Add(nameof(SignedByte)); return sbyte.MinValue; } set { } }
    [XmlPropertyOrder(-3)] public byte Byte { get { Calls.Add(nameof(Byte)); if (Failure is not null) throw Failure; return byte.MaxValue; } set { } }
    [XmlPropertyOrder(-2)] public short Short { get { Calls.Add(nameof(Short)); return short.MinValue; } set { } }
    [XmlPropertyOrder(-1)] public ushort UnsignedShort { get { Calls.Add(nameof(UnsignedShort)); return ushort.MaxValue; } set { } }
    [XmlAttribute("code")] public uint Code { get { Calls.Add(nameof(Code)); return uint.MaxValue; } set { } }
    [XmlAttribute("id"), XmlPropertyOrder(1)] public ulong Id { get { Calls.Add(nameof(Id)); return ulong.MaxValue; } set { } }
}

public sealed class P4IntegralNullablePayload { public uint? Value { get; set; } }

[XmlRoot("quantity", Namespace = "urn:widths")]
public sealed class P4IntegralNamespacedPayload { [XmlElement("Value", Namespace = "urn:widths")] public ushort Value { get; set; } }

public sealed class P4IntegralTextPayload
{
    [XmlAttribute("code")] public byte Code { get; set; }
    [XmlText] public string? Value { get; set; }
}

[XmlSerializable(typeof(P4IntegralWidthPayload)), XmlSerializable(typeof(P4IntegralNullablePayload)), XmlSerializable(typeof(P4IntegralNamespacedPayload)), XmlSerializable(typeof(P4IntegralTextPayload))]
public partial class P4IntegralDefaultContext : XmlSerializerContext;

[XmlSerializable(typeof(P4IntegralWidthPayload)), XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class P4IntegralMetadataContext : XmlSerializerContext;

[XmlRoot("optional")]
public sealed class P4NullableElements
{
    internal readonly List<string> Calls = [];
    private int? _number;
    private bool? _flag;
    [XmlPropertyOrder(-1)]
    public int? Number { get { Calls.Add(nameof(Number)); return _number; } set => _number = value; }
    public bool? Flag { get { Calls.Add(nameof(Flag)); return _flag; } set => _flag = value; }
    [XmlAttribute("count")]
    public int Count { get { Calls.Add(nameof(Count)); return 3; } set { } }
}

public sealed class P4NullableAttributes
{
    internal readonly List<string> Calls = [];
    private int? _count;
    private bool? _flag;
    [XmlAttribute("count"), XmlPropertyOrder(-1)]
    public int? Count { get { Calls.Add(nameof(Count)); return _count; } set => _count = value; }
    [XmlAttribute("flag")]
    public bool? Flag { get { Calls.Add(nameof(Flag)); return _flag; } set => _flag = value; }
}

public sealed class P4RequiredNullableAttribute
{
    [XmlAttribute("count"), XmlRequired] public int? Count { get; set; }
}

public sealed class P4NullableAttributeWithElement
{
    internal readonly List<string> Calls = [];
    [XmlPropertyOrder(-1)] public int Value { get { Calls.Add(nameof(Value)); return 17; } set { } }
    [XmlAttribute("count")] public int? Count { get { Calls.Add(nameof(Count)); return -7; } set { } }
}

[XmlSerializable(typeof(P4NullableElements)), XmlSerializable(typeof(P4NullableAttributes)), XmlSerializable(typeof(P4RequiredNullableAttribute)), XmlSerializable(typeof(P4NullableAttributeWithElement))]
public partial class P4NullableDefaultContext : XmlSerializerContext;

[XmlSerializable(typeof(P4NullableElements)), XmlSerializable(typeof(P4NullableAttributes)), XmlSerializable(typeof(P4NullableAttributeWithElement))]
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class P4NullableMetadataContext : XmlSerializerContext;

[XmlRoot("message")]
public sealed class P4TextPayload
{
    internal readonly List<string> Calls = [];
    internal Exception? Failure;
    private string? _value;
    [XmlText, XmlPropertyOrder(-5)]
    public string? Value { get { Calls.Add(nameof(Value)); if (Failure is not null) throw Failure; return _value; } set => _value = value; }
    [XmlAttribute("count")]
    public int Count { get { Calls.Add(nameof(Count)); return -7; } set { } }
    [XmlAttribute("enabled"), XmlPropertyOrder(-1)]
    public bool Enabled { get { Calls.Add(nameof(Enabled)); return true; } set { } }
}

public sealed class P4TextWithStringAttribute
{
    [XmlText] public string? Value { get; set; }
    [XmlAttribute("name")] public string? Name { get; set; }
}

public sealed class P4TextWithNullableAttribute
{
    [XmlText] public string? Value { get; set; }
    [XmlAttribute("count")] public int? Count { get; set; }
}

public sealed class P4NumericTextPayload
{
    [XmlText] public int Value { get; set; }
}

public sealed class P4NonNullableTextPayload
{
    internal int Calls;
    [XmlText] public string Value { get { Calls++; return null!; } set { } }
}

[XmlSerializable(typeof(P4TextPayload)), XmlSerializable(typeof(P4TextWithStringAttribute))]
[XmlSerializable(typeof(P4TextWithNullableAttribute)), XmlSerializable(typeof(P4NumericTextPayload)), XmlSerializable(typeof(P4NonNullableTextPayload))]
public partial class P4TextDefaultContext : XmlSerializerContext;

[XmlSerializable(typeof(P4TextPayload)), XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class P4TextMetadataContext : XmlSerializerContext;

[XmlRoot("r", Namespace = "urn:r&x")]
public sealed class P4NamespacePayload
{
    internal readonly List<string> Calls = [];
    internal Exception? Failure;
    internal XmlSerializerOptions? OperationOptions;
    [XmlElement("Same", Namespace = "urn:r&x"), XmlPropertyOrder(-2)]
    public int Same { get { Calls.Add(nameof(Same)); return 1; } set { } }
    [XmlElement("Other", Namespace = "urn:o&x"), XmlPropertyOrder(-1)]
    public bool Other { get { Calls.Add(nameof(Other)); if (Failure is not null) throw Failure; return true; } set { } }
    public string? Reset { get { Calls.Add(nameof(Reset)); return null; } set { } }
    [XmlElement("NilOther", Namespace = "urn:nil"), XmlPropertyOrder(1)]
    public string? NilOther { get { Calls.Add(nameof(NilOther)); return null; } set { } }
    [XmlElement("Content", Namespace = "urn:r&x"), XmlPropertyOrder(2)]
    public string Content { get { Calls.Add(nameof(Content)); return "a<&"; } set { } }
    [XmlElement("Again", Namespace = "urn:r&x"), XmlPropertyOrder(3)]
    public string Again { get { Calls.Add(nameof(Again)); return ""; } set { } }
    [XmlAttribute("a"), XmlPropertyOrder(4)]
    public int Count { get { if (OperationOptions is not null) OperationOptions.IsReadOnly.ShouldBeTrue(); Calls.Add(nameof(Count)); return 7; } set { } }
}

[XmlRoot("r", Namespace = "urn:r")]
public sealed class P4NumericNamespacePayload
{
    [XmlAttribute("a")] public int A { get; set; } = 1;
    [XmlAttribute("b")] public int B { get; set; } = 2;
    [XmlAttribute("c")] public int C { get; set; } = 3;
    [XmlAttribute("d")] public int D { get; set; } = 4;
    [XmlElement("v", Namespace = "urn:r")] public int Value { get; set; }
    [XmlElement("n")] public bool Flag { get; set; }
}

[XmlRoot("r", Namespace = "urn:r")]
public sealed class P4QualifiedAttributePayload
{
    [XmlAttribute("a", Namespace = "urn:attr")] public int Count { get; set; }
    public int Value { get; set; }
}

[XmlRoot("r", Namespace = "urn:r")]
public sealed class P4NamespaceNonNullablePayload
{
    internal int Calls;
    [XmlElement("Value", Namespace = "urn:r")] public string Value { get { Calls++; return null!; } set { } }
}

[XmlSerializable(typeof(P4NamespacePayload)), XmlSerializable(typeof(P4NumericNamespacePayload)), XmlSerializable(typeof(P4QualifiedAttributePayload)), XmlSerializable(typeof(P4NamespaceNonNullablePayload))]
public partial class P4NamespaceDefaultContext : XmlSerializerContext;

[XmlSerializable(typeof(P4NamespacePayload)), XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class P4NamespaceMetadataContext : XmlSerializerContext;

[XmlRoot("r")]
public sealed class P4IndentPayload
{
    internal readonly List<string> Calls = [];
    internal XmlSerializerOptions? OperationOptions;
    internal Exception? Failure;
    public int A { get { if (OperationOptions is not null) OperationOptions.IsReadOnly.ShouldBeTrue(); Calls.Add(nameof(A)); return 1; } set { } }
    public bool B { get { Calls.Add(nameof(B)); if (Failure is not null) throw Failure; return true; } set { } }
}

[XmlSerializable(typeof(P4IndentPayload))]
public partial class P4IndentDefaultContext : XmlSerializerContext;
[XmlSerializable(typeof(P4IndentPayload)), XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class P4IndentMetadataContext : XmlSerializerContext;

[XmlRoot("omit")]
public sealed class P4NullOmissionPayload
{
    internal readonly List<string> Calls = [];
    internal Exception? Failure;
    internal XmlSerializerOptions? OperationOptions;
    private string? _name;
    private int? _count;
    private bool? _enabled;
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull), XmlPropertyOrder(-2)]
    public string? Name { get { if (OperationOptions is not null) OperationOptions.IsReadOnly.ShouldBeTrue(); Calls.Add("Name"); return _name; } set => _name = value; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull), XmlPropertyOrder(-1)]
    public int? Count { get { Calls.Add("Count"); if (Failure is not null) throw Failure; return _count; } set => _count = value; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get { Calls.Add("Enabled"); return _enabled; } set => _enabled = value; }
}

[XmlRoot("attr")]
public sealed class P4OmissionAttributes
{
    internal readonly List<string> Calls = [];
    private string? _name;
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull), XmlPropertyOrder(-1)]
    public string? Name { get { Calls.Add("Name"); return _name; } set => _name = value; }
    [XmlAttribute("id")] public int Id { get { Calls.Add("Id"); return 7; } set { } }
}

[XmlRoot("required")]
public sealed class P4RequiredOmission
{
    [XmlRequired, XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public string? Value { get; set; }
}
[XmlRoot("attribute")]
public sealed class P4AttributeOmission
{
    [XmlAttribute("value"), XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public string? Value { get; set; }
}
[XmlRoot("namespaced", Namespace = "urn:r")]
public sealed class P4NamespacedOmission
{
    [XmlElement("Value", Namespace = "urn:r"), XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)] public string? Value { get; set; }
}
[XmlRoot("mixed")]
public sealed class P4MixedOmission
{
    internal readonly List<string> Calls = [];
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull), XmlPropertyOrder(-1)]
    public string Omit { get { Calls.Add("Omit"); return null!; } set { } }
    public string? Keep { get { Calls.Add("Keep"); return null; } set { } }
}
[XmlSerializable(typeof(P4NullOmissionPayload)), XmlSerializable(typeof(P4OmissionAttributes)), XmlSerializable(typeof(P4RequiredOmission)), XmlSerializable(typeof(P4AttributeOmission)), XmlSerializable(typeof(P4NamespacedOmission)), XmlSerializable(typeof(P4MixedOmission))]
public partial class P4OmissionDefaultContext : XmlSerializerContext;
[XmlSerializable(typeof(P4NullOmissionPayload)), XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class P4OmissionMetadataContext : XmlSerializerContext;

[XmlRoot("wide")]
public sealed class P4WideNumericPayload
{
    internal readonly List<string> Calls = [];
    internal Exception? Failure;
    private long? _optionalLong, _omitLong;
    private decimal? _optionalDecimal, _omitDecimal;
    [XmlAttribute("id"), XmlPropertyOrder(0)] public long Id { get { Calls.Add("Id"); return long.MaxValue; } set { } }
    [XmlAttribute("rate"), XmlPropertyOrder(1)] public decimal Rate { get { Calls.Add("Rate"); return 1.2300m; } set { } }
    [XmlPropertyOrder(-6)] public long Number { get { Calls.Add("Number"); return long.MinValue; } set { } }
    [XmlPropertyOrder(-5)] public decimal Amount { get { Calls.Add("Amount"); if (Failure is not null) throw Failure; return decimal.MinValue; } set { } }
    [XmlPropertyOrder(-4)] public long? OptionalLong { get { Calls.Add("OptionalLong"); return _optionalLong; } set => _optionalLong = value; }
    [XmlPropertyOrder(-3)] public decimal? OptionalDecimal { get { Calls.Add("OptionalDecimal"); return _optionalDecimal; } set => _optionalDecimal = value; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull), XmlPropertyOrder(-2)]
    public long? OmitLong { get { Calls.Add("OmitLong"); return _omitLong; } set => _omitLong = value; }
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull), XmlPropertyOrder(-1)]
    public decimal? OmitDecimal { get { Calls.Add("OmitDecimal"); return _omitDecimal; } set => _omitDecimal = value; }
}

[XmlRoot("wide-indent")]
public sealed class P4WideIndentPayload
{
    public long Number { get; set; } = long.MaxValue;
    public decimal Amount { get; set; } = 1.2300m;
}
[XmlRoot("wide-namespace", Namespace = "urn:wide")]
public sealed class P4WideNamespacedPayload { public long Number { get; set; } }
[XmlRoot("wide-text")]
public sealed class P4WideTextPayload
{
    [XmlAttribute("number")] public long Number { get; set; }
    [XmlText] public string Text { get; set; } = "text";
}
[XmlRoot("WideLong")] public sealed class P4WideNullableLong { public long? Value { get; set; } }
[XmlRoot("WideDecimal")] public sealed class P4WideNullableDecimal { public decimal? Value { get; set; } }
[XmlSerializable(typeof(P4WideNumericPayload)), XmlSerializable(typeof(P4WideIndentPayload)), XmlSerializable(typeof(P4WideNamespacedPayload)), XmlSerializable(typeof(P4WideTextPayload)), XmlSerializable(typeof(P4WideNullableLong)), XmlSerializable(typeof(P4WideNullableDecimal))]
public partial class P4WideDefaultContext : XmlSerializerContext;
[XmlSerializable(typeof(P4WideNumericPayload)), XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class P4WideMetadataContext : XmlSerializerContext;
