// Generates the Scoop and winget distribution manifests for a release from product.json.
//
// Usage:
//   node scripts/release-manifests.mjs --version <x.y.z> --sha256 <64-hex> \
//     [--url <release asset url>] [--date YYYY-MM-DD] [--output <repo root>]
//   node scripts/release-manifests.mjs --version <x.y.z> --checksum-file <asset>.sha256 ...
//
// Writes bucket/<product.id>.json and packaging/winget/<PackageId>/<version>/ (three YAML
// files) under the output root. Pure render functions are exported for tests.
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import { loadProduct } from './product.mjs'

const product = loadProduct()
export const REPOSITORY = product.repository
export const OWNER = product.owner
export const WINGET_PACKAGE_ID = `${product.owner}.${product.name}`
export const WINGET_MANIFEST_VERSION = '1.28.0'
export const DEFAULT_DESCRIPTION = product.description
const REPO_URL = product.repositoryUrl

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

/** Reads the first hash from a checksum file ("<hash>  <asset>" or "<hash> *<asset>"). */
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

export function desktopAssetName(version) {
  return product.desktopAssetName(normalizeVersion(version))
}

export function defaultInstallerUrl(version) {
  return `${product.releasesUrl}/download/v${normalizeVersion(version)}/${product.desktopAssetName(version)}`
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

/** Scoop manifest object (bucket/<product.id>.json). */
export function scoopManifest(input) {
  const { version, sha256, installerUrl, description } = normalizeInput(input)
  return {
    version,
    description,
    homepage: REPO_URL,
    license: product.license,
    notes: 'Installed copies update themselves from Settings > Updates; you can turn that off there.',
    architecture: {
      '64bit': {
        url: installerUrl,
        hash: sha256,
      },
    },
    bin: product.name + '.exe',
    shortcuts: [[product.name + '.exe', product.name]],
    checkver: {
      github: REPO_URL,
    },
    autoupdate: {
      architecture: {
        '64bit': {
          url: `${product.releasesUrl}/download/v$version/${product.desktopAssetName('$version')}`,
          hash: {
            url: '$url.sha256',
          },
        },
      },
    },
  }
}

/** Scoop manifest text (2-space JSON, inline shortcut arrays). */
export function renderScoopManifest(input) {
  const manifest = scoopManifest(input)
  const q = (value) => JSON.stringify(value)
  const shortcuts = `[${manifest.shortcuts.map((pair) => `[${pair.map(q).join(', ')}]`).join(', ')}]`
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
    `  "bin": ${q(manifest.bin)},`,
    `  "shortcuts": ${shortcuts},`,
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
    'InstallerType: zip',
    'NestedInstallerType: portable',
    'NestedInstallerFiles:',
    `  - RelativeFilePath: ${product.name}.exe`,
    `    PortableCommandAlias: ${product.name.toLowerCase()}`,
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
    `Publisher: ${product.author}`,
    `PublisherUrl: https://github.com/${product.owner}`,
    `PublisherSupportUrl: ${product.issuesUrl}`,
    `PackageName: ${product.name}`,
    `PackageUrl: ${REPO_URL}`,
    `License: ${product.license}`,
    `LicenseUrl: ${product.licenseUrl}`,
    `Copyright: ${product.copyright}`,
    `ShortDescription: ${DEFAULT_DESCRIPTION}`,
    'Description: |-',
    '  InputSplit keeps one chosen game running in the background: the game keeps reading its',
    '  controller, does not pause when another window becomes active, and cannot see the keyboard',
    '  and mouse. One person plays on the TV with a gamepad while another keeps working on the',
    '  monitors. Meant for single-player and offline games; games with anti-cheat are refused by',
    '  default.',
    `Moniker: ${product.name.toLowerCase()}`,
    'Tags:',
    '  - controller',
    '  - gamepad',
    '  - xinput',
    '  - couch-coop',
    '  - background-input',
    '  - focus',
    '  - multi-monitor',
    `ReleaseNotesUrl: ${product.releasesUrl}/tag/v${version}`,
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
    { path: `bucket/${product.id}.json`, content: renderScoopManifest(normalized) },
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
       [--url <package url>] [--date <YYYY-MM-DD>] [--output <root>] [--description <text>]`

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
  const written = writeManifests({
    outputRoot,
    version,
    sha256,
    installerUrl: options.url ?? defaultInstallerUrl(version),
    releaseDate: options.date ?? new Date().toISOString().slice(0, 10),
    description: options.description ?? DEFAULT_DESCRIPTION,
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
