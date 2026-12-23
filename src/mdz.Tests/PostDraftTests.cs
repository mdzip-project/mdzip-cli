using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using MDZip.Core;
using MDZip.Post;

namespace MDZip.Tests;

/// <summary>
/// Reading a draft for <c>mdz post</c>: skip blocks, title and body, images and links, and the
/// text checks. Nothing here talks to GitHub.
/// </summary>
public sealed class PostDraftTests : IDisposable
{
    internal static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01];

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "mdz-post-tests-" + Guid.NewGuid().ToString("N"));

    public PostDraftTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    /// <summary>A draft with <c>index.md</c> as its entry point and the given other files.</summary>
    internal static string Draft(string dir, string markdown, params (string Path, byte[] Content)[] files) =>
        Draft(dir, "draft.mdz", markdown, null, files);

    internal static string Draft(string dir, string name, string markdown, string? manifestExtra, params (string Path, byte[] Content)[] files)
    {
        var path = Path.Combine(dir, name);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var extra = manifestExtra is null ? "" : $", {manifestExtra}";
            Write(zip, "manifest.json", Encoding.UTF8.GetBytes(
                $$"""{ "spec": { "name": "mdzip-spec", "version": "1.2.2" }, "title": "Draft", "mode": "document", "entryPoint": "index.md", "author": { "name": "Someone" }{{extra}} }"""));
            Write(zip, "index.md", Encoding.UTF8.GetBytes(markdown));
            foreach (var (file, content) in files)
                Write(zip, file, content);
        }

        return path;
    }

    private static void Write(ZipArchive zip, string name, byte[] content)
    {
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(content);
    }

    private PostDraft Read(string markdown, params (string Path, byte[] Content)[] files) =>
        PostDraft.Read(Draft(_tempDir, markdown, files));

    [Fact]
    public void TitleIsTheHeading_AndBodyIsTheRest()
    {
        var draft = Read("<!-- description: for the site -->\n\n# Export drops the TOC #\n\n\nWhen I export, the TOC is gone.\n\n## Steps\n\n1. Export.\n");

        Assert.Empty(draft.Errors);
        Assert.Equal("Export drops the TOC", draft.Title);
        Assert.Equal("When I export, the TOC is gone.\n\n## Steps\n\n1. Export.", draft.Body);
    }

    [Fact]
    public void SkipBlocks_AreLeftOut_WithTheBlankLineAfter()
    {
        var draft = Read("# Title\n\n<!-- post:skip -->\nPaste each block under the field of the same name.\n<!-- /post:skip -->\n\nFirst paragraph.\n\n  <!-- post:skip -->\n  Indented note.\n  <!-- /post:skip -->\nLast paragraph.\n");

        Assert.Empty(draft.Errors);
        Assert.Equal("First paragraph.\n\nLast paragraph.", draft.Body);
    }

    [Fact]
    public void SkipMarkersInCode_AreText()
    {
        var draft = Read("# Title\n\n```markdown\n<!-- post:skip -->\nshown\n<!-- /post:skip -->\n```\n");

        Assert.Empty(draft.Errors);
        Assert.Contains("<!-- post:skip -->\nshown", draft.Body);
    }

    [Theory]
    [InlineData("# T\n\n<!-- post:skip -->\nnever closed\n", "never closed with")]
    [InlineData("# T\n\n<!-- post:skip -->\n<!-- post:skip -->\nx\n<!-- /post:skip -->\n", "inside another")]
    [InlineData("# T\n\nx\n<!-- /post:skip -->\n", "has no")]
    [InlineData("Intro text.\n\n# Title\n", "must start with a # heading")]
    [InlineData("No heading at all.\n", "must start with a # heading")]
    [InlineData("<!-- just a comment -->\n", "no # heading")]
    [InlineData("#\n\nBody.\n", "is empty")]
    [InlineData("## Only a subheading\n", "must start with a # heading")]
    public void BadDrafts_AreErrors(string markdown, string expected)
    {
        var draft = Read(markdown);

        Assert.Contains(draft.Errors, e => e.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void HeadingAfterAMultiLineComment_IsTheTitle()
    {
        var draft = Read("<!--\nnotes for the site\n-->\n# Title\n\nBody.\n");

        Assert.Empty(draft.Errors);
        Assert.Equal("Title", draft.Title);
    }

    [Fact]
    public void Images_AreFoundInEveryForm_AndOnlyTheirTargetsChange()
    {
        var draft = Read(
            "# T\n\n" +
            "![Before](images/before.png \"The title\")\n\n" +
            "<p align=\"center\"><a href=\"https://example.com\"><img src=\"images/tile.png\" alt=\"Tile\" width=\"420\" height=\"180\"></a></p>\n\n" +
            "![After][after]\n\n" +
            "![Again](images/before.png) ![Web](https://example.com/x.png) [heading](#steps)\n\n" +
            "[after]: images/after.png\n",
            ("images/before.png", Png), ("images/tile.png", Png), ("images/after.png", Png));

        Assert.Empty(draft.Errors);
        Assert.Equal(["images/before.png", "images/tile.png", "images/after.png"], draft.Images.Select(i => i.ArchivePath));
        Assert.Equal(4, draft.Uses.Count);

        var body = draft.Render(path => "https://cdn/" + path);
        Assert.Contains("![Before](https://cdn/images/before.png \"The title\")", body);
        Assert.Contains("<img src=\"https://cdn/images/tile.png\" alt=\"Tile\" width=\"420\" height=\"180\">", body);
        Assert.Contains("[after]: https://cdn/images/after.png", body);
        Assert.Contains("![Again](https://cdn/images/before.png)", body);
        Assert.Contains("![Web](https://example.com/x.png)", body);
        Assert.Contains("[heading](#steps)", body);
    }

    [Fact]
    public void ImagesInCode_AreNotUploaded()
    {
        var draft = Read("# T\n\nWrite `![alt](images/x.png)` to show an image.\n\n```\n![alt](images/y.png)\n```\n");

        Assert.Empty(draft.Errors);
        Assert.Empty(draft.Images);
    }

    [Fact]
    public void MissingImage_AndLinkToAnotherFile_AreErrors()
    {
        var draft = Read("# T\n\n![Gone](images/gone.png)\n\nSee [the notes](notes.md).\n", ("notes.md", "notes"u8.ToArray()));

        Assert.Contains(draft.Errors, e => e.Contains("images/gone.png", StringComparison.Ordinal) && e.Contains("isn't in the draft", StringComparison.Ordinal));
        Assert.Contains(draft.Errors, e => e.Contains("notes.md", StringComparison.Ordinal) && e.Contains("dead link", StringComparison.Ordinal));
    }

    [Fact]
    public void OnlyTheEntryDocumentsImages_AreUploaded()
    {
        var draft = Read("# T\n\n![Shown](images/a.png)\n", ("images/a.png", Png), ("notes.md", "![Private](images/b.png)"u8.ToArray()), ("images/b.png", Png));

        Assert.Equal(["images/a.png"], draft.Images.Select(i => i.ArchivePath));
    }

    [Fact]
    public void GarbledText_IsAnError_UnlessAllowed()
    {
        var path = Draft(_tempDir, "# Itâ€™s broken\n\nBody.\n");

        Assert.Contains(PostDraft.Read(path).Errors, e => e.Contains("wrong encoding", StringComparison.Ordinal));
        var allowed = PostDraft.Read(path, allowSuspectText: true);
        Assert.Empty(allowed.Errors);
        Assert.Contains(allowed.Warnings, w => w.Contains("wrong encoding", StringComparison.Ordinal));
    }

    [Fact]
    public void ReplacementCharacter_IsAnError()
    {
        Assert.Contains(Read("# T\n\nBroken \uFFFD text.\n").Errors, e => e.Contains("U+FFFD", StringComparison.Ordinal));
    }

    [Fact]
    public void NonUtf8Post_IsAnError()
    {
        var path = Path.Combine(_tempDir, "latin1.mdz");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Write(zip, "manifest.json", """{ "spec": { "version": "1.2.2" }, "entryPoint": "index.md" }"""u8.ToArray());
            Write(zip, "index.md", [.. "# Caf"u8.ToArray(), 0xE9, (byte)'\n']);
        }

        Assert.Contains(PostDraft.Read(path).Errors, e => e.Contains("not valid UTF-8", StringComparison.Ordinal));
    }

    [Fact]
    public void ProperText_IsNotTakenForGarbled()
    {
        var draft = Read("# Café → naïve “quotes” … 漢字 😀\n\nÂme, Ãtica, and © are fine.\n");

        Assert.Empty(draft.Errors);
        Assert.Equal("Café → naïve “quotes” … 漢字 😀", draft.Title);
    }

    [Fact]
    public void HardWrappedParagraphs_AreWarned_OncePerParagraph()
    {
        var draft = Read("# T\n\nThis paragraph is wrapped\nacross three\nlines.\n\n- a list\n- is fine\n\n| a | b |\n|---|---|\n\nOne line.\n\nHard break  \nis deliberate.\n\n```\ncode\nlines\n```\n");

        var wrap = Assert.Single(draft.Warnings);
        Assert.Contains("This paragraph is wrapped", wrap);
    }

    [Fact]
    public void BlobSha_IsGits()
    {
        Assert.Equal("ce013625030ba8dba906f756967f9e9ca394464a", PostDraft.GitBlobSha("hello\n"u8.ToArray()));
    }

    [Fact]
    public void Records_AreSaved_KeepingEveryOtherField()
    {
        var path = Draft(_tempDir, "kept.mdz", "# T\n",
            "\"custom\": { \"nested\": [1, 2] }, \"post\": [ { \"to\": \"devto\", \"url\": \"https://dev.to/x\" } ]");

        PostRecords.Save(path, new JsonObject { ["to"] = "github", ["kind"] = "issue", ["url"] = "https://github.com/o/r/issues/1" });
        PostRecords.Save(path, new JsonObject { ["to"] = "github", ["kind"] = "issue", ["url"] = "https://github.com/o/r/issues/2" });

        var records = PostRecords.Read(path);
        Assert.Equal(["devto", "github"], records.Select(r => (string?)r["to"]));
        Assert.Equal("https://github.com/o/r/issues/2", (string?)PostRecords.Find(records, "github")!["url"]);

        var manifest = JsonNode.Parse(MdzArchive.ReadText(path, "manifest.json"))!;
        Assert.Equal("[1,2]", manifest["custom"]!["nested"]!.ToJsonString());
        Assert.Equal("Someone", (string?)manifest["author"]!["name"]);
        Assert.Equal("index.md", (string?)manifest["entryPoint"]);
        Assert.True(MdzArchive.Validate(path).IsValid);
    }

    [Fact]
    public void ASinglePostObject_IsReadAsAGitHubRecord()
    {
        var path = Draft(_tempDir, "single.mdz", "# T\n", "\"post\": { \"kind\": \"issue\", \"repo\": \"o/r\" }");

        var record = Assert.Single(PostRecords.Read(path));
        Assert.Equal("github", (string?)record["to"]);
        Assert.False(PostRecords.IsPosted(record));
    }
}
