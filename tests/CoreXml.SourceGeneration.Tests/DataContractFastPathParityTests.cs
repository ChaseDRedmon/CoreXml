using System.Buffers;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using BclDataContractSerializer = System.Runtime.Serialization.DataContractSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class DataContractFastPathParityTests
{
    private const string SystemDcNs = "http://schemas.datacontract.org/2004/07/System";

    private static string SerializeWithBcl<T>(T value)
    {
        var dcs = new BclDataContractSerializer(typeof(T));
        using var ms = new MemoryStream();
        dcs.WriteObject(ms, value);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static T DeserializeWithBcl<T>(string xml)
    {
        var dcs = new BclDataContractSerializer(typeof(T));
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        return (T)dcs.ReadObject(ms)!;
    }

    private static (CSharpCompilation Output, string GeneratedSource) RunGenerator(string source)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest));
        var references = new List<MetadataReference>(CoreXml.TestSupport.RoslynTestReferences.Full);
        var seen = new HashSet<string>(references.Select(static r => r.Display!).Where(static d => d is not null), StringComparer.OrdinalIgnoreCase);

        void AddAsm(System.Reflection.Assembly asm)
        {
            if (!string.IsNullOrEmpty(asm.Location) && seen.Add(Path.GetFullPath(asm.Location)))
                references.Add(CoreXml.TestSupport.RoslynTestReferences.GetCachedFileReference(asm.Location));
        }

        AddAsm(typeof(DataContractAttribute).Assembly);
        AddAsm(typeof(ImmutableArray<>).Assembly);

        var compilation = CSharpCompilation.Create(
            "DcParityGenTest",
            [tree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new CoreXml.SourceGeneration.XmlSerializerGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation outCompilation, out System.Collections.Immutable.ImmutableArray<Diagnostic> genDiags);
        genDiags.Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();

        var sb = new StringBuilder();
        foreach (SyntaxTree st in outCompilation.SyntaxTrees.Skip(1))
            sb.AppendLine(st.ToString());
        return ((CSharpCompilation)outCompilation, sb.ToString());
    }

    #region 1. DataContract Enums in SourceGen

    [Test]
    public void DataContractSourceGen_Enums_GeneratedCodeIsReflectionFree()
    {
        const string src = """
            #nullable enable
            using System;
            using System.Runtime.Serialization;
            using CoreXml.Serialization;

            [DataContract(Namespace = "urn:dc:enum:gen")]
            [Flags]
            public enum GenDcFlags : ulong
            {
                [EnumMember] A = 1UL,
                [EnumMember] B = 2UL,
                [EnumMember(Value = "a-and-b")] AB = 3UL,
                [EnumMember] High = 1UL << 63,
            }

            [DataContract(Namespace = "urn:dc:enum:gen")]
            public sealed class GenDcEnumHolder
            {
                [DataMember] public GenDcFlags Flags { get; set; }
            }

            [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
            [XmlSerializable(typeof(GenDcEnumHolder))]
            public partial class GenDcEnumCtx : XmlSerializerContext;
            """;

        (_, string generated) = RunGenerator(src);
        generated.ShouldContain("public override bool TrySerialize(",Shouldly.Case.Sensitive);
        generated.ShouldContain("public override bool TryDeserialize(",Shouldly.Case.Sensitive);
        generated.ShouldContain("__xmlDcWriteEnum_",Shouldly.Case.Sensitive);
        generated.ShouldContain("__xmlDcTryParseEnum_",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("DataContractFastEnum",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("Enum.Parse",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("Enum.TryParse",Shouldly.Case.Sensitive);
    }

    [Test]
    public async Task DataContractSourceGen_Enums_FullParityAndFlagsGreedySemantics()
    {
        var ctx = DcParityContext.Default;
        XmlSerializerOptions reflOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        reflOpts.MakeReadOnly();

        var sample = new DcParityEnumModel
        {
            Plain = DcParityPlainColor.Blue,
            Selective = DcParitySelectiveEnum.Escaped,
            UnicodeSelective = DcParitySelectiveEnum.Unicode,
            FlagsGreedy = DcParityFlagsNoZero.Read | DcParityFlagsNoZero.Write | DcParityFlagsNoZero.Execute, // -> "ReadWrite Execute"
            FlagsExactComposite = DcParityFlagsNoZero.ReadWrite, // -> "ReadWrite"
            FlagsZeroNoMember = default, // -> self-closing <FlagsZeroNoMember />
            FlagsZeroWithMember = DcParityFlagsWithZero.None, // -> <FlagsZeroWithMember>None</FlagsZeroWithMember>
            UlongFlags = DcParityUlongFlags.Low | DcParityUlongFlags.HighBit,
            UlongAll = DcParityUlongFlags.AllMax,
            SignedNeg = DcParitySignedByteEnum.MinNeg,
            NullableEnumSet = DcParityPlainColor.Green,
            NullableEnumNull = null,
            OmitDefaultZero = DcParityPlainColor.Red, // omitted
            OmitDefaultNonZero = DcParityPlainColor.Green, // emitted
            OmitNullableDefaultZero = DcParityPlainColor.Red, // non-null => emitted!
            OmitNullableNull = null, // omitted
            EnumArray = [DcParityPlainColor.Red, DcParityPlainColor.Blue],
            FlagsList = [default, DcParityFlagsNoZero.Read | DcParityFlagsNoZero.Execute, DcParityFlagsNoZero.ReadWrite],
            SelectiveSet = [DcParitySelectiveEnum.Alpha, DcParitySelectiveEnum.Beta, DcParitySelectiveEnum.Unicode],
            UlongImm = [DcParityUlongFlags.Low, DcParityUlongFlags.HighBit],
            NullableEnumList = [DcParityPlainColor.Blue, null, DcParityPlainColor.Red],
        };

        // Fast-path write engagement
        ctx.TrySerialize(typeof(DcParityEnumModel), sample, out byte[]? fastBytes).ShouldBeTrue();
        string xml = Encoding.UTF8.GetString(fastBytes!);
        XmlSerializer.Serialize(sample, ctx).ShouldBe(xml);

        // Verify exact DataContract [Flags] wire format
        xml.ShouldContain("<FlagsGreedy>ReadWrite Execute</FlagsGreedy>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<FlagsExactComposite>ReadWrite</FlagsExactComposite>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<FlagsZeroNoMember />",Shouldly.Case.Sensitive);
        xml.ShouldContain("<FlagsZeroWithMember>None</FlagsZeroWithMember>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<Selective>a&amp;b&lt;c&gt;\"'</Selective>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<UnicodeSelective>café</UnicodeSelective>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<UlongFlags>Low HighBit</UlongFlags>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<UlongAll>AllMax</UlongAll>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<SignedNeg>MinNeg</SignedNeg>",Shouldly.Case.Sensitive);
        xml.ShouldNotContain("<OmitDefaultZero",Shouldly.Case.Sensitive);
        xml.ShouldContain("<OmitDefaultNonZero>Green</OmitDefaultNonZero>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<OmitNullableDefaultZero>Red</OmitNullableDefaultZero>",Shouldly.Case.Sensitive);
        xml.ShouldNotContain("<OmitNullableNull",Shouldly.Case.Sensitive);

        // Exact wire parity with Reflection DataContract mode
        string reflXml = XmlSerializer.Serialize(sample, reflOpts);
        xml.ShouldBe(reflXml);

        // Fast-path read engagement
        ctx.TryDeserialize(typeof(DcParityEnumModel), fastBytes!, out object? rtObj).ShouldBeTrue();
        AssertEnumModelEqual(sample, rtObj.ShouldBeOfType<DcParityEnumModel>());

        // PipeWriter fast-path engagement
        var pipe = new Pipe();
        ctx.TrySerializeAsync(typeof(DcParityEnumModel), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask).ShouldBeTrue();
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        DcParityEnumModel? pipeRt = await XmlSerializer.DeserializeAsync<DcParityEnumModel>(pipe.Reader, ctx);
        await pipe.Reader.CompleteAsync();
        AssertEnumModelEqual(sample, pipeRt!);

        // BCL DataContractSerializer interoperability on BCL-compatible model
        var bclSample = new DcParityBclEnumModel
        {
            Selective = DcParitySelectiveEnum.Beta,
            FlagsGreedy = DcParityFlagsNoZero.Read | DcParityFlagsNoZero.Write | DcParityFlagsNoZero.Execute,
            FlagsZeroNoMember = default,
            UlongFlags = DcParityUlongFlags.Low | DcParityUlongFlags.HighBit,
            SignedNeg = DcParitySignedByteEnum.NegOne,
        };
        string bclXml = SerializeWithBcl(bclSample);
        ctx.TryDeserialize(typeof(DcParityBclEnumModel), Encoding.UTF8.GetBytes(bclXml), out object? fromBclObj).ShouldBeTrue();
        var fromBcl = fromBclObj.ShouldBeOfType<DcParityBclEnumModel>();
        fromBcl.Selective.ShouldBe(bclSample.Selective);
        fromBcl.FlagsGreedy.ShouldBe(bclSample.FlagsGreedy);
        fromBcl.FlagsZeroNoMember.ShouldBe(bclSample.FlagsZeroNoMember);
        fromBcl.UlongFlags.ShouldBe(bclSample.UlongFlags);
        fromBcl.SignedNeg.ShouldBe(bclSample.SignedNeg);

        ctx.TrySerialize(typeof(DcParityBclEnumModel), bclSample, out byte[]? sgBclBytes).ShouldBeTrue();
        DcParityBclEnumModel bclFromSg = DeserializeWithBcl<DcParityBclEnumModel>(Encoding.UTF8.GetString(sgBclBytes!));
        bclFromSg.Selective.ShouldBe(bclSample.Selective);
        bclFromSg.FlagsGreedy.ShouldBe(bclSample.FlagsGreedy);
        bclFromSg.FlagsZeroNoMember.ShouldBe(bclSample.FlagsZeroNoMember);
        bclFromSg.UlongFlags.ShouldBe(bclSample.UlongFlags);
        bclFromSg.SignedNeg.ShouldBe(bclSample.SignedNeg);
    }

    [Test]
    public void DataContractSourceGen_Enums_InvalidValuesWhitespaceAndCustomConverter()
    {
        var ctx = DcParityContext.Default;

        // Invalid enum write throws XmlProcessingException (NOT InvalidOperationException)
        var badPlain = new DcParityBclEnumModel { Selective = DcParitySelectiveEnum.Excluded };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TrySerialize(typeof(DcParityBclEnumModel), badPlain, out _));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(badPlain, ctx));

        var badUnmapped = new DcParityBclEnumModel { Selective = (DcParitySelectiveEnum)999 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TrySerialize(typeof(DcParityBclEnumModel), badUnmapped, out _));

        var badFlags = new DcParityBclEnumModel { FlagsGreedy = (DcParityFlagsNoZero)0x80 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TrySerialize(typeof(DcParityBclEnumModel), badFlags, out _));

        // Read whitespace trimming + empty->0 iff [Flags]
        byte[] wsXml = Encoding.UTF8.GetBytes(
            "<DcParityBclEnumModel xmlns=\"urn:dc:parity\">" +
            "<Selective>  beta-v2\t\n</Selective>" +
            "<FlagsGreedy>\t Read \n  Execute  </FlagsGreedy>" +
            "<FlagsZeroNoMember>   </FlagsZeroNoMember>" +
            "<UlongFlags>  HighBit  </UlongFlags>" +
            "<SignedNeg> MinNeg </SignedNeg>" +
            "</DcParityBclEnumModel>");
        ctx.TryDeserialize(typeof(DcParityBclEnumModel), wsXml, out object? wsObj).ShouldBeTrue();
        var wsParsed = wsObj.ShouldBeOfType<DcParityBclEnumModel>();
        wsParsed.Selective.ShouldBe(DcParitySelectiveEnum.Beta);
        wsParsed.FlagsGreedy.ShouldBe(DcParityFlagsNoZero.Read | DcParityFlagsNoZero.Execute);
        wsParsed.FlagsZeroNoMember.ShouldBe((DcParityFlagsNoZero)0);
        wsParsed.UlongFlags.ShouldBe(DcParityUlongFlags.HighBit);
        wsParsed.SignedNeg.ShouldBe(DcParitySignedByteEnum.MinNeg);

        // Empty non-flags enum declines fast read & throws XmlProcessingException
        byte[] emptyNonFlags = Encoding.UTF8.GetBytes(
            "<DcParityBclEnumModel xmlns=\"urn:dc:parity\"><Selective>   </Selective></DcParityBclEnumModel>");
        ctx.TryDeserialize(typeof(DcParityBclEnumModel), emptyNonFlags, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclEnumModel>(emptyNonFlags, ctx));

        // Unknown flags token declines fast read & throws XmlProcessingException
        byte[] badFlagToken = Encoding.UTF8.GetBytes(
            "<DcParityBclEnumModel xmlns=\"urn:dc:parity\"><FlagsGreedy>Read Bogus</FlagsGreedy></DcParityBclEnumModel>");
        ctx.TryDeserialize(typeof(DcParityBclEnumModel), badFlagToken, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclEnumModel>(badFlagToken, ctx));

        // Custom DataContractEnumConverter<E> on custom options declines fast path and applies custom mapping
        var customOpts = new XmlSerializerOptions();
        foreach (XmlConverter existing in DcParityContext.Default.Options.Converters)
        {
            if (existing is DataContractEnumConverter<DcParitySelectiveEnum>)
                continue;
            customOpts.Converters.Add(existing);
        }
        customOpts.Converters.Add(new DataContractEnumConverter<DcParitySelectiveEnum>(
            [
                new KeyValuePair<DcParitySelectiveEnum, string>(DcParitySelectiveEnum.Alpha, "CUSTOM-ALPHA"),
                new KeyValuePair<DcParitySelectiveEnum, string>(DcParitySelectiveEnum.Beta, "CUSTOM-BETA"),
            ],
            isFlags: false));
        var customCtx = new DcParityContext(customOpts);
        var customVal = new DcParityBclEnumModel { Selective = DcParitySelectiveEnum.Alpha };
        customCtx.TrySerialize(typeof(DcParityBclEnumModel), customVal, out _).ShouldBeFalse();
        string customXml = XmlSerializer.Serialize(customVal, customCtx);
        customXml.ShouldContain("<Selective>CUSTOM-ALPHA</Selective>",Shouldly.Case.Sensitive);
        customCtx.TryDeserialize(typeof(DcParityBclEnumModel), Encoding.UTF8.GetBytes(customXml), out _).ShouldBeFalse();
        XmlSerializer.Deserialize<DcParityBclEnumModel>(customXml, customCtx)!.Selective.ShouldBe(DcParitySelectiveEnum.Alpha);
    }

    #endregion

    #region 2. DataContract DateTimeOffset (SourceGen + Reflection)

    [Test]
    public async Task DataContract_DateTimeOffset_SourceGenAndReflection_FullParity()
    {
        var sgCtx = DcParityContext.Default;
        XmlSerializerOptions reflOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        reflOpts.MakeReadOnly();

        var sample = new DcParityDtoModel
        {
            NegativeMax = new DateTimeOffset(2026, 1, 15, 2, 30, 45, TimeSpan.FromMinutes(-840)),
            ZeroUtc = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero),
            PositiveFractional = new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.FromMinutes(330)).AddTicks(1234567),
            PositiveMax = new DateTimeOffset(2026, 7, 4, 18, 0, 0, TimeSpan.FromMinutes(840)),
            OptionalSet = new DateTimeOffset(2026, 3, 20, 9, 15, 0, TimeSpan.FromHours(-5)),
            OptionalNull = null,
            OmitDefaultZero = default,
            OmitDefaultNonZero = new DateTimeOffset(2026, 5, 5, 5, 5, 5, TimeSpan.FromHours(1)),
            ArrayStamps =
            [
                new DateTimeOffset(2026, 2, 2, 10, 0, 0, TimeSpan.FromHours(-4)),
                new DateTimeOffset(2026, 2, 3, 10, 0, 0, TimeSpan.FromHours(9)),
            ],
            ListStamps =
            [
                new DateTimeOffset(2026, 8, 8, 8, 8, 8, TimeSpan.Zero),
            ],
            NullableListStamps =
            [
                new DateTimeOffset(2026, 9, 9, 9, 9, 9, TimeSpan.FromMinutes(-180)),
                null,
            ],
            SetStamps =
            [
                new DateTimeOffset(2026, 10, 10, 10, 10, 10, TimeSpan.FromHours(2)),
            ],
            ImmStamps =
            [
                new DateTimeOffset(2026, 11, 11, 11, 11, 11, TimeSpan.FromHours(-7)),
            ],
        };

        // SourceGen fast write + read
        sgCtx.TrySerialize(typeof(DcParityDtoModel), sample, out byte[]? sgBytes).ShouldBeTrue();
        string sgXml = Encoding.UTF8.GetString(sgBytes!);
        sgXml.ShouldNotContain("<OmitDefaultZero",Shouldly.Case.Sensitive);
        sgXml.ShouldContain("<DateTime xmlns=\"http://schemas.datacontract.org/2004/07/System\">",Shouldly.Case.Sensitive);
        sgXml.ShouldContain("<OffsetMinutes xmlns=\"http://schemas.datacontract.org/2004/07/System\">-840</OffsetMinutes>",Shouldly.Case.Sensitive);
        sgXml.ShouldContain("<OffsetMinutes xmlns=\"http://schemas.datacontract.org/2004/07/System\">840</OffsetMinutes>",Shouldly.Case.Sensitive);
        sgCtx.TryDeserialize(typeof(DcParityDtoModel), sgBytes!, out object? sgRtObj).ShouldBeTrue();
        AssertDtoModelEqual(sample, sgRtObj.ShouldBeOfType<DcParityDtoModel>());

        // SourceGen PipeWriter fast path
        var sgPipe = new Pipe();
        sgCtx.TrySerializeAsync(typeof(DcParityDtoModel), sample, sgPipe.Writer, CancellationToken.None, out Task? sgPipeTask).ShouldBeTrue();
        await sgPipeTask!;
        await sgPipe.Writer.CompleteAsync();
        DcParityDtoModel? sgPipeRt = await XmlSerializer.DeserializeAsync<DcParityDtoModel>(sgPipe.Reader, sgCtx);
        await sgPipe.Reader.CompleteAsync();
        AssertDtoModelEqual(sample, sgPipeRt!);

        // Reflection fast write + read (loop 5x to cover BOTH interpreted AND compiled paths!)
        ReflectionFastWrite.TryGetEligiblePlan(sample, typeof(DcParityDtoModel), reflOpts, rootInfo: null, out _).ShouldBeTrue();
        for (int i = 0; i < 5; i++)
        {
            byte[] reflBytes = XmlSerializer.SerializeToUtf8Bytes(sample, reflOpts);
            Encoding.UTF8.GetString(reflBytes).ShouldBe(sgXml);
            ReflectionFastRead.TryDeserializeSpan(reflBytes.AsSpan(), typeof(DcParityDtoModel), reflOpts, rootInfo: null, out object? reflRtObj).ShouldBeTrue();
            AssertDtoModelEqual(sample, reflRtObj.ShouldBeOfType<DcParityDtoModel>());
        }

        // Reflection CoreXmlWriter + CoreXmlReader path
        using (var cwMs = new MemoryStream())
        {
            using (CoreXmlWriter cw = reflOpts.CreateCandidateWriter(cwMs))
                XmlSerializer.Serialize(cw, sample, reflOpts);
            string cwXml = Encoding.UTF8.GetString(cwMs.ToArray());
            cwXml.ShouldBe(sgXml);
            using CoreXmlReader cr = reflOpts.CreateReader(new StringReader(cwXml));
            DcParityDtoModel? crRt = XmlSerializer.Deserialize<DcParityDtoModel>(cr, reflOpts);
            AssertDtoModelEqual(sample, crRt!);
        }

        // Reflection PipeWriter streaming path
        var reflPipe = new Pipe();
        await XmlSerializer.SerializeAsync(reflPipe.Writer, sample, reflOpts);
        await reflPipe.Writer.CompleteAsync();
        DcParityDtoModel? reflPipeRt = await XmlSerializer.DeserializeAsync<DcParityDtoModel>(reflPipe.Reader, reflOpts);
        await reflPipe.Reader.CompleteAsync();
        AssertDtoModelEqual(sample, reflPipeRt!);

        // System namespace parent omits redundant xmlns on <DateTime> / <OffsetMinutes>
        var sysModel = new DcParitySystemNsDto { Stamp = sample.PositiveFractional };
        sgCtx.TrySerialize(typeof(DcParitySystemNsDto), sysModel, out byte[]? sysSgBytes).ShouldBeTrue();
        string sysSgXml = Encoding.UTF8.GetString(sysSgBytes!);
        sysSgXml.ShouldContain("<DateTime>",Shouldly.Case.Sensitive);
        sysSgXml.ShouldNotContain("<DateTime xmlns=",Shouldly.Case.Sensitive);
        sysSgXml.ShouldContain("<OffsetMinutes>330</OffsetMinutes>",Shouldly.Case.Sensitive);
        sysSgXml.ShouldNotContain("<OffsetMinutes xmlns=",Shouldly.Case.Sensitive);
        sgCtx.TryDeserialize(typeof(DcParitySystemNsDto), sysSgBytes!, out object? sysSgRt).ShouldBeTrue();
        sysSgRt.ShouldBeOfType<DcParitySystemNsDto>().Stamp.ShouldBe(sysModel.Stamp);

        ReflectionFastWrite.TryGetEligiblePlan(sysModel, typeof(DcParitySystemNsDto), reflOpts, rootInfo: null, out _).ShouldBeTrue();
        for (int i = 0; i < 4; i++)
        {
            byte[] sysReflBytes = XmlSerializer.SerializeToUtf8Bytes(sysModel, reflOpts);
            Encoding.UTF8.GetString(sysReflBytes).ShouldBe(sysSgXml);
            ReflectionFastRead.TryDeserializeSpan(sysReflBytes.AsSpan(), typeof(DcParitySystemNsDto), reflOpts, rootInfo: null, out object? sysReflRt).ShouldBeTrue();
            sysReflRt.ShouldBeOfType<DcParitySystemNsDto>().Stamp.ShouldBe(sysModel.Stamp);
        }

        // Indented wire parity (SourceGen fast path == Reflection fast path == CoreXmlWriter)
        XmlSerializerOptions sgIndentedOpts = new() { WriteIndented = true };
        sgIndentedOpts.Converters.Add(DataContractDateTimeOffsetConverter.Instance);
        sgIndentedOpts.Converters.Add(DataContractNullableDateTimeOffsetConverter.Instance);
        var sgIndentedCtx = new DcParityContext(sgIndentedOpts);
        XmlSerializerOptions reflIndentedOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        reflIndentedOpts.WriteIndented = true;
        reflIndentedOpts.MakeReadOnly();

        sgIndentedCtx.TrySerialize(typeof(DcParitySystemNsDto), sysModel, out byte[]? sgIndSysBytes).ShouldBeTrue();
        string sgIndSysXml = Encoding.UTF8.GetString(sgIndSysBytes!);
        string reflIndSysXml = XmlSerializer.Serialize(sysModel, reflIndentedOpts);
        sgIndSysXml.ShouldBe(reflIndSysXml);

        sgIndentedCtx.TrySerialize(typeof(DcParityDtoModel), sample, out byte[]? sgIndFullBytes).ShouldBeTrue();
        string sgIndFullXml = Encoding.UTF8.GetString(sgIndFullBytes!);
        for (int i = 0; i < 4; i++)
            XmlSerializer.Serialize(sample, reflIndentedOpts).ShouldBe(sgIndFullXml);
        using (var cwMs = new MemoryStream())
        {
            using (CoreXmlWriter cw = reflIndentedOpts.CreateCandidateWriter(cwMs))
                XmlSerializer.Serialize(cw, sample, reflIndentedOpts);
            sgIndFullXml.ShouldBe(Encoding.UTF8.GetString(cwMs.ToArray()));
        }

        // BCL DataContractSerializer interoperability (including BCL prefixed d2p1:DateTime)
        var bclDto = new DcParityBclDtoModel { Stamp = sample.PositiveFractional };
        string bclXml = SerializeWithBcl(bclDto);
        sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), Encoding.UTF8.GetBytes(bclXml), out object? fromBclSg).ShouldBeTrue();
        fromBclSg.ShouldBeOfType<DcParityBclDtoModel>().Stamp.ShouldBe(bclDto.Stamp);
        ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(bclXml), typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out object? fromBclRefl).ShouldBeTrue();
        fromBclRefl.ShouldBeOfType<DcParityBclDtoModel>().Stamp.ShouldBe(bclDto.Stamp);

        sgCtx.TrySerialize(typeof(DcParityBclDtoModel), bclDto, out byte[]? sgBclBytes).ShouldBeTrue();
        DeserializeWithBcl<DcParityBclDtoModel>(Encoding.UTF8.GetString(sgBclBytes!)).Stamp.ShouldBe(bclDto.Stamp);
    }

    [Test]
    public void DataContract_DateTimeOffset_ReflectionRootsAndEdgeCases()
    {
        var sgCtx = DcParityContext.Default;
        XmlSerializerOptions reflOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        reflOpts.MakeReadOnly();

        // 1. Reflection root DateTimeOffset, DateTimeOffset?, DateTimeOffset[], List<DateTimeOffset>, List<DateTimeOffset?>
        var dto = new DateTimeOffset(2026, 4, 15, 14, 22, 33, TimeSpan.FromMinutes(-240));
        for (int i = 0; i < 4; i++)
        {
            byte[] rootBytes = XmlSerializer.SerializeToUtf8Bytes(dto, reflOpts);
            string rootXml = Encoding.UTF8.GetString(rootBytes);
            rootXml.ShouldContain("<DateTime>",Shouldly.Case.Sensitive);
            rootXml.ShouldNotContain("<DateTime xmlns=",Shouldly.Case.Sensitive);
            rootXml.ShouldContain("<OffsetMinutes>-240</OffsetMinutes>",Shouldly.Case.Sensitive);
            ReflectionFastRead.TryDeserializeSpan(rootBytes.AsSpan(), typeof(DateTimeOffset), reflOpts, rootInfo: null, out object? rootRt).ShouldBeTrue();
            rootRt.ShouldBeOfType<DateTimeOffset>().ShouldBe(dto);

            DateTimeOffset? nullableVal = dto;
            byte[] nBytes = XmlSerializer.SerializeToUtf8Bytes(nullableVal, reflOpts);
            ReflectionFastRead.TryDeserializeSpan(nBytes.AsSpan(), typeof(DateTimeOffset?), reflOpts, rootInfo: null, out object? nRt).ShouldBeTrue();
            nRt.ShouldBeOfType<DateTimeOffset>().ShouldBe(dto);

            DateTimeOffset? nullableNull = null;
            byte[] nullBytes = XmlSerializer.SerializeToUtf8Bytes(nullableNull, reflOpts);
            ReflectionFastRead.TryDeserializeSpan(nullBytes.AsSpan(), typeof(DateTimeOffset?), reflOpts, rootInfo: null, out object? nullRt).ShouldBeTrue();
            nullRt.ShouldBeNull();

            DateTimeOffset[] arr = [dto, new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.FromHours(3))];
            byte[] arrBytes = XmlSerializer.SerializeToUtf8Bytes(arr, reflOpts);
            ReflectionFastRead.TryDeserializeSpan(arrBytes.AsSpan(), typeof(DateTimeOffset[]), reflOpts, rootInfo: null, out object? arrRt).ShouldBeTrue();
            arrRt.ShouldBeOfType<DateTimeOffset[]>().ShouldBe(arr);

            List<DateTimeOffset?> nList = [dto, null];
            byte[] nListBytes = XmlSerializer.SerializeToUtf8Bytes(nList, reflOpts);
            ReflectionFastRead.TryDeserializeSpan(nListBytes.AsSpan(), typeof(List<DateTimeOffset?>), reflOpts, rootInfo: null, out object? nListRt).ShouldBeTrue();
            nListRt.ShouldBeOfType<List<DateTimeOffset?>>().ShouldBe(nList);
        }

        // 2. Reversed order (<OffsetMinutes> before <DateTime>) + unknown skipped elements
        byte[] reversedAndUnknown = Encoding.UTF8.GetBytes(
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\">" +
            "<Stamp>" +
            "<UnknownBefore xmlns=\"urn:other\"><Nested>x</Nested></UnknownBefore>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\">-300</OffsetMinutes>" +
            "<Extra xmlns=\"" + SystemDcNs + "\">ignored</Extra>" +
            "<DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime>" +
            "</Stamp>" +
            "</DcParityBclDtoModel>");
        var expectedReversed = new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.FromHours(-5));
        sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), reversedAndUnknown, out object? sgRev).ShouldBeTrue();
        sgRev.ShouldBeOfType<DcParityBclDtoModel>().Stamp.ShouldBe(expectedReversed);
        ReflectionFastRead.TryDeserializeSpan(reversedAndUnknown, typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out object? reflRev).ShouldBeTrue();
        reflRev.ShouldBeOfType<DcParityBclDtoModel>().Stamp.ShouldBe(expectedReversed);

        // 3. <DateTime> with numeric +02:00 offset declines fast read and succeeds via general converter
        byte[] numericOffsetDt = Encoding.UTF8.GetBytes(
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp>" +
            "<DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T17:30:00+02:00</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\">-300</OffsetMinutes>" +
            "</Stamp></DcParityBclDtoModel>");
        sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), numericOffsetDt, out _).ShouldBeFalse();
        XmlSerializer.Deserialize<DcParityBclDtoModel>(numericOffsetDt, sgCtx)!.Stamp.ShouldBe(expectedReversed);
        ReflectionFastRead.TryDeserializeSpan(numericOffsetDt, typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out _).ShouldBeFalse();
        XmlSerializer.Deserialize<DcParityBclDtoModel>(numericOffsetDt, reflOpts)!.Stamp.ShouldBe(expectedReversed);

        // 4. Invalid/malformed inputs decline fast read and throw XmlProcessingException
        string[] invalidInputs =
        [
            // Self-closing
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp /></DcParityBclDtoModel>",
            // Missing OffsetMinutes
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp><DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime></Stamp></DcParityBclDtoModel>",
            // Missing DateTime
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp><OffsetMinutes xmlns=\"" + SystemDcNs + "\">0</OffsetMinutes></Stamp></DcParityBclDtoModel>",
            // Duplicate DateTime
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp><DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime><DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime><OffsetMinutes xmlns=\"" + SystemDcNs + "\">0</OffsetMinutes></Stamp></DcParityBclDtoModel>",
            // Duplicate OffsetMinutes
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp><DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime><OffsetMinutes xmlns=\"" + SystemDcNs + "\">0</OffsetMinutes><OffsetMinutes xmlns=\"" + SystemDcNs + "\">0</OffsetMinutes></Stamp></DcParityBclDtoModel>",
            // OffsetMinutes < -840
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp><DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime><OffsetMinutes xmlns=\"" + SystemDcNs + "\">-841</OffsetMinutes></Stamp></DcParityBclDtoModel>",
            // OffsetMinutes > 840
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp><DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime><OffsetMinutes xmlns=\"" + SystemDcNs + "\">841</OffsetMinutes></Stamp></DcParityBclDtoModel>",
            // localTicks underflow (DateTime.MinValue + -60m)
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp><DateTime xmlns=\"" + SystemDcNs + "\">0001-01-01T00:30:00Z</DateTime><OffsetMinutes xmlns=\"" + SystemDcNs + "\">-60</OffsetMinutes></Stamp></DcParityBclDtoModel>",
            // localTicks overflow (DateTime.MaxValue + +60m)
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp><DateTime xmlns=\"" + SystemDcNs + "\">9999-12-31T23:30:00Z</DateTime><OffsetMinutes xmlns=\"" + SystemDcNs + "\">60</OffsetMinutes></Stamp></DcParityBclDtoModel>",
        ];

        foreach (string bad in invalidInputs)
        {
            byte[] badBytes = Encoding.UTF8.GetBytes(bad);
            sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), badBytes, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclDtoModel>(badBytes, sgCtx));
            ReflectionFastRead.TryDeserializeSpan(badBytes, typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclDtoModel>(badBytes, reflOpts));
        }

        // 5. Unknown element inside DateTimeOffset bounded by MaxDepth (exceeding depth 64 declines & throws)
        var deepSb = new StringBuilder("<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp>");
        for (int d = 0; d < 64; d++) deepSb.Append("<u").Append(d).Append('>');
        for (int d = 63; d >= 0; d--) deepSb.Append("</u").Append(d).Append('>');
        deepSb.Append("<DateTime xmlns=\"").Append(SystemDcNs).Append("\">2026-06-15T15:30:00Z</DateTime>")
              .Append("<OffsetMinutes xmlns=\"").Append(SystemDcNs).Append("\">0</OffsetMinutes></Stamp></DcParityBclDtoModel>");
        byte[] deepBytes = Encoding.UTF8.GetBytes(deepSb.ToString());
        sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), deepBytes, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclDtoModel>(deepBytes, sgCtx));
        ReflectionFastRead.TryDeserializeSpan(deepBytes, typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclDtoModel>(deepBytes, reflOpts));

        // 6. Reflection MaxDepth = 2 declines fast path for object containing DateTimeOffset (requires depth 3); MaxDepth = 3 engages
        XmlSerializerOptions depth2Opts = DataContractXmlTypeInfoResolver.CreateOptions();
        depth2Opts.MaxDepth = 2;
        depth2Opts.MakeReadOnly();
        var model = new DcParityBclDtoModel { Stamp = dto };
        ReflectionFastWrite.TryGetEligiblePlan(model, typeof(DcParityBclDtoModel), depth2Opts, rootInfo: null, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(model, depth2Opts));

        XmlSerializerOptions depth3Opts = DataContractXmlTypeInfoResolver.CreateOptions();
        depth3Opts.MaxDepth = 3;
        depth3Opts.MakeReadOnly();
        ReflectionFastWrite.TryGetEligiblePlan(model, typeof(DcParityBclDtoModel), depth3Opts, rootInfo: null, out _).ShouldBeTrue();
        byte[] d3Bytes = XmlSerializer.SerializeToUtf8Bytes(model, depth3Opts);
        ReflectionFastRead.TryDeserializeSpan(d3Bytes, typeof(DcParityBclDtoModel), depth3Opts, rootInfo: null, out object? d3Rt).ShouldBeTrue();
        d3Rt.ShouldBeOfType<DcParityBclDtoModel>().Stamp.ShouldBe(dto);

        // 7. CoreWCF-style prefixed envelope XML read parity
        byte[] prefixedEnvelope = Encoding.UTF8.GetBytes(
            "<s:DcParityBclDtoModel xmlns:s=\"urn:dc:parity\" xmlns:sys=\"" + SystemDcNs + "\">" +
            "<s:Stamp><sys:DateTime>2026-06-15T15:30:00Z</sys:DateTime><sys:OffsetMinutes>-300</sys:OffsetMinutes></s:Stamp>" +
            "</s:DcParityBclDtoModel>");
        sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), prefixedEnvelope, out object? pfxSg).ShouldBeTrue();
        pfxSg.ShouldBeOfType<DcParityBclDtoModel>().Stamp.ShouldBe(expectedReversed);
        ReflectionFastRead.TryDeserializeSpan(prefixedEnvelope, typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out object? pfxRefl).ShouldBeTrue();
        pfxRefl.ShouldBeOfType<DcParityBclDtoModel>().Stamp.ShouldBe(expectedReversed);
    }

    [Test]
    public void DataContractFastHelper_WriteDepthEnforcement_ThrowsAndAllowsExactBoundary()
    {
        var stamp = new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.FromHours(-5));

        static string WriteHelper(DateTimeOffset value, string parentNs, XmlSerializerOptions? options, int depth)
        {
            var sb = new FastUtf8Buffer(new byte[256]);
            try
            {
                DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, value, parentNs, indented: false, options, depth);
                return Encoding.UTF8.GetString(sb.WrittenSpan);
            }
            finally
            {
                sb.Dispose();
            }
        }

        var depth1 = new XmlSerializerOptions { MaxDepth = 1 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => WriteHelper(stamp, SystemDcNs, depth1, depth: 0));

        var depth2 = new XmlSerializerOptions { MaxDepth = 2 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => WriteHelper(stamp, SystemDcNs, depth2, depth: 1));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => WriteHelper(stamp, SystemDcNs, depth2, depth: -1));

        // Exact valid boundary: MaxDepth = 2 at depth = 0 (outer element at depth 1, <DateTime>/<OffsetMinutes> at depth 2)
        string validSystem = WriteHelper(stamp, SystemDcNs, depth2, depth: 0);
        validSystem.ShouldBe("<DateTime>2026-06-15T15:30:00Z</DateTime><OffsetMinutes>-300</OffsetMinutes>");

        string validOther = WriteHelper(stamp, "urn:dc:parity", depth2, depth: 0);
        validOther.ShouldBe(            "<DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\">-300</OffsetMinutes>");
    }

    [Test]
    public void DataContractFastHelper_TryRead_RejectsNonNamespaceAttributesOnOuterAndInnerTags()
    {
        var expected = new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.FromHours(-5));

        static bool TryReadHelper(string xml, out DateTimeOffset parsed)
        {
            var r = new FastXmlReader(Encoding.UTF8.GetBytes(xml));
            ReadOnlySpan<byte> root = r.SkipRootOpenTag();
            root.IsEmpty.ShouldBeFalse();
            return DataContractFastHelper.TryReadDataContractDateTimeOffset(ref r, out parsed);
        }

        // Accepts xmlns / xmlns:p declarations on outer and inner tags
        TryReadHelper(
            "<Stamp xmlns=\"urn:dc:parity\">" +
            "<DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\">-300</OffsetMinutes>" +
            "</Stamp>",
            out DateTimeOffset okDefaultNs).ShouldBeTrue();
        okDefaultNs.ShouldBe(expected);

        TryReadHelper(
            "<Stamp xmlns=\"urn:dc:parity\" xmlns:sys=\"" + SystemDcNs + "\">" +
            "<sys:DateTime>2026-06-15T15:30:00Z</sys:DateTime>" +
            "<sys:OffsetMinutes>-300</sys:OffsetMinutes>" +
            "</Stamp>",
            out DateTimeOffset okPrefixedNs).ShouldBeTrue();
        okPrefixedNs.ShouldBe(expected);

        // Rejects non-namespace attributes on outer <Stamp> tag
        TryReadHelper(
            "<Stamp xmlns=\"urn:dc:parity\" extra=\"1\">" +
            "<DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\">-300</OffsetMinutes>" +
            "</Stamp>",
            out _).ShouldBeFalse();

        // Rejects non-namespace attributes on inner <DateTime> tag
        TryReadHelper(
            "<Stamp xmlns=\"urn:dc:parity\">" +
            "<DateTime xmlns=\"" + SystemDcNs + "\" extra=\"1\">2026-06-15T15:30:00Z</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\">-300</OffsetMinutes>" +
            "</Stamp>",
            out _).ShouldBeFalse();

        // Rejects non-namespace attributes on inner <OffsetMinutes> tag
        TryReadHelper(
            "<Stamp xmlns=\"urn:dc:parity\">" +
            "<DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\" extra=\"2\">-300</OffsetMinutes>" +
            "</Stamp>",
            out _).ShouldBeFalse();
    }

    #endregion

    #region 3. Extended Scalars in DataContract SourceGen

    [Test]
    public async Task DataContractSourceGen_ExtendedScalars_FullParityAndPipeBudget()
    {
        var ctx = DcParityContext.Default;
        XmlSerializerOptions reflOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        reflOpts.MakeReadOnly();

        var sample = new DcParityExtendedScalarsModel
        {
            Ch = 'Ω',
            HalfVal = (Half)3.5f,
            HalfNegZero = Half.NegativeZero,
            HalfPosInf = Half.PositiveInfinity,
            HalfNegInf = Half.NegativeInfinity,
            HalfNaN = Half.NaN,
            I128 = ((Int128)(-1) << 90) + 12345,
            U128 = ((UInt128)1 << 100) + 67890,
            Date = new DateOnly(2026, 12, 25),
            Time = new TimeOnly(14, 30, 45, 123, 456),
            AbsUri = new Uri("https://example.test/dc?a=1&b=2", UriKind.Absolute),
            EmptyUri = new Uri(string.Empty, UriKind.Relative),
            NullUri = null,
            Ver = new Version(10, 0, 16, 42),
            NullVer = null,
            Hex = new XmlHexBinary(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }),
            EmptyHex = new XmlHexBinary(Array.Empty<byte>()),
            NullableHexSet = new XmlHexBinary(new byte[] { 0x0A, 0xFF }),
            NullableHexNull = null,
            Mem = new Memory<byte>([1, 2, 3, 4]),
            EmptyMem = Memory<byte>.Empty,
            NullableMemNull = null,
            Rom = new ReadOnlyMemory<byte>([5, 6, 7]),
            EmptyRom = ReadOnlyMemory<byte>.Empty,
            NullableRomSet = new ReadOnlyMemory<byte>([8, 9]),
            OmitDefaultDate = default,
            OmitDefaultI128 = 42,
            HalfArray = [(Half)0.25f, Half.PositiveInfinity, Half.NegativeInfinity],
            DateList = [new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)],
            NullableDateList = [new DateOnly(2026, 6, 15), null],
            TimeSet = [new TimeOnly(8, 0), new TimeOnly(17, 30)],
            I128Imm = [Int128.MinValue, Int128.Zero, Int128.MaxValue],
            UriList = [new Uri("urn:dc:1", UriKind.Absolute), null, new Uri(string.Empty, UriKind.Relative)],
        };

        ctx.TrySerialize(typeof(DcParityExtendedScalarsModel), sample, out byte[]? fastBytes).ShouldBeTrue();
        string xml = Encoding.UTF8.GetString(fastBytes!);
        xml.ShouldBe(XmlSerializer.Serialize(sample, reflOpts));
        xml.ShouldContain("<AbsUri>https://example.test/dc?a=1&amp;b=2</AbsUri>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<EmptyUri />",Shouldly.Case.Sensitive);
        xml.ShouldContain("<EmptyHex />",Shouldly.Case.Sensitive);
        xml.ShouldContain("<EmptyMem />",Shouldly.Case.Sensitive);
        xml.ShouldContain("<EmptyRom />",Shouldly.Case.Sensitive);
        xml.ShouldNotContain("<OmitDefaultDate",Shouldly.Case.Sensitive);
        xml.ShouldContain("<OmitDefaultI128>42</OmitDefaultI128>",Shouldly.Case.Sensitive);

        ctx.TryDeserialize(typeof(DcParityExtendedScalarsModel), fastBytes!, out object? rtObj).ShouldBeTrue();
        AssertExtendedScalarsEqual(sample, rtObj.ShouldBeOfType<DcParityExtendedScalarsModel>());

        // PipeWriter fast path engages for normal payload
        var pipe = new Pipe();
        ctx.TrySerializeAsync(typeof(DcParityExtendedScalarsModel), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask).ShouldBeTrue();
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        DcParityExtendedScalarsModel? pipeRt = await XmlSerializer.DeserializeAsync<DcParityExtendedScalarsModel>(pipe.Reader, ctx);
        await pipe.Reader.CompleteAsync();
        AssertExtendedScalarsEqual(sample, pipeRt!);

        // PipeWriter declines fast single-shot path for large variable-length Uri / Hex / Memory and still streams cleanly
        var largeSample = new DcParityExtendedScalarsModel
        {
            AbsUri = new Uri("https://example.test/" + new string('x', 2200), UriKind.Absolute),
            Hex = new XmlHexBinary(new byte[1200]),
            Mem = new byte[2200],
            I128Imm = ImmutableArray<Int128>.Empty,
        };
        var largePipe = new Pipe();
        ctx.TrySerializeAsync(typeof(DcParityExtendedScalarsModel), largeSample, largePipe.Writer, CancellationToken.None, out _).ShouldBeFalse();
        await XmlSerializer.SerializeAsync(largePipe.Writer, largeSample, ctx);
        await largePipe.Writer.CompleteAsync();
        DcParityExtendedScalarsModel? largeRt = await XmlSerializer.DeserializeAsync<DcParityExtendedScalarsModel>(largePipe.Reader, ctx);
        await largePipe.Reader.CompleteAsync();
        largeRt!.AbsUri.ShouldBe(largeSample.AbsUri);
        largeRt.Hex.Bytes.Length.ShouldBe(1200);
        largeRt.Mem.Length.ShouldBe(2200);
    }

    #endregion

    #region 4. Set & Collection Containers + ImmutableArray<T> in DataContract SourceGen

    [Test]
    public async Task DataContractSourceGen_SetsCollectionAndImmutableArray_FullParityAndDefaultHandling()
    {
        var ctx = DcParityContext.Default;
        XmlSerializerOptions reflOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        reflOpts.MakeReadOnly();

        var sample = new DcParityCollectionsModel
        {
            HashTags = new HashSet<string>(StringComparer.Ordinal) { "alpha", "beta" },
            InterfaceSet = new HashSet<int> { 10, 20, 30 },
            ReadOnlySet = new HashSet<string>(StringComparer.Ordinal) { "ro-1", "ro-2" },
            ObjCollection = new Collection<DcParityLeaf> { new() { Key = "k1", Value = 1 }, new() { Key = "k2", Value = 2 } },
            ImmScalars = [1, 2, 3],
            ImmEmpty = ImmutableArray<string>.Empty,
            ImmNested = [new DcParityLeaf { Key = "n1", Value = 9 }],
            NullableImmNull = null,
            NullableImmSet = [new DateOnly(2026, 3, 14)],
            NullableIntList = [7, null, 9],
            NullableDateSet = [new DateOnly(2026, 1, 1), null],
            NullableDtoImm = [new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.FromHours(-3)), null],
            OmitDefaultImm = default, // EmitDefaultValue = false -> omitted!
        };

        ctx.TrySerialize(typeof(DcParityCollectionsModel), sample, out byte[]? fastBytes).ShouldBeTrue();
        string xml = Encoding.UTF8.GetString(fastBytes!);
        xml.ShouldBe(XmlSerializer.Serialize(sample, reflOpts));
        xml.ShouldContain("<ImmEmpty />",Shouldly.Case.Sensitive);
        xml.ShouldNotContain("<OmitDefaultImm",Shouldly.Case.Sensitive);

        ctx.TryDeserialize(typeof(DcParityCollectionsModel), fastBytes!, out object? rtObj).ShouldBeTrue();
        var rt = rtObj.ShouldBeOfType<DcParityCollectionsModel>();
        rt.HashTags!.OrderBy(x => x, StringComparer.Ordinal).ShouldBe(sample.HashTags.OrderBy(x => x, StringComparer.Ordinal));
        rt.InterfaceSet!.OrderBy(x => x).ShouldBe(sample.InterfaceSet.OrderBy(x => x));
        rt.ReadOnlySet!.OrderBy(x => x, StringComparer.Ordinal).ShouldBe(sample.ReadOnlySet.OrderBy(x => x, StringComparer.Ordinal));
        rt.ObjCollection!.Count.ShouldBe(2);
        rt.ObjCollection[1].Key.ShouldBe("k2");
        rt.ImmScalars.IsDefault.ShouldBeFalse();
        rt.ImmScalars.ToArray().ShouldBe([1, 2, 3]);
        rt.ImmEmpty.IsDefault.ShouldBeFalse();
        rt.ImmEmpty.ShouldBeEmpty();
        rt.ImmNested.ShouldHaveSingleItem();
        rt.ImmNested[0].Key.ShouldBe("n1");
        rt.NullableImmNull.ShouldBeNull();
        (rt.NullableImmSet.HasValue && !rt.NullableImmSet.Value.IsDefault).ShouldBeTrue();
        rt.NullableImmSet.Value.ToArray().ShouldBe([new DateOnly(2026, 3, 14)]);
        (rt.NullableIntList!).ShouldBe([7, null, 9]);
        (rt.NullableDateSet!).ShouldContain(new DateOnly(2026, 1, 1));
        (rt.NullableDateSet!).ShouldContain((DateOnly?)null);
        rt.NullableDtoImm.Length.ShouldBe(2);
        rt.NullableDtoImm[0].ShouldBe(sample.NullableDtoImm[0]);
        rt.NullableDtoImm[1].ShouldBeNull();

        // PipeWriter fast path engages for valid initialized ImmutableArray
        var pipe = new Pipe();
        ctx.TrySerializeAsync(typeof(DcParityCollectionsModel), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask).ShouldBeTrue();
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        DcParityCollectionsModel? pipeRt = await XmlSerializer.DeserializeAsync<DcParityCollectionsModel>(pipe.Reader, ctx);
        await pipe.Reader.CompleteAsync();
        pipeRt!.ImmScalars.ToArray().ShouldBe([1, 2, 3]);
        pipeRt.ImmEmpty.IsDefault.ShouldBeFalse();
        pipeRt.ImmEmpty.ShouldBeEmpty();

        // default(ImmutableArray<T>) throws InvalidOperationException("Cannot serialize an uninitialized ImmutableArray.") — NEVER NullReferenceException!
        var uninit = new DcParityImmOnlyModel { Items = default };
        var ex1 = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ctx.TrySerialize(typeof(DcParityImmOnlyModel), uninit, out _));
        ex1.Message.ShouldBe("Cannot serialize an uninitialized ImmutableArray.");
        var ex2 = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(uninit, ctx));
        ex2.Message.ShouldBe("Cannot serialize an uninitialized ImmutableArray.");

        // PipeWriter with default(ImmutableArray<T>) declines sync TrySerializeAsync and faults async cleanly with InvalidOperationException (no NRE)
        var badPipe = new Pipe();
        ctx.TrySerializeAsync(typeof(DcParityImmOnlyModel), uninit, badPipe.Writer, CancellationToken.None, out _).ShouldBeFalse();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => XmlSerializer.SerializeAsync(badPipe.Writer, uninit, ctx));

        // xsi:nil="true" on non-nullable ImmutableArray<T> declines fast read and throws XmlProcessingException
        byte[] nilImm = Encoding.UTF8.GetBytes(
            "<DcParityImmOnlyModel xmlns=\"urn:dc:parity\" xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<Items i:nil=\"true\" />" +
            "</DcParityImmOnlyModel>");
        ctx.TryDeserialize(typeof(DcParityImmOnlyModel), nilImm, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityImmOnlyModel>(nilImm, ctx));

        // BCL DataContractSerializer interop for HashSet<T> & Collection<T>
        var bclCols = new DcParityBclCollectionsModel
        {
            Tags = new HashSet<string>(StringComparer.Ordinal) { "x", "y" },
            Leaves = new Collection<DcParityLeaf> { new() { Key = "a", Value = 5 } },
        };
        string bclXml = SerializeWithBcl(bclCols);
        ctx.TryDeserialize(typeof(DcParityBclCollectionsModel), Encoding.UTF8.GetBytes(bclXml), out object? bclRtObj).ShouldBeTrue();
        var bclRt = bclRtObj.ShouldBeOfType<DcParityBclCollectionsModel>();
        bclRt.Tags.ShouldNotBeNull();
        bclRt.Tags.SetEquals(bclCols.Tags).ShouldBeTrue();
        bclRt.Leaves.ShouldNotBeNull();
        bclRt.Leaves.ShouldHaveSingleItem();
        bclRt.Leaves[0].Key.ShouldBe("a");

        ctx.TrySerialize(typeof(DcParityBclCollectionsModel), bclCols, out byte[]? sgBclColBytes).ShouldBeTrue();
        DcParityBclCollectionsModel bclFromSg = DeserializeWithBcl<DcParityBclCollectionsModel>(Encoding.UTF8.GetString(sgBclColBytes!));
        bclFromSg.Tags.ShouldNotBeNull();
        bclFromSg.Tags.SetEquals(bclCols.Tags).ShouldBeTrue();
        bclFromSg.Leaves.ShouldNotBeNull();
        bclFromSg.Leaves.ShouldHaveSingleItem();
        bclFromSg.Leaves[0].Value.ShouldBe(5);
    }

    #endregion

    #region 5. init-only and required init in DataContract SourceGen

    [Test]
    public void DataContractSourceGen_InitOnlyAndRequiredInitRecords_EngageFastReadAndPreserveDefaults()
    {
        var ctx = DcParityContext.Default;
        XmlSerializerOptions reflOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        reflOpts.MakeReadOnly();

        // 1. record with required init + optional init with property initializer default
        var rec = new DcParityRequiredInitRecord
        {
            Id = "REC-7",
            Stamp = new DateTimeOffset(2026, 8, 12, 16, 45, 0, TimeSpan.FromHours(-6)),
            Flags = DcParityFlagsNoZero.ReadWrite | DcParityFlagsNoZero.Execute,
            Tags = new HashSet<string>(StringComparer.Ordinal) { "fast", "init" },
            ImmScores = [10, 20],
            Note = "custom-note",
        };
        ctx.TrySerialize(typeof(DcParityRequiredInitRecord), rec, out byte[]? recBytes).ShouldBeTrue();
        Encoding.UTF8.GetString(recBytes!).ShouldBe(XmlSerializer.Serialize(rec, reflOpts));
        ctx.TryDeserialize(typeof(DcParityRequiredInitRecord), recBytes!, out object? recRtObj).ShouldBeTrue();
        var recRt = recRtObj.ShouldBeOfType<DcParityRequiredInitRecord>();
        recRt.Id.ShouldBe("REC-7");
        recRt.Stamp.ShouldBe(rec.Stamp);
        recRt.Flags.ShouldBe(rec.Flags);
        recRt.Tags!.SetEquals(rec.Tags).ShouldBeTrue();
        recRt.ImmScores.ToArray().ShouldBe([10, 20]);
        recRt.Note.ShouldBe("custom-note");

        // Omitting optional Note preserves constructor/property initializer default ("default-note") — proving __xmlDcCtor ran!
        byte[] partialXml = Encoding.UTF8.GetBytes(
            "<DcParityRequiredInitRecord xmlns=\"urn:dc:parity\">" +
            "<Id>REC-8</Id>" +
            "</DcParityRequiredInitRecord>");
        ctx.TryDeserialize(typeof(DcParityRequiredInitRecord), partialXml, out object? partialObj).ShouldBeTrue();
        var partialRt = partialObj.ShouldBeOfType<DcParityRequiredInitRecord>();
        partialRt.Id.ShouldBe("REC-8");
        partialRt.Note.ShouldBe("default-note");

        // Missing [DataMember(IsRequired = true)] required init member declines fast read & throws XmlProcessingException
        byte[] missingReq = Encoding.UTF8.GetBytes(
            "<DcParityRequiredInitRecord xmlns=\"urn:dc:parity\"><Note>only-note</Note></DcParityRequiredInitRecord>");
        ctx.TryDeserialize(typeof(DcParityRequiredInitRecord), missingReq, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityRequiredInitRecord>(missingReq, ctx));

        // 2. Positional record (no parameterless ctor -> GetUninitializedObject + __xmlDcSet on fast read)
        var pos = new DcParityPositionalRecord("P-1", 99);
        ctx.TrySerialize(typeof(DcParityPositionalRecord), pos, out byte[]? posBytes).ShouldBeTrue();
        ctx.TryDeserialize(typeof(DcParityPositionalRecord), posBytes!, out object? posRtObj).ShouldBeTrue();
        posRtObj.ShouldBeOfType<DcParityPositionalRecord>().ShouldBe(pos);
    }

    #endregion

    private static void AssertEnumModelEqual(DcParityEnumModel expected, DcParityEnumModel actual)
    {
        actual.Plain.ShouldBe(expected.Plain);
        actual.Selective.ShouldBe(expected.Selective);
        actual.UnicodeSelective.ShouldBe(expected.UnicodeSelective);
        actual.FlagsGreedy.ShouldBe(expected.FlagsGreedy);
        actual.FlagsExactComposite.ShouldBe(expected.FlagsExactComposite);
        actual.FlagsZeroNoMember.ShouldBe(expected.FlagsZeroNoMember);
        actual.FlagsZeroWithMember.ShouldBe(expected.FlagsZeroWithMember);
        actual.UlongFlags.ShouldBe(expected.UlongFlags);
        actual.UlongAll.ShouldBe(expected.UlongAll);
        actual.SignedNeg.ShouldBe(expected.SignedNeg);
        actual.NullableEnumSet.ShouldBe(expected.NullableEnumSet);
        actual.NullableEnumNull.ShouldBe(expected.NullableEnumNull);
        actual.OmitDefaultZero.ShouldBe(expected.OmitDefaultZero);
        actual.OmitDefaultNonZero.ShouldBe(expected.OmitDefaultNonZero);
        actual.OmitNullableDefaultZero.ShouldBe(expected.OmitNullableDefaultZero);
        actual.OmitNullableNull.ShouldBe(expected.OmitNullableNull);
        actual.EnumArray.ShouldBe(expected.EnumArray);
        actual.FlagsList.ShouldBe(expected.FlagsList);
        expected.SelectiveSet!.SetEquals(actual.SelectiveSet!).ShouldBeTrue();
        actual.UlongImm.ToArray().ShouldBe(expected.UlongImm.ToArray());
        actual.NullableEnumList.ShouldBe(expected.NullableEnumList);
    }

    private static void AssertDtoModelEqual(DcParityDtoModel expected, DcParityDtoModel actual)
    {
        actual.NegativeMax.ShouldBe(expected.NegativeMax);
        actual.ZeroUtc.ShouldBe(expected.ZeroUtc);
        actual.PositiveFractional.ShouldBe(expected.PositiveFractional);
        actual.PositiveMax.ShouldBe(expected.PositiveMax);
        actual.OptionalSet.ShouldBe(expected.OptionalSet);
        actual.OptionalNull.ShouldBe(expected.OptionalNull);
        actual.OmitDefaultZero.ShouldBe(expected.OmitDefaultZero);
        actual.OmitDefaultNonZero.ShouldBe(expected.OmitDefaultNonZero);
        actual.ArrayStamps.ShouldBe(expected.ArrayStamps);
        actual.ListStamps.ShouldBe(expected.ListStamps);
        actual.NullableListStamps.ShouldBe(expected.NullableListStamps);
        expected.SetStamps!.SetEquals(actual.SetStamps!).ShouldBeTrue();
        actual.ImmStamps.ToArray().ShouldBe(expected.ImmStamps.ToArray());
    }

    private static void AssertExtendedScalarsEqual(DcParityExtendedScalarsModel expected, DcParityExtendedScalarsModel actual)
    {
        actual.Ch.ShouldBe(expected.Ch);
        actual.HalfVal.ShouldBe(expected.HalfVal);
        (Half.IsNegative(actual.HalfNegZero) && actual.HalfNegZero == (Half)0f).ShouldBeTrue();
        Half.IsPositiveInfinity(actual.HalfPosInf).ShouldBeTrue();
        Half.IsNegativeInfinity(actual.HalfNegInf).ShouldBeTrue();
        Half.IsNaN(actual.HalfNaN).ShouldBeTrue();
        actual.I128.ShouldBe(expected.I128);
        actual.U128.ShouldBe(expected.U128);
        actual.Date.ShouldBe(expected.Date);
        actual.Time.ShouldBe(expected.Time);
        actual.AbsUri.ShouldBe(expected.AbsUri);
        actual.EmptyUri.ShouldBe(expected.EmptyUri);
        actual.NullUri.ShouldBe(expected.NullUri);
        actual.Ver.ShouldBe(expected.Ver);
        actual.NullVer.ShouldBe(expected.NullVer);
        actual.Hex.ShouldBe(expected.Hex);
        actual.EmptyHex.Bytes.IsEmpty.ShouldBeTrue();
        actual.NullableHexSet.ShouldBe(expected.NullableHexSet);
        actual.NullableHexNull.ShouldBeNull();
        expected.Mem.Span.SequenceEqual(actual.Mem.Span).ShouldBeTrue();
        actual.EmptyMem.IsEmpty.ShouldBeTrue();
        actual.NullableMemNull.ShouldBeNull();
        expected.Rom.Span.SequenceEqual(actual.Rom.Span).ShouldBeTrue();
        actual.EmptyRom.IsEmpty.ShouldBeTrue();
        expected.NullableRomSet!.Value.Span.SequenceEqual(actual.NullableRomSet!.Value.Span).ShouldBeTrue();
        actual.OmitDefaultDate.ShouldBe(expected.OmitDefaultDate);
        actual.OmitDefaultI128.ShouldBe(expected.OmitDefaultI128);
        actual.HalfArray.ShouldBe(expected.HalfArray);
        actual.DateList.ShouldBe(expected.DateList);
        actual.NullableDateList.ShouldBe(expected.NullableDateList);
        expected.TimeSet!.SetEquals(actual.TimeSet!).ShouldBeTrue();
        actual.I128Imm.ToArray().ShouldBe(expected.I128Imm.ToArray());
        actual.UriList.ShouldBe(expected.UriList);
    }
}

