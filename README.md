# mdz command-line interface (CLI)

A cross-platform command-line interface for creating, extracting, validating, and inspecting `.mdz` files.

The `.mdz` format is a portable, self-contained document format that packages one or more Markdown content files together with their associated assets into a single ZIP archive. See the [MDZ specification](https://github.com/mdzip-project/mdzip-spec/blob/main/SPEC.md) for full details.

---

## Installation

Although the CLI is built with C#, binaries are distributed as prebuilt release assets. `.NET` is not required for normal CLI use.

### One-line install

**Windows** (WinGet):

```powershell
winget install MDZip.Cli
```

**Windows** (PowerShell, will put `mdz.cmd` in `%LOCALAPPDATA%\Microsoft\WindowsApps`):

```powershell
irm "https://raw.githubusercontent.com/mdzip-project/mdzip-cli/refs/heads/main/scripts/install.ps1?nocache=$(Get-Date -UFormat %s)" | iex
```

If you need to pin a specific release version during install:

```powershell
$env:MDZ_VERSION='vX.Y.Z'
irm "https://raw.githubusercontent.com/mdzip-project/mdzip-cli/refs/heads/main/scripts/install.ps1?nocache=$(Get-Date -UFormat %s)" | iex
```

**Linux/macOS system-wide install** (recommended if you can use sudo):

```bash
curl -fsSL https://raw.githubusercontent.com/mdzip-project/mdzip-cli/refs/heads/main/scripts/install.sh | sudo sh
```

**Linux/macOS** (no sudo required, but you might need to fix PATH):

```bash
curl -fsSL https://raw.githubusercontent.com/mdzip-project/mdzip-cli/refs/heads/main/scripts/install.sh | sh
```

If `mdz` is not found after non-sudo install, add `~/.local/bin` to your PATH:

```bash
# current shell
export PATH="$HOME/.local/bin:$PATH"

# persist for bash
echo 'export PATH="$HOME/.local/bin:$PATH"' >> ~/.bashrc && source ~/.bashrc

# persist for zsh
echo 'export PATH="$HOME/.local/bin:$PATH"' >> ~/.zshrc && source ~/.zshrc
```

After install, run:

```bash
mdz --help
```

---

## Usage

```text
mdz <command> [options]
mdz create <source> <output> [options]
mdz import <source> [output] [options]
mdz post github issue|discussion <draft> [options]
mdz add <archive> <entry-path> <file>
mdz remove <archive> <entry-path>
mdz extract <archive> [options]
mdz validate <archive>
mdz ls <archive> [options]
mdz inspect <archive>
```

Note: `<archive>` is the `.mdz` file path; `.mdz` extension is optional.

### Root options

| Option | Description |
|--------|-------------|
| `-v`, `--version` | Show version information |
| `-?`, `-h`, `--help` | Show help and usage information |

### Commands

| Command | Description |
|---------|-------------|
| `create` | Create an `.mdz` archive from a source directory |
| `import` | Create an `.mdz` archive from a TextBundle, a TextPack or a [wflixu/mdz](https://github.com/wflixu/mdz) file |
| `add` | Add or replace a file entry in an existing `.mdz` archive |
| `remove` | Remove a file entry from an existing `.mdz` archive |
| `extract` | Extract the contents of an `.mdz` archive |
| `validate` | Validate an `.mdz` archive against the specification |
| `ls` | List the contents of an `.mdz` archive |
| `inspect` | Inspect metadata and manifest information of an `.mdz` archive |
| `textconv` | Print an archive as plain text, so `git diff` shows what changed inside it |
| `merge` | Merge two versions of an archive, for `git merge` |
| `post` | Publish an `.mdz` draft as a GitHub issue or Discussion, with its images uploaded and linked in place |

---

### `mdz create <source> <output> [options]`

Creates an `.mdz` archive from all files in a source directory.
If no unambiguous entry point is found and you are in an interactive terminal, `mdz` prompts to generate a default `index.md`.

```bash
mdz create ./my-doc-folder my-doc.mdz --title "My Document" --author "Jane Smith" --entry-point index.md
mdz create --source ./my-doc-folder --output my-doc.mdz --force
mdz create ./my-doc-folder my-doc.mdz --create-index
mdz create ./my-doc-folder my-doc.mdz --map-files --entry-point index.md
mdz create ./my-doc-folder my-doc.mdz --mode project --entry-point index.md
mdz create ./my-doc-folder my-doc.mdz --filter "**/*.md" --filter "**/*.png" --filter "**/*.jpg" --filter "**/*.jpeg" --filter "**/*.webp" --filter "**/*.svg"
```

| Option | Description |
|--------|-------------|
| `--source, -s` | Required source directory (can also be provided positionally as `<source>`) |
| `--output, -o` | Required output archive path (can also be provided positionally as `<output>`). If no extension is supplied, `.mdz` is added automatically |
| `--filter, -fi` | Glob filter (archive-relative, repeatable). If omitted, defaults to markdown and common image files |
| `--force, -f` | Overwrite output file if it already exists |
| `--create-index, -ci` | Auto-generate `index.md` when no unambiguous entry point can be resolved |
| `--map-files, -mf` | `*` Write/update `manifest.json files[]` mapping (`path`, `originalPath`, `title`). Invalid source paths are sanitized when needed |
| `--title, -t` | `*` Sets `manifest.title` |
| `--entry-point, -e` | `*` Sets `manifest.entryPoint`. Must name a `.md` or `.markdown` file in the archive, with exact case |
| `--language, -l` | `*` Sets `manifest.language` (BCP 47, for example `en`, `fr-CA`). Defaults to `en` when another `*` option is passed |
| `--author, -a` | `*` Sets `manifest.author.name` |
| `--description, -d` | `*` Sets `manifest.description` |
| `--mode` | `*` Sets `manifest.mode` to `document` or `project` |
| `--doc-version` | `*` Sets `manifest.version` (for example `1.0.0`) |

Notes:
- Every archive `mdz create` writes has a `manifest.json` with `spec.version`, `title`, `entryPoint` and `mode` (spec 1.2.2 §14.1). Without `*` options, the title is the source folder name and the entry point is discovered.
- `*` = Manifest metadata option. If none is passed and `--filter` packages a `manifest.json` from the source, that manifest is used as-is (unknown fields kept) and only missing required fields are added. Otherwise the source `manifest.json` is replaced by the generated one.
- Entry point discovery follows spec §5.5: `index.md`, else the one root Markdown file. Root `README`, `AGENTS`, `LICENSE`, `CHANGELOG` and `CONTRIBUTING` files are set aside when another root Markdown file exists.
- `manifest.mode` defaults to `document` when omitted; use `--mode project` for multi-document project archives.
- `manifest.producer` is optional in the spec; this CLI writes it by default.
- If manifest-writing options are used without `--title`, title defaults to the source folder name.
- If invalid archive path characters are found and `--map-files` is not passed, interactive mode prompts to enable file mapping.

Example manifest generated by `mdz create`:

```json
{
  "spec": {
    "name": "mdzip-spec",
    "version": "1.2.2"
  },
  "title": "My Document",
  "entryPoint": "index.md",
  "mode": "document",
  "language": "en",
  "producer": {
    "application": {
      "name": "mdz-cli",
      "version": "<current mdz-cli version>",
      "url": "https://github.com/mdzip-project/mdzip-cli"
    },
    "core": {
      "name": "MDZip.Core",
      "version": "<current MDZip.Core version>",
      "url": "https://github.com/mdzip-project/mdzip-core"
    }
  },
  "author": {
    "name": "Jane Smith"
  }
}
```

---

### `mdz import <source> [output] [options]`

Creates an `.mdz` archive from a [TextBundle](https://textbundle.org) folder (`.textbundle`) or its zipped form, TextPack (`.textpack`). A bundle sent as a plain `.zip` works too. It also converts files from [wflixu/mdz](https://github.com/wflixu/mdz), a separate project whose format is close to MDZip and uses the same `.mdz` extension. The source isn't changed.

```bash
mdz import "Trip Notes.textpack"
mdz import "Trip Notes.textbundle" trip.mdz --title "Trip Notes 2026"
mdz import other.mdz converted.mdz
```

| Option | Description |
|--------|-------------|
| `--output, -o` | Output archive path (can also be provided positionally as `<output>`). Defaults to the source's name, in the current folder. If no extension is supplied, `.mdz` is added automatically |
| `--force, -f` | Overwrite output file if it already exists |
| `--title, -t` | Sets `manifest.title`. Defaults to the source's own title, or its name |

For every format:

- A file name that isn't allowed in an `.mdz` (such as `what?.png`) is changed, and links to it are updated. Each change is listed.
- An image the text uses that isn't in the source is reported as a warning.

TextBundle and TextPack:

- The bundle's text becomes `index.md`, with its content unchanged apart from LF line endings. Images and other files keep their paths.
- `info.json` isn't copied. MDZip's manifest has no place for its fields, such as the app that made the bundle or `sourceURL`, which is often a path on the author's computer. Any that are left out are listed.
- Only Markdown bundles can be imported. One holding HTML, Fountain or another format is refused.

wflixu/mdz:

- Files its current version makes already open in MDZip apps. Importing one writes an MDZip manifest, so the author is shown and validation has nothing to warn about.
- Image links in files from its first version (`assets://...`) are changed to normal links, so the images show.
- The title, author, date, language, description, keywords and license are kept.

---

### `mdz post github issue|discussion <draft> [options]`

Publishes an `.mdz` draft as a GitHub issue or Discussion. Write the post as the draft's entry document with its images beside it; one command uploads the images, links them in place and posts it. GitHub is the first destination; the command names it so others can follow. [Posting with mdz post](https://mdzip.org/docs/post.html) explains it in full.

```bash
mdz post github issue bug.mdz --repo owner/project --image-repo owner/assets --dry-run
mdz post github issue bug.mdz --repo owner/project --image-repo owner/assets --label bug
mdz post github discussion news.mdz --repo owner/project --category Announcements
mdz post bug.mdz --update
```

The draft:

- The entry document is the post. Its first `#` heading is the title; only blank lines and HTML comments may come before it. Everything after it is the body.
- Lines between `<!-- post:skip -->` and `<!-- /post:skip -->` are left out, with the blank line after them. Other files in the draft (`notes.md`, `README.md`, ...) are never posted, and nor are their images.
- Images in the body (`![alt](path)`, reference-style `![alt][id]`, `<img src="path">`) that are in the draft are uploaded; only their path changes. Web addresses stay as they are. Images inside code are text.

What it does: reads the entry document in place (nothing is extracted), checks it, checks GitHub (the repository, category and labels exist and you can write to them, and which images are already uploaded), commits the new images to the image repository in one commit, swaps each image's path for its `raw.githubusercontent.com` address pinned to that commit, posts, reads the post back to check GitHub stored what was sent, and records the post in the draft's `manifest.json` as a `post` list entry (`"to": "github"`, the target, the address and number, and each image's commit). Nothing is committed or posted until every check has passed.

Checks that stop it: the post isn't valid UTF-8 or contains U+FFFD; text that looks garbled by a wrong encoding (`â€™` for `'`; `--allow-suspect-text` overrides); no `#` heading, or text before it; a skip block unclosed or nested; a missing image; a link to another file in the draft (a dead link once posted); the draft already posted there without `--update`; a missing repository, category or label; labels without push access (GitHub drops them silently); a private image repository. Warnings: a paragraph written across several lines (GitHub keeps single line breaks), an image over 5 MB, and in a Discussion an `<img>` without `width` and `height`.

Signing in: a token from `GH_TOKEN`, then `GITHUB_TOKEN`, then `gh auth token` (the [GitHub CLI](https://cli.github.com)'s sign-in). It needs to write issues or Discussions on the target repository and contents on the image repository. The token is never printed. `--dry-run` works without one and says which GitHub checks it skipped.

| Option | Description |
|--------|-------------|
| `--repo` | Where the issue or Discussion goes: `owner/name` |
| `--category` | The Discussion category, by name (Discussions only, required there) |
| `--label` | An issue label; repeat for more |
| `--image-repo` | A public repository to commit the images to. Defaults to `--repo` when that's public and you can push to it |
| `--image-branch` | The image repository's branch. Defaults to its default branch |
| `--folder` | The images' folder in the image repository. Defaults to `issue-images/<date>-<draft>` for an issue and `announcements/<date>-<draft>` for a Discussion; each image keeps its path in the draft below it |
| `--dry-run` | Build the post and run every check, then show the title, the image plan and the body. Nothing is uploaded, posted or changed |
| `--out` | Also write `title.txt` and `body.md` (UTF-8) to this folder |
| `--out-images` | With `--out`, also write the images the body uses, under their paths in the draft |
| `--image-base` | In a `--dry-run` body, point each image at `<url>/<path in the draft>`, to publish somewhere `mdz post` doesn't reach |
| `--update` | Edit the post recorded in the draft instead of making a new one. Unchanged images keep their addresses |
| `--no-record` | Don't record the post in the draft |
| `--allow-suspect-text` | Post even though the text looks garbled by a wrong encoding |

Options on the command line win over the draft's record, and the record supplies the rest, so a draft whose manifest already names its target posts with just `mdz post <draft>`. `MDZ_GITHUB_API` changes the API address (`https://api.github.com`).

---

### `mdz add <archive> <entry-path> <file>`

Adds a local file into an existing archive at the given archive-relative path. If the entry path already exists, it is replaced.

`add`, `remove` and `manifest set` keep unknown manifest fields and every untouched entry byte-for-byte, and add a `manifest.json` to an archive that has none. A change that would make the archive open at a different entry point (for example removing `index.md` when other root Markdown files remain) is refused with `ERR_ENTRYPOINT_CHANGED`; set `--entry-point` with `mdz manifest set` first.

```bash
mdz add my-doc.mdz assets/images/cover.png ./cover.png
mdz add my-doc.mdz chapter-02.md ./chapter-02.md
```

---

### `mdz remove <archive> <entry-path>`

Removes a file entry from an existing archive.

```bash
mdz remove my-doc.mdz assets/images/old-cover.png
```

---

### `mdz extract <archive> [options]`

Extracts an `.mdz` archive to a destination directory.

```bash
mdz extract my-doc.mdz --output ./extracted
```

| Option | Description |
|--------|-------------|
| `--allow-invalid` | Extract even if archive validation fails |
| `--output, -o` | Destination directory. Defaults to a directory named after the archive in the current folder |

---

### `mdz validate <archive>`

Validates an `.mdz` archive against the specification. Exits with code `0` if valid, `1` if invalid.

Errors carry the spec's error codes, for example `ERR_ENTRYPOINT_INVALID` (a malformed `entryPoint`), `ERR_ENTRYPOINT_MISSING` (no such entry; a case-only match is suggested), `ERR_DUPLICATE_PATH` (entries equal after NFC normalization) and `ERR_ZIP_INVALID` (compression other than stored or DEFLATE). Symbolic link entries are reported as warnings and are never followed or extracted as links. A missing `manifest.json` is a note, not a warning: the archive still conforms.

```bash
mdz validate my-doc.mdz
```

---

### `mdz ls <archive> [options]`

Lists the contents of an `.mdz` archive.

```bash
mdz ls my-doc.mdz
mdz ls my-doc.mdz --long
```

| Option | Description |
|--------|-------------|
| `--long, -l` | Show detailed information (size, compressed size, last modified). Stored folder entries are listed too, with a path ending in `/`, and counted apart from files |

---

### `mdz inspect <archive>`

Displays metadata and manifest information from a `.mdz` archive.

```bash
mdz inspect my-doc.mdz
```

`inspect` surfaces `manifest.spec.version` (falling back to legacy `mdz` if present), `manifest.mode`, and other key manifest metadata.

---

### `mdz textconv <archive>`

Prints an archive as plain text for Git. Git treats an `.mdz` as binary, so `git diff` and `git log -p` normally show only "Binary files differ". With `textconv` set up, they show the lines that changed in each document inside the archive.

Set it up once per repository, and commit the `.gitattributes` line:

```bash
echo "*.mdz diff=mdz" >> .gitattributes
```

Then once in each clone (Git doesn't let a repository choose commands to run, so every clone opts in):

```bash
git config diff.mdz.textconv "mdz textconv"
git config diff.mdz.cachetextconv true
```

Clones without the `git config` lines still work: they show "Binary files differ" as before.

Each file in the archive becomes a section headed `===== path =====`: `manifest.json` first, then the rest in path order. Text files (Markdown, JSON, SVG, CSS and similar) are printed in full; binary files such as images are one line with their size and SHA-256, so a replaced image shows up as a changed line:

```diff
 ===== index.md =====
 # Story

-- Users can reset their password
+- Users can reset their password by email
+- The link expires after 1 hour
 ===== images/login.png =====
-[binary, 48211 bytes, sha256 9f2c…]
+[binary, 51007 bytes, sha256 1ab4…]
```

It helps wherever Git computes the diff on your machine: `git diff`, `git log -p`, `git show`, and editors' Git views. The diff views on GitHub and Azure DevOps don't run it, and it doesn't merge; for that, set up [`mdz merge`](#mdz-merge-base-ours-theirs). A file that isn't a readable archive, such as a Git LFS pointer, is printed as it is, so the diff never fails. The output matches mdzip.org's `scripts/mdz-textconv.mjs`.

---

### `mdz merge <base> <ours> <theirs>`

A Git merge driver for `.mdz` files. Git can't merge a ZIP file, so when two branches change the same archive it normally reports a conflict and you keep one whole version. With `mdz merge` set up, Git merges the archives entry by entry:

- **Documents and other text files** (Markdown, SVG, CSV and similar) are merged the way Git merges code. Edits to different parts of a document merge cleanly. Edits to the same lines get conflict markers inside that document, including the original text, and the archive stays valid, so you can fix them in any editor that opens `.mdz` files.
- **Images and other binary files:** the side that changed wins. If both sides changed the same image, yours is kept and theirs is added beside it as `name.theirs.png`, so nothing is lost.
- **Added and deleted files** are applied. A file one side deleted and the other changed is kept, changed.
- **Renamed files** are followed: a file one side moved or renamed (the same content, or for text mostly the same lines) takes the other side's changes at its new name. If both sides renamed it differently, your name is kept.
- **`manifest.json`** is merged field by field and stays valid: `modified` takes the later time, `created` the earlier one, and a field both sides set differently keeps yours.

Anything left to resolve is listed in the merge output, and Git marks the archive as conflicted:

```text
mdz merge: docs/notes.mdz: 1 conflict to resolve:
  index.md: 1 conflict marked in the text.
CONFLICT (content): Merge conflict in docs/notes.mdz
```

Set it up once per repository, and commit the `.gitattributes` line (it can share a line with `diff=mdz`):

```bash
echo "*.mdz merge=mdz diff=mdz" >> .gitattributes
```

Then once in each clone (as with `textconv`, every clone opts in):

```bash
git config merge.mdz.name "MDZip archive merge"
git config merge.mdz.driver "mdz merge %O %A %B --marker-size %L --path %P"
```

Text files are merged by `git merge-file`, so `git` must be on the PATH, as it is wherever Git runs the driver. Clones without the `git config` lines get a whole-file conflict, as before. The driver runs only where Git merges on your machine: GitHub's and Azure DevOps' merge buttons and web conflict editors don't run it, so merge branches that both changed an `.mdz` locally. If one of the versions isn't a readable archive (a Git LFS pointer, a damaged file), your version is left as it was and the merge reports a conflict. `--ours-label`, `--base-label` and `--theirs-label` change the names on the conflict markers (default `ours`, `base`, `theirs`).

---

## Archive structure

A `.mdz` file follows the [MDZ specification](https://github.com/mdzip-project/mdzip-spec/blob/main/SPEC.md):

```text
document.mdz
|- index.md               # Recommended entry point
|- manifest.json          # Metadata (mdz always writes one)
|- chapter-01.md
`- assets/
   `- images/
      `- cover.png
```

Paths inside an archive are case-sensitive and compared after Unicode NFC normalization (spec §5.4.1): `mdz cat doc.mdz Index.md` won't open `index.md`, but it will suggest it.

## Development

Implementation note: this project is written in C# and targets .NET 10.

### Browser Builder (experimental)

A standalone browser page is available at [mdzip.org/packager.html](https://mdzip.org/packager.html). It accepts a dropped or selected folder, builds an `.mdz`, previews the resolved entry-point markdown, and provides a download link for the generated archive.

Building from source requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (Windows, macOS and Linux). The release downloads, install scripts and WinGet package don't need .NET installed.

```bash
# Build
dotnet build

# Test
dotnet test

# Run directly
dotnet run --project src/mdz.Cli/mdz.Cli.csproj -- --help

# Publish a single self-contained executable (example: Windows x64)
dotnet restore .\mdz-cli.slnx --configfile .\NuGet.Config
dotnet publish src/mdz.Cli/mdz.Cli.csproj -c Release -r win-x64 --self-contained true --no-restore -p:DebugType=None -p:DebugSymbols=false -o out/win-x64

# Or use the helper script (restores + verifies the mdz.exe/mdz output)
powershell -ExecutionPolicy Bypass -File .\scripts\publish-single.ps1 -Rid win-x64 -ConfigFile .\NuGet.Config
```

WinGet release automation is documented in [docs/winget.md](docs/winget.md).
