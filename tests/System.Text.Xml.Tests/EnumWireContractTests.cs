using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

// Stock-oracle-backed enum wire contract (#365). Every expectation below was observed against the
// BCL XmlSerializer on SDK 10.0.300/.NET 10.0.8 (oracle runs in /var/tmp/stx-bcl-enum-oracle01,
// -oracle02 and -oracle04, logs run-1..run-7) — every expectation matches stock exactly, including the
// `<P />` self-closing empty-element spelling in Zero_without_zero_member_formats_empty_text (#392
// aligned the writer with the stock oracle runs 1-3). Ordinary enums read exact
// member names only — no trimming, numbers, commas, case variants or empty text; [Flags] reads
// whitespace-separated exact member names OR-combined (commas never split, duplicates and padding
// fine, numbers rejected); writes first match a declared member exactly (an exact defined composite
// like "ReadWrite" wins before decomposition; equal-value aliases prefer the first DECLARED name),
// otherwise flag combinations decompose into every fully-contained member in DECLARATION order —
// stock output is not value-ordered ({Z=4,A=1,M=8,S=2} with 15 writes "Z A M S", run 6) — and
// Enum.Format "G" commas are NOT used. Undefined values throw in the stock "Instance validation
// error" shape. Stock message type displays differ by direction: writes use the dot-separated full
// name ("Ns.Plain", nested "Outer.Inner"; bare for global-namespace types), flags reads use C# symbol
// display ("global::WirePerm"), ordinary reads use the bare name. ulong-backed enums with members
// beyond Int64 are rejected wholesale on both directions (run 6-7).

public enum WireColor { Red, Green, Blue }

[Flags]
public enum WirePerm { None = 0, Read = 1, Write = 2, Execute = 4 }

[Flags]
public enum WireComp { None = 0, AB = 3, C = 4 }

[Flags]
public enum RwPerm { Read = 1, Write = 2, ReadWrite = 3 }

[Flags]
public enum AliasPerm { A = 1, B = 1, C = 2 }

[Flags]
public enum AliasRev { B = 1, A = 1, C = 2 }

[Flags]
public enum BigPerm { Z = 4, A = 1, M = 8, S = 2 }

[Flags]
public enum NoZeroPerm { Read = 1, Write = 2 }

[Flags]
public enum SignedPerm { Neg = -2, One = 1 }

public enum HugeValue : ulong { Lo = 1, Hi = 1UL << 63 }

public enum SafeHuge : ulong { A = 1, B = 300 }

public enum TinyByte : byte { Zero = 0, Max = 255 }
public enum SmallUShort : ushort { Low = 1, High = 65535 }

public class WireOuter
{
    public enum Inner { A, B }

    [Flags]
#pragma warning disable CA1716 // Intentionally tests an enum literally named IF.
    public enum IF { None = 0, X = 1 }
#pragma warning restore CA1716
}

public class ColorHolder { public WireColor E { get; set; } }
public class NullableColorHolder { public WireColor? E { get; set; } }
public class PermHolder { public WirePerm P { get; set; } }
public class CompHolderW { public WireComp E { get; set; } }
public class RwHolder { public RwPerm P { get; set; } }
public class AliasHolder { public AliasPerm P { get; set; } }
public class AliasRevHolder { public AliasRev P { get; set; } }
public class BigFlagHolder { public BigPerm P { get; set; } }
public class NoZeroHolder { public NoZeroPerm P { get; set; } }
public class SignedHolder { public SignedPerm P { get; set; } }
public class HugeHolder { public HugeValue H { get; set; } }
public class SafeHugeHolder { public SafeHuge H { get; set; } }
public class ByteHolderW { public TinyByte B { get; set; } }
public class UShortHolderW { public SmallUShort S { get; set; } }

// Exclusive to the first-publication fact: no other test touches these types, so the race is real.
public enum ConcColor : byte { Zero = 0, High = 255 }
[Flags]
public enum ConcPerm { B = 1, A = 1, C = 2 } // declared order B-then-A, alias on 1 (oracle runs 6-7 shape)
public class ConcHolderW { public ConcColor C { get; set; } public ConcPerm P { get; set; } }
public class NestedPlainHolderW { public WireOuter.Inner E { get; set; } }
public class NestedFlHolderW { public WireOuter.IF F { get; set; } }

public class ComplexHolder
{
    [XmlAttribute("e")] public WireColor E { get; set; }
}

namespace SystemTextXml.Tests
{
    public sealed class EnumWireContractTests
    {
        private static string XmlOf<T>(T value) => Serializer.Serialize(value);

