using System.Globalization;
using System.Reflection;
using System.Text.Json;
using CoreXml;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CamelCaseNamingPolicyTests
{
    [Test]
    public void Public_member_is_one_stable_immutable_private_implementation()
    {
        var property = typeof(XmlNamingPolicy).GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(p => p.Name is not (nameof(XmlNamingPolicy.KebabCaseLower) or nameof(XmlNamingPolicy.KebabCaseUpper) or nameof(XmlNamingPolicy.SnakeCaseLower) or nameof(XmlNamingPolicy.SnakeCaseUpper) or nameof(XmlNamingPolicy.PascalCase))).ShouldHaveSingleItem();
        property.Name.ShouldBe("CamelCase");
        property.PropertyType.ShouldBe(typeof(XmlNamingPolicy));
        var getter = property.GetMethod!;
        (getter.IsPublic && getter.IsStatic).ShouldBeTrue();
        property.SetMethod.ShouldBeNull();
        new NullabilityInfoContext().Create(property).ReadState.ShouldBe(NullabilityState.NotNull);
        property.GetCustomAttributes().Any(a => a is
            System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute or System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute).ShouldBeFalse();
        XmlNamingPolicy.CamelCase.ShouldBeSameAs(XmlNamingPolicy.CamelCase);
        var implementation = XmlNamingPolicy.CamelCase.GetType();
        implementation.IsSealed.ShouldBeTrue();
        implementation.BaseType.ShouldBe(typeof(XmlNamingPolicy));
        implementation.IsNestedPrivate.ShouldBeTrue();
        implementation.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).ShouldBeEmpty();
        implementation.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).ShouldBeEmpty();
    }

    [Test]
    public void Converts_names_like_the_BCL_without_culture_or_normalization()
    {
        (string Input, string Expected)[] vectors = [("", ""), ("lower", "lower"), ("A", "a"),
            ("URLValue", "urlValue"), ("IValue", "iValue"), ("URL", "url"), ("ABc", "aBc"), ("ABC1", "abC1"),
            ("ABC!", "abC!"), ("ABC DEF", "abc DEF"), ("ABC\tDEF", "abC\tDEF"),
            ("ABC\u00a0DEF", "abC\u00a0DEF"), ("A\u0301", "a\u0301"),
            ("\U00010400Name", "\U00010400Name"), ("AB\U00010400", "aB\U00010400"),
            ("\ud800Value", "\ud800Value"), ("AB\ud800", "aB\ud800")];
        foreach (var (input, expected) in vectors) XmlNamingPolicy.CamelCase.ConvertName(input).ShouldBe(expected);
        string[] names = [.. vectors.Select(v => v.Input), "XMLHttpRequest", "Name2Value", "Value42", "A!Value", "A.Value", "A Value", "AB Value", "A\tValue", "A\nValue", "A\u00a0Value", "A\u0301Value", "A😀Value", "😀Value"];
        XmlNamingPolicy.CamelCase.ConvertName(new string('A', 65536)).ShouldBe(JsonNamingPolicy.CamelCase.ConvertName(new string('A', 65536)));
        var previous = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "tr-TR", "en-US" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                foreach (string name in names)
                    XmlNamingPolicy.CamelCase.ConvertName(name).ShouldBe(JsonNamingPolicy.CamelCase.ConvertName(name));
            }
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Test]
    public void Null_is_rejected_before_and_after_options_freeze()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlNamingPolicy.CamelCase.ConvertName(null!)).ParamName.ShouldBe("name");
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        options.MakeReadOnly();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlNamingPolicy.CamelCase.ConvertName(null!)).ParamName.ShouldBe("name");
        options.DictionaryKeyPolicy.ShouldBeSameAs(XmlNamingPolicy.CamelCase);
    }

    [Test]
    public void Does_not_mutate_caller_input_or_rewrite_already_lower_names()
    {
        foreach (string name in new[] { "lower", "", "name2" })
            XmlNamingPolicy.CamelCase.ConvertName(name).ShouldBeSameAs(name);
        string source = "URLValue";
        string result = XmlNamingPolicy.CamelCase.ConvertName(source);
        result.ShouldBe("urlValue");
        source.ShouldBe("URLValue");
        result.ShouldNotBeSameAs(source);
    }

    [Test]
    public void Dictionary_keys_are_escaped_written_once_and_read_literally_without_renaming_members()
    {
        var value = new Record { Count = 7, Map = new Dictionary<string, Child>(StringComparer.Ordinal) { ["URLValue&\""] = new() { Name = "child" } } };
        string sourceKey = value.Map.ShouldHaveSingleItem().Key;
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        string xml = Serializer.Serialize(value, options);
        xml.ShouldContain("key=\"urlValue&amp;&quot;\"",Shouldly.Case.Sensitive);
        var document = System.Xml.Linq.XDocument.Parse(xml);
        document.Descendants("Count").ShouldHaveSingleItem().Value.ShouldBe("7");
        document.Descendants("count").ShouldBeEmpty();
        value.Map.ShouldHaveSingleItem().Key.ShouldBe(sourceKey);
        var read = Serializer.Deserialize<Record>(xml, options)!;
        read.Map.ShouldHaveSingleItem().Key.ShouldBe("urlValue&\"");
        Serializer.Deserialize<Record>(xml.Replace("&amp;", "&amp;amp;").Replace("&quot;", "&amp;quot;"), options)!.Map.Keys.Single().ShouldBe("urlValue&amp;&quot;");
        string rewritten = Serializer.Serialize(read, options);
        rewritten.ShouldContain("key=\"urlValue&amp;&quot;\"",Shouldly.Case.Sensitive);
        Serializer.Deserialize<Record>(rewritten, options)!.Map.Keys.Single().ShouldBe("urlValue&\"");
    }

    [Test]
    public void Policy_does_not_validate_XML_characters_but_the_writer_does()
    {
        foreach (string invalid in new[] { "bad\u0001name", "\ud800name" })
        {
            XmlNamingPolicy.CamelCase.ConvertName(invalid).ShouldBe(invalid);
            var options = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Serializer.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { [invalid] = 1 }, options));
        }
    }

    [Test]
    public void Duplicate_transformed_keys_fail_and_leave_the_source_dictionary_unchanged()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal) { ["URLValue"] = 1, ["urlValue"] = 2 };
        var options = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Serialize(map, options));
        NUnit.Framework.Assert.That(map.Keys, Is.EqualTo(new[] { "URLValue", "urlValue" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Generated_and_reflection_metadata_share_policy_behavior_without_renaming_root()
    {
        var context = new TestContext(new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase });
        var value = new Record { Count = 3, Map = new Dictionary<string, Child>(StringComparer.Ordinal) { ["URLValue"] = new() { Name = "n" } } };
        var generated = new XmlSerializerOptions { TypeInfoResolver = context, DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var reflected = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var generatedXml = Serializer.Serialize(value, generated, context.Record);
        var reflectedXml = Serializer.Serialize(value, reflected);
        generatedXml.ShouldContain("<record", Shouldly.Case.Sensitive);
        generatedXml.ShouldNotContain("<Record", Shouldly.Case.Sensitive);
        generatedXml.ShouldContain("key=\"urlValue\"", Shouldly.Case.Sensitive);
        reflectedXml.ShouldContain("key=\"urlValue\"",Shouldly.Case.Sensitive);
        generatedXml.ShouldBe(reflectedXml);
        Serializer.Serialize(value, context).ShouldBe(reflectedXml);
        Serializer.Serialize(value, generated).ShouldBe(reflectedXml);
        Serializer.Serialize((object)value, generated, (XmlTypeInfo)context.Record).ShouldBe(reflectedXml);
        var info = new XmlTypeInfo<Dictionary<string, int>>("map", () => new(StringComparer.Ordinal), []);
        var map = new Dictionary<string, int>(StringComparer.Ordinal) { ["URLValue"] = 1 };
        const string expected = "<map><Entry key=\"urlValue\"><Value>1</Value></Entry></map>";
        Serializer.Serialize(map, generated, info).ShouldBe(expected);
        Serializer.Serialize((object)map, generated, (XmlTypeInfo)info).ShouldBe(expected);
        Serializer.Serialize(map, new XmlSerializerOptions(), info).ShouldContain("key=\"URLValue\"",Shouldly.Case.Sensitive);
        (Serializer.Deserialize(expected.AsSpan(), generated, info)!).ShouldHaveSingleItem().Key.ShouldBe("urlValue");
        info.RootName.Name.ShouldBe("map"); info.Properties.ShouldBeEmpty();
        generated.MakeReadOnly();
        Parallel.For(0, 32, _ => Serializer.Serialize(map, generated, info).ShouldBe(expected));
        var copy = new XmlSerializerOptions(generated);
        copy.DictionaryKeyPolicy.ShouldBeSameAs(XmlNamingPolicy.CamelCase);
        copy.MaxDepth.ShouldBe(64);
        new XmlSerializerOptions().DictionaryKeyPolicy.ShouldBeNull();
        XmlSerializerOptions.Default.DictionaryKeyPolicy.ShouldBeNull();
        TestContext.Default.Record.ShouldBeSameAs(context.Record);
        TestContext.Default.Options.ShouldNotBeSameAs(context.Options);
        generated.DictionaryKeyPolicy.ShouldBeSameAs(XmlNamingPolicy.CamelCase);
    }
}
