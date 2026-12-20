using System.Text;
using System.Text.RegularExpressions;
using MDZip.Commands;
using MDZip.Core;

namespace MDZip.Importers;

/// <summary>Gives files from another format valid archive paths, for every importer to use.</summary>
internal static partial class ImportedFiles
{
    /// <summary>
    /// Lists <paramref name="files"/> under valid, unique archive paths. Paths in <paramref name="used"/>
    /// are taken. Renamed files are added to <paramref name="notes"/> and to the returned links.
    /// </summary>
    public static (List<ImportedFile> Files, LinkUpdater Links) Build(
        IEnumerable<string> files, Func<string, byte[]> read, HashSet<string> used, List<string> notes)
    {
        var imported = new List<ImportedFile>();
        var links = new LinkUpdater();
        // Files that keep their names go first, so a renamed one never takes a name that's in use.
        foreach (var file in files.OrderBy(f => MdzSpec.PathProblem(f) is null ? 0 : 1))
        {
            var path = CreateCommand.MakeUniqueArchivePath(MdzSpec.PathProblem(file) is null ? file : SafePath(file), used);
            if (!MdzSpec.SamePath(path, file))
            {
                links.Renamed(file, path);
                notes.Add($"Renamed '{file}' to '{path}': the name isn't allowed in an .mdz or is already used.");
            }
            imported.Add(new ImportedFile(path, () => read(file)));
        }
        return (imported, links);
    }

    /// <summary>A picture saved from the web as "photo.jpg?size=2" becomes "photo.jpg", so it still opens as a picture.</summary>
    private static string SafePath(string path) =>
        CreateCommand.SanitiseArchivePath(QueryAfterExtension().Replace(path, "$1"));

    [GeneratedRegex(@"(\.[A-Za-z0-9]{2,5})\?[^/]*$", RegexOptions.CultureInvariant)]
    private static partial Regex QueryAfterExtension();
}

/// <summary>Updates the links in a document's text. Text outside links, and a document with nothing to update, stay as they are.</summary>
internal sealed class LinkUpdater
{
    // What comes before and after a link target in Markdown or HTML: (x) <x> "x" [id]: x ./x
    private const string Before = """(?<=[(<"']|\]:[ \t]*|[(<"' \t]\./)""";
    private const string After = """(?=[)>"'\s#]|$)""";

    private readonly List<(string Pattern, string Target)> _updates = [];

    public void Renamed(string from, string to) =>
        _updates.Add(($"{Before}{AnySpelling(from)}{After}", Encode(to)));

    /// <summary>Removes <paramref name="prefix"/> from the start of links, before any renames are applied.</summary>
    public void RemovePrefix(string prefix) => _updates.Insert(0, (Before + Regex.Escape(prefix), string.Empty));

    public byte[] Update(byte[] document)
    {
        if (_updates.Count == 0)
            return document;

        using var reader = new StreamReader(new MemoryStream(document), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        foreach (var (pattern, target) in _updates)
            text = Regex.Replace(text, pattern, _ => target);
        return Encoding.UTF8.GetBytes(text);
    }

    private static string Encode(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    /// <summary>
    /// A pattern for <paramref name="path"/> however a link spells it: each character as itself or
    /// %-encoded, in any mix. Apps encode different characters: some leave brackets as they are, as in
    /// <c>what%3F%20(1).png</c>.
    /// </summary>
    private static string AnySpelling(string path)
    {
        var pattern = new StringBuilder();
        foreach (var rune in path.EnumerateRunes())
        {
            if (rune.Value == '/')
            {
                pattern.Append('/');
                continue;
            }
            Span<byte> bytes = stackalloc byte[4];
            var encoded = string.Concat(bytes[..rune.EncodeToUtf8(bytes)].ToArray().Select(b => $"%{b:X2}"));
            pattern.Append($"(?:{Regex.Escape(rune.ToString())}|(?i:{encoded}))");
        }
        return pattern.ToString();
    }
}
