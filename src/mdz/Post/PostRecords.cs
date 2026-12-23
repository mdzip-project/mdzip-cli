using System.Text.Json;
using System.Text.Json.Nodes;
using MDZip.Core;

namespace MDZip.Post;

/// <summary>
/// The <c>post</c> list in a draft's manifest.json: one record per destination, each naming it in
/// <c>to</c>. Extra manifest fields are allowed and kept by producers (spec §6.3), so the draft
/// remembers where it was posted. Every other field and record is left as it was.
/// </summary>
public static class PostRecords
{
    public const string Field = "post";

    /// <summary>The draft's records. An older single <c>post</c> object counts as one GitHub record.</summary>
    public static List<JsonObject> Read(string archivePath)
    {
        var manifest = MdzArchive.ReadManifest(archivePath);
        if (manifest?.AdditionalFields is null || !manifest.AdditionalFields.TryGetValue(Field, out var element))
            return [];

        switch (JsonNode.Parse(element.GetRawText()))
        {
            case JsonArray list:
                return list.Select((item, i) => item as JsonObject
                    ?? throw new PostException($"manifest.json's \"post\" list has an entry ({i + 1}) that isn't an object.")).ToList();
            case JsonObject single:
                single["to"] ??= "github";
                return [single];
            case null:
                return [];
            default:
                throw new PostException("manifest.json's \"post\" field isn't a list of records.");
        }
    }

    /// <summary>The record for <paramref name="destination"/>, or null.</summary>
    public static JsonObject? Find(IEnumerable<JsonObject> records, string destination) =>
        records.FirstOrDefault(r => string.Equals((string?)r["to"], destination, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Replaces the record for <paramref name="record"/>'s destination (or adds it) and writes the
    /// manifest back in one atomic rewrite. Every other manifest field and every other record is kept.
    /// </summary>
    public static void Save(string archivePath, JsonObject record)
    {
        var destination = (string?)record["to"] ?? throw new ArgumentException("A post record needs \"to\".", nameof(record));
        var records = Read(archivePath);
        var index = records.FindIndex(r => string.Equals((string?)r["to"], destination, StringComparison.OrdinalIgnoreCase));
        var copy = (JsonObject)record.DeepClone();
        if (index >= 0)
            records[index] = copy;
        else
            records.Add(copy);

        var manifest = MdzArchive.ReadManifest(archivePath)
            ?? throw new PostException("The draft has no manifest.json to record the post in.");
        manifest.AdditionalFields ??= [];
        var list = new JsonArray(records.Select(r => (JsonNode)r.DeepClone()).ToArray());
        using var document = JsonDocument.Parse(list.ToJsonString());
        manifest.AdditionalFields[Field] = document.RootElement.Clone();
        MdzArchive.UpdateFiles(archivePath, [], manifest: manifest);
    }

    /// <summary>True when the record says the draft has already been posted there.</summary>
    public static bool IsPosted(JsonObject? record) =>
        record is not null && (record["url"] is not null || record["number"] is not null || record["nodeId"] is not null);
}

/// <summary>A problem that stops <c>mdz post</c>, with a message for the user.</summary>
public sealed class PostException(string message) : Exception(message);