public enum DcParityPlainColor
{
    Red = 0,
    Green = 1,
    Blue = 2,
}

[DataContract(Namespace = "urn:dc:parity")]
public enum DcParitySelectiveEnum
{
    [EnumMember] Alpha = 0,
    Excluded = 1,
    [EnumMember(Value = "beta-v2")] Beta = 2,
    [EnumMember(Value = "a&b<c>\"'")] Escaped = 3,
    [EnumMember(Value = "café")] Unicode = 4,
}

[Flags]
[DataContract(Namespace = "urn:dc:parity")]
public enum DcParityFlagsNoZero
{
    [EnumMember] Read = 1,
    [EnumMember] Write = 2,
    [EnumMember] ReadWrite = 3,
    [EnumMember] Execute = 4,
}

[Flags]
public enum DcParityFlagsWithZero
{
    None = 0,
    A = 1,
    B = 2,
}

[Flags]
[DataContract(Namespace = "urn:dc:parity")]
public enum DcParityUlongFlags : ulong
{
    [EnumMember] Low = 1UL,
    [EnumMember] HighBit = 1UL << 63,
    [EnumMember] AllMax = ulong.MaxValue,
}

[DataContract(Namespace = "urn:dc:parity")]
public enum DcParitySignedByteEnum : sbyte
{
    [EnumMember] MinNeg = sbyte.MinValue,
    [EnumMember] NegOne = -1,
    [EnumMember] Zero = 0,
    [EnumMember] MaxPos = sbyte.MaxValue,
}

