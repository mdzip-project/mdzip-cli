using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MDZip.Core;

namespace MDZip.Post;

/// <summary>An image the post shows: an archive entry, its bytes, and its git blob SHA (to tell whether it's already hosted).</summary>
public sealed record PostImage(string ArchivePath, byte[] Bytes, string BlobSha);

/// <summary>Where an image's target is written in the body, so it can be swapped for the image's hosted address.</summary>
public sealed record PostImageUse(int Start, int Length, string ArchivePath);

/// <summary>
/// A draft read from an <c>.mdz</c> and checked: the entry document without its skip blocks, split
/// into title and body, the images it uses and where, and what's wrong with it. Nothing here talks
/// to a destination; that's <see cref="IPostDestination"/>'s job.
/// </summary>
public sealed partial class PostDraft
{
    public const string SkipStart = "<!-- post:skip -->";
    public const string SkipEnd = "<!-- /post:skip -->";

    /// <summary>Images over this size get a warning: they make a post slow to load.</summary>
    public const long LargeImageBytes = 5 * 1024 * 1024;

    public string ArchivePath { get; private init; } = "";
    public string EntryPoint { get; private init; } = "";
    public string Title { get; private set; } = "";

    /// <summary>The body as written, image targets unchanged; <see cref="Render"/> swaps them.</summary>
    public string Body { get; private set; } = "";

    public List<PostImage> Images { get; } = [];
    public List<PostImageUse> Uses { get; } = [];
    public List<string> Errors { get; } = [];
    public List<string> Warnings { get; } = [];

    /// <summary>
    /// The body with each image target replaced by <paramref name="address"/>'s answer for its archive
    /// path. Only the target changes: alt text, titles, HTML attributes and wrappers stay as written.
    /// </summary>
    public string Render(Func<string, string> address)
    {
        var body = new StringBuilder(Body);
        foreach (var use in Uses.OrderByDescending(u => u.Start))
            body.Remove(use.Start, use.Length).Insert(use.Start, address(use.ArchivePath));
        return body.ToString();
    }

    /// <summary>Reads and checks the draft. Problems are collected in <see cref="Errors"/> and <see cref="Warnings"/>, never thrown.</summary>
    public static PostDraft Read(string archivePath, bool allowSuspectText = false)
    {
        using var archive = MdzArchive.Open(archivePath);

        string entryPoint;
        try
        {
            entryPoint = archive.ResolveEntryPointStrict();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException)
        {
            var failed = new PostDraft { ArchivePath = archivePath };
            failed.Errors.Add($"The draft has no entry document to post: {ex.Message}");
            return failed;
        }

        var draft = new PostDraft { ArchivePath = archivePath, EntryPoint = entryPoint };

        string text;
        try
        {
            text = archive.ReadText(entryPoint);
        }
        catch (InvalidDataException)
        {
            draft.Errors.Add($"'{entryPoint}' is not valid UTF-8.");
            return draft;
        }

        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var kept = draft.StripSkipBlocks(text);
        if (!draft.SplitTitle(kept))
            return draft;

        draft.CheckText(allowSuspectText);
        draft.FindImages(archive);
        return draft;
    }

    // ---------------------------------------------------------------- skip blocks

    /// <summary>
    /// Removes each <c>&lt;!-- post:skip --&gt;</c> … <c>&lt;!-- /post:skip --&gt;</c> block, markers
    /// included, and the blank line after it. Markers inside fenced code are text.
    /// </summary>
    private string StripSkipBlocks(string text)
    {
        var lines = text.Split('\n');
        var kept = new List<string>(lines.Length);
        string? fence = null;
        var skipping = false;
        var skipLine = 0;
        var dropBlank = false;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (fence is not null)
            {
                if (ClosesFence(trimmed, fence))
                    fence = null;
                if (!skipping)
                    kept.Add(line);
                continue;
            }

            if (OpensFence(trimmed) is { } opened)
            {
                fence = opened;
                dropBlank = false;
                if (!skipping)
                    kept.Add(line);
                continue;
            }

            if (trimmed == SkipStart)
            {
                if (skipping)
                    Errors.Add($"Line {i + 1}: a post:skip block starts inside another one (opened on line {skipLine}).");
                skipping = true;
                skipLine = i + 1;
                continue;
            }

            if (trimmed == SkipEnd)
            {
                if (!skipping)
                    Errors.Add($"Line {i + 1}: {SkipEnd} has no {SkipStart} before it.");
                skipping = false;
                dropBlank = true;
                continue;
            }

            if (skipping)
                continue;

            if (dropBlank)
            {
                dropBlank = false;
                if (trimmed.Length == 0)
                    continue;
            }

            kept.Add(line);
        }

