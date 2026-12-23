using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

namespace CoreXml.Tests;

public sealed class CompiledFastPathBailoutTests
{
    public enum OrderStatus
    {
        Pending = 0,
        Active = 1,
        [XmlEnum("shipped-ok")]
        Shipped = 2,
        Cancelled = 3
    }

    public enum SmallByteEnum : byte
    {
        Zero = 0,
        One = 1,
        Two = 2
    }

    [Flags]
    public enum AccessFlags
    {
        None = 0,
        Read = 1,
        Write = 2
    }

    [DataContract(Name = "DcStatus", Namespace = "urn:dc-enum")]
    public enum DcOrderStatus
    {
        [EnumMember(Value = "NEW_ORDER")]
        New = 0,
        [EnumMember(Value = "DONE_ORDER")]
        Done = 1
    }

    [XmlRoot("AllPrimitives")]
    public sealed class AllPrimitivesModel
    {
        [XmlAttribute("attrStatus")]
        public OrderStatus AttrStatus { get; set; }

        public bool Flag { get; set; }
        public byte U8 { get; set; }
        public sbyte I8 { get; set; }
        public short I16 { get; set; }
        public ushort U16 { get; set; }
        public int I32 { get; set; }
        public uint U32 { get; set; }
        public long I64 { get; set; }
        public ulong U64 { get; set; }
        public float F32 { get; set; }
        public double F64 { get; set; }
        public decimal Dec { get; set; }
        public Guid Id { get; set; }
        public DateTime Timestamp { get; set; }
        public DateTimeOffset OffsetTimestamp { get; set; }
        public TimeSpan Duration { get; set; }
        public OrderStatus Status { get; set; }
        public SmallByteEnum Small { get; set; }

        public bool? OptFlag { get; set; }
        public byte? OptU8 { get; set; }
        public sbyte? OptI8 { get; set; }
        public short? OptI16 { get; set; }
        public ushort? OptU16 { get; set; }
        public int? OptI32 { get; set; }
        public uint? OptU32 { get; set; }
        public long? OptI64 { get; set; }
        public ulong? OptU64 { get; set; }
        public float? OptF32 { get; set; }
        public double? OptF64 { get; set; }
        public decimal? OptDec { get; set; }
        public Guid? OptId { get; set; }
        public DateTime? OptTimestamp { get; set; }
        public DateTimeOffset? OptOffsetTimestamp { get; set; }
        public TimeSpan? OptDuration { get; set; }
        public OrderStatus? OptStatus { get; set; }

        public ushort[]? U16Array { get; set; }
        public List<uint>? U32List { get; set; }
        public List<TimeSpan?>? Durations { get; set; }
        public List<OrderStatus>? Statuses { get; set; }
        public OrderStatus?[]? NullableStatuses { get; set; }
    }

    [XmlRoot("MixedItem", Namespace = "urn:child")]
    public sealed class MixedNsChild
    {
        [XmlAttribute("code")]
        public string? Code { get; set; }

        [XmlElement("Label", Namespace = "urn:child")]
        public string? Label { get; set; }

        [XmlElement("Amount", Namespace = "urn:leaf")]
        public decimal? Amount { get; set; }
    }

    [XmlRoot("MixedEnvelope")]
    public sealed class MixedNsEnvelope
    {
        [XmlElement("Title", Namespace = "urn:header")]
        public string? Title { get; set; }

        [XmlElement("Count", Namespace = "urn:header")]
        public int? Count { get; set; }

        [XmlElement("Primary", Namespace = "urn:child")]
        public MixedNsChild? Primary { get; set; }

        [XmlArray("Tags", Namespace = "urn:header")]
        [XmlArrayItem("Tag", Namespace = "urn:items")]
        public List<string?>? Tags { get; set; }

        [XmlArray("Scores", Namespace = "urn:header")]
        [XmlArrayItem("Score", Namespace = "urn:items")]
        public int?[]? Scores { get; set; }

