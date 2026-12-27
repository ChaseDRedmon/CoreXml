using System.Collections.Immutable;
using System.IO.Pipelines;
using System.Numerics;
using System.Text.Json;
using CoreXml;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests.P7FModels
{
    public sealed class ExtendedNumericModel
    {
        public BFloat16 Bf { get; set; }
        public Decimal32 D32 { get; set; }
        public Decimal64 D64 { get; set; }
        public Decimal128 D128 { get; set; }
        public BFloat16? NullableBf { get; set; }
        public Decimal128? NullableD128 { get; set; }
    }

    public sealed class ExtendedNumericDictionaryModel
    {
        public Dictionary<BFloat16, string>? BfMap { get; set; }
        public IReadOnlyDictionary<Decimal32, int>? D32Map { get; set; }
        public ImmutableDictionary<Decimal64, string>? D64Map { get; set; }
        public ImmutableSortedDictionary<Decimal128, int>? D128Map { get; set; }
    }

    [XmlSerializable(typeof(ExtendedNumericModel))]
    [XmlSerializable(typeof(ExtendedNumericDictionaryModel))]
    public partial class P7FNet11NumericContext : XmlSerializerContext;
}

namespace CoreXml.Tests
{
    using CoreXml.Tests.P7FModels;

    public sealed partial class P7FContractsTests
    {
        [Test]
        public void PascalCase_Matches_Net11_SystemTextJson_Across_Vectors()
        {
            string[] inputs =
            [
                "", "a", "A", "camelCase", "PascalCase", "XMLHttpRequest", "URLValue",
                "hello world", "foo_bar", "foo-bar", "my2ndValue", "ABc", "ABC1",
                "  leading space", "trailing space  ", "UPPER_CASE", "kebab-case-name"
            ];
            foreach (string input in inputs)
                XmlNamingPolicy.PascalCase.ConvertName(input).ShouldBe(JsonNamingPolicy.PascalCase.ConvertName(input));
        }

        [Test]
        public async Task Net11_ExtendedNumerics_BFloat16_Decimal32_64_128_Reflection_SourceGen_And_AsyncPipe()
        {
            var finite = new ExtendedNumericModel
            {
                Bf = (BFloat16)1.5f,
                D32 = Decimal32.Parse("12.34", System.Globalization.CultureInfo.InvariantCulture),
                D64 = Decimal64.Parse("123456789.125", System.Globalization.CultureInfo.InvariantCulture),
                D128 = Decimal128.Parse("98765432109876543210.000125", System.Globalization.CultureInfo.InvariantCulture),
                NullableBf = (BFloat16)(-0.0f),
                NullableD128 = Decimal128.NegativeZero
            };

            string reflXml = XmlSerializer.Serialize(finite);
            string genXml = XmlSerializer.Serialize(finite, P7FNet11NumericContext.Default);
            genXml.ShouldBe(reflXml);
            genXml.ShouldContain("<NullableBf>-0</NullableBf>",Shouldly.Case.Sensitive);
            genXml.ShouldContain("<NullableD128>-0</NullableD128>",Shouldly.Case.Sensitive);

            var genBack = XmlSerializer.Deserialize<ExtendedNumericModel>(genXml, P7FNet11NumericContext.Default)!;
            genBack.Bf.ShouldBe(finite.Bf);
            genBack.D32.ShouldBe(finite.D32);
            genBack.D64.ShouldBe(finite.D64);
            genBack.D128.ShouldBe(finite.D128);
            BFloat16.IsNegative(genBack.NullableBf!.Value).ShouldBeTrue();
            Decimal128.IsNegative(genBack.NullableD128!.Value).ShouldBeTrue();

            // Special IEEE 754-2019 values (INF, -INF, NaN)
            var specials = new ExtendedNumericModel
            {
                Bf = BFloat16.PositiveInfinity,
                D32 = Decimal32.NegativeInfinity,
                D64 = Decimal64.NaN,
                D128 = Decimal128.PositiveInfinity
            };
            string specXml = XmlSerializer.Serialize(specials, P7FNet11NumericContext.Default);
            specXml.ShouldBe(XmlSerializer.Serialize(specials));
            specXml.ShouldContain("<Bf>INF</Bf>",Shouldly.Case.Sensitive);
            specXml.ShouldContain("<D32>-INF</D32>",Shouldly.Case.Sensitive);
            specXml.ShouldContain("<D64>NaN</D64>",Shouldly.Case.Sensitive);
            specXml.ShouldContain("<D128>INF</D128>",Shouldly.Case.Sensitive);

            var specBack = XmlSerializer.Deserialize<ExtendedNumericModel>(specXml, P7FNet11NumericContext.Default)!;
            BFloat16.IsPositiveInfinity(specBack.Bf).ShouldBeTrue();
            Decimal32.IsNegativeInfinity(specBack.D32).ShouldBeTrue();
            Decimal64.IsNaN(specBack.D64).ShouldBeTrue();
            Decimal128.IsPositiveInfinity(specBack.D128).ShouldBeTrue();

            // Async PipeReader/PipeWriter round-trip
            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, finite, P7FNet11NumericContext.Default);
            await pipe.Writer.CompleteAsync();
            var pipeBack = await XmlSerializer.DeserializeAsync<ExtendedNumericModel>(pipe.Reader, P7FNet11NumericContext.Default);
            await pipe.Reader.CompleteAsync();
            (pipeBack!.D128).ShouldBe(finite.D128);
        }

