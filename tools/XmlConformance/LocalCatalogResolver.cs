using System.Net;
using System.Xml;

namespace XmlConformance;

/// <summary>Only the downloaded catalog uses local resolution. Test documents use the library's deny-all external policy.</summary>
public sealed class LocalCatalogResolver(string root) : XmlResolver
{
    public override ICredentials? Credentials { set { } }
    public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn) =>
        File.OpenRead(CheckedPath(root, absoluteUri));

    public static string CheckedPath(string root, Uri uri)
    {
        if (!uri.IsAbsoluteUri || !uri.IsFile || uri.IsUnc || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new IOException("Only local catalog files are allowed.");
        root = Path.GetFullPath(root);
        string path = Path.GetFullPath(uri.LocalPath);
        string relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || string.Equals(relative, "..", StringComparison.Ordinal) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException("Catalog path escapes the corpus directory.");
        string current = root;
        CheckLink(current);
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            CheckLink(current);
        }
        return path;
    }

    private static void CheckLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != FileAttributes.None)
            throw new IOException("Symbolic links are not allowed in the corpus.");
    }
}
