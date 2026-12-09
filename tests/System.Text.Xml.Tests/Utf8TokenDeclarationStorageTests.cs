using System;
using System.Text;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;

namespace SystemTextXml.Tests;

public sealed class Utf8TokenDeclarationStorageTests
{
    [Theory]
    [InlineData("1.0", false)]
    [InlineData("1.00", true)]
    [InlineData("1.7", true)]
    [InlineData("long", true)]
    public void Declaration_value_is_owned_normalized_and_survives_later_feeds(string version, bool allow)
    {
        if (string.Equals(version, "long", StringComparison.Ordinal)) version = "1." + new string('7', 65536);
        string body = $"version \t= '{version}'\r\nencoding=\"uTf-8\" standalone = 'yes' \r";
        string normalized = body.Replace("\r\n", "\n").Replace('\r', '\n');
        byte[] input = Encoding.UTF8.GetBytes("<?xml \t" + body + "?>");
        var reader = new R(null, false, true, allow);
        // Split the CRLF and the closing delimiter to exercise normalization carry.
        int split = Array.IndexOf(input, (byte)'\r') + 1;
        Assert.Empty(reader.Feed(input.AsSpan(0, split), false, out int first));
        Assert.Equal(split, first);
        Assert.Empty(reader.Feed(input.AsSpan(split, input.Length - split - 1), false, out int second));
        Assert.Equal(input.Length - split - 1, second);
        R.Token saved = Assert.Single(reader.Feed(input.AsSpan(input.Length - 1), false, out int last));
        Assert.Equal(1, last);
        Assert.Equal(new R.Token(R.TokenKind.XmlDeclaration, "xml", normalized), saved);
        Array.Fill(input, (byte)'x');
        var later = reader.Feed("<r><?app version='2.0'?><![CDATA[a\r\nb]]><!--c\rd--></r>"u8, true, out _);
        Assert.Equal(new R.Token[]
        {
            new(R.TokenKind.StartElement, "r", ""),
            new(R.TokenKind.ProcessingInstruction, "app", "version='2.0'"),
            new(R.TokenKind.CData, "", "a\nb"),
            new(R.TokenKind.Comment, "", "c\nd"),
            new(R.TokenKind.EndElement, "r", "")
        }, later);
        Assert.Equal(normalized, saved.Value);
        Assert.Throws<InvalidOperationException>(() => reader.Feed(ReadOnlySpan<byte>.Empty, true, out _));
        Assert.Equal(normalized, saved.Value);
    }

    [Theory]
    [InlineData("1.0", "UTF-8", "", false, false, null)]
    [InlineData("1.00", "UTF-8", "", false, false, "policy")]
    [InlineData("1.00", "UTF-8", "", false, true, null)]
    [InlineData("1.7x", "UTF-8", "", false, true, "syntax")]
    [InlineData("1.7", "UTF-8", " standalone='maybe'", false, false, "syntax")]
    [InlineData("1.0", "UTF-16", "", true, false, "bom")]
    [InlineData("1.7", "UTF-16", "", true, true, "bom")]
    [InlineData("1.7", "UTF-16", " standalone='maybe'", true, true, "syntax")]
    [InlineData("1.0", "X-long", "", true, false, "policy")]
    [InlineData("1.0", "X-long", " standalone='maybe'", true, false, "syntax")]
    [InlineData("1.0", "X-long", " encoding='UTF-8'", false, false, "syntax")]
    [InlineData("1.0", "X-invalid", "", true, false, "syntax")]
    [InlineData("1.0", "X-invalid", "", false, false, "syntax")]
    [InlineData("1.0", "UTF-8", "standalone='yes'", false, false, "syntax")]
    [InlineData("1.0", "UTF-8", " standalone='yes' version='1.0'", false, false, "syntax")]
    public void Declaration_adjudication_waits_for_close_and_syntax_precedes_policy(
        string version, string encoding, string trailing, bool bom, bool allow, string? failure)
    {
        if (string.Equals(encoding, "X-long", StringComparison.Ordinal)) encoding = "X-" + new string('a', 65536);
        if (string.Equals(encoding, "X-invalid", StringComparison.Ordinal)) encoding = "X-" + new string('a', 65536) + "/";
        byte[] prefix = Encoding.UTF8.GetBytes((bom ? "\uFEFF" : "") +
            $"<?xml version='{version}' encoding='{encoding}'{trailing}?");
        var reader = new R(null, false, true, allow);
        Assert.Empty(reader.Feed(prefix, false, out int consumed));
        Assert.Equal(prefix.Length, consumed);
        R.Token[]? result = null;
        var error = Xunit.Record.Exception(() => result = reader.Feed(">"u8, false, out _));
        if (failure is null)
        {
            Assert.Null(error);
            Assert.Equal(R.TokenKind.XmlDeclaration, Assert.Single(result!).Kind);
            reader.Feed("<r/>"u8, true, out _);
        }
        else
        {
            Assert.NotNull(error);
            Assert.Equal(string.Equals(failure, "policy", StringComparison.Ordinal) ? typeof(R.PolicyException) : typeof(FormatException), error.GetType());
            if (error is R.PolicyException policy) Assert.Equal(R.FailureKind.Unsupported, policy.Kind);
            if (string.Equals(failure, "bom", StringComparison.Ordinal)) Assert.Contains("contradicts the initial UTF-8 BOM", error.Message);
            if (string.Equals(failure, "syntax", StringComparison.Ordinal)) Assert.DoesNotContain("contradicts the initial UTF-8 BOM", error.Message);
            Assert.Throws<InvalidOperationException>(() => reader.Feed("<r/>"u8, true, out _));
        }
    }

    [Fact]
    public void Long_opt_in_version_allocates_like_the_identical_pi_body_not_a_second_body_copy()
    {
        string body = "version='1." + new string('7', 65536) + "'";
        byte[] declaration = Encoding.UTF8.GetBytes("<?xml " + body + "?><r/>");
        byte[] control = Encoding.UTF8.GetBytes("<?app " + body + "?><r/>");
        Assert.Equal(declaration.Length, control.Length);
        // Prebuild inputs, warm both paths, and use fresh readers for every sample.
        for (int i = 0; i < 8; i++)
        {
            Measure(declaration, out _);
            Measure(control, out _);
        }
        long declarationBytes = Measure(declaration, out var actual);
        long controlBytes = Measure(control, out var expected);
        Assert.Equal(new R.Token(R.TokenKind.XmlDeclaration, "xml", body), actual[0]);
        Assert.Equal(new R.Token(R.TokenKind.ProcessingInstruction, "app", body), expected[0]);
        Assert.Equal(expected.Length, actual.Length);
        Assert.Equal(3, actual.Length);
        for (int i = 1; i < actual.Length; i++) Assert.Equal(expected[i], actual[i]);
        // Output strings and growing carry are allowed; only declaration-specific excess is bounded.
        Assert.True(declarationBytes <= controlBytes + 16 * 1024,
            $"Declaration allocated {declarationBytes} bytes; identical PI allocated {controlBytes} bytes.");
        Assert.Equal(body, actual[0].Value);
    }

    private static long Measure(byte[] input, out R.Token[] tokens)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var reader = new R(null, false, true, true);
        tokens = reader.Feed(input, true, out _);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
