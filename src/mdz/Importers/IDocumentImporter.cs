namespace MDZip.Importers;

/// <summary>
/// Reads one other document format so <c>mdz import</c> can write it as an .mdz archive. An importer
/// only says what goes in the archive; the command writes it, so every format gets the same checks.
/// </summary>
public interface IDocumentImporter
{
    /// <summary>The format's name, as shown to the user.</summary>
    string FormatName { get; }

    /// <summary>True when <paramref name="source"/> looks like this importer's format.</summary>
    bool CanImport(ImportSource source);

    /// <summary>Reads the source. Throws <see cref="ImportException"/> when it can't be imported.</summary>
    ImportedDocument Import(ImportSource source);
}

/// <summary>A problem to show the user as it is.</summary>
public sealed class ImportException(string message) : Exception(message);

/// <summary>What an importer found.</summary>
/// <param name="Title">The document's title.</param>
/// <param name="EntryPoint">Archive path of the main document; one of <paramref name="Files"/>.</param>
/// <param name="Files">Every file for the archive, at a valid and unique archive path.</param>
/// <param name="Notes">What was changed or left out, one sentence each.</param>
public sealed record ImportedDocument(
    string Title,
    string EntryPoint,
    IReadOnlyList<ImportedFile> Files,
    IReadOnlyList<string> Notes);

/// <summary>One file for the archive. Its content is read when the archive is written.</summary>
public sealed record ImportedFile(string ArchivePath, Func<byte[]> Read);
