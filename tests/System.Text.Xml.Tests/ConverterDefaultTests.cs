using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ConverterDefaultTests
{
    private static XmlPropertyInfo Member<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(bool required = false, Func<object, object?, bool>? predicate = null) where T : struct =>
        new("v", typeof(T), o => ((FBox<T>)o).Value, (o, v) => ((FBox<T>)o).Value = (T)v!, XmlMemberKind.Element, "", required, 0, predicate);
    private static XmlTypeInfo<FBox<T>> Info<T>(XmlPropertyInfo p) where T : struct => new("n", () => new(), [p]);
    private static XmlSerializerOptions Options(XmlIgnoreCondition c = XmlIgnoreCondition.WhenWritingDefault) => new() { DefaultIgnoreCondition = c };
    private static XmlSerializerOptions Options<T>(XmlIgnoreCondition c, Func<T, int> format, Func<int, T> parse) where T : struct { var o = Options(c); o.Converters.Add(new FConverter<T>(format, parse)); return o; }

    [Fact]
    public void Default_dispatch_is_internal_sealed_and_does_not_add_public_converter_API()
    {
        Assert.Equal(new[] { "get_Type" }, typeof(XmlConverter).GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Instance).Select(m => m.Name).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(new[] { "Read", "Write", "get_Type" }.Order(StringComparer.Ordinal), typeof(XmlConverter<>).GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Instance).Select(m => m.Name).Order(StringComparer.Ordinal));
        var method = typeof(XmlConverter<>).GetMethod("IsDefaultValue", BindingFlags.DeclaredOnly | BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.True(method.IsAssembly && method.IsVirtual && method.IsFinal); Assert.Equal(typeof(bool), method.ReturnType);
        Assert.True(typeof(XmlConverter<>).GetProperty("Type")!.GetMethod!.IsFinal);
        FEffects.Reset(); _ = new FConverter<FTricky>(v => v.N, n => new() { N = n }); _ = Info<FTricky>(Member<FTricky>());
        Assert.Equal(0, FEffects.Gets + FEffects.Sets + FEffects.Typed + FEffects.Boxed + FEffects.Ctors + FEffects.Writes);
    }

    [Fact]
    public void Reflection_and_old_explicit_members_use_genuine_declared_default_left_comparers()
    {
        Study(new FTricky { N = 7 }, new FTricky { N = 9 }, [false, true, false], 1, 0, false, v => v.N, n => new FTricky { N = n });
        Study(new FObject { N = 7 }, new FObject { N = 9 }, [false, true, false], 0, 1, false, v => v.N, n => new FObject { N = n });
        Study(new FPlain { N = 7 }, new FPlain { N = 9 }, [true, false, false], 0, 0, false, v => v.N, n => new FPlain { N = n });
        Study(new FExplicit { N = 7 }, new FExplicit { N = 9 }, [true, false, false], 1, 0, false, v => v.N, n => new FExplicit { N = n });
        Study(new FRecord(7), new FRecord(9), [true, false, false], 0, 0, false, v => v.N, n => new FRecord(n));
        Study(new FThrowing { N = 7 }, new FThrowing { N = 9 }, [], 1, 0, true, v => v.N, n => new FThrowing { N = n });
    }
    private static void Study<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(T seven, T nine, bool[] omitted, int typed, int boxed, bool fault, Func<T, int> format, Func<int, T> parse) where T : struct
    {
        var infos = new XmlTypeInfo[] { Info<T>(Member<T>(predicate: (_, _) => { FEffects.Predicates++; return true; })), ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FBox<T>))! };
        for (int backend = 0; backend < infos.Length; backend++)
        {
            var values = new[] { default(T), seven, nine };
            for (int n = 0; n < values.Length; n++)
            {
                var value = new FBox<T> { Value = values[n] }; var options = Options(XmlIgnoreCondition.WhenWritingDefault, format, parse); FEffects.Reset();
                if (fault) Assert.Same(FEffects.Fault, Assert.Throws<ApplicationException>(() => S.Serialize(value, options, infos[backend])));
                else Assert.Equal(omitted[n] ? "<n />" : "<n><v>" + format(values[n]) + "</v></n>", S.Serialize(value, options, infos[backend]));
                Assert.Equal(1, FEffects.Gets); Assert.Equal(backend == 0 ? 1 : 0, FEffects.Predicates); Assert.Equal(typed, FEffects.Typed); Assert.Equal(boxed, FEffects.Boxed);
                Assert.Equal(0, FEffects.Ctors + FEffects.Sets + FEffects.Collisions); Assert.Equal(fault || omitted[n] ? 0 : 1, FEffects.Writes);
            }
        }
    }

    [Fact]
    public void All_writer_families_obey_contrary_actual_options_for_the_same_immutable_definition()
    {
        var info = Info<FTricky>(Member<FTricky>(predicate: (_, _) => { FEffects.Predicates++; return true; })); var value = new FBox<FTricky> { Value = new() { N = 7 } };
        foreach (var condition in new[] { XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingDefault, XmlIgnoreCondition.WhenWritingNull })
        {
            var o = Options<FTricky>(condition, v => v.N, n => new() { N = n }); var context = new FContext<FTricky>(info, o);
            for (int route = 0; route < 18; route++)
            {
                FEffects.Reset(); Assert.Equal(condition == XmlIgnoreCondition.WhenWritingDefault ? "<n />" : "<n><v>7</v></n>", Write(route, value, context, o, info));
                Assert.Equal(1, FEffects.Gets); Assert.Equal(1, FEffects.Predicates); Assert.Equal(condition == XmlIgnoreCondition.WhenWritingDefault ? 1 : 0, FEffects.Typed); Assert.Equal(condition == XmlIgnoreCondition.WhenWritingDefault ? 0 : 1, FEffects.Writes); Assert.Equal(0, FEffects.Ctors + FEffects.Boxed + FEffects.Collisions);
            }
            Assert.True(o.IsReadOnly); Assert.Same(info, context.GetTypeInfo(typeof(FBox<FTricky>))); Assert.False(info.Properties[0].IsRequired);
        }
    }
    private static string Write<T>(int route, FBox<T> v, XmlSerializerContext c, XmlSerializerOptions o, XmlTypeInfo<FBox<T>> i) where T : struct
    {
        if (route < 6) return route switch { 0 => S.Serialize(v, o), 1 => S.Serialize(v, typeof(FBox<T>), o), 2 => S.Serialize(v, c), 3 => S.Serialize(v, typeof(FBox<T>), c), 4 => S.Serialize(v, o, i), _ => S.Serialize(v, o, (XmlTypeInfo)i) };
        if (route < 12) return Encoding.UTF8.GetString(route switch { 6 => S.SerializeToUtf8Bytes(v, o), 7 => S.SerializeToUtf8Bytes(v, typeof(FBox<T>), o), 8 => S.SerializeToUtf8Bytes(v, c), 9 => S.SerializeToUtf8Bytes(v, typeof(FBox<T>), c), 10 => S.SerializeToUtf8Bytes(v, o, i), _ => S.SerializeToUtf8Bytes(v, o, (XmlTypeInfo)i) });
        using var stream = new MemoryStream(); switch (route) { case 12: S.Serialize(stream, v, o); break; case 13: S.Serialize(stream, v, typeof(FBox<T>), o); break; case 14: S.Serialize(stream, v, c); break; case 15: S.Serialize(stream, v, typeof(FBox<T>), c); break; case 16: S.Serialize(stream, v, o, i); break; default: S.Serialize(stream, v, o, (XmlTypeInfo)i); break; } Assert.True(stream.CanWrite); return Encoding.UTF8.GetString(stream.ToArray());
    }

    [Fact]
    public void First_exact_declared_converter_actual_copies_absence_and_known_scalars_keep_authority()
    {
        var first = new FConverter<FTricky>(v => v.N, n => new() { N = n }) { Label = "first" }; var second = new FConverter<FTricky>(v => v.N, n => new() { N = n }) { Label = "second" };
        var o = Options(); o.Converters.Add(new FConverter<FPlain>(v => v.N, n => new() { N = n }) { Failure = FEffects.Fault }); o.Converters.Add(first); o.Converters.Add(second);
        var info = Info<FTricky>(Member<FTricky>()); var value = new FBox<FTricky> { Value = new() { N = 9 } }; FEffects.Reset();
        Assert.Equal("<n><v>first</v></n>", S.Serialize(value, o, info)); Assert.Equal(1, first.Writes); Assert.Equal(0, second.Writes); Assert.Equal(1, FEffects.Typed); Assert.Equal(0, FEffects.Collisions);
        var copy = new XmlSerializerOptions(o); copy.Converters.Clear(); value.Value = new() { N = 7 }; FEffects.Reset(); Assert.Throws<NotSupportedException>(() => S.Serialize(value, copy, info)); Assert.Equal(0, FEffects.Typed + FEffects.Writes);
        var typed = Info<FTricky>(XmlPropertyInfo.Create<FTricky>("v", x => ((FBox<FTricky>)x).Value, null)); FEffects.Reset(); Assert.Equal("<n />", S.Serialize(value, Options(), typed)); Assert.Equal(1, FEffects.Typed); Assert.Equal(0, FEffects.Writes);
        var scalar = new FConverter<int>(v => v, n => n) { Label = "0" }; var scalarOptions = Options(); scalarOptions.Converters.Add(scalar);
        Assert.Equal("<n />", S.Serialize(new FBox<int>(), scalarOptions, Info<int>(Member<int>()))); Assert.Equal(0, scalar.Writes);
        Assert.Equal("<n><v>0</v></n>", S.Serialize(new FBox<int> { Value = 7 }, scalarOptions, Info<int>(Member<int>()))); Assert.Equal(1, scalar.Writes);
    }

    [Fact]
    public void Malformed_getter_values_fail_assignability_before_new_user_equality_or_converter_effects()
    {
        var p = new XmlPropertyInfo("v", typeof(FTricky), _ => "bad", null); var info = Info<FTricky>(p); var o = Options<FTricky>(XmlIgnoreCondition.WhenWritingDefault, v => v.N, n => new() { N = n }); FEffects.Reset();
        var e = Assert.Throws<ArgumentException>(() => S.Serialize(new FBox<FTricky>(), o, info)); Assert.Null(e.ParamName); Assert.Equal($"Value is not assignable to '{typeof(FTricky)}'.", e.Message); Assert.Equal(0, FEffects.Typed + FEffects.Writes + FEffects.Ctors);
        Assert.Throws<NotSupportedException>(() => S.Serialize(new FBox<FTricky>(), Options(), info)); Assert.Equal(0, FEffects.Typed + FEffects.Writes);
        var skip = new XmlPropertyInfo("v", typeof(FTricky), _ => "bad", null, XmlMemberKind.Element, "", false, 0, (_, _) => false);
        Assert.Equal("<n />", S.Serialize(new FBox<FTricky>(), o, Info<FTricky>(skip))); Assert.Equal(0, FEffects.Typed + FEffects.Writes);
    }

    [Fact]
    public void Predicate_getter_equality_and_converter_faults_have_exact_once_precedence()
    {
        var value = new FBox<FTricky> { Value = new() { N = 7 } }; var o = Options<FTricky>(XmlIgnoreCondition.WhenWritingDefault, v => v.N, n => new() { N = n });
        var get = Info<FTricky>(new("v", typeof(FTricky), _ => { FEffects.Gets++; throw FEffects.Fault; }, null)); FEffects.Reset(); Assert.Same(FEffects.Fault, Assert.Throws<ApplicationException>(() => S.Serialize(value, o, get))); Assert.Equal(1, FEffects.Gets); Assert.Equal(0, FEffects.Typed + FEffects.Writes);
        var predicate = Info<FTricky>(Member<FTricky>(predicate: (_, _) => { FEffects.Predicates++; throw FEffects.Fault; })); FEffects.Reset(); Assert.Same(FEffects.Fault, Assert.Throws<ApplicationException>(() => S.Serialize(value, o, predicate))); Assert.Equal(1, FEffects.Gets); Assert.Equal(1, FEffects.Predicates); Assert.Equal(0, FEffects.Typed + FEffects.Writes);
        var throwing = new FBox<FThrowing>(); var t = Options<FThrowing>(XmlIgnoreCondition.WhenWritingDefault, v => v.N, n => new() { N = n }); FEffects.Reset(); Assert.Equal("<n />", S.Serialize(throwing, t, Info<FThrowing>(Member<FThrowing>(predicate: (_, _) => false)))); Assert.Equal(0, FEffects.Typed + FEffects.Writes);
        Assert.Throws<XmlProcessingException>(() => S.Serialize(throwing, t, Info<FThrowing>(Member<FThrowing>(true, (_, _) => false)))); Assert.Equal(0, FEffects.Typed + FEffects.Writes);
        var c = new FConverter<FTricky>(v => v.N, n => new() { N = n }) { Failure = FEffects.Fault }; var failing = Options(); failing.Converters.Add(c); value.Value = default; FEffects.Reset();
        Assert.Same(FEffects.Fault, Assert.Throws<ApplicationException>(() => S.Serialize(value, failing, Info<FTricky>(Member<FTricky>())))); Assert.Equal(1, FEffects.Typed); Assert.Equal(1, FEffects.Writes);
    }

    [Fact]
    public void Required_Text_nullable_reference_roots_items_and_reads_are_not_new_comparisons()
    {
        var value = new FBox<FTricky> { Value = new() { N = 7 } }; var o = Options<FTricky>(XmlIgnoreCondition.WhenWritingDefault, v => v.N, n => new() { N = n }); FEffects.Reset();
        Assert.Equal("<n><v>7</v></n>", S.Serialize(value, o, Info<FTricky>(Member<FTricky>(true)))); Assert.Equal(0, FEffects.Typed);
        Assert.Equal("<n>0</n>", S.Serialize(new FBox<int>(), Options(), Info<int>(new("v", typeof(int), _ => 0, null, XmlMemberKind.Text))));
        foreach (var kind in new[] { XmlMemberKind.Attribute, XmlMemberKind.Text }) Assert.Throws<NotSupportedException>(() => Info<FTricky>(new("v", typeof(FTricky), _ => default(FTricky), null, kind)));
        var nullableOptions = Options(); nullableOptions.Converters.Add(new FNullableConverter()); var nullable = new XmlTypeInfo<FNullable>("n", () => new(), [new("v", typeof(FTricky?), x => ((FNullable)x).Value, null)]);
        Assert.Equal("<n><v>7</v></n>", S.Serialize(new FNullable { Value = new() { N = 7 } }, nullableOptions, nullable)); Assert.Equal(0, FEffects.Typed);
        var boxed = new XmlTypeInfo<FObjectBox>("n", () => new(), [new("v", typeof(object), x => ((FObjectBox)x).Value, null)]); var refOptions = Options(); refOptions.Converters.Add(new FObjectConverter());
        Assert.Equal("<n><v>object</v></n>", S.Serialize(new FObjectBox { Value = 0 }, refOptions, boxed)); Assert.Equal(0, FEffects.Typed);
        Assert.Contains("7", S.Serialize(new FTricky { N = 7 }, o)); Assert.Contains("<Item>7</Item>", S.Serialize(new List<FTricky> { new() { N = 7 } }, o)); Assert.Equal(0, FEffects.Typed);
        FEffects.Reset(); Assert.Equal(7, S.Deserialize("<n><v>7</v></n>", o, Info<FTricky>(Member<FTricky>()))!.Value.N); Assert.Equal(1, FEffects.Reads); Assert.Equal(1, FEffects.Sets); Assert.Equal(1, FEffects.Gets); Assert.Equal(0, FEffects.Typed + FEffects.Writes);
        int created = 0; var slot = new XmlPropertyInfo("v", typeof(int), x => ((FSlot)x).Value, null); var ctor = new XmlTypeInfo<FSlot>("n", null, [slot], "", null, null, null, null, null, a => { created++; return new() { Value = (int)a[0]! }; }, [slot], [0], [slot]); var strict = Options(); strict.RespectRequiredConstructorParameters = true;
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<n/>", strict, ctor)); Assert.Equal(0, created); Assert.Equal(0, S.Deserialize("<n><v>0</v></n>", strict, ctor)!.Value); Assert.Equal(1, created);
    }

    [Fact]
    public void DTD_duplicates_quotas_and_borrowed_stream_faults_keep_security_and_ownership()
    {
        var info = Info<FTricky>(Member<FTricky>()); var o = Options<FTricky>(XmlIgnoreCondition.WhenWritingDefault, v => v.N, n => new() { N = n });
        foreach (string wire in new[] { "<!DOCTYPE n [<!ENTITY x 'x'>]><n/>", "<n><v>7</v><v>9</v></n>" }) { FEffects.Reset(); Assert.Throws<XmlProcessingException>(() => S.Deserialize(wire, o, info)); Assert.Equal(0, FEffects.Typed); }
        var quota = Options(); quota.MaxCharactersInDocument = 3; Assert.Throws<XmlProcessingException>(() => S.Deserialize("<n/>", quota, info));
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("<n><v>9</v></n>")); Assert.Equal(9, S.Deserialize(source, o, info)!.Value.N); Assert.True(source.CanRead);
        using var sink = new FFailingStream(); Assert.Same(sink.Failure, Assert.Throws<IOException>(() => S.Serialize(sink, new FBox<FTricky>(), o, info))); Assert.False(sink.Disposed);
    }

    [Fact]
    public void Independent_plain_values_share_frozen_options_without_a_mutable_comparison_cache()
    {
        var info = Info<FPlain>(Member<FPlain>()); var o = Options<FPlain>(XmlIgnoreCondition.WhenWritingDefault, v => v.N, n => new() { N = n }); var rows = new ConcurrentBag<string>();
        Parallel.For(0, 16, n => rows.Add(S.Serialize(new FBox<FPlain> { Value = new() { N = n } }, o, info)));
        Assert.Equal(16, rows.Count); Assert.Single(rows, s => string.Equals(s, "<n />", StringComparison.Ordinal)); Assert.True(o.IsReadOnly); Assert.Null(info.Properties[0].ShouldSerialize);
        Assert.Throws<NotSupportedException>(() => S.Serialize(new FBox<FPlain>(), Options(), info));
    }
    private sealed class FFailingStream : MemoryStream { public readonly IOException Failure = new("owned sink"); public bool Disposed; public override void Write(byte[] b, int o, int n) => throw Failure; public override void Write(ReadOnlySpan<byte> b) => throw Failure; protected override void Dispose(bool d) { Disposed = true; base.Dispose(d); } }
}
public static class FEffects { public static int Gets, Sets, Typed, Boxed, Writes, Reads, Ctors, Predicates, Collisions; public static readonly ApplicationException Fault = new("owned"); public static void Reset() => Gets = Sets = Typed = Boxed = Writes = Reads = Ctors = Predicates = Collisions = 0; }
public struct FTricky : IEquatable<FTricky> { public int N; public FTricky() { FEffects.Ctors++; N = 42; } public bool Equals(FTricky v) { FEffects.Typed++; return N == 0 && v.N == 7; } public override bool Equals(object? v) { FEffects.Boxed++; return false; } public override int GetHashCode() => N; }
public struct FObject { public int N; public override bool Equals(object? v) { FEffects.Boxed++; return v is FObject p && N == 0 && p.N == 7; } public override int GetHashCode() => N; }
public struct FPlain { public int N; }
public struct FExplicit : IEquatable<FExplicit> { public int N; bool IEquatable<FExplicit>.Equals(FExplicit v) { FEffects.Typed++; return N == v.N; } }
public struct FThrowing : IEquatable<FThrowing> { public int N; public bool Equals(FThrowing v) { FEffects.Typed++; throw FEffects.Fault; } }
public readonly record struct FRecord(int N);
[XmlRoot("n")] public sealed class FBox<T> where T : struct { private T data; [XmlElement("v")] public T Value { get { Interlocked.Increment(ref FEffects.Gets); return data; } set { Interlocked.Increment(ref FEffects.Sets); data = value; } } }
public sealed class FSlot { public int Value; }
public sealed class FNullable { public FTricky? Value; }
public sealed class FObjectBox { public object? Value; }
public sealed class FContext<T>(XmlTypeInfo<FBox<T>> info, XmlSerializerOptions o) : XmlSerializerContext(o) where T : struct { public override XmlTypeInfo? GetTypeInfo(Type t) => t == typeof(FBox<T>) ? info : null; }
public sealed class FConverter<T>(Func<T, int> format, Func<int, T> parse) : XmlConverter<T> where T : struct
{
    public string? Label; public Exception? Failure; public int Writes;
    public new bool IsDefaultValue(object value) { FEffects.Collisions++; return true; }
    public override T Read(global::System.Text.Xml.CoreXmlReader r, XmlSerializerOptions o) { FEffects.Reads++; return parse(r.ReadElementContentAsInt()); }
    public override void Write(global::System.Text.Xml.CoreXmlWriter w, T v, XmlSerializerOptions o) { Interlocked.Increment(ref Writes); Interlocked.Increment(ref FEffects.Writes); if (Failure is not null) throw Failure; w.WriteString(Label ?? format(v).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
}
public sealed class FNullableConverter : XmlConverter<FTricky?> { public override FTricky? Read(global::System.Text.Xml.CoreXmlReader r, XmlSerializerOptions o) => new() { N = r.ReadElementContentAsInt() }; public override void Write(global::System.Text.Xml.CoreXmlWriter w, FTricky? v, XmlSerializerOptions o) => w.WriteString(v!.Value.N.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
public sealed class FObjectConverter : XmlConverter<object> { public override object? Read(global::System.Text.Xml.CoreXmlReader r, XmlSerializerOptions o) { r.Skip(); return null; } public override void Write(global::System.Text.Xml.CoreXmlWriter w, object v, XmlSerializerOptions o) => w.WriteString("object"); }
