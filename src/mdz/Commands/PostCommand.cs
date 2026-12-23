using System.CommandLine;
using System.CommandLine.Invocation;
using System.Text;
using System.Text.Json.Nodes;
using MDZip.Post;
using MDZip.Post.GitHub;

namespace MDZip.Commands;

/// <summary>
/// Implements 'mdz post': publishes an .mdz draft. The entry document is the post (its first
/// # heading the title), its images are hosted and linked in place, and where it was posted is
/// recorded in the draft's manifest. GitHub issues and Discussions are the first destination.
/// </summary>
public static class PostCommand
{
    /// <summary>Supplies the HTTP handler GitHub calls go through; tests replace it with a fake.</summary>
    public static Func<HttpMessageHandler?> HttpHandler { get; set; } = () => null;

    /// <summary>Finds the GitHub token; tests replace it.</summary>
    public static Func<string?> Token { get; set; } = GitHubApi.FindToken;

    /// <summary>Today's date, for the default image folder; tests replace it.</summary>
    public static Func<DateTime> Today { get; set; } = () => DateTime.Now;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static Command Build()
    {
        var dryRun = new Option<bool>("--dry-run", "Build the post and run every check, then show it. Nothing is uploaded, posted or changed.");
        var outDir = new Option<DirectoryInfo?>("--out", "Also write title.txt and body.md (UTF-8) to this folder.");
        var outImages = new Option<bool>("--out-images", "With --out, also write the images the post uses, under their paths in the draft.");
        var imageBase = new Option<string?>("--image-base", "In a --dry-run body, point each image at <url>/<path in the draft>, for publishing it yourself.");
        var update = new Option<bool>("--update", "Edit the post recorded in the draft instead of making a new one.");
        var noRecord = new Option<bool>("--no-record", "Don't record the post in the draft's manifest.json.");
        var allowSuspect = new Option<bool>("--allow-suspect-text", "Post even though the text looks garbled by a wrong encoding (for a post about that).");

        var repo = new Option<string?>("--repo", "Where the issue or Discussion goes: owner/name.");
        var category = new Option<string?>("--category", "The Discussion category, by name (Discussions only).");
        var label = new Option<string[]>("--label", "An issue label. Repeat for more.") { Arity = ArgumentArity.ZeroOrMore };
        var imageRepo = new Option<string?>("--image-repo", "A public repository to commit the images to: owner/name. Defaults to --repo when that's public and you can push to it.");
        var imageBranch = new Option<string?>("--image-branch", "The image repository's branch. Defaults to its default branch.");
        var folder = new Option<string?>("--folder", "The folder for the images in the image repository. Defaults to issue-images/<date>-<draft> or announcements/<date>-<draft>.");

        Argument<string> Draft(bool required) => new("draft", "The .mdz draft to post.")
        {
            Arity = required ? ArgumentArity.ExactlyOne : ArgumentArity.ZeroOrOne,
        };

        var postDraft = Draft(required: false);
        var post = new Command("post",
            "Publish an .mdz draft: its entry document is the post, with the images uploaded and linked in place.\n\n" +
            "Examples:\n" +
            "  mdz post github issue bug.mdz --repo owner/project --image-repo owner/assets --dry-run\n" +
            "  mdz post github discussion notes.mdz --repo owner/project --category Announcements\n" +
            "  mdz post bug.mdz --update")
        {
            postDraft,
        };
        foreach (var option in new Option[] { dryRun, outDir, outImages, imageBase, update, noRecord, allowSuspect })
            post.AddGlobalOption(option);

        var githubDraft = Draft(required: false);
        var github = new Command("github", "Post to GitHub, as an issue or a Discussion. Images are committed to a public repository and linked pinned to that commit.")
        {
            githubDraft,
        };
        foreach (var option in new Option[] { repo, category, label, imageRepo, imageBranch, folder })
            github.AddGlobalOption(option);
        post.AddCommand(github);

        var issueDraft = Draft(required: true);
        var issue = new Command("issue", "Post the draft as a GitHub issue.") { issueDraft };
        var discussionDraft = Draft(required: true);
        var discussion = new Command("discussion", "Post the draft as a GitHub Discussion.") { discussionDraft };
        github.AddCommand(issue);
        github.AddCommand(discussion);

        PostRequest Request(InvocationContext ctx, Argument<string> draft, string? to, string? kind)
        {
            var parse = ctx.ParseResult;
            return new PostRequest
            {
                Draft = parse.GetValueForArgument(draft),
                To = to,
                Kind = kind,
                DryRun = parse.GetValueForOption(dryRun),
                Out = parse.GetValueForOption(outDir),
                OutImages = parse.GetValueForOption(outImages),
                ImageBase = parse.GetValueForOption(imageBase),
                Update = parse.GetValueForOption(update),
                NoRecord = parse.GetValueForOption(noRecord),
                AllowSuspectText = parse.GetValueForOption(allowSuspect),
                Repo = to is null ? null : parse.GetValueForOption(repo),
                Category = to is null ? null : parse.GetValueForOption(category),
                Labels = to is null ? [] : parse.GetValueForOption(label) ?? [],
                ImageRepo = to is null ? null : parse.GetValueForOption(imageRepo),
                ImageBranch = to is null ? null : parse.GetValueForOption(imageBranch),
                Folder = to is null ? null : parse.GetValueForOption(folder),
            };
        }

        post.SetHandler(async (InvocationContext ctx) => ctx.ExitCode = await RunAsync(Request(ctx, postDraft, null, null)));
        github.SetHandler(async (InvocationContext ctx) => ctx.ExitCode = await RunAsync(Request(ctx, githubDraft, "github", null)));
        issue.SetHandler(async (InvocationContext ctx) => ctx.ExitCode = await RunAsync(Request(ctx, issueDraft, "github", "issue")));
        discussion.SetHandler(async (InvocationContext ctx) => ctx.ExitCode = await RunAsync(Request(ctx, discussionDraft, "github", "discussion")));
        return post;
    }

