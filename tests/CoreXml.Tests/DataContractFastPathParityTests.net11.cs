using System.Collections.Immutable;
using System.Globalization;
using System.IO.Pipelines;
using System.Numerics;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Tests;

public sealed partial class DataContractFastPathParityTests
{
    [Fact]
    public async Task DataContractSourceGen_Net11ExtendedNumerics_FastPathFullParity()
    {
        var ctx = DcParityNet11Context.Default;
        XmlSerializerOptions reflOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        reflOpts.MakeReadOnly();

        var sample = new DcParityNet11NumericsModel
        {
            Bf = (BFloat16)2.5f,
            BfNegZero = (BFloat16)(-0.0f),
            BfPosInf = BFloat16.PositiveInfinity,
            BfNaN = BFloat16.NaN,
            D32 = Decimal32.Parse("12.34", CultureInfo.InvariantCulture),
            D64 = Decimal64.Parse("-98765.125", CultureInfo.InvariantCulture),
            D128 = Decimal128.Parse("98765432109876543210.000125", CultureInfo.InvariantCulture),
            NullableBfSet = (BFloat16)(-1.5f),
            NullableD128Null = null,
            OmitDefaultD32 = default,
            OmitDefaultD64 = Decimal64.Parse("7.5", CultureInfo.InvariantCulture),
            BfArray = [(BFloat16)0.5f, BFloat16.NegativeInfinity, BFloat16.NaN],
            D32Set = [Decimal32.Parse("1.5", CultureInfo.InvariantCulture), Decimal32.Parse("2.5", CultureInfo.InvariantCulture)],
            D128Imm = [Decimal128.NegativeZero, Decimal128.PositiveInfinity],
            NullableD64List = [Decimal64.Parse("3.25", CultureInfo.InvariantCulture), null],
        };

        Assert.True(ctx.TrySerialize(typeof(DcParityNet11NumericsModel), sample, out byte[]? fastBytes));
        string xml = Encoding.UTF8.GetString(fastBytes!);
        Assert.Equal(XmlSerializer.Serialize(sample, reflOpts), xml);
        Assert.DoesNotContain("<OmitDefaultD32", xml, StringComparison.Ordinal);
        Assert.Contains("<OmitDefaultD64>7.5</OmitDefaultD64>", xml, StringComparison.Ordinal);

        Assert.True(ctx.TryDeserialize(typeof(DcParityNet11NumericsModel), fastBytes!, out object? rtObj));
        AssertNet11NumericsEqual(sample, Assert.IsType<DcParityNet11NumericsModel>(rtObj));

        // PipeWriter fast path engagement
        var pipe = new Pipe();
        Assert.True(ctx.TrySerializeAsync(typeof(DcParityNet11NumericsModel), sample, pipe.Writer, CancellationToken.None, out Task? pipeTask));
        await pipeTask!;
        await pipe.Writer.CompleteAsync();
        DcParityNet11NumericsModel? pipeRt = await XmlSerializer.DeserializeAsync<DcParityNet11NumericsModel>(pipe.Reader, ctx);
        await pipe.Reader.CompleteAsync();
        AssertNet11NumericsEqual(sample, pipeRt!);
    }

    private static void AssertNet11NumericsEqual(DcParityNet11NumericsModel expected, DcParityNet11NumericsModel actual)
    {
        Assert.Equal(expected.Bf, actual.Bf);
        Assert.True(BFloat16.IsNegative(actual.BfNegZero) && actual.BfNegZero == (BFloat16)0f);
        Assert.True(BFloat16.IsPositiveInfinity(actual.BfPosInf));
        Assert.True(BFloat16.IsNaN(actual.BfNaN));
        Assert.Equal(expected.D32, actual.D32);
        Assert.Equal(expected.D64, actual.D64);
        Assert.Equal(expected.D128, actual.D128);
        Assert.Equal(expected.NullableBfSet, actual.NullableBfSet);
        Assert.Null(actual.NullableD128Null);
        Assert.Equal(expected.OmitDefaultD32, actual.OmitDefaultD32);
        Assert.Equal(expected.OmitDefaultD64, actual.OmitDefaultD64);
        Assert.Equal(3, actual.BfArray!.Length);
        Assert.Equal((BFloat16)0.5f, actual.BfArray[0]);
        Assert.True(BFloat16.IsNegativeInfinity(actual.BfArray[1]));
        Assert.True(BFloat16.IsNaN(actual.BfArray[2]));
        Assert.True(expected.D32Set!.SetEquals(actual.D32Set!));
        Assert.Equal(2, actual.D128Imm.Length);
        Assert.True(Decimal128.IsNegative(actual.D128Imm[0]) && actual.D128Imm[0] == Decimal128.Zero);
        Assert.True(Decimal128.IsPositiveInfinity(actual.D128Imm[1]));
        Assert.Equal(expected.NullableD64List, actual.NullableD64List);
    }
}

[DataContract(Namespace = "urn:dc:parity:net11")]
public sealed class DcParityNet11NumericsModel
{
    [DataMember(Order = 0)] public BFloat16 Bf { get; set; }
    [DataMember(Order = 1)] public BFloat16 BfNegZero { get; set; }
    [DataMember(Order = 2)] public BFloat16 BfPosInf { get; set; }
    [DataMember(Order = 3)] public BFloat16 BfNaN { get; set; }
    [DataMember(Order = 4)] public Decimal32 D32 { get; set; }
    [DataMember(Order = 5)] public Decimal64 D64 { get; set; }
    [DataMember(Order = 6)] public Decimal128 D128 { get; set; }
    [DataMember(Order = 7)] public BFloat16? NullableBfSet { get; set; }
    [DataMember(Order = 8)] public Decimal128? NullableD128Null { get; set; }
    [DataMember(Order = 9, EmitDefaultValue = false)] public Decimal32 OmitDefaultD32 { get; set; }
    [DataMember(Order = 10, EmitDefaultValue = false)] public Decimal64 OmitDefaultD64 { get; set; }
    [DataMember(Order = 11)] public BFloat16[]? BfArray { get; set; }
    [DataMember(Order = 12)] public HashSet<Decimal32>? D32Set { get; set; }
    [DataMember(Order = 13)] public ImmutableArray<Decimal128> D128Imm { get; set; } = ImmutableArray<Decimal128>.Empty;
    [DataMember(Order = 14)] public List<Decimal64?>? NullableD64List { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(DcParityNet11NumericsModel))]
public partial class DcParityNet11Context : XmlSerializerContext;
