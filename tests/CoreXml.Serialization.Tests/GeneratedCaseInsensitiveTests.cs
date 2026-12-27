using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Serialized because tests assert deltas on the static GeneratedCaseInsensitivePair.Created counter.
[NonParallelizable]
public sealed class GeneratedCaseInsensitiveTests
{
    private const string Alias = "<wire iD='11'><vALuE>17</vALuE></wire>";
    private const string Exact = "<wire Id=\"11\"><Value>17</Value></wire>";
    [TestCase(0,true)] [TestCase(1,true)] [TestCase(2,true)]
    [TestCase(3,false)] [TestCase(4,false)] [TestCase(5,false)] [TestCase(6,true)]
    public void Profiles_select_actual_options_across_four_reads_and_four_writes(int profile, bool enabled)
    {
        var context = Context(profile);
        int before = GeneratedCaseInsensitivePair.Created;
        var info = context.GetTypeInfo(typeof(GeneratedCaseInsensitivePair));
        info.ShouldNotBeNull(); GeneratedCaseInsensitivePair.Created.ShouldBe(before);
        context.GetTypeInfo(typeof(GeneratedCaseInsensitivePair)).ShouldBeSameAs(info);
        var options = context.Options;
        options.PropertyNameCaseInsensitive.ShouldBe(enabled); options.IsReadOnly.ShouldBeTrue();
        options.TypeInfoResolver.ShouldBeSameAs(context); context.Options.ShouldBeSameAs(options);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.PropertyNameCaseInsensitive = !enabled);
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(Alias, context), enabled ? 11 : 0, enabled ? 17 : 0, enabled ? 2 : 0);
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(Exact, context));
        Check(Serializer.Deserialize(Exact, typeof(GeneratedCaseInsensitivePair), context).ShouldBeOfType<GeneratedCaseInsensitivePair>());
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Exact));
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(input, context)); input.CanRead.ShouldBeTrue();
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(Encoding.UTF8.GetBytes(Exact).AsSpan(), context));
        var value = new GeneratedCaseInsensitivePair { Id = 11, Value = 17 };
        Serializer.Serialize(value, context).ShouldBe(Exact);
        Serializer.Serialize(value, typeof(GeneratedCaseInsensitivePair), context).ShouldBe(Exact);
        Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(value, context)).ShouldBe(Exact);
        using var output = new MemoryStream(); Serializer.Serialize(output, value, context);
        output.CanWrite.ShouldBeTrue(); Encoding.UTF8.GetString(output.ToArray()).ShouldBe(Exact);
    }

    [Test]
    public void Fresh_defaults_shared_definitions_and_explicit_options_do_not_merge_or_rebind()
    {
        var context = new CaseInsensitiveGeneratedContext();
        var raw = context.ProbeFactory()!; var other = context.ProbeFactory()!;
        other.ShouldNotBeSameAs(raw); raw.PropertyNameCaseInsensitive.ShouldBeTrue(); other.PropertyNameCaseInsensitive.ShouldBeTrue();
        raw.IsReadOnly.ShouldBeFalse(); other.IsReadOnly.ShouldBeFalse(); raw.TypeInfoResolver.ShouldBeNull(); other.TypeInfoResolver.ShouldBeNull();
        new CaseInsensitiveGeneratedContext().Options.ShouldNotBeSameAs(context.Options);
        var supplied = new XmlSerializerOptions { PropertyNameCaseInsensitive = false };
        var bound = new CaseInsensitiveGeneratedContext(supplied);
        bound.Options.ShouldBeSameAs(supplied); supplied.TypeInfoResolver.ShouldBeSameAs(bound); supplied.IsReadOnly.ShouldBeTrue();
        supplied.PropertyNameCaseInsensitive.ShouldBeFalse(); bound.GeneratedCaseInsensitivePair.ShouldBeSameAs(context.GeneratedCaseInsensitivePair);
        var external = new XmlSerializerOptions { TypeInfoResolver = context };
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(Alias, external), 0, 0, 0);
        Check(Serializer.Deserialize(Alias, new XmlSerializerOptions { PropertyNameCaseInsensitive = true }, context.GeneratedCaseInsensitivePair));
        Check(Serializer.Deserialize(Alias, new XmlSerializerOptions(), context.GeneratedCaseInsensitivePair), 0, 0, 0);
        var copy = new XmlSerializerOptions(context.Options);
        copy.PropertyNameCaseInsensitive.ShouldBeTrue(); copy.IsReadOnly.ShouldBeFalse(); copy.TypeInfoResolver.ShouldBeSameAs(context);
        copy.PropertyNameCaseInsensitive = false; context.Options.PropertyNameCaseInsensitive.ShouldBeTrue();
    }

    [Test]
    public void Generated_collision_is_read_local_not_context_metadata_or_write_prevalidation()
    {
        var context = new CollidingCaseGeneratedContext(); int before = GeneratedCaseCollision.Created;
        var info = context.GeneratedCaseCollision;
        GeneratedCaseCollision.Created.ShouldBe(before); context.Options.PropertyNameCaseInsensitive.ShouldBeTrue();
        string xml = Serializer.Serialize(new GeneratedCaseCollision { First = 11, Second = 17 }, context);
        xml.ShouldContain("<Name>11</Name>",Shouldly.Case.Sensitive); xml.ShouldContain("<name>17</name>",Shouldly.Case.Sensitive);
        before = GeneratedCaseCollision.Created;
        var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<GeneratedCaseCollision>("<collision/>", context));
        error.Message.ShouldContain("ambiguous",Shouldly.Case.Sensitive); GeneratedCaseCollision.Created.ShouldBe(before);
        context.GeneratedCaseCollision.ShouldBeSameAs(info);
    }

    [Test]
    public void Generated_flag_keeps_DTD_denial_and_borrowed_input_ownership()
    {
        foreach (bool allowDtd in new[] { false, true })
        {
            var context = new CaseInsensitiveGeneratedContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true, AllowDtd = allowDtd });
            const string external = "<!DOCTYPE wire [<!ENTITY e SYSTEM 'urn:stx:blocked'>]><wire iD='11'><vALuE>&e;</vALuE></wire>";
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(external));
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<GeneratedCaseInsensitivePair>(input, context));
            error.Message.ShouldContain(allowDtd ? "External XML entities and DTDs are not permitted." : "DTD",Shouldly.Case.Sensitive);
            input.CanRead.ShouldBeTrue();
            if (allowDtd)
                Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>("<!DOCTYPE wire [<!ENTITY e '17'>]><wire iD='11'><vALuE>&e;</vALuE></wire>", context));
        }
    }

    [Test]
    public void Roots_namespaces_and_structural_names_remain_exact_with_safe_parallel_readers()
    {
        var context = new CaseInsensitiveGeneratedContext();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<GeneratedCaseInsensitivePair>("<Wire/>", context));
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>("<wire iD='11'><vALuE xmlns='urn:wrong'>17</vALuE></wire>", context), 11, 0, 1);
        (Serializer.Deserialize<List<int>>("<List><item>17</item></List>", context)!).ShouldBeEmpty();
        (Serializer.Deserialize<List<int>>("<List><Item>17</Item></List>", context)!).ShouldHaveSingleItem().ShouldBe(17);
        var frozen = context.Options;
        Parallel.For(0, 32, _ => { Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(Alias, context)); context.Options.ShouldBeSameAs(frozen); });
    }

    private static XmlSerializerContext Context(int profile) => profile switch
    {
        0 => CaseInsensitiveGeneratedContext.Default,
        1 => new CaseInsensitiveGeneratedContext(),
        2 => new CaseInsensitiveGeneratedContext(null),
        3 => new CaseInsensitiveGeneratedContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = false }),
        4 => new CaseSensitiveGeneratedContext(),
        5 => new OmittedCaseSettingGeneratedContext(),
        _ => new CaseSensitiveGeneratedContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true })
    };
    private static void Check(GeneratedCaseInsensitivePair? value, int id = 11, int number = 17, int assignments = 2)
    {
        value.ShouldNotBeNull(); value.Id.ShouldBe(id); value.Value.ShouldBe(number);
        value.Assignments.ShouldBe(assignments); value.Before.ShouldBe(1); value.After.ShouldBe(1);
    }
}

