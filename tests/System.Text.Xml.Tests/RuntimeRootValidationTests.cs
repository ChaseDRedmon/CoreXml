using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class RuntimeRootValidationTests
{
    public static IEnumerable<object[]> InvalidRoutes() =>
        from kind in new[] { "void", "open", "parameter", "byref", "pointer", "byreflike" }
        from route in new[] { "options-write", "options-read", "context-write", "context-read" }
        select new object[] { kind, route };

    [Theory]
    [MemberData(nameof(InvalidRoutes))]
    public void Runtime_root_validation_precedes_options_context_and_input_effects(string kind, string route)
    {
        Type type = InvalidType(kind); var probe = new Probe(); var options = new XmlSerializerOptions { TypeInfoResolver = probe }; var context = new CountingContext(probe);
        void Invoke(string xml) {
            if (string.Equals(route, "options-write", StringComparison.Ordinal)) S.Serialize((object?)null, type, options);
            else if (string.Equals(route, "options-read", StringComparison.Ordinal)) S.Deserialize(xml, type, options);
            else if (string.Equals(route, "context-write", StringComparison.Ordinal)) S.Serialize((object?)null, type, context);
            else S.Deserialize(xml, type, context);
        }
        Assert.Equal(Message(type), Assert.Throws<NotSupportedException>(() => Invoke("<r xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>" )).Message);
        if (route.EndsWith("read", StringComparison.Ordinal)) Assert.Equal(Message(type), Assert.Throws<NotSupportedException>(() => Invoke("<malformed")).Message);
        Assert.False(options.IsReadOnly); Assert.False(context.Produced.IsReadOnly); Assert.Equal(0, context.HookCalls);
        Assert.Equal(0, probe.Resolutions); Assert.Equal(0, probe.Factories); Assert.Equal(0, probe.Constructors);
        options.WriteIndented = true; context.Produced.WriteIndented = true;
        // A later explicit owner request still runs normally; the rejected operation did not bind it.
        Assert.Same(context.Produced, context.Options); Assert.True(context.Options.IsReadOnly); Assert.Equal(1, context.HookCalls);
        Assert.Equal("<Int32>7</Int32>", S.Serialize(7, typeof(int), context)); Assert.Equal(1, context.HookCalls);
    }

    [Theory]
    [InlineData("void")] [InlineData("open")] [InlineData("parameter")] [InlineData("byref")] [InlineData("pointer")] [InlineData("byreflike")]
    public void Explicit_metadata_routes_keep_the_exact_existing_root_error_and_preparation_order(string kind)
    {
        Type type = InvalidType(kind); var probe = new Probe(); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        var info = new XmlTypeInfo(type, "r", probe.Create, []); byte[] bytes = Encoding.UTF8.GetBytes("<r xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>");
        using var input = new MemoryStream(bytes); using var output = new MemoryStream();
        Action[] routes = [() => S.Serialize((object?)null, options, info), () => S.Deserialize("<malformed", options, info), () => S.SerializeToUtf8Bytes(null, options, info), () => S.Serialize(output, null, options, info), () => S.Deserialize(input, options, info), () => S.Deserialize(bytes.AsSpan(), options, info)];
        foreach (var invoke in routes) Assert.Equal(Message(type), Assert.Throws<NotSupportedException>(invoke).Message);
        Assert.False(options.IsReadOnly); Assert.Equal(0, probe.Resolutions); Assert.Equal(0, probe.Factories); Assert.Equal(0, probe.Constructors);
        Assert.Equal(0, input.Position); Assert.Equal(0, output.Length); Assert.True(input.CanRead); Assert.True(output.CanWrite);
    }

    [Fact]
    public void Existing_null_argument_order_wins_before_nonnull_unsupported_root_validation()
    {
        Type bad = typeof(List<>); var probe = new Probe(); var options = new XmlSerializerOptions { TypeInfoResolver = probe }; var context = new CountingContext(probe);
        Assert.Equal("inputType", Assert.Throws<ArgumentNullException>(() => S.Serialize((object?)null, (Type)null!, options)).ParamName);
        Assert.Equal("xml", Assert.Throws<ArgumentNullException>(() => S.Deserialize((string)null!, bad, options)).ParamName);
        Assert.Equal("returnType", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<malformed", (Type)null!, options)).ParamName);
        Assert.Equal("inputType", Assert.Throws<ArgumentNullException>(() => S.Serialize((object?)null, (Type)null!, (XmlSerializerContext)null!)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => S.Serialize((object?)null, bad, (XmlSerializerContext)null!)).ParamName);
        Assert.Equal("xml", Assert.Throws<ArgumentNullException>(() => S.Deserialize((string)null!, bad, (XmlSerializerContext)null!)).ParamName);
        Assert.Equal("returnType", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<malformed", (Type)null!, (XmlSerializerContext)null!)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<malformed", bad, (XmlSerializerContext)null!)).ParamName);
        Assert.Equal("inputType", Assert.Throws<ArgumentNullException>(() => S.Serialize((object?)null, (Type)null!, context)).ParamName);
        Assert.Equal("xml", Assert.Throws<ArgumentNullException>(() => S.Deserialize((string)null!, bad, context)).ParamName);
        Assert.Equal("returnType", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<malformed", (Type)null!, context)).ParamName);
        Assert.False(options.IsReadOnly); Assert.Equal(0, probe.Resolutions); Assert.Equal(0, context.HookCalls);
    }

    [Fact]
    public void Null_or_omitted_options_do_not_admit_an_open_root_through_null_or_nil()
    {
        Type type = typeof(List<>); const string xml = "<List xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>";
        Assert.Equal(Message(type), Assert.Throws<NotSupportedException>(() => S.Serialize((object?)null, type)).Message);
        Assert.Equal(Message(type), Assert.Throws<NotSupportedException>(() => S.Serialize((object?)null, type, (XmlSerializerOptions?)null)).Message);
        Assert.Equal(Message(type), Assert.Throws<NotSupportedException>(() => S.Deserialize(xml, type)).Message);
        Assert.Equal(Message(type), Assert.Throws<NotSupportedException>(() => S.Deserialize(xml, type, (XmlSerializerOptions?)null)).Message);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Root_rejection_does_not_read_or_repair_existing_cached_owner_failures(bool useContext)
    {
        var failure = new InvalidOperationException("existing owner fault"); var probe = new Probe { Failure = failure }; var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        var context = new CountingContext(probe, failure);
        if (useContext) Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => _ = context.Options));
        else Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => S.Serialize(new Hidden(), typeof(Hidden), options)));
        int resolutions = probe.Resolutions, hooks = context.HookCalls;
        if (useContext) {
            Assert.Equal(Message(typeof(List<>)), Assert.Throws<NotSupportedException>(() => S.Serialize((object?)null, typeof(List<>), context)).Message);
            Assert.Equal(Message(typeof(List<>)), Assert.Throws<NotSupportedException>(() => S.Deserialize("<bad", typeof(List<>), context)).Message);
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => _ = context.Options));
        }
        else {
            Assert.Equal(Message(typeof(List<>)), Assert.Throws<NotSupportedException>(() => S.Serialize((object?)null, typeof(List<>), options)).Message);
            Assert.Equal(Message(typeof(List<>)), Assert.Throws<NotSupportedException>(() => S.Deserialize("<bad", typeof(List<>), options)).Message);
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => S.Serialize(new Hidden(), typeof(Hidden), options)));
        }
        Assert.Equal(resolutions, probe.Resolutions); Assert.Equal(hooks, context.HookCalls);
    }

    [Theory]
    [InlineData("scalar")] [InlineData("nullable")] [InlineData("list")] [InlineData("interface")] [InlineData("object")] [InlineData("abstract")] [InlineData("nonpublic")]
    public void Representable_declared_types_keep_existing_contract_and_converter_capabilities(string kind)
    {
        foreach (bool useContext in new[] { false, true }) {
            var probe = new Probe(); var context = new CountingContext(probe); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
            Type type; object value;
            switch (kind) {
                case "scalar": type = typeof(int); value = 7; break;
                case "nullable": type = typeof(int?); value = (int?)7; break;
                case "list": type = typeof(List<int>); value = new List<int> { 7 }; break;
                case "interface": type = typeof(IEnumerable<int>); value = new List<int> { 7 }; break;
                case "object": type = typeof(object); value = new object(); probe.Definition = new XmlTypeInfo(type, "object-root", () => new object(), []); break;
                case "abstract": type = typeof(AbstractModel); value = new DerivedModel(); options.Converters.Add(new AbstractConverter()); context.Produced.Converters.Add(new AbstractConverter()); break;
                default: type = typeof(Hidden); value = new Hidden { Value = 7 }; probe.Definition = new XmlTypeInfo(type, "hidden", () => new Hidden(), [new XmlPropertyInfo("v", typeof(int), o => ((Hidden)o).Value, (o,v) => ((Hidden)o).Value = (int)v!)]); break;
            }
            string xml = useContext ? S.Serialize(value, type, context) : S.Serialize(value, type, options);
            object? copy = useContext ? S.Deserialize(xml, type, context) : S.Deserialize(xml, type, options);
            if (kind is "scalar" or "nullable") Assert.Equal(7, copy);
            else if (kind is "list" or "interface") Assert.Equal(new[] { 7 }, Assert.IsAssignableFrom<IEnumerable<int>>(copy));
            else if (string.Equals(kind, "abstract", StringComparison.Ordinal)) Assert.IsType<DerivedModel>(copy);
            else if (string.Equals(kind, "nonpublic", StringComparison.Ordinal)) Assert.Equal(7, Assert.IsType<Hidden>(copy).Value);
            else Assert.IsType<object>(copy);
            Assert.Equal(useContext ? 1 : 0, context.HookCalls);
        }
    }

    private static Type InvalidType(string kind) => kind switch { "void" => typeof(void), "open" => typeof(List<>), "parameter" => typeof(List<>).GetGenericArguments()[0], "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), _ => typeof(Span<int>) };
    private static string Message(Type type) => $"'{type}' cannot be used as an XML metadata root.";
    private sealed class Probe : IXmlTypeInfoResolver
    {
        public int Resolutions, Factories, Constructors; public Exception? Failure; public XmlTypeInfo? Definition;
        public XmlTypeInfo? GetTypeInfo(Type type) { Resolutions++; if (Failure is not null) throw Failure; return Definition ?? new XmlTypeInfo(type, "r", Create, []); }
        public object Create() { Factories++; return new EffectModel(this); }
    }
    private sealed class EffectModel { public EffectModel(Probe probe) { probe.Constructors++; } }
    private sealed class CountingContext(Probe probe, Exception? failure = null) : XmlSerializerContext
    {
        public int HookCalls; public XmlSerializerOptions Produced { get; } = new();
        protected override XmlSerializerOptions? CreateGeneratedOptions() { HookCalls++; if (failure is not null) throw failure; return Produced; }
        public override XmlTypeInfo? GetTypeInfo(Type type) => probe.GetTypeInfo(type);
    }
    private sealed class Hidden { public int Value { get; set; } }
    private abstract class AbstractModel;
    private sealed class DerivedModel : AbstractModel;
    private sealed class AbstractConverter : XmlConverter<AbstractModel>
    {
        public override AbstractModel Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Assert.Equal("derived", reader.ReadElementContentAsString()); return new DerivedModel(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, AbstractModel value, XmlSerializerOptions options) => writer.WriteString(value is DerivedModel ? "derived" : throw new InvalidOperationException("unexpected model"));
    }
}
