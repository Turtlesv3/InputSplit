// Generates the Scoop and winget distribution manifests for a release.
//
// Usage:
//   node scripts/release-manifests.mjs --version 0.1.29 --sha256 <64-hex> \\
//     [--url https://github.com/narkotrxll/InputSplit/releases/download/v0.1.29/InputSplit.exe] \\
//     [--date YYYY-MM-DD] [--output <repo root>]
//   node scripts/release-manifests.mjs --version 0.1.29 --checksum-file dist/InputSplit.exe.sha256 ...
//
// Writes bucket/inputsplit.json and packaging/winget/narkotrxll.InputSplit/<version>/ (three YAML
// files) under the output root. Pure render functions are exported for tests.
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'

export const REPOSITORY = 'narkotrxll/InputSplit'
export const WINGET_PACKAGE_ID = 'narkotrxll.InputSplit'
export const WINGET_MANIFEST_VERSION = '1.28.0'
export const DEFAULT_DESCRIPTION =
  'Play on the TV with a controller while someone else keeps working on the same Windows PC.'

const REPO_URL = `https://github.com/${REPOSITORY}`

export function normalizeVersion(version) {
  const value = String(version ?? '').trim()
  if (!/^\d+\.\d+\.\d+$/.test(value)) {
    throw new Error(`version "${version}" is not x.y.z`)
  }
  return value
}

export function normalizeSha256(value) {
  const hash = String(value ?? '')
    .trim()
    .toLowerCase()
  if (!/^[0-9a-f]{64}$/.test(hash)) {
    throw new Error(`SHA-256 "${value}" is not 64 hexadecimal characters`)
  }
  return hash
}

/** Reads the first hash from a `sha256sum`-style file ("<hash>  InputSplit.exe" or "<hash> *InputSplit.exe"). */
export function parseChecksumFile(text) {
  const line = String(text ?? '')
    .split(/\r?\n/)
    .map((entry) => entry.trim())
    .find((entry) => entry.length > 0)
  if (!line) throw new Error('checksum file is empty')
  return normalizeSha256(line.split(/\s+/)[0])
}

export function normalizeReleaseDate(value) {
  const date = String(value ?? '').trim()
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date)
  if (!match) throw new Error(`release date "${value}" is not YYYY-MM-DD`)
  const [year, month, day] = match.slice(1).map(Number)
  const parsed = new Date(Date.UTC(year, month - 1, day))
  if (
    parsed.getUTCFullYear() !== year ||
    parsed.getUTCMonth() !== month - 1 ||
    parsed.getUTCDate() !== day
  ) {
    throw new Error(`release date "${value}" is not a real calendar date`)
  }
  return date
}

export function defaultInstallerUrl(version) {
  return `${REPO_URL}/releases/download/v${normalizeVersion(version)}/InputSplit.exe`
}

export function normalizeInstallerUrl(value) {
  const url = String(value ?? '').trim()
  if (!/^https:\/\/\S+$/.test(url) || url.includes('#')) {
    throw new Error(`installer URL "${value}" must be an https URL without a fragment`)
  }
  return url
}

function normalizeInput(input) {
  const version = normalizeVersion(input.version)
  return {
    version,
    sha256: normalizeSha256(input.sha256),
    installerUrl: normalizeInstallerUrl(input.installerUrl ?? defaultInstallerUrl(version)),
    releaseDate: normalizeReleaseDate(input.releaseDate),
    description: String(input.description ?? DEFAULT_DESCRIPTION).trim() || DEFAULT_DESCRIPTION,
  }
}

/** Scoop manifest object (bucket/inputsplit.json). */
export function scoopManifest(input) {
  const { version, sha256, installerUrl, description } = normalizeInput(input)
  return {
    version,
    description,
    homepage: REPO_URL,
    license: 'MIT',
    notes: 'InputSplit updates itself; you can turn that off in Settings > Updates.',
    architecture: {
      '64bit': {
        url: `${installerUrl}#/setup.exe`,
        hash: sha256,
      },
    },
    installer: {
      file: 'setup.exe',
      args: ['/S', '/D=$dir'],
    },
    uninstaller: {
      file: 'Uninstall InputSplit.exe',
      args: ['/S', '_?=$dir'],
    },
    checkver: {
      github: REPO_URL,
    },
    autoupdate: {
      architecture: {
        '64bit': {
          url: `${REPO_URL}/releases/download/v$version/InputSplit.exe#/setup.exe`,
          hash: {
            url: '$url.sha256',
          },
        },
      },
    },
  }
}

