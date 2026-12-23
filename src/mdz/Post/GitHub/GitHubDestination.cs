using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MDZip.Post.GitHub;

/// <summary>
/// Posts a draft as a GitHub issue or Discussion. GitHub has no API for attaching images, so the
/// images are committed to a public repository (one commit, through the Git Data API, no clone) and
/// linked by <c>raw.githubusercontent.com</c> addresses pinned to that commit.
/// </summary>
/// <remarks>
/// The record's fields: <c>kind</c> (<c>issue</c> or <c>discussion</c>), <c>repo</c>, <c>labels</c>
/// or <c>category</c>, <c>imageRepo</c>, <c>imageBranch</c>, <c>imageFolder</c>; once posted
/// <c>url</c>, <c>number</c>, <c>nodeId</c>, <c>posted</c>, <c>updated</c> and <c>images</c>
/// (archive path → <c>sha</c>, <c>commit</c>).
/// </remarks>
public sealed partial class GitHubDestination(GitHubApi? api, DateTime? today = null, string? draftName = null) : IPostDestination
{
    public const string RawHost = "https://raw.githubusercontent.com";

    public string Name => "github";

    // Found by CheckAsync, used by the later steps.
    private string? _repoId;
    private string? _categoryId;
    private string? _imageRepo;
    private string? _branch;
    private string? _folder;
    private readonly Dictionary<string, string> _reusedCommits = new(StringComparer.Ordinal);

