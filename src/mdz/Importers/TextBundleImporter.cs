using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MDZip.Commands;
using MDZip.Core;

namespace MDZip.Importers;

/// <summary>
/// Imports a TextBundle folder (<c>.textbundle</c>) or its zipped form, TextPack (<c>.textpack</c>):
/// one <c>text.*</c> file, its images in <c>assets/</c> and an <c>info.json</c>. See https://textbundle.org/spec/.
/// </summary>
public sealed class TextBundleImporter : IDocumentImporter
{
    private const string InfoFile = "info.json";
    private static readonly string[] BundleExtensions = [".textbundle", ".textpack"];

    /// <summary>Extensions for Markdown text, in order of preference should a bundle have several text files.</summary>
    private static readonly string[] MarkdownExtensions =
        [".md", ".markdown", ".mdown", ".mkd", ".mkdn", ".mdwn", ".mdtext", ".mdtxt", ".mmd", ".txt", ".text"];

    public string FormatName => "TextBundle";

    public bool CanImport(ImportSource source) =>
        HasBundleExtension(source.Name) || FindRoots(source).Count > 0;

    public ImportedDocument Import(ImportSource source)
    {
        var roots = FindRoots(source);
        if (roots.Count > 1)
            throw new ImportException(
                $"'{source.Name}' holds {roots.Count} TextBundles. Unpack it and import them one at a time.");
        if (roots.Count == 0 && !HasBundleExtension(source.Name))
            throw new ImportException($"'{source.Name}' is not a TextBundle.");

        // A bundle without info.json still opens when it's named as one.
        var root = roots.Count == 1 ? roots[0] : FallbackRoot(source);
        var files = source.Files
            .Where(f => f.StartsWith(root, StringComparison.Ordinal) && !IsSystemFile(f))
            .Select(f => f[root.Length..])
            .ToList();

        var notes = new List<string>();
        if (source.SkippedLinks.Count > 0)
            notes.Add($"Skipped symbolic links: {string.Join(", ", source.SkippedLinks)}.");

        var info = ReadInfo(source, root, files, notes);
        var text = FindText(files, info);

        // The document is index.md, the name every MDZip app looks for first; the title keeps the bundle's name.
        var used = new HashSet<string>(MdzSpec.PathComparer) { "manifest.json" };
        var entryPoint = new[] { "index.md", "text.md", "document.md" }
            .First(name => name == text || !files.Any(f => MdzSpec.SamePath(f, name)));
        used.Add(entryPoint);

        var imported = new List<ImportedFile>();
        var renamed = new List<(string From, string To)>();
        // Files that keep their names go first, so a renamed one never takes a name that's in use.
        foreach (var file in files.Where(f => f != text && !IsInfo(f)).OrderBy(f => MdzSpec.PathProblem(f) is null ? 0 : 1))
        {
            var safe = MdzSpec.PathProblem(file) is null ? file : CreateCommand.SanitiseArchivePath(file);
            var path = CreateCommand.MakeUniqueArchivePath(safe, used);
            if (!MdzSpec.SamePath(path, file))
            {
                renamed.Add((file, path));
                notes.Add($"Renamed '{file}' to '{path}': the name isn't allowed in an .mdz or is already used.");
            }
            imported.Add(new ImportedFile(path, () => source.Read(root + file)));
        }

        imported.Insert(0, new ImportedFile(entryPoint, () => ReadText(source.Read(root + text), renamed)));
        return new ImportedDocument(BundleTitle(source.Name), entryPoint, imported, notes);
    }