[DataContract(Namespace = "urn:dc:parity")]
public sealed class DcParityEnumModel
{
    [DataMember(Order = 0)] public DcParityPlainColor Plain { get; set; }
    [DataMember(Order = 1)] public DcParitySelectiveEnum Selective { get; set; }
    [DataMember(Order = 2)] public DcParitySelectiveEnum UnicodeSelective { get; set; }
    [DataMember(Order = 3)] public DcParityFlagsNoZero FlagsGreedy { get; set; }
    [DataMember(Order = 4)] public DcParityFlagsNoZero FlagsExactComposite { get; set; }
    [DataMember(Order = 5)] public DcParityFlagsNoZero FlagsZeroNoMember { get; set; }
    [DataMember(Order = 6)] public DcParityFlagsWithZero FlagsZeroWithMember { get; set; }
    [DataMember(Order = 7)] public DcParityUlongFlags UlongFlags { get; set; }
    [DataMember(Order = 8)] public DcParityUlongFlags UlongAll { get; set; }
    [DataMember(Order = 9)] public DcParitySignedByteEnum SignedNeg { get; set; }
    [DataMember(Order = 10)] public DcParityPlainColor? NullableEnumSet { get; set; }
    [DataMember(Order = 11)] public DcParityPlainColor? NullableEnumNull { get; set; }
    [DataMember(Order = 12, EmitDefaultValue = false)] public DcParityPlainColor OmitDefaultZero { get; set; }
    [DataMember(Order = 13, EmitDefaultValue = false)] public DcParityPlainColor OmitDefaultNonZero { get; set; }
    [DataMember(Order = 14, EmitDefaultValue = false)] public DcParityPlainColor? OmitNullableDefaultZero { get; set; }
    [DataMember(Order = 15, EmitDefaultValue = false)] public DcParityPlainColor? OmitNullableNull { get; set; }
    [DataMember(Order = 16)] public DcParityPlainColor[]? EnumArray { get; set; }
    [DataMember(Order = 17)] public List<DcParityFlagsNoZero>? FlagsList { get; set; }
    [DataMember(Order = 18)] public HashSet<DcParitySelectiveEnum>? SelectiveSet { get; set; }
    [DataMember(Order = 19)] public ImmutableArray<DcParityUlongFlags> UlongImm { get; set; } = ImmutableArray<DcParityUlongFlags>.Empty;
    [DataMember(Order = 20)] public List<DcParityPlainColor?>? NullableEnumList { get; set; }
}

