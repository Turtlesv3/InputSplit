# Package manager manifests

- `../bucket/inputsplit.json` makes this repository a [Scoop](https://scoop.sh) bucket:
  `scoop bucket add inputsplit https://github.com/narkotrxll/InputSplit`, then
  `scoop install inputsplit/inputsplit`. Older versions in it are fine: installed copies update
  themselves.
- `winget/narkotrxll.InputSplit/<version>/` is the manifest set for
  [winget-pkgs](https://github.com/microsoft/winget-pkgs). To submit a new version, copy the
  folder to `manifests/n/narkotrxll/InputSplit/<version>/` in a fork of winget-pkgs, check it
  with `winget validate` and `winget install --manifest <folder>`, and open a pull request.
  `wingetcreate update narkotrxll.InputSplit --version <v> --urls <installer url> --submit` does
  the same in one step once the first version is accepted.

## Automatic generation

The release workflow regenerates both manifests after publishing the installer and commits them
to `main` as `github-actions[bot]` (`chore(release): manifests for v<version> [skip ci]`).
If `origin/main` moved on in the meantime, it rebases the commit and retries the push. The
commit only touches `bucket/` and `packaging/`, which the release workflow ignores, so it does
not start another release. The generator is `scripts/release-manifests.mjs`:

```powershell
node scripts/release-manifests.mjs --version 0.1.29 --checksum-file dist/InputSplit.exe.sha256 `
  --date 2026-12-24 --output .
```

Pass `--sha256 <64-hex>` instead of `--checksum-file`, and optionally `--url`, `--date` and
`--description`. Defaults: the output root (`--output`, otherwise the repository root),
`https://github.com/narkotrxll/InputSplit/releases/download/v<version>/InputSplit.exe`,
today's UTC date, and `package.json`'s `description` when present. The generator rejects a
version that is not `x.y.z`, a hash that is not 64 hexadecimal characters, an invalid
`YYYY-MM-DD` date, and a URL that is not `https://` without a fragment.

It writes `bucket/inputsplit.json` and
`packaging/winget/narkotrxll.InputSplit/<version>/` (installer, locale and version YAML files)
for the version, the SHA-256 and the release date. Submitting the generated winget folder to
`microsoft/winget-pkgs` is still a manual pull request. The checked-in `0.1.10` winget folder
and the Scoop manifest are left as they were until the next release regenerates them.
