using System.Collections.Concurrent;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class IgnoreConditionTests
{
    private static XmlSerializerOptions Options(XmlIgnoreCondition condition = XmlIgnoreCondition.WhenWritingDefault) => new() { DefaultIgnoreCondition = condition };
    private static XmlPropertyInfo Member(Type type, XmlMemberKind kind = XmlMemberKind.Element, bool required = false,
        Func<object, object?>? get = null, Func<object, object?, bool>? predicate = null, bool? nullable = null) =>
        new("v", type, get ?? (o => ((IgnoreBox)o).Value), (o, v) => ((IgnoreBox)o).Value = v, kind, "", required, 0, predicate,
            nullable ?? (!type.IsValueType || Nullable.GetUnderlyingType(type) is not null), nullable ?? (!type.IsValueType || Nullable.GetUnderlyingType(type) is not null));
    private static XmlTypeInfo<IgnoreBox> Info(XmlPropertyInfo member) => new("n", () => new(), [member]);
    private static string Write(Type type, object? value, XmlIgnoreCondition condition = XmlIgnoreCondition.WhenWritingDefault,
        XmlMemberKind kind = XmlMemberKind.Element, bool required = false) => S.Serialize(new IgnoreBox { Value = value }, Options(condition), Info(Member(type, kind, required)));

    [Test]
    public void Exact_enum_defaults_copy_reciprocal_conflicts_and_frozen_precedence_are_atomic()
    {
        Enum.GetNames<XmlIgnoreCondition>().ShouldBe(new[] { "Never", "Always", "WhenWritingDefault", "WhenWritingNull", "WhenWriting", "WhenReading" });
        Enum.GetValues<XmlIgnoreCondition>().Select(v => (int)v).ShouldBe(new[] { 0, 1, 2, 3, 4, 5 });
        Attribute.GetCustomAttribute(typeof(XmlIgnoreCondition), typeof(FlagsAttribute)).ShouldBeNull();
        new XmlSourceGenerationOptionsAttribute().DefaultIgnoreCondition.ShouldBe(XmlIgnoreCondition.Never);
        XmlSerializerOptions.Default.DefaultIgnoreCondition.ShouldBe(XmlIgnoreCondition.Never);
        typeof(XmlSerializerOptions).GetProperty(nameof(XmlSerializerOptions.IgnoreNullValues))!.GetCustomAttributes(typeof(ObsoleteAttribute), false).SingleOrDefault().ShouldBeNull();
        var options = new XmlSerializerOptions();
        foreach (int invalid in new[] { -1, 1, 4, 5, 99, int.MinValue, int.MaxValue })
        {
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => options.DefaultIgnoreCondition = (XmlIgnoreCondition)invalid).ParamName.ShouldBe("value");
            options.DefaultIgnoreCondition.ShouldBe(XmlIgnoreCondition.Never);
        }
        options.IgnoreNullValues = true;
        foreach (var condition in new[] { XmlIgnoreCondition.WhenWritingDefault, XmlIgnoreCondition.WhenWritingNull })
        {
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.DefaultIgnoreCondition = condition);
            options.IgnoreNullValues.ShouldBeTrue(); options.DefaultIgnoreCondition.ShouldBe(XmlIgnoreCondition.Never);
        }
        options.DefaultIgnoreCondition = XmlIgnoreCondition.Never; options.IgnoreNullValues = false;
        foreach (var condition in new[] { XmlIgnoreCondition.WhenWritingDefault, XmlIgnoreCondition.WhenWritingNull })
        {
            options.DefaultIgnoreCondition = condition;
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.IgnoreNullValues = true);
            options.IgnoreNullValues.ShouldBeFalse(); options.DefaultIgnoreCondition.ShouldBe(condition);
            options.IgnoreNullValues = false;
        }
        options.MakeReadOnly(); var copy = new XmlSerializerOptions(options);
        copy.IsReadOnly.ShouldBeFalse(); copy.DefaultIgnoreCondition.ShouldBe(XmlIgnoreCondition.WhenWritingNull);
        copy.DefaultIgnoreCondition = XmlIgnoreCondition.Never; copy.IgnoreNullValues = true;
        options.DefaultIgnoreCondition.ShouldBe(XmlIgnoreCondition.WhenWritingNull);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.DefaultIgnoreCondition = (XmlIgnoreCondition)99);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.DefaultIgnoreCondition = XmlIgnoreCondition.Never);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.IgnoreNullValues = true);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.IgnoreNullValues = false);
    }

    [Test]
    public void Genuine_scalar_zero_comparisons_use_declared_values_not_formatted_empty_or_nullable_values()
    {
        (Type Type, object Zero, object Nonzero)[] pairs = [
            (typeof(bool), false, true), (typeof(char), '\0', 'x'), (typeof(byte), (byte)0, (byte)1), (typeof(sbyte), (sbyte)0, (sbyte)1),
            (typeof(short), (short)0, (short)1), (typeof(ushort), (ushort)0, (ushort)1), (typeof(int), 0, 1), (typeof(uint), 0U, 1U),
            (typeof(long), 0L, 1L), (typeof(ulong), 0UL, 1UL), (typeof(Int128), (Int128)0, (Int128)1), (typeof(UInt128), (UInt128)0, (UInt128)1),
            (typeof(float), -0F, 1F), (typeof(double), -0D, 1D), (typeof(decimal), new decimal(0, 0, 0, true, 28), 1M), (typeof(Half), (Half)0, (Half)1),
            (typeof(DateTime), new DateTime(0, DateTimeKind.Utc), new DateTime(1)), (typeof(DateTimeOffset), default(DateTimeOffset), DateTimeOffset.UnixEpoch),
            (typeof(TimeSpan), TimeSpan.Zero, TimeSpan.FromTicks(1)), (typeof(Guid), Guid.Empty, Guid.Parse("11111111-1111-1111-1111-111111111111")),
            (typeof(DateOnly), default(DateOnly), new DateOnly(2000, 1, 1)), (typeof(TimeOnly), default(TimeOnly), new TimeOnly(1, 0)),
            (typeof(Memory<byte>), default(Memory<byte>), new Memory<byte>(Array.Empty<byte>())),
            (typeof(ReadOnlyMemory<byte>), default(ReadOnlyMemory<byte>), new ReadOnlyMemory<byte>(Array.Empty<byte>())),
            (typeof(IgnoreEnum), IgnoreEnum.Zero, IgnoreEnum.One)
        ];
        foreach (var (type, zero, nonzero) in pairs)
        {
            Write(type, zero).ShouldBe("<n />");
            XElement.Parse(Write(type, nonzero)).Elements("v").ShouldHaveSingleItem();
            XElement.Parse(Write(type, nonzero, XmlIgnoreCondition.WhenWritingNull)).Elements("v").ShouldHaveSingleItem();
        }
        foreach (Type type in new[] { typeof(string), typeof(byte[]), typeof(int?), typeof(Memory<byte>?) }) Write(type, null).ShouldBe("<n />");
        Write(typeof(int?), 0).ShouldBe("<n><v>0</v></n>");
        Write(typeof(string), "").ShouldBe("<n><v /></n>");
        XElement.Parse(Write(typeof(byte[]), Array.Empty<byte>())).Elements("v").ShouldHaveSingleItem();
        XElement.Parse(Write(typeof(Memory<byte>?), default(Memory<byte>))).Elements("v").ShouldHaveSingleItem();
        Write(typeof(int), 0, XmlIgnoreCondition.WhenWritingNull).ShouldBe("<n><v>0</v></n>");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Write(typeof(int), null));
    }

    [Test]
    public void Required_and_Text_bypass_policy_and_nullability_runs_only_after_optional_omission()
    {
        foreach (var condition in new[] { XmlIgnoreCondition.WhenWritingDefault, XmlIgnoreCondition.WhenWritingNull })
        {
            Write(typeof(int), 0, condition, required: true).ShouldBe("<n><v>0</v></n>");
            Write(typeof(int), 0, condition, XmlMemberKind.Attribute, true).ShouldBe("<n v=\"0\" />");
            Write(typeof(int), 0, condition, XmlMemberKind.Text).ShouldBe("<n>0</n>");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Write(typeof(string), null, condition, XmlMemberKind.Text));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Write(typeof(string), null, condition, XmlMemberKind.Attribute, true));
            var nil = XElement.Parse(Write(typeof(int?), null, condition, required: true));
            ((string?)nil.Element("v")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))).ShouldBe("true");
            var options = Options(condition); options.RespectNullableAnnotations = true;
            S.Serialize(new IgnoreBox(), options, Info(Member(typeof(string), nullable: false))).ShouldBe("<n />");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new IgnoreBox(), options, Info(Member(typeof(string), required: true, nullable: false))));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new IgnoreBox(), options, Info(Member(typeof(string), XmlMemberKind.Text, nullable: false))));
        }
        var text = Info(Member(typeof(int?), XmlMemberKind.Text));
        S.Deserialize("<n/>", Options(), text)!.Value.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize("<n/>", Options(), Info(Member(typeof(int), XmlMemberKind.Text))));
        var legacy = new XmlSerializerOptions { IgnoreNullValues = true };
        S.Serialize(new IgnoreBox(), legacy, Info(Member(typeof(int?), required: true))).ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Unsupported_struct_comparisons_fail_before_user_equality_constructor_and_converter_effects()
    {
        var seven = new IgnoreTricky(7);
        EqualityComparer<IgnoreTricky>.Default.Equals(default, seven).ShouldBeTrue();
        ((object)default(IgnoreTricky)).Equals(seven).ShouldBeFalse();
        IgnoreTricky.Constructors = IgnoreTricky.Equalities = 0;
        var converter = new TrickyConverter(); var options = Options(); options.Converters.Add(converter);
        int gets = 0, predicates = 0;
        var info = Info(Member(typeof(IgnoreTricky), get: _ => { gets++; return seven; }, predicate: (_, _) => { predicates++; return true; }));
        // Legacy identity retained: owned typed converter now compares; the unowned fallback still rejects.
        S.Serialize(new IgnoreBox(), options, info).ShouldBe("<n />");
        gets.ShouldBe(1); predicates.ShouldBe(1); converter.Writes.ShouldBe(0);
        IgnoreTricky.Constructors.ShouldBe(0); IgnoreTricky.Equalities.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new IgnoreBox(), Options(), Info(Member(typeof(IgnoreTricky), get: _ => seven))));
        foreach (var condition in new[] { XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingNull })
        {
            var allowed = Options(condition); allowed.Converters.Add(converter);
            S.Serialize(new IgnoreBox { Value = seven }, allowed, Info(Member(typeof(IgnoreTricky)))).ShouldBe("<n><v>converted</v></n>");
        }
        var root = Options(); root.Converters.Add(converter);
        S.Serialize(seven, root).ShouldContain("converted",Shouldly.Case.Sensitive);
        var required = Options(); required.Converters.Add(converter);
        S.Serialize(new IgnoreBox { Value = seven }, required, Info(Member(typeof(IgnoreTricky), required: true))).ShouldBe("<n><v>converted</v></n>");
        var nullable = Options(); var nullableConverter = new NullableTrickyConverter(); nullable.Converters.Add(nullableConverter);
        S.Serialize(new IgnoreBox { Value = seven }, nullable, Info(Member(typeof(IgnoreTricky?)))).ShouldBe("<n><v>nullable</v></n>");
        nullableConverter.Writes.ShouldBe(1);
        var boxed = Options(); var objectConverter = new ObjectConverter(); boxed.Converters.Add(objectConverter);
        S.Serialize(new IgnoreBox { Value = 0 }, boxed, Info(Member(typeof(object)))).ShouldBe("<n><v>boxed</v></n>");
        objectConverter.Writes.ShouldBe(1);
        IgnoreTricky.Constructors.ShouldBe(0); IgnoreTricky.Equalities.ShouldBe(1);
    }

    [Test]
    public void Captured_getter_predicate_and_converter_faults_are_once_and_not_reclassified_by_wire_output()
    {
        var fault = new ApplicationException("owned"); int gets = 0, predicates = 0;
        var converter = new StringConverter();
        foreach (bool include in new[] { false, true })
        {
            var options = Options(XmlIgnoreCondition.WhenWritingNull); options.RespectNullableAnnotations = true; options.Converters.Add(converter);
            var p = Member(typeof(string), get: _ => { gets++; return null; }, predicate: (_, v) => { predicates++; v.ShouldBeNull(); return include; }, nullable: false);
            S.Serialize(new IgnoreBox(), options, Info(p)).ShouldBe("<n />");
        }
        gets.ShouldBe(2); predicates.ShouldBe(2); converter.Writes.ShouldBe(0);
        var op = Options(); op.Converters.Add(converter);
        S.Serialize(new IgnoreBox { Value = "x" }, op, Info(Member(typeof(string)))).ShouldBe("<n><v /></n>");
        converter.Writes.ShouldBe(1);
        var read = S.Deserialize("<n><v>anything</v></n>", op, Info(Member(typeof(string))));
        read!.Value.ShouldBeNull(); converter.Reads.ShouldBe(1);
        var badGet = Info(Member(typeof(string), get: _ => throw fault, predicate: (_, _) => { predicates++; return false; }));
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Serialize(new IgnoreBox(), Options(), badGet)).ShouldBeSameAs(fault);
        predicates.ShouldBe(2);
        var badPredicate = Info(Member(typeof(string), predicate: (_, _) => throw fault));
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Serialize(new IgnoreBox(), Options(), badPredicate)).ShouldBeSameAs(fault);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new IgnoreBox(), Options(), Info(Member(typeof(string), required: true, predicate: (_, _) => false))));
        var badConverter = new StringConverter { Failure = fault }; var failOptions = Options(); failOptions.Converters.Add(badConverter);
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Serialize(new IgnoreBox { Value = "x" }, failOptions, Info(Member(typeof(string))))).ShouldBeSameAs(fault);
        badConverter.Writes.ShouldBe(1);
    }

    [Test]
    public void Every_public_writer_route_obeys_actual_options_without_mutating_generated_or_reflection_metadata()
    {
        foreach (XmlSerializerContext? prototype in new XmlSerializerContext?[] { null, new IgnoreDefault(), new IgnoreMetadata() })
        {
            var options = Options();
            XmlSerializerContext? context = prototype is IgnoreDefault ? new IgnoreDefault(options) : prototype is IgnoreMetadata ? new IgnoreMetadata(options) : null;
            var info = context is not null ? (XmlTypeInfo<IgnorePacket>)context.GetTypeInfo(typeof(IgnorePacket))! :
                new XmlTypeInfo<IgnorePacket>("IgnorePacket", () => new(), ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(IgnorePacket))!.Properties);
            var value = new IgnorePacket();
            var strings = new List<string> { S.Serialize(value, options), S.Serialize(value, typeof(IgnorePacket), options), S.Serialize(value, options, info), S.Serialize(value, options, (XmlTypeInfo)info),
                Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, options)), Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, typeof(IgnorePacket), options)),
                Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, options, info)), Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, options, (XmlTypeInfo)info)) };
            using var a = new MemoryStream(); using var b = new MemoryStream(); using var c = new MemoryStream(); using var d = new MemoryStream();
            S.Serialize(a, value, options); S.Serialize(b, value, typeof(IgnorePacket), options); S.Serialize(c, value, options, info); S.Serialize(d, value, options, (XmlTypeInfo)info);
            foreach (var stream in new[] { a, b, c, d }) { stream.CanWrite.ShouldBeTrue(); strings.Add(Encoding.UTF8.GetString(stream.ToArray())); }
            if (context is not null)
            {
                strings.Add(S.Serialize(value, context)); strings.Add(S.Serialize(value, typeof(IgnorePacket), context));
                strings.Add(Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, context))); strings.Add(Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, typeof(IgnorePacket), context)));
                using var e = new MemoryStream(); using var f = new MemoryStream(); S.Serialize(e, value, context); S.Serialize(f, value, typeof(IgnorePacket), context);
                foreach (var stream in new[] { e, f }) { stream.CanWrite.ShouldBeTrue(); strings.Add(Encoding.UTF8.GetString(stream.ToArray())); }
            }
            strings.ShouldAllMatch(xml => xml.ShouldBe("<IgnorePacket><Seed>37</Seed></IgnorePacket>"));
            info.Properties.ShouldAllMatch(p => p.IsRequired.ShouldBeFalse());
            S.Serialize(value, Options(XmlIgnoreCondition.Never), info).ShouldBe("<IgnorePacket><Value>0</Value><Seed>37</Seed></IgnorePacket>");
            options.DefaultIgnoreCondition.ShouldBe(XmlIgnoreCondition.WhenWritingDefault);
        }
    }

    [Test]
    public void Reads_initializers_constructor_occurrence_root_items_and_security_are_not_write_policy()
    {
        foreach (var info in new[] { ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(IgnorePacket))!, new IgnoreDefault().GetTypeInfo(typeof(IgnorePacket))!, new IgnoreMetadata().GetTypeInfo(typeof(IgnorePacket))! })
        {
            S.Deserialize("<IgnorePacket/>", Options(), info).ShouldBeOfType<IgnorePacket>().Seed.ShouldBe(37);
            S.Deserialize("<IgnorePacket><Seed>0</Seed></IgnorePacket>", Options(), info).ShouldBeOfType<IgnorePacket>().Seed.ShouldBe(0);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<!DOCTYPE IgnorePacket [<!ENTITY x 'x'>]><IgnorePacket/>", Options(), info));
            var quota = Options(); quota.MaxCharactersInDocument = 5; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<IgnorePacket/>", quota, info));
            using var source = new MemoryStream(Encoding.UTF8.GetBytes("<IgnorePacket/>")); S.Deserialize(source, Options(), info).ShouldNotBeNull(); source.CanRead.ShouldBeTrue();
        }
        foreach (var info in new[] { ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(IgnoreArgument))!, new IgnoreDefault().GetTypeInfo(typeof(IgnoreArgument))!, new IgnoreMetadata().GetTypeInfo(typeof(IgnoreArgument))! })
        {
            info.RequiredConstructorParameters.ShouldHaveSingleItem(); info.Properties.ShouldHaveSingleItem().IsRequired.ShouldBeFalse();
            var options = Options(); options.RespectRequiredConstructorParameters = true;
            S.Serialize(new IgnoreArgument(0), options, info).ShouldBe("<IgnoreArgument />");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<IgnoreArgument/>", options, info));
            S.Deserialize("<IgnoreArgument><Value>0</Value></IgnoreArgument>", options, info).ShouldBeOfType<IgnoreArgument>().Value.ShouldBe(0);
        }
        S.Serialize(0, Options()).ShouldBe("<Int32>0</Int32>");
        NUnit.Framework.Assert.That(XElement.Parse(S.Serialize(new List<int> { 0, 1 }, Options())).Elements("Item").Select(e => e.Value), Is.EqualTo(new[] { "0", "1" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var dictionary = XElement.Parse(S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["x"] = 0 }, Options())); dictionary.Element("Entry")!.Element("Value")!.Value.ShouldBe("0");
        S.Serialize<string?>(null, Options()).ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Parallel_operations_share_only_frozen_options_and_immutable_metadata_and_do_not_probe_memory_managers()
    {
        var info = Info(Member(typeof(int))); var options = Options(); var values = new ConcurrentBag<string>();
        Parallel.For(0, 16, n => values.Add(S.Serialize(new IgnoreBox { Value = n }, options, info)));
        values.Count.ShouldBe(16); values.Where(s => string.Equals(s, "<n />", StringComparison.Ordinal)).ShouldHaveSingleItem(); options.IsReadOnly.ShouldBeTrue();
        info.Properties.ShouldHaveSingleItem().IsRequired.ShouldBeFalse();
        using var manager = new IgnoreMemoryManager(); var memory = manager.Memory; manager.Reject = true;
        var suppressed = Info(Member(typeof(Memory<byte>), predicate: (_, _) => false));
        S.Serialize(new IgnoreBox { Value = memory }, Options(), suppressed).ShouldBe("<n />");
        // Nondefault memory must survive comparison, then fail only when actual formatting obtains its span.
        var fault = ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => Write(typeof(Memory<byte>), memory)); fault.ShouldBeSameAs(manager.Failure);
        manager.SpanCalls.ShouldBe(2); // one initial Memory construction and one reached formatting operation.
    }

    private sealed class TrickyConverter : XmlConverter<IgnoreTricky> { public int Writes; public override IgnoreTricky Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { r.Skip(); return default; } public override void Write(global::CoreXml.CoreXmlWriter w, IgnoreTricky v, XmlSerializerOptions o) { Writes++; w.WriteString("converted"); } }
    private sealed class NullableTrickyConverter : XmlConverter<IgnoreTricky?> { public int Writes; public override IgnoreTricky? Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { r.Skip(); return null; } public override void Write(global::CoreXml.CoreXmlWriter w, IgnoreTricky? v, XmlSerializerOptions o) { Writes++; w.WriteString("nullable"); } }
    private sealed class ObjectConverter : XmlConverter<object> { public int Writes; public override object? Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { r.Skip(); return null; } public override void Write(global::CoreXml.CoreXmlWriter w, object v, XmlSerializerOptions o) { Writes++; w.WriteString("boxed"); } }
    private sealed class StringConverter : XmlConverter<string> { public int Reads, Writes; public Exception? Failure; public override string? Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; r.Skip(); return null; } public override void Write(global::CoreXml.CoreXmlWriter w, string v, XmlSerializerOptions o) { Writes++; if (Failure is not null) throw Failure; } }
    private sealed class IgnoreMemoryManager : System.Buffers.MemoryManager<byte>
    {
        public readonly ApplicationException Failure = new("owned memory"); public bool Reject; public int SpanCalls;
        public override Span<byte> GetSpan() { SpanCalls++; if (Reject) throw Failure; return new byte[1]; }
        public override System.Buffers.MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { } protected override void Dispose(bool disposing) { }
    }
}
public sealed class IgnoreBox { public object? Value { get; set; } }
public enum IgnoreEnum { Zero, One }
public struct IgnoreTricky : IEquatable<IgnoreTricky>
{
    public static int Constructors, Equalities; private int value;
    public IgnoreTricky() { Constructors++; value = 17; } public IgnoreTricky(int v) { value = v; }
    public bool Equals(IgnoreTricky other) { Equalities++; return value == 0 && other.value == 7; }
    public override bool Equals(object? other) { Equalities++; return false; } public override int GetHashCode() => value;
}
public sealed class IgnorePacket { public int Value { get; set; } public int Seed { get; set; } = 37; }
public sealed class IgnoreArgument(int value) { public int Value { get; } = value; }
[XmlSourceGenerationOptions(DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault)][XmlSerializable(typeof(IgnorePacket))][XmlSerializable(typeof(IgnoreArgument))] public partial class IgnoreDefault : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault)][XmlSerializable(typeof(IgnorePacket))][XmlSerializable(typeof(IgnoreArgument))] public partial class IgnoreMetadata : XmlSerializerContext;