[DataContract(Namespace = "urn:dc:parity")]
public sealed class DcParityBclEnumModel
{
    [DataMember(Order = 0)] public DcParitySelectiveEnum Selective { get; set; }
    [DataMember(Order = 1)] public DcParityFlagsNoZero FlagsGreedy { get; set; }
    [DataMember(Order = 2)] public DcParityFlagsNoZero FlagsZeroNoMember { get; set; }
    [DataMember(Order = 3)] public DcParityUlongFlags UlongFlags { get; set; }
    [DataMember(Order = 4)] public DcParitySignedByteEnum SignedNeg { get; set; }
}

[DataContract(Namespace = "urn:dc:parity")]
public sealed class DcParityDtoModel
{
    [DataMember(Order = 0)] public DateTimeOffset NegativeMax { get; set; }
    [DataMember(Order = 1)] public DateTimeOffset ZeroUtc { get; set; }
    [DataMember(Order = 2)] public DateTimeOffset PositiveFractional { get; set; }
    [DataMember(Order = 3)] public DateTimeOffset PositiveMax { get; set; }
    [DataMember(Order = 4)] public DateTimeOffset? OptionalSet { get; set; }
    [DataMember(Order = 5)] public DateTimeOffset? OptionalNull { get; set; }
    [DataMember(Order = 6, EmitDefaultValue = false)] public DateTimeOffset OmitDefaultZero { get; set; }
    [DataMember(Order = 7, EmitDefaultValue = false)] public DateTimeOffset OmitDefaultNonZero { get; set; }
    [DataMember(Order = 8)] public DateTimeOffset[]? ArrayStamps { get; set; }
    [DataMember(Order = 9)] public List<DateTimeOffset>? ListStamps { get; set; }
    [DataMember(Order = 10)] public List<DateTimeOffset?>? NullableListStamps { get; set; }
    [DataMember(Order = 11)] public HashSet<DateTimeOffset>? SetStamps { get; set; }
    [DataMember(Order = 12)] public ImmutableArray<DateTimeOffset> ImmStamps { get; set; } = ImmutableArray<DateTimeOffset>.Empty;
}