    public async Task<DestinationCheck> CheckAsync(JsonObject record, PostDraft draft)
    {
        var check = new DestinationCheck();
        var kind = Text(record, "kind");
        var repo = Text(record, "repo");
        var labels = Labels(record);
        var category = Text(record, "category");

        if (kind is not ("issue" or "discussion"))
            check.Errors.Add("Say what to post: mdz post github issue <draft> or mdz post github discussion <draft>.");
        if (repo is null)
            check.Errors.Add("Say where to post it with --repo owner/name.");
        else if (!RepoName().IsMatch(repo))
            check.Errors.Add($"--repo \"{repo}\" isn't a repository name like owner/name.");
        if (kind == "discussion" && category is null)
            check.Errors.Add("A Discussion needs a category: --category <name>, such as --category Announcements.");
        if (kind == "discussion" && labels.Count > 0)
            check.Errors.Add("Labels are for issues; a Discussion has a category instead.");

        var imageRepo = Text(record, "imageRepo");
        if (imageRepo is not null && !RepoName().IsMatch(imageRepo))
            check.Errors.Add($"--image-repo \"{imageRepo}\" isn't a repository name like owner/name.");

        _folder = Text(record, "imageFolder")?.Trim('/')
            ?? $"{(kind == "discussion" ? "announcements" : "issue-images")}/{(today ?? DateTime.Now):yyyy-MM-dd}-{Slug(draftName ?? Path.GetFileNameWithoutExtension(draft.ArchivePath))}";
        record["imageFolder"] = _folder;

        if (kind == "discussion")
        {
            foreach (var tag in ImgTags().Matches(draft.Body).Select(m => m.Value))
            {
                if (!tag.Contains("width", StringComparison.OrdinalIgnoreCase) || !tag.Contains("height", StringComparison.OrdinalIgnoreCase))
                    check.Warnings.Add($"An <img> without width and height shows full width in a Discussion: {Shorten(tag)}");
            }
        }

        if (check.Errors.Count > 0)
            return check;

        if (api is null)
        {
            check.Notes.Add("No GitHub token, so the GitHub checks were skipped: that the repositories, category and labels exist, that you can write to them, and which images are already uploaded. Set GH_TOKEN or GITHUB_TOKEN, or sign in with gh auth login.");
            check.ToHost.AddRange(draft.Images);
            check.HostingPlace = $"{imageRepo ?? repo}, folder {_folder}/";
            return check;
        }

        var target = await api.GetAsync($"repos/{repo}") as JsonObject;
        if (target is null)
        {
            check.Errors.Add($"The repository {repo} doesn't exist, or your token can't see it.");
            return check;
        }

        var canPush = (bool?)target["permissions"]?["push"] ?? false;
        var isPrivate = (bool?)target["private"] ?? false;

        if (kind == "issue")
        {
            if ((bool?)target["has_issues"] == false)
                check.Errors.Add($"{repo} has issues turned off.");
            if (labels.Count > 0 && !canPush)
                check.Errors.Add($"You can't push to {repo}, and GitHub quietly drops labels set by someone who can't. Leave out --label; the maintainers can label it.");
            foreach (var label in labels)
            {
                if (await api.GetAsync($"repos/{repo}/labels/{Uri.EscapeDataString(label)}") is null)
                    check.Errors.Add($"{repo} has no label \"{label}\".");
            }
        }
        else
        {
            var (owner, name) = Split(repo!);
            var data = await api.GraphQLAsync(
                "query($owner:String!,$name:String!){repository(owner:$owner,name:$name){id hasDiscussionsEnabled discussionCategories(first:100){nodes{id name}}}}",
                new JsonObject { ["owner"] = owner, ["name"] = name });
            var repository = data["repository"] as JsonObject;
            _repoId = (string?)repository?["id"];
            if (repository is null || (bool?)repository["hasDiscussionsEnabled"] != true)
            {
                check.Errors.Add($"{repo} has Discussions turned off.");
            }
            else
            {
                var categories = (repository["discussionCategories"]?["nodes"] as JsonArray ?? []).OfType<JsonObject>().ToList();
                var match = categories.FirstOrDefault(c => string.Equals((string?)c["name"], category, StringComparison.OrdinalIgnoreCase));
                _categoryId = (string?)match?["id"];
                if (_categoryId is null)
                    check.Errors.Add($"{repo} has no Discussion category \"{category}\". It has: {string.Join(", ", categories.Select(c => (string?)c["name"]))}.");
            }
        }

        if (draft.Images.Count == 0)
            return check;

        // Images: a public repository the user can push to.
        if (imageRepo is null)
        {
            if (isPrivate || !canPush)
            {
                check.Errors.Add($"The post has images, which need a public repository you can push to. {repo} is {(isPrivate ? "private" : "one you can't push to")}: pass --image-repo owner/name.");
                return check;
            }

            imageRepo = repo;
        }

        record["imageRepo"] = imageRepo;
        _imageRepo = imageRepo;
        var images = string.Equals(imageRepo, repo, StringComparison.OrdinalIgnoreCase) ? target : await api.GetAsync($"repos/{imageRepo}") as JsonObject;
        if (images is null)
        {
            check.Errors.Add($"The image repository {imageRepo} doesn't exist, or your token can't see it.");
            return check;
        }

        if (!((bool?)images["permissions"]?["push"] ?? false))
            check.Errors.Add($"You can't push to the image repository {imageRepo}.");
        if (((bool?)images["private"] ?? false) && !string.Equals(imageRepo, repo, StringComparison.OrdinalIgnoreCase))
            check.Errors.Add($"The image repository {imageRepo} is private, so readers of the post would see broken images. Use a public one.");

        _branch = Text(record, "imageBranch") ?? (string?)images["default_branch"] ?? "main";
        if (await api.GetAsync($"repos/{imageRepo}/branches/{Uri.EscapeDataString(_branch)}") is null)
            check.Errors.Add($"The image repository {imageRepo} has no branch \"{_branch}\".");
        if (check.Errors.Count > 0)
            return check;

        check.HostingPlace = $"{imageRepo}, branch {_branch}, folder {_folder}/";
        var recorded = record["images"] as JsonObject;
        foreach (var image in draft.Images)
        {
            var path = $"{_folder}/{image.ArchivePath}";
            var existing = await api.GetAsync($"repos/{imageRepo}/contents/{GitHubApi.EscapePath(path)}?ref={Uri.EscapeDataString(_branch)}") as JsonObject;
            if ((string?)existing?["sha"] != image.BlobSha)
            {
                check.ToHost.Add(image);
                continue;
            }

            // Already there with the same content: pin to the commit that has it.
            var commit = (string?)recorded?[image.ArchivePath]?["sha"] == image.BlobSha ? (string?)recorded?[image.ArchivePath]?["commit"] : null;
            if (commit is null)
            {
                var history = await api.GetAsync($"repos/{imageRepo}/commits?path={Uri.EscapeDataString(path)}&sha={Uri.EscapeDataString(_branch)}&per_page=1") as JsonArray;
                commit = (string?)history?.FirstOrDefault()?["sha"];
            }

            if (commit is null)
            {
                check.ToHost.Add(image);
                continue;
            }

            _reusedCommits[image.ArchivePath] = commit;
            check.Hosted[image.ArchivePath] = RawUrl(imageRepo!, commit, path);
        }

        return check;
    }

    public async Task<IReadOnlyDictionary<string, string>> HostImagesAsync(JsonObject record, PostDraft draft, DestinationCheck check)
    {
        var addresses = new Dictionary<string, string>(check.Hosted, StringComparer.Ordinal);
        var commits = new Dictionary<string, string>(_reusedCommits, StringComparer.Ordinal);

        if (check.ToHost.Count > 0)
        {
            var gitApi = api ?? throw new PostException("Uploading images needs a GitHub token.");
            var repo = _imageRepo ?? throw new InvalidOperationException("CheckAsync must run first.");
            var branch = Uri.EscapeDataString(_branch!);

            var head = (string?)(await gitApi.GetAsync($"repos/{repo}/git/ref/heads/{branch}"))?["object"]?["sha"]
                ?? throw new PostException($"Couldn't read the branch {_branch} of {repo}.");
            var baseTree = (string?)(await gitApi.GetAsync($"repos/{repo}/git/commits/{head}"))?["tree"]?["sha"]
                ?? throw new PostException($"Couldn't read commit {head} of {repo}.");

            var tree = new JsonArray();
            foreach (var image in check.ToHost)
            {
                var blob = await gitApi.SendAsync(HttpMethod.Post, $"repos/{repo}/git/blobs",
                    new JsonObject { ["content"] = Convert.ToBase64String(image.Bytes), ["encoding"] = "base64" });
                tree.Add((JsonNode)new JsonObject
                {
                    ["path"] = $"{_folder}/{image.ArchivePath}",
                    ["mode"] = "100644",
                    ["type"] = "blob",
                    ["sha"] = (string?)blob?["sha"] ?? image.BlobSha,
                });
            }

            var newTree = (string?)(await gitApi.SendAsync(HttpMethod.Post, $"repos/{repo}/git/trees",
                new JsonObject { ["base_tree"] = baseTree, ["tree"] = tree }))?["sha"];
            var commit = (string?)(await gitApi.SendAsync(HttpMethod.Post, $"repos/{repo}/git/commits", new JsonObject
            {
                ["message"] = $"Images for {Path.GetFileName(draft.ArchivePath)} (mdz post)",
                ["tree"] = newTree,
                ["parents"] = new JsonArray((JsonNode)head),
            }))?["sha"] ?? throw new PostException($"GitHub didn't return the image commit for {repo}.");
            await gitApi.SendAsync(HttpMethod.Patch, $"repos/{repo}/git/refs/heads/{branch}", new JsonObject { ["sha"] = commit });

            foreach (var image in check.ToHost)
            {
                commits[image.ArchivePath] = commit;
                addresses[image.ArchivePath] = RawUrl(repo, commit, $"{_folder}/{image.ArchivePath}");
            }
        }

        var list = new JsonObject();
        foreach (var image in draft.Images)
        {
            if (commits.TryGetValue(image.ArchivePath, out var commit))
                list[image.ArchivePath] = new JsonObject { ["sha"] = image.BlobSha, ["commit"] = commit };
        }

        if (list.Count > 0)
        {
            record["images"] = list;
            if (_branch is not null && Text(record, "imageBranch") is null)
                record["imageBranch"] = _branch;
        }

        return addresses;
    }

    public async Task<PublishResult> PublishAsync(JsonObject record, string title, string body, bool update)
    {
        var gitApi = api ?? throw new PostException("Posting needs a GitHub token.");
        var repo = Text(record, "repo")!;
        var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        JsonNode? posted;

        if (Text(record, "kind") == "issue")
        {
            if (update)
            {
                var number = (int?)record["number"] ?? throw new PostException("The draft's record has no issue number to update.");
                posted = await gitApi.SendAsync(HttpMethod.Patch, $"repos/{repo}/issues/{number}", new JsonObject { ["title"] = title, ["body"] = body });
            }
            else
            {
                var request = new JsonObject { ["title"] = title, ["body"] = body };
                var labels = Labels(record);
                if (labels.Count > 0)
                    request["labels"] = new JsonArray(labels.Select(l => (JsonNode)l).ToArray());
                posted = await gitApi.SendAsync(HttpMethod.Post, $"repos/{repo}/issues", request);
            }

            record["url"] = (string?)posted?["html_url"];
            record["number"] = (int?)posted?["number"];
            record["nodeId"] = (string?)posted?["node_id"];
        }
        else
        {
            if (update)
            {
                var id = Text(record, "nodeId") ?? throw new PostException("The draft's record has no Discussion id to update.");
                var data = await gitApi.GraphQLAsync(
                    "mutation($id:ID!,$title:String!,$body:String!){updateDiscussion(input:{discussionId:$id,title:$title,body:$body}){discussion{id number url title body}}}",
                    new JsonObject { ["id"] = id, ["title"] = title, ["body"] = body });
                posted = data["updateDiscussion"]?["discussion"];
            }
            else
            {
                var data = await gitApi.GraphQLAsync(
                    "mutation($repo:ID!,$category:ID!,$title:String!,$body:String!){createDiscussion(input:{repositoryId:$repo,categoryId:$category,title:$title,body:$body}){discussion{id number url title body}}}",
                    new JsonObject { ["repo"] = _repoId, ["category"] = _categoryId, ["title"] = title, ["body"] = body });
                posted = data["createDiscussion"]?["discussion"];
            }

            record["url"] = (string?)posted?["url"];
            record["number"] = (int?)posted?["number"];
            record["nodeId"] = (string?)posted?["id"];
        }

        if (update)
            record["updated"] = now;
        else
            record["posted"] = now;

        var url = (string?)record["url"] ?? throw new PostException("GitHub didn't return the post's address.");
        var matches = (string?)posted?["title"] == title && Normalise((string?)posted?["body"]) == Normalise(body);
        return new PublishResult(url, matches);
    }

    public static string RawUrl(string repo, string commit, string path) =>
        $"{RawHost}/{repo}/{commit}/{GitHubApi.EscapePath(path)}";

    private static string? Normalise(string? text) => text?.Replace("\r\n", "\n");

    private static string? Text(JsonObject record, string field) =>
        record[field] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    private static List<string> Labels(JsonObject record) =>
        (record["labels"] as JsonArray ?? []).Select(l => (string?)l).OfType<string>().Where(l => l.Length > 0).ToList();

    private static (string Owner, string Name) Split(string repo)
    {
        var slash = repo.IndexOf('/');
        return (repo[..slash], repo[(slash + 1)..]);
    }

    /// <summary>A folder-safe name from the draft's file name: letters, digits and hyphens.</summary>
    public static string Slug(string name)
    {
        var slug = SlugJunk().Replace(name.ToLowerInvariant(), "-").Trim('-');
        return slug.Length == 0 ? "post" : slug;
    }

    private static string Shorten(string text) => text.Length <= 80 ? text : text[..77] + "...";

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
    private static partial Regex RepoName();

    [GeneratedRegex(@"<img\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ImgTags();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex SlugJunk();
}
