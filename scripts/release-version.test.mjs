import { spawnSync } from 'node:child_process'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'
import { nextVersion } from './release-version.mjs'

const script = resolve(import.meta.dirname, 'release-version.mjs')

describe('nextVersion', () => {
  it('starts at package.json when no tag exists', () => {
    expect(nextVersion('0.1.0', [])).toBe('0.1.0')
  })

  it('counts up from the highest tag on the package.json line', () => {
    expect(nextVersion('0.1.0', ['v0.1.0', 'v0.1.1'])).toBe('0.1.2')
    expect(nextVersion('0.1.5', ['v0.1.2'])).toBe('0.1.5')
  })

  it('starts a new line at the version in package.json', () => {
    expect(nextVersion('0.2.0', ['v0.1.29'])).toBe('0.2.0')
  })

  it('never picks a version at or below a tag from a higher line', () => {
    expect(nextVersion('0.1.0', ['v0.1.29', 'v0.2.0'])).toBe('0.2.1')
    expect(nextVersion('0.1.2', ['v0.3.4'])).toBe('0.3.5')
  })

  it('ignores tags that are not vX.Y.Z and trims line endings', () => {
    const tags = ['v0.1.2\r', 'v0.2.0-rc.1', 'release-2026', '', 'v0.1.3']
    expect(nextVersion('0.1.0', tags)).toBe('0.1.4')
  })

  it('rejects a package.json version that is not x.y.z', () => {
    expect(() => nextVersion('0.1', [])).toThrow(/not x\.y\.z/)
  })
})

describe('release-version CLI', () => {
  it('prints the next version for the stdin tag list', () => {
    const result = spawnSync(process.execPath, [script], {
      input: 'v0.1.0\nv0.1.1\n',
      encoding: 'utf8',
    })
    expect(result.status).toBe(0)
    expect(result.stdout).toBe('0.1.2')
  })
})
