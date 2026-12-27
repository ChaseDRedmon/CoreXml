using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

/// <summary>
/// Bounded #7 evidence, not a backend proposal or standards-pass counter.
/// Originals inspected in /var/tmp/stx-p3-corpuszip01/original.zip, SHA256
/// f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb.
/// Only bounded, authenticated corpus bytes and the independent hand-authored control are admitted.
/// Legacy readers have no character quotas: fixed nonrecursive inputs and event caps do
/// NOT establish bounded work inside Read(), general resource safety or adoption readiness.
/// </summary>
public sealed class NativeDtdVisibilityTests
{
    // Archived member paths, original lengths and SHA256; no original content is vendored.
    private static readonly (string Id, string Path, int Length, string Sha)[] Originals =
    [
        ("rmt-ns10-012", "xmlconf/eduni/namespaces/1.0/012.xml", 472,
            "4dede8c9498eadf6d39dbec5f1afa489d5ef6df95b9a1bdc4d453bb99344671b"),
        ("rmt-ns10-043", "xmlconf/eduni/namespaces/1.0/043.xml", 119,
            "8adddafc4435c4303a3e0a6b823cc6aeffa9f6e1a4983a228f0a94ffb0734bc7"),
        ("rmt-ns10-044", "xmlconf/eduni/namespaces/1.0/044.xml", 131,
            "47555bc24bcb1b73f0c01d060614b4d994296ef9d225860ab8261748a7511ed2")
    ];

    // XML 1.0 Fifth Edition §3.3.3:
    // https://www.w3.org/TR/2008/REC-xml-20081126/#AVNormalize
    // Non-CDATA values collapse spaces BEFORE namespace binding. Thus 012 violates
    // Namespaces 1.0 Third Edition §6.3, NSC: Attributes Unique:
    // https://www.w3.org/TR/2009/REC-xml-names-20091208/#uniqAttrs
    // 043/044 violate §7 Conformance of Documents (entity and notation names must
    // be NCNames), even though the declarations are unused. 044's catalog/comment
    // says "entity"; its actual declaration is a NOTATION, not an entity reference.
    // https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance
    [CorpusFact, Category("Corpus")]
    public void Original_negative_visibility_is_not_a_standards_pass()
    {
        string root = CorpusRepository.CorpusRoot;
        Path.IsPathFullyQualified(root).ShouldBeTrue("Corpus root must be absolute.");
        foreach (var original in Originals)
            CheckOriginal(root, original.Id, original.Path, original.Length, original.Sha);
    }

    private void CheckOriginal(string root, string id, string path, int length, string sha)
    {
        path.ShouldStartWith("xmlconf/",Shouldly.Case.Sensitive);
        string localPath = Path.GetFullPath(Path.Combine(root, path["xmlconf/".Length..]));
        using var file = File.OpenRead(localPath);
        file.Length.ShouldBe((long)length);
        byte[] bytes = new byte[length];
        file.ReadExactly(bytes);
        file.ReadByte().ShouldBe(-1);
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant().ShouldBe(sha);
        string literal = new UTF8Encoding(false, true).GetString(bytes);
        global::NUnit.Framework.TestContext.Out.WriteLine($"{id}; original={path}; length={length}; sha256={sha}; normative=reject");
        foreach (string route in Routes)
        {
            var result = Observe(literal, route);
            if (string.Equals(route, "production", StringComparison.Ordinal) && string.Equals(id, "rmt-ns10-012", StringComparison.Ordinal))
            {
                result.Accepted.ShouldBeFalse();
                AssertDuplicateFailure(result);
                var byteResult = Observe(literal, route, bytes: true);
                byteResult.Accepted.ShouldBeFalse();
                AssertDuplicateFailure(byteResult);
                global::NUnit.Framework.TestContext.Out.WriteLine("production: rejected normalized duplicate (bounded guard; TextReader and Stream)");
            }
            else if (string.Equals(route, "production", StringComparison.Ordinal))
            {
                result.Accepted.ShouldBeFalse();
                AssertColonRefusal(literal, bytes: false);
                AssertColonRefusal(literal, bytes: true);
                global::NUnit.Framework.TestContext.Out.WriteLine("production: rejected colon declaration before DocumentType/elements (TextReader and Stream)");
            }
            else if (string.Equals(route, "secure", StringComparison.Ordinal))
            {
                // Deliberate known-production-mismatch witness, NEVER a standards pass.
                result.Accepted.ShouldBeTrue("Known native observation changed; adjudicate, do not relabel as a pass.");
                global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: KNOWN PRODUCTION MISMATCH (accepted normative negative)");
            }
            if (string.Equals(route, "candidate", StringComparison.Ordinal))
            {
                result.Accepted.ShouldBeFalse();
                result.FailureCode.ShouldBe(string.Equals(id, "rmt-ns10-012"
, StringComparison.Ordinal) ? ParserErrorCode.MalformedDocument
                    : ParserErrorCode.ColonInDtdDeclarationName);
            }
            // Legacy outcome is measured, not guessed from its Normalization switch.
            global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: accepted={result.Accepted}; declarations exposed as structured events={result.Declarations}");
            result.Declarations.ShouldBe(0);
            if (string.Equals(id, "rmt-ns10-012", StringComparison.Ordinal) && result.Accepted)
            {
                if (route is "production" or "secure") result.Attributes["foo/@xmlns:b"].ShouldBe("urn:xyzzy");
                result.Attributes["bar/@a:attr"].ShouldBe("1");
                result.Attributes["bar/@b:attr"].ShouldBe("2");
            }
        }
    }

