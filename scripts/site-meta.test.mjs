import assert from 'node:assert/strict'
import { describe, it } from 'node:test'
import { loadProduct } from './product.mjs'
import { applyProductMeta, syncSite } from './site-meta.mjs'

describe('site metadata sync', () => {
  it('rewrites repository, Pages and winget references from product.json', () => {
    const product = loadProduct()
    const input =
      `<a href="https://github.com/oldowner/${product.repositoryName}/issues">x</a>` +
      `<link href="https://oldowner.github.io/${product.repositoryName}/ru/" />` +
      '<code>winget install oldowner.OldName</code>'
    const output = applyProductMeta(input, product)
    assert.ok(output.includes(`${product.repositoryUrl}/issues`))
    assert.ok(
      output.includes(`${product.pagesUrl.replace(/\/$/, '')}/ru/`),
    )
    assert.ok(output.includes(`winget install ${product.owner}.${product.name}`))
    assert.ok(!output.includes('oldowner'))
  })

  it('keeps the checked-in site in sync with product.json', () => {
    assert.deepEqual(syncSite({ write: false }), [])
  })
})
