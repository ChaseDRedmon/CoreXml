using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// --- Models & Enums for Issue #1348 (SourceGen direct UTF-8 fast-path for [Flags], wide, ulong, non-ASCII/escaped enums) ---

[Flags]
public enum SgSByteFlags : sbyte
{
    Neg = -2,
    One = 1,
}

[Flags]
public enum SgByteFlags : byte
{
    Low = 1,
    High = 128,
}

[Flags]
public enum SgShortFlags : short
{
    Neg = -4,
    Two = 2,
    One = 1,
}

[Flags]
public enum SgUShortFlags : ushort
{
    A = 1,
    Top = 0x8000,
}

[Flags]
public enum SgUIntFlags : uint
{
    Low = 1,
    HighBit = 0x8000_0000U,
}

[Flags]
public enum SgLongFlags : long
{
    One = 1L,
    MinBit = long.MinValue,
}

public enum SgSafeUlongEnum : ulong
{
    Zero = 0UL,
    Small = 42UL,
    MaxSafe = long.MaxValue,
}

[Flags]
public enum SgSafeUlongFlags : ulong
{
    Bit0 = 1UL,
    Bit1 = 2UL,
    Bit62 = 1UL << 62,
    ExactComposite = 3UL,
}

[Flags]
public enum SgOversizedUlongFlags : ulong
{
    Lo = 1UL,
    Hi = 1UL << 63,
}

public enum SgSpecialWireEnum
{
    [XmlEnum("")]
    EmptyNonZero = 5,
    [XmlEnum("a&b<c>d\"e'f\\g")]
    XmlSpecial = 1,
    [XmlEnum("line1\r\nline2\ttab")]
    Controls = 2,
    [XmlEnum("café-日本語-Ελληνικά-🔥🚀")]
    NonAsciiEmoji = 3,
    [XmlEnum("]]>cdata-end")]
    CdataEnd = 4,
    [XmlEnum(" padded space ")]
    PaddedSpace = 8,
    [XmlEnum("long_wire_name_exceeding_sixty_four_characters_0123456789_abcdefghijklmnopqrstuvwxyz_end")]
    LongName = 6,
    [XmlEnum("very_long_wire_name_0000000000111111111122222222223333333333444444444455555555556666666666777777777788888888889999999999aaaaaaaaaabbbbbbbbbbccccccccccddddddddddeeeeeeeeeeffffffffffgggggggggghhhhhhhhhhiiiiiiiiii_café_🔥_end_beyond_256_bytes_padding_xyz_1234567890")]
    VeryLongName = 7,
}

[Flags]
public enum SgSpecialFlagsEnum
{
    [XmlEnum("café&tea")]
    Cafe = 1,
    [XmlEnum("日本語\"quoted\"")]
    CjkQuote = 2,
    [XmlEnum("🔥<tag>")]
    FireTag = 4,
    [XmlEnum("plain>end")]
    PlainEnd = 8,
}

public enum SgEmptyMemberEnum
{
}

[Flags]
public enum SgEmptyFlagsEnum
{
}

// 300-member wide ordinary enum (>256 members)
public enum SgWideOrdinaryEnum
{
    M000 = 0, M001, M002, M003, M004, M005, M006, M007, M008, M009,
    M010, M011, M012, M013, M014, M015, M016, M017, M018, M019,
    M020, M021, M022, M023, M024, M025, M026, M027, M028, M029,
    M030, M031, M032, M033, M034, M035, M036, M037, M038, M039,
    M040, M041, M042, M043, M044, M045, M046, M047, M048, M049,
    M050, M051, M052, M053, M054, M055, M056, M057, M058, M059,
    M060, M061, M062, M063, M064, M065, M066, M067, M068, M069,
    M070, M071, M072, M073, M074, M075, M076, M077, M078, M079,
    M080, M081, M082, M083, M084, M085, M086, M087, M088, M089,
    M090, M091, M092, M093, M094, M095, M096, M097, M098, M099,
    M100, M101, M102, M103, M104, M105, M106, M107, M108, M109,
    M110, M111, M112, M113, M114, M115, M116, M117, M118, M119,
    M120, M121, M122, M123, M124, M125, M126, M127, M128, M129,
    M130, M131, M132, M133, M134, M135, M136, M137, M138, M139,
    M140, M141, M142, M143, M144, M145, M146, M147, M148, M149,
    M150, M151, M152, M153, M154, M155, M156, M157, M158, M159,
    M160, M161, M162, M163, M164, M165, M166, M167, M168, M169,
    M170, M171, M172, M173, M174, M175, M176, M177, M178, M179,
    M180, M181, M182, M183, M184, M185, M186, M187, M188, M189,
    M190, M191, M192, M193, M194, M195, M196, M197, M198, M199,
    M200, M201, M202, M203, M204, M205, M206, M207, M208, M209,
    M210, M211, M212, M213, M214, M215, M216, M217, M218, M219,
    M220, M221, M222, M223, M224, M225, M226, M227, M228, M229,
    M230, M231, M232, M233, M234, M235, M236, M237, M238, M239,
    M240, M241, M242, M243, M244, M245, M246, M247, M248, M249,
    M250, M251, M252, M253, M254, M255, M256, M257, M258, M259,
    M260, M261, M262, M263, M264, M265, M266, M267, M268, M269,
    M270, M271, M272, M273, M274, M275, M276, M277, M278, M279,
    M280, M281, M282, M283, M284, M285, M286, M287, M288, M289,
    M290, M291, M292, M293, M294, M295, M296, M297, M298, M299,
}

// 300-member wide [Flags] enum (>256 members: 60 single-bit flags + 240 composites/aliases)
[Flags]
public enum SgWideFlagsEnum : ulong
{
    F00 = 1UL << 0, F01 = 1UL << 1, F02 = 1UL << 2, F03 = 1UL << 3, F04 = 1UL << 4,
    F05 = 1UL << 5, F06 = 1UL << 6, F07 = 1UL << 7, F08 = 1UL << 8, F09 = 1UL << 9,
    F10 = 1UL << 10, F11 = 1UL << 11, F12 = 1UL << 12, F13 = 1UL << 13, F14 = 1UL << 14,
    F15 = 1UL << 15, F16 = 1UL << 16, F17 = 1UL << 17, F18 = 1UL << 18, F19 = 1UL << 19,
    F20 = 1UL << 20, F21 = 1UL << 21, F22 = 1UL << 22, F23 = 1UL << 23, F24 = 1UL << 24,
    F25 = 1UL << 25, F26 = 1UL << 26, F27 = 1UL << 27, F28 = 1UL << 28, F29 = 1UL << 29,
    F30 = 1UL << 30, F31 = 1UL << 31, F32 = 1UL << 32, F33 = 1UL << 33, F34 = 1UL << 34,
    F35 = 1UL << 35, F36 = 1UL << 36, F37 = 1UL << 37, F38 = 1UL << 38, F39 = 1UL << 39,
    F40 = 1UL << 40, F41 = 1UL << 41, F42 = 1UL << 42, F43 = 1UL << 43, F44 = 1UL << 44,
    F45 = 1UL << 45, F46 = 1UL << 46, F47 = 1UL << 47, F48 = 1UL << 48, F49 = 1UL << 49,
    F50 = 1UL << 50, F51 = 1UL << 51, F52 = 1UL << 52, F53 = 1UL << 53, F54 = 1UL << 54,
    F55 = 1UL << 55, F56 = 1UL << 56, F57 = 1UL << 57, F58 = 1UL << 58, F59 = 1UL << 59,