    // Independently valid XML+Namespaces control: ordinary CDATA and NMTOKENS
    // attributes isolate normalization from namespace binding. No external subset or fetch:
    // an unused notation's PUBLIC identifier is metadata, not a resource request.
    private const string Control = "<!DOCTYPE r [<!ELEMENT r EMPTY>"
        + "<!ATTLIST r c CDATA #IMPLIED t NMTOKENS #IMPLIED>"
        + "<!ENTITY unused 'ok'><!NOTATION note PUBLIC 'local-note'>]>"
        + "<r c=' a  b ' t=' a  b '/>";

    [Test]
    public void Valid_control_distinguishes_value_normalization_from_declaration_visibility()
    {
        foreach (string route in Routes)
        {
            var result = Observe(Control, route);
            result.Accepted.ShouldBeTrue();
            result.Attributes["r/@c"].ShouldBe(" a  b ");
            if (string.Equals(route, "candidate", StringComparison.Ordinal))
            {
                // Independent XML §3.3.3 expectation, not learned from this execution.
                result.Attributes["r/@t"].ShouldBe("a b");
                global::NUnit.Framework.TestContext.Out.WriteLine("candidate: normative typed-control expectation=[a b]");
            }
            else
            {
                // Native per-route normalization has not been established from pinned
                // source here. Record it separately; neither alternative is an oracle.
                global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: OBSERVATION ONLY typed-control NMTOKENS=[{result.Attributes["r/@t"]}]; normative XML value=[a b]; no native-value assertion");
            }
            result.Declarations.ShouldBe(0);
        }
        using var input = new StringReader(Control);
        using var candidate = new Utf16ConformanceXmlReader(input, allowDtd: true, documentLimit: 2048, entityLimit: 128, historicalExperimentalSemantics: true);
        while (candidate.Read()) { }
        var dtd = candidate.Dtd.ShouldBeOfType<DtdModel>();
        dtd.Attributes[("r", "c")].Type.ShouldBe(DtdAttributeType.CData);
        dtd.Attributes[("r", "t")].Type.ShouldBe(DtdAttributeType.NmTokens);
        dtd.Entities.ContainsKey(("unused", false)).ShouldBeTrue();
        dtd.Notations.ContainsKey("note").ShouldBeTrue();
        // Candidate-only internal model, NOT a native XmlReader event or public API.
    }
    [TestCase("<!ENTITY bad:name 'unused'>")]
    [TestCase("<!ENTITY :bad 'unused'>")]
    [TestCase("<!NOTATION bad: PUBLIC 'local-note'>")]
    [TestCase("<!NOTATION bad:name PUBLIC 'local-note'>")]
    [TestCase("<!NOTATION good SYSTEM 'https://example.invalid/a>b'><!ENTITY bad:name 'unused'>")]
    [TestCase("<!ENTITY good 'quoted > boundary'><!NOTATION bad:name PUBLIC 'local-note'>")]
    public void Colon_declarations_are_refused_before_DocumentType(string subset)
    {
        string literal = "<!DOCTYPE r [" + subset + "]><r/>";
        AssertColonRefusal(literal, bytes: false);
        AssertColonRefusal(literal, bytes: true);
    }
    [TestCase("<!ELEMENT p:r EMPTY><!ATTLIST p:r p:a CDATA #IMPLIED>","<p:r xmlns:p='urn:p' p:a='ok'/>")]
    [TestCase("<!ENTITY good 'a:b > &quot;quoted&quot;'><!NOTATION good SYSTEM 'https://example.invalid/a:b>c'>","<r/>")]
    [TestCase("<!-- <!ENTITY bad:name 'unused'> --><?probe <!NOTATION bad:name PUBLIC 'note'> ?>","<r/>")]
    [TestCase("<!ENTITY good \"<!ENTITY bad:name 'unused'>\">","<r/>")]
    [TestCase("","<r a='a:b'>https://example.invalid/a:b</r>")]
    public void Legitimate_colons_and_misleading_declaration_text_remain_native_accepted(string subset, string element)
    {
        foreach (bool bytes in new[] { false, true })
            Observe("<!DOCTYPE r [" + subset + "]>" + element, "production", bytes).Accepted.ShouldBeTrue();
    }
    [TestCase("<!-- % -->","")]
    [TestCase("","<!-- % -->")]
    [TestCase("<!ATTLIST r a CDATA '100%'>","")]
    [TestCase("","<?probe % ?>")]
    [TestCase("<!NOTATION good SYSTEM 'https://example.invalid/100%'>","")]
    public void Percent_anywhere_delegates_without_an_extra_NCName_verdict(string before, string after)
    {
        // Deliberate scope ceiling: these native-accepted normative negatives are NOT
        // standards passes. A percent anywhere delegates the entire subset, even when
        // it is only quoted/comment text, and even after an offending declaration.
        string literal = "<!DOCTYPE r [" + before + "<!ENTITY bad:name 'unused'>" + after + "]><r/>";
        foreach (bool bytes in new[] { false, true })
            Observe(literal, "production", bytes).Accepted.ShouldBeTrue();
    }
    [TestCase(65536)]
    [TestCase(65537)]
    public void Subset_code_unit_boundary_is_exact(int length)
    {
        const string declaration = "<!NOTATION bad:name PUBLIC 'note'>";
        // Include a surrogate pair: this ceiling counts UTF-16 code units, not scalars.
        string subset = "<!--\U00010000" + new string('x', length - declaration.Length - 9)
            + "-->" + declaration;
        subset.Length.ShouldBe(length);
        string literal = "<!DOCTYPE r [" + subset + "]><r/>";
        AssertNativeSubset(literal, subset, documentLimit: 100000);
        if (length == 65536)
        {
            AssertColonRefusal(literal, bytes: false, documentLimit: 100000);
            AssertColonRefusal(literal, bytes: true, documentLimit: 100000);
            return;
        }
        // Native-accepted normative negative above the bounded guard's ceiling.
        // This is not a resource-safety or standards claim.
        foreach (bool bytes in new[] { false, true })
        {
            using var input = new StringReader(literal);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(literal));
            var options = new XmlSerializerOptions { AllowDtd = true, MaxCharactersInDocument = 100000 };
            using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(input, options);
            bool sawDtd = false, sawRoot = false;
            while (reader.Read())
            {
                sawDtd |= reader.NodeType == CoreXmlNodeType.DocumentType;
                sawRoot |= reader.NodeType == CoreXmlNodeType.Element && string.Equals(reader.Name, "r", StringComparison.Ordinal);
            }
            sawDtd.ShouldBeTrue();
            sawRoot.ShouldBeTrue();
        }
    }
    [TestCase("<!ENTITY % p \"<!ENTITY bad:name 'unused'>\">%p;")]
    [TestCase("<!ENTITY good '&#34;><!ENTITY bad:name &#34;unused&#34;>'>")]
    [TestCase("<!ENTITY good '&#60;!ENTITY bad:name &#34;unused&#34;&#62;'>")]
    public void Native_subset_is_lexical_not_synthesized_replacement_markup(string subset)
    {
        string literal = "<!DOCTYPE r [" + subset + "]><r/>";
        AssertNativeSubset(literal, subset);
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new StringReader(literal);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(literal));
            var options = new XmlSerializerOptions { AllowDtd = true };
            using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
            reader.ReadState.ShouldBe(CoreXmlReadState.Initial);
            reader.NodeType.ShouldBe(CoreXmlNodeType.None);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
            reader.Value.ShouldBe(subset);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            reader.Name.ShouldBe("r");
            reader.Read().ShouldBeFalse();
        }
        // The PE's percent marker remains in Value; replacement declarations are not
        // appended. Numeric quotes/markup remain references inside an opaque literal.
        // PE acceptance is a documented guard ceiling, not a namespaces standards pass.
    }
    // The former (child*) inputs are now recognized; retain this fallback identity
    // with the existing percent ceiling and test the original models separately below.
    [TestCase("<!-- % -->","")]
    [TestCase("","<!-- % -->")]
    public void Unsupported_prefix_or_suffix_delegates_the_whole_subset(string before, string after)
    {
        string subset = before + "<!ENTITY bad:name 'unused'>" + after;
        string literal = "<!DOCTYPE r [" + subset + "]><r/>";
        AssertNativeSubset(literal, subset);
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new StringReader(literal);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(literal));
            var options = new XmlSerializerOptions { AllowDtd = true };
            using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
            reader.ReadState.ShouldBe(CoreXmlReadState.Initial);
            reader.NodeType.ShouldBe(CoreXmlNodeType.None);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
            reader.Value.ShouldBe(subset);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            reader.Read().ShouldBeFalse();
        }
        // In particular, do not issue an early colon verdict before seeing an
        // unsupported suffix. These native-accepted negatives are not standards passes.
    }
    [TestCase("<!ELEMENT r (child*)>")]
    [TestCase("<!ATTLIST r a CDATA #IMPLIED>")]
    [TestCase("<!ELEMENT r (#PCDATA | child | other)*>")]
    [TestCase("<!ELEMENT r ((child|other)+,tail?)>")]
    public void Complete_supported_prefix_and_suffix_retain_the_declaration_verdict(string supported)
    {
        const string declaration = "<!ENTITY bad:name 'unused'>";
        foreach (string subset in new[] { supported + declaration, declaration + supported })
        {
            string literal = "<!DOCTYPE r [" + subset + "]><r/>";
            AssertNativeSubset(literal, subset);
            AssertColonRefusal(literal, bytes: false);
            AssertColonRefusal(literal, bytes: true);
        }
    }
    [TestCase(64)]
    [TestCase(65)]
    public void Children_group_depth_is_a_whole_subset_recognition_ceiling(int depth)
    {
        string model = "<!ELEMENT r " + new string('(', depth) + "child" + new string(')', depth) + ">";
        const string declaration = "<!ENTITY bad:name 'unused'>";
        foreach (string subset in new[] { model + declaration, declaration + model })
        {
            string literal = "<!DOCTYPE r [" + subset + "]><r/>";
            AssertNativeSubset(literal, subset);
            foreach (bool bytes in new[] { false, true })
            {
                if (depth == 64) AssertColonRefusal(literal, bytes);
                else Observe(literal, "production", bytes).Accepted.ShouldBeTrue();
            }
        }
    }

    [Test]
    public void Injected_reader_settings_are_not_authority_for_DocumentType_checks()
    {
        using var input = new StringReader("<!DOCTYPE r [<!ENTITY bad:name 'unused'>]><r/>");
        using var native = new MisleadingDtdSettingsReader(input);
        native.Settings.DtdProcessing.ShouldBe(DtdProcessing.Parse);
        using var reader = new FrameworkNativeReaderAdapter(new FrameworkNativeReaderGuard(native, 8));
        reader.ReadState.ShouldBe(CoreXmlReadState.Initial);
        reader.NodeType.ShouldBe(CoreXmlNodeType.None);
        // Even Parse settings do not vouch for an injected reader’s lexical subset.
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        reader.Read().ShouldBeFalse();
    }

    private sealed class MisleadingDtdSettingsReader : XmlTextReader
    {
        internal MisleadingDtdSettingsReader(TextReader input) : base(input)
        {
            DtdProcessing = DtdProcessing.Parse;
            XmlResolver = null;
        }

        public override XmlReaderSettings Settings => new() { DtdProcessing = DtdProcessing.Parse };
        public override string Value => NodeType == XmlNodeType.DocumentType
            ? throw new InvalidOperationException("Untrusted subset value was inspected.") : base.Value;
    }

    private static void AssertNativeSubset(string literal, string expected, long documentLimit = 2048)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new StringReader(literal);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(literal));
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse, XmlResolver = null,
                MaxCharactersInDocument = documentLimit, MaxCharactersFromEntities = 128
            };
            using var reader = bytes ? XmlReader.Create(stream, settings) : XmlReader.Create(text, settings);
            reader.ReadState.ShouldBe(ReadState.Initial);
            reader.NodeType.ShouldBe(XmlNodeType.None);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(XmlNodeType.DocumentType);
            reader.Value.ShouldBe(expected);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(XmlNodeType.Element);
            reader.Name.ShouldBe("r");
            reader.Read().ShouldBeFalse();
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void External_subset_is_denied_before_DocumentType_by_production_resolver(bool bytes)
    {
        const string literal = "<!DOCTYPE r SYSTEM 'https://example.invalid/subset.dtd' [<!ENTITY bad:name 'unused'>]><r/>";
        // With a null resolver, native exposes just the unchanged internal subset.
        AssertNativeSubset(literal, "<!ENTITY bad:name 'unused'>");
        using var text = new StringReader(literal);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(literal));
        var options = new XmlSerializerOptions { AllowDtd = true };
        using var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options);
        reader.ReadState.ShouldBe(CoreXmlReadState.Initial);
        var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() =>
        {
            while (reader.Read())
            {
                reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
                reader.NodeType.ShouldNotBe(CoreXmlNodeType.Element);
            }
        });
        failure.Message.ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        reader.Read().ShouldBeFalse();
    }
    [TestCase(false)]
    [TestCase(true)]
    public void No_DTD_and_external_resolution_policy_remain_unchanged(bool bytes)
    {
        Observe("<r xmlns:p='urn:p' p:a='ok'/>", "production", bytes).Accepted.ShouldBeTrue();
        foreach (string literal in new[]
        {
            "<!DOCTYPE r SYSTEM 'https://example.invalid/subset.dtd'><r/>",
            "<!DOCTYPE r [<!ENTITY ext SYSTEM 'https://example.invalid/entity'>]><r>&ext;</r>"
        })
        {
            var result = Observe(literal, "production", bytes);
            result.Accepted.ShouldBeFalse();
            var failure = result.XmlFailure.ShouldBeOfType<XmlException>();
            failure.Message.ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        }
    }

    private static void AssertColonRefusal(string literal, bool bytes, long documentLimit = 2048)
    {
        using var input = new StringReader(literal);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(literal));
        var options = new XmlSerializerOptions
        {
            AllowDtd = true, MaxCharactersInDocument = documentLimit,
            MaxCharactersFromEntities = 128, MaxDepth = 8
        };
        using (var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(input, options))
        {
            var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() =>
            {
                while (reader.Read())
                {
                    reader.NodeType.ShouldNotBe(CoreXmlNodeType.DocumentType);
                    reader.NodeType.ShouldNotBe(CoreXmlNodeType.Element);
                }
            });
            failure.Message.ShouldStartWith("DTD entity and notation declaration names must not contain a colon.",Shouldly.Case.Sensitive);
            (failure.LineNumber > 0).ShouldBeTrue();
            (failure.LinePosition > 0).ShouldBeTrue();
            reader.Read().ShouldBeFalse();
            reader.Read().ShouldBeFalse();
        }
        stream.CanRead.ShouldBeTrue();
        input.Peek().ShouldBeInRange(-1,char.MaxValue);
    }

    // "production" retains the historical native factory's logical identity, not current Core production.
    private static readonly string[] Routes = ["production", "secure", "legacy-normalized", "legacy-raw", "candidate"];
    private sealed record Observation(bool Accepted, int Declarations, Dictionary<string, string> Attributes,
        ParserErrorCode? FailureCode = null, XmlException? XmlFailure = null);

    private static void AssertDuplicateFailure(Observation result)
    {
        var failure = result.XmlFailure.ShouldBeOfType<XmlException>();
        failure.Message.ShouldStartWith("Duplicate expanded XML attribute name.",Shouldly.Case.Sensitive);
        (failure.LineNumber > 0).ShouldBeTrue();
        (failure.LinePosition > 0).ShouldBeTrue();
    }

    private Observation Observe(string literal, string route, bool bytes = false)
    {
        literal.Length.ShouldBeInRange(1,1024);
        using var input = new StringReader(literal);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(literal));
        var options = new XmlSerializerOptions
        {
            AllowDtd = true, MaxCharactersInDocument = 2048,
            MaxCharactersFromEntities = 128, MaxDepth = 8
        };
        using XmlReader? nativeReader = route switch
        {
            "production" or "candidate" => null,
            "secure" => XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse, XmlResolver = null,
                MaxCharactersInDocument = 2048, MaxCharactersFromEntities = 128
            }),
            "legacy-normalized" or "legacy-raw" => new XmlTextReader(input)
            {
                DtdProcessing = DtdProcessing.Parse, XmlResolver = null,
                Normalization = string.Equals(route, "legacy-normalized", StringComparison.Ordinal),
                EntityHandling = EntityHandling.ExpandCharEntities
            },
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
        using CoreXmlReader? ownedReader = route switch
        {
            "production" => bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(input, options),
            "candidate" => new Utf16ConformanceXmlReader(input, allowDtd: true,
                documentLimit: 2048, entityLimit: 128, elementDepthLimit: 8, historicalExperimentalSemantics: true),
            _ => null
        };
        // Only native schema observation uses FrameworkReader. Reads and navigation
        // stay on the production adapter, including its selected guard.
        XmlReader? schemaReader = nativeReader;
        if (string.Equals(route, "production", StringComparison.Ordinal))
        {
            var adapter = ownedReader.ShouldBeOfType<FrameworkNativeReaderAdapter>();
            schemaReader = adapter.FrameworkReader.ShouldBeOfType<FrameworkNativeReaderGuard>();
        }
        if (string.Equals(route, "candidate", StringComparison.Ordinal))
        {
            typeof(CoreXmlReader).GetProperty("SchemaInfo").ShouldBeNull();
            ownedReader!.GetType().GetProperty("SchemaInfo").ShouldBeNull();
            global::NUnit.Framework.TestContext.Out.WriteLine("candidate: schema observation unavailable-by-owned-contract");
        }
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        int events = 0, declarations = 0;
        try
        {
            if (ownedReader is not null)
            {
                while (ownedReader.Read())
                {
                    (++events).ShouldBeInRange(1,128);
                    ownedReader.Depth.ShouldBeInRange(0,8);
                    ownedReader.Value.Length.ShouldBeInRange(0,1024);
                    global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: {ownedReader.NodeType} name={ownedReader.Name} valueLength={ownedReader.Value.Length}");
                    // DTD event visibility, opaque subset bytes and structured declarations
                    // are distinct observations. Do not parse or search the raw subset.
                    if (ownedReader.NodeType == CoreXmlNodeType.DocumentType)
                        global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: DTD event exposed; raw DocumentType.Value=[{ownedReader.Value}]; NOT structured declarations");
                    // Entity/Notation have no owned enum members. Preserve the native
                    // numeric/name observation without inventing owned declaration kinds.
                    var declarationKind = (XmlNodeType)(int)ownedReader.NodeType;
                    if (declarationKind is XmlNodeType.Entity or XmlNodeType.Notation)
                    {
                        declarations++;
                        global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: structured declaration event={declarationKind}; name={ownedReader.Name}");
                    }
                    if (ownedReader.NodeType != CoreXmlNodeType.Element) continue;
                    string element = ownedReader.Name;
                    ownedReader.AttributeCount.ShouldBeInRange(0,8);
                    for (int i = 0; i < ownedReader.AttributeCount; i++)
                    {
                        ownedReader.MoveToAttribute(i);
                        attributes.Add(element + "/@" + ownedReader.Name, ownedReader.Value);
                        ownedReader.ValueType.ShouldBe(typeof(string));
                        if (schemaReader is not null)
                        {
                            (schemaReader.SchemaInfo?.SchemaType).ShouldBeNull();
                            global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: @{ownedReader.Name}=[{ownedReader.Value}]; namespace=[{ownedReader.NamespaceURI}]; lookup=[{ownedReader.LookupNamespace(ownedReader.LocalName)}]; schemaType=null; ValueType=String");
                        }
                        else
                        {
                            global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: @{ownedReader.Name}=[{ownedReader.Value}]; namespace=[{ownedReader.NamespaceURI}]; lookup=[{ownedReader.LookupNamespace(ownedReader.LocalName)}]; schema=unavailable-by-owned-contract; ValueType=String");
                        }
                    }
                    ownedReader.MoveToElement();
                }
            }
            else
            {
                while (nativeReader!.Read())
                {
                    (++events).ShouldBeInRange(1,128);
                    nativeReader.Depth.ShouldBeInRange(0,8);
                    nativeReader.Value.Length.ShouldBeInRange(0,1024);
                    global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: {nativeReader.NodeType} name={nativeReader.Name} valueLength={nativeReader.Value.Length}");
                    // DTD event visibility, opaque subset bytes and structured declarations
                    // are distinct observations. Do not parse or search the raw subset.
                    if (nativeReader.NodeType == XmlNodeType.DocumentType)
                        global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: DTD event exposed; raw DocumentType.Value=[{nativeReader.Value}]; NOT structured declarations");
                    if (nativeReader.NodeType is XmlNodeType.Entity or XmlNodeType.Notation)
                    {
                        declarations++;
                        global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: structured declaration event={nativeReader.NodeType}; name={nativeReader.Name}");
                    }
                    if (nativeReader.NodeType != XmlNodeType.Element) continue;
                    string element = nativeReader.Name;
                    nativeReader.AttributeCount.ShouldBeInRange(0,8);
                    for (int i = 0; i < nativeReader.AttributeCount; i++)
                    {
                        nativeReader.MoveToAttribute(i);
                        attributes.Add(element + "/@" + nativeReader.Name, nativeReader.Value);
                        // Nonvalidating native APIs do not expose a declared DTD attribute
                        // type here. Logging the schema slot distinguishes it from ValueType
                        // (which is merely System.String, not CDATA versus NMTOKENS).
                        (nativeReader.SchemaInfo?.SchemaType).ShouldBeNull();
                        nativeReader.ValueType.ShouldBe(typeof(string));
                        global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: @{nativeReader.Name}=[{nativeReader.Value}]; namespace=[{nativeReader.NamespaceURI}]; lookup=[{nativeReader.LookupNamespace(nativeReader.LocalName)}]; schemaType=null; ValueType=String");
                    }
                    nativeReader.MoveToElement();
                }
            }
            global::NUnit.Framework.TestContext.Out.WriteLine($"{route}: structured declaration events={declarations}");
            return new(true, declarations, attributes);
        }
        catch (ParserFailure failure) when (string.Equals(route, "candidate", StringComparison.Ordinal))
        {
            global::NUnit.Framework.TestContext.Out.WriteLine($"candidate rejection: {failure.Code}: {failure.Message}");
            throwIfControl();
            return new(false, declarations, attributes, failure.Code);
        }
        catch (XmlException failure) when (!string.Equals(route, "candidate", StringComparison.Ordinal))
        {
            global::NUnit.Framework.TestContext.Out.WriteLine($"{route} native rejection: {failure.Message}");
            throwIfControl();
            return new(false, declarations, attributes, XmlFailure: failure);
        }

        void throwIfControl() => string.Equals(Control, literal, StringComparison.Ordinal).ShouldBeFalse();
    }
}