    private static bool HasBundleExtension(string name) =>
        BundleExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The folders that hold a bundle, as path prefixes: the top level, or folders directly in it (a
    /// TextPack usually wraps the .textbundle folder). Each has a <c>text.*</c> and an <c>info.json</c>.
    /// </summary>
    private static List<string> FindRoots(ImportSource source)
    {
        var files = source.Files.Where(f => !IsSystemFile(f)).ToList();
        bool IsRoot(string prefix)
        {
            var names = files
                .Where(f => f.StartsWith(prefix, StringComparison.Ordinal) && !f[prefix.Length..].Contains('/'))
                .Select(f => f[prefix.Length..])
                .ToList();
            return names.Any(IsTextName) && names.Any(IsInfo);
        }

        return IsRoot(string.Empty) ? [string.Empty] : TopFolders(files).Where(IsRoot).ToList();
    }

    private static string FallbackRoot(ImportSource source)
    {
        var files = source.Files.Where(f => !IsSystemFile(f)).ToList();
        if (files.Any(f => !f.Contains('/') && IsTextName(f)))
            return string.Empty;
        var folders = TopFolders(files);
        return folders.Count == 1 && files.All(f => f.StartsWith(folders[0], StringComparison.Ordinal)) ? folders[0] : string.Empty;
    }

    private static List<string> TopFolders(IEnumerable<string> files) =>
        files.Where(f => f.Contains('/')).Select(f => f[..(f.IndexOf('/') + 1)]).Distinct(StringComparer.Ordinal).ToList();

    private static bool IsInfo(string path) => path.Equals(InfoFile, StringComparison.OrdinalIgnoreCase);

    private static bool IsTextName(string path) =>
        !path.Contains('/') && Path.GetFileNameWithoutExtension(path).Equals("text", StringComparison.OrdinalIgnoreCase);

    /// <summary>Files macOS adds to folders and ZIP files, which aren't part of the document.</summary>
    private static bool IsSystemFile(string path)
    {
        var parts = path.Split('/');
        return parts.Contains("__MACOSX") || parts[^1] == ".DS_Store" || parts[^1].StartsWith("._", StringComparison.Ordinal);
    }

    private static JsonObject? ReadInfo(ImportSource source, string root, List<string> files, List<string> notes)
    {
        var name = files.FirstOrDefault(IsInfo);
        if (name is null)
        {
            notes.Add("The bundle has no info.json; read its text as Markdown.");
            return null;
        }

        JsonObject? info = null;
        try
        {
            using var reader = new StreamReader(new MemoryStream(source.Read(root + name)), Encoding.UTF8);
            info = JsonNode.Parse(reader.ReadToEnd()) as JsonObject;
        }
        catch (JsonException)
        {
        }

        if (info is null)
        {
            notes.Add("The bundle's info.json couldn't be read; read its text as Markdown.");
            return null;
        }

        // version, type and transient describe the bundle itself. The rest has no place in an .mdz
        // manifest, and sourceURL is often a path on the author's computer, so say so and leave it out.
        var dropped = info.Select(p => p.Key).Where(k => k is not ("version" or "type" or "transient")).ToList();
        if (dropped.Count > 0)
            notes.Add($"Left out of the .mdz, from info.json: {string.Join(", ", dropped)}.");
        return info;
    }

    private static string FindText(List<string> files, JsonObject? info)
    {
        var candidates = files.Where(IsTextName).ToList();
        if (candidates.Count == 0)
            throw new ImportException("The bundle has no text file (text.md or similar).");

        var type = info?["type"] is JsonValue value && value.TryGetValue<string>(out var declared) ? declared : null;
        var text = candidates
            .Select(file => (file, rank: Array.IndexOf(MarkdownExtensions, Path.GetExtension(file).ToLowerInvariant())))
            .Where(c => c.rank >= 0)
            .OrderBy(c => c.rank)
            .Select(c => c.file)
            .FirstOrDefault();

        // A .txt can hold any format, so the declared type decides. Without one it's Markdown, as the spec says.
        var plainExtension = text is not null && Path.GetExtension(text).ToLowerInvariant() is ".txt" or ".text";
        if (text is null || (plainExtension && !IsMarkdownType(type)))
            throw new ImportException(
                $"The bundle's text ({text ?? candidates[0]}{(type is null ? string.Empty : $", {type}")}) isn't Markdown, so it can't go in an .mdz.");
        return text;
    }

    private static bool IsMarkdownType(string? type) =>
        type is null
        || type.Contains("markdown", StringComparison.OrdinalIgnoreCase)
        || type is "public.plain-text" or "public.utf8-plain-text" or "public.text";

    /// <summary>The document as UTF-8, with its links following any renamed files. Otherwise unchanged.</summary>
    private static byte[] ReadText(byte[] bytes, List<(string From, string To)> renamed)
    {
        if (renamed.Count == 0)
            return bytes;

        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        foreach (var (from, to) in renamed.OrderByDescending(r => r.From.Length))
        {
            var target = EncodePath(to);
            // Only where a link or image target starts and ends, so the same words in a sentence stay as they are.
            text = Regex.Replace(
                text,
                $"""(?<=[(<"']|\]:[ \t]*|[(<"' \t]\./)(?:{Regex.Escape(EncodePath(from))}|{Regex.Escape(from)})(?=[)>"'\s#]|$)""",
                _ => target);
        }
        return Encoding.UTF8.GetBytes(text);
    }

    private static string EncodePath(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    private static string BundleTitle(string name)
    {
        var title = name;
        // "Note.textbundle.zip" is how some tools send a bundle.
        if (title.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            title = title[..^4];
        if (HasBundleExtension(title))
            title = Path.GetFileNameWithoutExtension(title);
        return string.IsNullOrWhiteSpace(title) ? "Untitled" : title;
    }
}
