using System.Diagnostics;
using System.Text;
using CoreXml.CodeLists;
using Xunit;

namespace CoreXml.CodeLists.Tests;

public sealed class High1CodeListsHashSeedTests
{
    private static uint ComputeFnv1a32(ReadOnlySpan<byte> bytes)
    {
        uint hash = 2166136261u;
        for (int i = 0; i < bytes.Length; i++)
            hash = (hash ^ bytes[i]) * 16777619u;
        return hash;
    }

    private static List<string> BuildFnv1a32CollisionSet(int bitCount)
    {
        // Verified fixed-point blocks under 32-bit FNV-1a (fnv1a32(2166136261u, block) == 2166136261u).
        // Every concatenation of these blocks produces the exact same 32-bit FNV-1a hash (2166136261u).
        const string BlockA = "cmqhaeb3";
        const string BlockB = "anamaeej";
        Assert.Equal(2166136261u, ComputeFnv1a32(Encoding.ASCII.GetBytes(BlockA)));
        Assert.Equal(2166136261u, ComputeFnv1a32(Encoding.ASCII.GetBytes(BlockB)));

        int count = 1 << bitCount;
        var keys = new List<string>(count);
        for (int mask = 0; mask < count; mask++)
        {
            var sb = new StringBuilder(bitCount * 8);
            for (int bit = 0; bit < bitCount; bit++)
                sb.Append(((mask >> bit) & 1) == 0 ? BlockA : BlockB);
            keys.Add(sb.ToString());
        }

        return keys;
    }

    [Fact]
    public void Utf8OrdinalIndex_Fnv1a32CollisionSet_BuildsAndLooksUpCleanlyInLinearTime()
    {
        const int bitCount = 11; // 2,048 distinct keys sharing identical 32-bit FNV-1a hash
        List<string> collidingKeys = BuildFnv1a32CollisionSet(bitCount);
        int keyCount = collidingKeys.Count;

        // Prove all 2,048 distinct keys truly collide under unseeded 32-bit FNV-1a.
        uint expectedFnv = ComputeFnv1a32(Encoding.ASCII.GetBytes(collidingKeys[0]));
        for (int i = 1; i < collidingKeys.Count; i++)
            Assert.Equal(expectedFnv, ComputeFnv1a32(Encoding.ASCII.GetBytes(collidingKeys[i])));

        var sb = new StringBuilder(keyCount * 96);
        sb.Append("""
            <?xml version="1.0" encoding="utf-8"?>
            <gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/">
              <Identification><ShortName>CollisionTest</ShortName><Version>1.0</Version></Identification>
              <ColumnSet>
                <Column Id="code" Use="required"><ShortName>Code</ShortName><Data Type="string"/></Column>
                <Key Id="codeKey"><ShortName>CodeKey</ShortName><ColumnRef Ref="code"/></Key>
              </ColumnSet>
              <SimpleCodeList>
            """);
        foreach (string key in collidingKeys)
        {
            sb.Append("<Row><Value ColumnRef=\"code\"><SimpleValue>");
            sb.Append(key);
            sb.Append("</SimpleValue></Value></Row>");
        }
        sb.Append("</SimpleCodeList></gc:CodeList>");

        var sw = Stopwatch.StartNew();
        CodeListTable table = GenericodeReader.Read(sb.ToString());
        Assert.Equal(keyCount, table.RowCount);

        foreach (string key in collidingKeys)
        {
            byte[] utf8 = Encoding.ASCII.GetBytes(key);
            Assert.True(table.ContainsCode(utf8));
            Assert.True(table.TryGetRow(utf8, out CodeListRow? row));
            Assert.NotNull(row);
            Assert.True(row!.TryGetValue("code"u8, out string? cell));
            Assert.Equal(key, cell);
        }

        Assert.False(table.ContainsCode("not-present"u8));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Lookup over 2048 FNV-1a collisions took unexpectedly long: {sw.Elapsed}.");
    }

    [Fact]
    public void GenericodeAndCva_UnpairedSurrogatesAndInvalidUtf8_ThrowCodeListsSyntaxError()
    {
        string badGc = "<gc:CodeList xmlns:gc=\"http://docs.oasis-open.org/codelist/ns/genericode/1.0/\">bad\uD800</gc:CodeList>";
        CodeListsException gcStrEx = Assert.Throws<CodeListsException>(() => GenericodeReader.Read(badGc));
        Assert.Equal(CodeListsFailureKind.SyntaxError, gcStrEx.FailureKind);

        byte[] badGcBytes = [.. "<gc:CodeList xmlns:gc=\"http://docs.oasis-open.org/codelist/ns/genericode/1.0/\">"u8, 0xFF, .. "</gc:CodeList>"u8];
        CodeListsException gcBytesEx = Assert.Throws<CodeListsException>(() => GenericodeReader.Read(badGcBytes));
        Assert.Equal(CodeListsFailureKind.SyntaxError, gcBytesEx.FailureKind);

        string badCva = "<cva:ContextValueAssociation xmlns:cva=\"http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/\">bad\uDC00</cva:ContextValueAssociation>";
        CodeListsException cvaStrEx = Assert.Throws<CodeListsException>(() => CvaCompiler.Compile(badCva, _ => null));
        Assert.Equal(CodeListsFailureKind.SyntaxError, cvaStrEx.FailureKind);

        byte[] badCvaBytes = [.. "<cva:ContextValueAssociation xmlns:cva=\"http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/\">"u8, 0xFF, .. "</cva:ContextValueAssociation>"u8];
        CodeListsException cvaBytesEx = Assert.Throws<CodeListsException>(() => CvaCompiler.Compile(badCvaBytes, _ => null));
        Assert.Equal(CodeListsFailureKind.SyntaxError, cvaBytesEx.FailureKind);
    }
}
