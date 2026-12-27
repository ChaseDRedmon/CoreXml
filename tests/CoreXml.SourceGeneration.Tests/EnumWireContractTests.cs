using CoreXml;
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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

namespace CoreXml.Tests
{
    public sealed class EnumWireContractTests
    {
        private static string XmlOf<T>(T value) => Serializer.Serialize(value);

        private static string Element(string inner) => "<ColorHolder><E>" + inner + "</E></ColorHolder>";
        private static string PermElement(string inner) => "<PermHolder><P>" + inner + "</P></PermHolder>";

        // ---- writes: defined values ----

        [Test]
        public void Ordinary_defined_value_writes_member_name()
        {
            XmlOf(new ColorHolder { E = WireColor.Green }).ShouldContain("<E>Green</E>",Shouldly.Case.Sensitive);
        }

        [Test]
        public void Flags_combination_writes_space_separated_in_declaration_order()
        {
            // WirePerm is declared in ascending order, so this also matches stock for this shape.
            string xml = XmlOf(new PermHolder { P = WirePerm.Execute | WirePerm.Read | WirePerm.Write });
            xml.ShouldContain("<P>Read Write Execute</P>",Shouldly.Case.Sensitive);
        }

        [Test]
        public void Flags_decomposition_follows_declaration_not_value_order()
        {
            // Stock emits declaration order even when values are out of order (oracle run 6: bigflags 15 -> "Z A M S").
            string xml = XmlOf(new BigFlagHolder { P = (BigPerm)15 });
            xml.ShouldContain("<P>Z A M S</P>",Shouldly.Case.Sensitive);
        }

        [Test]
        public void Flags_none_writes_None()
        {
            XmlOf(new PermHolder { P = WirePerm.None }).ShouldContain("<P>None</P>",Shouldly.Case.Sensitive);
        }

        // ---- writes: undefined values throw in the stock shape ----