[DataContract(Namespace = "http://schemas.datacontract.org/2004/07/System")]
public sealed class DcParitySystemNsDto
{
    [DataMember(Order = 0)] public DateTimeOffset Stamp { get; set; }
}

[DataContract(Namespace = "urn:dc:parity")]
public sealed class DcParityBclDtoModel
{
    [DataMember(Order = 0)] public DateTimeOffset Stamp { get; set; }
}

[DataContract(Namespace = "urn:dc:parity")]
public sealed class DcParityExtendedScalarsModel
{
    [DataMember(Order = 0)] public char Ch { get; set; }
    [DataMember(Order = 1)] public Half HalfVal { get; set; }
    [DataMember(Order = 2)] public Half HalfNegZero { get; set; }
    [DataMember(Order = 3)] public Half HalfPosInf { get; set; }
    [DataMember(Order = 4)] public Half HalfNegInf { get; set; }
    [DataMember(Order = 5)] public Half HalfNaN { get; set; }
    [DataMember(Order = 6)] public Int128 I128 { get; set; }
    [DataMember(Order = 7)] public UInt128 U128 { get; set; }
    [DataMember(Order = 8)] public DateOnly Date { get; set; }
    [DataMember(Order = 9)] public TimeOnly Time { get; set; }
    [DataMember(Order = 10)] public Uri? AbsUri { get; set; }
    [DataMember(Order = 11)] public Uri? EmptyUri { get; set; }
    [DataMember(Order = 12)] public Uri? NullUri { get; set; }
    [DataMember(Order = 13)] public Version? Ver { get; set; }
    [DataMember(Order = 14)] public Version? NullVer { get; set; }
    [DataMember(Order = 15)] public XmlHexBinary Hex { get; set; }
    [DataMember(Order = 16)] public XmlHexBinary EmptyHex { get; set; }
    [DataMember(Order = 17)] public XmlHexBinary? NullableHexSet { get; set; }
    [DataMember(Order = 18)] public XmlHexBinary? NullableHexNull { get; set; }
    [DataMember(Order = 19)] public Memory<byte> Mem { get; set; }
    [DataMember(Order = 20)] public Memory<byte> EmptyMem { get; set; }
    [DataMember(Order = 21)] public Memory<byte>? NullableMemNull { get; set; }
    [DataMember(Order = 22)] public ReadOnlyMemory<byte> Rom { get; set; }
    [DataMember(Order = 23)] public ReadOnlyMemory<byte> EmptyRom { get; set; }
    [DataMember(Order = 24)] public ReadOnlyMemory<byte>? NullableRomSet { get; set; }
    [DataMember(Order = 25, EmitDefaultValue = false)] public DateOnly OmitDefaultDate { get; set; }
    [DataMember(Order = 26, EmitDefaultValue = false)] public Int128 OmitDefaultI128 { get; set; }
    [DataMember(Order = 27)] public Half[]? HalfArray { get; set; }
    [DataMember(Order = 28)] public List<DateOnly>? DateList { get; set; }
    [DataMember(Order = 29)] public List<DateOnly?>? NullableDateList { get; set; }
    [DataMember(Order = 30)] public HashSet<TimeOnly>? TimeSet { get; set; }
    [DataMember(Order = 31)] public ImmutableArray<Int128> I128Imm { get; set; } = ImmutableArray<Int128>.Empty;
    [DataMember(Order = 32)] public List<Uri?>? UriList { get; set; }
}

