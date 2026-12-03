using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class GeneratedCaseInsensitiveTests
{
    private const string Alias = "<wire iD='11'><vALuE>17</vALuE></wire>";
    private const string Exact = "<wire Id=\"11\"><Value>17</Value></wire>";

    [Theory]
    [InlineData(0, true)] [InlineData(1, true)] [InlineData(2, true)]
    [InlineData(3, false)] [InlineData(4, false)] [InlineData(5, false)] [InlineData(6, true)]
    public void Profiles_select_actual_options_across_four_reads_and_four_writes(int profile, bool enabled)
    {
        var context = Context(profile);
        int before = GeneratedCaseInsensitivePair.Created;
        var info = context.GetTypeInfo(typeof(GeneratedCaseInsensitivePair));
        Assert.NotNull(info); Assert.Equal(before, GeneratedCaseInsensitivePair.Created);
        Assert.Same(info, context.GetTypeInfo(typeof(GeneratedCaseInsensitivePair)));
        var options = context.Options;
        Assert.Equal(enabled, options.PropertyNameCaseInsensitive); Assert.True(options.IsReadOnly);
        Assert.Same(context, options.TypeInfoResolver); Assert.Same(options, context.Options);
        Assert.Throws<InvalidOperationException>(() => options.PropertyNameCaseInsensitive = !enabled);
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(Alias, context), enabled ? 11 : 0, enabled ? 17 : 0, enabled ? 2 : 0);
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(Exact, context));
        Check(Assert.IsType<GeneratedCaseInsensitivePair>(Serializer.Deserialize(Exact, typeof(GeneratedCaseInsensitivePair), context)));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Exact));
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(input, context)); Assert.True(input.CanRead);
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(Encoding.UTF8.GetBytes(Exact).AsSpan(), context));
        var value = new GeneratedCaseInsensitivePair { Id = 11, Value = 17 };
        Assert.Equal(Exact, Serializer.Serialize(value, context));
        Assert.Equal(Exact, Serializer.Serialize(value, typeof(GeneratedCaseInsensitivePair), context));
        Assert.Equal(Exact, Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(value, context)));
        using var output = new MemoryStream(); Serializer.Serialize(output, value, context);
        Assert.True(output.CanWrite); Assert.Equal(Exact, Encoding.UTF8.GetString(output.ToArray()));
    }

    [Fact]
    public void Fresh_defaults_shared_definitions_and_explicit_options_do_not_merge_or_rebind()
    {
        var context = new CaseInsensitiveGeneratedContext();
        var raw = context.ProbeFactory()!; var other = context.ProbeFactory()!;
        Assert.NotSame(raw, other); Assert.True(raw.PropertyNameCaseInsensitive); Assert.True(other.PropertyNameCaseInsensitive);
        Assert.False(raw.IsReadOnly); Assert.False(other.IsReadOnly); Assert.Null(raw.TypeInfoResolver); Assert.Null(other.TypeInfoResolver);
        Assert.NotSame(context.Options, new CaseInsensitiveGeneratedContext().Options);
        var supplied = new XmlSerializerOptions { PropertyNameCaseInsensitive = false };
        var bound = new CaseInsensitiveGeneratedContext(supplied);
        Assert.Same(supplied, bound.Options); Assert.Same(bound, supplied.TypeInfoResolver); Assert.True(supplied.IsReadOnly);
        Assert.False(supplied.PropertyNameCaseInsensitive); Assert.Same(context.GeneratedCaseInsensitivePair, bound.GeneratedCaseInsensitivePair);
        var external = new XmlSerializerOptions { TypeInfoResolver = context };
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(Alias, external), 0, 0, 0);
        Check(Serializer.Deserialize(Alias, new XmlSerializerOptions { PropertyNameCaseInsensitive = true }, context.GeneratedCaseInsensitivePair));
        Check(Serializer.Deserialize(Alias, new XmlSerializerOptions(), context.GeneratedCaseInsensitivePair), 0, 0, 0);
        var copy = new XmlSerializerOptions(context.Options);
        Assert.True(copy.PropertyNameCaseInsensitive); Assert.False(copy.IsReadOnly); Assert.Same(context, copy.TypeInfoResolver);
        copy.PropertyNameCaseInsensitive = false; Assert.True(context.Options.PropertyNameCaseInsensitive);
    }

    [Fact]
    public void Generated_collision_is_read_local_not_context_metadata_or_write_prevalidation()
    {
        var context = new CollidingCaseGeneratedContext(); int before = GeneratedCaseCollision.Created;
        var info = context.GeneratedCaseCollision;
        Assert.Equal(before, GeneratedCaseCollision.Created); Assert.True(context.Options.PropertyNameCaseInsensitive);
        string xml = Serializer.Serialize(new GeneratedCaseCollision { First = 11, Second = 17 }, context);
        Assert.Contains("<Name>11</Name>", xml); Assert.Contains("<name>17</name>", xml);
        before = GeneratedCaseCollision.Created;
        var error = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<GeneratedCaseCollision>("<collision/>", context));
        Assert.Contains("ambiguous", error.Message); Assert.Equal(before, GeneratedCaseCollision.Created);
        Assert.Same(info, context.GeneratedCaseCollision);
    }

    [Fact]
    public void Generated_flag_keeps_DTD_denial_and_borrowed_input_ownership()
    {
        foreach (bool allowDtd in new[] { false, true })
        {
            var context = new CaseInsensitiveGeneratedContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true, AllowDtd = allowDtd });
            const string external = "<!DOCTYPE wire [<!ENTITY e SYSTEM 'urn:stx:blocked'>]><wire iD='11'><vALuE>&e;</vALuE></wire>";
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(external));
            var error = Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<GeneratedCaseInsensitivePair>(input, context));
            Assert.Contains(allowDtd ? "External XML entities and DTDs are not permitted." : "DTD", error.Message);
            Assert.True(input.CanRead);
            if (allowDtd)
                Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>("<!DOCTYPE wire [<!ENTITY e '17'>]><wire iD='11'><vALuE>&e;</vALuE></wire>", context));
        }
    }

    [Fact]
    public void Roots_namespaces_and_structural_names_remain_exact_with_safe_parallel_readers()
    {
        var context = new CaseInsensitiveGeneratedContext();
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<GeneratedCaseInsensitivePair>("<Wire/>", context));
        Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>("<wire iD='11'><vALuE xmlns='urn:wrong'>17</vALuE></wire>", context), 11, 0, 1);
        Assert.Empty(Serializer.Deserialize<List<int>>("<List><item>17</item></List>", context)!);
        Assert.Equal(17, Assert.Single(Serializer.Deserialize<List<int>>("<List><Item>17</Item></List>", context)!));
        var frozen = context.Options;
        Parallel.For(0, 32, _ => { Check(Serializer.Deserialize<GeneratedCaseInsensitivePair>(Alias, context)); Assert.Same(frozen, context.Options); });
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
        Assert.NotNull(value); Assert.Equal(id, value.Id); Assert.Equal(number, value.Value);
        Assert.Equal(assignments, value.Assignments); Assert.Equal(1, value.Before); Assert.Equal(1, value.After);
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
