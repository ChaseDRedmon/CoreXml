using System.Globalization;
using System.Text;
using CoreXml;
using System.Xml;
using System.Xml.Schema;
using System.Xml.XPath;
using Xunit;
using XmlTools.Shared.HistoricalNativeReader;

namespace CoreXml.Tests;

public sealed class OwnedAsyncContentReaderTests
{
    // Native authority: dotnet/runtime b82454cad0aaaae3db2cf18fbf2cccc36e201ccc,
    // XmlReaderAsync.cs SHA256 9635d9c4d79421457136dd991ec837786dfaa60ee2282afe5276883129037141.
    // These fixtures exercise settled ordinary input; physical awaits/overlap and callbacks
    // belong to OwnedAsyncReaderOwnershipTests. No synchronous collector is the value oracle.
    public static IEnumerable<object[]> Methods()
    {
        yield return ["content-string"];
        yield return ["content-object"];
        yield return ["content-generic"];
        yield return ["element-string"];
        yield return ["element-object"];
        yield return ["element-generic"];
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public async Task Six_methods_collect_legal_mixed_content_and_finish_at_literal_cursors(string method)
    {
        const string xml = "<r>\n<value> \té<!--ordinary--><?join data?><![CDATA[& text]]>\n </value><after/></r>";
        await ForReaders(xml, async (actual, native) =>
        {
            await Position(actual, method); await Position(native, method);
            EqualValue(" \té& text\n ", await Read(native, method, typeof(string)));
            EqualValue(" \té& text\n ", await Read(actual, method, typeof(string)));
            EqualCursor(xml, native, actual);
            Assert.Equal(IsElement(method) ? CoreXmlNodeType.Element : CoreXmlNodeType.EndElement, actual.NodeType);
            Assert.Equal(IsElement(method) ? "after" : "value", actual.LocalName);
            if (!IsElement(method))
            {
                Assert.True(await actual.ReadAsync()); Assert.True(await native.ReadAsync());
                EqualCursor(xml, native, actual); Assert.Equal("after", actual.LocalName);
            }
        });
    }

    public static IEnumerable<object[]> Values()
    {
        yield return [typeof(bool), "1", true];
        yield return [typeof(int), " -42 ", -42];
        yield return [typeof(ulong), "+42.9", 42UL];
        yield return [typeof(decimal), "-1234.50", -1234.50m];
        yield return [typeof(double), "1.25E2", 125d];
        yield return [typeof(DateTime), "2024-02-29T12:34:56Z", new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Utc)];
        yield return [typeof(TimeSpan), "P1Y2M3DT4H5M6S", TimeSpan.FromDays(428) + new TimeSpan(0, 4, 5, 6)];
        yield return [typeof(Uri), " folder/item ", new Uri("folder/item", UriKind.Relative)];
        yield return [typeof(byte[]), " AQID BA== ", new byte[] { 1, 2, 3, 4 }];
        yield return [typeof(int[]), "4<!--join--><?join data?><![CDATA[2]]> 7", new[] { 42, 7 }];
        yield return [typeof(string[]), " one\t two\nthree ", new[] { "one", "two", "three" }];
        yield return [typeof(object), " ordinary &amp; é ", " ordinary & é "];
    }

    [Theory]
    [MemberData(nameof(Values))]
    public async Task Generic_async_conversion_has_independent_literal_types_and_values(Type type, string lexical, object expected)
    {
        string xml = Document(lexical);
        foreach (string method in new[] { "content-generic", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                EqualValue(expected, await Read(native, method, type));
                EqualValue(expected, await Read(actual, method, type));
                EqualCursor(xml, native, actual);
                Assert.Equal(IsElement(method) ? "after" : "value", actual.LocalName);
                Assert.Equal(IsElement(method) ? CoreXmlNodeType.Element : CoreXmlNodeType.EndElement, actual.NodeType);
            });
    }

    public static IEnumerable<object[]> Failures()
    {
        yield return [typeof(int), "ordinary", typeof(FormatException)];
        yield return [typeof(bool[]), "true ordinary", typeof(FormatException)];
        yield return [typeof(TimeSpan), " ordinary ", typeof(FormatException)];
        yield return [typeof(Uri), " ", typeof(FormatException)];
        yield return [typeof(Guid), "42", typeof(InvalidCastException)];
        yield return [typeof(int?), "42", typeof(InvalidCastException)];
        yield return [typeof(List<int>), "42", typeof(InvalidCastException)];
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Nonempty_conversion_wraps_only_Format_and_InvalidCast_without_finishing(Type type, string lexical, Type cause)
    {
        string xml = Document(lexical);
        foreach (string method in new[] { "content-generic", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                var expected = await Assert.ThrowsAsync<XmlException>(() => Read(native, method, type));
                var error = await Assert.ThrowsAsync<XmlProcessingException>(() => Read(actual, method, type));
                Assert.Equal(cause, expected.InnerException!.GetType()); Assert.Equal(cause, error.InnerException!.GetType());
                if (cause == typeof(InvalidCastException))
                {
                    Assert.Equal(expected.InnerException.Message, error.InnerException.Message);
                    Assert.Equal($"Xml type 'List of xdt:untypedAtomic' does not support a conversion from Clr type 'String' to Clr type '{type.Name}'.", error.InnerException.Message);
                }
                else
                {
                    Assert.NotEmpty(error.InnerException.Message);
                    if (lexical.Trim().Length > 0)
                        Assert.DoesNotContain(lexical.Trim(), error.InnerException.Message, StringComparison.Ordinal);
                }
                Diagnostic(xml, native, expected, error, $"Content cannot be converted to the type {type}.");
                Assert.Null(error.SourceUri);
                EqualCursor(xml, native, actual);
                Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType); Assert.Equal("value", actual.LocalName);
                Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
                Assert.True(await actual.ReadAsync()); Assert.True(await native.ReadAsync());
                EqualCursor(xml, native, actual); Assert.Equal("after", actual.LocalName);
            });
    }

