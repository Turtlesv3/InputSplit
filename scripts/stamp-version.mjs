// Stamps the release version into product.json before the release build.
// Usage: node scripts/stamp-version.mjs <x.y.z> [--root <repo root>]
import { readFileSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { repoRoot, updateProductVersion } from './product.mjs'

function main(argv) {
  const version = argv.find((arg) => !arg.startsWith('--'))
  const rootIndex = argv.indexOf('--root')
  const root = rootIndex >= 0 ? resolve(argv[rootIndex + 1] ?? '.') : repoRoot
  if (!version) throw new Error('version is required')
  const path = resolve(root, 'product.json')
  JSON.parse(readFileSync(path, 'utf8'))
  writeFileSync(path, updateProductVersion(version, root), 'utf8')
  console.log(`stamped product.json with ${version}`)
}

try {
  main(process.argv.slice(2))
} catch (error) {
  console.error(`stamp-version: ${error instanceof Error ? error.message : String(error)}`)
  process.exitCode = 1
}
