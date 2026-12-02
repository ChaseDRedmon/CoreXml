using System.Globalization;
using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class IndependentNameValidationTests
{
    // Bind the owned shipping helper without wrapping its exceptions in TargetInvocationException.
    private static readonly Action<string> Verify = typeof(S).Assembly
        .GetType("System.Text.Xml.Internal.XmlNameValidation", throwOnError: true)!
        .GetMethod("VerifyFourthEditionNCName", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Action<string>>();

    [Theory]
    [InlineData("Order")]
    [InlineData("Order_2")]
    [InlineData("A_0.-")]
    [InlineData("\u00C9l\u00E8ve")]
    [InlineData("A\u0300")]
    public void Ordinary_literal_names_remain_valid(string name)
    {
        Verify(name);
        var info = new XmlTypeInfo<int>(name, null, []);
        string literal = $"<{name}>7</{name}>";
        Assert.Equal(literal, S.Serialize(7, new XmlSerializerOptions(), info));
        Assert.Equal(literal, S.Serialize(7, P3PublicWriterProfileTests.NativeOptions(), info));
        Assert.Equal(7, S.Deserialize(literal, new XmlSerializerOptions(), info));
        // Retired native binder identity: the actual owned Fourth route preserves this literal/value.
        Assert.Equal(7, S.Deserialize(literal, new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth }, info));
    }

    // Literal English diagnostics from pinned XmlConvert.CreateInvalidNameCharException,
    // XmlException.BuildCharExceptionArgs/CreateMessage and Strings.resx. Native execution
    // is not the oracle. Positions count UTF-16 code units and line zero adds no suffix.
    [Theory]
    [InlineData("1Order", 1, "Name cannot begin with the '1' character, hexadecimal value 0x31.")]
    [InlineData(":Order", 1, "Name cannot begin with the ':' character, hexadecimal value 0x3A.")]
    [InlineData("Order:Line", 6, "The ':' character, hexadecimal value 0x3A, cannot be included in a name.")]
    [InlineData("Order Line", 6, "The ' ' character, hexadecimal value 0x20, cannot be included in a name.")]
    [InlineData("\u0132Order", 1, "Name cannot begin with the '\u0132' character, hexadecimal value 0x132.")]
    [InlineData("A\u0132", 2, "The '\u0132' character, hexadecimal value 0x132, cannot be included in a name.")]
    [InlineData("\U00010000Order", 1, "Name cannot begin with the '\U00010000' character, hexadecimal value 0x10000.")]
    [InlineData("AB\U00010000", 3, "The '\U00010000' character, hexadecimal value 0x10000, cannot be included in a name.")]
    public void Legacy_helper_retains_exact_literal_diagnostics(string name, int position, string message) =>
        AssertXmlError(() => Verify(name), position, message);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Null_and_empty_names_keep_exact_exception_types_and_parameter(string? name)
    {
        AssertNameArgument(() => Verify(name!), name);
        AssertNameArgument(() => new XmlTypeInfo<int>(name!, null, []), name);
        AssertNameArgument(() => Property(name!), name);
    }

    [Theory]
    [InlineData("1Order", 1, "Name cannot begin with the '1' character, hexadecimal value 0x31.")]
    [InlineData(":Order", 1, "Name cannot begin with the ':' character, hexadecimal value 0x3A.")]
    [InlineData("Order:Line", 6, "The ':' character, hexadecimal value 0x3A, cannot be included in a name.")]
    public void Invalid_public_metadata_names_keep_legacy_error_categories(string name, int position, string message)
    {
        AssertXmlError(() => new XmlTypeInfo<int>(name, null, []), position, message);
        AssertXmlError(() => Property(name), position, message);
        AssertXmlError(() => Property(name, XmlMemberKind.Attribute), position, message);
    }

    [Theory]
    [InlineData("\u0132", "Name cannot begin with the '\u0132' character, hexadecimal value 0x132.")]
    [InlineData("\U00010000", "Name cannot begin with the '\U00010000' character, hexadecimal value 0x10000.")]
    public void Fifth_metadata_admission_does_not_widen_legacy_or_native_policy(string name, string message)
    {
        var root = new XmlTypeInfo<int>(name, null, []);
        Assert.Equal(name, root.RootName.Name);
        string rootLiteral = $"<{name}>7</{name}>";
        Assert.Equal(rootLiteral, S.Serialize(7, new XmlSerializerOptions(), root));
        Assert.Equal(7, S.Deserialize(rootLiteral, new XmlSerializerOptions(), root));
        AssertXmlError(() => Verify(name), 1, message);
        Assert.Equal(rootLiteral, S.Serialize(7, P3PublicWriterProfileTests.NativeOptions(), root));
        AssertXmlError(() => S.Serialize(7, new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth }, root), 1, message);
        // Direct independent framework validation remains narrower than owned Fifth output.
        Assert.Throws<XmlException>(() => XmlConvert.VerifyNCName(name));
        using (var native = XmlWriter.Create(new StringWriter(), new XmlWriterSettings { OmitXmlDeclaration = true }))
            Assert.ThrowsAny<ArgumentException>(() => native.WriteStartElement(name));
        // Retired native reader refusal: explicit Fourth selection now rejects the selected root name.
        AssertXmlError(() => S.Deserialize(rootLiteral, new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth }, root), 1, message);

        var property = Property(name);
        var attribute = Property(name, XmlMemberKind.Attribute);
        Assert.Equal(name, property.Name);
        Assert.Equal(name, attribute.Name);
        foreach (var member in new[] { property, attribute })
        {
            var info = new XmlTypeInfo<EverydayTypedContractsTests.Dog>("dog", () => new(), [member]);
            var value = new EverydayTypedContractsTests.Dog { Age = 7 };
            string literal = member.Kind == XmlMemberKind.Element
                ? $"<dog><{name}>7</{name}></dog>" : $"<dog {name}=\"7\" />";
            Assert.Equal(literal, S.Serialize(value, new XmlSerializerOptions(), info));
            Assert.Equal(7, Assert.IsType<EverydayTypedContractsTests.Dog>(S.Deserialize(literal, new XmlSerializerOptions(), info)).Age);
            Assert.Equal(literal, S.Serialize(value, P3PublicWriterProfileTests.NativeOptions(), info));
            AssertXmlError(() => S.Serialize(value, new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth }, info), 1, message);
            using var native = XmlWriter.Create(new StringWriter(), new XmlWriterSettings { OmitXmlDeclaration = true });
            native.WriteStartElement("dog");
            if (member.Kind == XmlMemberKind.Element)
                Assert.ThrowsAny<ArgumentException>(() => native.WriteStartElement(name));
            else
                Assert.ThrowsAny<ArgumentException>(() => native.WriteStartAttribute(name));
        }
    }

    [Theory]
    [InlineData("1dog", 1, "Name cannot begin with the '1' character, hexadecimal value 0x31.")]
    [InlineData("dog:kind", 4, "The ':' character, hexadecimal value 0x3A, cannot be included in a name.")]
    [InlineData("\U00010000", 1, "Name cannot begin with the '\U00010000' character, hexadecimal value 0x10000.")]
    public void Discriminator_registration_and_input_retain_legacy_token_validation(string token, int position, string message)
    {
        var animal = new XmlTypeInfo<EverydayTypedContractsTests.Animal>("animal", () => new(), []);
        var dog = new XmlTypeInfo<EverydayTypedContractsTests.Dog>("dog", () => new(), [Property("age")]);
        AssertXmlError(() => animal.WithDerivedTypes([new(token, dog)]), position, message);
        var info = animal.WithDerivedTypes([new("dog", dog)]);
        string xml = $"<animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='{token}'/>";
        AssertXmlError(() => S.Deserialize(xml, new XmlSerializerOptions(), info), position, message);
        const string valid = "<animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='dog'><age>7</age></animal>";
        Assert.Equal(7, Assert.IsType<EverydayTypedContractsTests.Dog>(S.Deserialize(valid, new XmlSerializerOptions(), info)).Age);
    }

    private static XmlPropertyInfo Property(string name, XmlMemberKind kind = XmlMemberKind.Element) =>
        new(name, typeof(int), o => ((EverydayTypedContractsTests.Dog)o).Age,
            (o, value) => ((EverydayTypedContractsTests.Dog)o).Age = (int)value!, kind);

    private static void AssertNameArgument(Action action, string? name)
    {
        ArgumentException error = name is null
            ? Assert.Throws<ArgumentNullException>(action)
            : Assert.Throws<ArgumentException>(action);
        Assert.Equal("name", error.ParamName);
    }

    private static void AssertXmlError(Action action, int position, string message)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var error = Assert.Throws<XmlProcessingException>(action);
            Assert.Equal(0, error.LineNumber);
            Assert.Equal(position, error.LinePosition);
            Assert.Equal(message, error.Message);
            Assert.Null(error.InnerException);
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }
}
