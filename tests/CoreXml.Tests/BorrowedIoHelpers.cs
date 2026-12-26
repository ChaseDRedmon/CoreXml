using CoreXml;
using Xunit;

namespace CoreXml.Tests;

internal static class DtdVerdictAssertions
{
    internal static void AssertVerdict(XmlDtdValidationResult result, string? rule, string? documentType = "r")
    {
        Assert.Equal(rule is null ? XmlDtdValidity.Valid : XmlDtdValidity.Invalid, result.Validity);
        Assert.True(result.ReachedEndOfFile); Assert.True(result.IsComplete);
        if (documentType is not null) Assert.Equal(documentType, result.DocumentTypeName);
        Assert.Equal(rule, result.Rule);
        if (rule is null) AssertNoDiagnostic(result);
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(result.Message)); Assert.Equal("", result.BaseUri);
            Assert.True(result.LineNumber > 0); Assert.True(result.LinePosition > 0);
        }
    }

    internal static void AssertNoDiagnostic(XmlDtdValidationResult result)
    {
        Assert.Null(result.Rule); Assert.Null(result.Message); Assert.Null(result.BaseUri);
        Assert.Null(result.LineNumber); Assert.Null(result.LinePosition);
    }
}

internal sealed class BorrowedText(string text, int chunk = int.MaxValue) : StringReader(text)
{
    internal int Reads, Disposals;
    public override int Read() { Reads++; return base.Read(); }
    public override int Read(char[] buffer, int index, int count) { Reads++; return base.Read(buffer, index, Math.Min(count, chunk)); }
    public override int Read(Span<char> buffer) { Reads++; return base.Read(buffer[..Math.Min(buffer.Length, chunk)]); }
    protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
}

internal sealed class BorrowedStream(byte[] bytes, int chunk = int.MaxValue, bool seekable = true) : MemoryStream(bytes, writable: false)
{
    internal int Reads, Disposals;
    public override bool CanSeek => seekable && base.CanSeek;
    public override long Length => seekable ? base.Length : throw new NotSupportedException();
    public override long Position
    {
        get => seekable ? base.Position : throw new NotSupportedException();
        set { if (!seekable) throw new NotSupportedException(); base.Position = value; }
    }
    public override long Seek(long offset, SeekOrigin loc) => seekable ? base.Seek(offset, loc) : throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) { Reads++; return base.Read(buffer, offset, Math.Min(count, chunk)); }
    public override int Read(Span<byte> buffer) { Reads++; return base.Read(buffer[..Math.Min(buffer.Length, chunk)]); }
    protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
}
