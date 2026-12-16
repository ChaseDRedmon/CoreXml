// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Text;
using System.Xml;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests;

public class FlagsSpanTests
{
    [Theory]
    [InlineData("", WireFlags.None)]
    [InlineData(" \t\r\n\u00A0\u2003\u3000", WireFlags.None)]
    [InlineData(" Read\u0085Write\u00A0Read ", WireFlags.ReadWrite)]
    [InlineData("ReadWrite\t\r\nExecute\u2003Write", WireFlags.ReadWrite | WireFlags.Execute)]
    [InlineData("Read\u2028Execute\u2029Read", WireFlags.Read | WireFlags.Execute)]
    public void BodyPartAcceptsPaddedAndRepeatedNames(string text, WireFlags expected)
    {
        const string ns = "urn:flags";
        var part = new StxXmlSerializer.PartInfo("f", typeof(WireFlags), 0, ns, ns);
        var serializer = new StxXmlSerializer("Op", ns, false, new[] { part }, Array.Empty<StxXmlSerializer.PartInfo>(), false);
        byte[] xml = Encoding.UTF8.GetBytes($"<Op xmlns='{ns}'><f>{text}</f></Op>");
        using var reader = XmlDictionaryReader.CreateTextReader(xml, XmlDictionaryReaderQuotas.Max);
        reader.MoveToContent();
        object[] parameters = new object[1];
        serializer.DeserializeBody(reader, parameters);
        Assert.Equal(expected, Assert.IsType<WireFlags>(parameters[0]));
    }

    [Theory]
    [InlineData("Read\u00A0write\u2003Invalid", "write")]
    [InlineData("Read\u200BWrite", "Read\u200BWrite")]
    [InlineData("\t Read, Write", "Read,")]
    [InlineData("Read\u202F3 Execute", "3")]
    public void FirstBadTokenRetainsItsExactSpelling(string text, string token)
    {
        var error = Assert.Throws<InvalidOperationException>(() => StxXmlSerializer.ConvertScalar(text, typeof(WireFlags)));
        Assert.Equal($"Instance validation error: '{token}' is not a valid value for global::System.Text.Xml.CoreWCF.Tests.WireFlags.", error.Message);
    }

    [Flags]
    private enum International
    {
        None = 0,
        Réception = 1,
        送信 = 2
    }

    [Fact]
    public void UnicodeNamesAndLongSeparatorRunsRemainDistinct()
    {
        string gap = new string(' ', 513) + new string('\u3000', 512) + "\r\n\t";
        string value = gap + "Réception" + gap + "送信" + gap;
        Assert.Equal(International.Réception | International.送信,
            Assert.IsType<International>(StxXmlSerializer.ConvertScalar(value, typeof(International))));
    }

    [Fact]
    public void LongListRetainsFlagsAcrossAllUnicodeWhitespace()
    {
        var text = new StringBuilder();
        for (int i = char.MinValue; i <= char.MaxValue; i++)
        {
            char separator = (char)i;
            if (char.IsWhiteSpace(separator))
                text.Append("Read").Append(separator).Append("Write").Append(separator);
        }
        Assert.Equal(WireFlags.ReadWrite, Assert.IsType<WireFlags>(StxXmlSerializer.ConvertScalar(text.ToString(), typeof(WireFlags))));
    }
}
