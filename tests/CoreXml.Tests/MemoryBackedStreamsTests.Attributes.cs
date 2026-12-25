using System.Text;
using CoreXml;
using Xunit;

namespace CoreXml.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed partial class MemoryBackedStreamsTests
{
    [Theory]
    [InlineData(24)]
    [InlineData(25)]
    [InlineData(256)]
    [InlineData(4096)]
    public void Wide_start_tags_find_inline_and_spilled_duplicates(int count)
    {
        string attributes = string.Concat(Enumerable.Range(0, count).Select(i => $" a{i}='v'"));
        string prefix = $"<r{attributes}";
        var state = new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxAttributes = count + 1 });
        foreach (bool segmented in new[] { false, true })
        {
            Assert.Equal(count + 2, CountAttributes($"{prefix} A0='v'><x a0='new'/></r>", state, segmented));
            foreach (int index in new[] { 0, 23, count - 1 })
            {
                string duplicate = $"{prefix} a{index}='other'/>";
                Assert.Equal("Duplicate attribute name.",
                    Assert.Throws<FormatException>(() => CountAttributes(duplicate, state, segmented)).Message);
                var limit = new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxAttributes = count });
                Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded,
                    Assert.Throws<XmlProcessingException>(() => CountAttributes(duplicate, limit, segmented)).FailureKind);
            }
        }
    }

    [Fact]
    public void Overflow_names_and_state_snapshots_preserve_exact_bytes_and_independent_continuations()
    {
        string large = new('x', 300);
        string prefix = $"<r {large}='value' é='1' e\u0301='2' v='3'";
        var reader = new Utf8XmlReader(Encoding.UTF8.GetBytes(prefix), isFinalBlock: false);
        while (reader.Read()) { }
        Assert.Equal(Encoding.UTF8.GetByteCount(prefix), reader.BytesConsumed);
        var state = reader.CurrentState;
        foreach (bool segmented in new[] { false, true })
        {
            Assert.Equal(1, CountAttributes($" {large}y='4'/>", state, segmented));
            Assert.Equal(1, CountAttributes($" {large}y='4'/>", state, segmented));
            foreach (string name in new[] { large, "é", "v" })
                Assert.Throws<FormatException>(() => CountAttributes($" {name}='4'/>", state, segmented));
        }
        Assert.Equal(1, CountAttributes(" v2='4'/>", reader.CurrentState, false));
    }

    [Fact]
    public void Packed_keys_distinguish_utf8_bytes_lengths_and_long_suffixes_after_growth()
    {
        string[] names = ["a", "aa", "aaa", "aaaa", "aaaaa", "aaaaaa", "aaaaaaa", "aaaaaaaa",
            "aaaaaaaaa", "aaaaaaaaab", "éééé", "ééééx", "ééééy", "π", "πx", "πxxxxxx"];
        string prefix = "<r" + string.Concat(Enumerable.Range(0, 128).Select(i => $" f{i}='v'"))
            + string.Concat(names.Select(name => $" {name}='x'"));
        var reader = new Utf8XmlReader(Encoding.UTF8.GetBytes(prefix), isFinalBlock: false);
        while (reader.Read()) { }
        var state = reader.CurrentState;
        Assert.Equal(1, CountAttributes(" aaaaaaab='y'/>", state, true));
        Assert.Equal(1, CountAttributes(" aaaaaaab='y'/>", state, false));
        foreach (string name in names)
        {
            Assert.Throws<FormatException>(() => CountAttributes($" {name}='x'/>", state, true));
            Assert.Throws<FormatException>(() => CountAttributes($" {name}='y'/>", state, false));
        }
    }

    [Fact]
    public void Long_attribute_names_keep_all_pages_and_giant_keys_across_resume()
    {
        string[] names = [new string('x', 4096), new string('y', 4097), new string('z', 65537),
            .. Enumerable.Range(0, 1024).Select(i => $"fieldKey{i}")];
        string xml = "<r" + string.Concat(names.Select(x => $" {x}='v'"));
        var options = new Utf8XmlReaderOptions { MaxNameLength = 70000, MaxAttributes = names.Length + 3 };
        var reader = new Utf8XmlReader(Encoding.UTF8.GetBytes(xml), isFinalBlock: false,
            state: new Utf8XmlReaderState(options));
        while (reader.Read()) { }
        Assert.Equal(xml.Length, reader.BytesConsumed);
        var state = reader.CurrentState;
        foreach (string name in new[] { names[0], names[1], names[2], names[3], names[512], names[^1] })
            Assert.Equal("Duplicate attribute name.",
                Assert.Throws<FormatException>(() => CountAttributes($" {name}='again'/>", state, false)).Message);
        Assert.Equal(1, CountAttributes($" {names[2]}x='different'/>", state, false));

        var first = new Utf8XmlReader(" firstbranch='x'"u8, isFinalBlock: false, state: state);
        while (first.Read()) { }
        Assert.Equal(1, CountAttributes(" otherbranch='y'/>", state, true));
        var branch = first.CurrentState;
        Assert.Throws<FormatException>(() => CountAttributes(" firstbranch='z'/>", branch, true));
        Assert.Equal(1, CountAttributes(" firstbranch='v'/>", state, false));
    }

    [Fact]
    public void Resuming_a_partial_page_preserves_the_parent_reader_and_its_later_insertions()
    {
        string xml = $"<r {new string('x', 256)}='v' fieldKey1='v' parentKey='v'/>";
        var original = new Utf8XmlReader(Encoding.UTF8.GetBytes(xml));
        Assert.True(original.Read());
        Assert.True(original.Read());
        Assert.True(original.Read());
        Assert.True(original.NameEquals("fieldKey1"u8));
        var snapshot = original.CurrentState;
        Assert.True(original.Read());
        Assert.True(original.NameEquals("parentKey"u8));

        Assert.Equal(1, CountAttributes(" branchKey='v'/>", snapshot, false));
        var parent = original.CurrentState;
        Assert.Throws<FormatException>(() => CountAttributes(" parentKey='again'/>", parent, false));
        Assert.Equal(1, CountAttributes(" branchKey='v'/>", parent, true));
        Assert.Equal(1, CountAttributes(" parentKey='v'/>", snapshot, true));
    }

    [Fact]
    public void Failed_skip_restores_the_original_spilled_attribute_set()
    {
        string prefix = "<r" + string.Concat(Enumerable.Range(0, 30).Select(i => $" a{i}='x'"));
        var reader = new Utf8XmlReader(Encoding.UTF8.GetBytes(prefix + " extra='y'><x>"), isFinalBlock: false);
        Assert.True(reader.Read());
        for (int i = 0; i < 30; i++) Assert.True(reader.Read());
        long before = reader.BytesConsumed;
        Assert.False(reader.TrySkip());
        Assert.Equal(before, reader.BytesConsumed);
        Assert.True(reader.Read());
        Assert.True(reader.NameEquals("extra"u8));
        var state = reader.CurrentState;
        Assert.Throws<FormatException>(() => CountAttributes(" a29='again'/>", state, false));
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

    [Fact]
    public void Two_dozen_short_attribute_names_allocate_nothing()
    {
        byte[] data = Encoding.UTF8.GetBytes("<r" +
            string.Concat(Enumerable.Range(0, 24).Select(i => $" a{i}=''")) + "/>");
        for (int i = 0; i < 40; i++)
            Consume(data);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int total = 0;
        for (int i = 0; i < 64; i++) total += Consume(data);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(24 * 64, total);
        Assert.Equal(0, allocated);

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