/** Scoop manifest text, formatted like the existing bucket file (2-space JSON, inline args arrays). */
export function renderScoopManifest(input) {
  const manifest = scoopManifest(input)
  const q = (value) => JSON.stringify(value)
  const args = (values) => `[${values.map(q).join(', ')}]`
  return [
    '{',
    `  "version": ${q(manifest.version)},`,
    `  "description": ${q(manifest.description)},`,
    `  "homepage": ${q(manifest.homepage)},`,
    `  "license": ${q(manifest.license)},`,
    `  "notes": ${q(manifest.notes)},`,
    '  "architecture": {',
    '    "64bit": {',
    `      "url": ${q(manifest.architecture['64bit'].url)},`,
    `      "hash": ${q(manifest.architecture['64bit'].hash)}`,
    '    }',
    '  },',
    '  "installer": {',
    `    "file": ${q(manifest.installer.file)},`,
    `    "args": ${args(manifest.installer.args)}`,
    '  },',
    '  "uninstaller": {',
    `    "file": ${q(manifest.uninstaller.file)},`,
    `    "args": ${args(manifest.uninstaller.args)}`,
    '  },',
    '  "checkver": {',
    `    "github": ${q(manifest.checkver.github)}`,
    '  },',
    '  "autoupdate": {',
    '    "architecture": {',
    '      "64bit": {',
    `        "url": ${q(manifest.autoupdate.architecture['64bit'].url)},`,
    '        "hash": {',
    `          "url": ${q(manifest.autoupdate.architecture['64bit'].hash.url)}`,
    '        }',
    '      }',
    '    }',
    '  }',
    '}',
    '',
  ].join('\n')
}

export function renderWingetInstallerManifest(input) {
  const { version, sha256, installerUrl, releaseDate } = normalizeInput(input)
  return [
    `# yaml-language-server: $schema=https://aka.ms/winget-manifest.installer.${WINGET_MANIFEST_VERSION}.schema.json`,
    `PackageIdentifier: ${WINGET_PACKAGE_ID}`,
    `PackageVersion: ${version}`,
    'InstallerType: nullsoft',
    'Scope: user',
    'InstallModes:',
    '  - interactive',
    '  - silent',
    'UpgradeBehavior: install',
    `ReleaseDate: ${releaseDate}`,
    'Installers:',
    '  - Architecture: x64',
    `    InstallerUrl: ${installerUrl}`,
    `    InstallerSha256: ${sha256.toUpperCase()}`,
    'ManifestType: installer',
    `ManifestVersion: ${WINGET_MANIFEST_VERSION}`,
    '',
  ].join('\n')
}

export function renderWingetLocaleManifest(input) {
  const version = normalizeVersion(input.version)
  return [
    `# yaml-language-server: $schema=https://aka.ms/winget-manifest.defaultLocale.${WINGET_MANIFEST_VERSION}.schema.json`,
    `PackageIdentifier: ${WINGET_PACKAGE_ID}`,
    `PackageVersion: ${version}`,
    'PackageLocale: en-US',
    'Publisher: narkotrxll',
    'PublisherUrl: https://github.com/narkotrxll',
    `PublisherSupportUrl: ${REPO_URL}/issues`,
    `PrivacyUrl: ${REPO_URL}#privacy`,
    'Author: narkotrxll',
    'PackageName: InputSplit',
    `PackageUrl: ${REPO_URL}`,
    'License: MIT',
    `LicenseUrl: ${REPO_URL}/blob/main/LICENSE`,
    'Copyright: Copyright (c) 2026 narkotrxll',
    `ShortDescription: ${DEFAULT_DESCRIPTION}`,
    'Description: |-',
    '  InputSplit keeps one chosen game running in the background: the game keeps reading its',
    '  controller, does not pause when another window becomes active, and cannot see the keyboard',
    '  and mouse. One person plays on the TV with a gamepad while another keeps working on the',
    '  monitors. Meant for single-player and offline games; games with anti-cheat are refused by',
    '  default.',
    'Moniker: inputsplit',
    'Tags:',
    '  - controller',
    '  - gamepad',
    '  - xinput',
    '  - couch-coop',
    '  - background-input',
    '  - focus',
    '  - multi-monitor',
    `ReleaseNotesUrl: ${REPO_URL}/releases/tag/v${version}`,
    'ManifestType: defaultLocale',
    `ManifestVersion: ${WINGET_MANIFEST_VERSION}`,
    '',
  ].join('\n')
}

