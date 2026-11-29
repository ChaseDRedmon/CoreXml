using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using Serializer = System.Text.Xml.XmlSerializer;

if (args.Length != 1)
{
    Console.Error.WriteLine("Supply the SHA256 of the explicitly selected System.Text.Xml.dll.");
    return 2;
}
var core = typeof(Serializer).Assembly;
var nativeXml = typeof(XmlReader).Assembly;
string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(core.Location))).ToLowerInvariant();
if (!string.Equals(args[0], hash, StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Selected runtime DLL hash mismatch.");
    return 2;
}

var cases = new[]
{
    Run("exact-close-string", "<Int32>", "string", "close", "xml"),
    Run("exact-close-bytes", "<Int32>", "bytes", "close", "xml"),
    Run("exact-close-stream", "<Int32>", "stream", "close", "xml"),
    Run("valid-close-empty", "<Int32/>", "string", "close", "value"),
    Run("valid-close-content", "<Int32>text<child/></Int32>", "string", "close", "value"),
    Run("valid-consume", "<Int32>text<child/></Int32>", "string", "consume", "value"),
    Run("nonclosing-underread", "<Int32><child/></Int32>", "string", "underread", "xml"),
    Run("caught-first-parser-failure", "<Int32>", "string", "capture", "original"),
    Run("callback-primary", "<Int32>", "stream", "primary", "primary"),
    Run("built-in-scalar-control", "<Int32>", "string", "scalar", "xml")
};
var parent = ProbeParent();
bool runtimeMatches = Environment.Version.ToString() == "10.0.8";
bool secure = runtimeMatches && parent.Expected && cases.All(c => c.Expected);
Console.WriteLine(JsonSerializer.Serialize(new
{
    Runtime = RuntimeInformation.FrameworkDescription,
    RuntimeMatchesPin = runtimeMatches,
    Core = new { core.Location, Sha256 = hash, Mvid = core.ManifestModule.ModuleVersionId,
        InformationalVersion = core.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion },
    NativeXml = new { nativeXml.Location,
        Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(nativeXml.Location))).ToLowerInvariant(),
        InformationalVersion = nativeXml.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion },
    Cases = cases,
    GuardedParent = parent,
    SecureExpectationsMet = secure,
    ExitPolicy = "0 = all secure expectations met; 3 = observed contract failure (including historical malformed success)"
}, new JsonSerializerOptions { WriteIndented = true }));
return secure ? 0 : 3;

