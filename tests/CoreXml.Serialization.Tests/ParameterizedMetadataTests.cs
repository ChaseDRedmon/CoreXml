using System.Collections.Concurrent;
using System.Text;
using CoreXml;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ParameterizedMetadataTests
{
    private const string Input = "<row id='7'><p:alias xmlns:p='urn:n'>Alice</p:alias></row>";
    private static XmlPropertyInfo Id(bool required = false) => new("id", typeof(int), o => ((ConstructorRow)o).Id,
        static (_, _) => throw new InvalidOperationException("bound setter must not run"), XmlMemberKind.Attribute, "", required, 10);
    private static XmlPropertyInfo Name(bool required = false) => new("alias", typeof(string), o => ((ConstructorRow)o).Name,
        static (_, _) => throw new InvalidOperationException("bound setter must not run"), XmlMemberKind.Element, "urn:n", required, -10);
    private static ConstructorRow Create(object?[] args) => new((int)args[1]!, (string?)args[0]);
    private static XmlTypeInfo<ConstructorRow> Info(Func<object?[], ConstructorRow>? creator = null, bool required = false, List<string>? trace = null)
    {
        var id = Id(); var name = Name(required);
        return new("row", null, [id, name], "", null, null,
            trace is null ? null : _ => trace.Add("before"), trace is null ? null : _ => trace.Add("after"), null,
            creator ?? Create, [name, id], ["fallback", 9]);
    }
    private static XmlTypeInfo Untyped(Type type, XmlPropertyInfo[] properties, XmlPropertyInfo[] parameters, object?[] defaults,
        Func<object?[], object>? creator = null, Func<object>? zero = null) =>
        new(type, "row", zero, properties, "", null, null, null, null, null, creator ?? (a => Create(a)), parameters, defaults);
    private static void Row(ConstructorRow row, int id = 7, string? name = "Alice") { row.Id.ShouldBe(id); row.Name.ShouldBe(name); }

    [Test]
    public void Explicit_typed_and_untyped_metadata_routes_share_wire_and_argument_order_not_property_sort_order()
    {
        int calls = 0; var trace = new List<string>(); var info = Info(a => { calls++; trace.Add("create"); a.ShouldBe(new object?[] { "Alice", 7 }); return Create(a); }, trace: trace);
        info.CreateObject.ShouldBeNull(); info.CreateObjectWithArgs.ShouldNotBeNull(); info.Properties[0].Name.ShouldBe("alias"); info.ConstructorParameters[0].Name.ShouldBe("alias");
        var options = new XmlSerializerOptions(); var bytes = Encoding.UTF8.GetBytes(Input);
        Row(S.Deserialize<ConstructorRow>(Input, options, info)!); Row(S.Deserialize(Input, options, (XmlTypeInfo)info) as ConstructorRow ?? throw new Exception());
        Row(S.Deserialize<ConstructorRow>(Input.AsSpan(), options, info)!); Row(S.Deserialize<ConstructorRow>(bytes, options, info)!);
        using var source = new MemoryStream(bytes); Row(S.Deserialize<ConstructorRow>(source, options, info)!); source.CanRead.ShouldBeTrue();
        Row(S.Deserialize(Input.AsSpan(), options, (XmlTypeInfo)info).ShouldBeOfType<ConstructorRow>());
        Row(S.Deserialize(bytes.AsSpan(), options, (XmlTypeInfo)info).ShouldBeOfType<ConstructorRow>());
        using var untypedSource = new MemoryStream(bytes); Row(S.Deserialize(untypedSource, options, (XmlTypeInfo)info).ShouldBeOfType<ConstructorRow>()); untypedSource.CanRead.ShouldBeTrue();
        calls.ShouldBe(8); NUnit.Framework.Assert.That(trace, Is.EqualTo(Enumerable.Repeat(new[] { "create", "before", "after" }, 8).SelectMany(x => x)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var value = new ConstructorRow(7, "Alice"); string xml = S.Serialize(value, options, info);
        var root = XElement.Parse(xml); root.Name.ShouldBe(XName.Get("row")); ((string?)root.Attribute("id")).ShouldBe("7");
        var element = root.Elements().ShouldHaveSingleItem(); element.Name.ShouldBe(XName.Get("alias", "urn:n")); element.Value.ShouldBe("Alice"); calls.ShouldBe(8);
        using var output = new MemoryStream(); S.Serialize(output, value, options, info); output.CanWrite.ShouldBeTrue(); Encoding.UTF8.GetString(output.ToArray()).ShouldBe(xml);
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, options, info)).ShouldBe(xml);
    }

    [Test]
    public void Explicit_member_identity_not_output_sort_controls_argument_position()
    {
        var id = Id(); var name = Name();
        var info = new XmlTypeInfo<ConstructorRow>("row", null, [id, name], "", null, null, null, null, null,
            a => { a.ShouldBe(new object?[] { 7, "Alice" }); return new((int)a[0]!, (string?)a[1]); }, [id, name], [9, "fallback"]);
        info.Properties[0].ShouldBeSameAs(name); info.ConstructorParameters[0].ShouldBeSameAs(id); Row(S.Deserialize<ConstructorRow>(Input, new(), info)!);
        Row(S.Deserialize<ConstructorRow>("<row id='7'><alias xmlns='urn:n'>Alice</alias></row>", new(), info)!);
    }

    [Test]
    public void Missing_nil_empty_required_and_text_occurrence_remain_distinct()
    {
        int calls = 0; var info = Info(a => { calls++; return Create(a); });
        Row(S.Deserialize<ConstructorRow>("<row/>", new(), info)!, 9, "fallback");
        Row(S.Deserialize<ConstructorRow>("<row id='0'><alias xmlns='urn:n' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></row>", new(), info)!, 0, null);
        Row(S.Deserialize<ConstructorRow>("<row><alias xmlns='urn:n'/></row>", new(), info)!, 9, "");
        S.Deserialize<ConstructorRow>("<row xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", new(), info).ShouldBeNull(); calls.ShouldBe(3);
        var required = Info(_ => throw new Exception("must not create"), required: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConstructorRow>("<row/>", new(), required));
        var text = new XmlPropertyInfo("", typeof(string), o => ((ConstructorText)o).Value, null, XmlMemberKind.Text, "", true);
        var textInfo = new XmlTypeInfo<ConstructorText>("text", null, [text], "", null, null, null, null, null, a => new((string)a[0]!), [text], ["missing"]);
        S.Deserialize<ConstructorText>("<text/>", new(), textInfo)!.Value.ShouldBe("");
    }

    [Test]
    public void Malformed_unknown_duplicate_and_required_fail_before_creator_and_callbacks()
    {
        int calls = 0; var trace = new List<string>(); var info = Info(a => { calls++; return Create(a); }, trace: trace);
        var strict = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        foreach (string xml in new[] { "<row id='bad'/>", "<row><alias xmlns='urn:n'>a</alias><alias xmlns='urn:n'>b</alias></row>", "<row><unknown/></row>", "<row><alias xmlns='urn:n'>unfinished", "<!DOCTYPE row [<!ENTITY x 'a'>]><row/>" })
        {
            if (xml.Contains("id='bad'", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<ConstructorRow>(xml, strict, info));
            else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConstructorRow>(xml, strict, info));
        }
        calls.ShouldBe(0); trace.ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ConstructorRow>("<row/><!--ok--><row/>", strict, info));
        calls.ShouldBe(1); NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); // Object completion is not document completion.
    }

    [Test]
    public void Creator_arrays_are_distinct_and_retained_unchanged_after_success_and_failure()
    {
        var retained = new List<object?[]>(); var info = Info(a => { retained.Add(a); return Create(a); });
        Row(S.Deserialize<ConstructorRow>(Input, new(), info)!); Row(S.Deserialize<ConstructorRow>(Input, new(), info)!);
        retained[1].ShouldNotBeSameAs(retained[0]); retained.ShouldAllMatch(a => a.ShouldBe(new object?[] { "Alice", 7 }));
        var owned = new ApplicationException("owned creator"); var trace = new List<string>();
        var failed = Info(a => { retained.Add(a); throw owned; }, trace: trace);
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<ConstructorRow>(Input, new(), failed)).ShouldBeSameAs(owned); trace.ShouldBeEmpty();
        retained[2].ShouldBe(new object?[] { "Alice", 7 }); retained[2].ShouldNotBeSameAs(retained[0]);
    }

    [Test]
    public void Wrong_or_null_result_and_callback_failures_are_terminal_without_disposal_or_fallback()
    {
        var id = Id(); var name = Name(); var wrong = new ConstructorDisposable();
        foreach (object? result in new object?[] { null, wrong })
        {
            int calls = 0; var info = Untyped(typeof(ConstructorRow), [id, name], [name, id], ["fallback", 9], _ => { calls++; return result!; });
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(Input, new XmlSerializerOptions(), info)); calls.ShouldBe(1); wrong.Disposed.ShouldBeFalse();
        }
        var owned = new ApplicationException("owned before callback"); int creates = 0, after = 0;
        var callbackInfo = new XmlTypeInfo<ConstructorRow>("row", null, [id, name], "", null, null, _ => throw owned, _ => after++, null,
            a => { creates++; return Create(a); }, [name, id], ["fallback", 9]);
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<ConstructorRow>(Input, new(), callbackInfo)).ShouldBeSameAs(owned); creates.ShouldBe(1); after.ShouldBe(0);
    }

    [Test]
    public void Metadata_sequences_are_shallow_snapshots_and_validate_without_model_probes()
    {
        int calls = 0; var id = Id(); var name = Name(); var properties = new[] { id, name }; var parameters = new[] { name, id }; object?[] defaults = ["fallback", 9];
        var info = Untyped(typeof(ConstructorRow), properties, parameters, defaults, a => { calls++; return Create(a); });
        properties[0] = name; parameters[0] = id; defaults[0] = "changed"; calls.ShouldBe(0);
        info.ConstructorParameters[0].ShouldBeSameAs(name); info.ConstructorParameterDefaults[0].ShouldBe("fallback"); Row(S.Deserialize("<row/>", new XmlSerializerOptions(), info).ShouldBeOfType<ConstructorRow>(), 9, "fallback");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Untyped(typeof(ConstructorRow), [], [], []));
        var many = Enumerable.Range(0, 33).Select(i => new XmlPropertyInfo("P" + i, typeof(int), _ => throw new Exception(), null)).ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Untyped(typeof(ConstructorRow), many, many, Enumerable.Repeat<object?>(0, 33).ToArray()));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Untyped(typeof(ConstructorRow), [id, name], [id, id], [1, 1]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Untyped(typeof(ConstructorRow), [id, name], [Name(), id], ["fallback", 9]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Untyped(typeof(ConstructorRow), [id, name], [name, id], ["fallback", null]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Untyped(typeof(ConstructorRow), [id, name], [name, id], ["fallback", "wrong"]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Untyped(typeof(ConstructorRow), [id, name], [name, id], ["fallback", 9], zero: () => throw new Exception()));
        var collection = new XmlPropertyInfo("items", typeof(List<int>), _ => throw new Exception(), null);
        var collectionInfo = Untyped(typeof(ConstructorRow), [collection], [collection], [null]);
        collectionInfo.CreateObjectWithArgs.ShouldNotBeNull(); collectionInfo.ConstructorParameters.ShouldHaveSingleItem();
        var asyncSeq = new XmlPropertyInfo("stream", typeof(IAsyncEnumerable<int>), _ => throw new Exception(), null);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Untyped(typeof(ConstructorRow), [asyncSeq], [asyncSeq], [null])); calls.ShouldBe(1);
    }

    [Test]
    public void Explicit_root_authority_does_not_enable_resolver_or_generator_constructor_discovery()
    {
        int calls = 0; var info = Info(a => { calls++; return Create(a); });
        var resolver = new OneInfo(info); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        Row(S.Deserialize<ConstructorRow>(Input, options)!); calls.ShouldBe(1);
        Row(S.Deserialize<ConstructorRow>(Input, options, info)!); calls.ShouldBe(2);
        Row(S.Deserialize<ConstructorRow>("<ConstructorRow/>")!, 0, null);
    }

    [Test]
    public void Legacy_factory_get_only_behavior_and_new_metadata_defaults_are_not_retargeted()
    {
        var name = new XmlPropertyInfo("alias", typeof(string), o => ((ConstructorRow)o).Name, null, XmlMemberKind.Element, "urn:n");
        int calls = 0, before = 0; var info = new XmlTypeInfo<ConstructorRow>("row", () => { calls++; return new(9, "initial"); }, [name], "", null, null, _ => before++, null);
        info.CreateObjectWithArgs.ShouldBeNull(); info.ConstructorParameters.ShouldBeEmpty(); info.ConstructorParameterDefaults.ShouldBeEmpty();
        Row(S.Deserialize<ConstructorRow>("<row/>", new(), info)!, 9, "initial");
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<ConstructorRow>("<row><alias xmlns='urn:n'>x</alias></row>", new(), info)); calls.ShouldBe(2); before.ShouldBe(2);
    }

    [Test]
    public void Concurrent_reads_share_definitions_not_argument_vectors()
    {
        var retained = new ConcurrentBag<object?[]>(); var info = Info(a => { retained.Add(a); return Create(a); }); var options = new XmlSerializerOptions(); options.MakeReadOnly();
        Parallel.For(0, 16, _ => Row(S.Deserialize<ConstructorRow>(Input, options, info)!));
        retained.Count.ShouldBe(16); retained.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16); retained.ShouldAllMatch(a => a.ShouldBe(new object?[] { "Alice", 7 }));
    }
    [Test]
    public void Maximum_scalar_slots_work_and_unsupported_or_incomplete_definitions_do_not_activate()
    {
        var members = Enumerable.Range(0, 32).Select(i => new XmlPropertyInfo("P" + i, typeof(int), _ => 0, null)).ToArray();
        int calls = 0;
        var info = Untyped(typeof(ConstructorRow), members, members, Enumerable.Repeat<object?>(0, 32).ToArray(), a => { calls++; a.ShouldBe(Enumerable.Range(0, 32).Cast<object?>()); return new ConstructorRow((int)a[31]!, "full"); });
        string xml = "<row>" + string.Concat(Enumerable.Range(0, 32).Select(i => $"<P{i}>{i}</P{i}>")) + "</row>";
        Row(S.Deserialize(xml, new XmlSerializerOptions(), info).ShouldBeOfType<ConstructorRow>(), 31, "full"); calls.ShouldBe(1);
        var id = Id(); var name = Name();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Untyped(typeof(List<int>), [id], [id], [0]));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Untyped(typeof(OneInfo), [id], [id], [0]));
        Untyped(typeof(ConstructorRow), [id, name], [id], [0]).ConstructorParameters.ShouldHaveSingleItem();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Untyped(typeof(ConstructorRow), [id], [id], []));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlTypeInfo<ConstructorRow>("row", null, [id, name], "", null, null, null, null, null, null!, [name, id], [null, 0]));
    }

    [Test]
    public void Mutable_scalar_default_references_are_not_deep_frozen_or_cloned()
    {
        byte[] bytes = [1]; var frames = new List<object?[]>();
        var p = new XmlPropertyInfo("bytes", typeof(byte[]), o => ((ConstructorBlob)o).Bytes, null);
        var info = new XmlTypeInfo<ConstructorBlob>("blob", null, [p], "", null, null, null, null, null,
            a => { frames.Add(a); return new((byte[]?)a[0]); }, [p], [bytes]);
        S.Deserialize<ConstructorBlob>("<blob/>", new(), info)!.Bytes.ShouldBeSameAs(bytes); bytes[0] = 9;
        var second = S.Deserialize<ConstructorBlob>("<blob/>", new(), info)!; second.Bytes.ShouldBeSameAs(bytes); second.Bytes![0].ShouldBe((byte)9);
        frames[1].ShouldNotBeSameAs(frames[0]); frames[0][0].ShouldBeSameAs(bytes); info.ConstructorParameterDefaults[0].ShouldBeSameAs(bytes);
    }

    private sealed class OneInfo(XmlTypeInfo info) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null; }
}

public sealed class ConstructorRow(int id, string? name)
{
    public int Id { get; } = id;
    public string? Name { get; } = name;
}
public sealed class ConstructorText(string value) { public string Value { get; } = value; }
public sealed class ConstructorDisposable : IDisposable { public bool Disposed; public void Dispose() => Disposed = true; }
public sealed class ConstructorBlob(byte[]? bytes) { public byte[]? Bytes { get; } = bytes; }
