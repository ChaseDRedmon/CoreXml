using CoreXml.Internal;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateNameTests
{
    // Transcribed independently from XML 1.0 Fifth Edition [4], not Unicode categories/XmlConvert.
    private static readonly (int First, int Last)[] StartRanges =
    [
        (0x3A, 0x3A), (0x41, 0x5A), (0x5F, 0x5F), (0x61, 0x7A),
        (0xC0, 0xD6), (0xD8, 0xF6), (0xF8, 0x2FF), (0x370, 0x37D), (0x37F, 0x1FFF),
        (0x200C, 0x200D), (0x2070, 0x218F), (0x2C00, 0x2FEF), (0x3001, 0xD7FF),
        (0xF900, 0xFDCF), (0xFDF0, 0xFFFD), (0x10000, 0xEFFFF)
    ];
    private static readonly (int First, int Last)[] ExtraRanges =
        [(0x2D, 0x2E), (0x30, 0x39), (0xB7, 0xB7), (0x300, 0x36F), (0x203F, 0x2040)];

    [Test]
    public void Classifier_matches_normative_intervals_for_every_Unicode_value_and_sentinels()
    {
        for (int scalar = -1; scalar <= 0x110000; scalar++)
        {
            bool start = InRanges(scalar, StartRanges);
            XmlNameCharacters.IsStart(scalar).ShouldBe(start);
            XmlNameCharacters.IsCharacter(scalar).ShouldBe(start || InRanges(scalar, ExtraRanges));
        }
        foreach (int sentinel in new[] { int.MinValue, int.MaxValue })
        {
            XmlNameCharacters.IsStart(sentinel).ShouldBeFalse();
            XmlNameCharacters.IsCharacter(sentinel).ShouldBeFalse();
        }
    }

    public static IEnumerable<object[]> StartSamples() => StartRanges.SelectMany(x => new[] { x.First, x.Last })
        .Concat([0x2FE, 0x200C, 0x309A, 0x1FFFE, 0x1FFFF]).Where(x => x != ':').Distinct().Select(x => new object[] { x });
    [TestCaseSource(nameof(StartSamples))]
    public void Start_boundaries_work_in_document_DTD_and_reference_contexts(int scalar)
    {
        string name = CodePoint(scalar);
        string subset = $"<!ENTITY {name} 'value'><!ENTITY % {name} \"<!NOTATION {name} SYSTEM 'metadata'>\">%{name};"
            + $"<!ELEMENT {name} (#PCDATA|{name})*><!ATTLIST {name} {name} NMTOKENS #IMPLIED d CDATA '&{name};' choice ({name}|0:{name}) #IMPLIED note NOTATION ({name}) #IMPLIED>";
        string document = $"<?{name} data?><!DOCTYPE {name} [{subset}]><{name} xmlns:p='urn:p' p:{name}='q' {name}=' &{name}; '><{name}/></{name}>";
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var reader = new Utf16ConformanceXmlReader(new StringReader(document), true, bufferSize: buffer, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.ProcessingInstruction);
            reader.Name.ShouldBe(name);
            reader.Read().ShouldBeTrue();
            reader.Name.ShouldBe(name);
            var model = reader.Dtd!;
            model.Entities[(name, false)].Text.ShouldBe("value");
            model.Notations[name].Origin.IsFromParameterEntity.ShouldBeTrue();
            model.Elements[name].ContentModel.ShouldBe($"(#PCDATA|{name})*");
            model.Attributes[(name, "choice")].AllowedValues.ShouldBe(new[] { name, "0:" + name });
            model.Attributes[(name, "note")].AllowedValues.ShouldBe(new[] { name });
            reader.Read().ShouldBeTrue();
            reader.LocalName.ShouldBe(name);
            reader.NameTable.Get(reader.Name).ShouldBeSameAs(reader.Name);
            reader.GetAttribute(name).ShouldBe("value");
            reader.GetAttribute("d").ShouldBe("value");
            reader.GetAttribute(name, "urn:p").ShouldBe("q");
            reader.Read().ShouldBeTrue();
            reader.IsEmptyElement.ShouldBeTrue();
            reader.Name.ShouldBe(name);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.Name.ShouldBe(name);
            reader.Read().ShouldBeFalse();
        }
    }
    [TestCase(0x2D)]
    [TestCase(0x2E)]
    [TestCase(0x30)]
    [TestCase(0x39)]
    [TestCase(0xB7)]
    [TestCase(0x300)]
    [TestCase(0x36F)]
    [TestCase(0x203F)]
    [TestCase(0x2040)]
    public void Continuation_only_characters_cannot_start_NCNames_but_can_start_Nmtokens(int scalar)
    {
        string character = CodePoint(scalar);
        foreach (int buffer in new[] { 1, 7 })
        {
            string name = "n" + character;
            using var input = new Utf16ParserInput(new StringReader($"<!ATTLIST {name} {name} ({character}|:{character}:) #IMPLIED>"), bufferSize: buffer);
            var definition = (new InternalSubsetReader(input).ReadModel().Attributes).ShouldHaveSingleItem().Value;
            definition.AllowedValues.ShouldBe(new[] { character, ":" + character + ":" });
            foreach (string document in new[] { $"<{character}/>", $"<r {character}='v'/>", $"<?{character} data?><r/>", $"<!DOCTYPE r [<!ENTITY {character} 'v'>]><r/>" })
                Reject(document, buffer);
        }
    }

    public static IEnumerable<object[]> InvalidSamples() => new[]
    {
        0, 0xB6, 0xB8, 0xBF, 0xD7, 0xF7, 0x37E, 0x200B, 0x200E, 0x206F, 0x2190, 0x2BFF,
        0x2FF0, 0x3000, 0xD800, 0xDBFF, 0xDC00, 0xDFFF, 0xE000, 0xF8FF, 0xFDD0, 0xFDEF,
        0xFFFE, 0xFFFF, 0xF0000, 0x10FFFF
    }.Select(x => new object[] { x });
    [TestCaseSource(nameof(InvalidSamples))]
    public void Holes_surrogates_and_outside_name_plane_fail_without_unsupported_fallback(int scalar)
    {
        string character = CodePoint(scalar);
        foreach (int buffer in new[] { 1, 2, 7 })
        foreach (string name in new[] { character, "n" + character })
        foreach (string document in new[] { $"<{name}/>", $"<r {name}='v'/>", $"<?{name} data?><r/>",
            $"<!DOCTYPE r [<!ENTITY {name} 'v'>]><r/>", $"<!DOCTYPE r [<!NOTATION {name} SYSTEM 'inert'>]><r/>",
            $"<!DOCTYPE r [<!ATTLIST r a ({name}) #IMPLIED>]><r/>" })
            Reject(document, buffer);
    }
    [TestCase(":n")]
    [TestCase("n:")]
    [TestCase("n::x")]
    [TestCase("n:x:y")]
    [TestCase("n:1")]
    public void QName_separator_rules_remain_distinct_from_Nmtokens(string name)
    {
        Reject($"<{name} xmlns:n='urn:n'/>", 1);
        Reject($"<r xmlns:n='urn:n' {name}='v'/>", 1);
        using var input = new Utf16ParserInput(new StringReader($"<!ATTLIST r a ({name}) #IMPLIED>"), bufferSize: 1);
        (new InternalSubsetReader(input).ReadModel().Attributes).ShouldHaveSingleItem().Value.AllowedValues[0].ShouldBe(name);
    }

    [Test]
    public void Colons_in_entity_notation_and_PI_names_are_still_namespace_malformed()
    {
        foreach (var (document, code) in new[] {
            ("<!DOCTYPE r [<!ENTITY p:n 'x'>]><r/>", ParserErrorCode.ColonInDtdDeclarationName),
            ("<!DOCTYPE r [<!ENTITY % p:n 'x'>]><r/>", ParserErrorCode.ColonInDtdDeclarationName),
            ("<!DOCTYPE r [<!NOTATION p:n SYSTEM 'inert'>]><r/>", ParserErrorCode.ColonInDtdDeclarationName),
            ("<!DOCTYPE r [<!ATTLIST r a NOTATION (p:n) #IMPLIED>]><r/>", ParserErrorCode.ColonInNotationAttributeMember),
            ("<?p:n data?><r/>", ParserErrorCode.ColonInProcessingInstructionTarget),
            ("<r>&p:n;</r>", ParserErrorCode.ColonInGeneralEntityReference) })
            Reject(document, 1, code);
    }

    [Test]
    public void Names_are_not_normalized_or_case_folded_and_Unicode_prefixes_bind_normally()
    {
        const string prefix = "\u200C";
        const string composed = "\u00E9", decomposed = "e\u0301";
        string document = $"<{prefix}:r xmlns:{prefix}='urn:n' {composed}='first' {decomposed}='second'/>";
        using var reader = new Utf16ConformanceXmlReader(new StringReader(document), bufferSize: 1, historicalExperimentalSemantics: true);
        reader.Read().ShouldBeTrue();
        reader.Prefix.ShouldBe(prefix);
        reader.NamespaceURI.ShouldBe("urn:n");
        reader.LookupNamespace(prefix).ShouldBe("urn:n");
        reader.GetAttribute(composed).ShouldBe("first");
        reader.GetAttribute(decomposed).ShouldBe("second");
        string.Equals(composed, decomposed, StringComparison.Ordinal).ShouldBeFalse();
        reader.Read().ShouldBeFalse();
    }
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(7)]
    [TestCase(64)]
    public void Supplementary_names_and_entities_charge_UTF16_units_not_scalar_count(int buffer)
    {
        string name = char.ConvertFromUtf32(0x10000), value = char.ConvertFromUtf32(0x10001);
        string document = $"<!DOCTYPE {name} [<!ENTITY {name} '{value}'>]><{name}>&{name};</{name}>";
        using var exact = new Utf16ConformanceXmlReader(new StringReader(document), true,
            documentLimit: document.Length + 2, entityLimit: 2, bufferSize: buffer, historicalExperimentalSemantics: true);
        while (exact.Read()) { }
        exact.Input.Budget.DocumentCharacters.ShouldBe(document.Length + 2);
        exact.Input.Budget.EntityCharacters.ShouldBe(2);
        using var shortEntity = new Utf16ConformanceXmlReader(new StringReader(document), true,
            documentLimit: document.Length + 2, entityLimit: 1, bufferSize: buffer, historicalExperimentalSemantics: true);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (shortEntity.Read()) { } }).Code.ShouldBe(ParserErrorCode.EntityLimit);
        using var shortDocument = new Utf16ConformanceXmlReader(new StringReader(document), true,
            documentLimit: document.Length + 1, entityLimit: 2, bufferSize: buffer, historicalExperimentalSemantics: true);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (shortDocument.Read()) { } }).Code.ShouldBe(ParserErrorCode.DocumentLimit);
    }

    [Test]
    public void Name_surrogates_cannot_join_parent_entity_text()
    {
        using var source = new RecordingReader("\uDC00remaining", 1);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        input.PushEntity(new EntityDefinition("fragment", false, "n\uD800"));
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadName()).Code.ShouldBe(ParserErrorCode.TruncatedToken);
        source.Supplied.ShouldBe(0);
        input.State.ShouldBe(ParserInputState.Error);
        input.EntityDepth.ShouldBe(0);
    }

    [Test]
    public void Low_surrogate_refill_faults_preserve_source_identity_and_swallowed_reentry_is_terminal()
    {
        foreach (bool reenter in new[] { false, true })
        {
            string text = char.ConvertFromUtf32(0x10000);
            using var source = new RecordingReader(text, 1) { SwallowCallbackError = reenter };
            using var input = new Utf16ParserInput(source, bufferSize: 1);
            input.Peek().ShouldBe(text[0]);
            var failure = new IOException("low-surrogate read failed");
            source.BeforeRead = reenter ? () => input.Read() : () => throw failure;
            if (reenter) ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadName()).Code.ShouldBe(ParserErrorCode.ReentrantOperation);
            else ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => new InternalSubsetReader(input).ReadName()).ShouldBeSameAs(failure);
            input.State.ShouldBe(ParserInputState.Error);
            int calls = source.Requests.Count;
            input.Read().ShouldBe(-1);
            source.Requests.Count.ShouldBe(calls);
            source.IsDisposed.ShouldBeFalse();
        }
    }

    [Test]
    public void Characters_above_the_name_ceiling_remain_legal_in_literal_content()
    {
        string value = char.ConvertFromUtf32(0xF0000) + char.ConvertFromUtf32(0x10FFFF);
        using var reader = new Utf16ConformanceXmlReader(new StringReader("<r>" + value + "</r>"), bufferSize: 1, historicalExperimentalSemantics: true);
        reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue();
        reader.Value.ShouldBe(value);
        reader.Read().ShouldBeTrue(); reader.Read().ShouldBeFalse();
    }

    private static bool InRanges(int scalar, (int First, int Last)[] ranges)
    {
        foreach (var range in ranges) if (scalar >= range.First && scalar <= range.Last) return true;
        return false;
    }
    private static string CodePoint(int scalar) => scalar <= 0xFFFF ? new string((char)scalar, 1) : char.ConvertFromUtf32(scalar);
    private static void Reject(string document, int buffer, ParserErrorCode? expected = null)
    {
        using var source = new RecordingReader(document);
        using var reader = new Utf16ConformanceXmlReader(source, true, bufferSize: buffer, historicalExperimentalSemantics: true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
        if (expected is { } code) error.Code.ShouldBe(code);
        else (error.Code is ParserErrorCode.MalformedSubset or ParserErrorCode.MalformedDocument).ShouldBeTrue();
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.Input.EntityDepth.ShouldBe(0);
        int calls = source.Requests.Count;
        reader.Read().ShouldBeFalse();
        source.Requests.Count.ShouldBe(calls);
        source.IsDisposed.ShouldBeFalse();
    }
}