[XmlRoot("wire")]
public sealed class GeneratedCaseInsensitivePair : IXmlOnDeserializing, IXmlOnDeserialized
{
    internal static int Created;
    public GeneratedCaseInsensitivePair() => Interlocked.Increment(ref Created);
    private int _id, _value;
    public int Assignments, Before, After;
    [XmlAttribute("Id")] public int Id { get => _id; set { _id = value; Assignments++; } }
    [XmlElement("Value")] public int Value { get => _value; set { _value = value; Assignments++; } }
    public void OnDeserializing() => Before++;
    public void OnDeserialized() => After++;
}

[XmlSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[XmlSerializable(typeof(GeneratedCaseInsensitivePair))]
public partial class CaseInsensitiveGeneratedContext : XmlSerializerContext
{
    public XmlSerializerOptions? ProbeFactory() => CreateGeneratedOptions();
}
[XmlSourceGenerationOptions(PropertyNameCaseInsensitive = false)]
[XmlSerializable(typeof(GeneratedCaseInsensitivePair))]
public partial class CaseSensitiveGeneratedContext : XmlSerializerContext;
[XmlSerializable(typeof(GeneratedCaseInsensitivePair))]
public partial class OmittedCaseSettingGeneratedContext : XmlSerializerContext;

[XmlRoot("collision")]
public sealed class GeneratedCaseCollision
{
    internal static int Created;
    public GeneratedCaseCollision() => Interlocked.Increment(ref Created);
    [XmlElement("Name")] public int First { get; set; }
    [XmlElement("name")] public int Second { get; set; }
}
[XmlSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[XmlSerializable(typeof(GeneratedCaseCollision))]
public partial class CollidingCaseGeneratedContext : XmlSerializerContext;
