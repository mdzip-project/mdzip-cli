using MDZip.Core;

namespace MDZip.Importers;

/// <summary>
/// The files of something to import: a folder or a ZIP file. ZIP files are read in place, never
/// unpacked to disk, with MDZip.Core's checks (size limits, checksums, no encryption).
/// </summary>
public sealed class ImportSource
{
    private readonly Func<string, byte[]> _read;

    private ImportSource(string name, IReadOnlyList<string> files, IReadOnlyList<string> skippedLinks, Func<string, byte[]> read)
    {
        Name = name;
        Files = files;
        SkippedLinks = skippedLinks;
        _read = read;
    }

    /// <summary>The folder's or file's own name, with its extension.</summary>
    public string Name { get; }

    /// <summary>Paths of the files in it, with <c>/</c> between folders.</summary>
    public IReadOnlyList<string> Files { get; }

    /// <summary>Symbolic links, which are never followed: a bundle from someone else could point one at a private file.</summary>
    public IReadOnlyList<string> SkippedLinks { get; }

    public byte[] Read(string path) => _read(path);

    public static ImportSource Open(string path)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var name = Path.GetFileName(fullPath);

        if (Directory.Exists(fullPath))
        {
            var files = new List<string>();
            var links = new List<string>();
            ListFolder(new DirectoryInfo(fullPath), string.Empty, files, links);
            return new ImportSource(name, files, links, file => File.ReadAllBytes(Path.Combine(fullPath, file)));
        }

        if (!File.Exists(fullPath))
            throw new ImportException($"'{fullPath}' does not exist.");

        if (!IsZip(fullPath))
            throw new ImportException($"'{name}' isn't a folder or a ZIP file, so there is nothing to import.");

        var entries = MdzArchive.ListDetailed(fullPath).Where(e => !e.IsDirectory).Select(e => e.Path).ToList();
        return new ImportSource(name, entries, MdzArchive.ListSpecialFiles(fullPath), file => MdzArchive.ReadBytes(fullPath, file));
    }

    private static bool IsZip(string path)
    {
        Span<byte> start = stackalloc byte[2];
        using var file = File.OpenRead(path);
        return file.ReadAtLeast(start, 2, throwOnEndOfStream: false) == 2 && start[0] == 'P' && start[1] == 'K';
    }

    private static void ListFolder(DirectoryInfo folder, string prefix, List<string> files, List<string> links)
    {
        foreach (var item in folder.EnumerateFileSystemInfos().OrderBy(i => i.Name, StringComparer.Ordinal))
        {
            var path = prefix + item.Name;
            if (item.LinkTarget is not null)
                links.Add(path);
            else if (item is DirectoryInfo child)
                ListFolder(child, path + "/", files, links);
            else
                files.Add(path);
        }
    }
}
