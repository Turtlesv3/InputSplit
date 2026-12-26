// Keeps the static website links aligned with product.json (repository, GitHub Pages URL,
// release links and winget package id). Run with --check to verify without writing.
import { readdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join, relative, resolve } from 'node:path'
import { loadProduct, repoRoot } from './product.mjs'

const TEXT_EXTENSIONS = new Set(['.html', '.xml', '.json', '.webmanifest', '.js', '.css'])

function escapeRegex(text) {
  return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
}

/** Rewrites repository, Pages and winget references in one site text to match product. */
export function applyProductMeta(text, product) {
  let output = text
  const repoName = escapeRegex(product.repositoryName)
  output = output.replace(
    new RegExp(`https://github\\.com/[A-Za-z0-9_.-]+/${repoName}(?=[/"'\\s?#<]|$)`, 'gi'),
    product.repositoryUrl,
  )
  output = output.replace(
    new RegExp(`https://[A-Za-z0-9_.-]+\\.github\\.io/${repoName}(?=[/"'\\s?#<]|$)`, 'gi'),
    product.pagesUrl.replace(/\/$/, ''),
  )
  const wingetId = `${product.owner}.${product.name}`
  output = output.replace(/winget install [A-Za-z0-9_.-]+/g, `winget install ${wingetId}`)
  return output
}

export function listSiteFiles(root = repoRoot) {
  const siteRoot = join(root, 'site')
  const files = []
  const walk = (dir) => {
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      const full = join(dir, entry.name)
      if (entry.isDirectory()) walk(full)
      else if (TEXT_EXTENSIONS.has(entry.name.slice(entry.name.lastIndexOf('.')))) files.push(full)
    }
  }
  walk(siteRoot)
  return files.sort()
}

export function syncSite({ root = repoRoot, write = true } = {}) {
  const product = loadProduct(root)
  const changed = []
  for (const file of listSiteFiles(root)) {
    const before = readFileSync(file, 'utf8')
    const after = applyProductMeta(before, product)
    if (after !== before) {
      changed.push(relative(root, file).replace(/\\/g, '/'))
      if (write) writeFileSync(file, after, 'utf8')
    }
  }
  return changed
}

const isMain =
  Boolean(process.argv[1]) && resolve(process.argv[1]) === resolve(import.meta.filename)
if (isMain) {
  const check = process.argv.includes('--check')
  const changed = syncSite({ write: !check })
  if (check) {
    if (changed.length > 0) {
      console.error(`site-meta: out of sync with product.json: ${changed.join(', ')}`)
      process.exitCode = 1
    } else {
      console.log('site-meta: site links match product.json')
    }
  } else {
    for (const file of changed) console.log(`updated ${file}`)
    if (changed.length === 0) console.log('site-meta: already up to date')
  }
}
