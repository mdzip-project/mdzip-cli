using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MDZip.Core;
using MDZip.Core.Models;

namespace MDZip.Importers;

/// <summary>
/// Imports an archive of the independent MDZ format by wflixu (https://github.com/wflixu/mdz), which
/// also uses the .mdz extension. The document and its images are laid out as in MDZip, so this
/// rewrites the manifest and the <c>assets://</c> links its first version wrote.
/// </summary>
public sealed partial class WflixuMdzImporter : IDocumentImporter
{
    private const string ManifestFile = "manifest.json";
    private const string Document = "index.md";

    public string FormatName => "MDZ (wflixu/mdz)";

    public bool CanImport(ImportSource source) => ReadManifest(source) is not null;

    public ImportedDocument Import(ImportSource source)
    {
        var manifest = ReadManifest(source)
            ?? throw new ImportException($"'{source.Name}' is not a wflixu/mdz archive.");

        var notes = new List<string>();
        if (source.SkippedLinks.Count > 0)
            notes.Add($"Skipped symbolic links: {string.Join(", ", source.SkippedLinks)}.");

        var used = new HashSet<string>(MdzSpec.PathComparer) { ManifestFile, Document };
        var (files, links) = ImportedFiles.Build(
            source.Files.Where(f => f is not (ManifestFile or Document)), source.Read, used, notes);
        links.RemovePrefix("assets://");
        files.Insert(0, new ImportedFile(Document, () => links.Update(source.Read(Document))));

        var name = Path.GetFileNameWithoutExtension(source.Name);
        var author = Text(manifest, "author");
        var created = CreatedTime(Text(manifest, "date"));
        var metadata = new ManifestEditableMetadata
        {
            Title = Text(manifest, "title") ?? name,
            Author = author is null ? null : new ManifestAuthor { Name = author },
            Description = Text(manifest, "description"),
            Language = Text(manifest, "language"),
            License = Text(manifest, "license"),
            Keywords = Keywords(manifest),
        };

        // "version" is the format's own version and "assets" repeats what the document and the archive say.
        string[] carried = ["version", "assets", "title", "author", "description", "language", "license", "keywords"];
        var dropped = manifest
            .Where(p => p.Value is not null && !carried.Contains(p.Key) && !(p.Key == "date" && created is not null))
            .Select(p => p.Key)
            .ToList();
        if (dropped.Count > 0)
            notes.Add($"Left out of the .mdz, from its manifest: {string.Join(", ", dropped)}.");

        return new ImportedDocument(name, metadata, created, Document, files, notes);
    }

    /// <summary>
    /// The manifest, or null when this isn't a wflixu/mdz archive. Theirs has a top-level string
    /// <c>version</c> of 1.x and nothing that only MDZip has. MDZip's own <c>version</c> is the document's,
    /// so one more field written their way is needed: an <c>assets</c> list, or <c>author</c>, <c>date</c>
    /// or <c>filename</c> as text.
    /// </summary>
    private static JsonObject? ReadManifest(ImportSource source)
    {
        if (!source.Files.Contains(ManifestFile) || !source.Files.Contains(Document))
            return null;

        JsonObject manifest;
        try
        {
            manifest = MdzSpec.ParseManifest(Encoding.UTF8.GetString(source.Read(ManifestFile)).TrimStart('\uFEFF')).Manifest;
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        string[] onlyMdzip = ["spec", "mdz", "entryPoint", "mode", "producer"];
        return Text(manifest, "version") is { } version
            && Version1().IsMatch(version)
            && !onlyMdzip.Any(manifest.ContainsKey)
            && (manifest["assets"] is JsonArray || new[] { "author", "date", "filename" }.Any(k => Text(manifest, k) is not null))
            ? manifest
            : null;
    }

    private static string? Text(JsonObject manifest, string field) =>
        manifest[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static List<string>? Keywords(JsonObject manifest)
    {
        var keywords = (manifest["keywords"] as JsonArray)?
            .Select(k => k is JsonValue value && value.TryGetValue<string>(out var text) ? text : null)
            .OfType<string>()
            .ToList();
        return keywords is { Count: > 0 } ? keywords : null;
    }

    /// <summary>MDZip wants a date and time. A date alone becomes noon UTC, which is the same day almost everywhere.</summary>
    private static string? CreatedTime(string? date)
    {
        if (date is null || MdzSpec.IsDateTime(date))
            return date;
        return DateOnly.TryParseExact(date, "yyyy-MM-dd", out _) ? $"{date}T12:00:00Z" : null;
    }

    [GeneratedRegex(@"^1(\.[0-9]+){0,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex Version1();
}