        private static string Element(string inner) => "<ColorHolder><E>" + inner + "</E></ColorHolder>";
        private static string PermElement(string inner) => "<PermHolder><P>" + inner + "</P></PermHolder>";

        // ---- writes: defined values ----

        [Fact]
        public void Ordinary_defined_value_writes_member_name()
        {
            Assert.Contains("<E>Green</E>", XmlOf(new ColorHolder { E = WireColor.Green }));
        }

        [Fact]
        public void Flags_combination_writes_space_separated_in_declaration_order()
        {
            // WirePerm is declared in ascending order, so this also matches stock for this shape.
            string xml = XmlOf(new PermHolder { P = WirePerm.Execute | WirePerm.Read | WirePerm.Write });
            Assert.Contains("<P>Read Write Execute</P>", xml);
        }

        [Fact]
        public void Flags_decomposition_follows_declaration_not_value_order()
        {
            // Stock emits declaration order even when values are out of order (oracle run 6: bigflags 15 -> "Z A M S").
            string xml = XmlOf(new BigFlagHolder { P = (BigPerm)15 });
            Assert.Contains("<P>Z A M S</P>", xml);
        }

        [Fact]
        public void Flags_none_writes_None()
        {
            Assert.Contains("<P>None</P>", XmlOf(new PermHolder { P = WirePerm.None }));
        }

        // ---- writes: undefined values throw in the stock shape ----