    /// <summary>
    /// Runs the post. Order matters: every check (the draft's and the destination's) runs first,
    /// then the images are committed, then the post is made, then it is recorded. A failed check
    /// writes nothing.
    /// </summary>
    public static async Task<int> RunAsync(PostRequest request)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.Draft))
                throw new PostException("Name the draft to post: mdz post github issue <draft.mdz> ...");
            var path = Path.GetFullPath(request.Draft);
            if (!File.Exists(path))
                throw new PostException($"'{request.Draft}' doesn't exist.");

            var records = PostRecords.Read(path);
            var to = request.To ?? records.Count switch
            {
                0 => throw new PostException("The draft doesn't say where to post it. Say so: mdz post github issue <draft> --repo owner/name, or mdz post github discussion <draft> ..."),
                1 => (string?)records[0]["to"] ?? "github",
                _ => throw new PostException($"The draft is recorded for {string.Join(", ", records.Select(r => (string?)r["to"]))}. Say which: mdz post <destination> <draft>."),
            };
            if (!to.Equals("github", StringComparison.OrdinalIgnoreCase))
                throw new PostException($"mdz post can't post to \"{to}\" yet. It can post to: github.");

            var existing = PostRecords.Find(records, "github");
            var posted = PostRecords.IsPosted(existing);
            if (posted && !request.Update)
                throw new PostException($"This draft is already posted: {(string?)existing!["url"]}. To change that post, run it again with --update.");
            if (request.Update && !posted)
                throw new PostException("--update, but the draft has no GitHub post recorded to update.");

            var record = existing is null ? new JsonObject { ["to"] = "github" } : (JsonObject)existing.DeepClone();
            Apply(record, request, posted);

            var draft = PostDraft.Read(path, request.AllowSuspectText);
            foreach (var warning in draft.Warnings)
                Console.Error.WriteLine($"Warning: {warning}");
            if (draft.Errors.Count > 0)
                return Fail(draft.Errors);

            var token = Token();
            if (token is null && !request.DryRun)
                throw new PostException("No GitHub token. Set GH_TOKEN or GITHUB_TOKEN, or sign in with gh auth login. (--dry-run works without one.)");

            using var api = token is null ? null : new GitHubApi(token, HttpHandler());
            var destination = new GitHubDestination(api, Today());
            var check = await destination.CheckAsync(record, draft);
            foreach (var warning in check.Warnings)
                Console.Error.WriteLine($"Warning: {warning}");
            if (check.Errors.Count > 0)
                return Fail(check.Errors);

            return request.DryRun
                ? DryRun(request, record, draft, check)
                : await PostAsync(request, path, record, draft, destination, check);
        }
        catch (Exception ex) when (ex is PostException or InvalidOperationException or IOException or HttpRequestException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    /// <summary>Command-line options override the record; the record supplies the rest. A posted record keeps its target.</summary>
    private static void Apply(JsonObject record, PostRequest request, bool posted)
    {
        void Set(string field, string? value)
        {
            if (value is null)
                return;
            if (posted && record[field] is JsonValue old && (string?)old is { } was && !string.Equals(was, value, StringComparison.OrdinalIgnoreCase))
                throw new PostException($"The draft was posted with {field} \"{was}\"; --update can't change it to \"{value}\".");
            record[field] = value;
        }

        Set("kind", request.Kind);
        Set("repo", request.Repo);
        Set("category", request.Category);
        Set("imageRepo", request.ImageRepo);
        Set("imageBranch", request.ImageBranch);
        Set("imageFolder", request.Folder?.Trim('/'));
        if (request.Labels.Count > 0)
            record["labels"] = new JsonArray(request.Labels.Select(l => (JsonNode)l).ToArray());

        if (record["kind"] is null && !posted)
            throw new PostException("Say what to post: mdz post github issue <draft> or mdz post github discussion <draft>.");
    }

    private static int DryRun(PostRequest request, JsonObject record, PostDraft draft, DestinationCheck check)
    {
        foreach (var note in check.Notes)
            Console.WriteLine($"Note: {note}");

        var imageRepo = (string?)record["imageRepo"] ?? (string?)record["repo"] ?? "owner/name";
        var folder = (string?)record["imageFolder"] ?? "";
        string Address(string archivePath) =>
            check.Hosted.TryGetValue(archivePath, out var hosted) ? hosted
            : request.ImageBase is { } baseUrl ? $"{baseUrl.TrimEnd('/')}/{GitHubApi.EscapePath(archivePath)}"
            : GitHubDestination.RawUrl(imageRepo, "<pending sha>", $"{folder}/{archivePath}");

        var body = draft.Render(Address);
        Console.WriteLine($"{((string?)record["kind"] == "discussion" ? "Discussion" : "Issue")} in {(string?)record["repo"]}{(request.Update ? $", updating {(string?)record["url"]}" : "")}");
        Console.WriteLine($"Title: {draft.Title}");
        if (draft.Images.Count > 0)
        {
            Console.WriteLine($"Images ({check.HostingPlace}):");
            foreach (var image in draft.Images)
            {
                Console.WriteLine(check.Hosted.ContainsKey(image.ArchivePath)
                    ? $"  reuse   {image.ArchivePath}  (already uploaded, same content)"
                    : $"  upload  {image.ArchivePath}  ({image.Bytes.Length:N0} bytes)");
            }
        }

        if (request.Out is not null)
        {
            WriteOut(request, draft, body);
        }
        else
        {
            Console.WriteLine();
            Console.WriteLine(body);
            Console.WriteLine();
        }

        Console.WriteLine("Dry run: nothing was uploaded, posted or changed.");
        return 0;
    }

    private static async Task<int> PostAsync(PostRequest request, string path, JsonObject record, PostDraft draft, IPostDestination destination, DestinationCheck check)
    {
        var addresses = await destination.HostImagesAsync(record, draft, check);
        if (check.ToHost.Count > 0)
            Console.WriteLine($"Uploaded {check.ToHost.Count} image(s) to {check.HostingPlace}");

        var body = draft.Render(archivePath => addresses[archivePath]);
        if (request.Out is not null)
            WriteOut(request, draft, body);

        PublishResult result;
        try
        {
            result = await destination.PublishAsync(record, draft.Title, body, request.Update);
        }
        catch (Exception ex) when (ex is PostException or HttpRequestException)
        {
            // Keep the image commit, so running it again reuses the images instead of committing them twice.
            if (!request.NoRecord && check.ToHost.Count > 0)
            {
                PostRecords.Save(path, record);
                throw new PostException($"{ex.Message} The images were committed and recorded in the draft, so running it again reuses them.");
            }

            throw;
        }

        if (!result.Matches)
            Console.Error.WriteLine("Warning: GitHub stored a title or body different from the one sent. Check the post.");
        Console.WriteLine($"{(request.Update ? "Updated" : "Posted")}: {result.Url}");

        if (!request.NoRecord)
        {
            PostRecords.Save(path, record);
            Console.WriteLine("Recorded the post in the draft's manifest.json.");
        }

        return 0;
    }

    private static void WriteOut(PostRequest request, PostDraft draft, string body)
    {
        var dir = request.Out!.FullName;
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "title.txt"), draft.Title + "\n", Utf8);
        File.WriteAllText(Path.Combine(dir, "body.md"), body + "\n", Utf8);
        var written = "title.txt and body.md";

        if (request.OutImages)
        {
            var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
            foreach (var image in draft.Images)
            {
                var file = Path.GetFullPath(Path.Combine(dir, image.ArchivePath.Replace('/', Path.DirectorySeparatorChar)));
                if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new PostException($"'{image.ArchivePath}' would be written outside {dir}.");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, image.Bytes);
            }

            written += $" and {draft.Images.Count} image(s)";
        }

        Console.WriteLine($"Wrote {written} to {dir}");
    }

    private static int Fail(IEnumerable<string> errors)
    {
        foreach (var error in errors)
            Console.Error.WriteLine($"Error: {error}");
        Console.Error.WriteLine("Nothing was uploaded or posted.");
        return 1;
    }
}

/// <summary>What 'mdz post' was asked to do.</summary>
public sealed class PostRequest
{
    public string Draft { get; init; } = "";
    public string? To { get; init; }
    public string? Kind { get; init; }
    public bool DryRun { get; init; }
    public DirectoryInfo? Out { get; init; }
    public bool OutImages { get; init; }
    public string? ImageBase { get; init; }
    public bool Update { get; init; }
    public bool NoRecord { get; init; }
    public bool AllowSuspectText { get; init; }
    public string? Repo { get; init; }
    public string? Category { get; init; }
    public IReadOnlyList<string> Labels { get; init; } = [];
    public string? ImageRepo { get; init; }
    public string? ImageBranch { get; init; }
    public string? Folder { get; init; }
}
