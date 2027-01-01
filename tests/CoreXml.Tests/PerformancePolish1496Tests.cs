using System.Runtime.Serialization;
using System.Text;
using CoreXml.Mtom;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class PerformancePolish1496Tests
{
    [DataContract]
    public enum LargeDcStatus
    {
        [EnumMember(Value = "alpha")] Alpha = 1,
        [EnumMember(Value = "beta")] Beta = 2,
        [EnumMember(Value = "gamma")] Gamma = 3,
        [EnumMember(Value = "delta")] Delta = 4,
        [EnumMember(Value = "epsilon")] Epsilon = 5,
        [EnumMember(Value = "zeta")] Zeta = 6,
        [EnumMember(Value = "eta")] Eta = 7,
        [EnumMember(Value = "theta")] Theta = 8,
        [EnumMember(Value = "iota")] Iota = 9,
        [EnumMember(Value = "kappa-utf8-é")] Kappa = 10,
    }

    [Flags]
    [DataContract]
    public enum LargeDcFlags
    {
        [EnumMember] None = 0,
        [EnumMember] F1 = 1 << 0,
        [EnumMember] F2 = 1 << 1,
        [EnumMember] F3 = 1 << 2,
        [EnumMember] F4 = 1 << 3,
        [EnumMember] F5 = 1 << 4,
        [EnumMember] F6 = 1 << 5,
        [EnumMember] F7 = 1 << 6,
        [EnumMember] F8 = 1 << 7,
        [EnumMember] F9 = 1 << 8,
    }

    [DataContract]
    public sealed class LargeEnumHolder
    {
        [DataMember]
        public LargeDcStatus Status { get; set; }

        [DataMember]
        public LargeDcFlags Flags { get; set; }
    }

    public sealed class DictContainer
    {
        public Dictionary<string, string?>? Strings { get; set; }
        public Dictionary<string, int>? Ints { get; set; }
        public Dictionary<string, int?>? NullableInts { get; set; }
        public Dictionary<string, byte[]?>? Blobs { get; set; }
    }

    [Test]
    public void DictionaryFastRead_ValidAndDuplicateKeys_PreservesExactDuplicateKeyRejection()
    {
        var original = new DictContainer
        {
            Strings = new Dictionary<string, string?>(StringComparer.Ordinal) { ["a"] = "one", ["b"] = "two" },
            Ints = new Dictionary<string, int>(StringComparer.Ordinal) { ["x"] = 10, ["y"] = 20 },
            NullableInts = new Dictionary<string, int?>(StringComparer.Ordinal) { ["n1"] = 7, ["n2"] = null },
            Blobs = new Dictionary<string, byte[]?>(StringComparer.Ordinal) { ["bin"] = [1, 2, 3] },
        };

        byte[] xml = XmlSerializer.SerializeToUtf8Bytes(original);
        DictContainer? roundTrip = XmlSerializer.Deserialize<DictContainer>(xml);
        roundTrip.ShouldNotBeNull();
        roundTrip.Strings.ShouldBe(original.Strings);
        roundTrip.Ints.ShouldBe(original.Ints);
        roundTrip.NullableInts.ShouldBe(original.NullableInts);
        roundTrip.Blobs!["bin"].ShouldBe([1, 2, 3]);

        // Duplicate key must still fail closed with "Duplicate dictionary key." on both UTF-8 fast path and CoreXmlReader path.
        const string dupStringXml =
            "<DictContainer><Strings><Entry key=\"dup\"><Value>1</Value></Entry><Entry key=\"dup\"><Value>2</Value></Entry></Strings></DictContainer>";
        XmlProcessingException dupStrUtf8Ex = Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<DictContainer>(Encoding.UTF8.GetBytes(dupStringXml)));
        dupStrUtf8Ex.Message.ShouldContain("Duplicate dictionary key");

        XmlProcessingException dupStrTextEx = Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<DictContainer>(dupStringXml));
        dupStrTextEx.Message.ShouldContain("Duplicate dictionary key");

        const string dupIntXml =
            "<DictContainer><Ints><Entry key=\"k\"><Value>1</Value></Entry><Entry key=\"k\"><Value>2</Value></Entry></Ints></DictContainer>";
        XmlProcessingException dupIntUtf8Ex = Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<DictContainer>(Encoding.UTF8.GetBytes(dupIntXml)));
        dupIntUtf8Ex.Message.ShouldContain("Duplicate dictionary key");

        // Error precedence: duplicate key with malformed value must still report duplicate key first.
        const string dupIntBadValXml =
            "<DictContainer><Ints><Entry key=\"k\"><Value>1</Value></Entry><Entry key=\"k\"><Value>not-an-int</Value></Entry></Ints></DictContainer>";
        XmlProcessingException dupBadValEx = Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<DictContainer>(dupIntBadValXml));
        dupBadValEx.Message.ShouldContain("Duplicate dictionary key");
    }

    [Test]
    public void DataContractFastEnum_LargeEnumOverEightMembers_RoundTripsNonFlagsAndFlagsUtf8()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();

        // ASCII member exercises TryLookupSingleTokenUtf8 O(1) FrozenDictionary alternate span lookup.
        var asciiHolder = new LargeEnumHolder
        {
            Status = LargeDcStatus.Iota,
            Flags = LargeDcFlags.F1 | LargeDcFlags.F5 | LargeDcFlags.F9,
        };
        byte[] asciiXml = XmlSerializer.SerializeToUtf8Bytes(asciiHolder, opts);
        LargeEnumHolder? asciiParsed = XmlSerializer.Deserialize<LargeEnumHolder>(asciiXml, opts);
        asciiParsed.ShouldNotBeNull();
        asciiParsed.Status.ShouldBe(LargeDcStatus.Iota);
        asciiParsed.Flags.ShouldBe(LargeDcFlags.F1 | LargeDcFlags.F5 | LargeDcFlags.F9);

        // Non-ASCII member exercises UTF-8 fallback path.
        var nonAsciiHolder = new LargeEnumHolder
        {
            Status = LargeDcStatus.Kappa,
            Flags = LargeDcFlags.F2 | LargeDcFlags.F8,
        };
        byte[] xml = XmlSerializer.SerializeToUtf8Bytes(nonAsciiHolder, opts);
        LargeEnumHolder? parsed = XmlSerializer.Deserialize<LargeEnumHolder>(xml, opts);
        parsed.ShouldNotBeNull();
        parsed.Status.ShouldBe(LargeDcStatus.Kappa);
        parsed.Flags.ShouldBe(LargeDcFlags.F2 | LargeDcFlags.F8);

        // Ordinal case mismatch, unknown flag token, and >128-byte token must all fail closed.
        byte[] wrongCase = Encoding.UTF8.GetBytes(
            "<LargeEnumHolder xmlns=\"http://schemas.datacontract.org/2004/07/CoreXml.Tests\"><Flags>F1</Flags><Status>IOTA</Status></LargeEnumHolder>");
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<LargeEnumHolder>(wrongCase, opts));

        byte[] bad = Encoding.UTF8.GetBytes(
            "<LargeEnumHolder xmlns=\"http://schemas.datacontract.org/2004/07/CoreXml.Tests\"><Flags>F1 UnknownFlag</Flags><Status>kappa-utf8-é</Status></LargeEnumHolder>");
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<LargeEnumHolder>(bad, opts));

        string over128 = new string('x', 140);
        byte[] longTok = Encoding.UTF8.GetBytes(
            $"<LargeEnumHolder xmlns=\"http://schemas.datacontract.org/2004/07/CoreXml.Tests\"><Flags>F1</Flags><Status>{over128}</Status></LargeEnumHolder>");
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<LargeEnumHolder>(longTok, opts));
    }

    [Test]
    public async Task XmlStreamBufferWriter_WriteAsync_InMemoryWriteCompletesSynchronously()
    {
        using var ms = new MemoryStream();
        await using var writer = new XmlStreamBufferWriter(ms, bufferSize: 4096, leaveOpen: true);
        await using Stream stream = writer.AsWriteStream(leaveOpen: true);

        ReadOnlyMemory<byte> small = "<small>payload</small>"u8.ToArray();
        ValueTask vt = stream.WriteAsync(small);
        vt.IsCompletedSuccessfully.ShouldBeTrue();
        await vt;

        // Pre-canceled token returns canceled ValueTask immediately.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        ValueTask canceled = stream.WriteAsync(small, cts.Token);
        canceled.IsCanceled.ShouldBeTrue();

        await stream.FlushAsync();
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe("<small>payload</small>");
    }

    [Test]
    public async Task XmlMtomPackageReader_InMemoryPartsAsync_RoundTripsCleanly()
    {
        const string boundary = "mtom_sync_vt_test";
        string body =
            $"--{boundary}\r\n" +
            "Content-Type: application/xop+xml; charset=utf-8; type=\"application/soap+xml\"\r\n" +
            "Content-ID: <root@test>\r\n\r\n" +
            "<root xmlns:xop=\"http://www.w3.org/2004/08/xop/include\"><data><xop:Include href=\"cid:att1@test\"/></data></root>\r\n" +
            $"--{boundary}\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            "Content-ID: <att1@test>\r\n\r\n" +
            "HELLO_MTOM\r\n" +
            $"--{boundary}--\r\n";

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(body));
        string contentType = $"multipart/related; type=\"application/xop+xml\"; start=\"<root@test>\"; boundary=\"{boundary}\"";
        await using XmlMtomPackageReader pkg = await XmlMtomPackageReader.ReadAsync(ms, contentType);
        pkg.RootXmlBytes.Length.ShouldBeGreaterThan(0);
        pkg.Resolver.TryReadAttachmentBytes("att1@test", out ReadOnlyMemory<byte> resolved).ShouldBeTrue();
        resolved.ToArray().ShouldBe("HELLO_MTOM"u8.ToArray());
    }
}
