using System.CommandLine;
using System.IO.Compression;
using MDZip.Commands;

namespace MDZip.Tests;

/// <summary><c>mdz ls -l</c> lists stored folder entries (MDZip.Core 2.3.0) and counts them apart from files.</summary>
[Collection("Console")]
public sealed class LsCommandTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "mdz-ls-tests-" + Guid.NewGuid().ToString("N"));

    public LsCommandTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    [Fact]
    public async Task LongListing_ShowsFolderEntries_AndCountsThemApart()
    {
        var archive = Path.Combine(_tempDir, "folders.mdz");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            foreach (var (name, text) in new[] { ("manifest.json", """{ "spec": { "version": "1.2.2" }, "entryPoint": "index.md" }"""), ("index.md", "# Doc\n") })
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
            }

            zip.CreateEntry("empty/");
        }

        var oldOut = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            Assert.Equal(0, await new RootCommand { LsCommand.Build() }.InvokeAsync(["ls", archive, "-l"]));
        }
        finally
        {
            Console.SetOut(oldOut);
        }

        Assert.Contains("empty/", output.ToString());
        Assert.Contains("2 file(s), 1 folder(s)", output.ToString());
    }
}
