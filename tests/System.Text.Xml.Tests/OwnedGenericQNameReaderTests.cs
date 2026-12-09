using System.Text;
using System.Text.Xml;
using System.Xml;
using System.Xml.Schema;
using System.Xml.XPath;
using Xunit;
using XmlTools.Shared.HistoricalNativeReader;
using RawReader = System.Text.Xml.Internal.Reader.CandidateXmlReader;

namespace SystemTextXml.Tests;

public sealed class OwnedGenericQNameReaderTests
{
    private static readonly Xml10Edition[] Editions = [Xml10Edition.Fourth, Xml10Edition.Fifth];

    // Intentional old-oracle replacements (original inputs/rows/routes retained):
    // candidate XmlQualifiedName/scalar-vector identity -> XmlExpandedName, with
    // exact owned type checks and ordinal name/namespace projection; diagnostics
    // label the actual owned target, while native labels remain framework types.
    // Candidate node/state/line/resolver observations now use actual Core contracts.
    // Private/raw helper XmlException -> XmlProcessingException (same Format cause,
    // cursor and location); native/injected retain native values and exceptions.
    // Subtree observation is now actual Core delegation (native adapter unchanged).
    // Five framework-value targets and two navigator targets: native compatibility
    // retained separately; owned rejects with its exact whitelist cause and ordering.
    // Rectangular framework QName target: native still returns a vector; owned
    // rejects that exact target without lookup, not a claim of owned rank parity.

