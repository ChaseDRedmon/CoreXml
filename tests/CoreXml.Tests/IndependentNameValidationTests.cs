using System.Globalization;
using System.Reflection;
using CoreXml;
using CoreXml.Serialization.Metadata;
using System.Xml;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class IndependentNameValidationTests
{
    // Bind the owned shipping helper without wrapping its exceptions in TargetInvocationException.
    private static readonly Action<string> Verify = typeof(S).Assembly
        .GetType("CoreXml.Internal.XmlNameValidation", throwOnError: true)!
        .GetMethod("VerifyFourthEditionNCName", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Action<string>>();
    [TestCase("Order")]
    [TestCase("Order_2")]
    [TestCase("A_0.-")]
    [TestCase("\u00C9l\u00E8ve")]
    [TestCase("A\u0300")]
    public void Ordinary_literal_names_remain_valid(string name)
    {
        Verify(name);
        var info = new XmlTypeInfo<int>(name, null, []);
        string literal = $"<{name}>7</{name}>";
        S.Serialize(7, new XmlSerializerOptions(), info).ShouldBe(literal);
        S.Serialize(7, P3PublicWriterProfileTests.NativeOptions(), info).ShouldBe(literal);
        S.Deserialize(literal, new XmlSerializerOptions(), info).ShouldBe(7);
        // Retired native binder identity: the actual owned Fourth route preserves this literal/value.
        S.Deserialize(literal, new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth }, info).ShouldBe(7);
    }
    [TestCase("1Order",1,"Name cannot begin with the '1' character, hexadecimal value 0x31.")]
    [TestCase(":Order",1,"Name cannot begin with the ':' character, hexadecimal value 0x3A.")]
    [TestCase("Order:Line",6,"The ':' character, hexadecimal value 0x3A, cannot be included in a name.")]
    [TestCase("Order Line",6,"The ' ' character, hexadecimal value 0x20, cannot be included in a name.")]
    [TestCase("\u0132Order",1,"Name cannot begin with the '\u0132' character, hexadecimal value 0x132.")]
    [TestCase("A\u0132",2,"The '\u0132' character, hexadecimal value 0x132, cannot be included in a name.")]
    [TestCase("\U00010000Order",1,"Name cannot begin with the '\U00010000' character, hexadecimal value 0x10000.")]
    [TestCase("AB\U00010000",3,"The '\U00010000' character, hexadecimal value 0x10000, cannot be included in a name.")]
    public void Legacy_helper_retains_exact_literal_diagnostics(string name, int position, string message) =>
        AssertXmlError(() => Verify(name), position, message);
    [TestCase(null)]
    [TestCase("")]
    public void Null_and_empty_names_keep_exact_exception_types_and_parameter(string? name)
    {
        AssertNameArgument(() => Verify(name!), name);
        AssertNameArgument(() => new XmlTypeInfo<int>(name!, null, []), name);
        AssertNameArgument(() => Property(name!), name);
    }
    [TestCase("1Order",1,"Name cannot begin with the '1' character, hexadecimal value 0x31.")]
    [TestCase(":Order",1,"Name cannot begin with the ':' character, hexadecimal value 0x3A.")]
    [TestCase("Order:Line",6,"The ':' character, hexadecimal value 0x3A, cannot be included in a name.")]
    public void Invalid_public_metadata_names_keep_legacy_error_categories(string name, int position, string message)
    {
        AssertXmlError(() => new XmlTypeInfo<int>(name, null, []), position, message);
        AssertXmlError(() => Property(name), position, message);
        AssertXmlError(() => Property(name, XmlMemberKind.Attribute), position, message);
    }
    [TestCase("\u0132","Name cannot begin with the '\u0132' character, hexadecimal value 0x132.")]
    [TestCase("\U00010000","Name cannot begin with the '\U00010000' character, hexadecimal value 0x10000.")]
    public void Fifth_metadata_admission_does_not_widen_legacy_or_native_policy(string name, string message)
    {
        var root = new XmlTypeInfo<int>(name, null, []);
        root.RootName.Name.ShouldBe(name);
        string rootLiteral = $"<{name}>7</{name}>";
        S.Serialize(7, new XmlSerializerOptions(), root).ShouldBe(rootLiteral);
        S.Deserialize(rootLiteral, new XmlSerializerOptions(), root).ShouldBe(7);
        AssertXmlError(() => Verify(name), 1, message);
        S.Serialize(7, P3PublicWriterProfileTests.NativeOptions(), root).ShouldBe(rootLiteral);
        AssertXmlError(() => S.Serialize(7, new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth }, root), 1, message);
        // Direct independent framework validation remains narrower than owned Fifth output.
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => XmlConvert.VerifyNCName(name));
        using (var native = XmlWriter.Create(new StringWriter(), new XmlWriterSettings { OmitXmlDeclaration = true }))
            Should.Throw<ArgumentException>(() => native.WriteStartElement(name));
        // Retired native reader refusal: explicit Fourth selection now rejects the selected root name.
        AssertXmlError(() => S.Deserialize(rootLiteral, new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth }, root), 1, message);

        var property = Property(name);
        var attribute = Property(name, XmlMemberKind.Attribute);
        property.Name.ShouldBe(name);
        attribute.Name.ShouldBe(name);
        foreach (var member in new[] { property, attribute })
        {
            var info = new XmlTypeInfo<EverydayTypedContractsTests.Dog>("dog", () => new(), [member]);
            var value = new EverydayTypedContractsTests.Dog { Age = 7 };
            string literal = member.Kind == XmlMemberKind.Element
                ? $"<dog><{name}>7</{name}></dog>" : $"<dog {name}=\"7\" />";
            S.Serialize(value, new XmlSerializerOptions(), info).ShouldBe(literal);
            S.Deserialize(literal, new XmlSerializerOptions(), info).ShouldBeOfType<EverydayTypedContractsTests.Dog>().Age.ShouldBe(7);
            S.Serialize(value, P3PublicWriterProfileTests.NativeOptions(), info).ShouldBe(literal);
            AssertXmlError(() => S.Serialize(value, new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth }, info), 1, message);
            using var native = XmlWriter.Create(new StringWriter(), new XmlWriterSettings { OmitXmlDeclaration = true });
            native.WriteStartElement("dog");
            if (member.Kind == XmlMemberKind.Element)
                Should.Throw<ArgumentException>(() => native.WriteStartElement(name));
            else
                Should.Throw<ArgumentException>(() => native.WriteStartAttribute(name));
        }
    }
    [TestCase("1dog",1,"Name cannot begin with the '1' character, hexadecimal value 0x31.")]
    [TestCase("dog:kind",4,"The ':' character, hexadecimal value 0x3A, cannot be included in a name.")]
    [TestCase("\U00010000",1,"Name cannot begin with the '\U00010000' character, hexadecimal value 0x10000.")]
    public void Discriminator_registration_and_input_retain_legacy_token_validation(string token, int position, string message)
    {
        var animal = new XmlTypeInfo<EverydayTypedContractsTests.Animal>("animal", () => new(), []);
        var dog = new XmlTypeInfo<EverydayTypedContractsTests.Dog>("dog", () => new(), [Property("age")]);
        AssertXmlError(() => animal.WithDerivedTypes([new(token, dog)]), position, message);
        var info = animal.WithDerivedTypes([new("dog", dog)]);
        string xml = $"<animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='{token}'/>";
        AssertXmlError(() => S.Deserialize(xml, new XmlSerializerOptions(), info), position, message);
        const string valid = "<animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='dog'><age>7</age></animal>";
        S.Deserialize(valid, new XmlSerializerOptions(), info).ShouldBeOfType<EverydayTypedContractsTests.Dog>().Age.ShouldBe(7);
    }

    private static XmlPropertyInfo Property(string name, XmlMemberKind kind = XmlMemberKind.Element) =>
        new(name, typeof(int), o => ((EverydayTypedContractsTests.Dog)o).Age,
            (o, value) => ((EverydayTypedContractsTests.Dog)o).Age = (int)value!, kind);

    private static void AssertNameArgument(Action action, string? name)
    {
        ArgumentException error = name is null
            ? ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(action)
            : ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(action);
        error.ParamName.ShouldBe("name");
    }

    private static void AssertXmlError(Action action, int position, string message)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(action);
            error.LineNumber.ShouldBe(0);
            error.LinePosition.ShouldBe(position);
            error.Message.ShouldBe(message);
            error.InnerException.ShouldBeNull();
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }
}
