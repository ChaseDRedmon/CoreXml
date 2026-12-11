using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class CamelCaseNamingPolicyTests
{
    [Fact]
    public void Public_member_is_one_stable_immutable_private_implementation()
    {
        var property = Assert.Single(typeof(XmlNamingPolicy).GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly),
            p => p.Name is not (nameof(XmlNamingPolicy.KebabCaseLower) or nameof(XmlNamingPolicy.KebabCaseUpper) or nameof(XmlNamingPolicy.SnakeCaseLower) or nameof(XmlNamingPolicy.SnakeCaseUpper) or nameof(XmlNamingPolicy.PascalCase)));
        Assert.Equal("CamelCase", property.Name);
        Assert.Equal(typeof(XmlNamingPolicy), property.PropertyType);
        var getter = property.GetMethod!;
        Assert.True(getter.IsPublic && getter.IsStatic);
        Assert.Null(property.SetMethod);
        Assert.Equal(NullabilityState.NotNull, new NullabilityInfoContext().Create(property).ReadState);
        Assert.DoesNotContain(property.GetCustomAttributes(), a => a is
            System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute or System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute);
        Assert.Same(XmlNamingPolicy.CamelCase, XmlNamingPolicy.CamelCase);
        var implementation = XmlNamingPolicy.CamelCase.GetType();
        Assert.True(implementation.IsSealed);
        Assert.Equal(typeof(XmlNamingPolicy), implementation.BaseType);
        Assert.True(implementation.IsNestedPrivate);
        Assert.Empty(implementation.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        Assert.Empty(implementation.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
    }

    [Fact]
    public void Converts_names_like_the_BCL_without_culture_or_normalization()
    {
        (string Input, string Expected)[] vectors = [("", ""), ("lower", "lower"), ("A", "a"),
            ("URLValue", "urlValue"), ("IValue", "iValue"), ("URL", "url"), ("ABc", "aBc"), ("ABC1", "abC1"),
            ("ABC!", "abC!"), ("ABC DEF", "abc DEF"), ("ABC\tDEF", "abC\tDEF"),
            ("ABC\u00a0DEF", "abC\u00a0DEF"), ("A\u0301", "a\u0301"),
            ("\U00010400Name", "\U00010400Name"), ("AB\U00010400", "aB\U00010400"),
            ("\ud800Value", "\ud800Value"), ("AB\ud800", "aB\ud800")];
        foreach (var (input, expected) in vectors) Assert.Equal(expected, XmlNamingPolicy.CamelCase.ConvertName(input));
        string[] names = [.. vectors.Select(v => v.Input), "XMLHttpRequest", "Name2Value", "Value42", "A!Value", "A.Value", "A Value", "AB Value", "A\tValue", "A\nValue", "A\u00a0Value", "A\u0301Value", "A😀Value", "😀Value"];
        Assert.Equal(JsonNamingPolicy.CamelCase.ConvertName(new string('A', 65536)), XmlNamingPolicy.CamelCase.ConvertName(new string('A', 65536)));
        var previous = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "tr-TR", "en-US" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                foreach (string name in names)
                    Assert.Equal(JsonNamingPolicy.CamelCase.ConvertName(name), XmlNamingPolicy.CamelCase.ConvertName(name));
            }
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Null_is_rejected_before_and_after_options_freeze()
    {
        Assert.Equal("name", Assert.Throws<ArgumentNullException>(() => XmlNamingPolicy.CamelCase.ConvertName(null!)).ParamName);
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        options.MakeReadOnly();
        Assert.Equal("name", Assert.Throws<ArgumentNullException>(() => XmlNamingPolicy.CamelCase.ConvertName(null!)).ParamName);
        Assert.Same(XmlNamingPolicy.CamelCase, options.DictionaryKeyPolicy);
    }

    [Fact]
    public void Does_not_mutate_caller_input_or_rewrite_already_lower_names()
    {
        foreach (string name in new[] { "lower", "", "name2" })
            Assert.Same(name, XmlNamingPolicy.CamelCase.ConvertName(name));
        string source = "URLValue";
        string result = XmlNamingPolicy.CamelCase.ConvertName(source);
        Assert.Equal("urlValue", result);
        Assert.Equal("URLValue", source);
        Assert.NotSame(source, result);
    }

    [Fact]
    public void Dictionary_keys_are_escaped_written_once_and_read_literally_without_renaming_members()
    {
        var value = new Record { Count = 7, Map = new Dictionary<string, Child>(StringComparer.Ordinal) { ["URLValue&\""] = new() { Name = "child" } } };
        string sourceKey = Assert.Single(value.Map).Key;
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        string xml = Serializer.Serialize(value, options);
        Assert.Contains("key=\"urlValue&amp;&quot;\"", xml);
        var document = System.Xml.Linq.XDocument.Parse(xml);
        Assert.Equal("7", Assert.Single(document.Descendants("Count")).Value);
        Assert.Empty(document.Descendants("count"));
        Assert.Equal(sourceKey, Assert.Single(value.Map).Key);
        var read = Serializer.Deserialize<Record>(xml, options)!;
        Assert.Equal("urlValue&\"", Assert.Single(read.Map).Key);
        Assert.Equal("urlValue&amp;&quot;", Serializer.Deserialize<Record>(xml.Replace("&amp;", "&amp;amp;").Replace("&quot;", "&amp;quot;"), options)!.Map.Keys.Single());
        string rewritten = Serializer.Serialize(read, options);
        Assert.Contains("key=\"urlValue&amp;&quot;\"", rewritten);
        Assert.Equal("urlValue&\"", Serializer.Deserialize<Record>(rewritten, options)!.Map.Keys.Single());
    }

    [Fact]
    public void Policy_does_not_validate_XML_characters_but_the_writer_does()
    {
        foreach (string invalid in new[] { "bad\u0001name", "\ud800name" })
        {
            Assert.Equal(invalid, XmlNamingPolicy.CamelCase.ConvertName(invalid));
            var options = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
            Assert.Throws<ArgumentException>(() => Serializer.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { [invalid] = 1 }, options));
        }
    }

    [Fact]
    public void Duplicate_transformed_keys_fail_and_leave_the_source_dictionary_unchanged()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal) { ["URLValue"] = 1, ["urlValue"] = 2 };
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Serialize(map, options));
        Assert.Equal(new[] { "URLValue", "urlValue" }, map.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void Generated_and_reflection_metadata_share_policy_behavior_without_renaming_root()
    {
        var context = new TestContext(new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase });
        var value = new Record { Count = 3, Map = new Dictionary<string, Child>(StringComparer.Ordinal) { ["URLValue"] = new() { Name = "n" } } };
        var generated = new XmlSerializerOptions { TypeInfoResolver = context, DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var reflected = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var generatedXml = Serializer.Serialize(value, generated, context.Record);
        var reflectedXml = Serializer.Serialize(value, reflected);
        Assert.Contains("<record", generatedXml);
        Assert.DoesNotContain("<Record", generatedXml);
        Assert.Contains("key=\"urlValue\"", generatedXml);
        Assert.Contains("key=\"urlValue\"", reflectedXml);
        Assert.Equal(reflectedXml, generatedXml);
        Assert.Equal(reflectedXml, Serializer.Serialize(value, context));
        Assert.Equal(reflectedXml, Serializer.Serialize(value, generated));
        Assert.Equal(reflectedXml, Serializer.Serialize((object)value, generated, (XmlTypeInfo)context.Record));
        var info = new XmlTypeInfo<Dictionary<string, int>>("map", () => new(StringComparer.Ordinal), []);
        var map = new Dictionary<string, int>(StringComparer.Ordinal) { ["URLValue"] = 1 };
        const string expected = "<map><Entry key=\"urlValue\"><Value>1</Value></Entry></map>";
        Assert.Equal(expected, Serializer.Serialize(map, generated, info));
        Assert.Equal(expected, Serializer.Serialize((object)map, generated, (XmlTypeInfo)info));
        Assert.Contains("key=\"URLValue\"", Serializer.Serialize(map, new XmlSerializerOptions(), info));
        Assert.Equal("urlValue", Assert.Single(Serializer.Deserialize(expected.AsSpan(), generated, info)!).Key);
        Assert.Equal("map", info.RootName.Name); Assert.Empty(info.Properties);
        generated.MakeReadOnly();
        Parallel.For(0, 32, _ => Assert.Equal(expected, Serializer.Serialize(map, generated, info)));
        var copy = new XmlSerializerOptions(generated);
        Assert.Same(XmlNamingPolicy.CamelCase, copy.DictionaryKeyPolicy);
        Assert.Equal(64, copy.MaxDepth);
        Assert.Null(new XmlSerializerOptions().DictionaryKeyPolicy);
        Assert.Null(XmlSerializerOptions.Default.DictionaryKeyPolicy);
        Assert.Same(context.Record, TestContext.Default.Record);
        Assert.NotSame(context.Options, TestContext.Default.Options);
        Assert.Same(XmlNamingPolicy.CamelCase, generated.DictionaryKeyPolicy);
    }
}
