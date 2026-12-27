using System.Buffers;
using System.IO.Pipelines;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FastWriteOmissionChildDto
{
    [XmlAttribute("tag")]
    public string? Tag { get; set; }

    [XmlAttribute("optScore")]
    public int? OptScore { get; set; }

    public string? InheritedNullable { get; set; }
    public int InheritedCount { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public string? AlwaysNilWhenNull { get; set; }
}

public sealed class FastWriteOmissionMatrixDto
{
    [XmlAttribute("strAttr")]
    public string? StrAttr { get; set; }

    [XmlAttribute("nullIntAttr")]
    public int? NullIntAttr { get; set; }

    [XmlAttribute("defZeroAttr")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public int DefZeroAttr { get; set; }

    [XmlAttribute("neverZeroAttr")]
    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public int NeverZeroAttr { get; set; }

    [XmlAttribute("omittedAttr")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)]
    public string? OmittedAttr { get; set; } = "never-written";

    public string? InheritStr { get; set; }
    public int InheritInt { get; set; }
    public int? InheritNullableInt { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public string? ExplicitNeverStr { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public int ExplicitNeverInt { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public string? ReadIgnoredStr { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)]
    public string? WriteIgnoredStr { get; set; } = "hidden";

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? NullOmittedStr { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public int? NullOmittedInt { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public int DefaultOmittedInt { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public string? DefaultOmittedStr { get; set; }

    [XmlRequired]
    public string? RequiredNullableStr { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public FastWriteOmissionChildDto? NullOmittedChild { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public FastWriteOmissionChildDto? NeverOmittedChild { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public List<string?>? NullOmittedList { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public int[]? NeverOmittedArray { get; set; }

    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public List<FastWriteOmissionChildDto?>? NullOmittedChildList { get; set; }
}

#pragma warning disable CS0649
public sealed class FastWriteFieldsDto
{
    [XmlAttribute("code")]
    public string? Code { get; set; }

    [XmlAttribute("version")]
    public int? Version { get; set; }

    [XmlAttribute("flags")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public int Flags { get; set; }

    [XmlElement("Id")]
    public int Id;

    [XmlIncludeMember]
    public readonly string FixedOrigin = "corexml-fastwrite";

    [XmlIncludeMember]
    internal long InternalSeq;

    [XmlIncludeMember]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? OptionalNote;

    [XmlIncludeMember]
    public List<int>? Numbers;
}

[DataContract(Namespace = "urn:corexml:fastwrite:dc")]
public sealed class FastWriteDataContractEmitDefaultDto
{
    [DataMember(Order = 1, EmitDefaultValue = false)]
    public int ZeroOmitted;

    [DataMember(Order = 2, EmitDefaultValue = true)]
    public int ZeroPreserved;

    [DataMember(Order = 3, EmitDefaultValue = false)]
    public string? NullOmitted { get; set; }

    [DataMember(Order = 4, EmitDefaultValue = true)]
    public string? NullPreserved { get; set; }

    [DataMember(Order = 5, Name = "PrivateTag", EmitDefaultValue = false)]
    private string? _privateTag;

    public void SetPrivateTag(string? value) => _privateTag = value;
}
#pragma warning restore CS0649

public sealed class FastWriteAttributedTextChild
{
    [XmlAttribute("lang")]
    public string? Lang { get; set; }

    [XmlAttribute("priority")]
    public int? Priority { get; set; }

    [XmlAttribute("weight")]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingDefault)]
    public int Weight { get; set; }

    [XmlText]
    public string Body { get; set; } = "";
}

public sealed class FastWriteNullableIntTextChild
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlText]
    public int? Score { get; set; }
}

public sealed class FastWriteRequiredNullableTextDto
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlText]
    [XmlRequired]
    public int? RequiredScore { get; set; }
}

public sealed class FastWriteTextParentEnvelope
{
    public FastWriteAttributedTextChild? Primary { get; set; }
    public FastWriteNullableIntTextChild? Secondary { get; set; }
    public List<FastWriteAttributedTextChild?>? Notes { get; set; }
    public FastWriteNullableIntTextChild?[]? Scores { get; set; }
}

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(FastWriteOmissionMatrixDto))]
[XmlSerializable(typeof(FastWriteOmissionChildDto))]
[XmlSerializable(typeof(FastWriteFieldsDto))]
[XmlSerializable(typeof(FastWriteAttributedTextChild))]
[XmlSerializable(typeof(FastWriteNullableIntTextChild))]
[XmlSerializable(typeof(FastWriteTextParentEnvelope))]
public partial class FastWriteMetadataOnlyTestContext : XmlSerializerContext;

// Serialized because parallel TestCase runs can observe plan.CompiledBody == null while another thread holds CompilationState == 1 (see ReflectionFastWrite.Compiled.cs:209).
[NonParallelizable]
public sealed class FastWriteIgnoreFieldsTextTests
{
    [TestCase(XmlIgnoreCondition.Never,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingNull,false)]
    [TestCase(XmlIgnoreCondition.WhenWritingDefault,false)]
    [TestCase(XmlIgnoreCondition.Never,true)]
    public async Task PerMemberIgnoreConditions_OverrideAndInheritOptionsIdenticallyAcrossAllFastWriteRoutes(
        XmlIgnoreCondition defaultIgnore,
        bool legacyIgnoreNullValues)
    {
        FastWriteOmissionMatrixDto[] samples =
        [
            // All nulls & defaults
            new FastWriteOmissionMatrixDto(),
            // Mixed populated + nested child whose own InheritOptions members must NOT inherit parent's WhenWritingNull/Never!
            new FastWriteOmissionMatrixDto
            {
                StrAttr = "A & \"B\"",
                NullIntAttr = 0, // non-null int? == 0 MUST NEVER be omitted under WhenWritingDefault!
                DefZeroAttr = 0,
                NeverZeroAttr = 0,
                OmittedAttr = "must-omit",
                InheritStr = null,
                InheritInt = 0,
                InheritNullableInt = 0,
                ExplicitNeverStr = null,
                ExplicitNeverInt = 0,
                ReadIgnoredStr = null,
                WriteIgnoredStr = "must-omit",
                NullOmittedStr = null,
                NullOmittedInt = 0,
                DefaultOmittedInt = 0,
                DefaultOmittedStr = "",
                RequiredNullableStr = null,
                NullOmittedChild = new FastWriteOmissionChildDto
                {
                    Tag = "child-tag",
                    OptScore = null,
                    InheritedNullable = null,
                    InheritedCount = 0,
                    AlwaysNilWhenNull = null,
                },
                NeverOmittedChild = null,
                NullOmittedList = null,
                NeverOmittedArray = null,
                NullOmittedChildList =
                [
                    new FastWriteOmissionChildDto { Tag = null, OptScore = 5, InheritedNullable = "ok", InheritedCount = 0 },
                    null,
                ],
            },
            // Fully populated non-default values
            new FastWriteOmissionMatrixDto
            {
                StrAttr = "",
                NullIntAttr = 42,
                DefZeroAttr = 9,
                NeverZeroAttr = 9,
                InheritStr = "Ω & Co",
                InheritInt = 15,
                InheritNullableInt = null,
                ExplicitNeverStr = "present",
                ExplicitNeverInt = 3,
                ReadIgnoredStr = "written-even-when-read-ignored",
                NullOmittedStr = "present",
                NullOmittedInt = null,
                DefaultOmittedInt = 7,
                DefaultOmittedStr = null,
                RequiredNullableStr = "req",
                NullOmittedChild = null,
                NeverOmittedChild = new FastWriteOmissionChildDto(),
                NullOmittedList = ["x", "", null],
                NeverOmittedArray = [],
                NullOmittedChildList = null,
            },
        ];

        foreach (bool useMetadataContext in new[] { false, true })
        {
            var fastOpts = new XmlSerializerOptions
            {
                DefaultIgnoreCondition = defaultIgnore,
#pragma warning disable CS0618
                IgnoreNullValues = legacyIgnoreNullValues,
#pragma warning restore CS0618
                TypeInfoResolver = useMetadataContext ? FastWriteMetadataOnlyTestContext.Default : null,
            };
            fastOpts.MakeReadOnly();

            var generalOpts = new XmlSerializerOptions(fastOpts)
            {
                IgnoreReferenceCycles = true,
            };
            generalOpts.MakeReadOnly();

            foreach (FastWriteOmissionMatrixDto sample in samples)
            {
                ReflectionFastWrite.TryGetEligiblePlan(sample, typeof(FastWriteOmissionMatrixDto), fastOpts, rootInfo: null, out var plan).ShouldBeTrue();
                if (RuntimeFeature.IsDynamicCodeSupported)
                {
                    plan!.Attributes.ShouldAllMatch(a => a.WriteDirect.ShouldNotBeNull());
                }

                byte[] expectedBytes = XmlSerializer.SerializeToUtf8Bytes(sample, generalOpts);
                string expectedXml = Encoding.UTF8.GetString(expectedBytes);

                for (int iter = 0; iter < 4; iter++)
                {
                    XmlSerializer.SerializeToUtf8Bytes(sample, fastOpts).ShouldBe(expectedBytes);
                    XmlSerializer.Serialize(sample, fastOpts).ShouldBe(expectedXml);

                    var bw = new ArrayBufferWriter<byte>();
                    XmlSerializer.Serialize(bw, sample, fastOpts);
                    bw.WrittenSpan.ToArray().ShouldBe(expectedBytes);

                    using var ms = new MemoryStream();
                    XmlSerializer.Serialize(ms, sample, fastOpts);
                    ms.ToArray().ShouldBe(expectedBytes);

                    var cwSink = new ArrayBufferWriter<byte>();
                    using (CoreXmlWriter cw = fastOpts.CreateCandidateWriter(cwSink))
                    {
                        XmlSerializer.Serialize(cw, sample, fastOpts);
                    }
                    cwSink.WrittenSpan.ToArray().ShouldBe(expectedBytes);

                    using var pipeStream = new MemoryStream();
                    var pipeWriter = PipeWriter.Create(pipeStream, new StreamPipeWriterOptions(leaveOpen: true));
                    await XmlSerializer.SerializeAsync(pipeWriter, sample, fastOpts);
                    await pipeWriter.CompleteAsync();
                    pipeStream.ToArray().ShouldBe(expectedBytes);
                }

                if (RuntimeFeature.IsDynamicCodeSupported)
                {
                    plan!.CompiledBody.ShouldNotBeNull();
                }
            }
        }
    }

    [Test]
    public void MappedFields_AndDataContractEmitDefaultValue_CompileAndMatchGeneralSerializer()
    {
        var dtoDefaults = new FastWriteFieldsDto { Id = 0, InternalSeq = 42, Flags = 0 };
        var dtoFull = new FastWriteFieldsDto
        {
            Code = "F-100 & \"X\"",
            Version = 0,
            Flags = 7,
            Id = 55,
            InternalSeq = 9999999999L,
            OptionalNote = "field-note",
            Numbers = [1, 2, 3],
        };

        foreach (XmlIgnoreCondition cond in new[] { XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingDefault })
        {
            var fastOpts = new XmlSerializerOptions { DefaultIgnoreCondition = cond };
            fastOpts.MakeReadOnly();
            var generalOpts = new XmlSerializerOptions { DefaultIgnoreCondition = cond, IgnoreReferenceCycles = true };
            generalOpts.MakeReadOnly();

            foreach (FastWriteFieldsDto sample in new[] { dtoDefaults, dtoFull })
            {
                ReflectionFastWrite.TryGetEligiblePlan(sample, typeof(FastWriteFieldsDto), fastOpts, rootInfo: null, out var plan).ShouldBeTrue();
                byte[] expected = XmlSerializer.SerializeToUtf8Bytes(sample, generalOpts);
                for (int iter = 0; iter < 4; iter++)
                {
                    XmlSerializer.SerializeToUtf8Bytes(sample, fastOpts).ShouldBe(expected);

                    var cwSink = new ArrayBufferWriter<byte>();
                    using (CoreXmlWriter cw = fastOpts.CreateCandidateWriter(cwSink))
                        XmlSerializer.Serialize(cw, sample, fastOpts);
                    cwSink.WrittenSpan.ToArray().ShouldBe(expected);
                }
                if (RuntimeFeature.IsDynamicCodeSupported)
                    plan!.CompiledBody.ShouldNotBeNull();
            }
        }

        // DataContract [DataMember(EmitDefaultValue = false)] + private field
        XmlSerializerOptions dcFast = DataContractXmlTypeInfoResolver.CreateOptions();
        dcFast.MakeReadOnly();
        XmlSerializerOptions dcGeneral = DataContractXmlTypeInfoResolver.CreateOptions();
        dcGeneral.RespectNullableAnnotations = true;
        dcGeneral.MakeReadOnly();

        var dcZero = new FastWriteDataContractEmitDefaultDto();
        var dcPopulated = new FastWriteDataContractEmitDefaultDto
        {
            ZeroOmitted = 12,
            ZeroPreserved = 0,
            NullOmitted = "present",
            NullPreserved = null,
        };
        dcPopulated.SetPrivateTag("secret-dc-field");

        foreach (FastWriteDataContractEmitDefaultDto sample in new[] { dcZero, dcPopulated })
        {
            ReflectionFastWrite.TryGetEligiblePlan(sample, typeof(FastWriteDataContractEmitDefaultDto), dcFast, rootInfo: null, out var dcPlan).ShouldBeTrue();
            byte[] expected = XmlSerializer.SerializeToUtf8Bytes(sample, dcGeneral);
            for (int iter = 0; iter < 4; iter++)
            {
                XmlSerializer.SerializeToUtf8Bytes(sample, dcFast).ShouldBe(expected);
            }
            if (RuntimeFeature.IsDynamicCodeSupported)
                dcPlan!.CompiledBody.ShouldNotBeNull();
        }
    }

    [Test]
    public void AttributedAndNestedXmlText_BindsDirectTextWritersAndCompilesParentDynamicMethod()
    {
        var fastOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        fastOpts.MakeReadOnly();
        var metaOpts = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
            TypeInfoResolver = FastWriteMetadataOnlyTestContext.Default,
        };
        metaOpts.MakeReadOnly();
        var generalOpts = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
            IgnoreReferenceCycles = true,
        };
        generalOpts.MakeReadOnly();

        var envelope = new FastWriteTextParentEnvelope
        {
            Primary = new FastWriteAttributedTextChild { Lang = "en-US", Priority = 0, Weight = 0, Body = "Hello & <World>" },
            Secondary = new FastWriteNullableIntTextChild { Id = "s-1", Score = null },
            Notes =
            [
                new FastWriteAttributedTextChild { Lang = null, Priority = 2, Weight = 5, Body = "" },
                null,
                new FastWriteAttributedTextChild { Lang = "fr", Priority = null, Weight = 0, Body = "Ω" },
            ],
            Scores =
            [
                new FastWriteNullableIntTextChild { Id = null, Score = 0 },
                new FastWriteNullableIntTextChild { Id = "empty", Score = null },
            ],
        };

        byte[] expectedEnv = XmlSerializer.SerializeToUtf8Bytes(envelope, generalOpts);
        foreach (XmlSerializerOptions activeOpts in new[] { fastOpts, metaOpts })
        {
            ReflectionFastWrite.TryGetEligiblePlan(envelope, typeof(FastWriteTextParentEnvelope), activeOpts, rootInfo: null, out var envPlan).ShouldBeTrue();
            for (int iter = 0; iter < 4; iter++)
            {
                XmlSerializer.SerializeToUtf8Bytes(envelope, activeOpts).ShouldBe(expectedEnv);
                XmlSerializer.SerializeToUtf8Bytes(envelope.Primary!, activeOpts).ShouldBe(                    XmlSerializer.SerializeToUtf8Bytes(envelope.Primary!, generalOpts));
                XmlSerializer.SerializeToUtf8Bytes(envelope.Secondary!, activeOpts).ShouldBe(                    XmlSerializer.SerializeToUtf8Bytes(envelope.Secondary!, generalOpts));
            }
            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                envPlan!.CompiledBody.ShouldNotBeNull();
                ReflectionFastWrite.TryGetEligiblePlan(envelope.Primary, typeof(FastWriteAttributedTextChild), activeOpts, rootInfo: null, out var childPlan).ShouldBeTrue();
                (childPlan!.TextProp?.WriteTextDirect).ShouldNotBeNull();
                childPlan.Attributes.ShouldAllMatch(a => a.WriteDirect.ShouldNotBeNull());
            }
        }

        // [XmlText] with [XmlRequired] on Nullable<int>: non-null writes fast, null throws XmlProcessingException matching general path!
        var reqPresent = new FastWriteRequiredNullableTextDto { Id = 7, RequiredScore = 0 };
        var reqMissing = new FastWriteRequiredNullableTextDto { Id = 7, RequiredScore = null };
        var defFast = new XmlSerializerOptions();
        defFast.MakeReadOnly();
        var defGen = new XmlSerializerOptions { IgnoreReferenceCycles = true };
        defGen.MakeReadOnly();
        ReflectionFastWrite.TryGetEligiblePlan(reqPresent, typeof(FastWriteRequiredNullableTextDto), defFast, rootInfo: null, out _).ShouldBeTrue();
        for (int iter = 0; iter < 4; iter++)
        {
            XmlSerializer.SerializeToUtf8Bytes(reqPresent, defFast).ShouldBe(                XmlSerializer.SerializeToUtf8Bytes(reqPresent, defGen));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.SerializeToUtf8Bytes(reqMissing, defFast));
        }
    }
}
