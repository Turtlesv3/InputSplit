import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, it } from 'node:test'
import { loadProduct, repoRoot } from './product.mjs'

describe('product.json metadata', () => {
  it('loads required identity, URLs and native file names', () => {
    const product = loadProduct()
    assert.ok(product.name)
    assert.ok(product.id)
    assert.match(product.version, /^\d+\.\d+\.\d+$/)
    assert.equal(product.repositoryUrl, `https://github.com/${product.repository}`)
    assert.equal(product.issuesUrl, `${product.repositoryUrl}/issues`)
    assert.equal(product.releasesApiUrl, `https://api.github.com/repos/${product.repository}/releases/latest`)
    assert.equal(product.pagesUrl, `https://${product.owner.toLowerCase()}.github.io/${product.repositoryName}/`)
    assert.equal(product.desktopAssetName('1.2.3'), `${product.name}-Desktop-1.2.3-${product.desktopRuntime}.zip`)
    assert.equal(product.desktopChecksumName('1.2.3'), `${product.name}-Desktop-1.2.3-${product.desktopRuntime}.zip.sha256`)
    assert.equal(product.appUserModelId, `io.github.${product.owner.toLowerCase()}.${product.id.toLowerCase()}`)
    assert.equal(product.appExeName, `${product.name}.exe`)
    assert.equal(product.desktopAssetName('1.2.3'), `${product.name}-Desktop-1.2.3-${product.desktopRuntime}.zip`)
  })

  it('keeps explicit native names and nativeFiles in sync', () => {
    const raw = JSON.parse(readFileSync(resolve(repoRoot, 'product.json'), 'utf8'))
    assert.deepEqual(
      [raw.helperExe, raw.padExe, raw.hookDll64, raw.hookDll32],
      raw.nativeFiles,
    )
  })
})
