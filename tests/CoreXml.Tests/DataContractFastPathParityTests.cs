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
using Xunit;
using BclDataContractSerializer = System.Runtime.Serialization.DataContractSerializer;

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
        var references = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator))
        {
            if (seen.Add(path))
                references.Add(MetadataReference.CreateFromFile(path));
        }

        void AddAsm(System.Reflection.Assembly asm)
        {
            if (!string.IsNullOrEmpty(asm.Location) && seen.Add(asm.Location))
                references.Add(MetadataReference.CreateFromFile(asm.Location));
        }

        AddAsm(typeof(XmlSerializer).Assembly);
        AddAsm(typeof(DataContractAttribute).Assembly);
        AddAsm(typeof(ImmutableArray<>).Assembly);

        var compilation = CSharpCompilation.Create(
            "DcParityGenTest",
            [tree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new CoreXml.SourceGeneration.XmlSerializerGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation outCompilation, out System.Collections.Immutable.ImmutableArray<Diagnostic> genDiags);
        Assert.DoesNotContain(genDiags, d => d.Severity == DiagnosticSeverity.Error);

        var sb = new StringBuilder();
        foreach (SyntaxTree st in outCompilation.SyntaxTrees.Skip(1))
            sb.AppendLine(st.ToString());
        return ((CSharpCompilation)outCompilation, sb.ToString());
    }

    #region 1. DataContract Enums in SourceGen

    [Fact]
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
        Assert.Contains("public override bool TrySerialize(", generated, StringComparison.Ordinal);
        Assert.Contains("public override bool TryDeserialize(", generated, StringComparison.Ordinal);
        Assert.Contains("__xmlDcWriteEnum_", generated, StringComparison.Ordinal);
        Assert.Contains("__xmlDcTryParseEnum_", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("DataContractFastEnum", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Enum.Parse", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Enum.TryParse", generated, StringComparison.Ordinal);
    }

    [Fact]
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
        Assert.True(ctx.TrySerialize(typeof(DcParityEnumModel), sample, out byte[]? fastBytes));
        string xml = Encoding.UTF8.GetString(fastBytes!);
        Assert.Equal(xml, XmlSerializer.Serialize(sample, ctx));

        // Verify exact DataContract [Flags] wire format
        Assert.Contains("<FlagsGreedy>ReadWrite Execute</FlagsGreedy>", xml, StringComparison.Ordinal);
        Assert.Contains("<FlagsExactComposite>ReadWrite</FlagsExactComposite>", xml, StringComparison.Ordinal);
        Assert.Contains("<FlagsZeroNoMember />", xml, StringComparison.Ordinal);
        Assert.Contains("<FlagsZeroWithMember>None</FlagsZeroWithMember>", xml, StringComparison.Ordinal);
        Assert.Contains("<Selective>a&amp;b&lt;c&gt;\"'</Selective>", xml, StringComparison.Ordinal);
        Assert.Contains("<UnicodeSelective>café</UnicodeSelective>", xml, StringComparison.Ordinal);
        Assert.Contains("<UlongFlags>Low HighBit</UlongFlags>", xml, StringComparison.Ordinal);
        Assert.Contains("<UlongAll>AllMax</UlongAll>", xml, StringComparison.Ordinal);
        Assert.Contains("<SignedNeg>MinNeg</SignedNeg>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("<OmitDefaultZero", xml, StringComparison.Ordinal);
        Assert.Contains("<OmitDefaultNonZero>Green</OmitDefaultNonZero>", xml, StringComparison.Ordinal);
        Assert.Contains("<OmitNullableDefaultZero>Red</OmitNullableDefaultZero>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("<OmitNullableNull", xml, StringComparison.Ordinal);

        // Exact wire parity with Reflection DataContract mode
        string reflXml = XmlSerializer.Serialize(sample, reflOpts);
        Assert.Equal(reflXml, xml);

        // Fast-path read engagement
        Assert.True(ctx.TryDeserialize(typeof(DcParityEnumModel), fastBytes!, out object? rtObj));
        AssertEnumModelEqual(sample, Assert.IsType<DcParityEnumModel>(rtObj));

        // PipeWriter fast-path engagement
        var pipe = new Pipe();
        Assert.True(ctx.TrySerializeAsync(typeof(DcParityEnumModel), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask));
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
        Assert.True(ctx.TryDeserialize(typeof(DcParityBclEnumModel), Encoding.UTF8.GetBytes(bclXml), out object? fromBclObj));
        var fromBcl = Assert.IsType<DcParityBclEnumModel>(fromBclObj);
        Assert.Equal(bclSample.Selective, fromBcl.Selective);
        Assert.Equal(bclSample.FlagsGreedy, fromBcl.FlagsGreedy);
        Assert.Equal(bclSample.FlagsZeroNoMember, fromBcl.FlagsZeroNoMember);
        Assert.Equal(bclSample.UlongFlags, fromBcl.UlongFlags);
        Assert.Equal(bclSample.SignedNeg, fromBcl.SignedNeg);

        Assert.True(ctx.TrySerialize(typeof(DcParityBclEnumModel), bclSample, out byte[]? sgBclBytes));
        DcParityBclEnumModel bclFromSg = DeserializeWithBcl<DcParityBclEnumModel>(Encoding.UTF8.GetString(sgBclBytes!));
        Assert.Equal(bclSample.Selective, bclFromSg.Selective);
        Assert.Equal(bclSample.FlagsGreedy, bclFromSg.FlagsGreedy);
        Assert.Equal(bclSample.FlagsZeroNoMember, bclFromSg.FlagsZeroNoMember);
        Assert.Equal(bclSample.UlongFlags, bclFromSg.UlongFlags);
        Assert.Equal(bclSample.SignedNeg, bclFromSg.SignedNeg);
    }

    [Fact]
    public void DataContractSourceGen_Enums_InvalidValuesWhitespaceAndCustomConverter()
    {
        var ctx = DcParityContext.Default;

        // Invalid enum write throws XmlProcessingException (NOT InvalidOperationException)
        var badPlain = new DcParityBclEnumModel { Selective = DcParitySelectiveEnum.Excluded };
        Assert.Throws<XmlProcessingException>(() => ctx.TrySerialize(typeof(DcParityBclEnumModel), badPlain, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(badPlain, ctx));

        var badUnmapped = new DcParityBclEnumModel { Selective = (DcParitySelectiveEnum)999 };
        Assert.Throws<XmlProcessingException>(() => ctx.TrySerialize(typeof(DcParityBclEnumModel), badUnmapped, out _));

        var badFlags = new DcParityBclEnumModel { FlagsGreedy = (DcParityFlagsNoZero)0x80 };
        Assert.Throws<XmlProcessingException>(() => ctx.TrySerialize(typeof(DcParityBclEnumModel), badFlags, out _));

        // Read whitespace trimming + empty->0 iff [Flags]
        byte[] wsXml = Encoding.UTF8.GetBytes(
            "<DcParityBclEnumModel xmlns=\"urn:dc:parity\">" +
            "<Selective>  beta-v2\t\n</Selective>" +
            "<FlagsGreedy>\t Read \n  Execute  </FlagsGreedy>" +
            "<FlagsZeroNoMember>   </FlagsZeroNoMember>" +
            "<UlongFlags>  HighBit  </UlongFlags>" +
            "<SignedNeg> MinNeg </SignedNeg>" +
            "</DcParityBclEnumModel>");
        Assert.True(ctx.TryDeserialize(typeof(DcParityBclEnumModel), wsXml, out object? wsObj));
        var wsParsed = Assert.IsType<DcParityBclEnumModel>(wsObj);
        Assert.Equal(DcParitySelectiveEnum.Beta, wsParsed.Selective);
        Assert.Equal(DcParityFlagsNoZero.Read | DcParityFlagsNoZero.Execute, wsParsed.FlagsGreedy);
        Assert.Equal((DcParityFlagsNoZero)0, wsParsed.FlagsZeroNoMember);
        Assert.Equal(DcParityUlongFlags.HighBit, wsParsed.UlongFlags);
        Assert.Equal(DcParitySignedByteEnum.MinNeg, wsParsed.SignedNeg);

        // Empty non-flags enum declines fast read & throws XmlProcessingException
        byte[] emptyNonFlags = Encoding.UTF8.GetBytes(
            "<DcParityBclEnumModel xmlns=\"urn:dc:parity\"><Selective>   </Selective></DcParityBclEnumModel>");
        Assert.False(ctx.TryDeserialize(typeof(DcParityBclEnumModel), emptyNonFlags, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclEnumModel>(emptyNonFlags, ctx));

        // Unknown flags token declines fast read & throws XmlProcessingException
        byte[] badFlagToken = Encoding.UTF8.GetBytes(
            "<DcParityBclEnumModel xmlns=\"urn:dc:parity\"><FlagsGreedy>Read Bogus</FlagsGreedy></DcParityBclEnumModel>");
        Assert.False(ctx.TryDeserialize(typeof(DcParityBclEnumModel), badFlagToken, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclEnumModel>(badFlagToken, ctx));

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
        Assert.False(customCtx.TrySerialize(typeof(DcParityBclEnumModel), customVal, out _));
        string customXml = XmlSerializer.Serialize(customVal, customCtx);
        Assert.Contains("<Selective>CUSTOM-ALPHA</Selective>", customXml, StringComparison.Ordinal);
        Assert.False(customCtx.TryDeserialize(typeof(DcParityBclEnumModel), Encoding.UTF8.GetBytes(customXml), out _));
        Assert.Equal(DcParitySelectiveEnum.Alpha, XmlSerializer.Deserialize<DcParityBclEnumModel>(customXml, customCtx)!.Selective);
    }

    #endregion

    #region 2. DataContract DateTimeOffset (SourceGen + Reflection)

    [Fact]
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
        Assert.True(sgCtx.TrySerialize(typeof(DcParityDtoModel), sample, out byte[]? sgBytes));
        string sgXml = Encoding.UTF8.GetString(sgBytes!);
        Assert.DoesNotContain("<OmitDefaultZero", sgXml, StringComparison.Ordinal);
        Assert.Contains("<DateTime xmlns=\"http://schemas.datacontract.org/2004/07/System\">", sgXml, StringComparison.Ordinal);
        Assert.Contains("<OffsetMinutes xmlns=\"http://schemas.datacontract.org/2004/07/System\">-840</OffsetMinutes>", sgXml, StringComparison.Ordinal);
        Assert.Contains("<OffsetMinutes xmlns=\"http://schemas.datacontract.org/2004/07/System\">840</OffsetMinutes>", sgXml, StringComparison.Ordinal);
        Assert.True(sgCtx.TryDeserialize(typeof(DcParityDtoModel), sgBytes!, out object? sgRtObj));
        AssertDtoModelEqual(sample, Assert.IsType<DcParityDtoModel>(sgRtObj));

        // SourceGen PipeWriter fast path
        var sgPipe = new Pipe();
        Assert.True(sgCtx.TrySerializeAsync(typeof(DcParityDtoModel), sample, sgPipe.Writer, CancellationToken.None, out Task? sgPipeTask));
        await sgPipeTask!;
        await sgPipe.Writer.CompleteAsync();
        DcParityDtoModel? sgPipeRt = await XmlSerializer.DeserializeAsync<DcParityDtoModel>(sgPipe.Reader, sgCtx);
        await sgPipe.Reader.CompleteAsync();
        AssertDtoModelEqual(sample, sgPipeRt!);

        // Reflection fast write + read (loop 5x to cover BOTH interpreted AND compiled paths!)
        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(sample, typeof(DcParityDtoModel), reflOpts, rootInfo: null, out _));
        for (int i = 0; i < 5; i++)
        {
            byte[] reflBytes = XmlSerializer.SerializeToUtf8Bytes(sample, reflOpts);
            Assert.Equal(sgXml, Encoding.UTF8.GetString(reflBytes));
            Assert.True(ReflectionFastRead.TryDeserializeSpan(reflBytes.AsSpan(), typeof(DcParityDtoModel), reflOpts, rootInfo: null, out object? reflRtObj));
            AssertDtoModelEqual(sample, Assert.IsType<DcParityDtoModel>(reflRtObj));
        }

        // Reflection CoreXmlWriter + CoreXmlReader path
        using (var cwMs = new MemoryStream())
        {
            using (CoreXmlWriter cw = reflOpts.CreateCandidateWriter(cwMs))
                XmlSerializer.Serialize(cw, sample, reflOpts);
            string cwXml = Encoding.UTF8.GetString(cwMs.ToArray());
            Assert.Equal(sgXml, cwXml);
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
        Assert.True(sgCtx.TrySerialize(typeof(DcParitySystemNsDto), sysModel, out byte[]? sysSgBytes));
        string sysSgXml = Encoding.UTF8.GetString(sysSgBytes!);
        Assert.Contains("<DateTime>", sysSgXml, StringComparison.Ordinal);
        Assert.DoesNotContain("<DateTime xmlns=", sysSgXml, StringComparison.Ordinal);
        Assert.Contains("<OffsetMinutes>330</OffsetMinutes>", sysSgXml, StringComparison.Ordinal);
        Assert.DoesNotContain("<OffsetMinutes xmlns=", sysSgXml, StringComparison.Ordinal);
        Assert.True(sgCtx.TryDeserialize(typeof(DcParitySystemNsDto), sysSgBytes!, out object? sysSgRt));
        Assert.Equal(sysModel.Stamp, Assert.IsType<DcParitySystemNsDto>(sysSgRt).Stamp);

        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(sysModel, typeof(DcParitySystemNsDto), reflOpts, rootInfo: null, out _));
        for (int i = 0; i < 4; i++)
        {
            byte[] sysReflBytes = XmlSerializer.SerializeToUtf8Bytes(sysModel, reflOpts);
            Assert.Equal(sysSgXml, Encoding.UTF8.GetString(sysReflBytes));
            Assert.True(ReflectionFastRead.TryDeserializeSpan(sysReflBytes.AsSpan(), typeof(DcParitySystemNsDto), reflOpts, rootInfo: null, out object? sysReflRt));
            Assert.Equal(sysModel.Stamp, Assert.IsType<DcParitySystemNsDto>(sysReflRt).Stamp);
        }

        // Indented wire parity (SourceGen fast path == Reflection fast path == CoreXmlWriter)
        XmlSerializerOptions sgIndentedOpts = new() { WriteIndented = true };
        sgIndentedOpts.Converters.Add(DataContractDateTimeOffsetConverter.Instance);
        sgIndentedOpts.Converters.Add(DataContractNullableDateTimeOffsetConverter.Instance);
        var sgIndentedCtx = new DcParityContext(sgIndentedOpts);
        XmlSerializerOptions reflIndentedOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        reflIndentedOpts.WriteIndented = true;
        reflIndentedOpts.MakeReadOnly();

        Assert.True(sgIndentedCtx.TrySerialize(typeof(DcParitySystemNsDto), sysModel, out byte[]? sgIndSysBytes));
        string sgIndSysXml = Encoding.UTF8.GetString(sgIndSysBytes!);
        string reflIndSysXml = XmlSerializer.Serialize(sysModel, reflIndentedOpts);
        Assert.Equal(reflIndSysXml, sgIndSysXml);

        Assert.True(sgIndentedCtx.TrySerialize(typeof(DcParityDtoModel), sample, out byte[]? sgIndFullBytes));
        string sgIndFullXml = Encoding.UTF8.GetString(sgIndFullBytes!);
        for (int i = 0; i < 4; i++)
            Assert.Equal(sgIndFullXml, XmlSerializer.Serialize(sample, reflIndentedOpts));
        using (var cwMs = new MemoryStream())
        {
            using (CoreXmlWriter cw = reflIndentedOpts.CreateCandidateWriter(cwMs))
                XmlSerializer.Serialize(cw, sample, reflIndentedOpts);
            Assert.Equal(Encoding.UTF8.GetString(cwMs.ToArray()), sgIndFullXml);
        }

        // BCL DataContractSerializer interoperability (including BCL prefixed d2p1:DateTime)
        var bclDto = new DcParityBclDtoModel { Stamp = sample.PositiveFractional };
        string bclXml = SerializeWithBcl(bclDto);
        Assert.True(sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), Encoding.UTF8.GetBytes(bclXml), out object? fromBclSg));
        Assert.Equal(bclDto.Stamp, Assert.IsType<DcParityBclDtoModel>(fromBclSg).Stamp);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(Encoding.UTF8.GetBytes(bclXml), typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out object? fromBclRefl));
        Assert.Equal(bclDto.Stamp, Assert.IsType<DcParityBclDtoModel>(fromBclRefl).Stamp);

        Assert.True(sgCtx.TrySerialize(typeof(DcParityBclDtoModel), bclDto, out byte[]? sgBclBytes));
        Assert.Equal(bclDto.Stamp, DeserializeWithBcl<DcParityBclDtoModel>(Encoding.UTF8.GetString(sgBclBytes!)).Stamp);
    }

    [Fact]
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
            Assert.Contains("<DateTime>", rootXml, StringComparison.Ordinal);
            Assert.DoesNotContain("<DateTime xmlns=", rootXml, StringComparison.Ordinal);
            Assert.Contains("<OffsetMinutes>-240</OffsetMinutes>", rootXml, StringComparison.Ordinal);
            Assert.True(ReflectionFastRead.TryDeserializeSpan(rootBytes.AsSpan(), typeof(DateTimeOffset), reflOpts, rootInfo: null, out object? rootRt));
            Assert.Equal(dto, Assert.IsType<DateTimeOffset>(rootRt));

            DateTimeOffset? nullableVal = dto;
            byte[] nBytes = XmlSerializer.SerializeToUtf8Bytes(nullableVal, reflOpts);
            Assert.True(ReflectionFastRead.TryDeserializeSpan(nBytes.AsSpan(), typeof(DateTimeOffset?), reflOpts, rootInfo: null, out object? nRt));
            Assert.Equal(dto, Assert.IsType<DateTimeOffset>(nRt));

            DateTimeOffset? nullableNull = null;
            byte[] nullBytes = XmlSerializer.SerializeToUtf8Bytes(nullableNull, reflOpts);
            Assert.True(ReflectionFastRead.TryDeserializeSpan(nullBytes.AsSpan(), typeof(DateTimeOffset?), reflOpts, rootInfo: null, out object? nullRt));
            Assert.Null(nullRt);

            DateTimeOffset[] arr = [dto, new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.FromHours(3))];
            byte[] arrBytes = XmlSerializer.SerializeToUtf8Bytes(arr, reflOpts);
            Assert.True(ReflectionFastRead.TryDeserializeSpan(arrBytes.AsSpan(), typeof(DateTimeOffset[]), reflOpts, rootInfo: null, out object? arrRt));
            Assert.Equal(arr, Assert.IsType<DateTimeOffset[]>(arrRt));

            List<DateTimeOffset?> nList = [dto, null];
            byte[] nListBytes = XmlSerializer.SerializeToUtf8Bytes(nList, reflOpts);
            Assert.True(ReflectionFastRead.TryDeserializeSpan(nListBytes.AsSpan(), typeof(List<DateTimeOffset?>), reflOpts, rootInfo: null, out object? nListRt));
            Assert.Equal(nList, Assert.IsType<List<DateTimeOffset?>>(nListRt));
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
        Assert.True(sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), reversedAndUnknown, out object? sgRev));
        Assert.Equal(expectedReversed, Assert.IsType<DcParityBclDtoModel>(sgRev).Stamp);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(reversedAndUnknown, typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out object? reflRev));
        Assert.Equal(expectedReversed, Assert.IsType<DcParityBclDtoModel>(reflRev).Stamp);

        // 3. <DateTime> with numeric +02:00 offset declines fast read and succeeds via general converter
        byte[] numericOffsetDt = Encoding.UTF8.GetBytes(
            "<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp>" +
            "<DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T17:30:00+02:00</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\">-300</OffsetMinutes>" +
            "</Stamp></DcParityBclDtoModel>");
        Assert.False(sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), numericOffsetDt, out _));
        Assert.Equal(expectedReversed, XmlSerializer.Deserialize<DcParityBclDtoModel>(numericOffsetDt, sgCtx)!.Stamp);
        Assert.False(ReflectionFastRead.TryDeserializeSpan(numericOffsetDt, typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out _));
        Assert.Equal(expectedReversed, XmlSerializer.Deserialize<DcParityBclDtoModel>(numericOffsetDt, reflOpts)!.Stamp);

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
            Assert.False(sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), badBytes, out _));
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclDtoModel>(badBytes, sgCtx));
            Assert.False(ReflectionFastRead.TryDeserializeSpan(badBytes, typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out _));
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclDtoModel>(badBytes, reflOpts));
        }

        // 5. Unknown element inside DateTimeOffset bounded by MaxDepth (exceeding depth 64 declines & throws)
        var deepSb = new StringBuilder("<DcParityBclDtoModel xmlns=\"urn:dc:parity\"><Stamp>");
        for (int d = 0; d < 64; d++) deepSb.Append("<u").Append(d).Append('>');
        for (int d = 63; d >= 0; d--) deepSb.Append("</u").Append(d).Append('>');
        deepSb.Append("<DateTime xmlns=\"").Append(SystemDcNs).Append("\">2026-06-15T15:30:00Z</DateTime>")
              .Append("<OffsetMinutes xmlns=\"").Append(SystemDcNs).Append("\">0</OffsetMinutes></Stamp></DcParityBclDtoModel>");
        byte[] deepBytes = Encoding.UTF8.GetBytes(deepSb.ToString());
        Assert.False(sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), deepBytes, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclDtoModel>(deepBytes, sgCtx));
        Assert.False(ReflectionFastRead.TryDeserializeSpan(deepBytes, typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityBclDtoModel>(deepBytes, reflOpts));

        // 6. Reflection MaxDepth = 2 declines fast path for object containing DateTimeOffset (requires depth 3); MaxDepth = 3 engages
        XmlSerializerOptions depth2Opts = DataContractXmlTypeInfoResolver.CreateOptions();
        depth2Opts.MaxDepth = 2;
        depth2Opts.MakeReadOnly();
        var model = new DcParityBclDtoModel { Stamp = dto };
        Assert.False(ReflectionFastWrite.TryGetEligiblePlan(model, typeof(DcParityBclDtoModel), depth2Opts, rootInfo: null, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(model, depth2Opts));

        XmlSerializerOptions depth3Opts = DataContractXmlTypeInfoResolver.CreateOptions();
        depth3Opts.MaxDepth = 3;
        depth3Opts.MakeReadOnly();
        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(model, typeof(DcParityBclDtoModel), depth3Opts, rootInfo: null, out _));
        byte[] d3Bytes = XmlSerializer.SerializeToUtf8Bytes(model, depth3Opts);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(d3Bytes, typeof(DcParityBclDtoModel), depth3Opts, rootInfo: null, out object? d3Rt));
        Assert.Equal(dto, Assert.IsType<DcParityBclDtoModel>(d3Rt).Stamp);

        // 7. CoreWCF-style prefixed envelope XML read parity
        byte[] prefixedEnvelope = Encoding.UTF8.GetBytes(
            "<s:DcParityBclDtoModel xmlns:s=\"urn:dc:parity\" xmlns:sys=\"" + SystemDcNs + "\">" +
            "<s:Stamp><sys:DateTime>2026-06-15T15:30:00Z</sys:DateTime><sys:OffsetMinutes>-300</sys:OffsetMinutes></s:Stamp>" +
            "</s:DcParityBclDtoModel>");
        Assert.True(sgCtx.TryDeserialize(typeof(DcParityBclDtoModel), prefixedEnvelope, out object? pfxSg));
        Assert.Equal(expectedReversed, Assert.IsType<DcParityBclDtoModel>(pfxSg).Stamp);
        Assert.True(ReflectionFastRead.TryDeserializeSpan(prefixedEnvelope, typeof(DcParityBclDtoModel), reflOpts, rootInfo: null, out object? pfxRefl));
        Assert.Equal(expectedReversed, Assert.IsType<DcParityBclDtoModel>(pfxRefl).Stamp);
    }

    [Fact]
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
        Assert.Throws<XmlProcessingException>(() => WriteHelper(stamp, SystemDcNs, depth1, depth: 0));

        var depth2 = new XmlSerializerOptions { MaxDepth = 2 };
        Assert.Throws<XmlProcessingException>(() => WriteHelper(stamp, SystemDcNs, depth2, depth: 1));
        Assert.Throws<XmlProcessingException>(() => WriteHelper(stamp, SystemDcNs, depth2, depth: -1));

        // Exact valid boundary: MaxDepth = 2 at depth = 0 (outer element at depth 1, <DateTime>/<OffsetMinutes> at depth 2)
        string validSystem = WriteHelper(stamp, SystemDcNs, depth2, depth: 0);
        Assert.Equal("<DateTime>2026-06-15T15:30:00Z</DateTime><OffsetMinutes>-300</OffsetMinutes>", validSystem);

        string validOther = WriteHelper(stamp, "urn:dc:parity", depth2, depth: 0);
        Assert.Equal(
            "<DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\">-300</OffsetMinutes>",
            validOther);
    }

    [Fact]
    public void DataContractFastHelper_TryRead_RejectsNonNamespaceAttributesOnOuterAndInnerTags()
    {
        var expected = new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.FromHours(-5));

        static bool TryReadHelper(string xml, out DateTimeOffset parsed)
        {
            var r = new FastXmlReader(Encoding.UTF8.GetBytes(xml));
            ReadOnlySpan<byte> root = r.SkipRootOpenTag();
            Assert.False(root.IsEmpty);
            return DataContractFastHelper.TryReadDataContractDateTimeOffset(ref r, out parsed);
        }

        // Accepts xmlns / xmlns:p declarations on outer and inner tags
        Assert.True(TryReadHelper(
            "<Stamp xmlns=\"urn:dc:parity\">" +
            "<DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\">-300</OffsetMinutes>" +
            "</Stamp>",
            out DateTimeOffset okDefaultNs));
        Assert.Equal(expected, okDefaultNs);

        Assert.True(TryReadHelper(
            "<Stamp xmlns=\"urn:dc:parity\" xmlns:sys=\"" + SystemDcNs + "\">" +
            "<sys:DateTime>2026-06-15T15:30:00Z</sys:DateTime>" +
            "<sys:OffsetMinutes>-300</sys:OffsetMinutes>" +
            "</Stamp>",
            out DateTimeOffset okPrefixedNs));
        Assert.Equal(expected, okPrefixedNs);

        // Rejects non-namespace attributes on outer <Stamp> tag
        Assert.False(TryReadHelper(
            "<Stamp xmlns=\"urn:dc:parity\" extra=\"1\">" +
            "<DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\">-300</OffsetMinutes>" +
            "</Stamp>",
            out _));

        // Rejects non-namespace attributes on inner <DateTime> tag
        Assert.False(TryReadHelper(
            "<Stamp xmlns=\"urn:dc:parity\">" +
            "<DateTime xmlns=\"" + SystemDcNs + "\" extra=\"1\">2026-06-15T15:30:00Z</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\">-300</OffsetMinutes>" +
            "</Stamp>",
            out _));

        // Rejects non-namespace attributes on inner <OffsetMinutes> tag
        Assert.False(TryReadHelper(
            "<Stamp xmlns=\"urn:dc:parity\">" +
            "<DateTime xmlns=\"" + SystemDcNs + "\">2026-06-15T15:30:00Z</DateTime>" +
            "<OffsetMinutes xmlns=\"" + SystemDcNs + "\" extra=\"2\">-300</OffsetMinutes>" +
            "</Stamp>",
            out _));
    }

    #endregion

    #region 3. Extended Scalars in DataContract SourceGen

    [Fact]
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

        Assert.True(ctx.TrySerialize(typeof(DcParityExtendedScalarsModel), sample, out byte[]? fastBytes));
        string xml = Encoding.UTF8.GetString(fastBytes!);
        Assert.Equal(XmlSerializer.Serialize(sample, reflOpts), xml);
        Assert.Contains("<AbsUri>https://example.test/dc?a=1&amp;b=2</AbsUri>", xml, StringComparison.Ordinal);
        Assert.Contains("<EmptyUri />", xml, StringComparison.Ordinal);
        Assert.Contains("<EmptyHex />", xml, StringComparison.Ordinal);
        Assert.Contains("<EmptyMem />", xml, StringComparison.Ordinal);
        Assert.Contains("<EmptyRom />", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("<OmitDefaultDate", xml, StringComparison.Ordinal);
        Assert.Contains("<OmitDefaultI128>42</OmitDefaultI128>", xml, StringComparison.Ordinal);

        Assert.True(ctx.TryDeserialize(typeof(DcParityExtendedScalarsModel), fastBytes!, out object? rtObj));
        AssertExtendedScalarsEqual(sample, Assert.IsType<DcParityExtendedScalarsModel>(rtObj));

        // PipeWriter fast path engages for normal payload
        var pipe = new Pipe();
        Assert.True(ctx.TrySerializeAsync(typeof(DcParityExtendedScalarsModel), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask));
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
        Assert.False(ctx.TrySerializeAsync(typeof(DcParityExtendedScalarsModel), largeSample, largePipe.Writer, CancellationToken.None, out _));
        await XmlSerializer.SerializeAsync(largePipe.Writer, largeSample, ctx);
        await largePipe.Writer.CompleteAsync();
        DcParityExtendedScalarsModel? largeRt = await XmlSerializer.DeserializeAsync<DcParityExtendedScalarsModel>(largePipe.Reader, ctx);
        await largePipe.Reader.CompleteAsync();
        Assert.Equal(largeSample.AbsUri, largeRt!.AbsUri);
        Assert.Equal(1200, largeRt.Hex.Bytes.Length);
        Assert.Equal(2200, largeRt.Mem.Length);
    }

    #endregion

    #region 4. Set & Collection Containers + ImmutableArray<T> in DataContract SourceGen

    [Fact]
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

        Assert.True(ctx.TrySerialize(typeof(DcParityCollectionsModel), sample, out byte[]? fastBytes));
        string xml = Encoding.UTF8.GetString(fastBytes!);
        Assert.Equal(XmlSerializer.Serialize(sample, reflOpts), xml);
        Assert.Contains("<ImmEmpty />", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("<OmitDefaultImm", xml, StringComparison.Ordinal);

        Assert.True(ctx.TryDeserialize(typeof(DcParityCollectionsModel), fastBytes!, out object? rtObj));
        var rt = Assert.IsType<DcParityCollectionsModel>(rtObj);
        Assert.Equal(sample.HashTags.OrderBy(x => x, StringComparer.Ordinal), rt.HashTags!.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(sample.InterfaceSet.OrderBy(x => x), rt.InterfaceSet!.OrderBy(x => x));
        Assert.Equal(sample.ReadOnlySet.OrderBy(x => x, StringComparer.Ordinal), rt.ReadOnlySet!.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(2, rt.ObjCollection!.Count);
        Assert.Equal("k2", rt.ObjCollection[1].Key);
        Assert.False(rt.ImmScalars.IsDefault);
        Assert.Equal([1, 2, 3], rt.ImmScalars.ToArray());
        Assert.False(rt.ImmEmpty.IsDefault);
        Assert.Empty(rt.ImmEmpty);
        Assert.Single(rt.ImmNested);
        Assert.Equal("n1", rt.ImmNested[0].Key);
        Assert.Null(rt.NullableImmNull);
        Assert.True(rt.NullableImmSet.HasValue && !rt.NullableImmSet.Value.IsDefault);
        Assert.Equal([new DateOnly(2026, 3, 14)], rt.NullableImmSet.Value.ToArray());
        Assert.Equal([7, null, 9], rt.NullableIntList!);
        Assert.Contains(new DateOnly(2026, 1, 1), rt.NullableDateSet!);
        Assert.Contains((DateOnly?)null, rt.NullableDateSet!);
        Assert.Equal(2, rt.NullableDtoImm.Length);
        Assert.Equal(sample.NullableDtoImm[0], rt.NullableDtoImm[0]);
        Assert.Null(rt.NullableDtoImm[1]);

        // PipeWriter fast path engages for valid initialized ImmutableArray
        var pipe = new Pipe();
        Assert.True(ctx.TrySerializeAsync(typeof(DcParityCollectionsModel), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask));
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        DcParityCollectionsModel? pipeRt = await XmlSerializer.DeserializeAsync<DcParityCollectionsModel>(pipe.Reader, ctx);
        await pipe.Reader.CompleteAsync();
        Assert.Equal([1, 2, 3], pipeRt!.ImmScalars.ToArray());
        Assert.False(pipeRt.ImmEmpty.IsDefault);
        Assert.Empty(pipeRt.ImmEmpty);

        // default(ImmutableArray<T>) throws InvalidOperationException("Cannot serialize an uninitialized ImmutableArray.") — NEVER NullReferenceException!
        var uninit = new DcParityImmOnlyModel { Items = default };
        var ex1 = Assert.Throws<InvalidOperationException>(() => ctx.TrySerialize(typeof(DcParityImmOnlyModel), uninit, out _));
        Assert.Equal("Cannot serialize an uninitialized ImmutableArray.", ex1.Message);
        var ex2 = Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(uninit, ctx));
        Assert.Equal("Cannot serialize an uninitialized ImmutableArray.", ex2.Message);

        // PipeWriter with default(ImmutableArray<T>) declines sync TrySerializeAsync and faults async cleanly with InvalidOperationException (no NRE)
        var badPipe = new Pipe();
        Assert.False(ctx.TrySerializeAsync(typeof(DcParityImmOnlyModel), uninit, badPipe.Writer, CancellationToken.None, out _));
        await Assert.ThrowsAsync<InvalidOperationException>(() => XmlSerializer.SerializeAsync(badPipe.Writer, uninit, ctx));

        // xsi:nil="true" on non-nullable ImmutableArray<T> declines fast read and throws XmlProcessingException
        byte[] nilImm = Encoding.UTF8.GetBytes(
            "<DcParityImmOnlyModel xmlns=\"urn:dc:parity\" xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<Items i:nil=\"true\" />" +
            "</DcParityImmOnlyModel>");
        Assert.False(ctx.TryDeserialize(typeof(DcParityImmOnlyModel), nilImm, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityImmOnlyModel>(nilImm, ctx));

        // BCL DataContractSerializer interop for HashSet<T> & Collection<T>
        var bclCols = new DcParityBclCollectionsModel
        {
            Tags = new HashSet<string>(StringComparer.Ordinal) { "x", "y" },
            Leaves = new Collection<DcParityLeaf> { new() { Key = "a", Value = 5 } },
        };
        string bclXml = SerializeWithBcl(bclCols);
        Assert.True(ctx.TryDeserialize(typeof(DcParityBclCollectionsModel), Encoding.UTF8.GetBytes(bclXml), out object? bclRtObj));
        var bclRt = Assert.IsType<DcParityBclCollectionsModel>(bclRtObj);
        Assert.NotNull(bclRt.Tags);
        Assert.True(bclRt.Tags.SetEquals(bclCols.Tags));
        Assert.NotNull(bclRt.Leaves);
        Assert.Single(bclRt.Leaves);
        Assert.Equal("a", bclRt.Leaves[0].Key);

        Assert.True(ctx.TrySerialize(typeof(DcParityBclCollectionsModel), bclCols, out byte[]? sgBclColBytes));
        DcParityBclCollectionsModel bclFromSg = DeserializeWithBcl<DcParityBclCollectionsModel>(Encoding.UTF8.GetString(sgBclColBytes!));
        Assert.NotNull(bclFromSg.Tags);
        Assert.True(bclFromSg.Tags.SetEquals(bclCols.Tags));
        Assert.NotNull(bclFromSg.Leaves);
        Assert.Single(bclFromSg.Leaves);
        Assert.Equal(5, bclFromSg.Leaves[0].Value);
    }

    #endregion

    #region 5. init-only and required init in DataContract SourceGen

    [Fact]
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
        Assert.True(ctx.TrySerialize(typeof(DcParityRequiredInitRecord), rec, out byte[]? recBytes));
        Assert.Equal(XmlSerializer.Serialize(rec, reflOpts), Encoding.UTF8.GetString(recBytes!));
        Assert.True(ctx.TryDeserialize(typeof(DcParityRequiredInitRecord), recBytes!, out object? recRtObj));
        var recRt = Assert.IsType<DcParityRequiredInitRecord>(recRtObj);
        Assert.Equal("REC-7", recRt.Id);
        Assert.Equal(rec.Stamp, recRt.Stamp);
        Assert.Equal(rec.Flags, recRt.Flags);
        Assert.True(recRt.Tags!.SetEquals(rec.Tags));
        Assert.Equal([10, 20], recRt.ImmScores.ToArray());
        Assert.Equal("custom-note", recRt.Note);

        // Omitting optional Note preserves constructor/property initializer default ("default-note") — proving __xmlDcCtor ran!
        byte[] partialXml = Encoding.UTF8.GetBytes(
            "<DcParityRequiredInitRecord xmlns=\"urn:dc:parity\">" +
            "<Id>REC-8</Id>" +
            "</DcParityRequiredInitRecord>");
        Assert.True(ctx.TryDeserialize(typeof(DcParityRequiredInitRecord), partialXml, out object? partialObj));
        var partialRt = Assert.IsType<DcParityRequiredInitRecord>(partialObj);
        Assert.Equal("REC-8", partialRt.Id);
        Assert.Equal("default-note", partialRt.Note);

        // Missing [DataMember(IsRequired = true)] required init member declines fast read & throws XmlProcessingException
        byte[] missingReq = Encoding.UTF8.GetBytes(
            "<DcParityRequiredInitRecord xmlns=\"urn:dc:parity\"><Note>only-note</Note></DcParityRequiredInitRecord>");
        Assert.False(ctx.TryDeserialize(typeof(DcParityRequiredInitRecord), missingReq, out _));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<DcParityRequiredInitRecord>(missingReq, ctx));

        // 2. Positional record (no parameterless ctor -> GetUninitializedObject + __xmlDcSet on fast read)
        var pos = new DcParityPositionalRecord("P-1", 99);
        Assert.True(ctx.TrySerialize(typeof(DcParityPositionalRecord), pos, out byte[]? posBytes));
        Assert.True(ctx.TryDeserialize(typeof(DcParityPositionalRecord), posBytes!, out object? posRtObj));
        Assert.Equal(pos, Assert.IsType<DcParityPositionalRecord>(posRtObj));
    }

    #endregion

    private static void AssertEnumModelEqual(DcParityEnumModel expected, DcParityEnumModel actual)
    {
        Assert.Equal(expected.Plain, actual.Plain);
        Assert.Equal(expected.Selective, actual.Selective);
        Assert.Equal(expected.UnicodeSelective, actual.UnicodeSelective);
        Assert.Equal(expected.FlagsGreedy, actual.FlagsGreedy);
        Assert.Equal(expected.FlagsExactComposite, actual.FlagsExactComposite);
        Assert.Equal(expected.FlagsZeroNoMember, actual.FlagsZeroNoMember);
        Assert.Equal(expected.FlagsZeroWithMember, actual.FlagsZeroWithMember);
        Assert.Equal(expected.UlongFlags, actual.UlongFlags);
        Assert.Equal(expected.UlongAll, actual.UlongAll);
        Assert.Equal(expected.SignedNeg, actual.SignedNeg);
        Assert.Equal(expected.NullableEnumSet, actual.NullableEnumSet);
        Assert.Equal(expected.NullableEnumNull, actual.NullableEnumNull);
        Assert.Equal(expected.OmitDefaultZero, actual.OmitDefaultZero);
        Assert.Equal(expected.OmitDefaultNonZero, actual.OmitDefaultNonZero);
        Assert.Equal(expected.OmitNullableDefaultZero, actual.OmitNullableDefaultZero);
        Assert.Equal(expected.OmitNullableNull, actual.OmitNullableNull);
        Assert.Equal(expected.EnumArray, actual.EnumArray);
        Assert.Equal(expected.FlagsList, actual.FlagsList);
        Assert.True(expected.SelectiveSet!.SetEquals(actual.SelectiveSet!));
        Assert.Equal(expected.UlongImm.ToArray(), actual.UlongImm.ToArray());
        Assert.Equal(expected.NullableEnumList, actual.NullableEnumList);
    }

    private static void AssertDtoModelEqual(DcParityDtoModel expected, DcParityDtoModel actual)
    {
        Assert.Equal(expected.NegativeMax, actual.NegativeMax);
        Assert.Equal(expected.ZeroUtc, actual.ZeroUtc);
        Assert.Equal(expected.PositiveFractional, actual.PositiveFractional);
        Assert.Equal(expected.PositiveMax, actual.PositiveMax);
        Assert.Equal(expected.OptionalSet, actual.OptionalSet);
        Assert.Equal(expected.OptionalNull, actual.OptionalNull);
        Assert.Equal(expected.OmitDefaultZero, actual.OmitDefaultZero);
        Assert.Equal(expected.OmitDefaultNonZero, actual.OmitDefaultNonZero);
        Assert.Equal(expected.ArrayStamps, actual.ArrayStamps);
        Assert.Equal(expected.ListStamps, actual.ListStamps);
        Assert.Equal(expected.NullableListStamps, actual.NullableListStamps);
        Assert.True(expected.SetStamps!.SetEquals(actual.SetStamps!));
        Assert.Equal(expected.ImmStamps.ToArray(), actual.ImmStamps.ToArray());
    }

    private static void AssertExtendedScalarsEqual(DcParityExtendedScalarsModel expected, DcParityExtendedScalarsModel actual)
    {
        Assert.Equal(expected.Ch, actual.Ch);
        Assert.Equal(expected.HalfVal, actual.HalfVal);
        Assert.True(Half.IsNegative(actual.HalfNegZero) && actual.HalfNegZero == (Half)0f);
        Assert.True(Half.IsPositiveInfinity(actual.HalfPosInf));
        Assert.True(Half.IsNegativeInfinity(actual.HalfNegInf));
        Assert.True(Half.IsNaN(actual.HalfNaN));
        Assert.Equal(expected.I128, actual.I128);
        Assert.Equal(expected.U128, actual.U128);
        Assert.Equal(expected.Date, actual.Date);
        Assert.Equal(expected.Time, actual.Time);
        Assert.Equal(expected.AbsUri, actual.AbsUri);
        Assert.Equal(expected.EmptyUri, actual.EmptyUri);
        Assert.Equal(expected.NullUri, actual.NullUri);
        Assert.Equal(expected.Ver, actual.Ver);
        Assert.Equal(expected.NullVer, actual.NullVer);
        Assert.Equal(expected.Hex, actual.Hex);
        Assert.True(actual.EmptyHex.Bytes.IsEmpty);
        Assert.Equal(expected.NullableHexSet, actual.NullableHexSet);
        Assert.Null(actual.NullableHexNull);
        Assert.True(expected.Mem.Span.SequenceEqual(actual.Mem.Span));
        Assert.True(actual.EmptyMem.IsEmpty);
        Assert.Null(actual.NullableMemNull);
        Assert.True(expected.Rom.Span.SequenceEqual(actual.Rom.Span));
        Assert.True(actual.EmptyRom.IsEmpty);
        Assert.True(expected.NullableRomSet!.Value.Span.SequenceEqual(actual.NullableRomSet!.Value.Span));
        Assert.Equal(expected.OmitDefaultDate, actual.OmitDefaultDate);
        Assert.Equal(expected.OmitDefaultI128, actual.OmitDefaultI128);
        Assert.Equal(expected.HalfArray, actual.HalfArray);
        Assert.Equal(expected.DateList, actual.DateList);
        Assert.Equal(expected.NullableDateList, actual.NullableDateList);
        Assert.True(expected.TimeSet!.SetEquals(actual.TimeSet!));
        Assert.Equal(expected.I128Imm.ToArray(), actual.I128Imm.ToArray());
        Assert.Equal(expected.UriList, actual.UriList);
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