        [Test]
        public async Task Net11_ExtendedNumeric_DictionaryKeys_With_SpecialValues_And_KeyPolicy_Isolation()
        {
            var model = new ExtendedNumericDictionaryModel
            {
                BfMap = new Dictionary<BFloat16, string>
                {
                    [(BFloat16)2.0f] = "two",
                    [BFloat16.PositiveInfinity] = "pinf",
                    [BFloat16.NegativeInfinity] = "ninf"
                },
                D32Map = new Dictionary<Decimal32, int>
                {
                    [Decimal32.Parse("3.5", System.Globalization.CultureInfo.InvariantCulture)] = 35
                },
                D64Map = ImmutableDictionary.CreateRange([
                    new KeyValuePair<Decimal64, string>(Decimal64.NaN, "nan")
                ]),
                D128Map = ImmutableSortedDictionary.CreateRange([
                    new KeyValuePair<Decimal128, int>(Decimal128.Parse("-1.25", System.Globalization.CultureInfo.InvariantCulture), -125),
                    new KeyValuePair<Decimal128, int>(Decimal128.Parse("1.25", System.Globalization.CultureInfo.InvariantCulture), 125)
                ])
            };

            // DictionaryKeyPolicy must NOT transform numeric keys
            var policyOpts = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.SnakeCaseLower };
            string reflXml = XmlSerializer.Serialize(model, policyOpts);
            string genXml = XmlSerializer.Serialize(model, P7FNet11NumericContext.Default);
            genXml.ShouldBe(reflXml);
            genXml.ShouldContain("key=\"INF\"",Shouldly.Case.Sensitive);
            genXml.ShouldContain("key=\"-INF\"",Shouldly.Case.Sensitive);
            genXml.ShouldContain("key=\"NaN\"",Shouldly.Case.Sensitive);

            var genBack = XmlSerializer.Deserialize<ExtendedNumericDictionaryModel>(genXml, P7FNet11NumericContext.Default)!;
            genBack.BfMap![BFloat16.PositiveInfinity].ShouldBe("pinf");
            genBack.BfMap[BFloat16.NegativeInfinity].ShouldBe("ninf");
            genBack.D32Map![Decimal32.Parse("3.5", System.Globalization.CultureInfo.InvariantCulture)].ShouldBe(35);
            genBack.D64Map![Decimal64.NaN].ShouldBe("nan");
            genBack.D128Map![Decimal128.Parse("1.25", System.Globalization.CultureInfo.InvariantCulture)].ShouldBe(125);

            // Async PipeReader/PipeWriter round-trip for numeric dictionary keys
            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, model, P7FNet11NumericContext.Default);
            await pipe.Writer.CompleteAsync();
            var pipeBack = await XmlSerializer.DeserializeAsync<ExtendedNumericDictionaryModel>(pipe.Reader, P7FNet11NumericContext.Default);
            await pipe.Reader.CompleteAsync();
            (pipeBack!.BfMap![BFloat16.PositiveInfinity]).ShouldBe("pinf");

            // Duplicate numeric dictionary key fails
            const string dupKeyXml = "<ExtendedNumericDictionaryModel><BfMap><Entry key=\"1.0\"><Value>a</Value></Entry><Entry key=\"1\"><Value>b</Value></Entry></BfMap></ExtendedNumericDictionaryModel>";
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ExtendedNumericDictionaryModel>(dupKeyXml, P7FNet11NumericContext.Default));
        }

        [Test]
        public void Net11_Generic_Complex_T_Is_Explicitly_Excluded_From_Automatic_Scalar_Parity()
        {
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(new Complex<double>(1.0, 2.0)));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(new Complex<BFloat16>((BFloat16)1.0f, (BFloat16)2.0f)));
        }
    }
}