[DataContract(Namespace = "urn:dc:parity")]
public sealed class DcParityLeaf
{
    [DataMember(Order = 0)] public string Key { get; set; } = string.Empty;
    [DataMember(Order = 1)] public int Value { get; set; }
}

[DataContract(Namespace = "urn:dc:parity")]
public sealed class DcParityCollectionsModel
{
    [DataMember(Order = 0)] public HashSet<string>? HashTags { get; set; }
    [DataMember(Order = 1)] public ISet<int>? InterfaceSet { get; set; }
    [DataMember(Order = 2)] public IReadOnlySet<string>? ReadOnlySet { get; set; }
    [DataMember(Order = 3)] public Collection<DcParityLeaf>? ObjCollection { get; set; }
    [DataMember(Order = 4)] public ImmutableArray<int> ImmScalars { get; set; } = ImmutableArray<int>.Empty;
    [DataMember(Order = 5)] public ImmutableArray<string> ImmEmpty { get; set; } = ImmutableArray<string>.Empty;
    [DataMember(Order = 6)] public ImmutableArray<DcParityLeaf> ImmNested { get; set; } = ImmutableArray<DcParityLeaf>.Empty;
    [DataMember(Order = 7)] public ImmutableArray<DateOnly>? NullableImmNull { get; set; }
    [DataMember(Order = 8)] public ImmutableArray<DateOnly>? NullableImmSet { get; set; }
    [DataMember(Order = 9)] public List<int?>? NullableIntList { get; set; }
    [DataMember(Order = 10)] public HashSet<DateOnly?>? NullableDateSet { get; set; }
    [DataMember(Order = 11)] public ImmutableArray<DateTimeOffset?> NullableDtoImm { get; set; } = ImmutableArray<DateTimeOffset?>.Empty;
    [DataMember(Order = 12, EmitDefaultValue = false)] public ImmutableArray<int> OmitDefaultImm { get; set; }
}