    C000 = F00 | F01, C001 = F01 | F02, C002 = F02 | F03, C003 = F03 | F04, C004 = F04 | F05,
    C005 = F05 | F06, C006 = F06 | F07, C007 = F07 | F08, C008 = F08 | F09, C009 = F09 | F10,
    C010 = F10 | F11, C011 = F11 | F12, C012 = F12 | F13, C013 = F13 | F14, C014 = F14 | F15,
    C015 = F15 | F16, C016 = F16 | F17, C017 = F17 | F18, C018 = F18 | F19, C019 = F19 | F20,
    C020 = F20 | F21, C021 = F21 | F22, C022 = F22 | F23, C023 = F23 | F24, C024 = F24 | F25,
    C025 = F25 | F26, C026 = F26 | F27, C027 = F27 | F28, C028 = F28 | F29, C029 = F29 | F30,
    C030 = F30 | F31, C031 = F31 | F32, C032 = F32 | F33, C033 = F33 | F34, C034 = F34 | F35,
    C035 = F35 | F36, C036 = F36 | F37, C037 = F37 | F38, C038 = F38 | F39, C039 = F39 | F40,
    C040 = F40 | F41, C041 = F41 | F42, C042 = F42 | F43, C043 = F43 | F44, C044 = F44 | F45,
    C045 = F45 | F46, C046 = F46 | F47, C047 = F47 | F48, C048 = F48 | F49, C049 = F49 | F50,
    C050 = F50 | F51, C051 = F51 | F52, C052 = F52 | F53, C053 = F53 | F54, C054 = F54 | F55,
    C055 = F55 | F56, C056 = F56 | F57, C057 = F57 | F58, C058 = F58 | F59, C059 = F00 | F59,

    A000 = F00, A001 = F01, A002 = F02, A003 = F03, A004 = F04,
    A005 = F05, A006 = F06, A007 = F07, A008 = F08, A009 = F09,
    A010 = F10, A011 = F11, A012 = F12, A013 = F13, A014 = F14,
    A015 = F15, A016 = F16, A017 = F17, A018 = F18, A019 = F19,
    A020 = F20, A021 = F21, A022 = F22, A023 = F23, A024 = F24,
    A025 = F25, A026 = F26, A027 = F27, A028 = F28, A029 = F29,
    A030 = F30, A031 = F31, A032 = F32, A033 = F33, A034 = F34,
    A035 = F35, A036 = F36, A037 = F37, A038 = F38, A039 = F39,
    A040 = F40, A041 = F41, A042 = F42, A043 = F43, A044 = F44,
    A045 = F45, A046 = F46, A047 = F47, A048 = F48, A049 = F49,
    A050 = F50, A051 = F51, A052 = F52, A053 = F53, A054 = F54,
    A055 = F55, A056 = F56, A057 = F57, A058 = F58, A059 = F59,

    G000 = F00 | F02, G001 = F01 | F03, G002 = F02 | F04, G003 = F03 | F05, G004 = F04 | F06,
    G005 = F05 | F07, G006 = F06 | F08, G007 = F07 | F09, G008 = F08 | F10, G009 = F09 | F11,
    G010 = F10 | F12, G011 = F11 | F13, G012 = F12 | F14, G013 = F13 | F15, G014 = F14 | F16,
    G015 = F15 | F17, G016 = F16 | F18, G017 = F17 | F19, G018 = F18 | F20, G019 = F19 | F21,
    G020 = F20 | F22, G021 = F21 | F23, G022 = F22 | F24, G023 = F23 | F25, G024 = F24 | F26,
    G025 = F25 | F27, G026 = F26 | F28, G027 = F27 | F29, G028 = F28 | F30, G029 = F29 | F31,
    G030 = F30 | F32, G031 = F31 | F33, G032 = F32 | F34, G033 = F33 | F35, G034 = F34 | F36,
    G035 = F35 | F37, G036 = F36 | F38, G037 = F37 | F39, G038 = F38 | F40, G039 = F39 | F41,
    G040 = F40 | F42, G041 = F41 | F43, G042 = F42 | F44, G043 = F43 | F45, G044 = F44 | F46,
    G045 = F45 | F47, G046 = F46 | F48, G047 = F47 | F49, G048 = F48 | F50, G049 = F49 | F51,
    G050 = F50 | F52, G051 = F51 | F53, G052 = F52 | F54, G053 = F53 | F55, G054 = F54 | F56,
    G055 = F55 | F57, G056 = F56 | F58, G057 = F57 | F59, G058 = F00 | F03, G059 = F01 | F04,

    H000 = F00 | F04, H001 = F01 | F05, H002 = F02 | F06, H003 = F03 | F07, H004 = F04 | F08,
    H005 = F05 | F09, H006 = F06 | F10, H007 = F07 | F11, H008 = F08 | F12, H009 = F09 | F13,
    H010 = F10 | F14, H011 = F11 | F15, H012 = F12 | F16, H013 = F13 | F17, H014 = F14 | F18,
    H015 = F15 | F19, H016 = F16 | F20, H017 = F17 | F21, H018 = F18 | F22, H019 = F19 | F23,
    H020 = F20 | F24, H021 = F21 | F25, H022 = F22 | F26, H023 = F23 | F27, H024 = F24 | F28,
    H025 = F25 | F29, H026 = F26 | F30, H027 = F27 | F31, H028 = F28 | F32, H029 = F29 | F33,
    H030 = F30 | F34, H031 = F31 | F35, H032 = F32 | F36, H033 = F33 | F37, H034 = F34 | F38,
    H035 = F35 | F39, H036 = F36 | F40, H037 = F37 | F41, H038 = F38 | F42, H039 = F39 | F43,
    H040 = F40 | F44, H041 = F41 | F45, H042 = F42 | F46, H043 = F43 | F47, H044 = F44 | F48,
    H045 = F45 | F49, H046 = F46 | F50, H047 = F47 | F51, H048 = F48 | F52, H049 = F49 | F53,
    H050 = F50 | F54, H051 = F51 | F55, H052 = F52 | F56, H053 = F53 | F57, H054 = F54 | F58,
    H055 = F55 | F59, H056 = F00 | F05, H057 = F01 | F06, H058 = F02 | F07, H059 = F03 | F08,
}

public class SgFlagsFullModel
{
    [XmlAttribute("attr")]
    public NoZeroPerm Attr { get; set; }

    [XmlAttribute("optAttr")]
    public WirePerm? OptAttr { get; set; }

    public NoZeroPerm Primary { get; set; }
    public NoZeroPerm? NullableFlags { get; set; }
    public List<NoZeroPerm> WrappedList { get; set; } = [];
    public NoZeroPerm[] WrappedArray { get; set; } = [];

    [XmlElement("Flag", IsUnwrapped = true)]
    public List<NoZeroPerm> UnwrappedList { get; set; } = [];
}

public class SgNoZeroFlagsTextModel
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlText]
    public NoZeroPerm Flags { get; set; }
}

public class SgNullableFlagsTextModel
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlText]
    public NoZeroPerm? Flags { get; set; }
}

public class SgEmptyWireTextModel
{
    [XmlText]
    public SgSpecialWireEnum Value { get; set; }
}

public class SgNullableEmptyWireTextModel
{
    [XmlText]
    public SgSpecialWireEnum? Value { get; set; }
}

public class SgAllUnderlyingFlagsModel
{
    public SgSByteFlags SB { get; set; }
    public SgByteFlags B { get; set; }
    public SgShortFlags S { get; set; }
    public SgUShortFlags US { get; set; }
    public SgUIntFlags UI { get; set; }
    public SgLongFlags L { get; set; }
    public SgSafeUlongFlags UL { get; set; }
}

public class SgSafeUlongModel
{
    [XmlAttribute("attr")]
    public SgSafeUlongEnum Attr { get; set; }
    public SgSafeUlongEnum Elem { get; set; }
    public SgSafeUlongFlags Flags { get; set; }
}

public class SgOversizedUlongFlagsHolder
{
    public SgOversizedUlongFlags F { get; set; }
}

public class SgNullableHugeHolder
{
    public HugeValue? H { get; set; }
}