export function renderWingetVersionManifest(input) {
  const version = normalizeVersion(input.version)
  return [
    `# yaml-language-server: $schema=https://aka.ms/winget-manifest.version.${WINGET_MANIFEST_VERSION}.schema.json`,
    `PackageIdentifier: ${WINGET_PACKAGE_ID}`,
    `PackageVersion: ${version}`,
    'DefaultLocale: en-US',
    'ManifestType: version',
    `ManifestVersion: ${WINGET_MANIFEST_VERSION}`,
    '',
  ].join('\n')
}

/** All manifest files for a release, as { path (POSIX, relative to the repo root), content }. */
export function renderManifests(input) {
  const normalized = normalizeInput(input)
  const wingetDir = `packaging/winget/${WINGET_PACKAGE_ID}/${normalized.version}`
  return [
    { path: 'bucket/inputsplit.json', content: renderScoopManifest(normalized) },
    {
      path: `${wingetDir}/${WINGET_PACKAGE_ID}.installer.yaml`,
      content: renderWingetInstallerManifest(normalized),
    },
    {
      path: `${wingetDir}/${WINGET_PACKAGE_ID}.locale.en-US.yaml`,
      content: renderWingetLocaleManifest(normalized),
    },
    {
      path: `${wingetDir}/${WINGET_PACKAGE_ID}.yaml`,
      content: renderWingetVersionManifest(normalized),
    },
  ]
}

/** Writes the manifests under outputRoot (LF line endings, UTF-8) and returns the relative paths. */
export function writeManifests({ outputRoot, ...input }) {
  const root = resolve(outputRoot ?? '.')
  const files = renderManifests(input)
  for (const file of files) {
    const target = join(root, ...file.path.split('/'))
    mkdirSync(dirname(target), { recursive: true })
    writeFileSync(target, file.content, 'utf8')
  }
  return files.map((file) => file.path)
}

function parseArgs(argv) {
  const options = {}
  const known = new Set([
    'version',
    'sha256',
    'checksum-file',
    'url',
    'date',
    'output',
    'description',
  ])
  for (let index = 0; index < argv.length; index++) {
    const arg = argv[index]
    if (arg === '--help' || arg === '-h') {
      options.help = true
      continue
    }
    const match = /^--([a-z0-9-]+)(?:=(.*))?$/.exec(arg)
    if (!match || !known.has(match[1])) throw new Error(`Unknown argument: ${arg}`)
    let value = match[2]
    if (value === undefined) {
      index++
      value = argv[index]
      if (value === undefined) throw new Error(`Missing value for --${match[1]}`)
    }
    options[match[1]] = value
  }
  return options
}

const USAGE = `Usage: node scripts/release-manifests.mjs --version <x.y.z> (--sha256 <hex> | --checksum-file <file>)
       [--url <installer url>] [--date <YYYY-MM-DD>] [--output <root>] [--description <text>]`

function main(argv) {
  const options = parseArgs(argv)
  if (options.help) {
    console.log(USAGE)
    return
  }
  if (!options.version) throw new Error('--version is required')
  if (options.sha256 && options['checksum-file']) {
    throw new Error('pass either --sha256 or --checksum-file, not both')
  }
  let sha256 = options.sha256
  if (!sha256) {
    if (!options['checksum-file']) throw new Error('--sha256 or --checksum-file is required')
    sha256 = parseChecksumFile(readFileSync(options['checksum-file'], 'utf8'))
  }
  const version = normalizeVersion(options.version)
  const outputRoot = resolve(options.output ?? resolve(import.meta.dirname, '..'))
  let description = options.description
  if (!description) {
    try {
      const pkg = JSON.parse(readFileSync(join(outputRoot, 'package.json'), 'utf8'))
      if (typeof pkg.description === 'string' && pkg.description.trim())
        description = pkg.description
    } catch {
      // No package.json next to the output root: fall back to the built-in description.
    }
  }
  const written = writeManifests({
    outputRoot,
    version,
    sha256,
    installerUrl: options.url ?? defaultInstallerUrl(version),
    releaseDate: options.date ?? new Date().toISOString().slice(0, 10),
    description,
  })
  for (const path of written) console.log(`wrote ${path}`)
}

const isMain =
  Boolean(process.argv[1]) && resolve(process.argv[1]) === resolve(import.meta.filename)
if (isMain) {
  try {
    main(process.argv.slice(2))
  } catch (error) {
    console.error(`release-manifests: ${error instanceof Error ? error.message : String(error)}`)
    console.error(USAGE)
    process.exitCode = 1
  }
}