[DataContract(Namespace = "urn:dc:parity")]
public sealed class DcParityImmOnlyModel
{
    [DataMember(Order = 0)] public ImmutableArray<int> Items { get; set; }
}

[DataContract(Namespace = "urn:dc:parity")]
public sealed class DcParityBclCollectionsModel
{
    [DataMember(Order = 0)] public HashSet<string>? Tags { get; set; }
    [DataMember(Order = 1)] public Collection<DcParityLeaf>? Leaves { get; set; }
}

[DataContract(Namespace = "urn:dc:parity")]
public sealed record DcParityRequiredInitRecord
{
    [DataMember(Order = 0, IsRequired = true)] public required string Id { get; init; }
    [DataMember(Order = 1)] public DateTimeOffset Stamp { get; init; }
    [DataMember(Order = 2)] public DcParityFlagsNoZero Flags { get; init; }
    [DataMember(Order = 3)] public HashSet<string>? Tags { get; init; }
    [DataMember(Order = 4)] public ImmutableArray<int> ImmScores { get; init; } = ImmutableArray<int>.Empty;
    [DataMember(Order = 5)] public string Note { get; init; } = "default-note";
}

[DataContract(Namespace = "urn:dc:parity")]
public sealed record DcParityPositionalRecord(
    [property: DataMember(Order = 0)] string Code,
    [property: DataMember(Order = 1)] int Count);

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(DcParityEnumModel))]
[XmlSerializable(typeof(DcParityBclEnumModel))]
[XmlSerializable(typeof(DcParityDtoModel))]
[XmlSerializable(typeof(DcParitySystemNsDto))]
[XmlSerializable(typeof(DcParityBclDtoModel))]
[XmlSerializable(typeof(DcParityExtendedScalarsModel))]
[XmlSerializable(typeof(DcParityCollectionsModel))]
[XmlSerializable(typeof(DcParityImmOnlyModel))]
[XmlSerializable(typeof(DcParityBclCollectionsModel))]
[XmlSerializable(typeof(DcParityRequiredInitRecord))]
[XmlSerializable(typeof(DcParityPositionalRecord))]
public partial class DcParityContext : XmlSerializerContext;