        [XmlArray("Children", Namespace = "urn:header")]
        [XmlArrayItem("Entry", Namespace = "urn:child")]
        public List<MixedNsChild?>? Children { get; set; }
    }

    public sealed class FlagsModel
    {
        public AccessFlags Access { get; set; }
    }

    [DataContract(Name = "DcEnumModel", Namespace = "urn:dc-enum")]
    public sealed class DcEnumModel
    {
        [DataMember(Order = 1)]
        public DcOrderStatus Status { get; set; }
    }

    [DataContract(Name = "DcMixedOrder", Namespace = "http://schemas.datacontract.org/2004/07/Test")]
    public sealed class DcMixedOrder
    {
        [DataMember(Order = 1)]
        public int Id { get; set; }

        [DataMember(Order = 2)]
        public int? OptionalCount { get; set; }

        [DataMember(Order = 3)]
        public List<string>? Tags { get; set; }

        [DataMember(Order = 4)]
        public List<DcMixedLine>? Lines { get; set; }
    }

    [DataContract(Name = "DcMixedLine", Namespace = "http://schemas.datacontract.org/2004/07/Test")]
    public sealed class DcMixedLine
    {
        [DataMember(Order = 1)]
        public string? Sku { get; set; }

        [DataMember(Order = 2)]
        public short Qty { get; set; }
    }