    [Theory]
    [InlineData(typeof(byte), "256")]
    [InlineData(typeof(int), "2147483648")]
    [InlineData(typeof(ulong), "-0.1")]
    [InlineData(typeof(TimeSpan), "P2147483648D")]
    public async Task Overflow_remains_raw_at_the_collected_end_cursor(Type type, string lexical)
    {
        string xml = Document(lexical);
        foreach (string method in new[] { "content-generic", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                var expected = await Assert.ThrowsAsync<OverflowException>(() => Read(native, method, type));
                var error = await Assert.ThrowsAsync<OverflowException>(() => Read(actual, method, type));
                Assert.NotEmpty(error.Message);
                Assert.DoesNotContain(lexical.Trim(), error.Message, StringComparison.Ordinal);
                Assert.Null(error.InnerException);
                EqualCursor(xml, native, actual);
                Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType); Assert.Equal("value", actual.LocalName);
            });
    }

    [Fact]
    public async Task Null_target_is_checked_after_nonempty_collection()
    {
        string xml = Document("ordinary");
        foreach (string method in new[] { "content-generic", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                var expected = await Assert.ThrowsAsync<ArgumentNullException>(() => Read(native, method, null!));
                var error = await Assert.ThrowsAsync<ArgumentNullException>(() => Read(actual, method, null!));
                Assert.Equal("destinationType", error.ParamName); Assert.Equal(expected.Message, error.Message);
                EqualCursor(xml, native, actual); Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType);
                Assert.Equal("value", actual.LocalName);
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Both_empty_spellings_advance_before_empty_values_or_raw_conversion(bool explicitClose)
    {
        string xml = explicitClose ? "<r>\n<value></value><after/></r>" : "<r>\n<value/><after/></r>";
        foreach (string method in new[] { "element-string", "element-object", "element-generic" })
        foreach (Type? type in string.Equals(method, "element-generic"
, StringComparison.Ordinal) ? new Type?[] { typeof(string), typeof(object), typeof(Uri), typeof(int[]), typeof(int), typeof(Guid), null }
            : new Type?[] { typeof(string) })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                object? nativeValue = null, actualValue = null;
                var expected = await Xunit.Record.ExceptionAsync(async () => { nativeValue = await Read(native, method, type!); });
                var error = await Xunit.Record.ExceptionAsync(async () => { actualValue = await Read(actual, method, type!); });
                Type? failure = type is null ? typeof(ArgumentNullException)
                    : type == typeof(int) ? typeof(FormatException) : type == typeof(Guid) ? typeof(InvalidCastException) : null;
                if (failure is not null)
                {
                    Assert.NotNull(expected); Assert.NotNull(error);
                    Assert.Equal(failure, expected.GetType()); Assert.Equal(failure, error.GetType());
                    if (failure != typeof(FormatException))
                        Assert.Equal(expected.Message, error.Message);
                    else
                        Assert.NotEmpty(error.Message);
                    Assert.Null(error.InnerException);
                }
                else
                {
                    Assert.Null(expected); Assert.Null(error);
                    object literal = type == typeof(Uri) ? new Uri("", UriKind.Relative)
                        : type == typeof(int[]) ? Array.Empty<int>() : string.Empty;
                    EqualValue(literal, nativeValue!); EqualValue(literal, actualValue!);
                }
                EqualCursor(xml, native, actual);
                Assert.Equal(CoreXmlNodeType.Element, actual.NodeType); Assert.Equal("after", actual.LocalName);
            });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Partial_chunks_leave_only_the_remainder_for_content_collection(bool attribute, bool attributeValue)
    {
        const string xml = "<r>\n<value a='12345'>67890</value><after/></r>";
        foreach (string method in new[] { "content-string", "content-object", "content-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, "element-string"); await Position(native, "element-string");
                if (attribute)
                {
                    Assert.True(actual.MoveToAttribute("a")); Assert.True(native.MoveToAttribute("a"));
                    if (attributeValue) { Assert.True(actual.ReadAttributeValue()); Assert.True(native.ReadAttributeValue()); }
                }
                else { Assert.True(await actual.ReadAsync()); Assert.True(await native.ReadAsync()); }
                var a = new char[2]; var n = new char[2];
                Assert.Equal(2, await actual.ReadValueChunkAsync(a, 0, 2));
                Assert.Equal(2, await native.ReadValueChunkAsync(n, 0, 2));
                Assert.Equal(attribute ? "12" : "67", new string(a)); Assert.Equal(new string(n), new string(a));
                EqualValue(attribute ? "345" : "890", await Read(native, method, typeof(string)));
                EqualValue(attribute ? "345" : "890", await Read(actual, method, typeof(string)));
                EqualCursorFields(native, actual);
                Assert.Equal(attribute ? (attributeValue ? CoreXmlNodeType.Text : CoreXmlNodeType.Attribute) : CoreXmlNodeType.EndElement, actual.NodeType);
                // Attribute-value text has a chunk-relative value, not a unique full lexical
                // anchor. Restore the owning element before the independent coordinate check.
                if (attribute) { Assert.True(actual.MoveToElement()); Assert.True(native.MoveToElement()); }
                EqualCursor(xml, native, actual);
            });
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public async Task Wrong_node_labels_are_the_pinned_synchronous_names_and_string_rejects_synchronously(string method)
    {
        string xml = Document("ordinary");
        await ForReaders(xml, async (actual, native) =>
        {
            // Content methods reject Element; element methods reject Text.
            await Position(actual, IsElement(method) ? "content-string" : "element-string");
            await Position(native, IsElement(method) ? "content-string" : "element-string");
            InvalidOperationException expected, error;
            if (string.Equals(method, "content-string", StringComparison.Ordinal))
            {
                Task<string>? nt = null, at = null;
                expected = Assert.IsType<InvalidOperationException>(Xunit.Record.Exception(() => { nt = native.ReadContentAsStringAsync(); }));
                error = Assert.IsType<InvalidOperationException>(Xunit.Record.Exception(() => { at = actual.ReadContentAsStringAsync(); }));
                Assert.Null(nt); Assert.Null(at);
            }
            else
            {
                Task? nt = null, at = null;
                Assert.Null(Xunit.Record.Exception(() => { nt = Invoke(native, method); }));
                Assert.Null(Xunit.Record.Exception(() => { at = Invoke(actual, method); }));
                Assert.NotNull(nt); Assert.NotNull(at);
                expected = await Assert.ThrowsAsync<InvalidOperationException>(() => nt);
                error = await Assert.ThrowsAsync<InvalidOperationException>(() => at);
            }
            string label = method switch
            {
                "content-string" => "ReadContentAsString", "content-object" => "ReadContentAsObject",
                "content-generic" => "ReadContentAs", "element-string" => "ReadElementContentAsString",
                "element-object" => "ReadElementContentAsObject", _ => "ReadElementContentAs"
            };
            string prefix = $"The {label} method is not supported on node type {actual.NodeType}.";
            if (!IsElement(method)) prefix += " If you want to read typed content of an element, use the ReadElementContentAs method.";
            var (line, position) = OwnedLocation(xml, native);
            var ni = (IXmlLineInfo)native;
            Assert.Equal(prefix + FormattableString.Invariant($" Line {ni.LineNumber}, position {ni.LinePosition}."), expected.Message);
            Assert.Equal(prefix + FormattableString.Invariant($" Line {line}, position {position}."), error.Message);
            Assert.DoesNotContain("Async", error.Message);
            EqualCursor(xml, native, actual); Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Immediate_and_later_child_shape_errors_keep_distinct_diagnostics(bool later)
    {
        string xml = Document(later ? "text<!--join--><?join data?><child/>" : "<child/>");
        foreach (string method in new[] { "element-string", "element-object", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                var expected = await Assert.ThrowsAsync<XmlException>(() => Read(native, method, typeof(string)));
                var error = await Assert.ThrowsAsync<XmlProcessingException>(() => Read(actual, method, typeof(string)));
                Assert.Null(expected.InnerException); Assert.Null(error.InnerException);
                if (later)
                {
                    Assert.Equal("'Element' is an invalid XmlNodeType.", expected.Message); Assert.Equal(expected.Message, error.Message);
                    Assert.Equal(0, expected.LineNumber); Assert.Equal(0, expected.LinePosition);
                    Assert.Equal(0, error.LineNumber); Assert.Equal(0, error.LinePosition);
                }
                else Diagnostic(xml, native, expected, error, "ReadElementContentAs() methods cannot be called on an element that has child elements.");
                Assert.Equal(later ? null : string.Empty, error.SourceUri);
                EqualCursor(xml, native, actual); Assert.Equal("child", actual.LocalName);
                Assert.Equal(CoreXmlNodeType.Element, actual.NodeType); Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
            });
    }

    [Fact]
    public async Task Comment_PI_and_whitespace_start_nodes_are_legal_content_collectors()
    {
        foreach (string leading in new[] { "<!--ordinary-->", "<?join data?>", " \n" })
        foreach (string method in new[] { "content-string", "content-object", "content-generic" })
        {
            string xml = Document(leading + "<![CDATA[42]]>");
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                object literal = string.Equals(leading, " \n", StringComparison.Ordinal) ? " \n42" : "42";
                EqualValue(literal, await Read(native, method, typeof(string)));
                EqualValue(literal, await Read(actual, method, typeof(string)));
                EqualCursor(xml, native, actual); Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType);
            });
        }
    }

    [Fact]
    public async Task Attribute_and_empty_end_content_are_passive_and_empty_conversion_is_wrapped()
    {
        foreach (bool attribute in new[] { false, true })
        foreach (string method in new[] { "content-string", "content-object", "content-generic" })
        {
            const string xml = "<r>\n<value a=''></value><after/></r>";
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, "element-string"); await Position(native, "element-string");
                if (attribute) { Assert.True(actual.MoveToAttribute("a")); Assert.True(native.MoveToAttribute("a")); }
                else { Assert.True(await actual.ReadAsync()); Assert.True(await native.ReadAsync()); }
                if (string.Equals(method, "content-generic", StringComparison.Ordinal))
                {
                    var expected = await Assert.ThrowsAsync<XmlException>(() => Read(native, method, typeof(int)));
                    var error = await Assert.ThrowsAsync<XmlProcessingException>(() => Read(actual, method, typeof(int)));
                    Assert.IsType<FormatException>(expected.InnerException); Assert.IsType<FormatException>(error.InnerException);
                    Diagnostic(xml, native, expected, error, "Content cannot be converted to the type System.Int32.");
                }
                else
                {
                    EqualValue(string.Empty, await Read(native, method, typeof(string)));
                    EqualValue(string.Empty, await Read(actual, method, typeof(string)));
                }
                EqualCursor(xml, native, actual);
                Assert.Equal(attribute ? CoreXmlNodeType.Attribute : CoreXmlNodeType.EndElement, actual.NodeType);
            });
        }
    }

    [Fact]
    public async Task MoveToContent_skips_misc_nodes_restores_attributes_and_observes_content_without_advancing()
    {
        const string xml = "<?xml version='1.0'?>\n<!--before--><?before data?><r a='x'> \n<!--inside--><?inside data?><![CDATA[value]]><after/></r>";
        await ForReaders(xml, async (actual, native) =>
        {
            Assert.Equal(XmlNodeType.Element, await native.MoveToContentAsync());
            Assert.Equal(CoreXmlNodeType.Element, await actual.MoveToContentAsync());
            EqualCursor(xml, native, actual); Assert.Equal("r", actual.LocalName);
            Assert.True(actual.MoveToAttribute("a")); Assert.True(native.MoveToAttribute("a"));
            Assert.Equal(CoreXmlNodeType.Element, await actual.MoveToContentAsync());
            Assert.Equal(XmlNodeType.Element, await native.MoveToContentAsync());
            EqualCursor(xml, native, actual); Assert.Equal("r", actual.LocalName);
            Assert.Equal(CoreXmlNodeType.Element, await actual.MoveToContentAsync());
            Assert.Equal(XmlNodeType.Element, await native.MoveToContentAsync());
            EqualCursor(xml, native, actual);
            Assert.True(await actual.ReadAsync()); Assert.True(await native.ReadAsync());
            Assert.Equal(CoreXmlNodeType.CDATA, await actual.MoveToContentAsync());
            Assert.Equal(XmlNodeType.CDATA, await native.MoveToContentAsync());
            EqualCursorFields(native, actual); Assert.Equal("value", actual.Value);
            Assert.Equal(CoreXmlNodeType.CDATA, await actual.MoveToContentAsync());
            Assert.Equal(XmlNodeType.CDATA, await native.MoveToContentAsync());
            Assert.Equal("value", actual.Value); EqualCursorFields(native, actual);
            Assert.True(await actual.ReadAsync()); Assert.True(await native.ReadAsync());
            EqualCursor(xml, native, actual); Assert.Equal("after", actual.LocalName);
            await actual.SkipAsync(); await native.SkipAsync();
            Assert.Equal(CoreXmlNodeType.EndElement, await actual.MoveToContentAsync());
            Assert.Equal(XmlNodeType.EndElement, await native.MoveToContentAsync());
            EqualCursor(xml, native, actual); Assert.Equal("r", actual.LocalName);
            Assert.False(await actual.ReadAsync()); Assert.False(await native.ReadAsync());
            Assert.Equal(CoreXmlNodeType.None, await actual.MoveToContentAsync());
            Assert.Equal(XmlNodeType.None, await native.MoveToContentAsync());
            EqualCursorFields(native, actual); Assert.True(actual.EOF);
        });
    }

    [Theory]
    [InlineData("element", "empty", XmlNodeType.Element)]
    [InlineData("attribute", "empty", XmlNodeType.Element)]
    [InlineData("empty", "after", XmlNodeType.Element)]
    [InlineData("text", "branch", XmlNodeType.EndElement)]
    [InlineData("end", "empty", XmlNodeType.Element)]
    public async Task Skip_handles_subtrees_attributes_empty_elements_and_single_nodes(string start, string endName, XmlNodeType endKind)
    {
        const string xml = "<r>\n<branch a='x'><leaf/>tail</branch><empty/><after/></r>";
        await ForReaders(xml, async (actual, native) =>
        {
            await Seek(actual, string.Equals(start, "empty", StringComparison.Ordinal) ? "empty" : "branch");
            if (string.Equals(start, "attribute", StringComparison.Ordinal)) Assert.True(actual.MoveToAttribute("a"));
            if (start is "text" or "end")
            {
                Assert.True(await actual.ReadAsync()); Assert.Equal("leaf", actual.LocalName);
                Assert.True(await actual.ReadAsync()); Assert.Equal("tail", actual.Value);
                if (string.Equals(start, "end", StringComparison.Ordinal)) Assert.True(await actual.ReadAsync());
            }
            await actual.SkipAsync();
            await Seek(native, string.Equals(start, "empty", StringComparison.Ordinal) ? "empty" : "branch");
            if (string.Equals(start, "attribute", StringComparison.Ordinal)) Assert.True(native.MoveToAttribute("a"));
            if (start is "text" or "end")
            {
                Assert.True(await native.ReadAsync()); Assert.Equal("leaf", native.LocalName);
                Assert.True(await native.ReadAsync()); Assert.Equal("tail", native.Value);
                if (string.Equals(start, "end", StringComparison.Ordinal)) Assert.True(await native.ReadAsync());
            }
            await native.SkipAsync();
            EqualCursor(xml, native, actual);
            Assert.Equal((CoreXmlNodeType)endKind, actual.NodeType); Assert.Equal(endName, actual.LocalName);
        });
    }

    [Fact]
    public async Task Skip_is_a_no_op_before_read_after_EOF_and_after_close()
    {
        const string xml = "<r/>";
        await ForReaders(xml, async (actual, native) =>
        {
            await actual.SkipAsync(); await native.SkipAsync();
            EqualCursorFields(native, actual); Assert.Equal(CoreXmlReadState.Initial, actual.ReadState);
            Assert.True(await actual.ReadAsync()); Assert.True(await native.ReadAsync());
            EqualCursor(xml, native, actual);
            await actual.SkipAsync(); await native.SkipAsync();
            EqualCursorFields(native, actual); Assert.True(actual.EOF);
            await actual.SkipAsync(); await native.SkipAsync();
            EqualCursorFields(native, actual); Assert.Equal(CoreXmlReadState.EndOfFile, actual.ReadState);
            actual.Close(); native.Close();
            await actual.SkipAsync(); await native.SkipAsync();
            EqualCursorFields(native, actual); Assert.Equal(CoreXmlReadState.Closed, actual.ReadState);
        });
    }

    [Theory]
    [InlineData(typeof(XmlAtomicValue))]
    [InlineData(typeof(XPathItem))]
    [InlineData(typeof(XmlAtomicValue[]))]
    [InlineData(typeof(XPathItem[]))]
    public async Task Explicit_framework_value_targets_remain_framework_values(Type type)
    {
        string xml = Document("one two");
        foreach (string method in new[] { "content-generic", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                // Original framework targets remain native positives, not owned conversions.
                using var nativeControl = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { Async = true, CloseInput = true });
                await Position(nativeControl, method);
                object expected = await Read(native, method, type), value = await Read(nativeControl, method, type);
                Assert.Equal(expected.GetType(), value.GetType());
                var literals = type.IsArray ? new[] { "one", "two" } : new[] { "one two" };
                var expectedItems = expected is Array na ? na.Cast<XPathItem>().ToArray() : new[] { Assert.IsAssignableFrom<XPathItem>(expected) };
                var items = value is Array aa ? aa.Cast<XPathItem>().ToArray() : new[] { Assert.IsAssignableFrom<XPathItem>(value) };
                Assert.Equal(literals, expectedItems.Select(x => x.Value), StringComparer.Ordinal); Assert.Equal(literals, items.Select(x => x.Value), StringComparer.Ordinal);
                foreach (var item in expectedItems.Concat(items))
                {
                    Assert.IsType<XmlAtomicValue>(item); Assert.Equal(typeof(string), item.ValueType); Assert.False(item.IsNode);
                }
                EqualNativeCursor(native, nativeControl);
                Assert.Equal(IsElement(method) ? "after" : "value", nativeControl.LocalName);
                Assert.Equal(IsElement(method) ? XmlNodeType.Element : XmlNodeType.EndElement, nativeControl.NodeType);
                Assert.Equal(ReadState.Interactive, nativeControl.ReadState);

                var error = await Assert.ThrowsAsync<XmlProcessingException>(() => Read(actual, method, type));
                AssertUnsupported(type, actual, error);
                Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType); Assert.Equal("value", actual.LocalName);
                Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
                if (!IsElement(method)) EqualCursor(xml, native, actual);
                else
                {
                    int index = xml.IndexOf("</value>", StringComparison.Ordinal);
                    Assert.Equal(1 + xml[..index].Count(c => c == '\n'), actual.LineNumber);
                    Assert.Equal(index - xml.LastIndexOf('\n', index), actual.LinePosition);
                    Assert.True(await actual.ReadAsync()); EqualCursor(xml, native, actual);
                }
            });
    }

    [Theory]
    [InlineData(typeof(XPathNavigator))]
    [InlineData(typeof(XPathNavigator[]))]
    public async Task Nonempty_framework_navigator_errors_keep_native_exception_contract(Type type)
    {
        string xml = Document("ordinary");
        foreach (string method in new[] { "content-generic", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                var expected = await Assert.ThrowsAsync<XmlException>(() => Read(native, method, type));
                using var nativeControl = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { Async = true, CloseInput = true });
                await Position(nativeControl, method);
                var nativeError = await Assert.ThrowsAsync<XmlException>(() => Read(nativeControl, method, type));
                Assert.IsType<InvalidCastException>(expected.InnerException);
                Assert.IsType<InvalidCastException>(nativeError.InnerException);
                Assert.Equal(expected.InnerException!.Message, nativeError.InnerException!.Message);
                Assert.Equal(expected.Message, nativeError.Message);
                Assert.Equal((expected.LineNumber, expected.LinePosition), (nativeError.LineNumber, nativeError.LinePosition));
                EqualNativeCursor(native, nativeControl);
                var nativeLocation = (IXmlLineInfo)native;
                Assert.Equal($"Content cannot be converted to the type {type}." + FormattableString.Invariant($" Line {nativeLocation.LineNumber}, position {nativeLocation.LinePosition}."), expected.Message);

                var error = await Assert.ThrowsAsync<XmlProcessingException>(() => Read(actual, method, type));
                AssertUnsupported(type, actual, error);
                var (line, position) = OwnedLocation(xml, native);
                Assert.Equal(line, error.LineNumber); Assert.Equal(position, error.LinePosition);
                Assert.Equal($"Content cannot be converted to the type {type}." + FormattableString.Invariant($" Line {line}, position {position}."), error.Message);
                EqualCursor(xml, native, actual); Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType);
            });
    }

    [Fact]
    public async Task Private_and_injected_controls_keep_framework_conversion_and_shape_exceptions()
    {
        foreach (bool privateCandidate in new[] { false, true })
        foreach (bool child in new[] { false, true })
        {
            string xml = Document(child ? "<child/>" : "ordinary");
            using var input = new StringReader(xml);
            // Private candidate collectors are owned. Injected compatibility still
            // delegates to the actual framework guard, including its async refusal.
            using CoreXmlReader control = privateCandidate
                ? new XmlSerializerOptions().CreateCandidateReader(input)
                : new FrameworkNativeReaderAdapter(new FrameworkNativeReaderGuard(XmlReader.Create(input, new XmlReaderSettings { Async = true }), 64));
            using var native = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { Async = true, CloseInput = true });
            await Position(native, "element-generic");
            var expected = await Assert.ThrowsAsync<XmlException>(() => native.ReadElementContentAsAsync(typeof(int), null!));
            if (child) Assert.Null(expected.InnerException);
            else Assert.IsType<FormatException>(expected.InnerException);

            if (!privateCandidate)
            {
                // The existing injected facade has no awaited Read implementation, even
                // when the underlying native reader supports async. Do not promote it.
                await Assert.ThrowsAsync<NotImplementedException>(() => Position(control, "element-generic"));
                Assert.Equal(CoreXmlReadState.Initial, control.ReadState);
                Assert.True(control.ReadToFollowing("value"));
                await Assert.ThrowsAsync<NotImplementedException>(() => control.ReadElementContentAsAsync(typeof(int), null!));
                Assert.Equal(CoreXmlReadState.Interactive, control.ReadState);
                Assert.Equal(CoreXmlNodeType.Element, control.NodeType);
                Assert.Equal("value", control.LocalName);
                continue;
            }

            await Position(control, "element-generic");
            var error = await Assert.ThrowsAsync<XmlProcessingException>(() => control.ReadElementContentAsAsync(typeof(int), null!));
            if (child) Assert.Null(error.InnerException);
            else Assert.IsType<FormatException>(error.InnerException);
            EqualCursorFields(native, control);
            Assert.Equal(child ? CoreXmlNodeType.Element : CoreXmlNodeType.EndElement, control.NodeType);
            Assert.Equal(child ? "child" : "value", control.LocalName);
            var (line, position) = OwnedLocation(xml, native);
            string prefix = child ? "ReadElementContentAs() methods cannot be called on an element that has child elements."
                : "Content cannot be converted to the type System.Int32.";
            Assert.Equal(prefix + FormattableString.Invariant($" Line {line}, position {position}."), error.Message);
            Assert.Equal(line, error.LineNumber); Assert.Equal(position, error.LinePosition);
            Assert.Equal(child ? string.Empty : null, error.SourceUri);
            EqualCursor(xml, native, control);
            Assert.Equal(CoreXmlReadState.Interactive, control.ReadState);
        }
    }

    private static void AssertUnsupported(Type type, CoreXmlReader reader, XmlProcessingException error)
    {
        var cause = Assert.IsType<InvalidCastException>(error.InnerException);
        Assert.Equal($"Xml type 'List of xdt:untypedAtomic' does not support a conversion from Clr type 'String' to Clr type '{type.Name}'.", cause.Message);
        Assert.Null(cause.InnerException);
        Assert.Equal($"Content cannot be converted to the type {type}." + FormattableString.Invariant($" Line {reader.LineNumber}, position {reader.LinePosition}."), error.Message);
        Assert.Equal(reader.LineNumber, error.LineNumber); Assert.Equal(reader.LinePosition, error.LinePosition);
        Assert.Null(error.SourceUri);
    }

    private static void EqualNativeCursor(XmlReader expected, XmlReader actual)
    {
        Assert.Equal((expected.NodeType, expected.Name, expected.NamespaceURI, expected.Depth, expected.Value, expected.ReadState, expected.EOF, expected.IsEmptyElement),
            (actual.NodeType, actual.Name, actual.NamespaceURI, actual.Depth, actual.Value, actual.ReadState, actual.EOF, actual.IsEmptyElement));
        var expectedLocation = Assert.IsAssignableFrom<IXmlLineInfo>(expected);
        var actualLocation = Assert.IsAssignableFrom<IXmlLineInfo>(actual);
        Assert.True(expectedLocation.HasLineInfo()); Assert.True(actualLocation.HasLineInfo());
        Assert.Equal((expectedLocation.LineNumber, expectedLocation.LinePosition), (actualLocation.LineNumber, actualLocation.LinePosition));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Awaited_subtree_typed_value_and_close_or_drain_preserve_parent_boundary(bool drain)
    {
        const string xml = "<doc><sub><value>4<![CDATA[2]]></value><tail/></sub><after/></doc>";
        await ForReaders(xml, async (parent, nativeParent) =>
        {
            await Seek(parent, "sub"); await Seek(nativeParent, "sub");
            using var actual = parent.ReadSubtree();
            using var native = nativeParent.ReadSubtree();
            Assert.Equal(CoreXmlReadState.Initial, actual.ReadState);
            EqualCursorFields(native, actual);
            Assert.True(await actual.ReadAsync()); Assert.True(await native.ReadAsync());
            EqualCursorFields(native, actual);
            Assert.Equal((CoreXmlNodeType.Element, "sub", 0), (actual.NodeType, actual.Name, actual.Depth));
            await Seek(actual, "value"); await Seek(native, "value");
            EqualCursorFields(native, actual);
            Assert.Equal(1, actual.Depth);
            EqualValue(42, await Read(native, "element-generic", typeof(int)));
            EqualValue(42, await Read(actual, "element-generic", typeof(int)));
            EqualCursorFields(native, actual);
            Assert.Equal((CoreXmlNodeType.Element, "tail", 1), (actual.NodeType, actual.Name, actual.Depth));
            if (drain)
            {
                Assert.True(await actual.ReadAsync()); Assert.True(await native.ReadAsync());
                EqualCursorFields(native, actual);
                Assert.Equal((CoreXmlNodeType.EndElement, "sub", 0), (actual.NodeType, actual.Name, actual.Depth));
                Assert.False(await actual.ReadAsync()); Assert.False(await native.ReadAsync());
                EqualCursorFields(native, actual);
                Assert.True(actual.EOF); Assert.Equal(CoreXmlReadState.EndOfFile, actual.ReadState);
                Assert.Equal(CoreXmlNodeType.None, actual.NodeType);
            }
            // Close is synchronous, including after awaited typed collection.
            actual.Close(); native.Close();
            Assert.Equal(CoreXmlReadState.Closed, actual.ReadState);
            Assert.Equal(ReadState.Closed, native.ReadState);
            EqualCursor(xml, nativeParent, parent);
            Assert.Equal((CoreXmlNodeType.EndElement, "sub", 1), (parent.NodeType, parent.Name, parent.Depth));
            Assert.True(await parent.ReadAsync()); Assert.True(await nativeParent.ReadAsync());
            EqualCursor(xml, nativeParent, parent);
            Assert.Equal((CoreXmlNodeType.Element, "after", 1), (parent.NodeType, parent.Name, parent.Depth));
        });
    }

    private static string Document(string lexical) => $"<r>\n<value>{lexical}</value><after/></r>";
    private static bool IsElement(string method) => method.StartsWith("element-", StringComparison.Ordinal);

    private static async Task Position(CoreXmlReader reader, string method)
    {
        await Seek(reader, "value");
        if (!IsElement(method)) Assert.True(await reader.ReadAsync());
    }

    private static async Task Position(XmlReader reader, string method)
    {
        await Seek(reader, "value");
        if (!IsElement(method)) Assert.True(await reader.ReadAsync());
    }

    private static async Task Seek(CoreXmlReader reader, string name)
    {
        while (await reader.ReadAsync())
            if (reader.NodeType == CoreXmlNodeType.Element && string.Equals(reader.LocalName, name, StringComparison.Ordinal)) return;
        Assert.Fail("Missing ordinary fixture element " + name);
    }

    private static async Task Seek(XmlReader reader, string name)
    {
        while (await reader.ReadAsync())
            if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, name, StringComparison.Ordinal)) return;
        Assert.Fail("Missing ordinary fixture element " + name);
    }

    // Do not insert an async wrapper here: wrong-node tests observe call-vs-task timing.
    private static Task Invoke(CoreXmlReader reader, string method) => method switch
    {
        "content-string" => reader.ReadContentAsStringAsync(),
        "content-object" => reader.ReadContentAsObjectAsync(),
        "content-generic" => reader.ReadContentAsAsync(typeof(string), null),
        "element-string" => reader.ReadElementContentAsStringAsync(),
        "element-object" => reader.ReadElementContentAsObjectAsync(),
        "element-generic" => reader.ReadElementContentAsAsync(typeof(string), null!),
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    private static Task Invoke(XmlReader reader, string method) => method switch
    {
        "content-string" => reader.ReadContentAsStringAsync(),
        "content-object" => reader.ReadContentAsObjectAsync(),
        "content-generic" => reader.ReadContentAsAsync(typeof(string), null),
        "element-string" => reader.ReadElementContentAsStringAsync(),
        "element-object" => reader.ReadElementContentAsObjectAsync(),
        "element-generic" => reader.ReadElementContentAsAsync(typeof(string), null!),
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    private static async Task<object> Read(CoreXmlReader reader, string method, Type type) => method switch
    {
        "content-string" => await reader.ReadContentAsStringAsync(),
        "content-object" => await reader.ReadContentAsObjectAsync(),
        "content-generic" => await reader.ReadContentAsAsync(type, null),
        "element-string" => await reader.ReadElementContentAsStringAsync(),
        "element-object" => await reader.ReadElementContentAsObjectAsync(),
        "element-generic" => await reader.ReadElementContentAsAsync(type, null!),
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    private static async Task<object> Read(XmlReader reader, string method, Type type) => method switch
    {
        "content-string" => await reader.ReadContentAsStringAsync(),
        "content-object" => await reader.ReadContentAsObjectAsync(),
        "content-generic" => await reader.ReadContentAsAsync(type, null),
        "element-string" => await reader.ReadElementContentAsStringAsync(),
        "element-object" => await reader.ReadElementContentAsObjectAsync(),
        "element-generic" => await reader.ReadElementContentAsAsync(type, null!),
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    private static async Task ForReaders(string xml, Func<CoreXmlReader, XmlReader, Task> check)
    {
        var culture = CultureInfo.CurrentCulture; var uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
            foreach (bool bytes in new[] { false, true })
            {
                using var text = new StringReader(xml);
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                var options = new XmlSerializerOptions { XmlEdition = edition };
                using var actual = bytes ? options.CreateReader(stream) : options.CreateReader(text);
                using var native = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
                {
                    Async = true, CloseInput = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null
                });
                await check(actual, native);
                Assert.True(stream.CanRead);
            }
        }
        finally { CultureInfo.CurrentCulture = culture; CultureInfo.CurrentUICulture = uiCulture; }
    }

    private static void EqualValue(object expected, object actual)
    {
        Assert.Equal(expected.GetType(), actual.GetType());
        if (expected is Array values)
        {
            var array = Assert.IsAssignableFrom<Array>(actual);
            Assert.Equal(1, array.Rank); Assert.Equal(values.Length, array.Length);
            for (int i = 0; i < values.Length; i++) EqualValue(values.GetValue(i)!, array.GetValue(i)!);
        }
        else Assert.Equal(expected, actual);
        if (expected is DateTime date) Assert.Equal(date.Kind, ((DateTime)actual).Kind);
        if (expected is Uri uri)
        {
            Assert.Equal(uri.IsAbsoluteUri, ((Uri)actual).IsAbsoluteUri);
            Assert.Equal(uri.OriginalString, ((Uri)actual).OriginalString);
        }
    }

    private static void EqualCursorFields(XmlReader native, CoreXmlReader actual)
    {
        Assert.Equal((CoreXmlNodeType)native.NodeType, actual.NodeType); Assert.Equal(native.Name, actual.Name);
        Assert.Equal(native.NamespaceURI, actual.NamespaceURI); Assert.Equal(native.Depth, actual.Depth);
        Assert.Equal(native.Value, actual.Value); Assert.Equal((CoreXmlReadState)native.ReadState, actual.ReadState);
        Assert.Equal(native.EOF, actual.EOF); Assert.Equal(native.IsEmptyElement, actual.IsEmptyElement);
    }

    private static (int Line, int Position) OwnedLocation(string xml, XmlReader native)
    {
        // Independent lexical anchors from OwnedGenericValueReaderTests: native element
        // coordinates point at the name, while the owned cursor points at markup start.
        var (token, offset) = native.NodeType switch
        {
            XmlNodeType.Element => ("<" + native.Name, 1),
            XmlNodeType.EndElement => ("</" + native.Name, 2),
            XmlNodeType.Attribute => (native.Name + "=", 0),
            XmlNodeType.Text => (native.Value, 0),
            _ => throw new InvalidOperationException("No lexical location oracle for " + native.NodeType)
        };
        int index = xml.IndexOf(token, StringComparison.Ordinal);
        Assert.True(index >= 0); Assert.Equal(index, xml.LastIndexOf(token, StringComparison.Ordinal));
        int line = 1 + xml[..index].Count(c => c == '\n');
        int position = index - xml.LastIndexOf('\n', index);
        var location = Assert.IsAssignableFrom<IXmlLineInfo>(native);
        Assert.True(location.HasLineInfo());
        Assert.Equal(line, location.LineNumber); Assert.Equal(position + offset, location.LinePosition);
        return (line, position);
    }

    private static void EqualCursor(string xml, XmlReader native, CoreXmlReader actual)
    {
        EqualCursorFields(native, actual);
        var (line, position) = OwnedLocation(xml, native);
        Assert.Equal(line, actual.LineNumber); Assert.Equal(position, actual.LinePosition);
    }

    private static void Diagnostic(string xml, XmlReader native, XmlException expected, XmlProcessingException actual, string prefix)
    {
        var (line, position) = OwnedLocation(xml, native);
        var location = (IXmlLineInfo)native;
        Assert.Equal(prefix + FormattableString.Invariant($" Line {location.LineNumber}, position {location.LinePosition}."), expected.Message);
        Assert.Equal(prefix + FormattableString.Invariant($" Line {line}, position {position}."), actual.Message);
        Assert.Equal(location.LineNumber, expected.LineNumber); Assert.Equal(location.LinePosition, expected.LinePosition);
        Assert.Equal(line, actual.LineNumber); Assert.Equal(position, actual.LinePosition);
    }
}
