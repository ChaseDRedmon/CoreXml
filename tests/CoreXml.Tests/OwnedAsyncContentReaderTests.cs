using System.Globalization;
using System.Text;
using CoreXml;
using System.Xml;
using System.Xml.Schema;
using System.Xml.XPath;
using XmlTools.Shared.HistoricalNativeReader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
    [TestCaseSource(nameof(Methods))]
    public async Task Six_methods_collect_legal_mixed_content_and_finish_at_literal_cursors(string method)
    {
        const string xml = "<r>\n<value> \té<!--ordinary--><?join data?><![CDATA[& text]]>\n </value><after/></r>";
        await ForReaders(xml, async (actual, native) =>
        {
            await Position(actual, method); await Position(native, method);
            EqualValue(" \té& text\n ", await Read(native, method, typeof(string)));
            EqualValue(" \té& text\n ", await Read(actual, method, typeof(string)));
            EqualCursor(xml, native, actual);
            actual.NodeType.ShouldBe(IsElement(method) ? CoreXmlNodeType.Element : CoreXmlNodeType.EndElement);
            actual.LocalName.ShouldBe(IsElement(method) ? "after" : "value");
            if (!IsElement(method))
            {
                (await actual.ReadAsync()).ShouldBeTrue(); (await native.ReadAsync()).ShouldBeTrue();
                EqualCursor(xml, native, actual); actual.LocalName.ShouldBe("after");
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
    [TestCaseSource(nameof(Values))]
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
                actual.LocalName.ShouldBe(IsElement(method) ? "after" : "value");
                actual.NodeType.ShouldBe(IsElement(method) ? CoreXmlNodeType.Element : CoreXmlNodeType.EndElement);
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
    [TestCaseSource(nameof(Failures))]
    public async Task Nonempty_conversion_wraps_only_Format_and_InvalidCast_without_finishing(Type type, string lexical, Type cause)
    {
        string xml = Document(lexical);
        foreach (string method in new[] { "content-generic", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                var expected = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlException>(() => Read(native, method, type));
                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Read(actual, method, type));
                expected.InnerException!.GetType().ShouldBe(cause); error.InnerException!.GetType().ShouldBe(cause);
                if (cause == typeof(InvalidCastException))
                {
                    error.InnerException.Message.ShouldBe(expected.InnerException.Message);
                    error.InnerException.Message.ShouldBe($"Xml type 'List of xdt:untypedAtomic' does not support a conversion from Clr type 'String' to Clr type '{type.Name}'.");
                }
                else
                {
                    error.InnerException.Message.ShouldNotBeEmpty();
                    if (lexical.Trim().Length > 0)
                        error.InnerException.Message.ShouldNotContain(lexical.Trim(),Shouldly.Case.Sensitive);
                }
                Diagnostic(xml, native, expected, error, $"Content cannot be converted to the type {type}.");
                error.SourceUri.ShouldBeNull();
                EqualCursor(xml, native, actual);
                actual.NodeType.ShouldBe(CoreXmlNodeType.EndElement); actual.LocalName.ShouldBe("value");
                actual.ReadState.ShouldBe(CoreXmlReadState.Interactive);
                (await actual.ReadAsync()).ShouldBeTrue(); (await native.ReadAsync()).ShouldBeTrue();
                EqualCursor(xml, native, actual); actual.LocalName.ShouldBe("after");
            });
    }
    [TestCase(typeof(byte),"256")]
    [TestCase(typeof(int),"2147483648")]
    [TestCase(typeof(ulong),"-0.1")]
    [TestCase(typeof(TimeSpan),"P2147483648D")]
    public async Task Overflow_remains_raw_at_the_collected_end_cursor(Type type, string lexical)
    {
        string xml = Document(lexical);
        foreach (string method in new[] { "content-generic", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                var expected = await ShouldlyTestExtensions.ShouldThrowExactAsync<OverflowException>(() => Read(native, method, type));
                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<OverflowException>(() => Read(actual, method, type));
                error.Message.ShouldNotBeEmpty();
                error.Message.ShouldNotContain(lexical.Trim(),Shouldly.Case.Sensitive);
                error.InnerException.ShouldBeNull();
                EqualCursor(xml, native, actual);
                actual.NodeType.ShouldBe(CoreXmlNodeType.EndElement); actual.LocalName.ShouldBe("value");
            });
    }

    [Test]
    public async Task Null_target_is_checked_after_nonempty_collection()
    {
        string xml = Document("ordinary");
        foreach (string method in new[] { "content-generic", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                var expected = await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentNullException>(() => Read(native, method, null!));
                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentNullException>(() => Read(actual, method, null!));
                error.ParamName.ShouldBe("destinationType"); error.Message.ShouldBe(expected.Message);
                EqualCursor(xml, native, actual); actual.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
                actual.LocalName.ShouldBe("value");
            });
    }
    [TestCase(false)]
    [TestCase(true)]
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
                var expected = await TestRecord.ExceptionAsync(async () => { nativeValue = await Read(native, method, type!); });
                var error = await TestRecord.ExceptionAsync(async () => { actualValue = await Read(actual, method, type!); });
                Type? failure = type is null ? typeof(ArgumentNullException)
                    : type == typeof(int) ? typeof(FormatException) : type == typeof(Guid) ? typeof(InvalidCastException) : null;
                if (failure is not null)
                {
                    expected.ShouldNotBeNull(); error.ShouldNotBeNull();
                    expected.GetType().ShouldBe(failure); error.GetType().ShouldBe(failure);
                    if (failure != typeof(FormatException))
                        error.Message.ShouldBe(expected.Message);
                    else
                        error.Message.ShouldNotBeEmpty();
                    error.InnerException.ShouldBeNull();
                }
                else
                {
                    expected.ShouldBeNull(); error.ShouldBeNull();
                    object literal = type == typeof(Uri) ? new Uri("", UriKind.Relative)
                        : type == typeof(int[]) ? Array.Empty<int>() : string.Empty;
                    EqualValue(literal, nativeValue!); EqualValue(literal, actualValue!);
                }
                EqualCursor(xml, native, actual);
                actual.NodeType.ShouldBe(CoreXmlNodeType.Element); actual.LocalName.ShouldBe("after");
            });
    }
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public async Task Partial_chunks_leave_only_the_remainder_for_content_collection(bool attribute, bool attributeValue)
    {
        const string xml = "<r>\n<value a='12345'>67890</value><after/></r>";
        foreach (string method in new[] { "content-string", "content-object", "content-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, "element-string"); await Position(native, "element-string");
                if (attribute)
                {
                    actual.MoveToAttribute("a").ShouldBeTrue(); native.MoveToAttribute("a").ShouldBeTrue();
                    if (attributeValue) { actual.ReadAttributeValue().ShouldBeTrue(); native.ReadAttributeValue().ShouldBeTrue(); }
                }
                else { (await actual.ReadAsync()).ShouldBeTrue(); (await native.ReadAsync()).ShouldBeTrue(); }
                var a = new char[2]; var n = new char[2];
                (await actual.ReadValueChunkAsync(a, 0, 2)).ShouldBe(2);
                (await native.ReadValueChunkAsync(n, 0, 2)).ShouldBe(2);
                new string(a).ShouldBe(attribute ? "12" : "67"); new string(a).ShouldBe(new string(n));
                EqualValue(attribute ? "345" : "890", await Read(native, method, typeof(string)));
                EqualValue(attribute ? "345" : "890", await Read(actual, method, typeof(string)));
                EqualCursorFields(native, actual);
                actual.NodeType.ShouldBe(attribute ? (attributeValue ? CoreXmlNodeType.Text : CoreXmlNodeType.Attribute) : CoreXmlNodeType.EndElement);
                // Attribute-value text has a chunk-relative value, not a unique full lexical
                // anchor. Restore the owning element before the independent coordinate check.
                if (attribute) { actual.MoveToElement().ShouldBeTrue(); native.MoveToElement().ShouldBeTrue(); }
                EqualCursor(xml, native, actual);
            });
    }
    [TestCaseSource(nameof(Methods))]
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
                expected = TestRecord.Exception(() => { nt = native.ReadContentAsStringAsync(); }).ShouldBeOfType<InvalidOperationException>();
                error = TestRecord.Exception(() => { at = actual.ReadContentAsStringAsync(); }).ShouldBeOfType<InvalidOperationException>();
                nt.ShouldBeNull(); at.ShouldBeNull();
            }
            else
            {
                Task? nt = null, at = null;
                TestRecord.Exception(() => { nt = Invoke(native, method); }).ShouldBeNull();
                TestRecord.Exception(() => { at = Invoke(actual, method); }).ShouldBeNull();
                _ = nt.ShouldNotBeNull(); _ = at.ShouldNotBeNull();
                expected = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => nt);
                error = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => at);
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
            expected.Message.ShouldBe(prefix + FormattableString.Invariant($" Line {ni.LineNumber}, position {ni.LinePosition}."));
            error.Message.ShouldBe(prefix + FormattableString.Invariant($" Line {line}, position {position}."));
            error.Message.ShouldNotContain("Async",Shouldly.Case.Sensitive);
            EqualCursor(xml, native, actual); actual.ReadState.ShouldBe(CoreXmlReadState.Interactive);
        });
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Immediate_and_later_child_shape_errors_keep_distinct_diagnostics(bool later)
    {
        string xml = Document(later ? "text<!--join--><?join data?><child/>" : "<child/>");
        foreach (string method in new[] { "element-string", "element-object", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                var expected = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlException>(() => Read(native, method, typeof(string)));
                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Read(actual, method, typeof(string)));
                expected.InnerException.ShouldBeNull(); error.InnerException.ShouldBeNull();
                if (later)
                {
                    expected.Message.ShouldBe("'Element' is an invalid XmlNodeType."); error.Message.ShouldBe(expected.Message);
                    expected.LineNumber.ShouldBe(0); expected.LinePosition.ShouldBe(0);
                    error.LineNumber.ShouldBe(0); error.LinePosition.ShouldBe(0);
                }
                else Diagnostic(xml, native, expected, error, "ReadElementContentAs() methods cannot be called on an element that has child elements.");
                error.SourceUri.ShouldBe(later ? null : string.Empty);
                EqualCursor(xml, native, actual); actual.LocalName.ShouldBe("child");
                actual.NodeType.ShouldBe(CoreXmlNodeType.Element); actual.ReadState.ShouldBe(CoreXmlReadState.Interactive);
            });
    }

    [Test]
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
                EqualCursor(xml, native, actual); actual.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            });
        }
    }

    [Test]
    public async Task Attribute_and_empty_end_content_are_passive_and_empty_conversion_is_wrapped()
    {
        foreach (bool attribute in new[] { false, true })
        foreach (string method in new[] { "content-string", "content-object", "content-generic" })
        {
            const string xml = "<r>\n<value a=''></value><after/></r>";
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, "element-string"); await Position(native, "element-string");
                if (attribute) { actual.MoveToAttribute("a").ShouldBeTrue(); native.MoveToAttribute("a").ShouldBeTrue(); }
                else { (await actual.ReadAsync()).ShouldBeTrue(); (await native.ReadAsync()).ShouldBeTrue(); }
                if (string.Equals(method, "content-generic", StringComparison.Ordinal))
                {
                    var expected = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlException>(() => Read(native, method, typeof(int)));
                    var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Read(actual, method, typeof(int)));
                    expected.InnerException.ShouldBeOfType<FormatException>(); error.InnerException.ShouldBeOfType<FormatException>();
                    Diagnostic(xml, native, expected, error, "Content cannot be converted to the type System.Int32.");
                }
                else
                {
                    EqualValue(string.Empty, await Read(native, method, typeof(string)));
                    EqualValue(string.Empty, await Read(actual, method, typeof(string)));
                }
                EqualCursor(xml, native, actual);
                actual.NodeType.ShouldBe(attribute ? CoreXmlNodeType.Attribute : CoreXmlNodeType.EndElement);
            });
        }
    }

    [Test]
    public async Task MoveToContent_skips_misc_nodes_restores_attributes_and_observes_content_without_advancing()
    {
        const string xml = "<?xml version='1.0'?>\n<!--before--><?before data?><r a='x'> \n<!--inside--><?inside data?><![CDATA[value]]><after/></r>";
        await ForReaders(xml, async (actual, native) =>
        {
            (await native.MoveToContentAsync()).ShouldBe(XmlNodeType.Element);
            (await actual.MoveToContentAsync()).ShouldBe(CoreXmlNodeType.Element);
            EqualCursor(xml, native, actual); actual.LocalName.ShouldBe("r");
            actual.MoveToAttribute("a").ShouldBeTrue(); native.MoveToAttribute("a").ShouldBeTrue();
            (await actual.MoveToContentAsync()).ShouldBe(CoreXmlNodeType.Element);
            (await native.MoveToContentAsync()).ShouldBe(XmlNodeType.Element);
            EqualCursor(xml, native, actual); actual.LocalName.ShouldBe("r");
            (await actual.MoveToContentAsync()).ShouldBe(CoreXmlNodeType.Element);
            (await native.MoveToContentAsync()).ShouldBe(XmlNodeType.Element);
            EqualCursor(xml, native, actual);
            (await actual.ReadAsync()).ShouldBeTrue(); (await native.ReadAsync()).ShouldBeTrue();
            (await actual.MoveToContentAsync()).ShouldBe(CoreXmlNodeType.CDATA);
            (await native.MoveToContentAsync()).ShouldBe(XmlNodeType.CDATA);
            EqualCursorFields(native, actual); actual.Value.ShouldBe("value");
            (await actual.MoveToContentAsync()).ShouldBe(CoreXmlNodeType.CDATA);
            (await native.MoveToContentAsync()).ShouldBe(XmlNodeType.CDATA);
            actual.Value.ShouldBe("value"); EqualCursorFields(native, actual);
            (await actual.ReadAsync()).ShouldBeTrue(); (await native.ReadAsync()).ShouldBeTrue();
            EqualCursor(xml, native, actual); actual.LocalName.ShouldBe("after");
            await actual.SkipAsync(); await native.SkipAsync();
            (await actual.MoveToContentAsync()).ShouldBe(CoreXmlNodeType.EndElement);
            (await native.MoveToContentAsync()).ShouldBe(XmlNodeType.EndElement);
            EqualCursor(xml, native, actual); actual.LocalName.ShouldBe("r");
            (await actual.ReadAsync()).ShouldBeFalse(); (await native.ReadAsync()).ShouldBeFalse();
            (await actual.MoveToContentAsync()).ShouldBe(CoreXmlNodeType.None);
            (await native.MoveToContentAsync()).ShouldBe(XmlNodeType.None);
            EqualCursorFields(native, actual); actual.EOF.ShouldBeTrue();
        });
    }
    [TestCase("element","empty",XmlNodeType.Element)]
    [TestCase("attribute","empty",XmlNodeType.Element)]
    [TestCase("empty","after",XmlNodeType.Element)]
    [TestCase("text","branch",XmlNodeType.EndElement)]
    [TestCase("end","empty",XmlNodeType.Element)]
    public async Task Skip_handles_subtrees_attributes_empty_elements_and_single_nodes(string start, string endName, XmlNodeType endKind)
    {
        const string xml = "<r>\n<branch a='x'><leaf/>tail</branch><empty/><after/></r>";
        await ForReaders(xml, async (actual, native) =>
        {
            await Seek(actual, string.Equals(start, "empty", StringComparison.Ordinal) ? "empty" : "branch");
            if (string.Equals(start, "attribute", StringComparison.Ordinal)) actual.MoveToAttribute("a").ShouldBeTrue();
            if (start is "text" or "end")
            {
                (await actual.ReadAsync()).ShouldBeTrue(); actual.LocalName.ShouldBe("leaf");
                (await actual.ReadAsync()).ShouldBeTrue(); actual.Value.ShouldBe("tail");
                if (string.Equals(start, "end", StringComparison.Ordinal)) (await actual.ReadAsync()).ShouldBeTrue();
            }
            await actual.SkipAsync();
            await Seek(native, string.Equals(start, "empty", StringComparison.Ordinal) ? "empty" : "branch");
            if (string.Equals(start, "attribute", StringComparison.Ordinal)) native.MoveToAttribute("a").ShouldBeTrue();
            if (start is "text" or "end")
            {
                (await native.ReadAsync()).ShouldBeTrue(); native.LocalName.ShouldBe("leaf");
                (await native.ReadAsync()).ShouldBeTrue(); native.Value.ShouldBe("tail");
                if (string.Equals(start, "end", StringComparison.Ordinal)) (await native.ReadAsync()).ShouldBeTrue();
            }
            await native.SkipAsync();
            EqualCursor(xml, native, actual);
            actual.NodeType.ShouldBe((CoreXmlNodeType)endKind); actual.LocalName.ShouldBe(endName);
        });
    }

    [Test]
    public async Task Skip_is_a_no_op_before_read_after_EOF_and_after_close()
    {
        const string xml = "<r/>";
        await ForReaders(xml, async (actual, native) =>
        {
            await actual.SkipAsync(); await native.SkipAsync();
            EqualCursorFields(native, actual); actual.ReadState.ShouldBe(CoreXmlReadState.Initial);
            (await actual.ReadAsync()).ShouldBeTrue(); (await native.ReadAsync()).ShouldBeTrue();
            EqualCursor(xml, native, actual);
            await actual.SkipAsync(); await native.SkipAsync();
            EqualCursorFields(native, actual); actual.EOF.ShouldBeTrue();
            await actual.SkipAsync(); await native.SkipAsync();
            EqualCursorFields(native, actual); actual.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            actual.Close(); native.Close();
            await actual.SkipAsync(); await native.SkipAsync();
            EqualCursorFields(native, actual); actual.ReadState.ShouldBe(CoreXmlReadState.Closed);
        });
    }
    [TestCase(typeof(XmlAtomicValue))]
    [TestCase(typeof(XPathItem))]
    [TestCase(typeof(XmlAtomicValue[]))]
    [TestCase(typeof(XPathItem[]))]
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
                value.GetType().ShouldBe(expected.GetType());
                var literals = type.IsArray ? new[] { "one", "two" } : new[] { "one two" };
                var expectedItems = expected is Array na ? na.Cast<XPathItem>().ToArray() : new[] { expected.ShouldBeAssignableTo<XPathItem>() };
                var items = value is Array aa ? aa.Cast<XPathItem>().ToArray() : new[] { value.ShouldBeAssignableTo<XPathItem>() };
                NUnit.Framework.Assert.That(expectedItems.Select(x => x.Value), Is.EqualTo(literals).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); NUnit.Framework.Assert.That(items.Select(x => x.Value), Is.EqualTo(literals).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                foreach (var item in expectedItems.Concat(items))
                {
                    item.ShouldBeOfType<XmlAtomicValue>(); item.ValueType.ShouldBe(typeof(string)); item.IsNode.ShouldBeFalse();
                }
                EqualNativeCursor(native, nativeControl);
                nativeControl.LocalName.ShouldBe(IsElement(method) ? "after" : "value");
                nativeControl.NodeType.ShouldBe(IsElement(method) ? XmlNodeType.Element : XmlNodeType.EndElement);
                nativeControl.ReadState.ShouldBe(ReadState.Interactive);

                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Read(actual, method, type));
                AssertUnsupported(type, actual, error);
                actual.NodeType.ShouldBe(CoreXmlNodeType.EndElement); actual.LocalName.ShouldBe("value");
                actual.ReadState.ShouldBe(CoreXmlReadState.Interactive);
                if (!IsElement(method)) EqualCursor(xml, native, actual);
                else
                {
                    int index = xml.IndexOf("</value>", StringComparison.Ordinal);
                    actual.LineNumber.ShouldBe(1 + xml[..index].Count(c => c == '\n'));
                    actual.LinePosition.ShouldBe(index - xml.LastIndexOf('\n', index));
                    (await actual.ReadAsync()).ShouldBeTrue(); EqualCursor(xml, native, actual);
                }
            });
    }
    [TestCase(typeof(XPathNavigator))]
    [TestCase(typeof(XPathNavigator[]))]
    public async Task Nonempty_framework_navigator_errors_keep_native_exception_contract(Type type)
    {
        string xml = Document("ordinary");
        foreach (string method in new[] { "content-generic", "element-generic" })
            await ForReaders(xml, async (actual, native) =>
            {
                await Position(actual, method); await Position(native, method);
                var expected = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlException>(() => Read(native, method, type));
                using var nativeControl = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { Async = true, CloseInput = true });
                await Position(nativeControl, method);
                var nativeError = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlException>(() => Read(nativeControl, method, type));
                expected.InnerException.ShouldBeOfType<InvalidCastException>();
                nativeError.InnerException.ShouldBeOfType<InvalidCastException>();
                nativeError.InnerException!.Message.ShouldBe(expected.InnerException!.Message);
                nativeError.Message.ShouldBe(expected.Message);
                ((nativeError.LineNumber, nativeError.LinePosition)).ShouldBe((expected.LineNumber, expected.LinePosition));
                EqualNativeCursor(native, nativeControl);
                var nativeLocation = (IXmlLineInfo)native;
                expected.Message.ShouldBe($"Content cannot be converted to the type {type}." + FormattableString.Invariant($" Line {nativeLocation.LineNumber}, position {nativeLocation.LinePosition}."));

                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Read(actual, method, type));
                AssertUnsupported(type, actual, error);
                var (line, position) = OwnedLocation(xml, native);
                error.LineNumber.ShouldBe(line); error.LinePosition.ShouldBe(position);
                error.Message.ShouldBe($"Content cannot be converted to the type {type}." + FormattableString.Invariant($" Line {line}, position {position}."));
                EqualCursor(xml, native, actual); actual.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            });
    }

    [Test]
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
            var expected = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlException>(() => native.ReadElementContentAsAsync(typeof(int), null!));
            if (child) expected.InnerException.ShouldBeNull();
            else expected.InnerException.ShouldBeOfType<FormatException>();

            if (!privateCandidate)
            {
                // The existing injected facade has no awaited Read implementation, even
                // when the underlying native reader supports async. Do not promote it.
                await ShouldlyTestExtensions.ShouldThrowExactAsync<NotImplementedException>(() => Position(control, "element-generic"));
                control.ReadState.ShouldBe(CoreXmlReadState.Initial);
                control.ReadToFollowing("value").ShouldBeTrue();
                await ShouldlyTestExtensions.ShouldThrowExactAsync<NotImplementedException>(() => control.ReadElementContentAsAsync(typeof(int), null!));
                control.ReadState.ShouldBe(CoreXmlReadState.Interactive);
                control.NodeType.ShouldBe(CoreXmlNodeType.Element);
                control.LocalName.ShouldBe("value");
                continue;
            }

            await Position(control, "element-generic");
            var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => control.ReadElementContentAsAsync(typeof(int), null!));
            if (child) error.InnerException.ShouldBeNull();
            else error.InnerException.ShouldBeOfType<FormatException>();
            EqualCursorFields(native, control);
            control.NodeType.ShouldBe(child ? CoreXmlNodeType.Element : CoreXmlNodeType.EndElement);
            control.LocalName.ShouldBe(child ? "child" : "value");
            var (line, position) = OwnedLocation(xml, native);
            string prefix = child ? "ReadElementContentAs() methods cannot be called on an element that has child elements."
                : "Content cannot be converted to the type System.Int32.";
            error.Message.ShouldBe(prefix + FormattableString.Invariant($" Line {line}, position {position}."));
            error.LineNumber.ShouldBe(line); error.LinePosition.ShouldBe(position);
            error.SourceUri.ShouldBe(child ? string.Empty : null);
            EqualCursor(xml, native, control);
            control.ReadState.ShouldBe(CoreXmlReadState.Interactive);
        }
    }

    private static void AssertUnsupported(Type type, CoreXmlReader reader, XmlProcessingException error)
    {
        var cause = error.InnerException.ShouldBeOfType<InvalidCastException>();
        cause.Message.ShouldBe($"Xml type 'List of xdt:untypedAtomic' does not support a conversion from Clr type 'String' to Clr type '{type.Name}'.");
        cause.InnerException.ShouldBeNull();
        error.Message.ShouldBe($"Content cannot be converted to the type {type}." + FormattableString.Invariant($" Line {reader.LineNumber}, position {reader.LinePosition}."));
        error.LineNumber.ShouldBe(reader.LineNumber); error.LinePosition.ShouldBe(reader.LinePosition);
        error.SourceUri.ShouldBeNull();
    }

    private static void EqualNativeCursor(XmlReader expected, XmlReader actual)
    {
        ((actual.NodeType, actual.Name, actual.NamespaceURI, actual.Depth, actual.Value, actual.ReadState, actual.EOF, actual.IsEmptyElement)).ShouldBe((expected.NodeType, expected.Name, expected.NamespaceURI, expected.Depth, expected.Value, expected.ReadState, expected.EOF, expected.IsEmptyElement));
        var expectedLocation = expected.ShouldBeAssignableTo<IXmlLineInfo>();
        var actualLocation = actual.ShouldBeAssignableTo<IXmlLineInfo>();
        expectedLocation.HasLineInfo().ShouldBeTrue(); actualLocation.HasLineInfo().ShouldBeTrue();
        ((actualLocation.LineNumber, actualLocation.LinePosition)).ShouldBe((expectedLocation.LineNumber, expectedLocation.LinePosition));
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Awaited_subtree_typed_value_and_close_or_drain_preserve_parent_boundary(bool drain)
    {
        const string xml = "<doc><sub><value>4<![CDATA[2]]></value><tail/></sub><after/></doc>";
        await ForReaders(xml, async (parent, nativeParent) =>
        {
            await Seek(parent, "sub"); await Seek(nativeParent, "sub");
            using var actual = parent.ReadSubtree();
            using var native = nativeParent.ReadSubtree();
            actual.ReadState.ShouldBe(CoreXmlReadState.Initial);
            EqualCursorFields(native, actual);
            (await actual.ReadAsync()).ShouldBeTrue(); (await native.ReadAsync()).ShouldBeTrue();
            EqualCursorFields(native, actual);
            ((actual.NodeType, actual.Name, actual.Depth)).ShouldBe((CoreXmlNodeType.Element, "sub", 0));
            await Seek(actual, "value"); await Seek(native, "value");
            EqualCursorFields(native, actual);
            actual.Depth.ShouldBe(1);
            EqualValue(42, await Read(native, "element-generic", typeof(int)));
            EqualValue(42, await Read(actual, "element-generic", typeof(int)));
            EqualCursorFields(native, actual);
            ((actual.NodeType, actual.Name, actual.Depth)).ShouldBe((CoreXmlNodeType.Element, "tail", 1));
            if (drain)
            {
                (await actual.ReadAsync()).ShouldBeTrue(); (await native.ReadAsync()).ShouldBeTrue();
                EqualCursorFields(native, actual);
                ((actual.NodeType, actual.Name, actual.Depth)).ShouldBe((CoreXmlNodeType.EndElement, "sub", 0));
                (await actual.ReadAsync()).ShouldBeFalse(); (await native.ReadAsync()).ShouldBeFalse();
                EqualCursorFields(native, actual);
                actual.EOF.ShouldBeTrue(); actual.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
                actual.NodeType.ShouldBe(CoreXmlNodeType.None);
            }
            // Close is synchronous, including after awaited typed collection.
            actual.Close(); native.Close();
            actual.ReadState.ShouldBe(CoreXmlReadState.Closed);
            native.ReadState.ShouldBe(ReadState.Closed);
            EqualCursor(xml, nativeParent, parent);
            ((parent.NodeType, parent.Name, parent.Depth)).ShouldBe((CoreXmlNodeType.EndElement, "sub", 1));
            (await parent.ReadAsync()).ShouldBeTrue(); (await nativeParent.ReadAsync()).ShouldBeTrue();
            EqualCursor(xml, nativeParent, parent);
            ((parent.NodeType, parent.Name, parent.Depth)).ShouldBe((CoreXmlNodeType.Element, "after", 1));
        });
    }

    private static string Document(string lexical) => $"<r>\n<value>{lexical}</value><after/></r>";
    private static bool IsElement(string method) => method.StartsWith("element-", StringComparison.Ordinal);

    private static async Task Position(CoreXmlReader reader, string method)
    {
        await Seek(reader, "value");
        if (!IsElement(method)) (await reader.ReadAsync()).ShouldBeTrue();
    }

    private static async Task Position(XmlReader reader, string method)
    {
        await Seek(reader, "value");
        if (!IsElement(method)) (await reader.ReadAsync()).ShouldBeTrue();
    }

    private static async Task Seek(CoreXmlReader reader, string name)
    {
        while (await reader.ReadAsync())
            if (reader.NodeType == CoreXmlNodeType.Element && string.Equals(reader.LocalName, name, StringComparison.Ordinal)) return;
        NUnit.Framework.Assert.Fail("Missing ordinary fixture element " + name);
    }

    private static async Task Seek(XmlReader reader, string name)
    {
        while (await reader.ReadAsync())
            if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, name, StringComparison.Ordinal)) return;
        NUnit.Framework.Assert.Fail("Missing ordinary fixture element " + name);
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
                stream.CanRead.ShouldBeTrue();
            }
        }
        finally { CultureInfo.CurrentCulture = culture; CultureInfo.CurrentUICulture = uiCulture; }
    }

    private static void EqualValue(object expected, object actual)
    {
        actual.GetType().ShouldBe(expected.GetType());
        if (expected is Array values)
        {
            var array = actual.ShouldBeAssignableTo<Array>();
            array.Rank.ShouldBe(1); array.Length.ShouldBe(values.Length);
            for (int i = 0; i < values.Length; i++) EqualValue(values.GetValue(i)!, array.GetValue(i)!);
        }
        else actual.ShouldBe(expected);
        if (expected is DateTime date) ((DateTime)actual).Kind.ShouldBe(date.Kind);
        if (expected is Uri uri)
        {
            ((Uri)actual).IsAbsoluteUri.ShouldBe(uri.IsAbsoluteUri);
            ((Uri)actual).OriginalString.ShouldBe(uri.OriginalString);
        }
    }

    private static void EqualCursorFields(XmlReader native, CoreXmlReader actual)
    {
        actual.NodeType.ShouldBe((CoreXmlNodeType)native.NodeType); actual.Name.ShouldBe(native.Name);
        actual.NamespaceURI.ShouldBe(native.NamespaceURI); actual.Depth.ShouldBe(native.Depth);
        actual.Value.ShouldBe(native.Value); actual.ReadState.ShouldBe((CoreXmlReadState)native.ReadState);
        actual.EOF.ShouldBe(native.EOF); actual.IsEmptyElement.ShouldBe(native.IsEmptyElement);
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
        (index >= 0).ShouldBeTrue(); xml.LastIndexOf(token, StringComparison.Ordinal).ShouldBe(index);
        int line = 1 + xml[..index].Count(c => c == '\n');
        int position = index - xml.LastIndexOf('\n', index);
        var location = native.ShouldBeAssignableTo<IXmlLineInfo>();
        location.HasLineInfo().ShouldBeTrue();
        location.LineNumber.ShouldBe(line); location.LinePosition.ShouldBe(position + offset);
        return (line, position);
    }

    private static void EqualCursor(string xml, XmlReader native, CoreXmlReader actual)
    {
        EqualCursorFields(native, actual);
        var (line, position) = OwnedLocation(xml, native);
        actual.LineNumber.ShouldBe(line); actual.LinePosition.ShouldBe(position);
    }

    private static void Diagnostic(string xml, XmlReader native, XmlException expected, XmlProcessingException actual, string prefix)
    {
        var (line, position) = OwnedLocation(xml, native);
        var location = (IXmlLineInfo)native;
        expected.Message.ShouldBe(prefix + FormattableString.Invariant($" Line {location.LineNumber}, position {location.LinePosition}."));
        actual.Message.ShouldBe(prefix + FormattableString.Invariant($" Line {line}, position {position}."));
        expected.LineNumber.ShouldBe(location.LineNumber); expected.LinePosition.ShouldBe(location.LinePosition);
        actual.LineNumber.ShouldBe(line); actual.LinePosition.ShouldBe(position);
    }
}
