using System.CommandLine;
using System.IO.Compression;
using System.Text;
using MDZip.Commands;
using MDZip.Core;
using MDZip.Importers;

namespace MDZip.Tests;

public class ImportCommandTests : IDisposable
{
    private const string Info = """{"version":2,"type":"net.daringfireball.markdown","transient":false}""";
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0xFF];

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "mdz-import-tests-" + Guid.NewGuid().ToString("N"));

    public ImportCommandTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private string Folder(string name, params (string Path, byte[] Content)[] files)
    {
        var dir = Path.Combine(_tempDir, name);
        foreach (var (path, content) in files)
        {
            var full = Path.Combine(dir, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, content);
        }
        return dir;
    }

    private string Zip(string name, params (string Path, byte[] Content)[] files)
    {
        var file = Path.Combine(_tempDir, name);
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (path, content) in files)
        {
            using var stream = zip.CreateEntry(path).Open();
            stream.Write(content);
        }
        return file;
    }

    private string Output => Path.Combine(_tempDir, "out.mdz");

    private Task<int> Import(string source, params string[] more) =>
        new RootCommand { ImportCommand.Build() }.InvokeAsync(["import", source, Output, .. more]);

    private static ImportedDocument Read(string source) => new TextBundleImporter().Import(ImportSource.Open(source));

    [Fact]
    public async Task Folder_BecomesAnArchive()
    {
        var source = Folder("Trip Notes.textbundle",
            ("text.md", Utf8("# Trip\r\n\r\n![Map](assets/map.png)\r\n")), ("assets/map.png", Png), ("info.json", Utf8(Info)));

        Assert.Equal(0, await Import(source + Path.DirectorySeparatorChar));

        Assert.Equal(["assets/map.png", "index.md", "manifest.json"], MdzArchive.List(Output));
        Assert.Equal("# Trip\n\n![Map](assets/map.png)\n", MdzArchive.ReadText(Output, "index.md"));
        Assert.Equal(Png, MdzArchive.ReadBytes(Output, "assets/map.png"));
        var manifest = MdzArchive.ReadManifest(Output)!;
        Assert.Equal("Trip Notes", manifest.Title);
        Assert.Equal("index.md", manifest.EntryPoint);
        Assert.Equal("mdz-cli", manifest.Producer?.Application?.Name);
        var check = MdzArchive.Validate(Output);
        Assert.True(check.IsValid);
        Assert.Empty(check.Warnings);
        Assert.Empty(MdzArchive.FindOrphanedAssets(Output).UnresolvedReferences);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Original.textbundle/")]
    public async Task TextPack_WithOrWithoutTheWrappingFolder(string prefix)
    {
        var source = Zip("Note.textpack",
            (prefix + "info.json", Utf8(Info)), (prefix + "text.markdown", Utf8("# Note\n")), (prefix + "assets/a.png", Png),
            ("__MACOSX/" + prefix + "._text.markdown", Png), (prefix + ".DS_Store", Png));

        Assert.Equal(0, await Import(source));

        Assert.Equal(["assets/a.png", "index.md", "manifest.json"], MdzArchive.List(Output));
        Assert.Equal("Note", MdzArchive.ReadManifest(Output)!.Title);
    }

    [Fact]
    public async Task Title_AndForce()
    {
        var source = Folder("a.textbundle", ("text.md", Utf8("# A\n")), ("info.json", Utf8(Info)));
        Assert.Equal(0, await Import(source));
        Assert.Equal(1, await Import(source, "--title", "Other"));
        Assert.Equal("a", MdzArchive.ReadManifest(Output)!.Title);
        Assert.Equal(0, await Import(source, "--title", "Other", "--force"));
        Assert.Equal("Other", MdzArchive.ReadManifest(Output)!.Title);
    }

    [Fact]
    public async Task NamesNotAllowedInAnMdz_AreRenamed_AndLinksFollow()
    {
        // Allowed on macOS, not in an .mdz. Built as a ZIP because Windows can't create such files.
        var source = Zip("n.textpack",
            ("info.json", Utf8(Info)),
            ("text.md", Utf8("![a](assets/what%3F.png) ![b](<assets/what?.png>) <img src=\"./assets/what?.png\">\n\nassets/what?.png is a path. See manifest.json and [it](manifest.json).\n\n[r]: assets/what?.png\n")),
            ("assets/what?.png", Png), ("assets/what_.png", Utf8("other")), ("manifest.json", Utf8("{}")));

        Assert.Equal(0, await Import(source));

        Assert.Equal(Png, MdzArchive.ReadBytes(Output, "assets/what_-2.png"));
        Assert.Equal("other", MdzArchive.ReadText(Output, "assets/what_.png"));
        Assert.Equal("{}", MdzArchive.ReadText(Output, "manifest-2.json"));
        Assert.Equal(
            "![a](assets/what_-2.png) ![b](<assets/what_-2.png>) <img src=\"./assets/what_-2.png\">\n\nassets/what?.png is a path. See manifest.json and [it](manifest-2.json).\n\n[r]: assets/what_-2.png\n",
            MdzArchive.ReadText(Output, "index.md"));
    }

    [Theory]
    [InlineData("assets/what%3F%20(1).png")] // Bear's spelling: brackets left as they are
    [InlineData("assets/what%3F%20%281%29.png")]
    [InlineData("assets/what%3f%20%281%29.png")] // lowercase hex
    [InlineData("<assets/what? (1).png>")]
    public async Task RenamedLinks_AreFound_HoweverTheyAreEncoded(string link)
    {
        var source = Zip("b.textpack",
            ("info.json", Utf8(Info)), ("text.md", Utf8($"![a]({link})\n")), ("assets/what? (1).png", Png));

        Assert.Equal(0, await Import(source));

        Assert.Equal(Png, MdzArchive.ReadBytes(Output, "assets/what_ (1).png"));
        var expected = link.StartsWith('<') ? "<assets/what_%20%281%29.png>" : "assets/what_%20%281%29.png";
        Assert.Equal($"![a]({expected})\n", MdzArchive.ReadText(Output, "index.md"));
    }

    [Fact]
    public async Task RenamedLinks_WithNonAsciiNames_AreFound()
    {
        var source = Zip("e.textpack",
            ("info.json", Utf8(Info)),
            ("text.md", Utf8("![a](assets/%F0%9F%8C%B1%20caf%C3%A9:1.png) ![b](assets/🌱%20café%3A1.png)\n")),
            ("assets/🌱 café:1.png", Png));

        Assert.Equal(0, await Import(source));

        const string renamed = "assets/%F0%9F%8C%B1%20caf%C3%A9_1.png";
        Assert.Equal($"![a]({renamed}) ![b]({renamed})\n", MdzArchive.ReadText(Output, "index.md"));
    }

    [Fact]
    public async Task AnExistingIndex_IsKept()
    {
        var source = Folder("i.textbundle", ("text.md", Utf8("# Main\n")), ("index.md", Utf8("# Extra\n")), ("info.json", Utf8(Info)));
        Assert.Equal(0, await Import(source));
        Assert.Equal("text.md", MdzArchive.ResolveEntryPoint(Output));
        Assert.Equal("# Extra\n", MdzArchive.ReadText(Output, "index.md"));
    }

    [Fact]
    public void InfoWithoutAPlaceInTheManifest_IsReported()
    {
        var source = Folder("i.textbundle", ("text.md", Utf8("x")),
            ("info.json", Utf8("""{"version":2,"sourceURL":"file:///Users/me/x.md","com.example.app":{"k":1}}""")));
        var document = Read(source);
        Assert.Contains(document.Notes, n => n.Contains("sourceURL, com.example.app"));
        Assert.DoesNotContain(document.Files, f => f.ArchivePath == "info.json");
    }

    [Theory]
    [InlineData("text.txt", null, true)]
    [InlineData("text.txt", "net.daringfireball.markdown", true)]
    [InlineData("text.txt", "com.quoteunquoteapps.fountain", false)]
    [InlineData("text.fountain", "com.quoteunquoteapps.fountain", false)]
    [InlineData("text.html", "public.html", false)]
    public void OnlyMarkdownIsImported(string name, string? type, bool works)
    {
        var info = type is null ? """{"version":1}""" : $$"""{"version":2,"type":"{{type}}"}""";
        var source = Folder("t.textbundle", (name, Utf8("x")), ("info.json", Utf8(info)));
        if (works)
            Assert.Equal("index.md", Read(source).EntryPoint);
        else
            Assert.Contains("isn't Markdown", Assert.Throws<ImportException>(() => Read(source)).Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    public void MissingOrDamagedInfo_StillImports(string? info)
    {
        var files = new List<(string, byte[])> { ("text.md", Utf8("x")) };
        if (info is not null) files.Add(("info.json", Utf8(info)));
        Assert.Contains(Read(Folder("m.textbundle", [.. files])).Notes, n => n.Contains("info.json"));
    }

    [Fact]
    public async Task OtherSources_AreRefused_AndNothingIsWritten()
    {
        Assert.Equal(1, await Import(Path.Combine(_tempDir, "missing.textpack")));
        Assert.Equal(1, await Import(Folder("plain", ("text.md", Utf8("x")))));
        Assert.Equal(1, await Import(Zip("other.zip", ("index.md", Utf8("x")))));
        Assert.Equal(1, await Import(Zip("empty.textpack", ("info.json", Utf8(Info)))));
        File.WriteAllText(Path.Combine(_tempDir, "note.md"), "x");
        Assert.Equal(1, await Import(Path.Combine(_tempDir, "note.md")));
        Assert.Equal(1, await Import(Zip("two.zip",
            ("a.textbundle/text.md", Utf8("a")), ("a.textbundle/info.json", Utf8(Info)),
            ("b.textbundle/text.md", Utf8("b")), ("b.textbundle/info.json", Utf8(Info)))));
        Assert.False(File.Exists(Output));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public void SymbolicLinks_AreNotFollowed()
    {
        var zipped = Zip("l.textpack", ("text.md", Utf8("x")), ("info.json", Utf8(Info)));
        using (var zip = ZipFile.Open(zipped, ZipArchiveMode.Update))
        {
            var link = zip.CreateEntry("assets/key.png");
            link.ExternalAttributes = unchecked((int)0xA1FF0000);
            using var stream = link.Open();
            stream.Write(Utf8("/etc/passwd"));
        }
        AssertSkipped(Read(zipped));

        var folder = Folder("l.textbundle", ("text.md", Utf8("x")), ("info.json", Utf8(Info)), ("assets/a.png", Png));
        var secret = Path.Combine(_tempDir, "secret.txt");
        File.WriteAllText(secret, "secret");
        try { File.CreateSymbolicLink(Path.Combine(folder, "assets", "key.png"), secret); }
        catch (IOException) { return; } // Windows without Developer Mode can't create links.
        AssertSkipped(Read(folder));

        static void AssertSkipped(ImportedDocument document)
        {
            Assert.Contains(document.Notes, n => n.Contains("assets/key.png"));
            Assert.DoesNotContain(document.Files, f => f.ArchivePath == "assets/key.png");
        }
    }

    private const string WflixuManifest = """
        {"version":"1.0.0","title":"Trip: part 1/2","author":"A. Writer","date":"2025-12-11","filename":"trip.md","language":"en",
         "subject":null,"keywords":["a","b"],"assets":[{"id":"a","path":"assets/images/a.png","type":"image","alt":"A","title":null}]}
        """;

    [Fact]
    public async Task Wflixu_LinksAndManifestAreConverted()
    {
        var source = Zip("trip.mdz",
            ("index.md", Utf8("![A](assets://assets/images/a.png) <img src=\"assets://assets/images/a.png\">\n![B](assets://assets/files/b.jpg?source=1)\nassets:// is a scheme.\n")),
            ("manifest.json", Utf8(WflixuManifest)), ("assets/images/a.png", Png), ("assets/files/b.jpg?source=1", Png));

        Assert.Equal(0, await Import(source));

        Assert.Equal(
            "![A](assets/images/a.png) <img src=\"assets/images/a.png\">\n![B](assets/files/b.jpg)\nassets:// is a scheme.\n",
            MdzArchive.ReadText(Output, "index.md"));
        Assert.Equal(["assets/files/b.jpg", "assets/images/a.png", "index.md", "manifest.json"], MdzArchive.List(Output));
        var manifest = MdzArchive.ReadManifest(Output)!;
        Assert.Equal("Trip: part 1/2", manifest.Title);
        Assert.Equal("A. Writer", manifest.Author?.Name);
        Assert.Equal("2025-12-11T12:00:00Z", manifest.Created);
        Assert.Equal("en", manifest.Language);
        Assert.Equal(["a", "b"], manifest.Keywords!);
        Assert.Null(manifest.Version);
        var check = MdzArchive.Validate(Output);
        Assert.True(check.IsValid);
        Assert.Empty(check.Warnings);
        Assert.Contains(new WflixuMdzImporter().Import(ImportSource.Open(source)).Notes, n => n.EndsWith("manifest: filename."));
    }

    [Theory]
    [InlineData("""{"spec":{"version":"1.2.2"},"version":"1.0.0","title":"T","author":{"name":"A"}}""")]
    [InlineData("""{"version":"1.0.0","title":"T","entryPoint":"index.md","date":"2025-12-11"}""")]
    [InlineData("""{"version":"1.0.0","title":"T"}""")]
    [InlineData("""{"version":"2.0.0","title":"T","assets":[]}""")]
    public async Task AnMdzipArchive_IsNotTakenForWflixu(string manifest)
    {
        Assert.Equal(1, await Import(Zip("m.mdz", ("index.md", Utf8("x")), ("manifest.json", Utf8(manifest)))));
        Assert.False(File.Exists(Output));
    }

    [Fact]
    public async Task TheSourceIsNeverReplaced()
    {
        var source = Zip("out.mdz", ("index.md", Utf8("x")), ("manifest.json", Utf8(WflixuManifest)));
        var before = File.ReadAllBytes(source);
        Assert.Equal(1, await Import(source, "--force"));
        Assert.Equal(before, File.ReadAllBytes(source));
    }
}