static CaseResult Run(string name, string xml, string route, string mode, string expected)
{
    var converter = new ProbeConverter(mode);
    var options = new XmlSerializerOptions();
    if (mode != "scalar") options.Converters.Add(converter);
    using var stream = route == "stream" ? new ObservedStream(xml) : null;
    int? value = null;
    Exception? error = null;
    try
    {
        value = route switch
        {
            "string" => Serializer.Deserialize<int>(xml, options),
            "bytes" => Serializer.Deserialize<int>(Encoding.UTF8.GetBytes(xml).AsSpan(), options),
            "stream" => Serializer.Deserialize<int>(stream!, options),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
    }
    catch (Exception caught) { error = caught; }
    bool borrowed = stream is null || (stream.CanRead && stream.Disposals == 0);
    bool callbacks = converter.Calls == (mode == "scalar" ? 0 : 1) && converter.Returns == (mode is "scalar" or "primary" ? 0 : 1);
    bool correct = expected switch
    {
        "value" => error is null && value == 42,
        "xml" => error?.GetType() == typeof(XmlProcessingException) && value is null,
        "original" => error?.GetType() == typeof(XmlProcessingException) && ReferenceEquals(error, converter.FirstFailure),
        "primary" => ReferenceEquals(error, converter.Primary),
        _ => false
    };
    return new(name, xml, route, mode, expected, value, error?.GetType().FullName, error?.Message,
        (error as XmlProcessingException)?.LineNumber, (error as XmlProcessingException)?.LinePosition,
        converter.Calls, converter.Returns, converter.StateBeforeClose, converter.StateAfterClose, converter.EofAfterClose,
        converter.FirstFailure is not null && ReferenceEquals(error, converter.FirstFailure),
        ReferenceEquals(error, converter.Primary), borrowed, stream?.Disposals, correct && borrowed && callbacks);
}

static ParentResult ProbeParent()
{
    try { return ObserveParent(); }
    catch (Exception error)
    {
        return new("NotObserved", "NotObserved", "NotObserved", false, false, false, false, error.GetType().FullName, error.Message);
    }
}

static ParentResult ObserveParent()
{
    using var stream = new ObservedStream("<Int32>");
    using var reader = new XmlSerializerOptions().CreateReader(stream);
    if (!reader.Read()) throw new InvalidOperationException("Root must initially be readable.");
    string subtreeState;
    bool subtreeEof;
    using (var subtree = reader.ReadSubtree())
    {
        if (!subtree.Read()) throw new InvalidOperationException("Subtree root must initially be readable.");
        subtree.Close();
        subtreeState = subtree.ReadState.ToString();
        subtreeEof = subtree.EOF;
    }
    string state = reader.ReadState.ToString(), node = reader.NodeType.ToString();
    int reads = stream.Reads;
    bool first = reader.Read(), second = reader.Read();
    bool terminal = !first && !second && stream.Reads == reads;
    reader.Close();
    bool borrowed = stream.CanRead && stream.Disposals == 0;
    // Public ReadState forwards parent Error even after Close sets the subtree's internal state Closed.
    bool correct = state == "Error" && node == "None" && subtreeState == "Error" && subtreeEof && terminal && borrowed;
    return new(state, node, subtreeState, subtreeEof, terminal, borrowed, correct);
}

sealed class ProbeConverter(string mode) : XmlConverter<int>
{
    internal int Calls, Returns;
    internal XmlProcessingException? FirstFailure;
    internal readonly InvalidOperationException Primary = new("converter primary");
    internal string? StateBeforeClose, StateAfterClose;
    internal bool? EofAfterClose;
    public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
    {
        Calls++;
        if (mode == "consume") { while (reader.Read()) { } }
        if (mode == "capture")
        {
            try { while (reader.Read()) { } }
            catch (XmlProcessingException error) when (error.GetType() == typeof(XmlProcessingException)) { FirstFailure = error; }
        }
        if (mode is "close" or "capture" or "primary")
        {
            StateBeforeClose = reader.ReadState.ToString();
            reader.Close();
            StateAfterClose = reader.ReadState.ToString();
            EofAfterClose = reader.EOF;
        }
        if (mode == "primary") throw Primary;
        Returns++;
        return 42;
    }
    public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new NotSupportedException();
}

sealed class ObservedStream(string xml) : MemoryStream(Encoding.UTF8.GetBytes(xml), writable: false)
{
    internal int Reads, Disposals;
    public override int Read(byte[] buffer, int offset, int count) { Reads++; return base.Read(buffer, offset, count); }
    public override int Read(Span<byte> buffer) { Reads++; return base.Read(buffer); }
    public override int ReadByte() { Reads++; return base.ReadByte(); }
    protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
}

sealed record CaseResult(string Name, string Xml, string Route, string Mode, string SecureExpectation,
    int? Value, string? ExceptionType, string? Message, int? LineNumber, int? LinePosition,
    int CallbackCalls, int CallbackReturns, string? StateBeforeClose, string? StateAfterClose, bool? EofAfterClose,
    bool SameFirstFailure, bool SamePrimary, bool BorrowedStreamOpen, int? StreamDisposalsBeforeOwnedCleanup, bool Expected);
sealed record ParentResult(string State, string NodeType, string SubtreeState, bool SubtreeEof,
    bool TerminalWithoutMoreReads, bool BorrowedStreamOpen, bool Expected, string? ExceptionType = null, string? Message = null);
