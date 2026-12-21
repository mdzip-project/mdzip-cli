# WinGet Publishing

The CLI's WinGet manifests are **authored and kept in this repo** under:

```text
winget/MDZip.Cli/<version>/
  MDZip.Cli.yaml                 # version manifest
  MDZip.Cli.installer.yaml       # zip installer + nested portable mdz.exe
  MDZip.Cli.locale.en-US.yaml    # defaultLocale
```

- **PackageIdentifier:** `MDZip.Cli`  **Moniker:** `mdz`
- Windows assets are self-contained zips (`mdz-vX.Y.Z-win-x64.zip` /
  `-win-arm64.zip`) each containing a single portable `mdz.exe`, aliased to
  `mdz` on install.
- We publish **interactively** — no PAT or repo secret required. The only
  interactive step is a GitHub sign-in during `wingetcreate submit`.

## Cutting a release

1. Copy the previous version folder:
   ```powershell
   cp -r winget/MDZip.Cli/1.3.0 winget/MDZip.Cli/<new>
   ```
2. In the new folder, update:
   - **all three files:** `PackageVersion: <new>`
   - **installer:** both `InstallerUrl`s (→ `v<new>`) and both `InstallerSha256`s
   - **locale:** `ReleaseNotesUrl`

   Compute the hashes (winget wants **uppercase** hex):
   ```powershell
   (Get-FileHash <asset>.zip -Algorithm SHA256).Hash      # or: curl -sL <url> | sha256sum
   ```
3. Validate locally:
   ```powershell
   winget validate --manifest winget/MDZip.Cli/<new>
   ```
4. Submit (browser sign-in, no token):
   ```powershell
   wingetcreate submit --prtitle "New version: MDZip.Cli <new>" winget/MDZip.Cli/<new>
   ```

Run after the GitHub release for that tag exists (the URLs/hashes reference its
assets). The same `wingetcreate submit <folder>` is used for the first publish
and every update. `ManifestVersion` is `1.12.0` (the current client schema);
`winget validate` will tell you if a newer client requires a bump.

## Quick checklist

See [winget-todo.md](../winget-todo.md) for the short step list.

## Automatic submission (the default)

The `winget` job in `.github/workflows/release.yml` runs after each `v*` tag's
GitHub release. It uses Komac (via WinGet Releaser, pinned to a commit) to take
the version already in winget-pkgs, swap in the new zip URLs and hashes (x64,
arm64), and open the pull request from the `kylemwhite` fork.

- It needs the `WINGET_TOKEN` secret: a classic PAT on `kylemwhite` with
  `public_repo` and `workflow` (fine-grained tokens can't open the pull
  request). Without it the job skips.
- It skips a version that's already in winget-pkgs or has an open pull request.
- Release notes come from the GitHub release: Komac copies its description as
  `ReleaseNotes` and its page as `ReleaseNotesUrl`, and leaves both out when the
  description is empty. The `release` job writes that description from the
  version's `CHANGELOG.md` section, so finish the CHANGELOG before tagging.
- A release that changes the package's shape (a new architecture, a different
  file in the zip, a new alias) needs the hand-made manifests above instead.
  Before tagging it, run `gh variable set WINGET_AUTO --body false` so the job
  skips; submit by hand; then `gh variable delete WINGET_AUTO`.
- `winget/MDZip.Cli/` holds the hand-made submissions (through 2.1.0); the job
  doesn't add to it (2.3.0 was also made by hand, before the job wrote
  release notes).

`scripts/update-winget.ps1` (`wingetcreate`) is no longer used by CI. It can still
generate manifests interactively (`-Mode New`).
