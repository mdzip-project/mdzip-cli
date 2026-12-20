using System.CommandLine;
using System.CommandLine.Invocation;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MDZip.Core;
using MDZip.Core.Models;
using MDZip.Importers;

namespace MDZip.Commands;

/// <summary>
/// Implements the 'mdz import' subcommand.
/// Creates a .mdz archive from a document in another format.
/// </summary>
public static class ImportCommand
{
    private static readonly IReadOnlyList<IDocumentImporter> Importers = [new TextBundleImporter(), new WflixuMdzImporter()];

    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static Command Build()
    {
        var sourceArg = new Argument<string>(
            name: "source",
            description: "The document to import: a .textbundle folder, a .textpack file, or an .mdz made by the separate wflixu/mdz project.");

        var outputArg = new Argument<FileInfo?>(
            name: "output",
            description: "Path to the output .mdz file. Defaults to the source's name, in the current folder.")
        {
            Arity = ArgumentArity.ZeroOrOne,
        };

        var outputOption = new Option<FileInfo?>(
            aliases: ["--output", "-o"],
            description: "Output archive path. Can be provided positionally as <output>. If no extension is supplied, .mdz is added automatically.");

        var forceOption = new Option<bool>(
            aliases: ["--force", "-f"],
            description: "Overwrite the output archive if it already exists.");

        var titleOption = new Option<string?>(
            aliases: ["--title", "-t"],
            description: "Document title for manifest.title. Defaults to the source's title or name.");

        var cmd = new Command(
            "import",
            "Create an .mdz archive from a TextBundle, a TextPack or a wflixu/mdz file.\n\nExample:\n  mdz import \"Trip Notes.textpack\"")
        {
            sourceArg,
            outputArg,
            outputOption,
            forceOption,
            titleOption,
        };

        cmd.SetHandler((InvocationContext ctx) =>
        {
            var parse = ctx.ParseResult;
            ctx.ExitCode = Handle(
                parse.GetValueForArgument(sourceArg),
                parse.GetValueForOption(outputOption) ?? parse.GetValueForArgument(outputArg),
                parse.GetValueForOption(forceOption),
                parse.GetValueForOption(titleOption));
        });

        return cmd;
    }

    private static int Handle(string sourcePath, FileInfo? output, bool force, string? title)
    {
        try
        {
            var source = ImportSource.Open(sourcePath);
            var importer = Importers.FirstOrDefault(i => i.CanImport(source))
                ?? throw new ImportException(
                    $"'{source.Name}' isn't a format mdz can import ({string.Join(", ", Importers.Select(i => i.FormatName))}).");
            var document = importer.Import(source);

            var outputPath = output?.FullName ?? Path.GetFullPath(document.Name + ".mdz");
            if (!Path.HasExtension(outputPath))
                outputPath += ".mdz";
            if (Directory.Exists(outputPath))
                throw new ImportException($"Output path '{outputPath}' is an existing directory.");
            if (string.Equals(outputPath, Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase))
                throw new ImportException("The output would replace the file being imported. Give it another name with --output.");
            if (File.Exists(outputPath) && !force)
                throw new ImportException($"Output file '{outputPath}' already exists. Use --force to overwrite.");

            var metadata = document.Metadata;
            metadata.Title = string.IsNullOrWhiteSpace(title) ? metadata.Title : title;
            metadata.EntryPoint = document.EntryPoint;
            metadata.Mode = "document";
            var manifest = MdzArchive.CreateManifest(metadata);
            manifest.Created = document.Created ?? manifest.Created;
            manifest.Producer = CreateCommand.BuildProducerMetadata();

            Write(outputPath, document, manifest);

            foreach (var note in document.Notes)
                Console.WriteLine($"Note: {note}");
            foreach (var missing in MdzArchive.FindOrphanedAssets(outputPath).UnresolvedReferences
                         .Where(r => r.Reason is "not-found" or "invalid-path").Select(r => r.Reference).Distinct())
                Console.Error.WriteLine($"Warning: the document uses '{missing}', which isn't in '{source.Name}'.");
            foreach (var warning in MdzArchive.Validate(outputPath).Warnings)
                Console.Error.WriteLine($"Warning: {warning}");
            Console.WriteLine($"Imported {document.Files.Count} file(s) from {importer.FormatName} '{source.Name}'.");
            Console.WriteLine($"Created '{outputPath}'");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    /// <summary>Writes beside <paramref name="outputPath"/> and then replaces it, so a failure leaves no partial archive.</summary>
    private static void Write(string outputPath, ImportedDocument document, Manifest manifest)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var temp = $"{outputPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                foreach (var file in document.Files)
                    WriteEntry(zip, file.ArchivePath, MdzSpec.IsMarkdownPath(file.ArchivePath) ? NormaliseText(file.Read()) : file.Read());
                WriteEntry(zip, "manifest.json", NormaliseText(JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJson)));
            }

            var check = MdzArchive.Validate(temp);
            if (!check.IsValid)
                throw new ImportException($"The imported archive isn't valid: {string.Join("; ", check.Errors)}");
            File.Move(temp, outputPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static void WriteEntry(ZipArchive zip, string path, byte[] content)
    {
        using var stream = zip.CreateEntry(MdzSpec.Nfc(path), CompressionLevel.Optimal).Open();
        stream.Write(content);
    }

    /// <summary>UTF-8 without a BOM and with LF line endings, as a producer writes text (§12.2).</summary>
    private static byte[] NormaliseText(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Encoding.UTF8.GetBytes(reader.ReadToEnd().Replace("\r\n", "\n").Replace('\r', '\n'));
    }
}
