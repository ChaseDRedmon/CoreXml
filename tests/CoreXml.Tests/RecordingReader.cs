namespace CoreXml.Tests;

internal sealed class RecordingReader(string text, int maxChunk = int.MaxValue) : StringReader(text)
{
    internal List<int> Requests { get; } = [];
    internal int Supplied { get; private set; }
    internal bool IsDisposed { get; private set; }
    internal Action? BeforeRead { get; set; }
    internal bool SwallowCallbackError { get; set; }

    public override int Read(char[] buffer, int index, int count)
    {
        Requests.Add(count);
        var callback = BeforeRead;
        BeforeRead = null;
        try { callback?.Invoke(); }
        catch when (SwallowCallbackError) { }
        int read = base.Read(buffer, index, Math.Min(count, maxChunk));
        Supplied += read;
        return read;
    }

    protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
}
