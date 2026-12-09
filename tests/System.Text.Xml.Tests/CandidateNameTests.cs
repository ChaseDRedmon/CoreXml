using System.Text.Xml.Internal;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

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

    [Fact]
    public void Classifier_matches_normative_intervals_for_every_Unicode_value_and_sentinels()
    {
        for (int scalar = -1; scalar <= 0x110000; scalar++)
        {
            bool start = InRanges(scalar, StartRanges);
            Assert.Equal(start, XmlNameCharacters.IsStart(scalar));
            Assert.Equal(start || InRanges(scalar, ExtraRanges), XmlNameCharacters.IsCharacter(scalar));
        }
        foreach (int sentinel in new[] { int.MinValue, int.MaxValue })
        {
            Assert.False(XmlNameCharacters.IsStart(sentinel));
            Assert.False(XmlNameCharacters.IsCharacter(sentinel));
        }
    }

    public static IEnumerable<object[]> StartSamples() => StartRanges.SelectMany(x => new[] { x.First, x.Last })
        .Concat([0x2FE, 0x200C, 0x309A, 0x1FFFE, 0x1FFFF]).Where(x => x != ':').Distinct().Select(x => new object[] { x });

    [Theory]
    [MemberData(nameof(StartSamples))]
    public void Start_boundaries_work_in_document_DTD_and_reference_contexts(int scalar)
    {
        string name = CodePoint(scalar);
        string subset = $"<!ENTITY {name} 'value'><!ENTITY % {name} \"<!NOTATION {name} SYSTEM 'metadata'>\">%{name};"
            + $"<!ELEMENT {name} (#PCDATA|{name})*><!ATTLIST {name} {name} NMTOKENS #IMPLIED d CDATA '&{name};' choice ({name}|0:{name}) #IMPLIED note NOTATION ({name}) #IMPLIED>";
        string document = $"<?{name} data?><!DOCTYPE {name} [{subset}]><{name} xmlns:p='urn:p' p:{name}='q' {name}=' &{name}; '><{name}/></{name}>";
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var reader = new CandidateXmlReader(new StringReader(document), true, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.ProcessingInstruction, reader.NodeType);
            Assert.Equal(name, reader.Name);
            Assert.True(reader.Read());
            Assert.Equal(name, reader.Name);
            var model = reader.Dtd!;
            Assert.Equal("value", model.Entities[(name, false)].Text);
            Assert.True(model.Notations[name].Origin.IsFromParameterEntity);
            Assert.Equal($"(#PCDATA|{name})*", model.Elements[name].ContentModel);
            Assert.Equal(new[] { name, "0:" + name }, model.Attributes[(name, "choice")].AllowedValues);
            Assert.Equal(new[] { name }, model.Attributes[(name, "note")].AllowedValues);
            Assert.True(reader.Read());
            Assert.Equal(name, reader.LocalName);
            Assert.Same(reader.Name, reader.NameTable.Get(reader.Name));
            Assert.Equal("value", reader.GetAttribute(name));
            Assert.Equal("value", reader.GetAttribute("d"));
            Assert.Equal("q", reader.GetAttribute(name, "urn:p"));
            Assert.True(reader.Read());
            Assert.True(reader.IsEmptyElement);
            Assert.Equal(name, reader.Name);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.Equal(name, reader.Name);
            Assert.False(reader.Read());
        }
    }

    [Theory]
    [InlineData(0x2D)]
    [InlineData(0x2E)]
    [InlineData(0x30)]
    [InlineData(0x39)]
    [InlineData(0xB7)]
    [InlineData(0x300)]
    [InlineData(0x36F)]
    [InlineData(0x203F)]
    [InlineData(0x2040)]
    public void Continuation_only_characters_cannot_start_NCNames_but_can_start_Nmtokens(int scalar)
    {
        string character = CodePoint(scalar);
        foreach (int buffer in new[] { 1, 7 })
        {
            string name = "n" + character;
            using var input = new ParserInput(new StringReader($"<!ATTLIST {name} {name} ({character}|:{character}:) #IMPLIED>"), bufferSize: buffer);
            var definition = Assert.Single(new InternalSubsetReader(input).ReadModel().Attributes).Value;
            Assert.Equal(new[] { character, ":" + character + ":" }, definition.AllowedValues);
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

    [Theory]
    [MemberData(nameof(InvalidSamples))]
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

    [Theory]
    [InlineData(":n")]
    [InlineData("n:")]
    [InlineData("n::x")]
    [InlineData("n:x:y")]
    [InlineData("n:1")]
    public void QName_separator_rules_remain_distinct_from_Nmtokens(string name)
    {
        Reject($"<{name} xmlns:n='urn:n'/>", 1);
        Reject($"<r xmlns:n='urn:n' {name}='v'/>", 1);
        using var input = new ParserInput(new StringReader($"<!ATTLIST r a ({name}) #IMPLIED>"), bufferSize: 1);
        Assert.Equal(name, Assert.Single(new InternalSubsetReader(input).ReadModel().Attributes).Value.AllowedValues[0]);
    }

    [Fact]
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

    [Fact]
    public void Names_are_not_normalized_or_case_folded_and_Unicode_prefixes_bind_normally()
    {
        const string prefix = "\u200C";
        const string composed = "\u00E9", decomposed = "e\u0301";
        string document = $"<{prefix}:r xmlns:{prefix}='urn:n' {composed}='first' {decomposed}='second'/>";
        using var reader = new CandidateXmlReader(new StringReader(document), bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.Read());
        Assert.Equal(prefix, reader.Prefix);
        Assert.Equal("urn:n", reader.NamespaceURI);
        Assert.Equal("urn:n", reader.LookupNamespace(prefix));
        Assert.Equal("first", reader.GetAttribute(composed));
        Assert.Equal("second", reader.GetAttribute(decomposed));
        Assert.NotEqual(composed, decomposed, StringComparer.Ordinal);
        Assert.False(reader.Read());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(64)]
    public void Supplementary_names_and_entities_charge_UTF16_units_not_scalar_count(int buffer)
    {
        string name = char.ConvertFromUtf32(0x10000), value = char.ConvertFromUtf32(0x10001);
        string document = $"<!DOCTYPE {name} [<!ENTITY {name} '{value}'>]><{name}>&{name};</{name}>";
        using var exact = new CandidateXmlReader(new StringReader(document), true,
            documentLimit: document.Length + 2, entityLimit: 2, bufferSize: buffer, historicalExperimentalSemantics: true);
        while (exact.Read()) { }
        Assert.Equal(document.Length + 2, exact.Input.Budget.DocumentCharacters);
        Assert.Equal(2, exact.Input.Budget.EntityCharacters);
        using var shortEntity = new CandidateXmlReader(new StringReader(document), true,
            documentLimit: document.Length + 2, entityLimit: 1, bufferSize: buffer, historicalExperimentalSemantics: true);
        Assert.Equal(ParserErrorCode.EntityLimit, Assert.Throws<ParserFailure>(() => { while (shortEntity.Read()) { } }).Code);
        using var shortDocument = new CandidateXmlReader(new StringReader(document), true,
            documentLimit: document.Length + 1, entityLimit: 2, bufferSize: buffer, historicalExperimentalSemantics: true);
        Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => { while (shortDocument.Read()) { } }).Code);
    }

    [Fact]
    public void Name_surrogates_cannot_join_parent_entity_text()
    {
        using var source = new RecordingReader("\uDC00remaining", 1);
        using var input = new ParserInput(source, bufferSize: 1);
        input.PushEntity(new EntityDefinition("fragment", false, "n\uD800"));
        Assert.Equal(ParserErrorCode.TruncatedToken, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadName()).Code);
        Assert.Equal(0, source.Supplied);
        Assert.Equal(ParserInputState.Error, input.State);
        Assert.Equal(0, input.EntityDepth);
    }

    [Fact]
    public void Low_surrogate_refill_faults_preserve_source_identity_and_swallowed_reentry_is_terminal()
    {
        foreach (bool reenter in new[] { false, true })
        {
            string text = char.ConvertFromUtf32(0x10000);
            using var source = new RecordingReader(text, 1) { SwallowCallbackError = reenter };
            using var input = new ParserInput(source, bufferSize: 1);
            Assert.Equal(text[0], input.Peek());
            var failure = new IOException("low-surrogate read failed");
            source.BeforeRead = reenter ? () => input.Read() : () => throw failure;
            if (reenter) Assert.Equal(ParserErrorCode.ReentrantOperation, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadName()).Code);
            else Assert.Same(failure, Assert.Throws<IOException>(() => new InternalSubsetReader(input).ReadName()));
            Assert.Equal(ParserInputState.Error, input.State);
            int calls = source.Requests.Count;
            Assert.Equal(-1, input.Read());
            Assert.Equal(calls, source.Requests.Count);
            Assert.False(source.IsDisposed);
        }
    }

    [Fact]
    public void Characters_above_the_name_ceiling_remain_legal_in_literal_content()
    {
        string value = char.ConvertFromUtf32(0xF0000) + char.ConvertFromUtf32(0x10FFFF);
        using var reader = new CandidateXmlReader(new StringReader("<r>" + value + "</r>"), bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.Read()); Assert.True(reader.Read());
        Assert.Equal(value, reader.Value);
        Assert.True(reader.Read()); Assert.False(reader.Read());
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
        using var reader = new CandidateXmlReader(source, true, bufferSize: buffer, historicalExperimentalSemantics: true);
        var error = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
        if (expected is { } code) Assert.Equal(code, error.Code);
        else Assert.True(error.Code is ParserErrorCode.MalformedSubset or ParserErrorCode.MalformedDocument);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.Equal(0, reader.Input.EntityDepth);
        int calls = source.Requests.Count;
        Assert.False(reader.Read());
        Assert.Equal(calls, source.Requests.Count);
        Assert.False(source.IsDisposed);
    }
}
