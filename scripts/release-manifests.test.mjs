import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { afterEach, describe, it } from 'node:test'
import {
  WINGET_PACKAGE_ID,
  defaultInstallerUrl,
  desktopAssetName,
  normalizeInstallerUrl,
  normalizeReleaseDate,
  normalizeSha256,
  normalizeVersion,
  parseChecksumFile,
  renderManifests,
  renderScoopManifest,
  renderWingetInstallerManifest,
  renderWingetLocaleManifest,
  renderWingetVersionManifest,
  scoopManifest,
  writeManifests,
} from './release-manifests.mjs'
import { loadProduct } from './product.mjs'

const product = loadProduct()
const scriptPath = resolve(import.meta.dirname, 'release-manifests.mjs')
const tempDirs = []

function tempDir() {
  const dir = mkdtempSync(join(tmpdir(), 'inputsplit-manifests-'))
  tempDirs.push(dir)
  return dir
}

afterEach(() => {
  while (tempDirs.length > 0) rmSync(tempDirs.pop(), { recursive: true, force: true })
})

const input = {
  version: '0.2.0',
  sha256: 'ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789',
  releaseDate: '2026-12-24',
  description: 'Custom description with "quotes" and a backslash \\',
}

describe('package asset naming', () => {
  it('derives the zip asset and URL from product metadata', () => {
    assert.equal(desktopAssetName('0.2.0'), `${product.name}-Desktop-0.2.0-${product.desktopRuntime}.zip`)
    assert.equal(
      defaultInstallerUrl('0.2.0'),
      `${product.releasesUrl}/download/v0.2.0/${product.name}-Desktop-0.2.0-${product.desktopRuntime}.zip`,
    )
  })
})

describe('Scoop manifest', () => {
  it('uses the zip package and autoupdate placeholders', () => {
    const manifest = scoopManifest(input)
    const assetUrl = defaultInstallerUrl('0.2.0')
    assert.equal(manifest.version, '0.2.0')
    assert.equal(manifest.description, input.description)
    assert.equal(manifest.homepage, product.repositoryUrl)
    assert.equal(manifest.license, product.license)
    assert.deepEqual(manifest.architecture['64bit'], {
      url: assetUrl,
      hash: input.sha256.toLowerCase(),
    })
    assert.equal(manifest.bin, `${product.name}.exe`)
    assert.deepEqual(manifest.shortcuts, [[`${product.name}.exe`, product.name]])
    assert.deepEqual(manifest.autoupdate.architecture['64bit'], {
      url: `${product.releasesUrl}/download/v$version/${product.name}-Desktop-$version-${product.desktopRuntime}.zip`,
      hash: { url: '$url.sha256' },
    })
    const text = renderScoopManifest(input)
    assert.deepEqual(JSON.parse(text), manifest)
    assert.ok(text.endsWith('\n'))
    assert.ok(!text.includes('\r'))
  })
})

describe('winget manifests', () => {
  it('uses a zip installer with a portable nested executable', () => {
    const text = renderWingetInstallerManifest(input)
    const packageId = `${product.owner}.${product.name}`
    assert.ok(text.includes(`PackageIdentifier: ${packageId}\n`))
    assert.match(text, /InstallerType: zip\n/)
    assert.match(text, /NestedInstallerType: portable\n/)
    assert.match(text, new RegExp(`RelativeFilePath: ${product.name}\\.exe\\n`))
    assert.ok(text.includes(`InstallerUrl: ${defaultInstallerUrl('0.2.0')}\n`))
    assert.ok(text.includes(`InstallerSha256: ${input.sha256}\n`))
    assert.ok(text.includes('ReleaseDate: 2026-12-24\n'))
    assert.ok(!text.includes('\r'))
  })

  it('renders locale and version files from metadata', () => {
    const locale = renderWingetLocaleManifest(input)
    assert.ok(locale.includes(`PackageIdentifier: ${product.owner}.${product.name}\n`))
    assert.ok(locale.includes(`PackageVersion: 0.2.0\n`))
    assert.ok(locale.includes(`ReleaseNotesUrl: ${product.releasesUrl}/tag/v0.2.0\n`))
    assert.ok(locale.includes('ManifestType: defaultLocale\n'))
    assert.equal(renderWingetLocaleManifest({ version: '0.2.0' }), locale)
    const version = renderWingetVersionManifest({ version: '0.2.0' })
    assert.equal(version, renderWingetVersionManifest(input))
    assert.ok(version.includes(`PackageIdentifier: ${WINGET_PACKAGE_ID}\n`))
    assert.ok(version.includes('DefaultLocale: en-US\n'))
  })
})

