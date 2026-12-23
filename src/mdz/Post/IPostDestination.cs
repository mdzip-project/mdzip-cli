using System.Text.Json.Nodes;

namespace MDZip.Post;

/// <summary>
/// A place <c>mdz post</c> publishes to. Everything else — reading the draft, the text checks,
/// swapping image targets, the dry run and the manifest record — is the same for every destination,
/// so a destination does only these steps. GitHub is built in; other destinations may later be
/// separate <c>mdz-post-&lt;name&gt;</c> programs speaking the same steps over JSON.
/// </summary>
public interface IPostDestination
{
    /// <summary>The command word and the record's <c>to</c>, such as <c>github</c>.</summary>
    string Name { get; }

    /// <summary>
    /// Read-only checks against the destination for <paramref name="record"/> (the target, with any
    /// earlier post): that it exists and can be written, and which of the draft's images are already
    /// hosted. Writes nothing. Also what <c>--dry-run</c> runs.
    /// </summary>
    Task<DestinationCheck> CheckAsync(JsonObject record, PostDraft draft);

    /// <summary>
    /// Hosts the images <paramref name="check"/> found missing and returns each image's address by
    /// archive path, reused images included. Updates <paramref name="record"/>'s image list.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> HostImagesAsync(JsonObject record, PostDraft draft, DestinationCheck check);

    /// <summary>
    /// Publishes <paramref name="title"/> and <paramref name="body"/>: a new post, or an edit of the
    /// one <paramref name="record"/> names when <paramref name="update"/> is set. Reads the post back
    /// and records where it is in <paramref name="record"/>.
    /// </summary>
    Task<PublishResult> PublishAsync(JsonObject record, string title, string body, bool update);
}

/// <summary>What <see cref="IPostDestination.CheckAsync"/> found.</summary>
public sealed class DestinationCheck
{
    public List<string> Errors { get; } = [];
    public List<string> Warnings { get; } = [];

    /// <summary>Notes for the dry run, such as checks skipped without a token.</summary>
    public List<string> Notes { get; } = [];

    /// <summary>Images already hosted, by archive path: their pinned address.</summary>
    public Dictionary<string, string> Hosted { get; } = new(StringComparer.Ordinal);

    /// <summary>Images that need hosting, by archive path.</summary>
    public List<PostImage> ToHost { get; } = [];

    /// <summary>Where new images will go, for the dry run's plan.</summary>
    public string? HostingPlace { get; set; }
}

/// <summary>A published post.</summary>
/// <param name="Url">Its address.</param>
/// <param name="Matches">Whether the title and body read back are exactly what was sent.</param>
public sealed record PublishResult(string Url, bool Matches);
