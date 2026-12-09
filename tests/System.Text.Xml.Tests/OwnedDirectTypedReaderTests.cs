using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class OwnedDirectTypedReaderTests
{
    private static readonly Xml10Edition[] Editions = [Xml10Edition.Fourth, Xml10Edition.Fifth];
    private static readonly string[] Types = ["Object", "String", "Boolean", "DateTime", "DateTimeOffset", "Double", "Float", "Decimal", "Int", "Long"];
    private static readonly string[] ConvertedTypes = ["Boolean", "DateTime", "DateTimeOffset", "Double", "Float", "Decimal", "Int", "Long"];

    public static IEnumerable<object[]> Values()
    {
        yield return ["Object", "ordinary é &amp; text", "ordinary é & text"];
        yield return ["String", "ordinary é &amp; text", "ordinary é & text"];
        yield return ["Boolean", "true", true];
        yield return ["Boolean", "false", false];
        yield return ["Boolean", "1", true];
        yield return ["Boolean", "0", false];
        yield return ["DateTime", "2024-02-29T12:34:56.1234567Z", new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Utc).AddTicks(1234567)];
        yield return ["DateTime", "2024-02-29T12:34:56", new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Unspecified)];
        yield return ["DateTime", "2024-02-29T12:34:56-07:00", new DateTimeOffset(2024, 2, 29, 12, 34, 56, TimeSpan.FromHours(-7)).LocalDateTime];
        yield return ["DateTimeOffset", "2024-02-29T12:34:56.1234567+05:30", new DateTimeOffset(2024, 2, 29, 12, 34, 56, TimeSpan.FromMinutes(330)).AddTicks(1234567)];
        yield return ["DateTimeOffset", "2024-02-29T12:34:56-07:00", new DateTimeOffset(2024, 2, 29, 12, 34, 56, TimeSpan.FromHours(-7))];
        yield return ["Double", "-0", -0.0d];
        yield return ["Double", "1.25E2", 125d];
        yield return ["Double", "INF", double.PositiveInfinity];
        yield return ["Double", "-INF", double.NegativeInfinity];
        yield return ["Double", "NaN", double.NaN];
        yield return ["Float", "-0", -0.0f];
        yield return ["Float", "1.25E2", 125f];
        yield return ["Float", "INF", float.PositiveInfinity];
        yield return ["Float", "NaN", float.NaN];
        yield return ["Decimal", "-1234.50", -1234.50m];
        yield return ["Int", " -2147483648 ", int.MinValue];
        yield return ["Int", "+2147483647", int.MaxValue];
        yield return ["Long", "-9223372036854775808", long.MinValue];
        yield return ["Long", "+9223372036854775807", long.MaxValue];
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void Direct_values_have_literal_and_independent_native_oracles(string type, string lexical, object expected)
    {
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            foreach (var edition in Editions)
            foreach (bool bytes in new[] { false, true })
            foreach (string route in Routes(type))
            {
                string xml = $"<r><value xmlns='urn:values'>{lexical}</value><after/></r>";
                using var text = new StringReader(xml);
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                using var actual = Open(text, stream, bytes, edition);
                using var native = XmlReader.Create(new StringReader(xml));
                Position(actual, route); Position(native, route);
                object nativeValue = Read(native, type, route);
                object actualValue = Read(actual, type, route);
                EqualValue(expected, nativeValue); EqualValue(expected, actualValue);
                EqualCursor(xml, native, actual);
                Assert.Equal(string.Equals(route, "content", StringComparison.Ordinal) ? CoreXmlNodeType.EndElement : CoreXmlNodeType.Element, actual.NodeType);
                Assert.Equal(string.Equals(route, "content", StringComparison.Ordinal) ? "value" : "after", actual.LocalName);
                if (string.Equals(route, "content", StringComparison.Ordinal)) { actual.ReadEndElement(); native.ReadEndElement(); }
                EqualCursor(xml, native, actual);
                Assert.True(stream.CanRead);
            }
        }
        finally { CultureInfo.CurrentCulture = culture; CultureInfo.CurrentUICulture = uiCulture; }
    }

    [Theory]
    [InlineData("Boolean")]
    [InlineData("DateTime")]
    [InlineData("DateTimeOffset")]
    [InlineData("Double")]
    [InlineData("Float")]
    [InlineData("Decimal")]
    [InlineData("Int")]
    [InlineData("Long")]
    public void Nonempty_lexical_failure_wraps_Format_at_the_current_end_cursor(string type)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string route in Routes(type))
        {
            const string xml = "<r>\n<value xmlns='urn:values'>ordinary</value><after/></r>";
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            var expected = Assert.Throws<XmlException>(() => Read(native, type, route));
            var error = Assert.Throws<XmlProcessingException>(() => Read(actual, type, route));
            Assert.IsType<FormatException>(error.InnerException);
            Assert.IsType<FormatException>(expected.InnerException);
            EqualDiagnostic(xml, native, expected, error, $"Content cannot be converted to the type {type}.");
            Assert.Equal(actual.BaseURI, error.SourceUri);
            EqualCursor(xml, native, actual);
            Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType);
            Assert.Equal("value", actual.LocalName);
            Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
            // Conversion is nonterminal, not a captured reader failure.
            actual.ReadEndElement(); native.ReadEndElement();
            EqualCursor(xml, native, actual);
            Assert.Equal("after", actual.LocalName);
        }
    }

    [Theory]
    [InlineData("Int", "2147483648")]
    [InlineData("Long", "9223372036854775808")]
    [InlineData("Decimal", "79228162514264337593543950336")]
    public void Overflow_remains_raw_and_does_not_finish_the_element(string type, string lexical)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string route in Routes(type))
        {
            string xml = $"<r><value xmlns='urn:values'>{lexical}</value><after/></r>";
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            Assert.Throws<OverflowException>(() => Read(native, type, route));
            Assert.Throws<OverflowException>(() => Read(actual, type, route));
            EqualCursor(xml, native, actual);
            Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType);
            Assert.Equal("value", actual.LocalName);
            Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Empty_and_explicit_close_advance_before_raw_conversion(bool explicitClose)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string type in ConvertedTypes.Where(t => !string.Equals(t, "DateTimeOffset", StringComparison.Ordinal)))
        foreach (string route in new[] { "element", "named" })
        {
            string xml = explicitClose ? "<r><value xmlns='urn:values'></value><after/></r>" : "<r><value xmlns='urn:values'/><after/></r>";
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            Assert.Throws<FormatException>(() => Read(native, type, route));
            Assert.Throws<FormatException>(() => Read(actual, type, route));
            EqualCursor(xml, native, actual);
            Assert.Equal(CoreXmlNodeType.Element, actual.NodeType);
            Assert.Equal("after", actual.LocalName);
            Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Empty_object_and_string_elements_return_empty_string_after_advancing(bool explicitClose)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string type in new[] { "Object", "String" })
        foreach (string route in new[] { "element", "named" })
        {
            string xml = explicitClose ? "<r><value xmlns='urn:values'></value><after/></r>" : "<r><value xmlns='urn:values'/><after/></r>";
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            EqualValue(string.Empty, Read(native, type, route));
            EqualValue(string.Empty, Read(actual, type, route));
            EqualCursor(xml, native, actual);
            Assert.Equal("after", actual.LocalName);
        }
    }

    [Fact]
    public void Empty_direct_content_wraps_Format_without_advancing_an_end_element_or_attribute()
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string type in ConvertedTypes)
        foreach (bool attribute in new[] { false, true })
        {
            const string xml = "<r><value xmlns='urn:values' empty=''></value><after/></r>";
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, "element"); Position(native, "element");
            if (attribute) { Assert.True(actual.MoveToAttribute("empty")); Assert.True(native.MoveToAttribute("empty")); }
            else { Assert.True(actual.Read()); Assert.True(native.Read()); }
            var expected = Assert.Throws<XmlException>(() => Read(native, type, "content"));
            var error = Assert.Throws<XmlProcessingException>(() => Read(actual, type, "content"));
            Assert.IsType<FormatException>(error.InnerException);
            Assert.IsType<FormatException>(expected.InnerException);
            EqualDiagnostic(xml, native, expected, error, $"Content cannot be converted to the type {type}.");
            EqualCursor(xml, native, actual);
            Assert.Equal(attribute ? CoreXmlNodeType.Attribute : CoreXmlNodeType.EndElement, actual.NodeType);
            Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
        }
    }

    [Fact]
    public void Attribute_content_stays_on_the_attribute_for_every_fixed_method()
    {
        foreach (object[] row in Values())
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        {
            string xml = $"<r value='{row[1]}'/>";
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Assert.Equal(CoreXmlNodeType.Element, actual.MoveToContent());
            Assert.Equal(XmlNodeType.Element, native.MoveToContent());
            Assert.True(actual.MoveToAttribute("value")); Assert.True(native.MoveToAttribute("value"));
            EqualValue(row[2], Read(actual, (string)row[0], "content"));
            EqualValue(row[2], Read(native, (string)row[0], "content"));
            EqualCursor(xml, native, actual);
            Assert.Equal(CoreXmlNodeType.Attribute, actual.NodeType);
        }
    }

    [Fact]
    public void Wrong_nodes_keep_exact_method_exception_types_and_cursor()
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string type in Types)
        foreach (string route in Routes(type))
        {
            const string xml = "<r><value xmlns='urn:values'>42</value><after/></r>";
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, "element"); Position(native, "element");
            if (!string.Equals(route, "content", StringComparison.Ordinal)) { Assert.True(actual.Read()); Assert.True(native.Read()); }
            Exception? expected = Xunit.Record.Exception(() => Read(native, type, route));
            Exception? error = Xunit.Record.Exception(() => Read(actual, type, route));
            if (string.Equals(route, "named", StringComparison.Ordinal))
            {
                Assert.IsType<XmlException>(expected);
                Assert.IsType<XmlProcessingException>(error);
            }
            else { Assert.IsType<InvalidOperationException>(expected); Assert.IsType<InvalidOperationException>(error); }
            string method = string.Equals(route, "content", StringComparison.Ordinal) ? $"ReadContentAs{type}" : $"ReadElementContentAs{type}";
            string prefix = string.Equals(route, "named", StringComparison.Ordinal) ? "'Text' is an invalid XmlNodeType."
                : $"The {method} method is not supported on node type {(string.Equals(route, "content", StringComparison.Ordinal) ? "Element" : "Text")}."
                    + (string.Equals(route, "content", StringComparison.Ordinal) ? " If you want to read typed content of an element, use the ReadElementContentAs method." : "");
            EqualDiagnostic(xml, native, expected!, error!, prefix);
            EqualCursor(xml, native, actual);
        }
    }

    [Fact]
    public void Named_validation_is_argument_first_and_name_mismatch_is_owned()
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string type in Types.Where(t => !string.Equals(t, "DateTimeOffset", StringComparison.Ordinal)))
        foreach (var (name, ns, expectedType) in new (string?, string?, Type)[]
        {
            (null, "urn:values", typeof(ArgumentNullException)),
            ("", "urn:values", typeof(ArgumentException)),
            ("value", null, typeof(ArgumentNullException)),
            ("other", "urn:values", typeof(XmlProcessingException)),
            ("value", "urn:other", typeof(XmlProcessingException))
        })
        {
            const string xml = "<r><value xmlns='urn:values'>42</value><after/></r>";
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, "element"); Position(native, "element");
            var expected = Xunit.Record.Exception(() => Read(native, type, "named", name!, ns!));
            var error = Assert.Throws(expectedType, () => Read(actual, type, "named", name!, ns!));
            Assert.Equal(expectedType == typeof(XmlProcessingException) ? typeof(XmlException) : expectedType, expected!.GetType());
            if (error is ArgumentException argument)
            {
                Assert.Equal(expected.Message, error.Message);
                Assert.Equal(((ArgumentException)expected).ParamName, argument.ParamName);
            }
            else
                EqualDiagnostic(xml, native, expected, error, $"Element '{name}' with namespace name '{ns}' was not found.");
            EqualCursor(xml, native, actual);
            Assert.Equal("value", actual.LocalName);
        }
    }

    [Theory]
    [InlineData("<child/>", true)]
    [InlineData("42<child/>", false)]
    public void Legal_nested_content_has_owned_shape_error_at_the_original_cursor(string content, bool immediate)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string type in Types.Where(t => !string.Equals(t, "DateTimeOffset", StringComparison.Ordinal) && !string.Equals(t, "Boolean", StringComparison.Ordinal) && !string.Equals(t, "DateTime", StringComparison.Ordinal)))
        foreach (string route in new[] { "element", "named" })
        {
            string xml = $"<r><value xmlns='urn:values'>{content}</value><after/></r>";
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            var expected = Assert.Throws<XmlException>(() => Read(native, type, route));
            var error = Assert.Throws<XmlProcessingException>(() => Read(actual, type, route));
            EqualDiagnostic(xml, native, expected, error, immediate
                ? "ReadElementContentAs() methods cannot be called on an element that has child elements."
                : "'Element' is an invalid XmlNodeType.", hasLocation: immediate);
            Assert.Null(error.InnerException);
            EqualCursor(xml, native, actual);
            Assert.Equal("child", actual.LocalName);
            Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
        }
    }

    [Fact]
    public void Ordinary_navigation_shape_errors_are_owned_without_faulting_the_reader()
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (var (operation, nativeOperation, prefix) in new (Action<CoreXmlReader>, Action<XmlReader>, string)[]
        {
            (r => r.ReadStartElement("other"), r => r.ReadStartElement("other"), "Element 'other' was not found."),
            (r => r.ReadStartElement("value", "urn:other"), r => r.ReadStartElement("value", "urn:other"), "Element 'value' with namespace name 'urn:other' was not found."),
            (r => r.ReadEndElement(), r => r.ReadEndElement(), "'Element' is an invalid XmlNodeType."),
            (r => r.ReadElementString("other"), r => r.ReadElementString("other"), "Element 'other' was not found."),
            (r => r.ReadElementString("value", "urn:other"), r => r.ReadElementString("value", "urn:other"), "Element 'value' with namespace name 'urn:other' was not found.")
        })
        {
            const string xml = "<r><value xmlns='urn:values'>ordinary</value><after/></r>";
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var actual = Open(text, stream, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, "element"); Position(native, "element");
            var expected = Assert.Throws<XmlException>(() => nativeOperation(native));
            var error = Assert.Throws<XmlProcessingException>(() => operation(actual));
            EqualDiagnostic(xml, native, expected, error, prefix);
            EqualCursor(xml, native, actual);
            Assert.Equal("ordinary", actual.ReadElementContentAsString());
            Assert.Equal("ordinary", native.ReadElementContentAsString());
            EqualCursor(xml, native, actual);
        }
    }

    private static CoreXmlReader Open(TextReader text, Stream stream, bool bytes, Xml10Edition edition)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        return bytes ? options.CreateReader(stream) : options.CreateReader(text);
    }

    private static IEnumerable<string> Routes(string type) => string.Equals(type, "DateTimeOffset", StringComparison.Ordinal) ? ["content"] : ["content", "element", "named"];

    private static void Position(XmlReader reader, string route)
    {
        Assert.True(reader.ReadToFollowing("value", "urn:values"));
        if (string.Equals(route, "content", StringComparison.Ordinal)) Assert.True(reader.Read());
    }

    private static object Read(XmlReader r, string type, string route, string name = "value", string ns = "urn:values") => (type, route) switch
    {
        ("Object", "content") => r.ReadContentAsObject(),
        ("Object", "element") => r.ReadElementContentAsObject(),
        ("Object", "named") => r.ReadElementContentAsObject(name, ns),
        ("String", "content") => r.ReadContentAsString(),
        ("String", "element") => r.ReadElementContentAsString(),
        ("String", "named") => r.ReadElementContentAsString(name, ns),
        ("Boolean", "content") => r.ReadContentAsBoolean(),
        ("Boolean", "element") => r.ReadElementContentAsBoolean(),
        ("Boolean", "named") => r.ReadElementContentAsBoolean(name, ns),
        ("DateTime", "content") => r.ReadContentAsDateTime(),
        ("DateTime", "element") => r.ReadElementContentAsDateTime(),
        ("DateTime", "named") => r.ReadElementContentAsDateTime(name, ns),
        ("DateTimeOffset", "content") => r.ReadContentAsDateTimeOffset(),
        ("Double", "content") => r.ReadContentAsDouble(),
        ("Double", "element") => r.ReadElementContentAsDouble(),
        ("Double", "named") => r.ReadElementContentAsDouble(name, ns),
        ("Float", "content") => r.ReadContentAsFloat(),
        ("Float", "element") => r.ReadElementContentAsFloat(),
        ("Float", "named") => r.ReadElementContentAsFloat(name, ns),
        ("Decimal", "content") => r.ReadContentAsDecimal(),
        ("Decimal", "element") => r.ReadElementContentAsDecimal(),
        ("Decimal", "named") => r.ReadElementContentAsDecimal(name, ns),
        ("Int", "content") => r.ReadContentAsInt(),
        ("Int", "element") => r.ReadElementContentAsInt(),
        ("Int", "named") => r.ReadElementContentAsInt(name, ns),
        ("Long", "content") => r.ReadContentAsLong(),
        ("Long", "element") => r.ReadElementContentAsLong(),
        ("Long", "named") => r.ReadElementContentAsLong(name, ns),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static void Position(CoreXmlReader reader, string route)
    {
        Assert.True(reader.ReadToFollowing("value", "urn:values"));
        if (string.Equals(route, "content", StringComparison.Ordinal)) Assert.True(reader.Read());
    }

    private static object Read(CoreXmlReader r, string type, string route, string name = "value", string ns = "urn:values") => (type, route) switch
    {
        ("Object", "content") => r.ReadContentAsObject(),
        ("Object", "element") => r.ReadElementContentAsObject(),
        ("Object", "named") => r.ReadElementContentAsObject(name, ns),
        ("String", "content") => r.ReadContentAsString(),
        ("String", "element") => r.ReadElementContentAsString(),
        ("String", "named") => r.ReadElementContentAsString(name, ns),
        ("Boolean", "content") => r.ReadContentAsBoolean(),
        ("Boolean", "element") => r.ReadElementContentAsBoolean(),
        ("Boolean", "named") => r.ReadElementContentAsBoolean(name, ns),
        ("DateTime", "content") => r.ReadContentAsDateTime(),
        ("DateTime", "element") => r.ReadElementContentAsDateTime(),
        ("DateTime", "named") => r.ReadElementContentAsDateTime(name, ns),
        ("DateTimeOffset", "content") => r.ReadContentAsDateTimeOffset(),
        ("Double", "content") => r.ReadContentAsDouble(),
        ("Double", "element") => r.ReadElementContentAsDouble(),
        ("Double", "named") => r.ReadElementContentAsDouble(name, ns),
        ("Float", "content") => r.ReadContentAsFloat(),
        ("Float", "element") => r.ReadElementContentAsFloat(),
        ("Float", "named") => r.ReadElementContentAsFloat(name, ns),
        ("Decimal", "content") => r.ReadContentAsDecimal(),
        ("Decimal", "element") => r.ReadElementContentAsDecimal(),
        ("Decimal", "named") => r.ReadElementContentAsDecimal(name, ns),
        ("Int", "content") => r.ReadContentAsInt(),
        ("Int", "element") => r.ReadElementContentAsInt(),
        ("Int", "named") => r.ReadElementContentAsInt(name, ns),
        ("Long", "content") => r.ReadContentAsLong(),
        ("Long", "element") => r.ReadElementContentAsLong(),
        ("Long", "named") => r.ReadElementContentAsLong(name, ns),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static void EqualValue(object expected, object actual)
    {
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal(expected, actual);
        if (expected is double d) Assert.Equal(BitConverter.DoubleToInt64Bits(d), BitConverter.DoubleToInt64Bits((double)actual));
        if (expected is float f) Assert.Equal(BitConverter.SingleToInt32Bits(f), BitConverter.SingleToInt32Bits((float)actual));
        if (expected is DateTime date) Assert.Equal(date.Kind, ((DateTime)actual).Kind);
        if (expected is DateTimeOffset offset) Assert.Equal(offset.Offset, ((DateTimeOffset)actual).Offset);
    }

    private static (int Line, int Position) OwnedLocation(string xml, XmlReader native)
    {
        // These ordinary fixtures have unique lexical anchors. Assert the independent native
        // name-start coordinate before deriving the owned start-of-markup coordinate:
        // Element points at '<' (native minus 1), EndElement at '</' (minus 2).
        // Attribute name-start and Text start are identical on both readers.
        var (token, offset) = native.NodeType switch
        {
            XmlNodeType.Element => ("<" + native.Name, 1),
            XmlNodeType.EndElement => ("</" + native.Name, 2),
            XmlNodeType.Attribute => (native.Name + "=", 0),
            XmlNodeType.Text => (native.Value, 0),
            _ => throw new InvalidOperationException("No lexical location oracle for " + native.NodeType)
        };
        int index = xml.IndexOf(token, StringComparison.Ordinal);
        Assert.True(index >= 0);
        Assert.Equal(index, xml.LastIndexOf(token, StringComparison.Ordinal));
        int line = 1 + xml[..index].Count(c => c == '\n');
        int position = index - xml.LastIndexOf('\n', index);
        var location = Assert.IsAssignableFrom<IXmlLineInfo>(native);
        Assert.True(location.HasLineInfo());
        Assert.Equal(line, location.LineNumber);
        Assert.Equal(position + offset, location.LinePosition);
        return (location.LineNumber, location.LinePosition - offset);
    }

    private static void EqualDiagnostic(string xml, XmlReader native, Exception expected, Exception actual,
        string prefix, bool hasLocation = true)
    {
        var (line, position) = OwnedLocation(xml, native);
        var nativeLocation = (IXmlLineInfo)native;
        string nativeSuffix = hasLocation
            ? FormattableString.Invariant($" Line {nativeLocation.LineNumber}, position {nativeLocation.LinePosition}.") : "";
        string ownedSuffix = hasLocation
            ? FormattableString.Invariant($" Line {line}, position {position}.") : "";
        Assert.Equal(prefix + nativeSuffix, expected.Message);
        Assert.Equal(prefix + ownedSuffix, actual.Message);
        Assert.Equal(expected.InnerException?.GetType(), actual.InnerException?.GetType());
        if (expected is XmlException nativeError)
        {
            Assert.Equal(hasLocation ? nativeLocation.LineNumber : 0, nativeError.LineNumber);
            Assert.Equal(hasLocation ? nativeLocation.LinePosition : 0, nativeError.LinePosition);
        }
        if (actual is XmlProcessingException ownedError)
        {
            Assert.Equal(hasLocation ? line : 0, ownedError.LineNumber);
            Assert.Equal(hasLocation ? position : 0, ownedError.LinePosition);
        }
    }

    private static void EqualCursor(string xml, XmlReader expected, CoreXmlReader actual)
    {
        Assert.Equal(expected.NodeType.ToString(), actual.NodeType.ToString());
        Assert.Equal(expected.LocalName, actual.LocalName);
        Assert.Equal(expected.NamespaceURI, actual.NamespaceURI);
        Assert.Equal(expected.Depth, actual.Depth);
        Assert.Equal(expected.Value, actual.Value);
        Assert.Equal(expected.ReadState.ToString(), actual.ReadState.ToString());
        Assert.Equal(expected.EOF, actual.EOF);
        var (line, position) = OwnedLocation(xml, expected);
        Assert.Equal(line, actual.LineNumber);
        Assert.Equal(position, actual.LinePosition);
    }
}
