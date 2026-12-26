import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { resolve } from 'node:path'
import { describe, it } from 'node:test'
import { loadProduct } from './product.mjs'
import { nextVersion } from './release-version.mjs'

const script = resolve(import.meta.dirname, 'release-version.mjs')

describe('nextVersion', () => {
  it('starts at product.json when no tag exists', () => {
    assert.equal(nextVersion('0.1.0', []), '0.1.0')
  })

  it('counts up from the highest tag on the product.json line', () => {
    assert.equal(nextVersion('0.1.0', ['v0.1.0', 'v0.1.1']), '0.1.2')
    assert.equal(nextVersion('0.1.5', ['v0.1.2']), '0.1.5')
  })

  it('starts a new line at the version in product.json', () => {
    assert.equal(nextVersion('0.2.0', ['v0.1.29']), '0.2.0')
  })

  it('never picks a version at or below a tag from a higher line', () => {
    assert.equal(nextVersion('0.1.0', ['v0.1.29', 'v0.2.0']), '0.2.1')
    assert.equal(nextVersion('0.1.2', ['v0.3.4']), '0.3.5')
  })

  it('ignores tags that are not vX.Y.Z and trims line endings', () => {
    const tags = ['v0.1.2\r', 'v0.2.0-rc.1', 'release-2026', '', 'v0.1.3']
    assert.equal(nextVersion('0.1.0', tags), '0.1.4')
  })

  it('rejects a product.json version that is not x.y.z', () => {
    assert.throws(() => nextVersion('0.1', []), /not x\.y\.z/)
  })
})

describe('release-version CLI', () => {
  it('prints the next version for the stdin tag list', () => {
    const product = loadProduct()
    const tags = ['v0.1.0', 'v0.1.1']
    const result = spawnSync(process.execPath, [script], {
      input: tags.join('\n') + '\n',
      encoding: 'utf8',
    })
    assert.equal(result.status, 0)
    assert.equal(result.stdout, nextVersion(product.version, tags))
  })
})
