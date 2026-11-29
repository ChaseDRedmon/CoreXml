using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using S = System.Text.Xml.XmlSerializer;

public static class Effects
{
    public static int Ctors, Typed, Boxed, Gets, Sets, Predicates, Writes, Reads;
    public static readonly ApplicationException Fault = new("owned comparison");
    public static void Reset() => Ctors = Typed = Boxed = Gets = Sets = Predicates = Writes = Reads = 0;
}
public struct Tricky : IEquatable<Tricky>
{
    public int N; public Tricky() { Effects.Ctors++; N = 42; }
    public bool Equals(Tricky v) { Effects.Typed++; return N == 0 && v.N == 7; }
    public override bool Equals(object? v) { Effects.Boxed++; return false; }
    public override int GetHashCode() => N;
}
public struct ObjectOnly
{
    public int N; public override bool Equals(object? v) { Effects.Boxed++; return v is ObjectOnly o && N == 0 && o.N == 7; }
    public override int GetHashCode() => N;
}
public struct Plain { public int N; }
public struct Explicit : IEquatable<Explicit>
{
    public int N; bool IEquatable<Explicit>.Equals(Explicit v) { Effects.Typed++; return N == v.N; }
}
public struct Throwing : IEquatable<Throwing>
{
    public int N; public bool Equals(Throwing v) { Effects.Typed++; throw Effects.Fault; }
}
public readonly record struct ValueRecord(int N);
public sealed class Owner<T> where T : struct { public T Value; }
internal sealed class ValueConverter<T>(Func<T, int> format, Func<int, T> parse) : XmlConverter<T> where T : struct
{
    public override T Read(global::System.Text.Xml.CoreXmlReader r, XmlSerializerOptions o) { Effects.Reads++; return parse(r.ReadElementContentAsInt()); }
    public override void Write(global::System.Text.Xml.CoreXmlWriter w, T v, XmlSerializerOptions o) { Interlocked.Increment(ref Effects.Writes); w.WriteString(format(v).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
}
internal static class Program
{
    private static int checks, passed; private static readonly List<(string Name, string Error)> failures = [];
    private static void Check(bool b) { if (!b) throw new Exception("Check " + (checks + 1)); checks++; }
    private static T Throws<T>(Action action) where T : Exception { try { action(); } catch (T e) when (typeof(T) != typeof(XmlProcessingException) || e.GetType() == typeof(XmlProcessingException)) { checks++; return e; } throw new Exception("Expected " + typeof(T)); }
    private static void Case(string name, Action action) { try { action(); passed++; } catch (Exception e) { failures.Add((name, e.ToString())); } }
    private static XmlPropertyInfo Member<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(string name, Func<object, T> get, Action<object, T>? set, XmlMemberKind kind = XmlMemberKind.Element, string namespaceUri = "", bool isRequired = false, int order = 0, Func<object, T, bool>? shouldSerialize = null) where T : struct
    {
        ArgumentNullException.ThrowIfNull(get);
        return new XmlPropertyInfo(name, typeof(T), o => get(o), set is null ? null : (o, v) => set(o, (T)v!), kind, namespaceUri, isRequired, order, shouldSerialize is null ? null : (o, v) => shouldSerialize(o, (T)v!), false, false);
    }
    private static void Study<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(string name, T seven, T nine, bool[] expected,
        int typed, int boxed, bool throws, Func<T, int> format, Func<int, T> parse) where T : struct
    {
        XmlPropertyInfo plan = null!;
        Func<object, T> get = o => { Interlocked.Increment(ref Effects.Gets); return ((Owner<T>)o).Value; };
        Action<object, T> set = (o, v) => { Interlocked.Increment(ref Effects.Sets); ((Owner<T>)o).Value = v; };
        Func<object, T, bool> predicate = (_, _) => { Interlocked.Increment(ref Effects.Predicates); return true; };
        Case(name + "-create-without-probes", () =>
        {
            Effects.Reset(); plan = Member("Value", get, set, order: -3, shouldSerialize: predicate);
            Check(plan.PropertyType == typeof(T)); Check(!plan.IsGetNullable && !plan.IsSetNullable);
            Check(plan.Order == -3 && !plan.IsRequired); Check(Effects.Ctors == 0 && Effects.Typed == 0 && Effects.Boxed == 0);
            Check(Effects.Gets == 0 && Effects.Sets == 0 && Effects.Predicates == 0);
        });
        Case(name + "-integrated-default-left-comparison", () =>
        {
            var values = new[] { default(T), seven, nine };
            var info = new XmlTypeInfo<Owner<T>>("n", () => new(), [plan]);
            var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
            options.Converters.Add(new ValueConverter<T>(format, parse));
            for (int i = 0; i < values.Length; i++)
            {
                Effects.Reset();
                if (throws) Check(ReferenceEquals(Effects.Fault, Throws<ApplicationException>(() => S.Serialize(new Owner<T> { Value = values[i] }, options, info))));
                else Check(S.Serialize(new Owner<T> { Value = values[i] }, options, info) == (expected[i] ? "<n />" : "<n><Value>" + format(values[i]) + "</Value></n>"));
                Check(Effects.Ctors == 0 && Effects.Gets == 1 && Effects.Predicates == 1);
                Check(Effects.Typed == typed && Effects.Boxed == boxed);
                Check(Effects.Writes == (throws || expected[i] ? 0 : 1));
            }
        });
        Case(name + "-typed-accessors-and-reads", () =>
        {
            var info = new XmlTypeInfo<Owner<T>>("n", () => new(), [plan]); var options = new XmlSerializerOptions(); options.Converters.Add(new ValueConverter<T>(format, parse));
            Effects.Reset(); Check(S.Serialize(new Owner<T> { Value = seven }, options, info) == "<n><Value>7</Value></n>");
            Check(Effects.Gets == 1 && Effects.Predicates == 1 && Effects.Writes == 1); Check(Effects.Ctors == 0 && Effects.Typed == 0 && Effects.Boxed == 0);
            Effects.Reset(); var value = S.Deserialize("<n><Value>9</Value></n>", options, info)!; Check(format(value.Value) == 9);
            Check(Effects.Sets == 1 && Effects.Reads == 1); Check(Effects.Gets == 0 && Effects.Predicates == 0 && Effects.Typed == 0 && Effects.Boxed == 0);
        });
        Case(name + "-contrary-actual-options-reuse", () =>
        {
            var info = new XmlTypeInfo<Owner<T>>("n", () => new(), [plan]);
            foreach (var condition in new[] { XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingNull })
            {
                var options = new XmlSerializerOptions { DefaultIgnoreCondition = condition }; options.Converters.Add(new ValueConverter<T>(format, parse));
                Effects.Reset(); Check(S.Serialize(new Owner<T> { Value = seven }, options, info) == "<n><Value>7</Value></n>");
                Check(Effects.Gets == 1 && Effects.Predicates == 1);
                Check(Effects.Typed == 0 && Effects.Boxed == 0 && Effects.Writes == 1 && Effects.Ctors == 0);
            }
        });
        Case(name + "-required-bypasses-existing-default-comparison", () =>
        {
            var required = Member("Value", get, set, isRequired: true); var info = new XmlTypeInfo<Owner<T>>("n", () => new(), [required]);
            var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }; options.Converters.Add(new ValueConverter<T>(format, parse));
            Effects.Reset(); Check(S.Serialize(new Owner<T> { Value = seven }, options, info) == "<n><Value>7</Value></n>");
            Check(Effects.Gets == 1 && Effects.Writes == 1); Check(Effects.Typed == 0 && Effects.Boxed == 0 && Effects.Ctors == 0);
        });
    }
    public static int Main(string[] args)
    {
        if (args.Length != 5) throw new ArgumentException("profile inputCore sha libraryCommit report");
        var version = typeof(S).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        if (Environment.Version.ToString() != "10.0.8" || Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(args[1]))) != args[2] || !version.EndsWith("+" + args[3], StringComparison.Ordinal)) throw new Exception("Core/runtime mismatch");
        Study("IEquatable", new Tricky { N = 7 }, new Tricky { N = 9 }, [false, true, false], 1, 0, false, static v => v.N, static n => new Tricky { N = n });
        Study("ObjectOnly", new ObjectOnly { N = 7 }, new ObjectOnly { N = 9 }, [false, true, false], 0, 1, false, static v => v.N, static n => new ObjectOnly { N = n });
        Study("Plain", new Plain { N = 7 }, new Plain { N = 9 }, [true, false, false], 0, 0, false, static v => v.N, static n => new Plain { N = n });
        Study("Explicit", new Explicit { N = 7 }, new Explicit { N = 9 }, [true, false, false], 1, 0, false, static v => v.N, static n => new Explicit { N = n });
        Study("Throwing", new Throwing { N = 7 }, new Throwing { N = 9 }, [], 1, 0, true, static v => v.N, static n => new Throwing { N = n });
        Study("Record", new ValueRecord(7), new ValueRecord(9), [true, false, false], 0, 0, false, static v => v.N, static n => new ValueRecord(n));
        Case("immutable-metadata-parallel-independent-values", () =>
        {
            var p = Member<Plain>("Value", static o => ((Owner<Plain>)o).Value, null);
            var info = new XmlTypeInfo<Owner<Plain>>("n", () => new(), [p]);
            var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
            options.Converters.Add(new ValueConverter<Plain>(v => v.N, n => new Plain { N = n }));
            var results = new string[32];
            Parallel.For(0, results.Length, n => results[n] = S.Serialize(new Owner<Plain> { Value = new() { N = n } }, options, info));
            Check(results[0] == "<n />"); Check(results.Skip(1).All(v => v.Contains("<Value>"))); Check(p.Set is null && options.IsReadOnly);
        });
        Case("existing-validation-and-typed-boundary", () =>
        {
            Check(Throws<ArgumentNullException>(() => Member<int>("v", null!, null)).ParamName == "get");
            Throws<XmlProcessingException>(() => Member<int>("bad name", _ => 0, null));
            Throws<ArgumentOutOfRangeException>(() => Member<int>("v", _ => 0, null, (XmlMemberKind)99));
            var p = Member<Plain>("v", _ => default, null, XmlMemberKind.Attribute);
            Throws<NotSupportedException>(() => new XmlTypeInfo<Owner<Plain>>("n", () => new(), [p]));
            var set = Member<int>("v", _ => 0, (_, _) => Effects.Sets++); Effects.Reset();
            Throws<InvalidCastException>(() => set.Set!(new object(), "bad")); Check(Effects.Sets == 0);
        });
        Case("scalar-Text-does-not-acquire-automatic-omission", () =>
        {
            var p = Member<int>("v", _ => 0, null, XmlMemberKind.Text); Check(p.PropertyType == typeof(int));
            var info = new XmlTypeInfo<Owner<int>>("n", () => new(), [p]);
            Check(S.Serialize(new Owner<int>(), new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }, info) == "<n>0</n>");
        });
        Case("current-ABI-converter-and-public-name-collision", () =>
        {
            CurrentCollisionEffects.Equalities = CurrentCollisionEffects.Writes = CurrentCollisionEffects.Collisions = 0;
            var converter = new CurrentCollisionValueConverter();
            var member = new XmlPropertyInfo("Value", typeof(CurrentCollisionValue), o => ((CurrentCollisionEnvelope)o).Value, (o,v) => ((CurrentCollisionEnvelope)o).Value = (CurrentCollisionValue)v!);
            var info = new XmlTypeInfo<CurrentCollisionEnvelope>("n", () => new(), [member]);
            var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }; options.Converters.Add(converter);
            Check(converter.Type == typeof(CurrentCollisionValue));
            Check(S.Serialize(new CurrentCollisionEnvelope { Value = new() { N = 7 } }, options, info) == "<n />");
            Check(CurrentCollisionEffects.Equalities == 1 && CurrentCollisionEffects.Writes == 0 && CurrentCollisionEffects.Collisions == 0);
            Check(S.Serialize(new CurrentCollisionEnvelope(), options, info) == "<n><Value>0</Value></n>");
            Check(CurrentCollisionEffects.Equalities == 2 && CurrentCollisionEffects.Writes == 1 && CurrentCollisionEffects.Collisions == 0);
            Check(S.Deserialize("<n><Value>9</Value></n>", options, info)!.Value.N == 9 && CurrentCollisionEffects.Equalities == 2 && CurrentCollisionEffects.Writes == 1 && CurrentCollisionEffects.Collisions == 0);
        });
        Case("invalid-legacy-getter-type-before-user-effects", () =>
        {
            var info = new XmlTypeInfo<Owner<Tricky>>("n", () => new(), [new XmlPropertyInfo("Value", typeof(Tricky), _ => "bad", null)]);
            var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }; options.Converters.Add(new ValueConverter<Tricky>(v => v.N, n => new() { N = n })); Effects.Reset();
            Check(Throws<ArgumentException>(() => S.Serialize(new Owner<Tricky>(), options, info)).ParamName is null);
            Check(Effects.Typed == 0 && Effects.Writes == 0 && Effects.Ctors == 0);
        });
        Case("unsupported-without-converter-keeps-old-fallback", () =>
        {
            var info = new XmlTypeInfo<Owner<Tricky>>("n", () => new(), [Member<Tricky>("Value", o => ((Owner<Tricky>)o).Value, null)]);
            var value = new Owner<Tricky> { Value = new() { N = 7 } }; Effects.Reset();
            Throws<NotSupportedException>(() => S.Serialize(value, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }, info));
            Check(Effects.Typed == 0 && Effects.Writes == 0 && Effects.Ctors == 0);
        });
        Case("known-scalar-zero-retains-old-fallback", () =>
        {
            var info = new XmlTypeInfo<Owner<int>>("n", () => new(), [Member<int>("Value", o => ((Owner<int>)o).Value, null)]);
            var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }; options.Converters.Add(new ValueConverter<int>(v => v, n => n)); Effects.Reset();
            Check(S.Serialize(new Owner<int>(), options, info) == "<n />"); Check(Effects.Writes == 0);
        });
        using var file = File.Create(args[4]); using var json = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true });
        json.WriteStartObject(); json.WriteString("verdict", failures.Count == 0 ? "PASS" : "FAIL"); json.WriteString("profile", args[0]); json.WriteString("runtime", Environment.Version.ToString());
        json.WriteString("inputCoreSha256", args[2]); json.WriteString("linkedCoreInformationalVersion", version); json.WriteBoolean("dynamicCodeSupported", RuntimeFeature.IsDynamicCodeSupported); json.WriteBoolean("dynamicCodeCompiled", RuntimeFeature.IsDynamicCodeCompiled);
        json.WriteNumber("passedCases", passed); json.WriteNumber("failedCases", failures.Count); json.WriteNumber("completedAssertions", checks);
        json.WriteString("scope", "INTEGRATED current-ABI package-only consumer / actual WhenDefault omission, declared default-left comparer, old-constructor metadata adapters and current-ABI public-name collision witness; finite six comparer shapes, not historical converter PE binary compatibility, universal AOT or clean-linker support.");
        json.WriteStartArray("failures"); foreach (var f in failures) { json.WriteStartObject(); json.WriteString("name", f.Name); json.WriteString("error", f.Error); json.WriteEndObject(); } json.WriteEndArray(); json.WriteEndObject(); json.Flush(); return failures.Count == 0 ? 0 : 1;
    }
}

public sealed class CurrentCollisionEnvelope { public CurrentCollisionValue Value; }
