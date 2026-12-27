using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class RuntimeRootValidationTests
{
    public static IEnumerable<object[]> InvalidRoutes() =>
        from kind in new[] { "void", "open", "parameter", "byref", "pointer", "byreflike" }
        from route in new[] { "options-write", "options-read", "context-write", "context-read" }
        select new object[] { kind, route };
    [TestCaseSource(nameof(InvalidRoutes))]
    public void Runtime_root_validation_precedes_options_context_and_input_effects(string kind, string route)
    {
        Type type = InvalidType(kind); var probe = new Probe(); var options = new XmlSerializerOptions { TypeInfoResolver = probe }; var context = new CountingContext(probe);
        void Invoke(string xml) {
            if (string.Equals(route, "options-write", StringComparison.Ordinal)) S.Serialize((object?)null, type, options);
            else if (string.Equals(route, "options-read", StringComparison.Ordinal)) S.Deserialize(xml, type, options);
            else if (string.Equals(route, "context-write", StringComparison.Ordinal)) S.Serialize((object?)null, type, context);
            else S.Deserialize(xml, type, context);
        }
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Invoke("<r xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>" )).Message.ShouldBe(Message(type));
        if (route.EndsWith("read", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Invoke("<malformed")).Message.ShouldBe(Message(type));
        options.IsReadOnly.ShouldBeFalse(); context.Produced.IsReadOnly.ShouldBeFalse(); context.HookCalls.ShouldBe(0);
        probe.Resolutions.ShouldBe(0); probe.Factories.ShouldBe(0); probe.Constructors.ShouldBe(0);
        options.WriteIndented = true; context.Produced.WriteIndented = true;
        // A later explicit owner request still runs normally; the rejected operation did not bind it.
        context.Options.ShouldBeSameAs(context.Produced); context.Options.IsReadOnly.ShouldBeTrue(); context.HookCalls.ShouldBe(1);
        S.Serialize(7, typeof(int), context).ShouldBe("<Int32>7</Int32>"); context.HookCalls.ShouldBe(1);
    }
    [TestCase("void")] [TestCase("open")] [TestCase("parameter")] [TestCase("byref")] [TestCase("pointer")] [TestCase("byreflike")]
    public void Explicit_metadata_routes_keep_the_exact_existing_root_error_and_preparation_order(string kind)
    {
        Type type = InvalidType(kind); var probe = new Probe(); var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        var info = new XmlTypeInfo(type, "r", probe.Create, []); byte[] bytes = Encoding.UTF8.GetBytes("<r xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>");
        using var input = new MemoryStream(bytes); using var output = new MemoryStream();
        Action[] routes = [() => S.Serialize((object?)null, options, info), () => S.Deserialize("<malformed", options, info), () => S.SerializeToUtf8Bytes(null, options, info), () => S.Serialize(output, null, options, info), () => S.Deserialize(input, options, info), () => S.Deserialize(bytes.AsSpan(), options, info)];
        foreach (var invoke in routes) ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(invoke).Message.ShouldBe(Message(type));
        options.IsReadOnly.ShouldBeFalse(); probe.Resolutions.ShouldBe(0); probe.Factories.ShouldBe(0); probe.Constructors.ShouldBe(0);
        input.Position.ShouldBe(0); output.Length.ShouldBe(0); input.CanRead.ShouldBeTrue(); output.CanWrite.ShouldBeTrue();
    }

    [Test]
    public void Existing_null_argument_order_wins_before_nonnull_unsupported_root_validation()
    {
        Type bad = typeof(List<>); var probe = new Probe(); var options = new XmlSerializerOptions { TypeInfoResolver = probe }; var context = new CountingContext(probe);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize((object?)null, (Type)null!, options)).ParamName.ShouldBe("inputType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize((string)null!, bad, options)).ParamName.ShouldBe("xml");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<malformed", (Type)null!, options)).ParamName.ShouldBe("returnType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize((object?)null, (Type)null!, (XmlSerializerContext)null!)).ParamName.ShouldBe("inputType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize((object?)null, bad, (XmlSerializerContext)null!)).ParamName.ShouldBe("context");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize((string)null!, bad, (XmlSerializerContext)null!)).ParamName.ShouldBe("xml");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<malformed", (Type)null!, (XmlSerializerContext)null!)).ParamName.ShouldBe("returnType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<malformed", bad, (XmlSerializerContext)null!)).ParamName.ShouldBe("context");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize((object?)null, (Type)null!, context)).ParamName.ShouldBe("inputType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize((string)null!, bad, context)).ParamName.ShouldBe("xml");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<malformed", (Type)null!, context)).ParamName.ShouldBe("returnType");
        options.IsReadOnly.ShouldBeFalse(); probe.Resolutions.ShouldBe(0); context.HookCalls.ShouldBe(0);
    }

    [Test]
    public void Null_or_omitted_options_do_not_admit_an_open_root_through_null_or_nil()
    {
        Type type = typeof(List<>); const string xml = "<List xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>";
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize((object?)null, type)).Message.ShouldBe(Message(type));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize((object?)null, type, (XmlSerializerOptions?)null)).Message.ShouldBe(Message(type));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(xml, type)).Message.ShouldBe(Message(type));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(xml, type, (XmlSerializerOptions?)null)).Message.ShouldBe(Message(type));
    }
    [TestCase(false)] [TestCase(true)]
    public void Root_rejection_does_not_read_or_repair_existing_cached_owner_failures(bool useContext)
    {
        var failure = new InvalidOperationException("existing owner fault"); var probe = new Probe { Failure = failure }; var options = new XmlSerializerOptions { TypeInfoResolver = probe };
        var context = new CountingContext(probe, failure);
        if (useContext) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _ = context.Options).ShouldBeSameAs(failure);
        else ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(new Hidden(), typeof(Hidden), options)).ShouldBeSameAs(failure);
        int resolutions = probe.Resolutions, hooks = context.HookCalls;
        if (useContext) {
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize((object?)null, typeof(List<>), context)).Message.ShouldBe(Message(typeof(List<>)));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<bad", typeof(List<>), context)).Message.ShouldBe(Message(typeof(List<>)));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _ = context.Options).ShouldBeSameAs(failure);
        }
        else {
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize((object?)null, typeof(List<>), options)).Message.ShouldBe(Message(typeof(List<>)));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<bad", typeof(List<>), options)).Message.ShouldBe(Message(typeof(List<>)));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(new Hidden(), typeof(Hidden), options)).ShouldBeSameAs(failure);
        }
        probe.Resolutions.ShouldBe(resolutions); context.HookCalls.ShouldBe(hooks);
    }
    [TestCase("scalar")] [TestCase("nullable")] [TestCase("list")] [TestCase("interface")] [TestCase("object")] [TestCase("abstract")] [TestCase("nonpublic")]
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
            if (kind is "scalar" or "nullable") copy.ShouldBe(7);
            else if (kind is "list" or "interface") copy.ShouldBeAssignableTo<IEnumerable<int>>().ShouldBe(new[] { 7 });
            else if (string.Equals(kind, "abstract", StringComparison.Ordinal)) copy.ShouldBeOfType<DerivedModel>();
            else if (string.Equals(kind, "nonpublic", StringComparison.Ordinal)) copy.ShouldBeOfType<Hidden>().Value.ShouldBe(7);
            else copy.ShouldBeOfType<object>();
            context.HookCalls.ShouldBe(useContext ? 1 : 0);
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
        public override AbstractModel Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { reader.ReadElementContentAsString().ShouldBe("derived"); return new DerivedModel(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, AbstractModel value, XmlSerializerOptions options) => writer.WriteString(value is DerivedModel ? "derived" : throw new InvalidOperationException("unexpected model"));
    }
}
