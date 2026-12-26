import { spawnSync } from 'node:child_process'
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { afterEach, describe, expect, it } from 'vitest'
import {
  defaultInstallerUrl,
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

const repoRoot = resolve(import.meta.dirname, '..')
const scriptPath = resolve(import.meta.dirname, 'release-manifests.mjs')
const tempDirs = []

function tempDir() {
  const dir = mkdtempSync(join(tmpdir(), 'inputsplit-manifests-'))
  tempDirs.push(dir)
  return dir
}

function readRepoFile(relativePath) {
  return readFileSync(join(repoRoot, relativePath), 'utf8').replace(/\r\n/g, '\n')
}

afterEach(() => {
  while (tempDirs.length > 0) rmSync(tempDirs.pop(), { recursive: true, force: true })
})

const recorded = {
  version: '0.1.10',
  sha256: '699c78d8b2d80322a13359d9760134f2b5f03170426a2addd0118967ffcd2ab3',
  installerUrl: 'https://github.com/narkotrxll/InputSplit/releases/download/v0.1.10/InputSplit.exe',
  releaseDate: '2026-10-14',
}

describe('parity with the recorded 0.1.10 manifests', () => {
  it('reproduces bucket/inputsplit.json byte for byte (LF)', () => {
    expect(renderScoopManifest(recorded)).toBe(readRepoFile('bucket/inputsplit.json'))
  })

  it('reproduces the three winget 0.1.10 YAML files byte for byte (LF)', () => {
    const files = renderManifests(recorded)
    const expected = {
      'packaging/winget/narkotrxll.InputSplit/0.1.10/narkotrxll.InputSplit.installer.yaml':
        'packaging/winget/narkotrxll.InputSplit/0.1.10/narkotrxll.InputSplit.installer.yaml',
      'packaging/winget/narkotrxll.InputSplit/0.1.10/narkotrxll.InputSplit.locale.en-US.yaml':
        'packaging/winget/narkotrxll.InputSplit/0.1.10/narkotrxll.InputSplit.locale.en-US.yaml',
      'packaging/winget/narkotrxll.InputSplit/0.1.10/narkotrxll.InputSplit.yaml':
        'packaging/winget/narkotrxll.InputSplit/0.1.10/narkotrxll.InputSplit.yaml',
    }
    for (const file of files) {
      if (file.path in expected) expect(file.content).toBe(readRepoFile(expected[file.path]))
    }
    expect(files.map((file) => file.path)).toEqual([
      'bucket/inputsplit.json',
      ...Object.keys(expected),
    ])
  })
})

describe('manifest rendering for a new release', () => {
  const input = {
    version: '0.2.0',
    sha256: 'ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789',
    installerUrl:
      'https://github.com/narkotrxll/InputSplit/releases/download/v0.2.0/InputSplit.exe',
    releaseDate: '2026-12-24',
    description: 'Custom description with "quotes" and a backslash \\',
  }

  it('writes the Scoop manifest with the existing schema and autoupdate placeholders', () => {
    const manifest = scoopManifest(input)
    expect(manifest).toMatchObject({
      version: '0.2.0',
      description: input.description,
      homepage: 'https://github.com/narkotrxll/InputSplit',
      license: 'MIT',
      architecture: {
        '64bit': {
          url: `${input.installerUrl}#/setup.exe`,
          hash: input.sha256.toLowerCase(),
        },
      },
      installer: { file: 'setup.exe', args: ['/S', '/D=$dir'] },
      uninstaller: { file: 'Uninstall InputSplit.exe', args: ['/S', '_?=$dir'] },
      checkver: { github: 'https://github.com/narkotrxll/InputSplit' },
      autoupdate: {
        architecture: {
          '64bit': {
            url: 'https://github.com/narkotrxll/InputSplit/releases/download/v$version/InputSplit.exe#/setup.exe',
            hash: { url: '$url.sha256' },
          },
        },
      },
    })
    const text = renderScoopManifest(input)
    expect(JSON.parse(text)).toEqual(manifest)
    expect(text).toContain('"args": ["/S", "/D=$dir"]')
    expect(text.endsWith('\n')).toBe(true)
    expect(text).not.toContain('\r')
  })

  it('writes the winget installer manifest with an uppercase SHA-256', () => {
    const text = renderWingetInstallerManifest(input)
    expect(text).toContain('PackageVersion: 0.2.0\n')
    expect(text).toContain(`ReleaseDate: 2026-12-24\n`)
    expect(text).toContain(`InstallerUrl: ${input.installerUrl}\n`)
    expect(text).toContain(`InstallerSha256: ${input.sha256}\n`)
    expect(text).toContain('ManifestVersion: 1.28.0\n')
    expect(text).not.toContain('\r')
  })

  it('writes the winget locale and version manifests', () => {
    const locale = renderWingetLocaleManifest(input)
    expect(locale).toContain('PackageVersion: 0.2.0\n')
    expect(locale).toContain(
      'ReleaseNotesUrl: https://github.com/narkotrxll/InputSplit/releases/tag/v0.2.0\n',
    )
    expect(locale).toContain('ManifestType: defaultLocale\n')
    expect(renderWingetLocaleManifest({ version: '0.2.0' })).toBe(locale)
    const version = renderWingetVersionManifest({ version: '0.2.0' })
    expect(version).toBe(renderWingetVersionManifest(input))
    expect(version).toContain('PackageVersion: 0.2.0\n')
    expect(version).toContain('DefaultLocale: en-US\n')
    expect(version).toContain('ManifestType: version\n')
  })

  it('defaults the installer URL from the version', () => {
    expect(defaultInstallerUrl('0.2.0')).toBe(
      'https://github.com/narkotrxll/InputSplit/releases/download/v0.2.0/InputSplit.exe',
    )
    const files = renderManifests({ ...input, installerUrl: undefined })
    expect(files[0].content).toContain(
      'https://github.com/narkotrxll/InputSplit/releases/download/v0.2.0/InputSplit.exe#/setup.exe',
    )
  })
})

describe('input validation', () => {
  it('accepts x.y.z versions and rejects anything else', () => {
    expect(normalizeVersion(' 1.2.3 ')).toBe('1.2.3')
    for (const bad of ['v1.2.3', '1.2', '1.2.3.4', '1.2.x', '', null]) {
      expect(() => normalizeVersion(bad)).toThrow(/x\.y\.z/)
    }
  })

  it('normalizes SHA-256 to lowercase hex and rejects malformed values', () => {
    expect(normalizeSha256('A'.repeat(64))).toBe('a'.repeat(64))
    for (const bad of ['a'.repeat(63), 'g'.repeat(64), '', null]) {
      expect(() => normalizeSha256(bad)).toThrow(/SHA-256/)
    }
  })

  it('parses sha256sum output with text or binary markers', () => {
    const hash = '0123456789abcdef'.repeat(4)
    expect(parseChecksumFile(`${hash}  InputSplit.exe\n`)).toBe(hash)
    expect(parseChecksumFile(`${hash.toUpperCase()} *InputSplit.exe\r\n`)).toBe(hash)
    expect(parseChecksumFile(`\n  ${hash}  InputSplit.exe\n`)).toBe(hash)
    expect(() => parseChecksumFile('')).toThrow(/empty/)
    expect(() => parseChecksumFile('not-a-hash  InputSplit.exe')).toThrow(/SHA-256/)
  })

  it('validates release dates as real YYYY-MM-DD calendar dates', () => {
    expect(normalizeReleaseDate('2026-12-24')).toBe('2026-12-24')
    expect(normalizeReleaseDate('2024-02-29')).toBe('2024-02-29')
    for (const bad of ['2026-02-30', '2025-02-29', '2026-13-01', '2026-1-1', '24-12-2026']) {
      expect(() => normalizeReleaseDate(bad)).toThrow(/release date/)
    }
  })

  it('requires an https installer URL without a fragment', () => {
    expect(normalizeInstallerUrl('https://example.com/InputSplit.exe')).toBe(
      'https://example.com/InputSplit.exe',
    )
    for (const bad of [
      'http://example.com/InputSplit.exe',
      'https://example.com/InputSplit.exe#/setup.exe',
      'https://example.com/a b.exe',
      '',
    ]) {
      expect(() => normalizeInstallerUrl(bad)).toThrow(/installer URL/)
    }
  })
})

describe('writeManifests', () => {
  it('writes all four files under the output root with LF endings', () => {
    const outputRoot = tempDir()
    const input = {
      version: '9.9.9',
      sha256: 'f'.repeat(64),
      installerUrl: 'https://example.com/InputSplit.exe',
      releaseDate: '2026-12-24',
    }
    const written = writeManifests({ outputRoot, ...input })
    expect(written).toEqual([
      'bucket/inputsplit.json',
      'packaging/winget/narkotrxll.InputSplit/9.9.9/narkotrxll.InputSplit.installer.yaml',
      'packaging/winget/narkotrxll.InputSplit/9.9.9/narkotrxll.InputSplit.locale.en-US.yaml',
      'packaging/winget/narkotrxll.InputSplit/9.9.9/narkotrxll.InputSplit.yaml',
    ])
    for (const file of renderManifests(input)) {
      const content = readFileSync(join(outputRoot, ...file.path.split('/')), 'utf8')
      expect(content).toBe(file.content)
      expect(content).not.toContain('\r')
    }
    // Running again overwrites in place.
    expect(writeManifests({ outputRoot, ...input })).toEqual(written)
  })
})

describe('CLI', () => {
  it('writes manifests from a checksum file into the output root', () => {
    const outputRoot = tempDir()
    const checksumFile = join(outputRoot, 'InputSplit.exe.sha256')
    const hash = 'a1b2c3d4'.repeat(8)
    writeFileSync(checksumFile, `${hash} *InputSplit.exe\n`, 'utf8')
    const result = spawnSync(
      process.execPath,
      [
        scriptPath,
        '--version',
        '0.3.0',
        '--checksum-file',
        checksumFile,
        '--date',
        '2026-12-24',
        '--output',
        outputRoot,
      ],
      { encoding: 'utf8' },
    )
    expect(result.status).toBe(0)
    expect(result.stdout).toContain('wrote bucket/inputsplit.json')
    const scoop = JSON.parse(readFileSync(join(outputRoot, 'bucket', 'inputsplit.json'), 'utf8'))
    expect(scoop.version).toBe('0.3.0')
    expect(scoop.architecture['64bit'].hash).toBe(hash)
    expect(scoop.architecture['64bit'].url).toBe(
      'https://github.com/narkotrxll/InputSplit/releases/download/v0.3.0/InputSplit.exe#/setup.exe',
    )
    const installer = readFileSync(
      join(
        outputRoot,
        'packaging',
        'winget',
        'narkotrxll.InputSplit',
        '0.3.0',
        'narkotrxll.InputSplit.installer.yaml',
      ),
      'utf8',
    )
    expect(installer).toContain(`InstallerSha256: ${hash.toUpperCase()}\n`)
    expect(installer).toContain('ReleaseDate: 2026-12-24\n')
  })

  it('exits non-zero on missing or invalid arguments', () => {
    const missing = spawnSync(process.execPath, [scriptPath, '--version', '0.3.0'], {
      encoding: 'utf8',
    })
    expect(missing.status).toBe(1)
    expect(missing.stderr).toContain('--sha256 or --checksum-file is required')
    const bad = spawnSync(
      process.execPath,
      [scriptPath, '--version', '0.3.0', '--sha256', 'xyz', '--output', tempDir()],
      { encoding: 'utf8' },
    )
    expect(bad.status).toBe(1)
    expect(bad.stderr).toContain('SHA-256')
  })
})
