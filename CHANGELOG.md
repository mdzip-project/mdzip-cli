# Changelog

All notable changes to this project will be documented in this file.

## [2.4.0] - 2026-12-22

### Added
- **`mdz post`, for GitHub issues and Discussions**: `mdz post github issue draft.mdz --repo owner/project --image-repo owner/assets` publishes an `.mdz` draft. The entry document is the post (its first `#` heading the title, `<!-- post:skip -->` blocks left out), and its images are committed to a public repository in one commit and linked by `raw.githubusercontent.com` addresses pinned to that commit, changing only each image's path. Every check runs before anything is written: the text (UTF-8, U+FFFD, text garbled by a wrong encoding, hard-wrapped paragraphs), the images and links, and GitHub (repository, category, labels and push access, a private image repository). The post is read back and compared, and recorded in the draft's `manifest.json` as a `post` list entry, so `mdz post draft.mdz --update` edits it later and reuses unchanged images. `--dry-run` shows the title, image plan and body without writing anything, and works without a token; `--out`, `--out-images` and `--image-base` write the finished post for publishing elsewhere. The token comes from `GH_TOKEN`, `GITHUB_TOKEN` or `gh auth token` and is never printed. GitHub sits behind an `IPostDestination` interface, so other destinations can follow.

### Changed
- Updated `MDZip.Core` to `2.3.0`. `mdz ls --long` now lists stored folder entries (a path ending in `/`) and counts them apart from files. Edits (`mdz add`, `mdz remove`, `mdz manifest set`) keep folder entries instead of dropping them, and a manifest that isn't valid UTF-8 is reported as `ERR_MANIFEST_INVALID`. Image scanning (`mdz assets`, `mdz validate`'s new warning about images a document uses that aren't in the archive) skips code.

### Tests
- `post`: skip blocks (in and out of code), title rules, every image form and that only targets change, images in code, missing images and links to other files, garbled text and U+FFFD, non-UTF-8 posts, hard wraps, git blob SHAs, the manifest record keeping every other field. Against a fake GitHub: the exact requests and their order, a failed check writing nothing, private and missing image repositories, refusing a second post, `--update` reusing images, Discussions and their categories, dry runs with and without a token, UTF-8 request bodies, the token never shown, and a post that fails after the image commit.
- `ls --long` with a folder entry.

## [2.3.0] - 2026-12-20

