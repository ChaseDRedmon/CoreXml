using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class TypedMemberTests
{
    private static XmlTypeInfo<PlanValue<T>> Info<T>(XmlPropertyInfo p) where T : struct => new("n", () => new(), [p]);
    private static XmlPropertyInfo Member<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(bool required = false,
        Func<object, T>? get = null, Func<object, T, bool>? predicate = null) where T : struct =>
        XmlPropertyInfo.Create("v", get ?? (o => { PlanEffects.Gets++; return ((PlanValue<T>)o).Value; }),
            (o, v) => { PlanEffects.Sets++; ((PlanValue<T>)o).Value = v; }, isRequired: required, shouldSerialize: predicate);
    private static XmlSerializerOptions Options(XmlIgnoreCondition condition = XmlIgnoreCondition.WhenWritingDefault) => new() { DefaultIgnoreCondition = condition };
    private static XmlSerializerOptions Options<T>(XmlIgnoreCondition condition, Func<T, int> format, Func<int, T> parse) where T : struct
    { var o = Options(condition); o.Converters.Add(new PlanConverter<T>(format, parse)); return o; }

    [Fact]
    public void Factory_is_additive_typed_constrained_annotated_and_immutable_without_creation_probes()
    {
        var api = Assert.Single(typeof(XmlPropertyInfo).GetMethods(), m => string.Equals(m.Name, "Create", StringComparison.Ordinal) && m.GetParameters().Length == 8);
        Assert.True(api.IsStatic && api.IsGenericMethodDefinition); Assert.Equal(typeof(XmlPropertyInfo), api.ReturnType);
        var t = Assert.Single(api.GetGenericArguments()); Assert.True(t.GenericParameterAttributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint));
        Assert.Equal(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, t.GetCustomAttribute<DynamicallyAccessedMembersAttribute>()!.MemberTypes);
        var args = api.GetParameters(); Assert.Equal(8, args.Length); Assert.All(args.Take(3), parameter => Assert.False(parameter.IsOptional)); Assert.All(args.Skip(3), parameter => Assert.True(parameter.IsOptional));
        Assert.Equal(new[] { "name", "get", "set", "kind", "namespaceUri", "isRequired", "order", "shouldSerialize" }, args.Select(parameter => parameter.Name), StringComparer.Ordinal);
        Assert.Equal(new[] { 7, 8, 9, 11, 12, 13 }, typeof(XmlPropertyInfo).GetConstructors().Select(c => c.GetParameters().Length).Order());
        Assert.True(typeof(XmlPropertyInfo).IsSealed); Assert.All(typeof(XmlPropertyInfo).GetProperties(), property => Assert.False(property.CanWrite));
        PlanEffects.Reset(); var p = XmlPropertyInfo.Create<PlanOdd>("wire", _ => throw PlanEffects.Fault, (_, _) => throw PlanEffects.Fault,
            namespaceUri: "urn:p", order: int.MinValue, shouldSerialize: (_, _) => throw PlanEffects.Fault);
        Assert.Equal(typeof(PlanOdd), p.PropertyType); Assert.Equal("wire", p.Name); Assert.Equal("urn:p", p.NamespaceUri); Assert.Equal(int.MinValue, p.Order);
        Assert.False(p.IsGetNullable); Assert.False(p.IsSetNullable); Assert.False(p.IsRequired); Assert.NotNull(p.ShouldSerialize); Assert.Equal(0, PlanEffects.Ctors + PlanEffects.Typed + PlanEffects.Boxed + PlanEffects.Gets + PlanEffects.Sets);
        var empty = XmlPropertyInfo.Create<int>("v", _ => 0, null); Assert.Null(empty.Set); Assert.Null(empty.ShouldSerialize);
        Assert.Throws<ArgumentException>(() => new XmlTypeInfo<PlanValue<int>>("n", () => new(), [empty, empty]));
        Assert.Equal("get", Assert.Throws<ArgumentNullException>(() => XmlPropertyInfo.Create<int>("bad name", null!, null)).ParamName);
        Assert.Equal("get", Assert.Throws<ArgumentNullException>(() => XmlPropertyInfo.Create<int>("v", null!, null)).ParamName);
        Assert.Throws<XmlProcessingException>(() => XmlPropertyInfo.Create<int>("bad name", _ => 0, null));
        Assert.Equal("namespaceUri", Assert.Throws<ArgumentNullException>(() => XmlPropertyInfo.Create<int>("v", _ => 0, null, namespaceUri: null!)).ParamName);
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlPropertyInfo.Create<int>("v", _ => 0, null, (XmlMemberKind)99));
        Assert.Throws<ArgumentException>(() => XmlPropertyInfo.Create<int>("xmlns", _ => 0, null, XmlMemberKind.Attribute));
        Assert.Throws<ArgumentException>(() => XmlPropertyInfo.Create<int>("nil", _ => 0, null, XmlMemberKind.Attribute, "http://www.w3.org/2001/XMLSchema-instance"));
        var setter = Member<PlanOdd>(); PlanEffects.Reset(); Assert.Throws<InvalidCastException>(() => setter.Set!(new PlanValue<PlanOdd>(), "bad")); Assert.Equal(0, PlanEffects.Sets);
        var predicate = Member<PlanOdd>(predicate: (_, _) => { PlanEffects.Predicates++; return true; });
        Assert.Throws<InvalidCastException>(() => predicate.ShouldSerialize!(new PlanValue<PlanOdd>(), 0)); Assert.Equal(0, PlanEffects.Predicates);
    }

    [Fact]
    public void Genuine_default_left_comparers_preserve_asymmetry_boxed_override_plain_explicit_record_and_exact_faults()
    {
        Study(new PlanOdd { N = 7 }, new PlanOdd { N = 9 }, [false, true, false], 1, 0, false, v => v.N, n => new PlanOdd { N = n });
        Study(new PlanObject { N = 7 }, new PlanObject { N = 9 }, [false, true, false], 0, 1, false, v => v.N, n => new PlanObject { N = n });
        Study(new PlanPlain { N = 7 }, new PlanPlain { N = 9 }, [true, false, false], 0, 0, false, v => v.N, n => new PlanPlain { N = n });
        Study(new PlanExplicit { N = 7 }, new PlanExplicit { N = 9 }, [true, false, false], 1, 0, false, v => v.N, n => new PlanExplicit { N = n });
        Study(new PlanRecord(7), new PlanRecord(9), [true, false, false], 0, 0, false, v => v.N, n => new PlanRecord(n));
        Study(new PlanThrowing { N = 7 }, new PlanThrowing { N = 9 }, [], 1, 0, true, v => v.N, n => new PlanThrowing { N = n });
    }
    private static void Study<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(T seven, T nine, bool[] omitted, int typed, int boxed,
        bool fault, Func<T, int> format, Func<int, T> parse) where T : struct
    {
        PlanEffects.Reset(); var info = Info<T>(Member<T>(predicate: (_, _) => { PlanEffects.Predicates++; return true; })); Assert.Equal(0, PlanEffects.Ctors + PlanEffects.Typed + PlanEffects.Boxed);
        var values = new[] { default(T), seven, nine };
        for (int n = 0; n < values.Length; n++)
        {
            PlanEffects.Reset(); var options = Options(XmlIgnoreCondition.WhenWritingDefault, format, parse);
            if (fault) Assert.Same(PlanEffects.Fault, Assert.Throws<ApplicationException>(() => S.Serialize(new PlanValue<T> { Value = values[n] }, options, info)));
            else Assert.Equal(omitted[n] ? "<n />" : "<n><v>" + format(values[n]) + "</v></n>", S.Serialize(new PlanValue<T> { Value = values[n] }, options, info));
            Assert.Equal(1, PlanEffects.Gets); Assert.Equal(1, PlanEffects.Predicates); Assert.Equal(typed, PlanEffects.Typed); Assert.Equal(boxed, PlanEffects.Boxed); Assert.Equal(0, PlanEffects.Ctors);
            Assert.Equal(fault || omitted[n] ? 0 : 1, PlanEffects.Writes);
        }
    }

    [Fact]
    public void All_public_writer_routes_use_the_actual_options_with_one_shared_member_and_owner()
    {
        var info = Info<PlanOdd>(Member<PlanOdd>(predicate: (_, _) => { PlanEffects.Predicates++; return true; }));
        foreach (var condition in new[] { XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingDefault, XmlIgnoreCondition.WhenWritingNull })
        {
            var options = Options<PlanOdd>(condition, v => v.N, n => new PlanOdd { N = n }); var owner = new PlanContext<PlanOdd>(info, options); var value = new PlanValue<PlanOdd> { Value = new PlanOdd { N = 7 } };
            for (int route = 0; route < 18; route++)
            {
                PlanEffects.Reset(); Assert.Equal(condition == XmlIgnoreCondition.WhenWritingDefault ? "<n />" : "<n><v>7</v></n>", Write(route, value, owner, options, info));
                Assert.Equal(1, PlanEffects.Gets); Assert.Equal(1, PlanEffects.Predicates); Assert.Equal(condition == XmlIgnoreCondition.WhenWritingDefault ? 1 : 0, PlanEffects.Typed);
                Assert.Equal(condition == XmlIgnoreCondition.WhenWritingDefault ? 0 : 1, PlanEffects.Writes); Assert.Equal(0, PlanEffects.Ctors + PlanEffects.Boxed);
            }
            Assert.Same(info, owner.GetTypeInfo(typeof(PlanValue<PlanOdd>))); Assert.True(options.IsReadOnly); Assert.False(Assert.Single(info.Properties).IsRequired);
        }
    }
    private static string Write<T>(int route, PlanValue<T> value, XmlSerializerContext context, XmlSerializerOptions o, XmlTypeInfo<PlanValue<T>> info) where T : struct
    {
        using var stream = new MemoryStream();
        if (route < 6) return route switch { 0 => S.Serialize(value, o), 1 => S.Serialize(value, typeof(PlanValue<T>), o), 2 => S.Serialize(value, context), 3 => S.Serialize(value, typeof(PlanValue<T>), context), 4 => S.Serialize(value, o, info), _ => S.Serialize(value, o, (XmlTypeInfo)info) };
        if (route < 12) return Encoding.UTF8.GetString(route switch { 6 => S.SerializeToUtf8Bytes(value, o), 7 => S.SerializeToUtf8Bytes(value, typeof(PlanValue<T>), o), 8 => S.SerializeToUtf8Bytes(value, context), 9 => S.SerializeToUtf8Bytes(value, typeof(PlanValue<T>), context), 10 => S.SerializeToUtf8Bytes(value, o, info), _ => S.SerializeToUtf8Bytes(value, o, (XmlTypeInfo)info) });
        switch (route) { case 12: S.Serialize(stream, value, o); break; case 13: S.Serialize(stream, value, typeof(PlanValue<T>), o); break; case 14: S.Serialize(stream, value, context); break; case 15: S.Serialize(stream, value, typeof(PlanValue<T>), context); break; case 16: S.Serialize(stream, value, o, info); break; default: S.Serialize(stream, value, o, (XmlTypeInfo)info); break; }
        Assert.True(stream.CanWrite); return Encoding.UTF8.GetString(stream.ToArray());
    }

    [Fact]
    public void Getter_predicate_comparison_and_converter_faults_keep_exact_once_order_and_opaque_output()
    {
        var value = new PlanValue<PlanOdd> { Value = new PlanOdd { N = 7 } };
        var get = Info<PlanOdd>(Member<PlanOdd>(get: _ => { PlanEffects.Gets++; throw PlanEffects.Fault; }, predicate: (_, _) => { PlanEffects.Predicates++; return true; }));
        PlanEffects.Reset(); Assert.Same(PlanEffects.Fault, Assert.Throws<ApplicationException>(() => S.Serialize(value, Options(), get))); Assert.Equal(1, PlanEffects.Gets); Assert.Equal(0, PlanEffects.Predicates + PlanEffects.Typed);
        var pred = Info<PlanOdd>(Member<PlanOdd>(predicate: (_, _) => { PlanEffects.Predicates++; throw PlanEffects.Fault; }));
        PlanEffects.Reset(); Assert.Same(PlanEffects.Fault, Assert.Throws<ApplicationException>(() => S.Serialize(value, Options(), pred))); Assert.Equal(1, PlanEffects.Gets); Assert.Equal(1, PlanEffects.Predicates); Assert.Equal(0, PlanEffects.Typed);
        var suppressed = Info<PlanThrowing>(Member<PlanThrowing>(predicate: (_, _) => false)); PlanEffects.Reset(); Assert.Equal("<n />", S.Serialize(new PlanValue<PlanThrowing>(), Options(), suppressed)); Assert.Equal(0, PlanEffects.Typed);
        Assert.Equal("<n />", S.Serialize(value, Options(), Info<PlanOdd>(Member<PlanOdd>()))); // No converter needed for an omitted custom value.
        var converter = new PlanConverter<PlanOdd>(v => v.N, n => new PlanOdd { N = n }) { Failure = PlanEffects.Fault }; var options = Options(); options.Converters.Add(converter);
        value.Value = default; PlanEffects.Reset(); Assert.Same(PlanEffects.Fault, Assert.Throws<ApplicationException>(() => S.Serialize(value, options, Info<PlanOdd>(Member<PlanOdd>())))); Assert.Equal(1, PlanEffects.Typed); Assert.Equal(1, PlanEffects.Writes);
        var opaque = new PlanConverter<PlanOdd>(v => v.N, n => new PlanOdd { N = n }) { Empty = true }; var wire = Options(); wire.Converters.Add(opaque);
        Assert.Equal("<n><v /></n>", S.Serialize(value, wire, Info<PlanOdd>(Member<PlanOdd>())));
    }

    [Fact]
    public void Required_Text_mapping_and_legacy_or_reflection_members_keep_existing_boundaries()
    {
        var value = new PlanValue<PlanOdd> { Value = new PlanOdd { N = 7 } }; var options = Options<PlanOdd>(XmlIgnoreCondition.WhenWritingDefault, v => v.N, n => new PlanOdd { N = n });
        PlanEffects.Reset(); Assert.Equal("<n><v>7</v></n>", S.Serialize(value, options, Info<PlanOdd>(Member<PlanOdd>(true)))); Assert.Equal(0, PlanEffects.Typed); Assert.Equal(1, PlanEffects.Writes);
        PlanEffects.Reset(); Assert.Throws<XmlProcessingException>(() => S.Serialize(value, options, Info<PlanOdd>(Member<PlanOdd>(true, predicate: (_, _) => false)))); Assert.Equal(0, PlanEffects.Typed + PlanEffects.Writes);
        foreach (var kind in new[] { XmlMemberKind.Attribute, XmlMemberKind.Text })
        { var member = XmlPropertyInfo.Create<PlanOdd>("v", o => ((PlanValue<PlanOdd>)o).Value, null, kind); Assert.Throws<NotSupportedException>(() => Info<PlanOdd>(member)); }
        Assert.Equal("<n>0</n>", S.Serialize(new PlanValue<int>(), Options(), Info<int>(XmlPropertyInfo.Create<int>("v", _ => 0, null, XmlMemberKind.Text))));
        Assert.Equal("<n v=\"0\" />", S.Serialize(new PlanValue<int>(), Options(), Info<int>(XmlPropertyInfo.Create<int>("v", _ => 0, null, XmlMemberKind.Attribute, isRequired: true))));
        var legacy = Info<PlanOdd>(new XmlPropertyInfo("v", typeof(PlanOdd), o => ((PlanValue<PlanOdd>)o).Value, null));
        PlanEffects.Reset(); Assert.Equal("<n />", S.Serialize(value, options, legacy)); Assert.Equal(1, PlanEffects.Typed); Assert.Equal(0, PlanEffects.Writes);
        Assert.Throws<NotSupportedException>(() => S.Serialize(value, Options(), legacy));
        var rf = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(PlanReflection))!;
        PlanEffects.Reset(); Assert.Equal("<PlanReflection />", S.Serialize(new PlanReflection { Value = value.Value }, options, rf)); Assert.Equal(1, PlanEffects.Typed); Assert.Equal(0, PlanEffects.Writes);
    }

    [Fact]
    public void Reads_constructor_vectors_and_input_presence_never_invoke_a_write_comparison()
    {
        var member = Member<PlanOdd>(predicate: (_, _) => { PlanEffects.Predicates++; return true; }); var info = Info<PlanOdd>(member);
        var options = Options<PlanOdd>(XmlIgnoreCondition.WhenWritingDefault, v => v.N, n => new PlanOdd { N = n });
        PlanEffects.Reset(); Assert.Equal(9, S.Deserialize("<n><v>9</v></n>", options, info)!.Value.N); Assert.Equal(1, PlanEffects.Sets); Assert.Equal(0, PlanEffects.Gets + PlanEffects.Predicates + PlanEffects.Typed + PlanEffects.Boxed);
        int created = 0, before = 0, after = 0; var arrays = new List<object?[]>();
        var slot = XmlPropertyInfo.Create<int>("v", o => { PlanEffects.Gets++; return ((PlanScalarOwner)o).Value; }, (o, v) => { PlanEffects.Sets++; ((PlanScalarOwner)o).Value = v; });
        var genericCreator = new XmlTypeInfo<PlanValue<PlanOdd>>("n", null, [member], "", null, null, null, null, null, args => new() { Value = (PlanOdd)args[0]! }, [member], [default(PlanOdd)]);
        PlanEffects.Reset(); Assert.Equal(9, S.Deserialize("<n><v>9</v></n>", options, genericCreator)!.Value.N); Assert.Equal(0, PlanEffects.Gets + PlanEffects.Predicates + PlanEffects.Typed + PlanEffects.Boxed);
        var creator = new XmlTypeInfo<PlanScalarOwner>("n", null, [slot], "", null, null, _ => before++, _ => after++, null,
            args => { created++; arrays.Add(args); return new() { Value = (int)args[0]! }; }, [slot], [0], [slot]);
        var strict = Options(); strict.RespectRequiredConstructorParameters = true;
        Assert.False(slot.IsRequired); Assert.Equal("<n />", S.Serialize(new PlanScalarOwner(), strict, creator));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<n/>", strict, creator)); Assert.Equal(0, created + before + after);
        PlanEffects.Reset(); Assert.Equal(7, S.Deserialize("<n><v>7</v></n>", strict, creator)!.Value); Assert.Equal(1, created); Assert.Equal(1, before); Assert.Equal(1, after); Assert.Single(arrays); Assert.Equal(0, PlanEffects.Sets + PlanEffects.Gets + PlanEffects.Predicates + PlanEffects.Typed + PlanEffects.Boxed);
    }

    [Fact]
    public void Security_owned_stream_faults_and_root_or_item_converters_remain_separate()
    {
        var info = Info<PlanOdd>(Member<PlanOdd>()); var options = Options<PlanOdd>(XmlIgnoreCondition.WhenWritingDefault, v => v.N, n => new PlanOdd { N = n });
        foreach (string bad in new[] { "<!DOCTYPE n [<!ENTITY x 'x'>]><n/>", "<n><v>7</v><v>9</v></n>" }) { PlanEffects.Reset(); Assert.Throws<XmlProcessingException>(() => S.Deserialize(bad, options, info)); Assert.Equal(0, PlanEffects.Typed + PlanEffects.Gets); }
        var quota = Options(); quota.MaxCharactersInDocument = 3; Assert.Throws<XmlProcessingException>(() => S.Deserialize("<n/>", quota, info));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("<n><v>9</v></n>")); Assert.Equal(9, S.Deserialize(input, options, info)!.Value.N); Assert.True(input.CanRead);
        using var sink = new PlanFailingStream(); Assert.Same(sink.Failure, Assert.Throws<IOException>(() => S.Serialize(sink, new PlanValue<PlanOdd> { Value = default }, options, info))); Assert.False(sink.Disposed);
        PlanEffects.Reset(); Assert.Contains("7", S.Serialize(new PlanOdd { N = 7 }, options)); Assert.Equal(0, PlanEffects.Typed);
        Assert.Contains("<Item>7</Item>", S.Serialize(new List<PlanOdd> { new() { N = 7 } }, options)); Assert.Equal(0, PlanEffects.Typed);
        var root = Options(); root.Converters.Add(new PlanRootConverter()); PlanEffects.Reset(); Assert.Equal("<n>root</n>", S.Serialize(new PlanValue<PlanOdd>(), root, info)); Assert.Equal(0, PlanEffects.Gets + PlanEffects.Typed);
    }

    [Fact]
    public void Parallel_independent_values_share_frozen_options_and_immutable_plain_plan_without_policy_capture()
    {
        var member = XmlPropertyInfo.Create<PlanPlain>("v", o => ((PlanValue<PlanPlain>)o).Value, null); var info = Info<PlanPlain>(member); var options = Options(); options.Converters.Add(new PlanConverter<PlanPlain>(v => v.N, n => new PlanPlain { N = n })); var values = new ConcurrentBag<string>();
        Parallel.For(0, 16, n => values.Add(S.Serialize(new PlanValue<PlanPlain> { Value = new() { N = n } }, options, info)));
        Assert.Equal(16, values.Count); Assert.Single(values, v => string.Equals(v, "<n />", StringComparison.Ordinal)); Assert.True(options.IsReadOnly); Assert.Null(member.Set); Assert.Null(member.ShouldSerialize);
        Assert.Equal("<n><v>0</v></n>", S.Serialize(new PlanValue<PlanPlain>(), Options<PlanPlain>(XmlIgnoreCondition.Never, v => v.N, n => new() { N = n }), info));
    }

    private sealed class PlanRootConverter : XmlConverter<PlanValue<PlanOdd>> { public override PlanValue<PlanOdd>? Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { r.Skip(); return null; } public override void Write(global::CoreXml.CoreXmlWriter w, PlanValue<PlanOdd> v, XmlSerializerOptions o) => w.WriteString("root"); }
    private sealed class PlanFailingStream : MemoryStream { public readonly IOException Failure = new("owned sink"); public bool Disposed; public override void Write(byte[] b, int o, int n) => throw Failure; public override void Write(ReadOnlySpan<byte> b) => throw Failure; protected override void Dispose(bool d) { Disposed = true; base.Dispose(d); } }
}
public static class PlanEffects
{
    public static int Ctors, Typed, Boxed, Gets, Sets, Predicates, Writes;
    public static readonly ApplicationException Fault = new("owned");
    public static void Reset() => Ctors = Typed = Boxed = Gets = Sets = Predicates = Writes = 0;
}
public struct PlanOdd : IEquatable<PlanOdd> { public int N; public PlanOdd() { PlanEffects.Ctors++; N = 42; } public bool Equals(PlanOdd v) { PlanEffects.Typed++; return N == 0 && v.N == 7; } public override bool Equals(object? v) { PlanEffects.Boxed++; return false; } public override int GetHashCode() => N; }
public struct PlanObject { public int N; public override bool Equals(object? v) { PlanEffects.Boxed++; return v is PlanObject p && N == 0 && p.N == 7; } public override int GetHashCode() => N; }
public struct PlanPlain { public int N; }
public struct PlanExplicit : IEquatable<PlanExplicit> { public int N; bool IEquatable<PlanExplicit>.Equals(PlanExplicit v) { PlanEffects.Typed++; return N == v.N; } }
public struct PlanThrowing : IEquatable<PlanThrowing> { public int N; public bool Equals(PlanThrowing v) { PlanEffects.Typed++; throw PlanEffects.Fault; } }
public readonly record struct PlanRecord(int N);
public sealed class PlanValue<T> where T : struct { public T Value; }
public sealed class PlanScalarOwner { public int Value; }
public sealed class PlanReflection { public PlanOdd Value { get; set; } }
public sealed class PlanContext<T>(XmlTypeInfo<PlanValue<T>> info, XmlSerializerOptions options) : XmlSerializerContext(options) where T : struct { public override XmlTypeInfo? GetTypeInfo(Type type) => type == typeof(PlanValue<T>) ? info : null; }
public sealed class PlanConverter<T>(Func<T, int> format, Func<int, T> parse) : XmlConverter<T> where T : struct
{
    public Exception? Failure; public bool Empty;
    public override T Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) => parse(r.ReadElementContentAsInt());
    public override void Write(global::CoreXml.CoreXmlWriter w, T v, XmlSerializerOptions o) { Interlocked.Increment(ref PlanEffects.Writes); if (Failure is not null) throw Failure; if (!Empty) w.WriteString(format(v).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
}
