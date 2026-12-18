using System.IO.Compression;
using System.Security.Cryptography;

namespace XmlConformance;

// This binds only the files actually retained by MatrixSnapshot, not an extracted tree.
internal sealed class MatrixArchiveVerification : IDisposable
{
    internal const int ArchiveLimit = 64 * 1024 * 1024;
    internal const int MemberLimit = 100000;
    internal const long ExpandedLimit = 256L * 1024 * 1024;
    private readonly MemoryStream source;
    private readonly ZipArchive archive;
    private readonly Dictionary<string, ZipArchiveEntry> members = new(StringComparer.Ordinal);
    internal string Sha256 { get; }

    internal MatrixArchiveVerification(string path, string pinnedHash)
    {
        byte[] bytes;
        using (var input = File.OpenRead(path))
        {
            if (input.Length > ArchiveLimit) throw new InvalidDataException("Archive exceeds 64 MiB limit.");
            bytes = new byte[checked((int)input.Length)];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1) throw new InvalidDataException("Archive changed while snapshotting.");
        }
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(Sha256, pinnedHash, StringComparison.Ordinal))
            throw new InvalidDataException("Supplied archive does not match the pinned SHA-256.");
        // The ZIP parser sees exactly the bytes hashed above, never a reopened file.
        source = new MemoryStream(bytes, writable: false);
        try
        {
            archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            try
            {
                if (archive.Entries.Count > MemberLimit)
                    throw new InvalidDataException("Archive member count exceeds limit.");
                long expanded = 0;
                foreach (var entry in archive.Entries)
                {
                    string name = entry.FullName;
                    bool directory = name.EndsWith('/');
                    string pathName = directory ? name[..^1] : name;
                    if (HasUnsafeSlashPath(pathName))
                        throw new InvalidDataException("Unsafe archive member path: " + name);
                    int kind = (entry.ExternalAttributes >> 16) & 0xf000;
                    if (kind != 0 && kind != (directory ? 0x4000 : 0x8000))
                        throw new InvalidDataException("Non-regular archive member: " + name);
                    if (!members.TryAdd(name, entry))
                        throw new InvalidDataException("Duplicate archive member: " + name);
                    if (entry.Length > ExpandedLimit - expanded || (directory && entry.Length != 0))
                        throw new InvalidDataException("Archive expanded layout exceeds limits.");
                    expanded += entry.Length;
                }
                // A file cannot also be a directory or an ancestor of another member.
                foreach (string name in members.Keys)
                {
                    string current = name.TrimEnd('/');
                    if (name.EndsWith('/') && members.ContainsKey(current))
                        throw new InvalidDataException("Conflicting archive layout: " + name);
                    for (int slash = current.IndexOf('/'); slash >= 0; slash = current.IndexOf('/', slash + 1))
                        if (members.ContainsKey(current[..slash]))
                            throw new InvalidDataException("Archive file used as directory: " + name);
                }
            }
            catch { archive.Dispose(); throw; }
        }
        catch { source.Dispose(); throw; }
    }

    internal ZipArchiveEntry GetFile(string name) => members.TryGetValue(name, out var entry) && !name.EndsWith('/')
        ? entry : throw new InvalidDataException("Missing archive file: " + name);

    internal object Verify(string root, MatrixSnapshot snapshot)
    {
        var verified = new List<object>();
        long total = 0;
        foreach (var file in snapshot.ConsumedFiles.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(root, file.Key).Replace(Path.DirectorySeparatorChar, '/');
            if (Path.IsPathRooted(relative) || HasDotSegment(relative))
                throw new InvalidDataException("Consumed file is outside the archive corpus root.");
            string member = "xmlconf/" + relative;
            if (!members.TryGetValue(member, out var entry) || member.EndsWith('/'))
                throw new InvalidDataException("Consumed snapshot member missing from archive: " + member);
            if (entry.Length != file.Value.Length || entry.Length > MatrixSnapshot.FileLimit)
                throw new InvalidDataException("Consumed snapshot length differs from archive: " + member);
            // Read only selected members, once each; bound decompression even if ZIP lengths lie.
            using var stream = entry.Open();
            byte[] content = new byte[file.Value.Length];
            stream.ReadExactly(content);
            if (stream.ReadByte() != -1 || !content.AsSpan().SequenceEqual(file.Value))
                throw new InvalidDataException("Consumed snapshot bytes differ from archive: " + member);
            total += content.Length;
            verified.Add(new { Member = member, Bytes = content.Length,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(content)) });
        }
        return new { Verified = true,
            Scope = "Actual consumed manifest, catalog entities and executed case snapshot bytes only; not the entire extracted tree or historical identity.",
            ArchiveMemberPrefix = "xmlconf/", OverlayControlExcluded = true,
            Files = verified.Count, Bytes = total, Members = verified,
            ArchiveMembers = members.Count, ArchiveLimit, MemberLimit, ExpandedLimit };
    }

    private static bool HasUnsafeSlashPath(ReadOnlySpan<char> pathName)
    {
        if (pathName.IsEmpty || pathName.IndexOfAny('\\', ':') >= 0) return true;
        foreach (Range range in pathName.Split('/'))
        {
            ReadOnlySpan<char> segment = pathName[range];
            if (segment.IsEmpty || segment is "." or "..") return true;
            foreach (char c in segment)
                if (char.IsControl(c)) return true;
        }
        return false;
    }

    private static bool HasDotSegment(ReadOnlySpan<char> relative)
    {
        foreach (Range range in relative.Split('/'))
            if (relative[range] is "." or "..") return true;
        return false;
    }

    public void Dispose() { archive.Dispose(); source.Dispose(); }
}