describe('input validation', () => {
  it('accepts x.y.z versions and rejects anything else', () => {
    assert.equal(normalizeVersion(' 1.2.3 '), '1.2.3')
    for (const bad of ['v1.2.3', '1.2', '1.2.3.4', '1.2.x', '', null]) {
      assert.throws(() => normalizeVersion(bad), /x\.y\.z/)
    }
  })

  it('normalizes SHA-256 and parses checksum files', () => {
    const hash = 'a'.repeat(64)
    assert.equal(normalizeSha256('A'.repeat(64)), hash)
    for (const bad of ['a'.repeat(63), 'g'.repeat(64), '', null]) {
      assert.throws(() => normalizeSha256(bad), /SHA-256/)
    }
    assert.equal(parseChecksumFile(`${hash}  asset.zip\n`), hash)
    assert.equal(parseChecksumFile(`${hash.toUpperCase()} *asset.zip\r\n`), hash)
    assert.throws(() => parseChecksumFile(''), /empty/)
  })

  it('validates release dates and https URLs', () => {
    assert.equal(normalizeReleaseDate('2026-12-24'), '2026-12-24')
    assert.equal(normalizeReleaseDate('2024-02-29'), '2024-02-29')
    for (const bad of ['2026-02-30', '2025-02-29', '2026-1-1']) {
      assert.throws(() => normalizeReleaseDate(bad), /release date/)
    }
    assert.equal(
      normalizeInstallerUrl('https://example.com/InputSplit.zip'),
      'https://example.com/InputSplit.zip',
    )
    for (const bad of ['http://example.com/a.zip', 'https://example.com/a.zip#/x', '']) {
      assert.throws(() => normalizeInstallerUrl(bad), /installer URL/)
    }
  })
})

describe('writeManifests and CLI', () => {
  it('writes all four files under the output root with LF endings', () => {
    const outputRoot = tempDir()
    const releaseInput = { version: '9.9.9', sha256: 'f'.repeat(64), releaseDate: '2026-12-24' }
    const written = writeManifests({ outputRoot, ...releaseInput })
    assert.deepEqual(written, [
      'bucket/inputsplit.json',
      `packaging/winget/${WINGET_PACKAGE_ID}/9.9.9/${WINGET_PACKAGE_ID}.installer.yaml`,
      `packaging/winget/${WINGET_PACKAGE_ID}/9.9.9/${WINGET_PACKAGE_ID}.locale.en-US.yaml`,
      `packaging/winget/${WINGET_PACKAGE_ID}/9.9.9/${WINGET_PACKAGE_ID}.yaml`,
    ])
    for (const file of renderManifests(releaseInput)) {
      const content = readFileSync(join(outputRoot, ...file.path.split('/')), 'utf8')
      assert.equal(content, file.content)
      assert.ok(!content.includes('\r'))
    }
  })

  it('writes manifests from a checksum file through the CLI', () => {
    const outputRoot = tempDir()
    const hash = 'a1b2c3d4'.repeat(8)
    const checksumFile = join(outputRoot, `${product.name}-Desktop-0.3.0-${product.desktopRuntime}.zip.sha256`)
    writeFileSync(checksumFile, `${hash}  ${product.name}-Desktop-0.3.0-${product.desktopRuntime}.zip\n`, 'utf8')
    const result = spawnSync(
      process.execPath,
      [scriptPath, '--version', '0.3.0', '--checksum-file', checksumFile, '--date', '2026-12-24', '--output', outputRoot],
      { encoding: 'utf8' },
    )
    assert.equal(result.status, 0)
    assert.match(result.stdout, /wrote bucket\/inputsplit\.json/)
    const scoop = JSON.parse(readFileSync(join(outputRoot, 'bucket', 'inputsplit.json'), 'utf8'))
    assert.equal(scoop.version, '0.3.0')
    assert.equal(scoop.architecture['64bit'].hash, hash)
    assert.equal(
      scoop.architecture['64bit'].url,
      `${product.releasesUrl}/download/v0.3.0/${product.name}-Desktop-0.3.0-${product.desktopRuntime}.zip`,
    )
    const installer = readFileSync(
      join(outputRoot, 'packaging', 'winget', WINGET_PACKAGE_ID, '0.3.0', `${WINGET_PACKAGE_ID}.installer.yaml`),
      'utf8',
    )
    assert.ok(installer.includes(`InstallerSha256: ${hash.toUpperCase()}\n`))
    assert.ok(installer.includes('ReleaseDate: 2026-12-24\n'))
  })

  it('exits non-zero on missing or invalid arguments', () => {
    const missing = spawnSync(process.execPath, [scriptPath, '--version', '0.3.0'], { encoding: 'utf8' })
    assert.equal(missing.status, 1)
    assert.match(missing.stderr, /--sha256 or --checksum-file is required/)
    const bad = spawnSync(
      process.execPath,
      [scriptPath, '--version', '0.3.0', '--sha256', 'xyz', '--output', tempDir()],
      { encoding: 'utf8' },
    )
    assert.equal(bad.status, 1)
    assert.match(bad.stderr, /SHA-256/)
  })
})
