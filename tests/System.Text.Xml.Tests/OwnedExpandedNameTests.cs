using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Root-name ABI and finite wire witnesses, not complete Core XML independence.
public sealed class OwnedExpandedNameTests
{
    [Theory]
    [InlineData(null, null, true)]
    [InlineData("", "", true)]
    [InlineData("name", null, false)]
    [InlineData(null, "urn:wire", false)]
    public void Null_components_normalize_to_empty(string? name, string? namespaceUri, bool empty)
    {
        var value = new XmlExpandedName(name, namespaceUri);
        Assert.Equal(name ?? "", value.Name);
        Assert.Equal(namespaceUri ?? "", value.Namespace);
        Assert.Equal(empty, value.IsEmpty);
        Assert.Equal(new XmlExpandedName(name ?? "", namespaceUri ?? ""), value);
        Assert.Equal(new XmlExpandedName(name ?? "", namespaceUri ?? "").GetHashCode(), value.GetHashCode());
        Assert.Equal(new XmlExpandedName("name", ""), new XmlExpandedName("name"));
    }

    [Theory]
    [InlineData("name", "urn:wire", true)]
    [InlineData("Name", "urn:wire", false)]
    [InlineData("name", "urn:Wire", false)]
    [InlineData("name", "urn:other", false)]
    [InlineData("name", "", false)]
    [InlineData("na\u0301me", "urn:wire", false)]
    public void Equality_is_ordinal_over_both_components(string name, string namespaceUri, bool equal)
    {
        var left = new XmlExpandedName("náme", "urn:wire");
        var decomposed = new XmlExpandedName("na\u0301me", "urn:wire");
        Assert.NotEqual(left, decomposed); // No Unicode normalization.
        left = new XmlExpandedName("name", "urn:wire");
        var right = new XmlExpandedName(name, namespaceUri);
        Assert.Equal(equal, left.Equals(right));
        Assert.Equal(equal, left.Equals((object)right));
        Assert.Equal(equal, left == right);
        Assert.Equal(!equal, left != right);
        Assert.Equal(equal, new HashSet<XmlExpandedName> { left }.Contains(right));
        if (equal) Assert.Equal(left.GetHashCode(), right.GetHashCode());
        Assert.False(left.Equals(null));
        Assert.False(left.Equals("name"));
        Assert.True(left != null);
    }

    [Theory]
    [InlineData(null, null, "")]
    [InlineData("name", "", "name")]
    [InlineData("name", "urn:wire", "urn:wire:name")]
    [InlineData("", "urn:wire", "urn:wire:")]
    public void String_form_preserves_namespace_and_local_name(string? name, string? namespaceUri, string expected)
        => Assert.Equal(expected, new XmlExpandedName(name, namespaceUri).ToString());

    [Fact]
    public void Public_properties_are_immutable_and_RootName_is_precisely_Core_owned()
    {
        var type = typeof(XmlExpandedName);
        Assert.True(type.IsPublic);
        Assert.True(type.IsSealed);
        Assert.Same(typeof(XmlSerializerOptions).Assembly, type.Assembly);
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        Assert.Equal(new[] { "IsEmpty", "Name", "Namespace" }, properties.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var property in properties)
        {
            Assert.NotNull(property.GetMethod);
            Assert.True(property.GetMethod!.IsPublic);
            Assert.Null(property.GetSetMethod(nonPublic: true));
            Assert.Empty(property.GetIndexParameters());
            Assert.Equal(string.Equals(property.Name, "IsEmpty", StringComparison.Ordinal) ? typeof(bool) : typeof(string), property.PropertyType);
        }
        foreach (var metadataType in new[] { typeof(XmlTypeInfo), typeof(XmlTypeInfo<TokenInteropMessage>) })
        {
            var root = metadataType.GetProperty(nameof(XmlTypeInfo.RootName))!;
            Assert.Equal(typeof(XmlTypeInfo), root.DeclaringType);
            Assert.Equal(type, root.PropertyType);
            Assert.Equal("System.Text.Xml.XmlExpandedName", root.PropertyType.FullName);
            Assert.Same(typeof(XmlTypeInfo).Assembly, root.PropertyType.Assembly);
            Assert.True(root.GetMethod!.IsPublic);
            Assert.Null(root.GetSetMethod(nonPublic: true));
        }
    }

