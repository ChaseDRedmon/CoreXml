using System.Buffers;
using System.Diagnostics.Tracing;
using System.Text.Xml;
using System.Text.Xml.Internal;

// Exercise the shipped synchronous helper against an artificial binary source.
// No application buffers or unrelated pool activity are inspected.
using var monitor = new PoolEvents();
int passed = 0;
foreach (bool text in new[] { false, true })
{
    foreach (int n in new[] { 0, 1, 8191, 8192, 8193, 16384, 24576, 32768, 1048576, 1048577, 16 * 1048576 + 11 })
    {
        foreach (bool fail in new[] { false, true })
        {
            using var reader = new Source(n, fail);
            monitor.Begin();
            byte[]? result = null;
            try
            {
                result = text
                    ? CoreXmlFastHelper.ReadTextElementBase64(reader)
                    : CoreXmlFastHelper.ReadElementBase64(reader);
                if (fail || result.Length != n || result.AsSpan().ContainsAnyExcept((byte)0x5a))
                    throw new InvalidDataException("Unexpected result");
            }
            catch (IOException ex) when (fail && ReferenceEquals(ex, reader.Fault)) { }
            int count = monitor.End(reader.Seen, result);
            Console.WriteLine($"{Environment.Version} {(text ? "text" : "element")} {n} {(fail ? "fault" : "complete")} {count}");
            passed++;
        }
    }
}
Console.WriteLine($"Verified {passed} cases.");

sealed class PoolEvents : EventListener
{
    private readonly int _bytes = ArrayPool<byte>.Shared.GetHashCode();
    private readonly int _references = ArrayPool<byte[]>.Shared.GetHashCode();
    private readonly List<(int Event, int Id, int Count, int Pool)> _events = [];
    private int _thread;

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "System.Buffers.ArrayPoolEventSource")
            EnableEvents(source, EventLevel.Verbose);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (_thread != Environment.CurrentManagedThreadId || e.EventId is not (1 or 3)) return;
        int pool = (int)e.Payload![2]!;
        if (pool == _bytes || pool == _references)
            _events.Add((e.EventId, (int)e.Payload[0]!, (int)e.Payload[1]!, pool));
    }

    internal void Begin()
    {
        _events.Clear();
        _thread = Environment.CurrentManagedThreadId;
    }

    internal int End(HashSet<int> destinations, byte[]? result)
    {
        _thread = 0;
        HashSet<(int, int)> held = [];
        int rentals = 0;
        foreach (var e in _events)
        {
            if (e.Event == 1)
            {
                if (!held.Add((e.Pool, e.Id))) throw new InvalidDataException("Duplicate rental");
                if (e.Pool == _bytes)
                {
                    if (e.Count > 1048576 || e.Id == result?.GetHashCode())
                        throw new InvalidDataException("Oversize or escaped rental");
                    destinations.Remove(e.Id);
                }
                rentals++;
            }
            else if (!held.Remove((e.Pool, e.Id))) throw new InvalidDataException("Unpaired return");
        }
        if (held.Count != 0 || destinations.Count != 0 || rentals == 0)
            throw new InvalidDataException("Missing events or incomplete returns");
        return rentals;
    }
}

sealed class Source(int length, bool fail) : CoreXmlReader
{
    private int _position;
    private CoreXmlNodeType _node = CoreXmlNodeType.Element;
    internal IOException Fault { get; } = new("stop");
    internal HashSet<int> Seen { get; } = [];

    public override int ReadElementContentAsBase64(byte[] buffer, int index, int count) =>
        ReadContentAsBase64(buffer, index, count);

    public override int ReadContentAsBase64(byte[] buffer, int index, int count)
    {
        Seen.Add(buffer.GetHashCode());
        if (_position == length)
        {
            if (fail) throw Fault;
            _node = CoreXmlNodeType.EndElement;
            return 0;
        }
        int size = Math.Min(Math.Min(length - _position, 4093), count);
        if (size == 0) throw new InvalidOperationException();
        buffer.AsSpan(index, size).Fill(0x5a);
        _position += size;
        return size;
    }

    public override bool Read()
    {
        _node = _node == CoreXmlNodeType.Element ? CoreXmlNodeType.Text : CoreXmlNodeType.None;
        return !EOF;
    }

    public override bool CanReadBinaryContent => true;
    public override CoreXmlNodeType NodeType => _node;
    public override bool EOF => _node == CoreXmlNodeType.None;
    public override int AttributeCount => 0;
    public override int Depth => 0;
    public override bool IsEmptyElement => false;
    public override bool IsDefault => false;
    public override bool HasValue => _node == CoreXmlNodeType.Text;
    public override string Name => "R";
    public override string LocalName => Name;
    public override string Prefix => "";
    public override string BaseURI => "";
    public override string NamespaceURI => "";
    public override string Value => throw new NotSupportedException();
    public override string XmlLang => "";
    public override char QuoteChar => '"';
    public override CoreXmlSpace XmlSpace => CoreXmlSpace.None;
    public override CoreXmlReadState ReadState => CoreXmlReadState.Interactive;
    public override CoreXmlNameTable NameTable => throw new NotSupportedException();
    public override string? GetAttribute(string name) => null;
    public override string? GetAttribute(string name, string? namespaceURI) => null;
    public override string GetAttribute(int i) => throw new ArgumentOutOfRangeException(nameof(i));
    public override bool MoveToAttribute(string name) => false;
    public override bool MoveToAttribute(string name, string? ns) => false;
    public override void MoveToAttribute(int i) => throw new ArgumentOutOfRangeException(nameof(i));
    public override bool MoveToFirstAttribute() => false;
    public override bool MoveToNextAttribute() => false;
    public override bool MoveToElement() => false;
    public override bool ReadAttributeValue() => false;
    public override Task<bool> ReadAsync() => throw new NotSupportedException();
    public override void Close() { }
    public override string? LookupNamespace(string prefix) => null;
    public override string? LookupPrefix(string namespaceName) => null;
    public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) =>
        throw new NotSupportedException();
}