### Added
- **`mdz import`, for TextBundle and TextPack** ([#4](https://github.com/mdzip-project/mdzip-cli/issues/4)): `mdz import "Trip Notes.textpack"` makes an `.mdz` from a `.textbundle` folder, a `.textpack` file or a zipped bundle. The text becomes `index.md`, images keep their paths, and the title is the bundle's name unless `--title` is given. Names that aren't allowed in an `.mdz` are changed and links to them updated; `info.json` fields that have no place in the manifest, missing images and symbolic links (never followed) are reported. ZIP sources are read in place with `MDZip.Core`'s limits and checksums, not unpacked to disk. Other formats can be added behind the same `IDocumentImporter` interface.

- **`mdz import` converts [wflixu/mdz](https://github.com/wflixu/mdz) files** ([#8](https://github.com/mdzip-project/mdzip-cli/issues/8)), an independent format with the same extension and nearly the same layout. Its title, author, date, language, description, keywords and license become an MDZip manifest, and the `assets://` image links its first version wrote become normal links. A file is recognized by its manifest, so an MDZip archive is never taken for one, and the source is never overwritten.

### Changed
- Updated `MDZip.Core` to `2.2.1`, which reads image links with brackets in the path, such as `assets/photo%20(1).png`. Before, `mdz import` warned that such an image was missing when it wasn't.

### Tests
- `import`: a folder, and a TextPack with and without the wrapping folder and macOS's extra files; renamed files and their links, however the links are encoded; an existing `index.md`; text that isn't Markdown; a missing or damaged `info.json`; symbolic links; sources that aren't a bundle, or hold two; a wflixu/mdz file's links and manifest; MDZip archives that aren't taken for one; output that would replace the source.

## [2.2.0] - 2026-12-07

### Added
- **`mdz merge`, a Git merge driver** ([#14](https://github.com/mdzip-project/mdzip-cli/issues/14)): when two branches change the same `.mdz`, Git merges the archives entry by entry instead of reporting a whole-file conflict. Text entries (Markdown, SVG, CSV and similar) are merged with `git merge-file`, so edits to different parts of a document merge cleanly and overlapping edits get conflict markers, with the original text, inside that document while the archive stays valid. Binary entries take the side that changed; when both changed one, yours is kept and theirs is added as `name.theirs.ext`. Added and deleted entries are applied, and an entry deleted on one side and changed on the other is kept. Renamed entries are followed: an entry one side renamed (identical, or a text with at least 60% of its lines the same) takes the other side's changes at the new name; renamed differently on both sides, ours wins and it's reported. `manifest.json` is merged field by field (`modified` takes the later time, `created` the earlier, and a field set differently on both sides keeps yours; `files` merges by path) and stays valid JSON. Unresolved items are listed on stderr and the exit code tells Git the file is conflicted. If a version isn't a readable archive, yours is left untouched. Setup is in the README.

### Changed
- Updated `MDZip.Core` to `2.2.0`, which follows MDZip spec [1.2.2](https://github.com/mdzip-project/mdzip-spec/releases/tag/v1.2.2). Archives `mdz` creates or edits now record `spec.version` `1.2.2`; the format is unchanged, so they open everywhere they did before. Also brings `MDZip.Core` 2.1.0's ZIP-bomb limits (an archive with more than 100,000 entries, an entry over 1 GiB, more than 4 GiB in total, or an entry compressed more than 1000:1 is rejected with `ERR_LIMIT_EXCEEDED`) and its checked reads (data past an entry's declared size, or that fails its CRC-32, is an error instead of being read as intact).
- Spec fixtures synced to `v1.2.2`.

### Tests
- `merge`: renamed images and documents take the other side's changes; both sides renaming differently; a different file added beside a deletion isn't taken for a rename. Edits to different paragraphs merge cleanly; overlapping edits get markers with the base and the archive stays valid; added and removed entries, with `manifest.json` written first; an image changed on one side and on both; delete vs. change; manifest fields, timestamps and `files`; both sides adding the archive (empty base); an unreadable side. Also checked with real `git merge` runs.

## [2.1.0] - 2026-11-12

### Added
- **`mdz textconv <archive>`** ([#13](https://github.com/mdzip-project/mdzip-cli/issues/13)): prints an archive as plain text for Git's textconv hook, so `git diff`, `git log -p` and editors' Git views show the lines that changed inside an `.mdz` instead of "Binary files differ". Each file is a section headed by its path, `manifest.json` first and the rest in path order; text files are printed in full with LF line endings, binary files as one line with their size and SHA-256. A file that isn't a readable archive (such as a Git LFS pointer) is printed as-is, so a diff never fails. The output is byte-for-byte the same as mdzip.org's `scripts/mdz-textconv.mjs`. Setup is in the README.

### Tests
- `textconv`: exact output with the manifest first and a binary entry; the same text whatever order the entries are stored in; BOM and CRLF normalized; a changed image changes one line; an archive made by `create`; a Git LFS pointer; a missing file.

## [2.0.1] - 2026-11-05

### Fixed
- **`add` keeps the entry point** when an archive's manifest has no `entryPoint` and a second root Markdown file is added. Before, the archive was left with two candidate main documents and none recorded; now the current entry point is written to the manifest. Comes from `MDZip.Core` 2.0.1.
- **Non-ASCII text on Windows** ([#9](https://github.com/mdzip-project/mdzip-cli/issues/9)). All output is now UTF-8 (no BOM). It used the console's legacy code page (437 in the US), which replaced characters like `—` and `✅` with `-` and `?` in `cat`, `ls`, `inspect` and error messages. The console's code page is put back when `mdz` exits.
- **`cat` writes the entry's exact bytes**, without decoding and re-encoding it. Line endings, a BOM and non-UTF-8 text come through untouched, so `mdz cat a.mdz page.md > page.md`, then editing and `mdz add`, no longer corrupts the document.

### Changed
- Updated `MDZip.Core` to `2.0.1`.

### Tests
- `cat` output is compared byte for byte: non-ASCII Markdown, a BOM with CRLF, Latin-1 text, and a `cat` → `add` round trip.
- `add` of a second root Markdown file to an archive whose manifest has no `entryPoint` (fails on `MDZip.Core` 2.0.0).

## [2.0.0] - 2026-10-14

Implements MDZip spec **1.2.0** on `MDZip.Core` 2.0.0 ([#7](https://github.com/mdzip-project/mdzip-cli/issues/7)).

### Changed
- **Paths are case-sensitive** after NFC normalization (§5.4.1). `cat`, `create --entry-point`, `workspace export` and `validate` suggest a case-only match ("did you mean ...?") instead of using it. `ls` and the generated index no longer merge folders that differ only in case.
- **`create` always writes `manifest.json`** with `spec.version` `1.2.0`, `title` (the source folder name unless `--title`), `entryPoint` and `mode` (§14.1). A source `manifest.json` packaged with `--filter` is kept as-is and completed, and its `entryPoint` is honoured.
- Entry point discovery in `create` follows §5.5, setting aside root `README`/`AGENTS`/`LICENSE`/`CHANGELOG`/`CONTRIBUTING` files. An invalid `--entry-point` fails with `ERR_ENTRYPOINT_INVALID`, a missing one with `ERR_ENTRYPOINT_MISSING`.
- `add`, `remove` and `manifest set` keep unknown manifest fields and untouched entries byte-for-byte, add a manifest to an archive without one, and refuse a change that would move the entry point (`ERR_ENTRYPOINT_CHANGED`).
- `validate` reports spec error codes (`ERR_ENTRYPOINT_INVALID` vs `ERR_ENTRYPOINT_MISSING`, `ERR_DUPLICATE_PATH`, `ERR_PATH_CONFLICT`, `ERR_ZIP_INVALID`), warns about symbolic link entries (which are never followed or extracted as links), and reports ignored manifest fields and duplicate members. A missing `manifest.json` is now a note and no longer makes the status `warning`.
- `inspect` explains why there's no entry point instead of printing a generic message.
- Updated `MDZip.Core` to `2.0.0`.

### Tests
- Spec fixtures re-synced to spec `v1.2.0`; new command-level tests for entry sets (T-013), unsupported compression (T-014), project mode (T-015), symbolic links (T-017, P-008) and round trips (P-004, P-005).

## [1.3.1] - 2026-07-08

### Changed
- Published binaries are now trimmed (`PublishTrimmed` with `TrimMode=partial`), cutting the self-contained executable from ~71 MB to ~15 MB. Only the trim-annotated BCL is trimmed; `mdzip-core` and `System.CommandLine` are kept whole, and `JsonSerializerIsReflectionEnabledByDefault=true` preserves the reflection-based manifest JSON serialization (full trimming breaks it).
- Updated the `mdzip-core` dependency to `1.3.3` — orphan-asset detection now recognizes raw HTML `<img src>` references.
- WinGet manifests for `MDZip.Cli` are authored in-repo under `winget/` (initial 1.3.0 submission pending in microsoft/winget-pkgs).

## [1.3.0] - 2026-06-29

### Added
- New commands: `cat` (print a packaged file), `assets` (list/inspect packaged assets), `manifest` (read/edit manifest fields), `workspace` (workspace operations), and `info` (build/version details).
- WinGet publishing support: `scripts/update-winget.ps1`, `docs/winget.md`, and a `winget` job in the release workflow (skipped unless `WINGET_TOKEN` is configured).

### Changed
- Upgraded the CLI and command library to target **.NET 10** (`net10.0`).
- Updated the `mdzip-core` dependency to `1.3.0` (multi-targeted `net8.0;net10.0`), aligning the generated manifest `spec.version` to `1.3.0`.
- Updated CLI package version to `1.3.0`.
- Expanded `inspect` and `validate` output.

### Fixed
- Install scripts (`install.ps1`/`install.sh`) now fall back to an unauthenticated GitHub request when an ambient `GITHUB_TOKEN` is expired or invalid, instead of failing the install with a `401`.

## [1.1.0] - 2026-04-13

### Added
- `mdz create --mode` option to write `manifest.mode` (`document` or `project`).
- `mdz inspect` output now includes `manifest.mode` when present.
- Help and README documentation for project mode usage.

### Changed
- Updated generated manifest `spec.version` to `1.1.0`.
- Updated CLI package version to `1.1.0`.
- Updated `mdzip-core` dependency to `1.1.0`.
- Migrated code namespaces to `MDZip` (capital Z) for consistency.
- CI and release workflows now restore from default NuGet.org sources (no GitHub Packages auth required).

### Fixed
- Release failures caused by `401 Unauthorized` when workflows attempted to restore `mdzip-core` from GitHub Packages.