    [Fact]
    public void Value_construction_does_not_replace_metadata_validation()
    {
        var unvalidated = new XmlExpandedName("bad:name", "http://www.w3.org/2000/xmlns/");
        Assert.Equal("bad:name", unvalidated.Name);
        Assert.Equal("http://www.w3.org/2000/xmlns/", unvalidated.Namespace);
        Assert.Throws<ArgumentNullException>(() => Info(null!));
        Assert.Throws<ArgumentException>(() => Info(""));
        Assert.Throws<XmlProcessingException>(() => Info("bad:name"));
        Assert.Throws<XmlProcessingException>(() => Info("1name"));
        Assert.Throws<ArgumentNullException>(() => Info("message", null!));
        Assert.Equal("namespaceUri", Assert.Throws<ArgumentException>(() => Info("message", unvalidated.Namespace)).ParamName);
        var admitted = Info("\u037Fname", "urn:wire");
        Assert.Equal(new XmlExpandedName("\u037Fname", "urn:wire"), admitted.RootName);
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth, "reflection")]
    [InlineData(Xml10Edition.Fifth, "reflection")]
    [InlineData(Xml10Edition.Fourth, "explicit")]
    [InlineData(Xml10Edition.Fifth, "explicit")]
    [InlineData(Xml10Edition.Fourth, "default")]
    [InlineData(Xml10Edition.Fifth, "default")]
    [InlineData(Xml10Edition.Fourth, "metadata")]
    [InlineData(Xml10Edition.Fifth, "metadata")]
    public void Namespaced_root_keeps_literal_wire_and_values_across_contract_routes(Xml10Edition edition, string route)
    {
        const string wire = "<message id=\"A\" xmlns=\"urn:wire\"><count>7</count><text>a &amp; &lt;</text></message>";
        var options = new XmlSerializerOptions { XmlEdition = edition };
        XmlSerializerContext? context = route switch
        {
            "default" => new TokenInteropDefaultContext(options),
            "metadata" => new TokenInteropMetadataContext(options),
            _ => null
        };
        XmlTypeInfo info = context is not null
            ? Assert.IsType<XmlTypeInfo<TokenInteropMessage>>(context.GetTypeInfo(typeof(TokenInteropMessage)))
            : string.Equals(route, "explicit", StringComparison.Ordinal) ? Info("message", "urn:wire") : options.GetTypeInfo(typeof(TokenInteropMessage));
        Assert.IsType<XmlExpandedName>(info.RootName);
        Assert.Equal(new XmlExpandedName("message", "urn:wire"), info.RootName);
        var value = new TokenInteropMessage { Id = "A", Count = 7, Text = "a & <" };
        string actual = context is not null ? S.Serialize(value, context)
            : string.Equals(route, "explicit", StringComparison.Ordinal) ? S.Serialize(value, options, info) : S.Serialize(value, options);
        byte[] bytes = context is not null ? S.SerializeToUtf8Bytes(value, context)
            : string.Equals(route, "explicit", StringComparison.Ordinal) ? S.SerializeToUtf8Bytes(value, options, info) : S.SerializeToUtf8Bytes(value, options);
        Assert.Equal(wire, actual);
        Assert.Equal(Encoding.UTF8.GetBytes(wire), bytes);
        // Parse the independent literal, not the serializer's own output.
        var parsed = context is not null ? S.Deserialize<TokenInteropMessage>(wire, context)
            : string.Equals(route, "explicit", StringComparison.Ordinal) ? (TokenInteropMessage?)S.Deserialize(wire, options, info) : S.Deserialize<TokenInteropMessage>(wire, options);
        Assert.NotNull(parsed);
        Assert.Equal("A", parsed.Id);
        Assert.Equal(7, parsed.Count);
        Assert.Equal("a & <", parsed.Text);
        Assert.Equal(edition, options.XmlEdition);
        Assert.True(options.IsReadOnly);
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth)]
    [InlineData(Xml10Edition.Fifth)]
    public async Task Async_scalar_list_keeps_its_unqualified_root(Xml10Edition edition)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("<List><Item>7</Item><Item>-2</Item></List>"));
        var options = new XmlSerializerOptions { XmlEdition = edition };
        var values = new List<int>();
        await foreach (var value in S.DeserializeAsyncEnumerable<int>(input, options)) values.Add(value);
        Assert.Equal(new[] { 7, -2 }, values);
        Assert.True(input.CanRead);
        Assert.True(options.IsReadOnly);
        using var wrongNamespace = new MemoryStream(Encoding.UTF8.GetBytes("<List xmlns='urn:wire'><Item>7</Item></List>"));
        await Assert.ThrowsAsync<XmlProcessingException>(async () =>
        {
            await foreach (var _ in S.DeserializeAsyncEnumerable<int>(wrongNamespace, options)) { }
        });
        Assert.True(wrongNamespace.CanRead);
    }

    private static XmlTypeInfo<TokenInteropMessage> Info(string name, string namespaceUri = "") =>
        new(name, () => new TokenInteropMessage(),
        [
            new XmlPropertyInfo("id", typeof(string), o => ((TokenInteropMessage)o).Id,
                (o, v) => ((TokenInteropMessage)o).Id = (string?)v, XmlMemberKind.Attribute),
            new XmlPropertyInfo("count", typeof(int), o => ((TokenInteropMessage)o).Count,
                (o, v) => ((TokenInteropMessage)o).Count = (int)v!, namespaceUri: "urn:wire"),
            new XmlPropertyInfo("text", typeof(string), o => ((TokenInteropMessage)o).Text,
                (o, v) => ((TokenInteropMessage)o).Text = (string?)v, namespaceUri: "urn:wire")
        ], namespaceUri);
}