    [Fact]
    public void AllPrimitivesNullablesAndEnums_CompileAndMatchGeneralSerializerAcrossConditions()
    {
        var populated = new AllPrimitivesModel
        {
            AttrStatus = OrderStatus.Shipped,
            Flag = true,
            U8 = 255,
            I8 = -128,
            I16 = -32768,
            U16 = 65535,
            I32 = -42,
            U32 = 4000000000u,
            I64 = -9000000000000L,
            U64 = 18000000000000000000UL,
            F32 = 3.25f,
            F64 = -123.456789,
            Dec = 99999.12345m,
            Id = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),
            Timestamp = new DateTime(2026, 6, 15, 13, 45, 30, DateTimeKind.Utc),
            OffsetTimestamp = new DateTimeOffset(2026, 6, 15, 13, 45, 30, TimeSpan.FromHours(-5)),
            Duration = -new TimeSpan(1, 2, 3, 4, 500),
            Status = OrderStatus.Shipped,
            Small = SmallByteEnum.Two,
            OptFlag = false,
            OptU8 = 0,
            OptI8 = -1,
            OptI16 = 123,
            OptU16 = 456,
            OptI32 = 0,
            OptU32 = 789u,
            OptI64 = -999L,
            OptU64 = 1000UL,
            OptF32 = 1.5f,
            OptF64 = 2.5,
            OptDec = 0m,
            OptId = Guid.Empty,
            OptTimestamp = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            OptOffsetTimestamp = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero),
            OptDuration = TimeSpan.Zero,
            OptStatus = OrderStatus.Active,
            U16Array = [1, 2, 65535],
            U32List = [0u, 42u, uint.MaxValue],
            Durations = [TimeSpan.Zero, null, TimeSpan.FromMinutes(90)],
            Statuses = [OrderStatus.Pending, OrderStatus.Shipped, OrderStatus.Cancelled],
            NullableStatuses = [OrderStatus.Active, null, OrderStatus.Shipped]
        };

        var mostlyNullAndDefault = new AllPrimitivesModel
        {
            AttrStatus = OrderStatus.Pending,
            Status = OrderStatus.Pending,
            Small = SmallByteEnum.Zero,
            OptI32 = null,
            OptStatus = null,
            U16Array = [],
            U32List = null,
            Durations = [],
            Statuses = [],
            NullableStatuses = null
        };

        XmlIgnoreCondition[] conditions =
        [
            XmlIgnoreCondition.Never,
            XmlIgnoreCondition.WhenWritingNull,
            XmlIgnoreCondition.WhenWritingDefault
        ];

        foreach (XmlIgnoreCondition cond in conditions)
        {
            var fastOpts = new XmlSerializerOptions { DefaultIgnoreCondition = cond };
            var generalOpts = new XmlSerializerOptions { DefaultIgnoreCondition = cond, IgnoreReferenceCycles = true };

            foreach (AllPrimitivesModel sample in new[] { populated, mostlyNullAndDefault })
            {
                byte[] expected = XmlSerializer.SerializeToUtf8Bytes(sample, generalOpts);

                // Run 4 iterations to cover cold interpreted + compiled DynamicMethod write & read.
                for (int iter = 0; iter < 4; iter++)
                {
                    byte[] actual = XmlSerializer.SerializeToUtf8Bytes(sample, fastOpts);
                    Assert.Equal(expected, actual);

                    AllPrimitivesModel? round = XmlSerializer.Deserialize<AllPrimitivesModel>(actual.AsSpan(), fastOpts);
                    Assert.NotNull(round);
                    Assert.Equal(sample.AttrStatus, round!.AttrStatus);
                    Assert.Equal(sample.Flag, round.Flag);
                    Assert.Equal(sample.U8, round.U8);
                    Assert.Equal(sample.I8, round.I8);
                    Assert.Equal(sample.I16, round.I16);
                    Assert.Equal(sample.U16, round.U16);
                    Assert.Equal(sample.I32, round.I32);
                    Assert.Equal(sample.U32, round.U32);
                    Assert.Equal(sample.I64, round.I64);
                    Assert.Equal(sample.U64, round.U64);
                    Assert.Equal(sample.F32, round.F32);
                    Assert.Equal(sample.F64, round.F64);
                    Assert.Equal(sample.Dec, round.Dec);
                    Assert.Equal(sample.Id, round.Id);
                    Assert.Equal(sample.Timestamp, round.Timestamp);
                    Assert.Equal(sample.OffsetTimestamp, round.OffsetTimestamp);
                    Assert.Equal(sample.Duration, round.Duration);
                    Assert.Equal(sample.Status, round.Status);
                    Assert.Equal(sample.Small, round.Small);
                    Assert.Equal(sample.OptFlag, round.OptFlag);
                    Assert.Equal(sample.OptU8, round.OptU8);
                    Assert.Equal(sample.OptI8, round.OptI8);
                    Assert.Equal(sample.OptI16, round.OptI16);
                    Assert.Equal(sample.OptU16, round.OptU16);
                    Assert.Equal(sample.OptI32, round.OptI32);
                    Assert.Equal(sample.OptU32, round.OptU32);
                    Assert.Equal(sample.OptI64, round.OptI64);
                    Assert.Equal(sample.OptU64, round.OptU64);
                    Assert.Equal(sample.OptF32, round.OptF32);
                    Assert.Equal(sample.OptF64, round.OptF64);
                    Assert.Equal(sample.OptDec, round.OptDec);
                    Assert.Equal(sample.OptId, round.OptId);
                    Assert.Equal(sample.OptTimestamp, round.OptTimestamp);
                    Assert.Equal(sample.OptOffsetTimestamp, round.OptOffsetTimestamp);
                    Assert.Equal(sample.OptDuration, round.OptDuration);
                    Assert.Equal(sample.OptStatus, round.OptStatus);
                    Assert.Equal(sample.U16Array, round.U16Array);
                    Assert.Equal(sample.U32List, round.U32List);
                    Assert.Equal(sample.Durations, round.Durations);
                    Assert.Equal(sample.Statuses, round.Statuses);
                    Assert.Equal(sample.NullableStatuses, round.NullableStatuses);
                }
            }

            XmlTypeInfo info = fastOpts.GetTypeInfo(typeof(AllPrimitivesModel));
            var writePlan = Assert.IsType<ReflectionFastWrite.FastWritePlan>(info.FastWritePlan);
            var readPlan = Assert.IsType<ReflectionFastRead.FastReadPlan>(info.FastReadPlan);
            Assert.NotNull(writePlan.CompiledBody);
            Assert.NotNull(readPlan.CompiledReader);
        }
    }

    [Fact]
    public void MixedNamespaces_CompileDynamicMethodAndMatchGeneralSerializer()
    {
        var populated = new MixedNsEnvelope
        {
            Title = "Invoice & Receipt",
            Count = 3,
            Primary = new MixedNsChild { Code = "P1", Label = "Main", Amount = 19.99m },
            Tags = ["alpha", "", null, "beta"],
            Scores = [10, null, 30],
            Children =
            [
                new MixedNsChild { Code = "C1", Label = "First", Amount = 1.5m },
                null,
                new MixedNsChild { Code = "C2", Label = null, Amount = null }
            ]
        };

        var nullsAndEmpty = new MixedNsEnvelope
        {
            Title = null,
            Count = null,
            Primary = null,
            Tags = [],
            Scores = null,
            Children = []
        };

        foreach (XmlIgnoreCondition cond in new[] { XmlIgnoreCondition.Never, XmlIgnoreCondition.WhenWritingNull, XmlIgnoreCondition.WhenWritingDefault })
        {
            var fastOpts = new XmlSerializerOptions { DefaultIgnoreCondition = cond };
            var generalOpts = new XmlSerializerOptions { DefaultIgnoreCondition = cond, IgnoreReferenceCycles = true };

            foreach (MixedNsEnvelope sample in new[] { populated, nullsAndEmpty })
            {
                byte[] expected = XmlSerializer.SerializeToUtf8Bytes(sample, generalOpts);
                for (int i = 0; i < 4; i++)
                {
                    byte[] actual = XmlSerializer.SerializeToUtf8Bytes(sample, fastOpts);
                    Assert.Equal(expected, actual);

                    MixedNsEnvelope? round = XmlSerializer.Deserialize<MixedNsEnvelope>(actual.AsSpan(), fastOpts);
                    Assert.NotNull(round);
                    Assert.Equal(sample.Title, round!.Title);
                    Assert.Equal(sample.Count, round.Count);
                    Assert.Equal(sample.Primary?.Code, round.Primary?.Code);
                    Assert.Equal(sample.Primary?.Label, round.Primary?.Label);
                    Assert.Equal(sample.Primary?.Amount, round.Primary?.Amount);
                    Assert.Equal(sample.Tags, round.Tags);
                    Assert.Equal(sample.Scores, round.Scores);
                    Assert.Equal(sample.Children?.Count, round.Children?.Count);
                }
            }

            XmlTypeInfo envInfo = fastOpts.GetTypeInfo(typeof(MixedNsEnvelope));
            var envPlan = Assert.IsType<ReflectionFastWrite.FastWritePlan>(envInfo.FastWritePlan);
            Assert.NotNull(envPlan.CompiledBody);
            ReflectionFastWrite.FastWritePlan[] childPlans = envPlan.ChildPlans.Where(cp => cp is not null).Select(cp => cp!).ToArray();
            Assert.NotEmpty(childPlans);
            Assert.All(childPlans, cp => Assert.NotNull(cp.CompiledBody));
        }
    }

    [Fact]
    public void DataContractMixedNamespacesAndNullables_CompileDynamicMethodAndRoundTrip()
    {
        XmlSerializerOptions dcFast = DataContractXmlTypeInfoResolver.CreateOptions();
        XmlSerializerOptions dcGeneral = DataContractXmlTypeInfoResolver.CreateOptions();
        dcGeneral.RespectNullableAnnotations = true;

        var order = new DcMixedOrder
        {
            Id = 77,
            OptionalCount = 5,
            Tags = ["urgent", "priority"],
            Lines =
            [
                new DcMixedLine { Sku = "A-1", Qty = 2 },
                new DcMixedLine { Sku = "B-2", Qty = 10 }
            ]
        };

        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(order, dcGeneral);
        for (int i = 0; i < 4; i++)
        {
            byte[] actual = XmlSerializer.SerializeToUtf8Bytes(order, dcFast);
            Assert.Equal(expected, actual);

            DcMixedOrder? round = XmlSerializer.Deserialize<DcMixedOrder>(actual.AsSpan(), dcFast);
            Assert.NotNull(round);
            Assert.Equal(77, round!.Id);
            Assert.Equal(5, round.OptionalCount);
            Assert.Equal(order.Tags, round.Tags);
            Assert.Equal(2, round.Lines?.Count);
            Assert.Equal("B-2", round.Lines![1].Sku);
            Assert.Equal((short)10, round.Lines[1].Qty);
        }

        XmlTypeInfo info = dcFast.GetTypeInfo(typeof(DcMixedOrder));
        var writePlan = Assert.IsType<ReflectionFastWrite.FastWritePlan>(info.FastWritePlan);
        var readPlan = Assert.IsType<ReflectionFastRead.FastReadPlan>(info.FastReadPlan);
        Assert.NotNull(writePlan.CompiledBody);
        Assert.NotNull(readPlan.CompiledReader);
    }

    [Fact]
    public void EnumEdgeCases_UndefinedFlagsWhitespaceAndDataContractConverter_PreserveExactParity()
    {
        // 1. Undefined enum value throws InvalidOperationException on both cold & compiled fast write.
        var bad = new AllPrimitivesModel { Status = (OrderStatus)999 };
        var opts = new XmlSerializerOptions();
        // Warm up compiled path first
        for (int i = 0; i < 3; i++)
            _ = XmlSerializer.SerializeToUtf8Bytes(new AllPrimitivesModel(), opts);
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.SerializeToUtf8Bytes(bad, opts));

        // 2. Whitespace-padded enum read MUST reject (exact member name, no trimming for non-Flags).
        byte[] paddedEnum = Encoding.UTF8.GetBytes("<AllPrimitives><Status> Active </Status></AllPrimitives>");
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<AllPrimitivesModel>(paddedEnum.AsSpan(), opts));

        // 3. Invalid unsigned integer with leading '+' MUST reject.
        byte[] plusUint = Encoding.UTF8.GetBytes("<AllPrimitives><U32>+5</U32></AllPrimitives>");
        Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<AllPrimitivesModel>(plusUint.AsSpan(), opts));

        // 4. Empty non-nil nullable value type MUST reject.
        byte[] emptyNullable = Encoding.UTF8.GetBytes("<AllPrimitives><OptI32 /></AllPrimitives>");
        Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<AllPrimitivesModel>(emptyNullable.AsSpan(), opts));

        // 5. [Flags] enum still works via general path fallback.
        var flags = new FlagsModel { Access = AccessFlags.Read | AccessFlags.Write };
        string flagsXml = XmlSerializer.Serialize(flags);
        Assert.Contains("Read Write", flagsXml);
        Assert.Equal(flags.Access, XmlSerializer.Deserialize<FlagsModel>(flagsXml)!.Access);

        // 6. DataContract [EnumMember] respects DataContractEnumConverterFactory (declines fast path).
        XmlSerializerOptions dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var dcModel = new DcEnumModel { Status = DcOrderStatus.Done };
        byte[] dcBytes = XmlSerializer.SerializeToUtf8Bytes(dcModel, dcOpts);
        Assert.Contains("DONE_ORDER", Encoding.UTF8.GetString(dcBytes));
        DcEnumModel? dcRound = XmlSerializer.Deserialize<DcEnumModel>(dcBytes.AsSpan(), dcOpts);
        Assert.Equal(DcOrderStatus.Done, dcRound!.Status);
    }
}