public class SgSpecialWireModel
{
    [XmlAttribute("attr")]
    public SgSpecialWireEnum Attr { get; set; }

    [XmlAttribute("flagsAttr")]
    public SgSpecialFlagsEnum FlagsAttr { get; set; }

    public SgSpecialWireEnum Elem { get; set; }
    public SgSpecialWireEnum? OptElem { get; set; }
    public SgSpecialFlagsEnum FlagsElem { get; set; }
    public List<SgSpecialWireEnum> Items { get; set; } = [];

    [XmlElement("Tag", IsUnwrapped = true)]
    public List<SgSpecialFlagsEnum> UnwrappedFlags { get; set; } = [];
}

public class SgWideEnumModel
{
    [XmlAttribute("ordAttr")]
    public SgWideOrdinaryEnum OrdAttr { get; set; }

    public SgWideOrdinaryEnum Ord { get; set; }
    public SgWideFlagsEnum Flags { get; set; }
    public List<SgWideOrdinaryEnum> OrdList { get; set; } = [];
    public List<SgWideFlagsEnum> FlagsList { get; set; } = [];
}

public class SgWideFlatModel
{
    public SgWideFlagsEnum Flags { get; set; }
    public SgSpecialWireEnum LongWire { get; set; }
}

public class SgEmptyEnumHolder
{
    public SgEmptyMemberEnum Empty { get; set; }
}

public class SgEmptyFlagsHolder
{
    public SgEmptyFlagsEnum Flags { get; set; }
}

[XmlSerializable(typeof(ColorHolder))]
[XmlSerializable(typeof(NullableColorHolder))]
[XmlSerializable(typeof(PermHolder))]
[XmlSerializable(typeof(CompHolderW))]
[XmlSerializable(typeof(RwHolder))]
[XmlSerializable(typeof(AliasHolder))]
[XmlSerializable(typeof(AliasRevHolder))]
[XmlSerializable(typeof(BigFlagHolder))]
[XmlSerializable(typeof(NoZeroHolder))]
[XmlSerializable(typeof(SignedHolder))]
[XmlSerializable(typeof(HugeHolder))]
[XmlSerializable(typeof(SafeHugeHolder))]
[XmlSerializable(typeof(ByteHolderW))]
[XmlSerializable(typeof(UShortHolderW))]
[XmlSerializable(typeof(NestedPlainHolderW))]
[XmlSerializable(typeof(NestedFlHolderW))]
[XmlSerializable(typeof(ComplexHolder))]
[XmlSerializable(typeof(SgFlagsFullModel))]
[XmlSerializable(typeof(SgNoZeroFlagsTextModel))]
[XmlSerializable(typeof(SgNullableFlagsTextModel))]
[XmlSerializable(typeof(SgEmptyWireTextModel))]
[XmlSerializable(typeof(SgNullableEmptyWireTextModel))]
[XmlSerializable(typeof(SgAllUnderlyingFlagsModel))]
[XmlSerializable(typeof(SgSafeUlongModel))]
[XmlSerializable(typeof(SgOversizedUlongFlagsHolder))]
[XmlSerializable(typeof(SgNullableHugeHolder))]
[XmlSerializable(typeof(SgSpecialWireModel))]
[XmlSerializable(typeof(SgWideEnumModel))]
[XmlSerializable(typeof(SgWideFlatModel))]
[XmlSerializable(typeof(SgEmptyEnumHolder))]
[XmlSerializable(typeof(SgEmptyFlagsHolder))]
public partial class SgEnumFastPathContext : XmlSerializerContext;

public sealed class SourceGenEnumFastPathTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> s_refs = CoreXml.TestSupport.RoslynTestReferences.Full;

    private static async Task<(string Xml, T RoundTripped)> VerifyAllFastPathsAsync<T>(
        XmlSerializerContext context,
        T instance,
        bool expectFastRead = true,
        bool expectCoreReader = true,
        bool verifyPipeWriter = true)
    {
        // 1. Reflection baseline
        string expectedXml = XmlSerializer.Serialize(instance);

        // 2. FastWrite: byte[], IBufferWriter<byte>, Stream, ToString
        context.TrySerialize(typeof(T), instance, out byte[]? fastBytes).ShouldBeTrue();
        fastBytes.ShouldNotBeNull();
        Encoding.UTF8.GetString(fastBytes).ShouldBe(expectedXml);

        var abw = new ArrayBufferWriter<byte>();
        context.TrySerialize(typeof(T), instance, abw).ShouldBeTrue();
        Encoding.UTF8.GetString(abw.WrittenSpan).ShouldBe(expectedXml);

        using (var ms = new MemoryStream())
        {
            context.TrySerialize(typeof(T), instance, ms).ShouldBeTrue();
            Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expectedXml);
        }

        context.TrySerializeToString(typeof(T), instance, out string? fastStr).ShouldBeTrue();
        fastStr.ShouldBe(expectedXml);

        // 3. Direct CoreXmlWriter fast path
        using (var cwStream = new MemoryStream())
        {
            using (var cw = context.Options.CreateCandidateWriter(cwStream))
            {
                context.TrySerialize(typeof(T), instance, cw).ShouldBeTrue();
            }
            Encoding.UTF8.GetString(cwStream.ToArray()).ShouldBe(expectedXml);
        }

        // 4. PipeWriter streaming path (end-to-end)
        if (verifyPipeWriter)
        {
            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, instance, context);
            await pipe.Writer.CompleteAsync();
            var sb = new StringBuilder();
            while (true)
            {
                var readRes = await pipe.Reader.ReadAsync();
                sb.Append(Encoding.UTF8.GetString(readRes.Buffer));
                pipe.Reader.AdvanceTo(readRes.Buffer.End);
                if (readRes.IsCompleted)
                    break;
            }
            await pipe.Reader.CompleteAsync();
            sb.ToString().ShouldBe(expectedXml);
        }

        // 5. FastRead: ReadOnlySpan<byte>
        bool fastReadHit = context.TryDeserialize(typeof(T), fastBytes, out object? fastObj);
        fastReadHit.ShouldBe(expectFastRead);
        T roundTripped;
        if (expectFastRead)
        {
            roundTripped = fastObj.ShouldBeOfType<T>();
            XmlSerializer.Serialize(roundTripped, context).ShouldBe(expectedXml);
        }
        else
        {
            roundTripped = XmlSerializer.Deserialize<T>(fastBytes, context)!;
            XmlSerializer.Serialize(roundTripped, context).ShouldBe(expectedXml);
        }

        // 6. CoreXmlReader fast path
        using (var crStream = new MemoryStream(fastBytes))
        using (var cr = context.Options.CreateCandidateReader(crStream))
        {
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            bool coreReadHit = context.TryDeserialize(typeof(T), cr, out object? coreObj);
            coreReadHit.ShouldBe(expectCoreReader);
            if (expectCoreReader)
            {
                T coreCopy = coreObj.ShouldBeOfType<T>();
                XmlSerializer.Serialize(coreCopy, context).ShouldBe(expectedXml);
            }
        }

        return (expectedXml, roundTripped);
    }

    [Test]
    public async Task EnumWireContract_ParityAcrossReflectionMetadataAndSourceGen()
    {
        var ctx = SgEnumFastPathContext.Default;

        // Ordinary + nullable
        await VerifyAllFastPathsAsync(ctx, new ColorHolder { E = WireColor.Green });
        await VerifyAllFastPathsAsync(ctx, new NullableColorHolder { E = WireColor.Blue });
        await VerifyAllFastPathsAsync(ctx, new NullableColorHolder { E = null });

        // [Flags]: None, single, multi-bit, declaration order, composites, aliases, reversed aliases, zero without zero member, signed
        var (permXml, permCopy) = await VerifyAllFastPathsAsync(ctx, new PermHolder { P = WirePerm.Execute | WirePerm.Read | WirePerm.Write });
        permXml.ShouldBe("<PermHolder><P>Read Write Execute</P></PermHolder>");
        permCopy.P.ShouldBe(WirePerm.Read | WirePerm.Write | WirePerm.Execute);

        var (noneXml, _) = await VerifyAllFastPathsAsync(ctx, new PermHolder { P = WirePerm.None });
        noneXml.ShouldBe("<PermHolder><P>None</P></PermHolder>");

        var (bigXml, bigCopy) = await VerifyAllFastPathsAsync(ctx, new BigFlagHolder { P = (BigPerm)15 });
        bigXml.ShouldBe("<BigFlagHolder><P>Z A M S</P></BigFlagHolder>");
        bigCopy.P.ShouldBe((BigPerm)15);

        var (compExactXml, _) = await VerifyAllFastPathsAsync(ctx, new CompHolderW { E = WireComp.AB });
        compExactXml.ShouldBe("<CompHolderW><E>AB</E></CompHolderW>");
        var (compDecompXml, _) = await VerifyAllFastPathsAsync(ctx, new CompHolderW { E = (WireComp)7 });
        compDecompXml.ShouldBe("<CompHolderW><E>AB C</E></CompHolderW>");

        var (rwXml, _) = await VerifyAllFastPathsAsync(ctx, new RwHolder { P = RwPerm.ReadWrite });
        rwXml.ShouldBe("<RwHolder><P>ReadWrite</P></RwHolder>");

        var (alias1Xml, _) = await VerifyAllFastPathsAsync(ctx, new AliasHolder { P = (AliasPerm)1 });
        alias1Xml.ShouldBe("<AliasHolder><P>A</P></AliasHolder>");
        var (alias3Xml, _) = await VerifyAllFastPathsAsync(ctx, new AliasHolder { P = (AliasPerm)3 });
        alias3Xml.ShouldBe("<AliasHolder><P>A B C</P></AliasHolder>");

        var (aliasRev1Xml, _) = await VerifyAllFastPathsAsync(ctx, new AliasRevHolder { P = (AliasRev)1 });
        aliasRev1Xml.ShouldBe("<AliasRevHolder><P>B</P></AliasRevHolder>");
        var (aliasRev3Xml, _) = await VerifyAllFastPathsAsync(ctx, new AliasRevHolder { P = (AliasRev)3 });
        aliasRev3Xml.ShouldBe("<AliasRevHolder><P>B A C</P></AliasRevHolder>");

        // Zero without zero member MUST self-close <P /> and round-trip on FastRead & CoreReader
        var (noZeroXml, noZeroCopy) = await VerifyAllFastPathsAsync(ctx, new NoZeroHolder());
        noZeroXml.ShouldBe("<NoZeroHolder><P /></NoZeroHolder>");
        noZeroCopy.P.ShouldBe((NoZeroPerm)0);

        var (signedXml, signedCopy) = await VerifyAllFastPathsAsync(ctx, new SignedHolder { P = (SignedPerm)(-1) });
        signedXml.ShouldBe("<SignedHolder><P>Neg One</P></SignedHolder>");
        signedCopy.P.ShouldBe((SignedPerm)(-1));

        // Narrow & safe ulong & nested & attribute
        await VerifyAllFastPathsAsync(ctx, new ByteHolderW { B = TinyByte.Max });
        await VerifyAllFastPathsAsync(ctx, new UShortHolderW { S = SmallUShort.High });
        await VerifyAllFastPathsAsync(ctx, new SafeHugeHolder { H = SafeHuge.B });
        await VerifyAllFastPathsAsync(ctx, new NestedPlainHolderW { E = WireOuter.Inner.B });
        await VerifyAllFastPathsAsync(ctx, new NestedFlHolderW { F = WireOuter.IF.X });
        await VerifyAllFastPathsAsync(ctx, new ComplexHolder { E = WireColor.Green });

        // Metadata-only path parity (via XmlTypeInfo) across Reflection, Metadata, and SourceGen
        var metaOpts = new XmlSerializerOptions();
        foreach (object sample in new object[]
        {
            new PermHolder { P = WirePerm.Read | WirePerm.Execute },
            new BigFlagHolder { P = (BigPerm)15 },
            new AliasRevHolder { P = (AliasRev)3 },
            new NoZeroHolder(),
            new SignedHolder { P = (SignedPerm)(-1) },
            new SafeHugeHolder { H = SafeHuge.B },
        })
        {
            var type = sample.GetType();
            var info = ctx.GetTypeInfo(type)!;
            string reflXml = XmlSerializer.Serialize(sample, type);
            string metaXml = XmlSerializer.Serialize(sample, metaOpts, info);
            string sgXml = XmlSerializer.Serialize(sample, type, ctx);
            metaXml.ShouldBe(reflXml);
            sgXml.ShouldBe(reflXml);
            object? metaObj = XmlSerializer.Deserialize(metaXml, metaOpts, info);
            XmlSerializer.Serialize(metaObj, type).ShouldBe(reflXml);
        }

        // Indented self-closing flags parity
        var indentOpts = new XmlSerializerOptions { WriteIndented = true };
        var indentCtx = new SgEnumFastPathContext(indentOpts);
        var indentedFlags = new SgFlagsFullModel { Primary = (NoZeroPerm)0, WrappedList = [(NoZeroPerm)0, NoZeroPerm.Read] };
        string expectedIndented = XmlSerializer.Serialize(indentedFlags, indentOpts);
        indentCtx.TrySerializeToString(typeof(SgFlagsFullModel), indentedFlags, out string? actualIndented).ShouldBeTrue();
        actualIndented.ShouldBe(expectedIndented);
        actualIndented!.ShouldContain("<Primary />",Shouldly.Case.Sensitive);
        actualIndented!.ShouldContain("<Item />",Shouldly.Case.Sensitive);
    }

    [Test]
    public async Task Flags_Attributes_XmlText_Collections_Whitespace_And_Errors_MatchReflection()
    {
        var ctx = SgEnumFastPathContext.Default;

        // Full model: attribute (empty + non-empty), nullable element (0 -> <NullableFlags /> and null -> xsi:nil),
        // wrapped List/Array and unwrapped List containing 0 (self-closing <Item /> / <Flag />) and combinations
        var fullModel = new SgFlagsFullModel
        {
            Attr = (NoZeroPerm)0,
            OptAttr = WirePerm.Read | WirePerm.Execute,
            Primary = (NoZeroPerm)0,
            NullableFlags = (NoZeroPerm)0,
            WrappedList = [(NoZeroPerm)0, NoZeroPerm.Read, NoZeroPerm.Read | NoZeroPerm.Write],
            WrappedArray = [NoZeroPerm.Write, (NoZeroPerm)0],
            UnwrappedList = [(NoZeroPerm)0, NoZeroPerm.Read | NoZeroPerm.Write],
        };
        var (fullXml, fullCopy) = await VerifyAllFastPathsAsync(ctx, fullModel);
        fullXml.ShouldContain("attr=\"\"", Shouldly.Case.Sensitive);
        fullXml.ShouldContain("optAttr=\"Read Execute\"", Shouldly.Case.Sensitive);
        fullXml.ShouldContain("<Primary />", Shouldly.Case.Sensitive);
        fullXml.ShouldContain("<NullableFlags />", Shouldly.Case.Sensitive);
        fullXml.ShouldContain("<Item />", Shouldly.Case.Sensitive);
        fullXml.ShouldContain("<Flag />", Shouldly.Case.Sensitive);
        fullCopy.Attr.ShouldBe((NoZeroPerm)0);
        fullCopy.OptAttr.ShouldBe(WirePerm.Read | WirePerm.Execute);
        fullCopy.Primary.ShouldBe((NoZeroPerm)0);
        fullCopy.NullableFlags.ShouldBe((NoZeroPerm)0);
        fullCopy.WrappedList.ShouldBe(fullModel.WrappedList);
        fullCopy.WrappedArray.ShouldBe(fullModel.WrappedArray);
        fullCopy.UnwrappedList.ShouldBe(fullModel.UnwrappedList);

        // Nullable flags = null writes xsi:nil="true" and reads back null
        var nullModel = new SgFlagsFullModel { NullableFlags = null };
        var (_, nullCopy) = await VerifyAllFastPathsAsync(ctx, nullModel);
        nullCopy.NullableFlags.ShouldBeNull();

        // Unicode whitespace, duplicates, padding, empty open/close tags on FastRead and CoreReader
        byte[] wsXml = Encoding.UTF8.GetBytes("<PermHolder><P> \t\r\nWrite\u00A0Read\u2000Write  </P></PermHolder>");
        ctx.TryDeserialize(typeof(PermHolder), wsXml, out object? wsFastObj).ShouldBeTrue();
        wsFastObj.ShouldBeOfType<PermHolder>().P.ShouldBe(WirePerm.Read | WirePerm.Write);
        using (var ms = new MemoryStream(wsXml))
        using (var cr = ctx.Options.CreateCandidateReader(ms))
        {
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            ctx.TryDeserialize(typeof(PermHolder), cr, out object? wsCoreObj).ShouldBeTrue();
            wsCoreObj.ShouldBeOfType<PermHolder>().P.ShouldBe(WirePerm.Read | WirePerm.Write);
        }

        byte[] emptyFlagsXml = Encoding.UTF8.GetBytes("<NoZeroHolder><P>   \t\n  </P></NoZeroHolder>");
        ctx.TryDeserialize(typeof(NoZeroHolder), emptyFlagsXml, out object? emptyFastObj).ShouldBeTrue();
        emptyFastObj.ShouldBeOfType<NoZeroHolder>().P.ShouldBe((NoZeroPerm)0);

        // [XmlText] non-nullable flags with 0 -> <SgNoZeroFlagsTextModel id="1"></SgNoZeroFlagsTextModel>
        var textZero = new SgNoZeroFlagsTextModel { Id = 1, Flags = (NoZeroPerm)0 };
        var (textZeroXml, textZeroCopy) = await VerifyAllFastPathsAsync(ctx, textZero);
        textZeroXml.ShouldBe("<SgNoZeroFlagsTextModel id=\"1\"></SgNoZeroFlagsTextModel>");
        textZeroCopy.Flags.ShouldBe((NoZeroPerm)0);

        var textCombo = new SgNoZeroFlagsTextModel { Id = 2, Flags = NoZeroPerm.Read | NoZeroPerm.Write };
        await VerifyAllFastPathsAsync(ctx, textCombo);

        // [XmlText] nullable flags: non-empty round-trips, null self-closes, 0 throws XmlProcessingException matching Reflection!
        await VerifyAllFastPathsAsync(ctx, new SgNullableFlagsTextModel { Id = 3, Flags = NoZeroPerm.Read | NoZeroPerm.Write });
        var (nullTextXml, nullTextCopy) = await VerifyAllFastPathsAsync(ctx, new SgNullableFlagsTextModel { Id = 4, Flags = null }, expectFastRead: false);
        nullTextXml.ShouldBe("<SgNullableFlagsTextModel id=\"4\" />");
        nullTextCopy.Flags.ShouldBeNull();

        var emptyNullableText = new SgNullableFlagsTextModel { Id = 5, Flags = (NoZeroPerm)0 };
        var reflEmptyTextEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(emptyNullableText));
        var fastEmptyTextEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TrySerialize(typeof(SgNullableFlagsTextModel), emptyNullableText, out _));
        fastEmptyTextEx.Message.ShouldBe(reflEmptyTextEx.Message);
        using (var ms = new MemoryStream())
        using (var cw = ctx.Options.CreateCandidateWriter(ms))
        {
            var coreEmptyTextEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { _ = ctx.TrySerialize(typeof(SgNullableFlagsTextModel), emptyNullableText, cw); });
            coreEmptyTextEx.Message.ShouldBe(reflEmptyTextEx.Message);
        }

        // Write error parity for uncovered bits (ordinary & flags & nested)
        foreach (object badModel in new object[]
        {
            new PermHolder { P = (WirePerm)8 },
            new CompHolderW { E = (WireComp)5 },
            new CompHolderW { E = (WireComp)1 },
            new NestedPlainHolderW { E = (WireOuter.Inner)9 },
            new NestedFlHolderW { F = (WireOuter.IF)4 },
        })
        {
            var reflEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(badModel, badModel.GetType()));
            var fastEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ctx.TrySerialize(badModel.GetType(), badModel, out _));
            fastEx.Message.ShouldBe(reflEx.Message);
            using var ms = new MemoryStream();
            using var cw = ctx.Options.CreateCandidateWriter(ms);
            var coreEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = ctx.TrySerialize(badModel.GetType(), badModel, cw); });
            coreEx.Message.ShouldBe(reflEx.Message);
        }

        // Read error parity: flags error uses global::WriteDisplay; ordinary uses bare ShortName; inner is XmlProcessingException
        foreach (var (type, xml) in new (Type, string)[]
        {
            (typeof(PermHolder), "<PermHolder><P>Read, Write</P></PermHolder>"),
            (typeof(PermHolder), "<PermHolder><P>3</P></PermHolder>"),
            (typeof(PermHolder), "<PermHolder><P>read write</P></PermHolder>"),
            (typeof(PermHolder), "<PermHolder><P>Read Purple</P></PermHolder>"),
            (typeof(CompHolderW), "<CompHolderW><E>AC</E></CompHolderW>"),
            (typeof(NestedFlHolderW), "<NestedFlHolderW><F>Z</F></NestedFlHolderW>"),
            (typeof(NestedPlainHolderW), "<NestedPlainHolderW><E>C</E></NestedPlainHolderW>"),
        })
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            ctx.TryDeserialize(type, utf8, out _).ShouldBeFalse();
            var reflEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Deserialize(utf8, type));
            var sgEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Deserialize(utf8, type, ctx));
            sgEx.Message.ShouldBe(reflEx.Message);
            sgEx.InnerException.ShouldBeOfType<XmlProcessingException>();

            using var ms = new MemoryStream(utf8);
            using var cr = ctx.Options.CreateCandidateReader(ms);
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            var coreEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { _ = ctx.TryDeserialize(type, cr, out _); });
            coreEx.Message.ShouldBe(reflEx.Message);
            coreEx.InnerException.ShouldBeOfType<XmlProcessingException>();
        }

        // WhenWritingDefault omits default (0) flags & ordinary elements and attributes
        var omitOpts = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        var omitCtx = new SgEnumFastPathContext(omitOpts);
        var defaultNoZero = new NoZeroHolder { P = default };
        string expectedOmit = XmlSerializer.Serialize(defaultNoZero, omitOpts);
        omitCtx.TrySerializeToString(typeof(NoZeroHolder), defaultNoZero, out string? actualOmit).ShouldBeTrue();
        actualOmit.ShouldBe(expectedOmit);
        actualOmit.ShouldBe("<NoZeroHolder />");

        // Empty enums (0 members)
        var emptyFlags = new SgEmptyFlagsHolder { Flags = default };
        var (efXml, efCopy) = await VerifyAllFastPathsAsync(ctx, emptyFlags);
        efXml.ShouldBe("<SgEmptyFlagsHolder><Flags /></SgEmptyFlagsHolder>");
        efCopy.Flags.ShouldBe(default);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ctx.TrySerialize(typeof(SgEmptyFlagsHolder), new SgEmptyFlagsHolder { Flags = (SgEmptyFlagsEnum)1 }, out _));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ctx.TrySerialize(typeof(SgEmptyEnumHolder), new SgEmptyEnumHolder { Empty = default }, out _));
    }

    [Test]
    public async Task AllUnderlyingIntegerTypes_And_UlongBoundaries_And_OversizedWholesaleRejection()
    {
        var ctx = SgEnumFastPathContext.Default;

        // All 7 non-int32 + int32 underlying [Flags] types (including negative sbyte/short, high-bit uint, long.MinValue, ulong bit 62)
        var allUnderlying = new SgAllUnderlyingFlagsModel
        {
            SB = (SgSByteFlags)(-1),
            B = SgByteFlags.Low | SgByteFlags.High,
            S = (SgShortFlags)(-1),
            US = SgUShortFlags.A | SgUShortFlags.Top,
            UI = SgUIntFlags.Low | SgUIntFlags.HighBit,
            L = SgLongFlags.One | SgLongFlags.MinBit,
            UL = SgSafeUlongFlags.Bit0 | SgSafeUlongFlags.Bit62,
        };
        var (_, allCopy) = await VerifyAllFastPathsAsync(ctx, allUnderlying);
        allCopy.SB.ShouldBe(allUnderlying.SB);
        allCopy.B.ShouldBe(allUnderlying.B);
        allCopy.S.ShouldBe(allUnderlying.S);
        allCopy.US.ShouldBe(allUnderlying.US);
        allCopy.UI.ShouldBe(allUnderlying.UI);
        allCopy.L.ShouldBe(allUnderlying.L);
        allCopy.UL.ShouldBe(allUnderlying.UL);

        // Safe ulong ordinary & flags including 0x7FFF_FFFF_FFFF_FFFFUL (long.MaxValue)
        var safeUlong = new SgSafeUlongModel
        {
            Attr = SgSafeUlongEnum.MaxSafe,
            Elem = SgSafeUlongEnum.MaxSafe,
            Flags = SgSafeUlongFlags.Bit0 | SgSafeUlongFlags.Bit1 | SgSafeUlongFlags.Bit62,
        };
        var (_, safeCopy) = await VerifyAllFastPathsAsync(ctx, safeUlong);
        safeCopy.Attr.ShouldBe(SgSafeUlongEnum.MaxSafe);
        safeCopy.Elem.ShouldBe(SgSafeUlongEnum.MaxSafe);
        safeCopy.Flags.ShouldBe(safeUlong.Flags);

        // Safe ulong exact composite wins before decomposition
        var exactCompUlong = new SgSafeUlongModel { Attr = SgSafeUlongEnum.Zero, Elem = SgSafeUlongEnum.Small, Flags = SgSafeUlongFlags.ExactComposite };
        var (exactCompXml, _) = await VerifyAllFastPathsAsync(ctx, exactCompUlong);
        exactCompXml.ShouldContain("<Flags>ExactComposite</Flags>", Shouldly.Case.Sensitive);

        // Unrepresented ulong <= long.MaxValue throws InvalidOperationException matching Reflection
        var unrepSafe = new SgSafeUlongModel { Elem = (SgSafeUlongEnum)999UL };
        var reflUnrep = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(unrepSafe));
        var fastUnrep = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ctx.TrySerialize(typeof(SgSafeUlongModel), unrepSafe, out _));
        fastUnrep.Message.ShouldBe(reflUnrep.Message);

        var unrepSafeFlags = new SgSafeUlongModel { Flags = (SgSafeUlongFlags)4UL };
        var reflUnrepFlags = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(unrepSafeFlags));
        var fastUnrepFlags = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ctx.TrySerialize(typeof(SgSafeUlongModel), unrepSafeFlags, out _));
        fastUnrepFlags.Message.ShouldBe(reflUnrepFlags.Message);

        // Runtime ulong > long.MaxValue on normal ulong enum throws OverflowException matching Reflection & BCL XmlSerializer
        const string overflowMsg = "Value was either too large or too small for an Int64.";
        foreach (var overflowModel in new[]
        {
            new SgSafeUlongModel { Elem = (SgSafeUlongEnum)ulong.MaxValue },
            new SgSafeUlongModel { Flags = (SgSafeUlongFlags)(1UL << 63) },
            new SgSafeUlongModel { Flags = (SgSafeUlongFlags)ulong.MaxValue },
        })
        {
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => XmlSerializer.Serialize(overflowModel));
            var fastOvf = ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => ctx.TrySerialize(typeof(SgSafeUlongModel), overflowModel, out _));
            fastOvf.Message.ShouldBe(overflowMsg);
            using var ms = new MemoryStream();
            using var cw = ctx.Options.CreateCandidateWriter(ms);
            var coreOvf = ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => { _ = ctx.TrySerialize(typeof(SgSafeUlongModel), overflowModel, cw); });
            coreOvf.Message.ShouldBe(overflowMsg);
        }

        // Oversized ulong enums (ordinary HugeValue and [Flags] SgOversizedUlongFlags) rejected wholesale with exact OverflowException
        foreach (object badHuge in new object[]
        {
            new HugeHolder(),
            new HugeHolder { H = HugeValue.Lo },
            new HugeHolder { H = (HugeValue)2 },
            new HugeHolder { H = HugeValue.Hi },
            new SgOversizedUlongFlagsHolder(),
            new SgOversizedUlongFlagsHolder { F = SgOversizedUlongFlags.Lo },
            new SgOversizedUlongFlagsHolder { F = SgOversizedUlongFlags.Hi },
        })
        {
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => XmlSerializer.Serialize(badHuge, badHuge.GetType())).Message.ShouldBe(overflowMsg);
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => ctx.TrySerialize(badHuge.GetType(), badHuge, out _)).Message.ShouldBe(overflowMsg);
            using var ms = new MemoryStream();
            using var cw = ctx.Options.CreateCandidateWriter(ms);
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => { _ = ctx.TrySerialize(badHuge.GetType(), badHuge, cw); }).Message.ShouldBe(overflowMsg);
        }

        foreach (var (type, xml) in new (Type, string)[]
        {
            (typeof(HugeHolder), "<HugeHolder><H>Lo</H></HugeHolder>"),
            (typeof(SgOversizedUlongFlagsHolder), "<SgOversizedUlongFlagsHolder><F>Lo</F></SgOversizedUlongFlagsHolder>"),
            (typeof(SgOversizedUlongFlagsHolder), "<SgOversizedUlongFlagsHolder><F /></SgOversizedUlongFlagsHolder>"),
            (typeof(SgOversizedUlongFlagsHolder), "<SgOversizedUlongFlagsHolder><F></F></SgOversizedUlongFlagsHolder>"),
        })
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            ctx.TryDeserialize(type, utf8, out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => XmlSerializer.Deserialize(utf8, type)).Message.ShouldBe(overflowMsg);
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => XmlSerializer.Deserialize(utf8, type, ctx)).Message.ShouldBe(overflowMsg);
            using var ms = new MemoryStream(utf8);
            using var cr = ctx.Options.CreateCandidateReader(ms);
            cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => { _ = ctx.TryDeserialize(type, cr, out _); }).Message.ShouldBe(overflowMsg);
        }

        // Nullable oversized ulong enum with null value still round-trips xsi:nil="true" cleanly!
        var (_, nilHugeCopy) = await VerifyAllFastPathsAsync(ctx, new SgNullableHugeHolder { H = null });
        nilHugeCopy.H.ShouldBeNull();
    }

    [Test]
    public async Task NonAscii_XmlEscaped_Long_And_EmptyXmlEnum_HitFastPathsWithExactParity()
    {
        var ctx = SgEnumFastPathContext.Default;

        foreach (var val in new[]
        {
            SgSpecialWireEnum.EmptyNonZero,
            SgSpecialWireEnum.XmlSpecial,
            SgSpecialWireEnum.Controls,
            SgSpecialWireEnum.NonAsciiEmoji,
            SgSpecialWireEnum.CdataEnd,
            SgSpecialWireEnum.PaddedSpace,
            SgSpecialWireEnum.LongName,
            SgSpecialWireEnum.VeryLongName,
        })
        {
            var model = new SgSpecialWireModel
            {
                Attr = val,
                FlagsAttr = SgSpecialFlagsEnum.Cafe | SgSpecialFlagsEnum.CjkQuote | SgSpecialFlagsEnum.FireTag | SgSpecialFlagsEnum.PlainEnd,
                Elem = val,
                OptElem = val,
                FlagsElem = SgSpecialFlagsEnum.Cafe | SgSpecialFlagsEnum.CjkQuote | SgSpecialFlagsEnum.FireTag,
                Items = [SgSpecialWireEnum.EmptyNonZero, val, SgSpecialWireEnum.NonAsciiEmoji],
                UnwrappedFlags = [(SgSpecialFlagsEnum)0, SgSpecialFlagsEnum.CjkQuote | SgSpecialFlagsEnum.FireTag],
            };
            var (xml, copy) = await VerifyAllFastPathsAsync(ctx, model);
            copy.Attr.ShouldBe(val);
            copy.Elem.ShouldBe(val);
            copy.OptElem.ShouldBe(val);
            copy.FlagsAttr.ShouldBe(model.FlagsAttr);
            copy.FlagsElem.ShouldBe(model.FlagsElem);
            copy.Items.ShouldBe(model.Items);
            copy.UnwrappedFlags.ShouldBe(model.UnwrappedFlags);

            if (val == SgSpecialWireEnum.EmptyNonZero)
            {
                // EmptyNonZero has underlying value 5, NOT 0 — self-closing <Elem /> and <Item /> MUST resolve to 5!
                xml.ShouldContain("attr=\"\"", Shouldly.Case.Sensitive);
                xml.ShouldContain("<Elem />", Shouldly.Case.Sensitive);
                xml.ShouldContain("<OptElem />", Shouldly.Case.Sensitive);
                xml.ShouldContain("<Item />", Shouldly.Case.Sensitive);
                copy.Elem.ShouldBe(SgSpecialWireEnum.EmptyNonZero);
                copy.OptElem.ShouldBe(SgSpecialWireEnum.EmptyNonZero);
                copy.Items[0].ShouldBe(SgSpecialWireEnum.EmptyNonZero);
            }
            else if (val == SgSpecialWireEnum.Controls)
            {
                // Attribute escapes \r, \n, \t; element text escapes \r only!
                xml.ShouldContain("attr=\"line1&#xD;&#xA;line2&#x9;tab\"", Shouldly.Case.Sensitive);
                xml.ShouldContain("<Elem>line1&#xD;\nline2\ttab</Elem>", Shouldly.Case.Sensitive);
            }
            else if (val == SgSpecialWireEnum.XmlSpecial)
            {
                // Attribute escapes '"' as &quot;; element text keeps '"' literal!
                xml.ShouldContain("attr=\"a&amp;b&lt;c&gt;d&quot;e'f\\g\"", Shouldly.Case.Sensitive);
                xml.ShouldContain("<Elem>a&amp;b&lt;c&gt;d\"e'f\\g</Elem>", Shouldly.Case.Sensitive);
                xml.ShouldContain("flagsAttr=\"café&amp;tea 日本語&quot;quoted&quot; 🔥&lt;tag&gt; plain&gt;end\"", Shouldly.Case.Sensitive);
                xml.ShouldContain("<FlagsElem>café&amp;tea 日本語\"quoted\" 🔥&lt;tag&gt;</FlagsElem>", Shouldly.Case.Sensitive);
            }
            else if (val == SgSpecialWireEnum.PaddedSpace)
            {
                xml.ShouldContain("attr=\" padded space \"", Shouldly.Case.Sensitive);
                xml.ShouldContain("<Elem> padded space </Elem>", Shouldly.Case.Sensitive);
            }
        }

        // [XmlText] with [XmlEnum("")] (non-zero underlying value 5)
        var nonNullEmptyText = new SgEmptyWireTextModel { Value = SgSpecialWireEnum.EmptyNonZero };
        var (emptyTextXml, emptyTextCopy) = await VerifyAllFastPathsAsync(ctx, nonNullEmptyText);
        emptyTextXml.ShouldBe("<SgEmptyWireTextModel></SgEmptyWireTextModel>");
        emptyTextCopy.Value.ShouldBe(SgSpecialWireEnum.EmptyNonZero);

        // Nullable [XmlText] with [XmlEnum("")] throws XmlProcessingException matching Reflection
        var nullEmptyText = new SgNullableEmptyWireTextModel { Value = SgSpecialWireEnum.EmptyNonZero };
        var reflEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(nullEmptyText));
        var fastEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ctx.TrySerialize(typeof(SgNullableEmptyWireTextModel), nullEmptyText, out _));
        fastEx.Message.ShouldBe(reflEx.Message);
        using (var ms = new MemoryStream())
        using (var cw = ctx.Options.CreateCandidateWriter(ms))
        {
            var coreEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { _ = ctx.TrySerialize(typeof(SgNullableEmptyWireTextModel), nullEmptyText, cw); });
            coreEx.Message.ShouldBe(reflEx.Message);
        }
    }

    [Test]
    public async Task WideEnums_Over256Members_OrdinaryAndFlags_HitFastPathsAndPipeStreamingSafely()
    {
        var ctx = SgEnumFastPathContext.Default;

        // Combine all 60 bits -> matches 60 single-bit flags + 240 composites/aliases = 300 space-separated tokens (>1400 UTF-8 bytes per value!)
        ulong all60Bits = (1UL << 60) - 1UL;
        var wideModel = new SgWideEnumModel
        {
            OrdAttr = SgWideOrdinaryEnum.M299,
            Ord = SgWideOrdinaryEnum.M257,
            Flags = (SgWideFlagsEnum)all60Bits,
            OrdList = [SgWideOrdinaryEnum.M000, SgWideOrdinaryEnum.M128, SgWideOrdinaryEnum.M256, SgWideOrdinaryEnum.M299],
            FlagsList =
            [
                (SgWideFlagsEnum)0,
                SgWideFlagsEnum.F00,
                SgWideFlagsEnum.C059,
                SgWideFlagsEnum.F00 | SgWideFlagsEnum.F30 | SgWideFlagsEnum.F59,
                (SgWideFlagsEnum)all60Bits,
            ],
        };

        var (wideXml, wideCopy) = await VerifyAllFastPathsAsync(ctx, wideModel);
        wideXml.ShouldContain("ordAttr=\"M299\"", Shouldly.Case.Sensitive);
        wideXml.ShouldContain("<Ord>M257</Ord>", Shouldly.Case.Sensitive);
        wideXml.ShouldContain("<Item />", Shouldly.Case.Sensitive);
        wideXml.ShouldContain("<Item>C059</Item>", Shouldly.Case.Sensitive);
        wideCopy.OrdAttr.ShouldBe(SgWideOrdinaryEnum.M299);
        wideCopy.Ord.ShouldBe(SgWideOrdinaryEnum.M257);
        wideCopy.Flags.ShouldBe((SgWideFlagsEnum)all60Bits);
        wideCopy.OrdList.ShouldBe(wideModel.OrdList);
        wideCopy.FlagsList.ShouldBe(wideModel.FlagsList);

        // Flat model with wide flags (>1400 bytes) + very long wire name (>256 bytes) — verifies PipeWriter & FastWrite never under-allocate
        var wideFlat = new SgWideFlatModel
        {
            Flags = (SgWideFlagsEnum)all60Bits,
            LongWire = SgSpecialWireEnum.VeryLongName,
        };
        var (_, wideFlatCopy) = await VerifyAllFastPathsAsync(ctx, wideFlat);
        wideFlatCopy.Flags.ShouldBe(wideFlat.Flags);
        wideFlatCopy.LongWire.ShouldBe(wideFlat.LongWire);
    }

    [Test]
    public void GeneratorSnapshot_ZeroReflection_CleanEmit_CSharp11AndCSharp10()
    {
        var src = new StringBuilder();
        src.AppendLine("using System;");
        src.AppendLine("using System.Collections.Generic;");
        src.AppendLine("using CoreXml.Serialization;");
        src.AppendLine("namespace SnapEnum;");
        src.AppendLine("[Flags] public enum MyFlags { [XmlEnum(\"café&a\")] A = 1, [XmlEnum(\"b\\\"c\")] B = 2, [XmlEnum(\"🔥<d>\")] C = 4 }");
        src.AppendLine("public enum MyEscaped { [XmlEnum(\"\")] Empty = 9, [XmlEnum(\"x\\r\\ny\\tz\")] Ctrl = 1 }");
        src.AppendLine("public enum MyHuge : ulong { Lo = 1, Hi = 1UL << 63 }");
        src.AppendLine("public enum MyWide {");
        for (int i = 0; i < 300; i++)
            src.Append("    W").Append(i).Append(" = ").Append(i).AppendLine(",");
        src.AppendLine("}");
        src.AppendLine("[Flags] public enum MyWideFlags : ulong {");
        for (int i = 0; i < 60; i++)
            src.Append("    B").Append(i).Append(" = 1UL << ").Append(i).AppendLine(",");
        for (int i = 0; i < 240; i++)
            src.Append("    C").Append(i).Append(" = (1UL << ").Append(i % 59).Append(") | (1UL << ").Append((i % 59) + 1).AppendLine("),");
        src.AppendLine("}");
        src.AppendLine("public class Holder {");
        src.AppendLine("    [XmlAttribute(\"fa\")] public MyFlags FlagsAttr { get; set; }");
        src.AppendLine("    [XmlAttribute(\"ea\")] public MyEscaped EscAttr { get; set; }");
        src.AppendLine("    public MyFlags Flags { get; set; }");
        src.AppendLine("    public MyEscaped Esc { get; set; }");
        src.AppendLine("    public MyWide Wide { get; set; }");
        src.AppendLine("    public MyWideFlags WideFlags { get; set; }");
        src.AppendLine("    public List<MyFlags> List { get; set; } = new();");
        src.AppendLine("}");
        src.AppendLine("public class HugeBox { public MyHuge H { get; set; } }");
        src.AppendLine("[XmlSerializable(typeof(Holder))]");
        src.AppendLine("[XmlSerializable(typeof(HugeBox))]");
        src.AppendLine("public partial class SnapEnumContext : XmlSerializerContext { }");

        foreach (LanguageVersion langVersion in new[] { LanguageVersion.CSharp13, LanguageVersion.CSharp10 })
        {
            var parseOpts = CSharpParseOptions.Default.WithLanguageVersion(langVersion);
            var comp = CSharpCompilation.Create(
                "SnapEnumGen_" + langVersion,
                [CSharpSyntaxTree.ParseText(src.ToString(), parseOpts)],
                s_refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: [new XmlSerializerGenerator().AsSourceGenerator()],
                parseOptions: parseOpts);
            driver = driver.RunGeneratorsAndUpdateCompilation(comp, out var outComp, out _);
            var run = driver.GetRunResult();
            run.Diagnostics.ShouldBeEmpty();
            string generated = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();

            generated.ShouldContain("__WriteEnumUtf8_",Shouldly.Case.Sensitive);
            generated.ShouldContain("__WriteEnumAttrUtf8_",Shouldly.Case.Sensitive);
            generated.ShouldContain("__FormatEnum_",Shouldly.Case.Sensitive);
            generated.ShouldContain("__TryParseEnum_",Shouldly.Case.Sensitive);
            generated.ShouldContain("__ParseEnum_",Shouldly.Case.Sensitive);
            generated.ShouldContain("__EnumFlagVals_",Shouldly.Case.Sensitive);

            // Strict NativeAOT / zero-reflection invariants
            generated.ShouldNotContain("Enum.Parse",Shouldly.Case.Sensitive);
            generated.ShouldNotContain("Enum.ToObject",Shouldly.Case.Sensitive);
            generated.ShouldNotContain("Scalar.FormatEnum",Shouldly.Case.Sensitive);
            generated.ShouldNotContain("Scalar.ParseEnum",Shouldly.Case.Sensitive);
            generated.ShouldNotContain("CoreXmlFastHelper.WriteFormattedElement",Shouldly.Case.Sensitive);
            generated.ShouldNotContain("CoreXmlFastHelper.ParseScalar",Shouldly.Case.Sensitive);

            using var pe = new MemoryStream();
            var emit = outComp.Emit(pe);
            emit.Success.ShouldBeTrue($"Emit failed for {langVersion}:\n" + string.Join('\n', emit.Diagnostics));
        }
    }

    [Test]
    public void FastWrite_FlagsWideAndNonAsciiEnums_ZeroHeapAllocations()
    {
        var ctx = SgEnumFastPathContext.Default;
        var abw = new ArrayBufferWriter<byte>(16384);

        var flagsModel = new BigFlagHolder { P = (BigPerm)15 };
        var specialModel = new SgSpecialWireModel
        {
            Attr = SgSpecialWireEnum.XmlSpecial,
            FlagsAttr = SgSpecialFlagsEnum.Cafe | SgSpecialFlagsEnum.CjkQuote | SgSpecialFlagsEnum.FireTag,
            Elem = SgSpecialWireEnum.NonAsciiEmoji,
            OptElem = SgSpecialWireEnum.EmptyNonZero,
            FlagsElem = SgSpecialFlagsEnum.Cafe | SgSpecialFlagsEnum.PlainEnd,
            Items = [SgSpecialWireEnum.NonAsciiEmoji, SgSpecialWireEnum.EmptyNonZero],
            UnwrappedFlags = [SgSpecialFlagsEnum.FireTag | SgSpecialFlagsEnum.Cafe],
        };
        var wideFlat = new SgWideFlatModel
        {
            Flags = SgWideFlagsEnum.F00 | SgWideFlagsEnum.F10 | SgWideFlagsEnum.F20 | SgWideFlagsEnum.F59,
            LongWire = SgSpecialWireEnum.LongName,
        };

        // Warm up static constructors & JIT
        ctx.TrySerialize(typeof(BigFlagHolder), flagsModel, abw).ShouldBeTrue();
        abw.ResetWrittenCount();
        ctx.TrySerialize(typeof(SgSpecialWireModel), specialModel, abw).ShouldBeTrue();
        abw.ResetWrittenCount();
        ctx.TrySerialize(typeof(SgWideFlatModel), wideFlat, abw).ShouldBeTrue();
        abw.ResetWrittenCount();

        long beforeFlags = GC.GetAllocatedBytesForCurrentThread();
        bool ok1 = ctx.TrySerialize(typeof(BigFlagHolder), flagsModel, abw);
        long afterFlags = GC.GetAllocatedBytesForCurrentThread();
        ok1.ShouldBeTrue();
        (afterFlags - beforeFlags).ShouldBe(0L);
        abw.ResetWrittenCount();

        long beforeSpecial = GC.GetAllocatedBytesForCurrentThread();
        bool ok2 = ctx.TrySerialize(typeof(SgSpecialWireModel), specialModel, abw);
        long afterSpecial = GC.GetAllocatedBytesForCurrentThread();
        ok2.ShouldBeTrue();
        (afterSpecial - beforeSpecial).ShouldBe(0L);
        abw.ResetWrittenCount();

        long beforeWide = GC.GetAllocatedBytesForCurrentThread();
        bool ok3 = ctx.TrySerialize(typeof(SgWideFlatModel), wideFlat, abw);
        long afterWide = GC.GetAllocatedBytesForCurrentThread();
        ok3.ShouldBeTrue();
        (afterWide - beforeWide).ShouldBe(0L);
    }
}