        [Fact]
        public void Ordinary_undefined_value_throws_stock_validation_error()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => XmlOf(new ColorHolder { E = (WireColor)7 }));
            Assert.Equal("Instance validation error: '7' is not a valid value for WireColor.", ex.Message);
        }

        [Fact]
        public void Flags_undefined_bit_throws_stock_validation_error()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => XmlOf(new PermHolder { P = (WirePerm)8 }));
            Assert.StartsWith("Instance validation error: '8' is not a valid value for WirePerm.", ex.Message);
        }

        // ---- writes: composites, aliases and exact-match precedence (oracle04 runs 4-5) ----

        [Theory]
        [InlineData(WireComp.AB, "<E>AB</E>")]              // one fully-contained member: the name itself
        [InlineData((WireComp)7, "<E>AB C</E>")]           // multi-member composite, ascending value order
        public void Composite_flag_values_write_contained_member_names(WireComp value, string expected)
        {
            Assert.Contains(expected, XmlOf(new CompHolderW { E = value }));
        }

        [Theory]
        [InlineData((WireComp)5)]                          // C alone covers only bit 4; the stray bit 1 rejects
        [InlineData((WireComp)1)]                         // AB(=3) is never partially emitted; nothing contains bit 1
        public void Composite_flag_values_with_uncovered_bits_throw(WireComp value)
        {
            var ex = Assert.Throws<InvalidOperationException>(() => XmlOf(new CompHolderW { E = value }));
            Assert.Equal($"Instance validation error: '{(long)value}' is not a valid value for WireComp.", ex.Message);
        }

        [Fact]
        public void Exact_defined_composite_name_wins_before_decomposition()
        {
            // Stock emits the declared composite "ReadWrite", not its decomposition "Read Write".
            Assert.Contains("<P>ReadWrite</P>", XmlOf(new RwHolder { P = RwPerm.ReadWrite }));
        }

        [Fact]
        public void Alias_members_all_emit_and_exact_match_uses_first_declared_name()
        {
            Assert.Contains("<P>A</P>", XmlOf(new AliasHolder { P = (AliasPerm)1 }));  // A and B share value 1; first declared wins
            Assert.Contains("<P>A B C</P>", XmlOf(new AliasHolder { P = (AliasPerm)3 })); // stock emits every contained member, aliases included
        }

        [Fact]
        public void Equal_value_aliases_keep_declaration_order_when_reversed()
        {
            // Same values as AliasPerm with the tied pair declared B-then-A; stock follows metadata order (oracle runs 6-7).
            Assert.Contains("<P>B</P>", XmlOf(new AliasRevHolder { P = (AliasRev)1 }));
            Assert.Contains("<P>B A C</P>", XmlOf(new AliasRevHolder { P = (AliasRev)3 }));
        }
        [Fact]
        public void Cached_contracts_stay_consistent_across_interleaved_types()
        {
            // The per-type contract cache must not leak state between enums or across calls.
            for (int round = 0; round < 5; round++)
            {
                Assert.Contains("<E>Green</E>", XmlOf(new ColorHolder { E = WireColor.Green }));
                Assert.Contains("<P>B A C</P>", XmlOf(new AliasRevHolder { P = (AliasRev)3 }));
                Assert.Contains("<P>Z A M S</P>", XmlOf(new BigFlagHolder { P = (BigPerm)15 }));
                Assert.Equal(WirePerm.Read | WirePerm.Write, Serializer.Deserialize<PermHolder>(PermElement("Write Read"))!.P);
            }
        }

        [Fact]
        public void Narrow_underlying_types_round_trip_through_the_cached_contract()
        {
            // The cached path builds values with Enum.ToObject(long); byte/ushort members must survive it.
            Assert.Contains("<B>Max</B>", XmlOf(new ByteHolderW { B = TinyByte.Max }));
            Assert.Equal(TinyByte.Max, Serializer.Deserialize<ByteHolderW>("<ByteHolderW><B>Max</B></ByteHolderW>")!.B);
            Assert.Contains("<S>High</S>", XmlOf(new UShortHolderW { S = SmallUShort.High }));
            Assert.Equal(SmallUShort.High, Serializer.Deserialize<UShortHolderW>("<UShortHolderW><S>High</S></UShortHolderW>")!.S);
        }

        [Fact]
        public async Task Contract_cache_first_publication_is_thread_safe()
        {
            // Test-exclusive types; the first eight arrivals rendezvous at FIRST use so the contract build
            // genuinely races. The wait is bounded and only those eight synchronize: a worker that throws
            // on defect fails instead of leaving survivors blocked forever at the barrier (re-review).
            // Eight dedicated tasks guarantee real concurrency (index-conditioned barriers can deadlock
            // under range partitioning - observed). Each arrival is bounded, so a defect fails the fact
            // instead of hanging it.
            var go = new ManualResetEventSlim(false);
            int arrived = 0;
            Task[] racers = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            {
                if (Interlocked.Increment(ref arrived) == 8) go.Set();
                Assert.True(go.Wait(TimeSpan.FromSeconds(30)), "First-publication rendezvous timed out.");
                Assert.Contains("<P>B A C</P>", XmlOf(new ConcHolderW { P = (ConcPerm)3 }));
                Assert.Equal((ConcPerm)3, Serializer.Deserialize<ConcHolderW>("<ConcHolderW><P>A B C</P></ConcHolderW>")!.P);
            })).ToArray();
            await Task.WhenAll(racers); // each racer is bounded internally; a defect fails the fact here
        }

        [Fact]
        public void Signed_members_decompose_in_declaration_order()
        {
            Assert.Contains("<P>Neg One</P>", XmlOf(new SignedHolder { P = (SignedPerm)(-1) }));
        }

        [Fact]
        public void Zero_without_zero_member_formats_empty_text()
        {
            // Stock self-closes the element when the enum text is empty (oracle runs 1-3); #392 aligned the
            // library writer with that spelling instead of committing an explicit close.
            string xml = XmlOf(new NoZeroHolder());
            Assert.Contains("<P />", xml);
        }

        [Fact]
        public void Ulong_backed_enum_with_oversized_member_is_rejected_wholesale()
        {
            // Stock converts every member through IConvertible.ToInt64 at model construction, so ANY value —
            // the default, a defined low member or an undefined one — throws with the same message (oracle runs 6-7).
            string message = "Value was either too large or too small for an Int64.";
            Assert.Equal(message, Assert.Throws<OverflowException>(() => XmlOf(new HugeHolder())).Message);
            Assert.Equal(message, Assert.Throws<OverflowException>(() => XmlOf(new HugeHolder { H = HugeValue.Lo })).Message);
            Assert.Equal(message, Assert.Throws<OverflowException>(() => XmlOf(new HugeHolder { H = (HugeValue)2 })).Message);
            Assert.Equal(message, Assert.Throws<OverflowException>(() => XmlOf(new HugeHolder { H = HugeValue.Hi })).Message);
            // Reads reject the same way, even for a defined member name (oracle run 7).
            Assert.Equal(message, Assert.Throws<OverflowException>(
                () => Serializer.Deserialize<HugeHolder>("<HugeHolder><H>Lo</H></HugeHolder>")).Message);
        }

        [Fact]
        public void Ulong_backed_enum_with_members_all_within_int64_is_accepted()
        {
            // Oracle run 8: stock accepts defined-member writes and reads for ulong-backed enums whose
            // members all fit Int64 — the oversized-member guard must not over-reject them; zero without a
            // zero member still throws like any other ordinary enum (stock message shape, bare display).
            Assert.Contains("<H>B</H>", XmlOf(new SafeHugeHolder { H = SafeHuge.B }));
            Assert.Equal(SafeHuge.B, Serializer.Deserialize<SafeHugeHolder>("<SafeHugeHolder><H>B</H></SafeHugeHolder>")!.H);
            var ex = Assert.Throws<InvalidOperationException>(() => XmlOf(new SafeHugeHolder()));
            Assert.Equal("Instance validation error: '0' is not a valid value for SafeHuge.", ex.Message);
        }

        // ---- reads: ordinary enum exact-name-only ----

        [Theory]
        [InlineData("Red")]
        [InlineData("Green")]
        [InlineData("Blue")]
        public void Ordinary_exact_member_name_reads(string name)
        {
            var holder = Serializer.Deserialize<ColorHolder>(Element(name));
            Assert.Equal(name, holder!.E.ToString());
        }

        [Theory]
        [InlineData("green")]      // case variant
        [InlineData("7")]          // numeric
        [InlineData("1")]          // defined numeric still rejects (stock-observed)
        [InlineData("Red, Green")] // comma list on a non-Flags enum
        [InlineData("Red Green")]  // space multi-token: no OR semantics for ordinary enums
        [InlineData("")]           // empty text
        [InlineData("Purple")]     // unknown name
        public void Ordinary_non_member_name_text_rejects(string text)
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<ColorHolder>(Element(text)));
            Assert.Equal($"Instance validation error: '{text}' is not a valid value for WireColor.", ex.Message);
        }

        [Fact]
        public void Ordinary_padded_member_name_rejects_without_trimming()
        {
            // Stock does NOT trim enum values: '  Green  ' fails with the padded text in the message.
            var ex = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<ColorHolder>(Element("  Green  ")));
            Assert.Equal("Instance validation error: '  Green  ' is not a valid value for WireColor.", ex.Message);
        }

        // ---- reads: [Flags] whitespace tokens OR-combined ----

        [Theory]
        [InlineData("Read Write", "Read, Write")]
        [InlineData("Read Write Execute", "Read, Write, Execute")]
        [InlineData("None Read", "Read")]          // None contributes nothing
        [InlineData("Read Read", "Read")]          // duplicates allowed
        [InlineData("  Read Write  ", "Read, Write")] // padding trimmed by token split
        [InlineData("Read", "Read")]
        public void Flags_whitespace_tokens_combine(string text, string expected)
        {
            var holder = Serializer.Deserialize<PermHolder>(PermElement(text));
            Assert.Equal(expected, holder!.P.ToString());
        }

        [Theory]
        [InlineData("Read, Write")]   // commas never split flag tokens
        [InlineData("3")]             // numeric rejected even for a defined combination
        [InlineData("read write")]   // case-sensitive tokens
        [InlineData("Read Purple")]  // unknown token names itself in the error
        public void Flags_non_token_text_rejects(string text)
        {
            Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<PermHolder>(PermElement(text)));
        }

        [Fact]
        public void Flags_bad_token_error_names_the_offending_token()
        {
            // Flags reads name the type with C# symbol display ("global::..."), stock-observed.
            var ex = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<PermHolder>(PermElement("Read Purple")));
            Assert.Equal("Instance validation error: 'Purple' is not a valid value for global::WirePerm.", ex.Message);
        }

        [Theory]
        [InlineData("AB C")]   // decomposition output reads back
        [InlineData("C AB")]  // token order never matters
        public void Composite_flags_text_reads_in_any_token_order(string text)
        {
            var holder = Serializer.Deserialize<CompHolderW>("<CompHolderW><E>" + text + "</E></CompHolderW>");
            Assert.Equal((WireComp)7, holder!.E);
        }

        [Fact]
        public void Composite_flags_unknown_token_uses_symbol_display()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<CompHolderW>("<CompHolderW><E>AC</E></CompHolderW>"));
            Assert.Equal("Instance validation error: 'AC' is not a valid value for global::WireComp.", ex.Message);
        }

        [Fact]
        public void Empty_and_whitespace_flags_text_reads_as_zero()
        {
            // Stock reads empty or whitespace-only flags text as zero without throwing (oracle04 run 5).
            var empty = Serializer.Deserialize<NoZeroHolder>("<NoZeroHolder><P></P></NoZeroHolder>");
            Assert.Equal((NoZeroPerm)0, empty!.P);
            var blank = Serializer.Deserialize<NoZeroHolder>("<NoZeroHolder><P>   </P></NoZeroHolder>");
            Assert.Equal((NoZeroPerm)0, blank!.P);
        }

        [Fact]
        public void Signed_flag_tokens_read_in_any_order()
        {
            var holder = Serializer.Deserialize<SignedHolder>("<SignedHolder><P>One Neg</P></SignedHolder>");
            Assert.Equal((SignedPerm)(-1), holder!.P);
        }

        // ---- nested-type message displays (oracle04 run 5) ----

        [Fact]
        public void Nested_ordinary_write_error_uses_dot_separated_full_name()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => XmlOf(new NestedPlainHolderW { E = (WireOuter.Inner)9 }));
            Assert.Equal("Instance validation error: '9' is not a valid value for WireOuter.Inner.", ex.Message);
        }

        [Fact]
        public void Nested_ordinary_read_error_uses_bare_name()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<NestedPlainHolderW>("<NestedPlainHolderW><E>C</E></NestedPlainHolderW>"));
            Assert.Equal("Instance validation error: 'C' is not a valid value for Inner.", ex.Message);
        }

        [Fact]
        public void Nested_flags_read_error_uses_symbol_display()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<NestedFlHolderW>("<NestedFlHolderW><F>Z</F></NestedFlHolderW>"));
            Assert.Equal("Instance validation error: 'Z' is not a valid value for global::WireOuter.IF.", ex.Message);
        }

        // ---- nullable and member-route coverage ----

        [Fact]
        public void Nullable_enum_round_trips_value_and_nil()
        {
            string withValue = Serializer.Serialize(new NullableColorHolder { E = WireColor.Green });
            Assert.Contains("<E>Green</E>", withValue);
            Assert.Equal(WireColor.Green, Serializer.Deserialize<NullableColorHolder>(withValue)!.E);

            string nil = "<NullableColorHolder xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><E xsi:nil=\"true\" /></NullableColorHolder>";
            Assert.Null(Serializer.Deserialize<NullableColorHolder>(nil)!.E);
        }

        [Fact]
        public void Enum_members_inside_complex_contracts_follow_the_same_contract()
        {
            // Attribute route binds through the scalar codec on both write and read.
            string attr = Serializer.Serialize(new ComplexHolder { E = WireColor.Green });
            Assert.Contains("e=\"Green\"", attr);
            Assert.Equal(WireColor.Green, Serializer.Deserialize<ComplexHolder>(attr)!.E);
            Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<ComplexHolder>("<ComplexHolder e=\"7\" />"));
        }

        // ---- round-trip closure ----

        [Theory]
        [InlineData(WireColor.Red)]
        [InlineData(WireColor.Green)]
        [InlineData(WireColor.Blue)]
        public void Ordinary_round_trips_through_element_text(WireColor value)
        {
            string xml = Serializer.Serialize(new ColorHolder { E = value });
            Assert.Equal(value, Serializer.Deserialize<ColorHolder>(xml)!.E);
        }

        public static IEnumerable<object[]> FlagValues =>
        [
            [WirePerm.None],
            [WirePerm.Read],
            [WirePerm.Read | WirePerm.Write],
            [WirePerm.Execute | WirePerm.Read | WirePerm.Write],
        ];

        [Theory]
        [MemberData(nameof(FlagValues))]
        public void Flags_round_trip_through_element_text(WirePerm value)
        {
            string xml = Serializer.Serialize(new PermHolder { P = value });
            Assert.Equal(value, Serializer.Deserialize<PermHolder>(xml)!.P);
        }

        [Fact]
        public void Composite_alias_and_signed_shapes_round_trip()
        {
            var comp = Serializer.Serialize(new CompHolderW { E = (WireComp)7 });
            Assert.Equal((WireComp)7, Serializer.Deserialize<CompHolderW>(comp)!.E);

            var rw = Serializer.Serialize(new RwHolder { P = RwPerm.ReadWrite });
            Assert.Equal(RwPerm.ReadWrite, Serializer.Deserialize<RwHolder>(rw)!.P);

            var alias = Serializer.Serialize(new AliasHolder { P = (AliasPerm)3 });
            Assert.Equal((AliasPerm)3, Serializer.Deserialize<AliasHolder>(alias)!.P);

            var signed = Serializer.Serialize(new SignedHolder { P = (SignedPerm)(-1) });
            Assert.Equal((SignedPerm)(-1), Serializer.Deserialize<SignedHolder>(signed)!.P);

            // Zero without a zero member round-trips through the empty element text.
            var noZero = Serializer.Serialize(new NoZeroHolder());
            Assert.Equal((NoZeroPerm)0, Serializer.Deserialize<NoZeroHolder>(noZero)!.P);
        }
    }
}
