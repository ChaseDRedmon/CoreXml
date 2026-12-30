using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class MemoryBackedStreamsTests
{
    [TestCase(24)]
    [TestCase(25)]
    [TestCase(256)]
    [TestCase(4096)]
    public void Wide_start_tags_find_inline_and_spilled_duplicates(int count)
    {
        string attributes = string.Concat(Enumerable.Range(0, count).Select(i => $" a{i}='v'"));
        string prefix = $"<r{attributes}";
        var state = new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxAttributes = count + 1 });
        foreach (bool segmented in new[] { false, true })
        {
            CountAttributes($"{prefix} A0='v'><x a0='new'/></r>", state, segmented).ShouldBe(count + 2);
            foreach (int index in new[] { 0, 23, count - 1 })
            {
                string duplicate = $"{prefix} a{index}='other'/>";
                ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => CountAttributes(duplicate, state, segmented)).Message.ShouldBe("Duplicate attribute name.");
                var limit = new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxAttributes = count });
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => CountAttributes(duplicate, limit, segmented)).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
            }
        }
    }

    [Test]
    public void Overflow_names_and_state_snapshots_preserve_exact_bytes_and_independent_continuations()
    {
        string large = new('x', 300);
        string prefix = $"<r {large}='value' é='1' e\u0301='2' v='3'";
        var reader = new Utf8XmlReader(Encoding.UTF8.GetBytes(prefix), isFinalBlock: false);
        while (reader.Read()) { }
        reader.BytesConsumed.ShouldBe(Encoding.UTF8.GetByteCount(prefix));
        var state = reader.CurrentState;
        foreach (bool segmented in new[] { false, true })
        {
            CountAttributes($" {large}y='4'/>", state, segmented).ShouldBe(1);
            CountAttributes($" {large}y='4'/>", state, segmented).ShouldBe(1);
            foreach (string name in new[] { large, "é", "v" })
                ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => CountAttributes($" {name}='4'/>", state, segmented));
        }
        CountAttributes(" v2='4'/>", reader.CurrentState, false).ShouldBe(1);
    }

    [Test]
    public void Packed_keys_distinguish_utf8_bytes_lengths_and_long_suffixes_after_growth()
    {
        string[] names = ["a", "aa", "aaa", "aaaa", "aaaaa", "aaaaaa", "aaaaaaa", "aaaaaaaa",
            "aaaaaaaaa", "aaaaaaaaab", "éééé", "ééééx", "ééééy", "π", "πx", "πxxxxxx"];
        string prefix = "<r" + string.Concat(Enumerable.Range(0, 128).Select(i => $" f{i}='v'"))
            + string.Concat(names.Select(name => $" {name}='x'"));
        var reader = new Utf8XmlReader(Encoding.UTF8.GetBytes(prefix), isFinalBlock: false);
        while (reader.Read()) { }
        var state = reader.CurrentState;
        CountAttributes(" aaaaaaab='y'/>", state, true).ShouldBe(1);
        CountAttributes(" aaaaaaab='y'/>", state, false).ShouldBe(1);
        foreach (string name in names)
        {
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => CountAttributes($" {name}='x'/>", state, true));
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => CountAttributes($" {name}='y'/>", state, false));
        }
    }

    [Test]
    public void Long_attribute_names_keep_all_pages_and_giant_keys_across_resume()
    {
        string[] names = [new string('x', 4096), new string('y', 4097), new string('z', 65537),
            .. Enumerable.Range(0, 1024).Select(i => $"fieldKey{i}")];
        string xml = "<r" + string.Concat(names.Select(x => $" {x}='v'"));
        var options = new Utf8XmlReaderOptions { MaxNameLength = 70000, MaxAttributes = names.Length + 3 };
        var reader = new Utf8XmlReader(Encoding.UTF8.GetBytes(xml), isFinalBlock: false,
            state: new Utf8XmlReaderState(options));
        while (reader.Read()) { }
        reader.BytesConsumed.ShouldBe(xml.Length);
        var state = reader.CurrentState;
        foreach (string name in new[] { names[0], names[1], names[2], names[3], names[512], names[^1] })
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => CountAttributes($" {name}='again'/>", state, false)).Message.ShouldBe("Duplicate attribute name.");
        CountAttributes($" {names[2]}x='different'/>", state, false).ShouldBe(1);

        var first = new Utf8XmlReader(" firstbranch='x'"u8, isFinalBlock: false, state: state);
        while (first.Read()) { }
        CountAttributes(" otherbranch='y'/>", state, true).ShouldBe(1);
        var branch = first.CurrentState;
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => CountAttributes(" firstbranch='z'/>", branch, true));
        CountAttributes(" firstbranch='v'/>", state, false).ShouldBe(1);
    }

    [Test]
    public void Resuming_a_partial_page_preserves_the_parent_reader_and_its_later_insertions()
    {
        string xml = $"<r {new string('x', 256)}='v' fieldKey1='v' parentKey='v'/>";
        var original = new Utf8XmlReader(Encoding.UTF8.GetBytes(xml));
        original.Read().ShouldBeTrue();
        original.Read().ShouldBeTrue();
        original.Read().ShouldBeTrue();
        original.NameEquals("fieldKey1"u8).ShouldBeTrue();
        var snapshot = original.CurrentState;
        original.Read().ShouldBeTrue();
        original.NameEquals("parentKey"u8).ShouldBeTrue();

        CountAttributes(" branchKey='v'/>", snapshot, false).ShouldBe(1);
        var parent = original.CurrentState;
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => CountAttributes(" parentKey='again'/>", parent, false));
        CountAttributes(" branchKey='v'/>", parent, true).ShouldBe(1);
        CountAttributes(" parentKey='v'/>", snapshot, true).ShouldBe(1);
    }

    [Test]
    public void Failed_skip_restores_the_original_spilled_attribute_set()
    {
        string prefix = "<r" + string.Concat(Enumerable.Range(0, 30).Select(i => $" a{i}='x'"));
        var reader = new Utf8XmlReader(Encoding.UTF8.GetBytes(prefix + " extra='y'><x>"), isFinalBlock: false);
        reader.Read().ShouldBeTrue();
        for (int i = 0; i < 30; i++) reader.Read().ShouldBeTrue();
        long before = reader.BytesConsumed;
        reader.TrySkip().ShouldBeFalse();
        reader.BytesConsumed.ShouldBe(before);
        reader.Read().ShouldBeTrue();
        reader.NameEquals("extra"u8).ShouldBeTrue();
        var state = reader.CurrentState;
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => CountAttributes(" a29='again'/>", state, false));
    }

    private static int CountAttributes(string xml, Utf8XmlReaderState state, bool segmented)
    {
        byte[] data = Encoding.UTF8.GetBytes(xml);
        var reader = segmented
            ? new Utf8XmlReader(BuildSegmentedSequence(data, [1, 3, 2], includeEmptySegments: true), state: state)
            : new Utf8XmlReader(data, state: state);
        int count = 0;
        while (reader.Read())
            if (reader.TokenType == XmlTokenType.Attribute) count++;
        return count;
    }

    [Test]
    [NonParallelizable]
    public void Two_dozen_short_attribute_names_allocate_nothing()
    {
        byte[] data = Encoding.UTF8.GetBytes("<r" +
            string.Concat(Enumerable.Range(0, 24).Select(i => $" a{i}=''")) + "/>");
        long minAllocated = long.MaxValue;
        int total = 0;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            for (int i = 0; i < 40; i++)
                Consume(data);
            long before = GC.GetAllocatedBytesForCurrentThread();
            total = 0;
            for (int i = 0; i < 64; i++) total += Consume(data);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated < minAllocated)
                minAllocated = allocated;
            if (minAllocated == 0)
                break;
        }
        total.ShouldBe(24 * 64);
        minAllocated.ShouldBe(0);

        static int Consume(byte[] data)
        {
            int count = 0;
            var reader = new Utf8XmlReader(data);
            while (reader.Read())
                if (reader.TokenType == XmlTokenType.Attribute) count++;
            return count;
        }
    }
}