        [Test]
        public void Ordinary_undefined_value_throws_stock_validation_error()
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlOf(new ColorHolder { E = (WireColor)7 }));
            ex.Message.ShouldBe("Instance validation error: '7' is not a valid value for WireColor.");
        }

        [Test]
        public void Flags_undefined_bit_throws_stock_validation_error()
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlOf(new PermHolder { P = (WirePerm)8 }));
            ex.Message.ShouldStartWith("Instance validation error: '8' is not a valid value for WirePerm.",Shouldly.Case.Sensitive);
        }
        [TestCase(WireComp.AB,"<E>AB</E>")]              // one fully-contained member: the name itself
        [TestCase((WireComp)7,"<E>AB C</E>")]           // multi-member composite, ascending value order
        public void Composite_flag_values_write_contained_member_names(WireComp value, string expected)
        {
            XmlOf(new CompHolderW { E = value }).ShouldContain(expected,Shouldly.Case.Sensitive);
        }
        [TestCase((WireComp)5)]                          // C alone covers only bit 4; the stray bit 1 rejects
        [TestCase((WireComp)1)]                         // AB(=3) is never partially emitted; nothing contains bit 1
        public void Composite_flag_values_with_uncovered_bits_throw(WireComp value)
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlOf(new CompHolderW { E = value }));
            ex.Message.ShouldBe($"Instance validation error: '{(long)value}' is not a valid value for WireComp.");
        }

        [Test]
        public void Exact_defined_composite_name_wins_before_decomposition()
        {
            // Stock emits the declared composite "ReadWrite", not its decomposition "Read Write".
            XmlOf(new RwHolder { P = RwPerm.ReadWrite }).ShouldContain("<P>ReadWrite</P>",Shouldly.Case.Sensitive);
        }

        [Test]
        public void Alias_members_all_emit_and_exact_match_uses_first_declared_name()
        {
            XmlOf(new AliasHolder { P = (AliasPerm)1 }).ShouldContain("<P>A</P>",Shouldly.Case.Sensitive);  // A and B share value 1; first declared wins
            XmlOf(new AliasHolder { P = (AliasPerm)3 }).ShouldContain("<P>A B C</P>",Shouldly.Case.Sensitive); // stock emits every contained member, aliases included
        }

        [Test]
        public void Equal_value_aliases_keep_declaration_order_when_reversed()
        {
            // Same values as AliasPerm with the tied pair declared B-then-A; stock follows metadata order (oracle runs 6-7).
            XmlOf(new AliasRevHolder { P = (AliasRev)1 }).ShouldContain("<P>B</P>",Shouldly.Case.Sensitive);
            XmlOf(new AliasRevHolder { P = (AliasRev)3 }).ShouldContain("<P>B A C</P>",Shouldly.Case.Sensitive);
        }
        [Test]
        public void Cached_contracts_stay_consistent_across_interleaved_types()
        {
            // The per-type contract cache must not leak state between enums or across calls.
            for (int round = 0; round < 5; round++)
            {
                XmlOf(new ColorHolder { E = WireColor.Green }).ShouldContain("<E>Green</E>",Shouldly.Case.Sensitive);
                XmlOf(new AliasRevHolder { P = (AliasRev)3 }).ShouldContain("<P>B A C</P>",Shouldly.Case.Sensitive);
                XmlOf(new BigFlagHolder { P = (BigPerm)15 }).ShouldContain("<P>Z A M S</P>",Shouldly.Case.Sensitive);
                Serializer.Deserialize<PermHolder>(PermElement("Write Read"))!.P.ShouldBe(WirePerm.Read | WirePerm.Write);
            }
        }

        [Test]
        public void Narrow_underlying_types_round_trip_through_the_cached_contract()
        {
            // The cached path builds values with Enum.ToObject(long); byte/ushort members must survive it.
            XmlOf(new ByteHolderW { B = TinyByte.Max }).ShouldContain("<B>Max</B>",Shouldly.Case.Sensitive);
            Serializer.Deserialize<ByteHolderW>("<ByteHolderW><B>Max</B></ByteHolderW>")!.B.ShouldBe(TinyByte.Max);
            XmlOf(new UShortHolderW { S = SmallUShort.High }).ShouldContain("<S>High</S>",Shouldly.Case.Sensitive);
            Serializer.Deserialize<UShortHolderW>("<UShortHolderW><S>High</S></UShortHolderW>")!.S.ShouldBe(SmallUShort.High);
        }

        [Test]
        public async Task Contract_cache_first_publication_is_thread_safe()
        {
            // All racers must reach first use together. Blocking a shared thread-pool
            // worker here can starve the very tasks needed to open the gate.
            const int RacerCount = 8;
            using var go = new ManualResetEventSlim(false);
            int arrived = 0;
            Task[] racers = Enumerable.Range(0, RacerCount).Select(_ => Task.Factory.StartNew(() =>
            {
                if (Interlocked.Increment(ref arrived) == RacerCount) go.Set();
                go.Wait(TimeSpan.FromSeconds(30)).ShouldBeTrue("First-publication rendezvous timed out.");
                XmlOf(new ConcHolderW { P = (ConcPerm)3 }).ShouldContain("<P>B A C</P>",Shouldly.Case.Sensitive);
                Serializer.Deserialize<ConcHolderW>("<ConcHolderW><P>A B C</P></ConcHolderW>")!.P.ShouldBe((ConcPerm)3);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            await Task.WhenAll(racers);
        }

        [Test]
        public void Signed_members_decompose_in_declaration_order()
        {
            XmlOf(new SignedHolder { P = (SignedPerm)(-1) }).ShouldContain("<P>Neg One</P>",Shouldly.Case.Sensitive);
        }

        [Test]
        public void Zero_without_zero_member_formats_empty_text()
        {
            // Stock self-closes the element when the enum text is empty (oracle runs 1-3); #392 aligned the
            // library writer with that spelling instead of committing an explicit close.
            string xml = XmlOf(new NoZeroHolder());
            xml.ShouldContain("<P />",Shouldly.Case.Sensitive);
        }

        [Test]
        public void Ulong_backed_enum_with_oversized_member_is_rejected_wholesale()
        {
            // Stock converts every member through IConvertible.ToInt64 at model construction, so ANY value —
            // the default, a defined low member or an undefined one — throws with the same message (oracle runs 6-7).
            string message = "Value was either too large or too small for an Int64.";
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => XmlOf(new HugeHolder())).Message.ShouldBe(message);
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => XmlOf(new HugeHolder { H = HugeValue.Lo })).Message.ShouldBe(message);
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => XmlOf(new HugeHolder { H = (HugeValue)2 })).Message.ShouldBe(message);
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => XmlOf(new HugeHolder { H = HugeValue.Hi })).Message.ShouldBe(message);
            // Reads reject the same way, even for a defined member name (oracle run 7).
            ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(                () => Serializer.Deserialize<HugeHolder>("<HugeHolder><H>Lo</H></HugeHolder>")).Message.ShouldBe(message);
        }

        [Test]
        public void Ulong_backed_enum_with_members_all_within_int64_is_accepted()
        {
            // Oracle run 8: stock accepts defined-member writes and reads for ulong-backed enums whose
            // members all fit Int64 — the oversized-member guard must not over-reject them; zero without a
            // zero member still throws like any other ordinary enum (stock message shape, bare display).
            XmlOf(new SafeHugeHolder { H = SafeHuge.B }).ShouldContain("<H>B</H>",Shouldly.Case.Sensitive);
            Serializer.Deserialize<SafeHugeHolder>("<SafeHugeHolder><H>B</H></SafeHugeHolder>")!.H.ShouldBe(SafeHuge.B);
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlOf(new SafeHugeHolder()));
            ex.Message.ShouldBe("Instance validation error: '0' is not a valid value for SafeHuge.");
        }
        [TestCase("Red")]
        [TestCase("Green")]
        [TestCase("Blue")]
        public void Ordinary_exact_member_name_reads(string name)
        {
            var holder = Serializer.Deserialize<ColorHolder>(Element(name));
            holder!.E.ToString().ShouldBe(name);
        }
        [TestCase("green")]      // case variant
        [TestCase("7")]          // numeric
        [TestCase("1")]          // defined numeric still rejects (stock-observed)
        [TestCase("Red, Green")] // comma list on a non-Flags enum
        [TestCase("Red Green")]  // space multi-token: no OR semantics for ordinary enums
        [TestCase("")]           // empty text
        [TestCase("Purple")]     // unknown name
        public void Ordinary_non_member_name_text_rejects(string text)
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<ColorHolder>(Element(text)));
            ex.Message.ShouldBe("Instance validation error: XML value is not a valid value for WireColor.");
        }

        [Test]
        public void Ordinary_padded_member_name_rejects_without_trimming()
        {
            // Stock does NOT trim enum values: '  Green  ' fails without echoing raw input.
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<ColorHolder>(Element("  Green  ")));
            ex.Message.ShouldBe("Instance validation error: XML value is not a valid value for WireColor.");
        }
        [TestCase("Read Write","Read, Write")]
        [TestCase("Read Write Execute","Read, Write, Execute")]
        [TestCase("None Read","Read")]          // None contributes nothing
        [TestCase("Read Read","Read")]          // duplicates allowed
        [TestCase("  Read Write  ","Read, Write")] // padding trimmed by token split
        [TestCase("Read","Read")]
        public void Flags_whitespace_tokens_combine(string text, string expected)
        {
            var holder = Serializer.Deserialize<PermHolder>(PermElement(text));
            holder!.P.ToString().ShouldBe(expected);
        }
        [TestCase("Read, Write")]   // commas never split flag tokens
        [TestCase("3")]             // numeric rejected even for a defined combination
        [TestCase("read write")]   // case-sensitive tokens
        [TestCase("Read Purple")]  // unknown token names itself in the error
        public void Flags_non_token_text_rejects(string text)
        {
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<PermHolder>(PermElement(text)));
        }

        [Test]
        public void Flags_bad_token_error_names_the_offending_token()
        {
            // Flags reads name the type with C# symbol display ("global::...") without echoing raw input.
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<PermHolder>(PermElement("Read Purple")));
            ex.Message.ShouldBe("Instance validation error: XML value is not a valid value for global::WirePerm.");
        }
        [TestCase("AB C")]   // decomposition output reads back
        [TestCase("C AB")]  // token order never matters
        public void Composite_flags_text_reads_in_any_token_order(string text)
        {
            var holder = Serializer.Deserialize<CompHolderW>("<CompHolderW><E>" + text + "</E></CompHolderW>");
            holder!.E.ShouldBe((WireComp)7);
        }

        [Test]
        public void Composite_flags_unknown_token_uses_symbol_display()
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<CompHolderW>("<CompHolderW><E>AC</E></CompHolderW>"));
            ex.Message.ShouldBe("Instance validation error: XML value is not a valid value for global::WireComp.");
        }

        [Test]
        public void Empty_and_whitespace_flags_text_reads_as_zero()
        {
            // Stock reads empty or whitespace-only flags text as zero without throwing (oracle04 run 5).
            var empty = Serializer.Deserialize<NoZeroHolder>("<NoZeroHolder><P></P></NoZeroHolder>");
            empty!.P.ShouldBe((NoZeroPerm)0);
            var blank = Serializer.Deserialize<NoZeroHolder>("<NoZeroHolder><P>   </P></NoZeroHolder>");
            blank!.P.ShouldBe((NoZeroPerm)0);
        }

        [Test]
        public void Signed_flag_tokens_read_in_any_order()
        {
            var holder = Serializer.Deserialize<SignedHolder>("<SignedHolder><P>One Neg</P></SignedHolder>");
            holder!.P.ShouldBe((SignedPerm)(-1));
        }

        // ---- nested-type message displays (oracle04 run 5) ----

        [Test]
        public void Nested_ordinary_write_error_uses_dot_separated_full_name()
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlOf(new NestedPlainHolderW { E = (WireOuter.Inner)9 }));
            ex.Message.ShouldBe("Instance validation error: '9' is not a valid value for WireOuter.Inner.");
        }

        [Test]
        public void Nested_ordinary_read_error_uses_bare_name()
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<NestedPlainHolderW>("<NestedPlainHolderW><E>C</E></NestedPlainHolderW>"));
            ex.Message.ShouldBe("Instance validation error: XML value is not a valid value for Inner.");
        }

        [Test]
        public void Nested_flags_read_error_uses_symbol_display()
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<NestedFlHolderW>("<NestedFlHolderW><F>Z</F></NestedFlHolderW>"));
            ex.Message.ShouldBe("Instance validation error: XML value is not a valid value for global::WireOuter.IF.");
        }

        // ---- nullable and member-route coverage ----

        [Test]
        public void Nullable_enum_round_trips_value_and_nil()
        {
            string withValue = Serializer.Serialize(new NullableColorHolder { E = WireColor.Green });
            withValue.ShouldContain("<E>Green</E>",Shouldly.Case.Sensitive);
            Serializer.Deserialize<NullableColorHolder>(withValue)!.E.ShouldBe(WireColor.Green);

            string nil = "<NullableColorHolder xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><E xsi:nil=\"true\" /></NullableColorHolder>";
            Serializer.Deserialize<NullableColorHolder>(nil)!.E.ShouldBeNull();
        }

        [Test]
        public void Enum_members_inside_complex_contracts_follow_the_same_contract()
        {
            // Attribute route binds through the scalar codec on both write and read.
            string attr = Serializer.Serialize(new ComplexHolder { E = WireColor.Green });
            attr.ShouldContain("e=\"Green\"",Shouldly.Case.Sensitive);
            Serializer.Deserialize<ComplexHolder>(attr)!.E.ShouldBe(WireColor.Green);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<ComplexHolder>("<ComplexHolder e=\"7\" />"));
        }
        [TestCase(WireColor.Red)]
        [TestCase(WireColor.Green)]
        [TestCase(WireColor.Blue)]
        public void Ordinary_round_trips_through_element_text(WireColor value)
        {
            string xml = Serializer.Serialize(new ColorHolder { E = value });
            Serializer.Deserialize<ColorHolder>(xml)!.E.ShouldBe(value);
        }

        public static IEnumerable<object[]> FlagValues =>
        [
            [WirePerm.None],
            [WirePerm.Read],
            [WirePerm.Read | WirePerm.Write],
            [WirePerm.Execute | WirePerm.Read | WirePerm.Write],
        ];
        [TestCaseSource(nameof(FlagValues))]
        public void Flags_round_trip_through_element_text(WirePerm value)
        {
            string xml = Serializer.Serialize(new PermHolder { P = value });
            Serializer.Deserialize<PermHolder>(xml)!.P.ShouldBe(value);
        }

        [Test]
        public void Composite_alias_and_signed_shapes_round_trip()
        {
            var comp = Serializer.Serialize(new CompHolderW { E = (WireComp)7 });
            Serializer.Deserialize<CompHolderW>(comp)!.E.ShouldBe((WireComp)7);

            var rw = Serializer.Serialize(new RwHolder { P = RwPerm.ReadWrite });
            Serializer.Deserialize<RwHolder>(rw)!.P.ShouldBe(RwPerm.ReadWrite);

            var alias = Serializer.Serialize(new AliasHolder { P = (AliasPerm)3 });
            Serializer.Deserialize<AliasHolder>(alias)!.P.ShouldBe((AliasPerm)3);

            var signed = Serializer.Serialize(new SignedHolder { P = (SignedPerm)(-1) });
            Serializer.Deserialize<SignedHolder>(signed)!.P.ShouldBe((SignedPerm)(-1));

            // Zero without a zero member round-trips through the empty element text.
            var noZero = Serializer.Serialize(new NoZeroHolder());
            Serializer.Deserialize<NoZeroHolder>(noZero)!.P.ShouldBe((NoZeroPerm)0);
        }
    }
}
