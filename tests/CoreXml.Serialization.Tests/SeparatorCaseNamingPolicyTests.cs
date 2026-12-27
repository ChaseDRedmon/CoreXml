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

public sealed class SeparatorCaseNamingPolicyTests
{
    private static readonly XmlNamingPolicy[] Policies = [XmlNamingPolicy.KebabCaseLower, XmlNamingPolicy.KebabCaseUpper,
        XmlNamingPolicy.SnakeCaseLower, XmlNamingPolicy.SnakeCaseUpper];
    [TestCase(127)]
    [TestCase(128)]
    [TestCase(129)]
    [TestCase(4096)]
    public void ExpandedNamesAndWhitespaceAcrossBufferBoundary(int length)
    {
        string name = new string('a', length - 8) + "XMLValue";
        XmlNamingPolicy.SnakeCaseLower.ConvertName(name).ShouldBe(new string('a', length - 8) + "_xml_value");
        XmlNamingPolicy.PascalCase.ConvertName(name).ShouldBe("A" + new string('a', length - 9) + "XmlValue");
        XmlNamingPolicy.KebabCaseUpper.ConvertName(new string(' ', length)).ShouldBe(string.Empty);
    }

    [Test]
    public void Public_API_is_exactly_five_immutable_singletons()
    {
        var properties = typeof(XmlNamingPolicy).GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        properties.Select(p => p.Name).Order(StringComparer.Ordinal).ToArray().ShouldBe(new[] { "CamelCase", "KebabCaseLower", "KebabCaseUpper", "PascalCase", "SnakeCaseLower", "SnakeCaseUpper" });
        foreach (var policy in Policies)
        {
            var property = typeof(XmlNamingPolicy).GetProperty(policy == XmlNamingPolicy.KebabCaseLower ? "KebabCaseLower" :
                policy == XmlNamingPolicy.KebabCaseUpper ? "KebabCaseUpper" : policy == XmlNamingPolicy.SnakeCaseLower ? "SnakeCaseLower" : "SnakeCaseUpper")!;
            property.SetMethod.ShouldBeNull();
            new NullabilityInfoContext().Create(property).ReadState.ShouldBe(NullabilityState.NotNull);
            property.GetValue(null).ShouldBeSameAs(policy);
            property.GetValue(null).ShouldBeSameAs(policy);
            var implementation = policy.GetType();
            (implementation.IsSealed && implementation.IsNestedPrivate).ShouldBeTrue();
            implementation.BaseType.ShouldBe(typeof(XmlNamingPolicy));
            implementation.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).ShouldAllMatch(                field => field.IsInitOnly.ShouldBeTrue());
        }
        Parallel.For(0, 32, i => ((i % Policies.Length) switch { 0 => XmlNamingPolicy.KebabCaseLower, 1 => XmlNamingPolicy.KebabCaseUpper,
                2 => XmlNamingPolicy.SnakeCaseLower, _ => XmlNamingPolicy.SnakeCaseUpper }).ShouldBeSameAs(Policies[i % Policies.Length]));
    }

    [Test]
    public void Known_vectors_cover_boundaries_and_each_policy_mode()
    {
        (string Input, string Lower, string Upper)[] vectors = [
            ("URLValue", "url-value", "URL-VALUE"), ("ABC1Value", "abc1-value", "ABC1-VALUE"),
            ("A Value", "a-value", "A-VALUE"), ("a  b", "a-b", "A-B"), (" A ", "a", "A"),
            ("ABC!DEF", "abc!def", "ABC!DEF"), ("ABC\tDEF\nG", "abc\tdef\ng", "ABC\tDEF\nG"),
            ("a.Value", "a.value", "A.VALUE"), ("ǅValue", "ǅvalue", "ǅVALUE"),
            ("A\u0301Value", "a\u0301value", "A\u0301VALUE"), ("A😀Value", "a😀value", "A😀VALUE"),
            ("a\u2003\u2003B", "a-b", "A-B"), ("a\u00a0B", "a-b", "A-B"),
            ("", "", ""), ("\ud800Value", "\ud800value", "\ud800VALUE"),
            ("AB\U00010400cD", "ab\U00010400c-d", "AB\U00010400C-D")];
        foreach (var (input, lower, upper) in vectors)
        {
            XmlNamingPolicy.KebabCaseLower.ConvertName(input).ShouldBe(lower);
            XmlNamingPolicy.KebabCaseUpper.ConvertName(input).ShouldBe(upper);
            XmlNamingPolicy.SnakeCaseLower.ConvertName(input).ShouldBe(lower.Replace('-', '_'));
            XmlNamingPolicy.SnakeCaseUpper.ConvertName(input).ShouldBe(upper.Replace('-', '_'));
        }
    }

    [Test]
    public void Bounded_BMP_differential_matches_available_BCL_policies()
    {
        var bcl = new[] { JsonNamingPolicy.KebabCaseLower, JsonNamingPolicy.KebabCaseUpper,
            JsonNamingPolicy.SnakeCaseLower, JsonNamingPolicy.SnakeCaseUpper };
        foreach (string input in new[] { "already-split", "already_split", "A-Value", "A_Value", "a中 B", "a\u2028B", "A\u0301Value", "\udc00Value" })
            for (int i = 0; i < Policies.Length; i++)
                Policies[i].ConvertName(input).ShouldBe(bcl[i].ConvertName(input));
        for (int value = 0; value <= char.MaxValue; value += 17)
        {
            string input = "a" + (char)value + "B7  C";
            for (int i = 0; i < Policies.Length; i++)
                Policies[i].ConvertName(input).ShouldBe(bcl[i].ConvertName(input));
        }
    }

    [Test]
    public void Culture_is_invariant_and_long_expansion_is_supported()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            string[] results = new string[Policies.Length];
            foreach (string culture in new[] { "tr-TR", "en-US" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                for (int i = 0; i < Policies.Length; i++) results[i] = Policies[i].ConvertName("IValue Ωmega");
                results[0].ShouldBe("i-value-ωmega"); results[1].ShouldBe("I-VALUE-ΩMEGA");
                results[2].ShouldBe("i_value_ωmega"); results[3].ShouldBe("I_VALUE_ΩMEGA");
            }
        }
        finally { CultureInfo.CurrentCulture = previous; }
        XmlNamingPolicy.KebabCaseUpper.ConvertName(string.Concat(Enumerable.Repeat("aA", 32768))).Length.ShouldBe(98304);
    }

    [Test]
    public void Null_rejection_is_uniform_around_freeze_and_inputs_stay_unchanged()
    {
        foreach (var policy in Policies)
        {
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => policy.ConvertName(null!)).ParamName.ShouldBe("name");
            var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy }; options.MakeReadOnly();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => policy.ConvertName(null!)).ParamName.ShouldBe("name");
            options.DictionaryKeyPolicy.ShouldBeSameAs(policy);
            string source = "URLValue"; _ = policy.ConvertName(source); source.ShouldBe("URLValue");
        }
    }

    [Test]
    public void Dictionary_values_escape_and_read_literally_without_renaming_members()
    {
        foreach (var policy in Policies)
        {
            var value = new Record { Count = 7, Map = new Dictionary<string, Child>(StringComparer.Ordinal) { ["URLValue&\""] = new() { Name = "child" } } };
            string xml = Serializer.Serialize(value, new XmlSerializerOptions { DictionaryKeyPolicy = policy });
            string expected = policy.ConvertName("URLValue&\"");
            xml.ShouldContain("key=\"" + System.Security.SecurityElement.Escape(expected) + "\"",Shouldly.Case.Sensitive);
            System.Xml.Linq.XDocument.Parse(xml).Descendants("Count").ShouldHaveSingleItem().Value.ShouldBe("7");
            xml.ShouldNotContain("<count>",Shouldly.Case.Sensitive);
            value.Map.ShouldHaveSingleItem().Key.ShouldBe("URLValue&\"");
            Serializer.Deserialize<Record>(xml,
                new XmlSerializerOptions { DictionaryKeyPolicy = policy })!.Map.ShouldHaveSingleItem().Key.ShouldBe(expected);
        }
    }

    [Test]
    public void Collisions_and_XML_writer_rejection_preserve_source_dictionary()
    {
        foreach (var policy in Policies)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal) { ["A B"] = 1, ["A  B"] = 2 };
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(map, new XmlSerializerOptions { DictionaryKeyPolicy = policy }));
            NUnit.Framework.Assert.That(map.Keys, Is.EqualTo(new[] { "A B", "A  B" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            policy.ConvertName("   ").ShouldBe("");
            Serializer.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["   "] = 1 },
                new XmlSerializerOptions { DictionaryKeyPolicy = policy }).ShouldContain("key=\"\"",Shouldly.Case.Sensitive);
            foreach (string invalid in new[] { "bad\u0001name", "\ud800name" })
            {
                policy.ConvertName(invalid).ShouldContain(invalid[0] == '\ud800' ? '\ud800' : '\u0001');
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Serializer.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { [invalid] = 1 },
                    new XmlSerializerOptions { DictionaryKeyPolicy = policy }));
            }
        }
    }

    [Test]
    public void Generated_and_explicit_metadata_use_actual_options_without_owning_policy()
    {
        foreach (var policy in Policies)
        {
            var context = new TestContext(new XmlSerializerOptions { DictionaryKeyPolicy = policy });
            var value = new Record { Count = 3, Map = new Dictionary<string, Child>(StringComparer.Ordinal) { ["URLValue"] = new() { Name = "child" } } };
            var actual = new XmlSerializerOptions { TypeInfoResolver = context, DictionaryKeyPolicy = policy };
            string reflected = Serializer.Serialize(value, new XmlSerializerOptions { DictionaryKeyPolicy = policy });
            Serializer.Serialize(value, actual, context.Record).ShouldBe(reflected);
            Serializer.Serialize((object)value, actual, (XmlTypeInfo)context.Record).ShouldBe(reflected);
            Serializer.Serialize(value, context).ShouldBe(reflected);
            reflected.ShouldContain("<record",Shouldly.Case.Sensitive); reflected.ShouldNotContain("<Record",Shouldly.Case.Sensitive);
            var map = new Dictionary<string, int>(StringComparer.Ordinal) { ["URLValue"] = 1 };
            var info = new XmlTypeInfo<Dictionary<string, int>>("map", () => new(StringComparer.Ordinal), []);
            string expected = "<map><Entry key=\"" + policy.ConvertName("URLValue") + "\"><Value>1</Value></Entry></map>";
            Serializer.Serialize(map, actual, info).ShouldBe(expected);
            Serializer.Serialize((object)map, actual, (XmlTypeInfo)info).ShouldBe(expected);
            Serializer.Serialize(map, new XmlSerializerOptions(), info).ShouldContain("key=\"URLValue\"",Shouldly.Case.Sensitive);
            (Serializer.Deserialize(expected.AsSpan(), actual, info)!).ShouldHaveSingleItem().Key.ShouldBe(policy.ConvertName("URLValue"));
            info.RootName.Name.ShouldBe("map"); info.Properties.ShouldBeEmpty();
            actual.MakeReadOnly();
            Parallel.For(0, 32, _ => Serializer.Serialize(map, actual, info).ShouldBe(expected));
            var copy = new XmlSerializerOptions(actual);
            copy.DictionaryKeyPolicy.ShouldBeSameAs(policy); copy.IsReadOnly.ShouldBeFalse();
            new XmlSerializerOptions().DictionaryKeyPolicy.ShouldBeNull();
            XmlSerializerOptions.Default.DictionaryKeyPolicy.ShouldBeNull();
        }
    }
}
