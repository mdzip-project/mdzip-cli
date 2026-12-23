using System.CommandLine;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MDZip.Commands;
using MDZip.Post;

namespace MDZip.Tests;

/// <summary>
/// <c>mdz post</c> against a fake GitHub: the exact requests and their order (checks, then the
/// image commit, then the post, then the record), that a failed check writes nothing, updates,
/// and that text and the token are handled safely. Nothing is sent to GitHub.
/// </summary>
[Collection("Console")]
public sealed class PostCommandTests : IDisposable
{
    private const string Token = "test-token-do-not-print";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "mdz-post-cmd-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeGitHub _github = new();

    public PostCommandTests()
    {
        Directory.CreateDirectory(_tempDir);
        PostCommand.Token = () => Token;
        PostCommand.HttpHandler = () => _github;
        PostCommand.Today = () => new DateTime(2026, 12, 23);
    }

    public void Dispose()
    {
        PostCommand.Token = MDZip.Post.GitHub.GitHubApi.FindToken;
        PostCommand.HttpHandler = () => null;
        PostCommand.Today = () => DateTime.Now;
        Directory.Delete(_tempDir, recursive: true);
    }

    private sealed record Run(int ExitCode, string Output, string Error);

    private async Task<Run> Post(params string[] args)
    {
        var oldOut = Console.Out;
        var oldError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        try
        {
            var exitCode = await new RootCommand { PostCommand.Build() }.InvokeAsync(["post", .. args]);
            return new Run(exitCode, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
        }
    }

    private string Draft(string markdown, string? manifestExtra = null) =>
        PostDraftTests.Draft(_tempDir, "draft.mdz", markdown, manifestExtra, ("images/a.png", PostDraftTests.Png));

    private const string ImagePath = "issue-images/2026-12-23-draft/images/a.png";

    private void PublicRepos()
    {
        _github.Get("repos/o/proj", """{ "private": false, "has_issues": true, "permissions": { "push": true }, "default_branch": "main" }""");
        _github.Get("repos/o/assets", """{ "private": false, "permissions": { "push": true }, "default_branch": "main" }""");
        _github.Get("repos/o/assets/branches/main", "{}");
        _github.Get("repos/o/proj/labels/bug", """{ "name": "bug" }""");
    }

    private void ImageCommit()
    {
        _github.Get("repos/o/assets/git/ref/heads/main", """{ "object": { "sha": "head1" } }""");
        _github.Get("repos/o/assets/git/commits/head1", """{ "tree": { "sha": "tree1" } }""");
        _github.On("POST", "repos/o/assets/git/blobs", _ => (201, """{ "sha": "blob1" }"""));
        _github.On("POST", "repos/o/assets/git/trees", _ => (201, """{ "sha": "tree2" }"""));
        _github.On("POST", "repos/o/assets/git/commits", _ => (201, """{ "sha": "commit2" }"""));
        _github.On("PATCH", "repos/o/assets/git/refs/heads/main", _ => (200, "{}"));
    }

    private void IssueEndpoint(int number = 7)
    {
        JsonObject Echo(JsonNode request) => new()
        {
            ["number"] = number,
            ["html_url"] = $"https://github.com/o/proj/issues/{number}",
            ["node_id"] = $"I_{number}",
            ["title"] = (string?)request["title"],
            ["body"] = (string?)request["body"],
        };
        _github.On("POST", "repos/o/proj/issues", request => (201, Echo(request).ToJsonString()));
        _github.On("PATCH", $"repos/o/proj/issues/{number}", request => (200, Echo(request).ToJsonString()));
    }

    [Fact]
    public async Task Issue_CommitsTheImages_ThenPosts_ThenRecords()
    {
        var draft = Draft("# Export drops the TOC\n\n<!-- post:skip -->\nNote to self.\n<!-- /post:skip -->\n\n![Before](images/a.png)\n");
        PublicRepos();
        ImageCommit();
        IssueEndpoint();

        var run = await Post("github", "issue", draft, "--repo", "o/proj", "--image-repo", "o/assets", "--label", "bug");

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Contains("Posted: https://github.com/o/proj/issues/7", run.Output);

        // Reads first; then one commit; then the post.
        var writes = _github.Requests.Where(r => r.Method != "GET").Select(r => $"{r.Method} {r.Path}").ToList();
        Assert.Equal(
            ["POST repos/o/assets/git/blobs", "POST repos/o/assets/git/trees", "POST repos/o/assets/git/commits",
             "PATCH repos/o/assets/git/refs/heads/main", "POST repos/o/proj/issues"],
            writes);
        Assert.Contains(_github.Requests, r => r.Path == $"repos/o/assets/contents/{ImagePath}?ref=main");

        var tree = JsonNode.Parse(_github.Body("POST", "repos/o/assets/git/trees"))!;
        Assert.Equal("tree1", (string?)tree["base_tree"]);
        Assert.Equal(ImagePath, (string?)tree["tree"]![0]!["path"]);
        Assert.Equal("[\"head1\"]", JsonNode.Parse(_github.Body("POST", "repos/o/assets/git/commits"))!["parents"]!.ToJsonString());

        var issue = JsonNode.Parse(_github.Body("POST", "repos/o/proj/issues"))!;
        Assert.Equal("Export drops the TOC", (string?)issue["title"]);
        Assert.Equal($"![Before](https://raw.githubusercontent.com/o/assets/commit2/{ImagePath})", (string?)issue["body"]);
        Assert.Equal("[\"bug\"]", issue["labels"]!.ToJsonString());

        var record = PostRecords.Find(PostRecords.Read(draft), "github")!;
        Assert.Equal("https://github.com/o/proj/issues/7", (string?)record["url"]);
        Assert.Equal(7, (int?)record["number"]);
        Assert.Equal("issue-images/2026-12-23-draft", (string?)record["imageFolder"]);
        Assert.Equal("commit2", (string?)record["images"]!["images/a.png"]!["commit"]);
        Assert.Equal(PostDraft.GitBlobSha(PostDraftTests.Png), (string?)record["images"]!["images/a.png"]!["sha"]);
    }

    [Fact]
    public async Task FailedCheck_WritesNothing()
    {
        var draft = Draft("# T\n\n![a](images/a.png)\n");
        var before = File.ReadAllBytes(draft);
        PublicRepos();
        ImageCommit();
        IssueEndpoint();

        var run = await Post("github", "issue", draft, "--repo", "o/proj", "--image-repo", "o/assets", "--label", "no-such-label");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("has no label \"no-such-label\"", run.Error);
        Assert.Contains("Nothing was uploaded or posted.", run.Error);
        Assert.All(_github.Requests, r => Assert.Equal("GET", r.Method));
        Assert.Equal(before, File.ReadAllBytes(draft));
    }

    [Fact]
    public async Task PrivateImageRepo_IsRefused()
    {
        var draft = Draft("# T\n\n![a](images/a.png)\n");
        PublicRepos();
        _github.Get("repos/o/secret", """{ "private": true, "permissions": { "push": true }, "default_branch": "main" }""");

        var run = await Post("github", "issue", draft, "--repo", "o/proj", "--image-repo", "o/secret");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("is private", run.Error);
        Assert.All(_github.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task ImagesWithoutAnImageRepo_NeedARepoYouCanPushTo()
    {
        var draft = Draft("# T\n\n![a](images/a.png)\n");
        _github.Get("repos/o/proj", """{ "private": false, "has_issues": true, "permissions": { "push": false } }""");

        var run = await Post("github", "issue", draft, "--repo", "o/proj");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("--image-repo", run.Error);
    }

    [Fact]
    public async Task PostedDraft_IsRefused_WithoutUpdate()
    {
        var draft = Draft("# T\n", "\"post\": [ { \"to\": \"github\", \"kind\": \"issue\", \"repo\": \"o/proj\", \"url\": \"https://github.com/o/proj/issues/7\", \"number\": 7 } ]");

        var run = await Post(draft);

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("already posted: https://github.com/o/proj/issues/7", run.Error);
        Assert.Empty(_github.Requests);
    }

    [Fact]
    public async Task Update_EditsTheRecordedIssue_AndReusesUnchangedImages()
    {
        var sha = PostDraft.GitBlobSha(PostDraftTests.Png);
        var draft = Draft("# New title\n\n![a](images/a.png)\n",
            "\"post\": [ { \"to\": \"github\", \"kind\": \"issue\", \"repo\": \"o/proj\", \"imageRepo\": \"o/assets\", \"imageFolder\": \"f\", " +
            "\"url\": \"https://github.com/o/proj/issues/7\", \"number\": 7, \"nodeId\": \"I_7\", \"posted\": \"2026-12-22T10:00:00Z\", " +
            $"\"images\": {{ \"images/a.png\": {{ \"sha\": \"{sha}\", \"commit\": \"old1\" }} }} }} ]");
        PublicRepos();
        _github.Get("repos/o/assets/contents/f/images/a.png?ref=main", $$"""{ "sha": "{{sha}}" }""");
        IssueEndpoint();

        var run = await Post(draft, "--update");

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Contains("Updated: https://github.com/o/proj/issues/7", run.Output);
        Assert.Equal(["PATCH repos/o/proj/issues/7"], _github.Requests.Where(r => r.Method != "GET").Select(r => $"{r.Method} {r.Path}"));
        var sent = JsonNode.Parse(_github.Body("PATCH", "repos/o/proj/issues/7"))!;
        Assert.Equal("New title", (string?)sent["title"]);
        Assert.Equal("![a](https://raw.githubusercontent.com/o/assets/old1/f/images/a.png)", (string?)sent["body"]);

        var record = PostRecords.Find(PostRecords.Read(draft), "github")!;
        Assert.Equal("2026-12-22T10:00:00Z", (string?)record["posted"]);
        Assert.NotNull(record["updated"]);
    }

    [Fact]
    public async Task UpdateCantMoveThePost()
    {
        var draft = Draft("# T\n", "\"post\": [ { \"to\": \"github\", \"kind\": \"issue\", \"repo\": \"o/proj\", \"url\": \"u\", \"number\": 7 } ]");

        var run = await Post("github", draft, "--update", "--repo", "o/other");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("can't change it", run.Error);
    }

    [Fact]
    public async Task Discussion_FindsTheCategoryByName_AndPostsThroughGraphQL()
    {
        var draft = PostDraftTests.Draft(_tempDir, "news.mdz", "# News\n\nBody.\n", null);
        _github.Get("repos/o/proj", """{ "private": false, "permissions": { "push": true } }""");
        _github.On("POST", "graphql", request =>
        {
            var query = (string)request["query"]!;
            if (query.Contains("discussionCategories", StringComparison.Ordinal))
                return (200, """{ "data": { "repository": { "id": "R_1", "hasDiscussionsEnabled": true, "discussionCategories": { "nodes": [ { "id": "C_1", "name": "Announcements" } ] } } } }""");
            var variables = request["variables"]!;
            Assert.Equal("R_1", (string?)variables["repo"]);
            Assert.Equal("C_1", (string?)variables["category"]);
            return (200, new JsonObject
            {
                ["data"] = new JsonObject
                {
                    ["createDiscussion"] = new JsonObject
                    {
                        ["discussion"] = new JsonObject
                        {
                            ["id"] = "D_1", ["number"] = 29, ["url"] = "https://github.com/o/proj/discussions/29",
                            ["title"] = (string?)variables["title"], ["body"] = (string?)variables["body"],
                        },
                    },
                },
            }.ToJsonString());
        });

        var run = await Post("github", "discussion", draft, "--repo", "o/proj", "--category", "announcements");

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Contains("Posted: https://github.com/o/proj/discussions/29", run.Output);
        var record = PostRecords.Find(PostRecords.Read(draft), "github")!;
        Assert.Equal("D_1", (string?)record["nodeId"]);
        Assert.Equal("announcements", (string?)record["category"]);
    }

    [Fact]
    public async Task UnknownCategory_ListsTheOnesThereAre()
    {
        var draft = PostDraftTests.Draft(_tempDir, "news.mdz", "# News\n", null);
        _github.Get("repos/o/proj", """{ "private": false, "permissions": { "push": true } }""");
        _github.On("POST", "graphql", _ => (200, """{ "data": { "repository": { "id": "R_1", "hasDiscussionsEnabled": true, "discussionCategories": { "nodes": [ { "id": "C_1", "name": "Ideas" }, { "id": "C_2", "name": "Q&A" } ] } } } }"""));

        var run = await Post("github", "discussion", draft, "--repo", "o/proj", "--category", "News");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("It has: Ideas, Q&A", run.Error);
        Assert.Single(_github.Requests, r => r.Path == "graphql");
    }

    [Fact]
    public async Task DryRun_WithoutAToken_ShowsThePost_AndSendsNothing()
    {
        PostCommand.Token = () => null;
        var draft = Draft("# T\n\n![a](images/a.png)\n");
        var outDir = Path.Combine(_tempDir, "out");

        var run = await Post("github", "issue", draft, "--repo", "o/proj", "--image-repo", "o/assets", "--dry-run", "--out", outDir, "--out-images");

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Empty(_github.Requests);
        Assert.Contains("No GitHub token", run.Output);
        Assert.Contains("upload  images/a.png", run.Output);
        Assert.Equal("T\n", File.ReadAllText(Path.Combine(outDir, "title.txt")));
        Assert.Equal($"![a](https://raw.githubusercontent.com/o/assets/<pending sha>/{ImagePath})\n", File.ReadAllText(Path.Combine(outDir, "body.md")));
        Assert.Equal(PostDraftTests.Png, File.ReadAllBytes(Path.Combine(outDir, "images", "a.png")));
        Assert.Empty(PostRecords.Read(draft));
    }

    [Fact]
    public async Task DryRun_ImageBase_PointsImagesWhereYouSay()
    {
        PostCommand.Token = () => null;
        var draft = Draft("# T\n\n![a](images/a.png)\n");

        var run = await Post("github", "issue", draft, "--repo", "o/proj", "--dry-run", "--image-base", "https://example.com/media/");

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Contains("![a](https://example.com/media/images/a.png)", run.Output);
    }

    [Fact]
    public async Task NoToken_WithoutDryRun_IsAnError()
    {
        PostCommand.Token = () => null;

        var run = await Post("github", "issue", Draft("# T\n"), "--repo", "o/proj");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("GH_TOKEN", run.Error);
    }

    [Fact]
    public async Task Text_IsSentAsUtf8_AndTheTokenIsNeverShown()
    {
        var draft = Draft("# Café → naïve “quotes” … 漢字 😀\n\nBody — with ümlauts.\n");
        PublicRepos();
        IssueEndpoint();

        var run = await Post("github", "issue", draft, "--repo", "o/proj");

        Assert.True(run.ExitCode == 0, run.Error);
        var request = _github.Requests.Single(r => r.Method == "POST");
        Assert.Contains("Café → naïve “quotes” … 漢字", request.Body); // UTF-8 bytes, not \u escapes or a code page
        Assert.Equal("Café → naïve “quotes” … 漢字 😀", (string?)JsonNode.Parse(request.Body)!["title"]);
        Assert.Equal("Body — with ümlauts.", (string?)JsonNode.Parse(request.Body)!["body"]);
        Assert.All(_github.Requests, r => Assert.Equal($"Bearer {Token}", r.Authorization));
        Assert.DoesNotContain(Token, run.Output + run.Error);
    }

    [Fact]
    public async Task GitHubErrors_DontShowTheToken()
    {
        _github.On("GET", "repos/o/proj", _ => (401, $$"""{ "message": "Bad credentials" }"""));

        var run = await Post("github", "issue", Draft("# T\n"), "--repo", "o/proj");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("401 Bad credentials", run.Error);
        Assert.DoesNotContain(Token, run.Output + run.Error);
    }

    [Fact]
    public async Task FailedPost_AfterTheImageCommit_RecordsTheImages_SoARerunReusesThem()
    {
        var draft = Draft("# T\n\n![a](images/a.png)\n");
        PublicRepos();
        ImageCommit();
        _github.On("POST", "repos/o/proj/issues", _ => (500, """{ "message": "Server Error" }"""));

        var run = await Post("github", "issue", draft, "--repo", "o/proj", "--image-repo", "o/assets");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("running it again reuses them", run.Error);
        var record = PostRecords.Find(PostRecords.Read(draft), "github")!;
        Assert.False(PostRecords.IsPosted(record));
        Assert.Equal("commit2", (string?)record["images"]!["images/a.png"]!["commit"]);
    }

    [Fact]
    public async Task NoRecord_LeavesTheDraftUnchanged()
    {
        var draft = Draft("# T\n");
        var before = File.ReadAllBytes(draft);
        PublicRepos();
        IssueEndpoint();

        var run = await Post("github", "issue", draft, "--repo", "o/proj", "--no-record");

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal(before, File.ReadAllBytes(draft));
    }

    [Fact]
    public async Task PlainPost_NeedsADestination()
    {
        var run = await Post(Draft("# T\n"));

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("doesn't say where to post it", run.Error);
    }

    [Fact]
    public async Task PlainPost_UsesTheTargetSetInTheManifest()
    {
        var draft = Draft("# T\n", "\"post\": [ { \"to\": \"github\", \"kind\": \"issue\", \"repo\": \"o/proj\" } ]");
        PublicRepos();
        IssueEndpoint();

        var run = await Post(draft);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Contains("Posted: https://github.com/o/proj/issues/7", run.Output);
    }

    [Fact]
    public async Task UnknownDestination_IsNamed()
    {
        var run = await Post(Draft("# T\n", "\"post\": [ { \"to\": \"devto\" } ]"));

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("can't post to \"devto\" yet", run.Error);
    }

    /// <summary>Answers GitHub requests from canned routes (404 otherwise) and records each one.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<JsonNode, (int Status, string Json)>> _routes = new(StringComparer.Ordinal);

        public List<(string Method, string Path, string Body, string? Authorization)> Requests { get; } = [];

        public void Get(string path, string json) => On("GET", path, _ => (200, json));

        public void On(string method, string path, Func<JsonNode, (int, string)> answer) => _routes[$"{method} {path}"] = answer;

        public string Body(string method, string path) => Requests.Last(r => r.Method == method && r.Path == path).Body;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery.TrimStart('/');
            path = Uri.UnescapeDataString(path);
            var body = request.Content is null ? "" : Encoding.UTF8.GetString(await request.Content.ReadAsByteArrayAsync(cancellationToken));
            Requests.Add((request.Method.Method, path, body, request.Headers.Authorization?.ToString()));

            if (!_routes.TryGetValue($"{request.Method.Method} {path}", out var answer))
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{ "message": "Not Found" }""") };
            var (status, json) = answer(body.Length == 0 ? new JsonObject() : JsonNode.Parse(body)!);
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