        if (skipping)
            Errors.Add($"Line {skipLine}: {SkipStart} is never closed with {SkipEnd}.");

        return string.Join('\n', kept);
    }

    private static string? OpensFence(string trimmed)
    {
        var match = FenceOpen().Match(trimmed);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>A closing fence: only the opening fence's character, at least as many of it.</summary>
    private static bool ClosesFence(string trimmed, string fence) =>
        trimmed.Length >= fence.Length && trimmed.All(c => c == fence[0]);

    // ---------------------------------------------------------------- title and body

    /// <summary>
    /// The first ATX <c>#</c> heading is the title; the body is everything after it, leading blank
    /// lines trimmed. Only blank lines and HTML comments may come before the heading.
    /// </summary>
    private bool SplitTitle(string text)
    {
        var lines = text.Split('\n');
        var inComment = false;
        var heading = -1;

        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (inComment)
            {
                if (trimmed.Contains("-->", StringComparison.Ordinal))
                    inComment = false;
                continue;
            }

            if (trimmed.Length == 0)
                continue;

            if (trimmed.StartsWith("<!--", StringComparison.Ordinal))
            {
                if (!trimmed.EndsWith("-->", StringComparison.Ordinal) || trimmed.Length < 7)
                    inComment = true;
                continue;
            }

            if (H1().Match(lines[i]) is { Success: true } match)
            {
                heading = i;
                Title = ClosingHashes().Replace(match.Groups[1].Value.Trim(), "").Trim();
                break;
            }

            Errors.Add($"The post must start with a # heading, which becomes its title. Line {i + 1} comes before it: \"{Shorten(trimmed)}\"");
            return false;
        }

        if (heading < 0)
        {
            Errors.Add("The post has no # heading to use as its title.");
            return false;
        }

        if (Title.Length == 0)
        {
            Errors.Add($"The # heading on line {heading + 1} is empty; it becomes the post's title.");
            return false;
        }

        var start = heading + 1;
        while (start < lines.Length && lines[start].Trim().Length == 0)
            start++;
        Body = string.Join('\n', lines[start..]).TrimEnd();
        return true;
    }

    // ---------------------------------------------------------------- text checks

    private void CheckText(bool allowSuspectText)
    {
        if (Title.Contains('\uFFFD') || Body.Contains('\uFFFD'))
            Errors.Add("The post contains U+FFFD (\uFFFD), which usually means text was damaged on its way into the draft.");

        var suspect = Mojibake().Match(Title + "\n" + Body);
        if (suspect.Success)
        {
            var message = $"The post contains \"{suspect.Value}\", which looks like text that went through the wrong encoding (UTF-8 read as Windows-1252).";
            if (allowSuspectText)
                Warnings.Add(message);
            else
                Errors.Add(message + " Fix the text, or post anyway with --allow-suspect-text.");
        }

        foreach (var paragraph in HardWrappedParagraphs(Body).Take(5))
            Warnings.Add($"The paragraph starting \"{Shorten(paragraph)}\" is written across several lines. GitHub and many other sites keep single line breaks, so it will look ragged; write each paragraph on one line.");
    }

    /// <summary>
    /// Paragraphs of prose written across lines: a prose line followed by another, outside fenced
    /// code, lists, tables, block quotes, headings and HTML. A line ending in a hard break
    /// (two spaces or a backslash) is deliberate.
    /// </summary>
    private static IEnumerable<string> HardWrappedParagraphs(string body)
    {
        var lines = body.Split('\n');
        string? fence = null;
        string? reported = null;

        for (var i = 0; i < lines.Length - 1; i++)
        {
            var trimmed = lines[i].Trim();
            if (fence is not null)
            {
                if (ClosesFence(trimmed, fence))
                    fence = null;
                continue;
            }

            if (OpensFence(trimmed) is { } opened)
            {
                fence = opened;
                continue;
            }

            if (!IsProse(lines[i]) || !IsProse(lines[i + 1]))
            {
                reported = null;
                continue;
            }

            if (lines[i].EndsWith("  ", StringComparison.Ordinal) || lines[i].EndsWith('\\'))
                continue;

            // One report per paragraph, naming its first line.
            if (reported is null)
            {
                var first = i;
                while (first > 0 && IsProse(lines[first - 1]))
                    first--;
                reported = lines[first].Trim();
                yield return reported;
            }
        }
    }

    private static bool IsProse(string line)
    {
        if (line.Trim().Length == 0 || line.StartsWith("    ", StringComparison.Ordinal) || line.StartsWith('\t'))
            return false;
        var trimmed = line.TrimStart();
        return !NotProse().IsMatch(trimmed);
    }

    // ---------------------------------------------------------------- images

    /// <summary>
    /// Finds the body's images and links with <see cref="MdzArchive.FindReferences"/> and resolves
    /// each against the entry document. Images in the archive are hosted; web addresses stay as
    /// they are; a missing image, or a link to another file in the archive, is an error.
    /// </summary>
    private void FindImages(MdzArchive archive)
    {
        var images = new Dictionary<string, PostImage>(StringComparer.Ordinal);

        foreach (var reference in MdzArchive.FindReferences(Body))
        {
            var target = reference.Target;
            if (target.Length == 0)
                continue;

            var resolved = archive.ResolveLink(EntryPoint, target, use: reference.IsImage ? "embed" : "navigate");
            if (resolved.Kind == "url")
                continue;

            if (resolved.Kind == "internal" && resolved.Entry is { } entry)
            {
                if (!reference.IsImage)
                {
                    // A link to a heading in the post itself is fine; any other file wouldn't be there once posted.
                    if (entry != EntryPoint)
                        Errors.Add($"The post links to \"{target}\", another file in the draft. It would be a dead link once posted: link to a web address instead, or show it as an image.");
                    continue;
                }

                if (!images.TryGetValue(entry, out var image))
                {
                    var bytes = archive.ReadBytes(entry);
                    image = new PostImage(entry, bytes, GitBlobSha(bytes));
                    images.Add(entry, image);
                    Images.Add(image);
                    if (bytes.LongLength > LargeImageBytes)
                        Warnings.Add($"'{entry}' is {bytes.LongLength / (1024.0 * 1024):0.0} MB, which makes the post slow to load.");
                }

                Uses.Add(new PostImageUse(reference.TargetStart, reference.TargetLength, entry));
                continue;
            }

            Errors.Add(reference.IsImage
                ? $"The post shows the image \"{target}\", which isn't in the draft."
                : $"The post links to \"{target}\", which isn't in the draft and isn't a web address. It would be a dead link once posted.");
        }
    }

    /// <summary>The SHA-1 git gives a file's content (<c>git hash-object</c>).</summary>
    public static string GitBlobSha(byte[] bytes)
    {
        var header = Encoding.ASCII.GetBytes($"blob {bytes.Length}\0");
        var all = new byte[header.Length + bytes.Length];
        header.CopyTo(all, 0);
        bytes.CopyTo(all, header.Length);
        return Convert.ToHexStringLower(SHA1.HashData(all));
    }

    private static string Shorten(string text) => text.Length <= 60 ? text : text[..57] + "...";

    [GeneratedRegex(@"^(`{3,}|~{3,})")]
    private static partial Regex FenceOpen();

    [GeneratedRegex(@"^ {0,3}#(?:[ \t]+(.*))?$")]
    private static partial Regex H1();

    [GeneratedRegex(@"(?:^|[ \t]+)#+$")]
    private static partial Regex ClosingHashes();

    // The shapes Windows-1252 makes of UTF-8 punctuation and accents: â€ (’ “ ” … – —), â† (→ ←),
    // Ã + a continuation byte (é ü ñ ...), Â + a space, NBSP or continuation byte (NBSP © ° ...).
    [GeneratedRegex("â€|â†|Ã[\u0080-\u00BF]|Â[ \u00A0\u0080-\u00BF]")]
    private static partial Regex Mojibake();

    // Lines that aren't paragraph prose: headings, lists, quotes, tables, HTML, rules, definitions.
    [GeneratedRegex(@"^(?:#|>|\||<|[-*+][ \t]|\d+[.)][ \t]|[-*_]{3,}\s*$|=+\s*$|\[[^\]]+\]:)")]
    private static partial Regex NotProse();
}
