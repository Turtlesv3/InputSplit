# Package manager manifests

All manifests are generated from `product.json` and the release asset
`InputSplit-Desktop-<version>-win-x64.zip` (a zip with the single self-contained
`InputSplit.exe` at its root, `install.ps1`/`install.cmd`/`uninstall.ps1`, `product.json`,
`LICENSE` and `THIRD_PARTY_NOTICES.md`). The helper, pad CLI and hook DLLs are embedded in
the executable and extracted to `%LOCALAPPDATA%\InputSplit\native\<version>` on launch.

- `../bucket/inputsplit.json` makes this repository a [Scoop](https://scoop.sh) bucket:
  `scoop bucket add inputsplit https://github.com/narkotrxll/InputSplit`, then
  `scoop install inputsplit/inputsplit`. Scoop extracts the zip; installed copies then update
  themselves from Settings › Updates.
- `winget/<PackageId>/<version>/` holds the three YAML files for
  [winget-pkgs](https://github.com/microsoft/winget-pkgs): `InstallerType: zip` with a
  portable nested `InputSplit.exe`. To submit a version, copy the folder to
  `manifests/n/narkotrxll/InputSplit/<version>/` in a fork of winget-pkgs, validate it with
  `winget validate` and `winget install --manifest <folder>`, and open a pull request.

## Automatic generation

The release workflow regenerates both manifests after publishing the release and commits
them to `main` as `github-actions[bot]`
(`chore(release): manifests for v<version> [skip ci]`). If `origin/main` moved on, it
rebases the commit and retries the push. The commit only touches `bucket/` and
`packaging/`, which the release workflow ignores, so it does not start another release.

The generator is `scripts/release-manifests.mjs`:

```powershell
node scripts/release-manifests.mjs --version <version> --checksum-file artifacts/InputSplit-Desktop-<version>-win-x64.zip.sha256
# or: --sha256 <64-hex> [--url <zip url>] [--date YYYY-MM-DD] [--description <text>] [--output <root>]
```

Defaults come from `product.json`: repository, owner, product name, license, description,
the asset name `<name>-Desktop-<version>-win-x64.zip`, and the release download URL
`<repository>/releases/download/v<version>/<asset>`. The generator rejects a version that is
not `x.y.z`, a hash that is not 64 hexadecimal characters, an invalid `YYYY-MM-DD` date, and
a URL that is not `https://` without a fragment. It writes `bucket/inputsplit.json` and
`packaging/winget/<owner>.<name>/<version>/` (installer, locale and version YAML files).

Submitting the generated winget folder to `microsoft/winget-pkgs` is still a manual pull
request; the checked-in latest version folder and Scoop manifest reflect the latest packaged zip.
