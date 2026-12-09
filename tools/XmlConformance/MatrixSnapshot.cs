using System.Net;
using System.Xml;

namespace XmlConformance;

internal sealed class MatrixSnapshot(string root) : XmlResolver
    {
        internal const int FileLimit = 4 * 1024 * 1024;
        internal const int TotalLimit = 64 * 1024 * 1024;
        internal const int AttributeLimit = 1024 * 1024;
        internal const int ReportLimit = 64 * 1024 * 1024;

        // Bound serialized bytes before exclusively creating the destination report.
        internal sealed class BoundedReport : MemoryStream
        {
            private void CheckWrite(int count)
            {
                if (count > ReportLimit - Position)
                    throw new IOException("Matrix report exceeds 64 MiB limit.");
            }
            public override void Write(byte[] buffer, int offset, int count)
            { CheckWrite(count); base.Write(buffer, offset, count); }
            public override void Write(ReadOnlySpan<byte> buffer)
            { CheckWrite(buffer.Length); base.Write(buffer); }
            public override void WriteByte(byte value)
            { CheckWrite(1); base.WriteByte(value); }
        }
        private readonly Dictionary<string, byte[]> files = new(StringComparer.Ordinal);
        // Actual retained bytes only; callers must not reopen local paths for provenance.
        internal IEnumerable<KeyValuePair<string, byte[]>> ConsumedFiles => files;
        internal int Total { get; private set; }
        public override ICredentials? Credentials { set { } }
        internal string Check(Uri uri)
        {
            // Include ancestors of the corpus root, which the shared resolver does not inspect.
            for (string? parent = Path.GetFullPath(root); parent is not null; parent = Path.GetDirectoryName(parent))
                if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != FileAttributes.None)
                    throw new IOException("Linked corpus ancestors are not allowed.");
            return LocalCatalogResolver.CheckedPath(root, uri);
        }
        internal void Charge(int count)
        {
            if (count > TotalLimit - Total) throw new IOException("Aggregate snapshot/output byte limit exceeded.");
            Total += count;
        }
        internal byte[] Read(Uri uri)
        {
            string path = Check(uri);
            if (files.TryGetValue(path, out var bytes)) return bytes;
            using var stream = File.OpenRead(path);
            if (stream.Length > FileLimit || stream.Length > TotalLimit - Total)
                throw new IOException("File or aggregate snapshot byte limit exceeded.");
            bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new IOException("File changed while snapshotting.");
            Charge(bytes.Length); files.Add(path, bytes); return bytes;
        }
        public override Uri ResolveUri(Uri? baseUri, string? relativeUri)
        {
            if (baseUri is not null) Check(baseUri);
            Uri resolved = base.ResolveUri(baseUri, relativeUri);
            Check(resolved);
            return resolved;
        }
        public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn) =>
            new MemoryStream(Read(absoluteUri), writable: false);
    }
