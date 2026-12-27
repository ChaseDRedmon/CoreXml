using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Root-name ABI and finite wire witnesses, not complete Core XML independence.
public sealed class OwnedExpandedNameTests
{
    [TestCase(null,null,true)]
    [TestCase("","",true)]
    [TestCase("name",null,false)]
    [TestCase(null,"urn:wire",false)]
    public void Null_components_normalize_to_empty(string? name, string? namespaceUri, bool empty)
    {
        var value = new XmlExpandedName(name, namespaceUri);
        value.Name.ShouldBe(name ?? "");
        value.Namespace.ShouldBe(namespaceUri ?? "");
        value.IsEmpty.ShouldBe(empty);
        value.ShouldBe(new XmlExpandedName(name ?? "", namespaceUri ?? ""));
        value.GetHashCode().ShouldBe(new XmlExpandedName(name ?? "", namespaceUri ?? "").GetHashCode());
        new XmlExpandedName("name").ShouldBe(new XmlExpandedName("name", ""));
    }
    [TestCase("name","urn:wire",true)]
    [TestCase("Name","urn:wire",false)]
    [TestCase("name","urn:Wire",false)]
    [TestCase("name","urn:other",false)]
    [TestCase("name","",false)]
    [TestCase("na\u0301me","urn:wire",false)]
    public void Equality_is_ordinal_over_both_components(string name, string namespaceUri, bool equal)
    {
        var left = new XmlExpandedName("náme", "urn:wire");
        var decomposed = new XmlExpandedName("na\u0301me", "urn:wire");
        decomposed.ShouldNotBe(left); // No Unicode normalization.
        left = new XmlExpandedName("name", "urn:wire");
        var right = new XmlExpandedName(name, namespaceUri);
        left.Equals(right).ShouldBe(equal);
        left.Equals((object)right).ShouldBe(equal);
        (left == right).ShouldBe(equal);
        (left != right).ShouldBe(!equal);
        new HashSet<XmlExpandedName> { left }.Contains(right).ShouldBe(equal);
        if (equal) right.GetHashCode().ShouldBe(left.GetHashCode());
        left.Equals(null).ShouldBeFalse();
        left.Equals("name").ShouldBeFalse();
        (left != null).ShouldBeTrue();
    }
    [TestCase(null,null,"")]
    [TestCase("name","","name")]
    [TestCase("name","urn:wire","urn:wire:name")]
    [TestCase("","urn:wire","urn:wire:")]
    public void String_form_preserves_namespace_and_local_name(string? name, string? namespaceUri, string expected)
        => new XmlExpandedName(name, namespaceUri).ToString().ShouldBe(expected);