    [Theory]
    [InlineData(false, "p:café", "café", "urn:child")]
    [InlineData(true, "p:café", "café", "urn:child")]
    [InlineData(false, "plain", "plain", "urn:values")]
    [InlineData(true, "plain", "plain", "urn:values")]
    public void Scalar_and_list_QNames_resolve_before_leaving_scope(bool list, string lexical, string local, string ns)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string route in new[] { "content", "element", "named", "attribute" })
        {
            string xml = $"<r xmlns:p='urn:parent'><value xmlns='urn:values' xmlns:p='urn:child' a='{lexical}'> \t{lexical}\r\n</value><after/></r>";
            using var actual = Open(xml, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            Type target = list ? typeof(XmlQualifiedName[]) : typeof(XmlQualifiedName);
            object expected = list ? new[] { new XmlQualifiedName(local, ns) } : new XmlQualifiedName(local, ns);
            EqualOwnedNames(expected, Read(actual, target, route, Resolver(actual)));
            EqualNames(expected, Read(native, target, route, Resolver(native)));
            EqualCursor(xml, native, actual);
            Assert.Equal(string.Equals(route, "attribute", StringComparison.Ordinal) ? CoreXmlNodeType.Attribute : string.Equals(route, "content", StringComparison.Ordinal) ? CoreXmlNodeType.EndElement : CoreXmlNodeType.Element, actual.NodeType);
            Assert.Equal(string.Equals(route, "attribute", StringComparison.Ordinal) ? "a" : string.Equals(route, "content", StringComparison.Ordinal) ? "value" : "after", actual.LocalName);
            Assert.Equal(route is "content" or "attribute" ? "urn:child" : "urn:parent", actual.LookupNamespace("p"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QName_list_XML_S_order_and_explicit_context_are_literal(bool bytes)
    {
        foreach (var edition in Editions)
        {
            const string xml = "<r xmlns:p='urn:reader' a=' p:first&#9;plain&#13;&#10;p:last '/>";
            using var actual = Open(xml, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            actual.Read(); native.Read(); actual.MoveToAttribute("a"); native.MoveToAttribute("a");
            var resolver = new Context(prefix => string.Equals(prefix, "p", StringComparison.Ordinal) ? "urn:explicit" : "");
            var nativeResolver = new NativeContext(prefix => string.Equals(prefix, "p", StringComparison.Ordinal) ? "urn:explicit" : "");
            XmlQualifiedName[] expected = [new("first", "urn:explicit"), new("plain", ""), new("last", "urn:explicit")];
            EqualOwnedNames(expected, actual.ReadContentAs(typeof(XmlExpandedName[]), resolver));
            EqualNames(expected, native.ReadContentAs(typeof(XmlQualifiedName[]), nativeResolver));
            Assert.Equal(new[] { "p", "", "p" }, resolver.Calls, StringComparer.Ordinal);
            Assert.Equal(nativeResolver.Calls, resolver.Calls);
            EqualCursor(xml, native, actual);
            Assert.Equal(" p:first\tplain\r\np:last ", actual.Value);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fifth_only_legal_QName_uses_selected_edition_without_native_name_assumptions(bool list)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (string route in new[] { "content", "element", "named" })
        {
            const string xml = "<r><value xmlns='urn:values'>\u037F</value><after/></r>";
            using var reader = Open(xml, bytes, Xml10Edition.Fifth);
            Position(reader, route);
            object expected = list ? new[] { new XmlQualifiedName("\u037F", "urn:values") } : new XmlQualifiedName("\u037F", "urn:values");
            EqualOwnedNames(expected, Read(reader, list ? typeof(XmlQualifiedName[]) : typeof(XmlQualifiedName), route));
            Assert.Equal(string.Equals(route, "content", StringComparison.Ordinal) ? "value" : "after", reader.LocalName);
            Assert.Equal(string.Equals(route, "content", StringComparison.Ordinal) ? CoreXmlNodeType.EndElement : CoreXmlNodeType.Element, reader.NodeType);
            Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fourth_rejects_Fifth_only_QName_text_before_resolver_lookup(bool list)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (string route in new[] { "content", "element", "named" })
        {
            const string xml = "<r><value xmlns='urn:values'>\u037F</value><after/></r>";
            using var reader = Open(xml, bytes, Xml10Edition.Fourth);
            Position(reader, route);
            Type target = list ? typeof(XmlQualifiedName[]) : typeof(XmlQualifiedName);
            var context = new Context(_ => "urn:unused");
            var error = Assert.Throws<XmlProcessingException>(() => Read(reader, target, route, context));
            var cause = Assert.IsType<FormatException>(error.InnerException);
            Assert.Equal("The content is not a valid XML qualified name.", cause.Message);
            Assert.Null(cause.InnerException); Assert.Empty(context.Calls);
            Assert.Equal(1, error.LineNumber); Assert.Equal(31, error.LinePosition); Assert.Null(error.SourceUri);
            Assert.Equal($"Content cannot be converted to the type {OwnedTarget(target)}. Line 1, position 31.", error.Message);
            Assert.Equal(31, xml.IndexOf("</value>", StringComparison.Ordinal) + 1);
            Assert.Equal((CoreXmlNodeType.EndElement, "value", "urn:values", "", 1, CoreXmlReadState.Interactive, false),
                (reader.NodeType, reader.Name, reader.NamespaceURI, reader.Value, reader.Depth, reader.ReadState, reader.EOF));
            var location = Assert.IsAssignableFrom<CoreXmlReader>(reader);
            Assert.True(location.HasLineInfo()); Assert.Equal(1, location.LineNumber); Assert.Equal(31, location.LinePosition);
            reader.ReadEndElement(); Assert.Equal("after", reader.Name);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Empty_QName_scalar_is_raw_after_advance_and_empty_list_is_a_vector(bool explicitClose)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (bool list in new[] { false, true })
        foreach (string route in new[] { "element", "named" })
        {
            string xml = explicitClose ? "<r><value xmlns='urn:values'></value><after/></r>" : "<r><value xmlns='urn:values'/><after/></r>";
            using var actual = Open(xml, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            var resolver = new Context(_ => "urn:unused");
            Type target = list ? typeof(XmlQualifiedName[]) : typeof(XmlQualifiedName);
            if (list)
            {
                Assert.Empty(Assert.IsType<XmlExpandedName[]>(Read(actual, target, route, resolver)));
                Assert.Empty(Assert.IsType<XmlQualifiedName[]>(Read(native, target, route, Resolver(native))));
            }
            else
            {
                var error = Assert.Throws<FormatException>(() => Read(actual, target, route, resolver));
                var expected = Assert.Throws<FormatException>(() => Read(native, target, route, Resolver(native)));
                Assert.Equal("The empty string '' is not a valid name.", error.Message);
                Assert.Equal(expected.Message, error.Message); Assert.Null(error.InnerException);
            }
            Assert.Empty(resolver.Calls);
            EqualCursor(xml, native, actual);
            Assert.Equal("after", actual.Name); Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QName_context_failure_has_owned_diagnostic_and_stops_callback_order(bool list)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        foreach (string route in new[] { "content", "element", "named" })
        {
            string xml = $"<r>\n<value xmlns='urn:values'>{(list ? "p:first q:second p:last" : "q:second")}</value><after/></r>";
            using var actual = Open(xml, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            Type target = list ? typeof(XmlQualifiedName[]) : typeof(XmlQualifiedName);
            var context = new Context(prefix => string.Equals(prefix, "p", StringComparison.Ordinal) ? "urn:explicit" : null);
            var error = Assert.Throws<XmlProcessingException>(() => Read(actual, target, route, context));
            var expected = Assert.Throws<XmlException>(() => Read(native, target, route, new NativeContext(prefix => string.Equals(prefix, "p", StringComparison.Ordinal) ? "urn:explicit" : null)));
            Assert.IsType<InvalidCastException>(error.InnerException);
            Assert.IsType<InvalidCastException>(expected.InnerException);
            Assert.Equal("The QName has no namespace binding in the supplied context.", error.InnerException!.Message);
            Assert.Equal(list ? new[] { "p", "q" } : new[] { "q" }, context.Calls, StringComparer.Ordinal);
            var (line, position) = OwnedLocation(xml, native);
            Assert.Equal(line, error.LineNumber); Assert.Equal(position, error.LinePosition); Assert.Null(error.SourceUri);
            Assert.Equal($"Content cannot be converted to the type {OwnedTarget(target)}. Line {line}, position {position}.", error.Message);
            var nativeLocation = (IXmlLineInfo)native;
            Assert.Equal($"Content cannot be converted to the type {target}. Line {nativeLocation.LineNumber}, position {nativeLocation.LinePosition}.", expected.Message);
            EqualCursor(xml, native, actual);
            Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType); Assert.Equal("value", actual.LocalName);
            actual.ReadEndElement(); native.ReadEndElement(); EqualCursor(xml, native, actual);
            Assert.Equal("after", actual.Name);
        }
    }

    [Theory]
    [InlineData(false, "two names")]
    [InlineData(true, "p:first plain\u00a0name p:last")]
    public void QName_lexical_failure_is_owned_and_non_XML_S_does_not_split_a_list(bool list, string lexical)
    {
        foreach (var edition in Editions)
        foreach (bool bytes in new[] { false, true })
        {
            string xml = $"<r>\n<value xmlns='urn:values'>{lexical}</value><after/></r>";
            using var actual = Open(xml, bytes, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, "element"); Position(native, "element");
            Type target = list ? typeof(XmlQualifiedName[]) : typeof(XmlQualifiedName);
            var context = new Context(_ => "urn:explicit");
            var error = Assert.Throws<XmlProcessingException>(() => Read(actual, target, "element", context));
            var expected = Assert.Throws<XmlException>(() => Read(native, target, "element", new NativeContext(_ => "urn:explicit")));
            Assert.IsType<FormatException>(error.InnerException); Assert.IsType<FormatException>(expected.InnerException);
            Assert.Equal("The content is not a valid XML qualified name.", error.InnerException!.Message);
            Assert.Equal(list ? new[] { "p" } : Array.Empty<string>(), context.Calls, StringComparer.Ordinal);
            var (line, position) = OwnedLocation(xml, native);
            Assert.Equal(line, error.LineNumber); Assert.Equal(position, error.LinePosition); Assert.Null(error.SourceUri);
            Assert.Equal($"Content cannot be converted to the type {OwnedTarget(target)}. Line {line}, position {position}.", error.Message);
            EqualCursor(xml, native, actual);
            Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType); Assert.Equal("value", actual.LocalName);
            Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
        }
    }

    [Fact]
    public void Resolver_observes_end_scope_and_caller_exception_identity_is_not_translated()
    {
        foreach (var edition in Editions)
        {
            const string xml = "<r xmlns:p='urn:parent'><value xmlns='urn:values' xmlns:p='urn:child'>p:first p:last</value><after/></r>";
            using var reader = Open(xml, false, edition); Position(reader, "named");
            var primary = new IOException("ordinary resolver callback failure");
            var context = new Context(_ =>
            {
                Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType); Assert.Equal("value", reader.LocalName);
                Assert.Equal("urn:child", reader.LookupNamespace("p"));
                throw primary;
            });
            Assert.Same(primary, Xunit.Record.Exception(() => Read(reader, typeof(XmlQualifiedName[]), "named", context)));
            Assert.Equal(new[] { "p" }, context.Calls, StringComparer.Ordinal); Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState);
            reader.ReadEndElement(); Assert.Equal("after", reader.Name); Assert.Equal("urn:parent", reader.LookupNamespace("p"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resolver_navigation_fence_preserves_first_owned_failure_even_if_callback_swallows_it(bool replace)
    {
        const string xml = "<r a='p:first p:last'/>";
        using var reader = Open(xml, false, Xml10Edition.Fifth);
        reader.Read(); reader.MoveToAttribute("a");
        XmlProcessingException? observed = null;
        var context = new Context(_ =>
        {
            observed = Assert.Throws<XmlProcessingException>(() => reader.Read());
            if (replace) throw new IOException("callback replacement");
            return "urn:ignored";
        });
        var error = Assert.Throws<XmlProcessingException>(() => reader.ReadContentAs(typeof(XmlExpandedName[]), context));
        Assert.Same(observed, error);
        var cause = Assert.IsType<System.Text.Xml.Internal.Reader.ParserFailure>(error.InnerException);
        Assert.Equal(System.Text.Xml.Internal.Reader.ParserErrorCode.ReentrantOperation, cause.Code);
        Assert.Equal("Reentrant QName namespace-resolver operation.", cause.RawMessage);
        Assert.Equal(error.LineNumber, cause.LineNumber); Assert.Equal(error.LinePosition, cause.LinePosition);
        Assert.Equal($"Reentrant QName namespace-resolver operation. Line {error.LineNumber}, position {error.LinePosition}.", error.Message);
        Assert.Null(error.SourceUri);
        Assert.Equal(1, error.LineNumber); Assert.Equal(xml.IndexOf("a=", StringComparison.Ordinal) + 1, error.LinePosition);
        Assert.Equal(new[] { "p" }, context.Calls, StringComparer.Ordinal); Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.False(reader.Read()); Assert.Same(error, Xunit.Record.Exception(() => reader.ReadContentAs(typeof(XmlExpandedName), null)));
    }

    [Fact]
    public void Named_generic_validation_precedes_target_conversion_without_consuming_content()
    {
        const string xml = "<r>\n<value xmlns='urn:values'>plain</value><after/></r>";
        foreach (var edition in Editions)
        {
            using var reader = Open(xml, false, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(reader, "named"); Position(native, "named");
            var context = new Context(_ => throw new InvalidOperationException("must not resolve"));
            var nativeContext = new NativeContext(_ => throw new InvalidOperationException("must not resolve"));
            var error = Assert.Throws<XmlProcessingException>(() => reader.ReadElementContentAs(null!, context, "other", "urn:values"));
            var expected = Assert.Throws<XmlException>(() => native.ReadElementContentAs(null!, nativeContext, "other", "urn:values"));
            var (line, position) = OwnedLocation(xml, native);
            Assert.Equal($"Element 'other' with namespace name 'urn:values' was not found. Line {line}, position {position}.", error.Message);
            Assert.Equal(((IXmlLineInfo)native).LinePosition, expected.LinePosition);
            Assert.Equal(line, error.LineNumber); Assert.Equal(position, error.LinePosition); Assert.Null(error.InnerException);
            Assert.Equal("localName", Assert.Throws<ArgumentNullException>(() => reader.ReadElementContentAs(null!, context, null!, null!)).ParamName);
            Assert.Equal("localName", Assert.Throws<ArgumentException>(() => reader.ReadElementContentAs(null!, context, "", null!)).ParamName);
            Assert.Equal("namespaceURI", Assert.Throws<ArgumentNullException>(() => reader.ReadElementContentAs(null!, context, "value", null!)).ParamName);
            Assert.Empty(context.Calls); Assert.Empty(nativeContext.Calls); EqualCursor(xml, native, reader);
            EqualOwnedNames(new XmlQualifiedName("plain", "urn:values"), reader.ReadElementContentAs(typeof(XmlExpandedName), null!, "value", "urn:values"));
            Assert.Equal("after", reader.Name);
        }
    }

    [Theory]
    [InlineData("native")]
    [InlineData("private")]
    [InlineData("raw")]
    [InlineData("injected")]
    public void Generic_BCL_compatibility_controls_retain_framework_errors(string route)
    {
        const string xml = "<r><value xmlns='urn:values' a='plain'>ordinary</value><after/></r>";
        using CoreXmlReader reader = route switch
        {
            "native" => HistoricalNativeReaderFactory.CreateReader(new StringReader(xml), new XmlSerializerOptions()),
            "private" => new XmlSerializerOptions().CreateCandidateReader(new StringReader(xml)),
            "raw" => new RawReader(new StringReader(xml), bufferSize: 1, historicalExperimentalSemantics: true),
            _ => new FrameworkNativeReaderAdapter(new FrameworkNativeReaderGuard(XmlReader.Create(new StringReader(xml)), 64))
        };
        Position(reader, "element");
        Assert.True(reader.MoveToAttribute("a"));
        // Retire framework value/error identity only on private/raw owned helpers;
        // native factory and actual injected native guard retain their old contracts.
        bool nativeRoute = route is "native" or "injected";
        if (nativeRoute)
        {
            EqualNames(new XmlQualifiedName("plain", "urn:values"), reader.ReadContentAs(typeof(XmlQualifiedName), Resolver(reader)));
            EqualNames(new[] { new XmlQualifiedName("plain", "urn:values") }, reader.ReadContentAs(typeof(XmlQualifiedName[]), Resolver(reader)));
        }
        else
        {
            EqualOwnedNames(new XmlQualifiedName("plain", "urn:values"), reader.ReadContentAs(typeof(XmlExpandedName), Resolver(reader)));
            EqualOwnedNames(new[] { new XmlQualifiedName("plain", "urn:values") }, reader.ReadContentAs(typeof(XmlExpandedName[]), Resolver(reader)));
        }
        Assert.Equal(CoreXmlNodeType.Attribute, reader.NodeType); Assert.Equal("plain", reader.Value);
        Assert.True(reader.MoveToElement());
        Exception error;
        if (nativeRoute)
        {
            var nativeError = Assert.Throws<XmlException>(() => reader.ReadElementContentAs(typeof(int), null!));
            Assert.Equal(reader.LineNumber, nativeError.LineNumber); Assert.Equal(reader.LinePosition, nativeError.LinePosition);
            error = nativeError;
        }
        else
        {
            var ownedError = Assert.Throws<XmlProcessingException>(() => reader.ReadElementContentAs(typeof(int), null!));
            Assert.Equal(reader.LineNumber, ownedError.LineNumber); Assert.Equal(reader.LinePosition, ownedError.LinePosition);
            Assert.Null(ownedError.SourceUri);
            error = ownedError;
        }
        Assert.IsType<FormatException>(error.InnerException);
        Assert.Equal($"Content cannot be converted to the type System.Int32. Line {reader.LineNumber}, position {reader.LinePosition}.", error.Message);
        Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType); Assert.Equal("value", reader.LocalName);
        Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Framework_subtree_generic_content_dispatches_to_actual_underlying_reader(bool nativeRoute)
    {
        const string xml = "<r><value xmlns='urn:values'>ordinary</value><after/></r>";
        var options = new XmlSerializerOptions();
        using var parent = nativeRoute
            ? HistoricalNativeReaderFactory.CreateReader(new StringReader(xml), options)
            : options.CreateReader(new StringReader(xml));
        Position(parent, "element");
        using var subtree = parent.ReadSubtree();
        Assert.True(subtree.Read());
        // Native adapter delegates to the framework subtree; owned subtree delegates
        // to its actual Core parent. Each wrapper records Error, not parent failure.
        Exception error = nativeRoute
            ? Assert.Throws<XmlException>(() => subtree.ReadElementContentAs(typeof(int), null!))
            : Assert.Throws<XmlProcessingException>(() => subtree.ReadElementContentAs(typeof(int), null!));
        Assert.IsType<FormatException>(error.InnerException);
        Assert.Equal(CoreXmlReadState.Error, subtree.ReadState); Assert.Equal(CoreXmlReadState.Interactive, parent.ReadState);
        Assert.Equal(CoreXmlNodeType.EndElement, parent.NodeType); Assert.Equal("value", parent.LocalName);
        Assert.False(subtree.Read());
    }

    [Theory]
    [InlineData(typeof(XmlAtomicValue), false)]
    [InlineData(typeof(XPathItem), false)]
    [InlineData(typeof(XmlAtomicValue[]), false)]
    [InlineData(typeof(XPathItem[]), false)]
    [InlineData(typeof(XPathNavigator[]), true)]
    public void Explicit_framework_value_targets_keep_native_values_and_cursors(Type target, bool empty)
    {
        foreach (var edition in Editions)
        foreach (string route in new[] { "content", "element", "named" })
        {
            string xml = $"<r><value xmlns='urn:values'>{(empty ? "" : "one two")}</value><after/></r>";
            using var actual = Open(xml, false, edition);
            using var native = XmlReader.Create(new StringReader(xml));
            Position(actual, route); Position(native, route);
            // Intentional oracle replacement: these five framework targets are no
            // longer owned conversions. Keep their genuine native values/cursors.
            using var nativeControl = XmlReader.Create(new StringReader(xml));
            Position(nativeControl, route);
            object value = Read(nativeControl, target, route); object expected = Read(native, target, route);
            Assert.Equal(expected.GetType(), value.GetType());
            if (empty) Assert.Empty(Assert.IsType<XPathNavigator[]>(value));
            else if (value is Array array)
            {
                Assert.Equal(new[] { "one", "two" }, array.Cast<XPathItem>().Select(x => x.Value), StringComparer.Ordinal);
                Assert.Equal(((Array)expected).Cast<XPathItem>().Select(x => (x.GetType(), x.Value, x.ValueType)), array.Cast<XPathItem>().Select(x => (x.GetType(), x.Value, x.ValueType)));
            }
            else
            {
                var item = Assert.IsType<XmlAtomicValue>(value); var nativeItem = Assert.IsType<XmlAtomicValue>(expected);
                Assert.Equal("one two", item.Value); Assert.Equal(nativeItem.Value, item.Value);
                Assert.Equal(typeof(string), item.ValueType); Assert.False(item.IsNode);
            }
            Assert.Equal((native.NodeType, native.Name, native.NamespaceURI, native.Value, native.Depth, native.ReadState, native.EOF),
                (nativeControl.NodeType, nativeControl.Name, nativeControl.NamespaceURI, nativeControl.Value, nativeControl.Depth, nativeControl.ReadState, nativeControl.EOF));
            Assert.Equal(string.Equals(route, "content", StringComparison.Ordinal) ? "value" : "after", native.LocalName);
            Assert.Equal(string.Equals(route, "content", StringComparison.Ordinal) ? XmlNodeType.EndElement : XmlNodeType.Element, native.NodeType);
            Assert.Equal(ReadState.Interactive, native.ReadState);
            var nativeLocation = Assert.IsAssignableFrom<IXmlLineInfo>(native);
            var controlLocation = Assert.IsAssignableFrom<IXmlLineInfo>(nativeControl);
            Assert.Equal((nativeLocation.LineNumber, nativeLocation.LinePosition), (controlLocation.LineNumber, controlLocation.LinePosition));
            if (empty && !string.Equals(route, "content", StringComparison.Ordinal))
            {
                var error = Assert.Throws<InvalidCastException>(() => Read(actual, target, route));
                AssertUnsupportedCause(target, error);
                EqualCursor(xml, native, actual); // Empty element advances before raw conversion.
            }
            else
            {
                var error = Assert.Throws<XmlProcessingException>(() => Read(actual, target, route));
                AssertUnsupported(target, actual, error);
                Assert.Equal(CoreXmlNodeType.EndElement, actual.NodeType); Assert.Equal("value", actual.LocalName);
                Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
                if (string.Equals(route, "content", StringComparison.Ordinal)) EqualCursor(xml, native, actual);
                else
                {
                    Assert.Equal(1, actual.LineNumber);
                    Assert.Equal(xml.IndexOf("</value>", StringComparison.Ordinal) + 1, actual.LinePosition);
                    actual.ReadEndElement(); EqualCursor(xml, native, actual);
                }
            }
        }
    }

    [Theory]
    [InlineData(typeof(XPathNavigator))]
    [InlineData(typeof(XPathNavigator[]))]
    public void Nonempty_framework_navigator_targets_keep_native_conversion_errors(Type target)
    {
        const string xml = "<r><value xmlns='urn:values'>ordinary</value><after/></r>";
        using var actual = Open(xml, false, Xml10Edition.Fifth);
        using var native = XmlReader.Create(new StringReader(xml));
        Position(actual, "element"); Position(native, "element");
        // Native conversion failure remains an independent control; owned rejection
        // now has its own finite-whitelist cause, not the framework converter's cause.
        var error = Assert.Throws<XmlProcessingException>(() => Read(actual, target, "element"));
        var expected = Assert.Throws<XmlException>(() => Read(native, target, "element"));
        Assert.IsType<InvalidCastException>(expected.InnerException);
        using var nativeControl = XmlReader.Create(new StringReader(xml));
        Position(nativeControl, "element");
        var nativeError = Assert.Throws<XmlException>(() => Read(nativeControl, target, "element"));
        Assert.IsType<InvalidCastException>(nativeError.InnerException);
        Assert.Equal(expected.InnerException!.Message, nativeError.InnerException!.Message);
        Assert.Equal(expected.Message, nativeError.Message);
        Assert.Equal((native.NodeType, native.Name, native.NamespaceURI, native.Value, native.Depth, native.ReadState, native.EOF),
            (nativeControl.NodeType, nativeControl.Name, nativeControl.NamespaceURI, nativeControl.Value, nativeControl.Depth, nativeControl.ReadState, nativeControl.EOF));
        Assert.Equal((expected.LineNumber, expected.LinePosition), (nativeError.LineNumber, nativeError.LinePosition));
        AssertUnsupported(target, actual, error);
        var nativeLocation = (IXmlLineInfo)native;
        Assert.Equal($"Content cannot be converted to the type {target}. Line {nativeLocation.LineNumber}, position {nativeLocation.LinePosition}.", expected.Message);
        var (line, position) = OwnedLocation(xml, native);
        Assert.Equal(line, error.LineNumber); Assert.Equal(position, error.LinePosition);
        Assert.Equal($"Content cannot be converted to the type {target}. Line {line}, position {position}.", error.Message);
        EqualCursor(xml, native, actual); Assert.Equal("value", actual.LocalName);
        Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
    }

    [Fact]
    public void Unusual_QName_array_rank_keeps_native_vector_compatibility()
    {
        const string xml = "<r a='p:first p:last'/>";
        using var actual = Open(xml, false, Xml10Edition.Fifth);
        using var native = XmlReader.Create(new StringReader(xml));
        actual.Read(); native.Read(); actual.MoveToAttribute("a"); native.MoveToAttribute("a");
        XmlQualifiedName[] expected = [new("first", "urn:explicit"), new("last", "urn:explicit")];
        // Original rectangular framework request remains a native vector positive.
        // Owned rejects that exact target; no supported-vector substitution/rank claim.
        var context = new Context(_ => "urn:explicit");
        var error = Assert.Throws<XmlProcessingException>(() => actual.ReadContentAs(typeof(XmlQualifiedName[,]), context));
        AssertUnsupported(typeof(XmlQualifiedName[,]), actual, error);
        Assert.Empty(context.Calls);
        EqualNames(expected, native.ReadContentAs(typeof(XmlQualifiedName[,]), new NativeContext(_ => "urn:explicit")));
        Assert.Equal(CoreXmlNodeType.Attribute, actual.NodeType); Assert.Equal("a", actual.LocalName);
        Assert.Equal("p:first p:last", actual.Value); Assert.Equal(CoreXmlReadState.Interactive, actual.ReadState);
        EqualCursor(xml, native, actual);
    }

    private static void AssertUnsupportedCause(Type target, InvalidCastException cause)
    {
        Assert.Equal($"Xml type 'List of xdt:untypedAtomic' does not support a conversion from Clr type 'String' to Clr type '{target.Name}'.", cause.Message);
        Assert.Null(cause.InnerException);
    }
    private static void AssertUnsupported(Type target, CoreXmlReader reader, XmlProcessingException error)
    {
        AssertUnsupportedCause(target, Assert.IsType<InvalidCastException>(error.InnerException));
        Assert.Equal($"Content cannot be converted to the type {target}. Line {reader.LineNumber}, position {reader.LinePosition}.", error.Message);
        Assert.Equal(reader.LineNumber, error.LineNumber); Assert.Equal(reader.LinePosition, error.LinePosition);
        Assert.Null(error.SourceUri);
    }

    private static CoreXmlReader Open(string xml, bool bytes, Xml10Edition edition)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        return bytes ? options.CreateReader(new MemoryStream(Encoding.UTF8.GetBytes(xml))) : options.CreateReader(new StringReader(xml));
    }

    // Intentional ABI replacement: only supported scalar/vector QName targets map;
    // framework-only and non-vector targets must reach the owned whitelist unchanged.
    private static Type OwnedTarget(Type target) => target == typeof(XmlQualifiedName) ? typeof(XmlExpandedName)
        : target == typeof(XmlQualifiedName[]) ? typeof(XmlExpandedName[]) : target;
    private static ICoreXmlNamespaceResolver Resolver(CoreXmlReader reader) => reader;
    private static IXmlNamespaceResolver Resolver(XmlReader reader) => Assert.IsAssignableFrom<IXmlNamespaceResolver>(reader);
    private static void Position(CoreXmlReader reader, string route)
    {
        Assert.True(reader.ReadToFollowing("value", "urn:values"));
        if (string.Equals(route, "content", StringComparison.Ordinal)) Assert.True(reader.Read());
        if (string.Equals(route, "attribute", StringComparison.Ordinal)) Assert.True(reader.MoveToAttribute("a"));
    }
    private static object Read(CoreXmlReader reader, Type target, string route, ICoreXmlNamespaceResolver? context = null) => route switch
    {
        "content" or "attribute" => reader.ReadContentAs(OwnedTarget(target), context),
        "named" => reader.ReadElementContentAs(OwnedTarget(target), context!, "value", "urn:values"),
        _ => reader.ReadElementContentAs(OwnedTarget(target), context!)
    };
    private static void Position(XmlReader reader, string route)
    {
        Assert.True(reader.ReadToFollowing("value", "urn:values"));
        if (string.Equals(route, "content", StringComparison.Ordinal)) Assert.True(reader.Read());
        if (string.Equals(route, "attribute", StringComparison.Ordinal)) Assert.True(reader.MoveToAttribute("a"));
    }
    private static object Read(XmlReader reader, Type target, string route, IXmlNamespaceResolver? context = null) => route switch
    {
        "content" or "attribute" => reader.ReadContentAs(target, context),
        "named" => reader.ReadElementContentAs(target, context!, "value", "urn:values"),
        _ => reader.ReadElementContentAs(target, context!)
    };
    private static void EqualNames(object expected, object actual)
    {
        if (expected is XmlQualifiedName[] names) Assert.Equal(names, Assert.IsType<XmlQualifiedName[]>(actual));
        else Assert.Equal(Assert.IsType<XmlQualifiedName>(expected), Assert.IsType<XmlQualifiedName>(actual));
    }
    private static void EqualOwnedNames(object expected, object actual)
    {
        if (expected is XmlQualifiedName[] names)
        {
            var owned = Assert.IsType<XmlExpandedName[]>(actual);
            Assert.Equal(names.Select(n => (n.Name, n.Namespace)), owned.Select(n => (n.Name, n.Namespace)));
        }
        else
        {
            var name = Assert.IsType<XmlQualifiedName>(expected);
            var owned = Assert.IsType<XmlExpandedName>(actual);
            Assert.Equal((name.Name, name.Namespace), (owned.Name, owned.Namespace));
        }
    }

    private static (int Line, int Position) OwnedLocation(string xml, XmlReader native)
    {
        // Independent lexical anchors, as in OwnedDirectTypedReaderTests: native
        // name-start is not the candidate markup-start for Element/EndElement.
        var (token, offset) = native.NodeType switch
        {
            XmlNodeType.Element => ("<" + native.Name, 1),
            XmlNodeType.EndElement => ("</" + native.Name, 2),
            XmlNodeType.Attribute => (native.Name + "=", 0),
            _ => throw new InvalidOperationException("No lexical location oracle for " + native.NodeType)
        };
        int index = xml.IndexOf(token, StringComparison.Ordinal);
        Assert.True(index >= 0); Assert.Equal(index, xml.LastIndexOf(token, StringComparison.Ordinal));
        int line = 1 + xml[..index].Count(c => c == '\n');
        int position = index - xml.LastIndexOf('\n', index);
        var location = Assert.IsAssignableFrom<IXmlLineInfo>(native);
        Assert.True(location.HasLineInfo()); Assert.Equal(line, location.LineNumber); Assert.Equal(position + offset, location.LinePosition);
        return (line, position);
    }
    private static void EqualCursor(string xml, XmlReader expected, CoreXmlReader actual)
    {
        Assert.Equal(((CoreXmlNodeType)expected.NodeType, expected.Name, expected.NamespaceURI, expected.Value, expected.Depth, (CoreXmlReadState)expected.ReadState, expected.EOF),
            (actual.NodeType, actual.Name, actual.NamespaceURI, actual.Value, actual.Depth, actual.ReadState, actual.EOF));
        var (line, position) = OwnedLocation(xml, expected);
        Assert.Equal(line, actual.LineNumber); Assert.Equal(position, actual.LinePosition);
    }
    private sealed class Context(Func<string, string?> lookup) : ICoreXmlNamespaceResolver
    {
        internal List<string> Calls { get; } = new();
        public string? LookupNamespace(string prefix) { Calls.Add(prefix); return lookup(prefix); }
        public string? LookupPrefix(string namespaceName) => throw new NotSupportedException();
        public IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => throw new NotSupportedException();
    }
    private sealed class NativeContext(Func<string, string?> lookup) : IXmlNamespaceResolver
    {
        internal List<string> Calls { get; } = new();
        public string? LookupNamespace(string prefix) { Calls.Add(prefix); return lookup(prefix); }
        public string? LookupPrefix(string namespaceName) => throw new NotSupportedException();
        public IDictionary<string, string> GetNamespacesInScope(XmlNamespaceScope scope) => throw new NotSupportedException();
    }
}