    [Test]
    public void Public_properties_are_immutable_and_RootName_is_precisely_Core_owned()
    {
        var type = typeof(XmlExpandedName);
        type.IsPublic.ShouldBeTrue();
        type.IsSealed.ShouldBeTrue();
        type.Assembly.ShouldBeSameAs(typeof(XmlSerializerOptions).Assembly);
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        NUnit.Framework.Assert.That(properties.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(new[] { "IsEmpty", "Name", "Namespace" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        foreach (var property in properties)
        {
            property.GetMethod.ShouldNotBeNull();
            property.GetMethod!.IsPublic.ShouldBeTrue();
            property.GetSetMethod(nonPublic: true).ShouldBeNull();
            property.GetIndexParameters().ShouldBeEmpty();
            property.PropertyType.ShouldBe(string.Equals(property.Name, "IsEmpty", StringComparison.Ordinal) ? typeof(bool) : typeof(string));
        }
        foreach (var metadataType in new[] { typeof(XmlTypeInfo), typeof(XmlTypeInfo<TokenInteropMessage>) })
        {
            var root = metadataType.GetProperty(nameof(XmlTypeInfo.RootName))!;
            root.DeclaringType.ShouldBe(typeof(XmlTypeInfo));
            root.PropertyType.ShouldBe(type);
            root.PropertyType.FullName.ShouldBe("CoreXml.XmlExpandedName");
            root.PropertyType.Assembly.ShouldBeSameAs(typeof(XmlTypeInfo).Assembly);
            root.GetMethod!.IsPublic.ShouldBeTrue();
            root.GetSetMethod(nonPublic: true).ShouldBeNull();
        }
    }

    [Test]
    public void Value_construction_does_not_replace_metadata_validation()
    {
        var unvalidated = new XmlExpandedName("bad:name", "http://www.w3.org/2000/xmlns/");
        unvalidated.Name.ShouldBe("bad:name");
        unvalidated.Namespace.ShouldBe("http://www.w3.org/2000/xmlns/");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Info(null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Info(""));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Info("bad:name"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Info("1name"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Info("message", null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Info("message", unvalidated.Namespace)).ParamName.ShouldBe("namespaceUri");
        var admitted = Info("\u037Fname", "urn:wire");
        admitted.RootName.ShouldBe(new XmlExpandedName("\u037Fname", "urn:wire"));
    }
    [TestCase(Xml10Edition.Fourth,"reflection")]
    [TestCase(Xml10Edition.Fifth,"reflection")]
    [TestCase(Xml10Edition.Fourth,"explicit")]
    [TestCase(Xml10Edition.Fifth,"explicit")]
    [TestCase(Xml10Edition.Fourth,"default")]
    [TestCase(Xml10Edition.Fifth,"default")]
    [TestCase(Xml10Edition.Fourth,"metadata")]
    [TestCase(Xml10Edition.Fifth,"metadata")]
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
            ? context.GetTypeInfo(typeof(TokenInteropMessage)).ShouldBeOfType<XmlTypeInfo<TokenInteropMessage>>()
            : string.Equals(route, "explicit", StringComparison.Ordinal) ? Info("message", "urn:wire") : options.GetTypeInfo(typeof(TokenInteropMessage));
        info.RootName.ShouldBeOfType<XmlExpandedName>();
        info.RootName.ShouldBe(new XmlExpandedName("message", "urn:wire"));
        var value = new TokenInteropMessage { Id = "A", Count = 7, Text = "a & <" };
        string actual = context is not null ? S.Serialize(value, context)
            : string.Equals(route, "explicit", StringComparison.Ordinal) ? S.Serialize(value, options, info) : S.Serialize(value, options);
        byte[] bytes = context is not null ? S.SerializeToUtf8Bytes(value, context)
            : string.Equals(route, "explicit", StringComparison.Ordinal) ? S.SerializeToUtf8Bytes(value, options, info) : S.SerializeToUtf8Bytes(value, options);
        actual.ShouldBe(wire);
        bytes.ShouldBe(Encoding.UTF8.GetBytes(wire));
        // Parse the independent literal, not the serializer's own output.
        var parsed = context is not null ? S.Deserialize<TokenInteropMessage>(wire, context)
            : string.Equals(route, "explicit", StringComparison.Ordinal) ? (TokenInteropMessage?)S.Deserialize(wire, options, info) : S.Deserialize<TokenInteropMessage>(wire, options);
        parsed.ShouldNotBeNull();
        parsed.Id.ShouldBe("A");
        parsed.Count.ShouldBe(7);
        parsed.Text.ShouldBe("a & <");
        options.XmlEdition.ShouldBe(edition);
        options.IsReadOnly.ShouldBeTrue();
    }
    [TestCase(Xml10Edition.Fourth)]
    [TestCase(Xml10Edition.Fifth)]
    public async Task Async_scalar_list_keeps_its_unqualified_root(Xml10Edition edition)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("<List><Item>7</Item><Item>-2</Item></List>"));
        var options = new XmlSerializerOptions { XmlEdition = edition };
        var values = new List<int>();
        await foreach (var value in S.DeserializeAsyncEnumerable<int>(input, options)) values.Add(value);
        values.ShouldBe(new[] { 7, -2 });
        input.CanRead.ShouldBeTrue();
        options.IsReadOnly.ShouldBeTrue();
        using var wrongNamespace = new MemoryStream(Encoding.UTF8.GetBytes("<List xmlns='urn:wire'><Item>7</Item></List>"));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
        {
            await foreach (var _ in S.DeserializeAsyncEnumerable<int>(wrongNamespace, options)) { }
        });
        wrongNamespace.CanRead.ShouldBeTrue();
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
