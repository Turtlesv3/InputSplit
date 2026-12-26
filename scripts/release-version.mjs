// Picks the version for an automatic release from main.
//
// The major.minor line comes from package.json; the patch number counts up from the existing
// `v<major>.<minor>.*` tags. So with package.json at 0.1.0 the releases are v0.1.0, v0.1.1,
// v0.1.2, ... and bumping package.json to 0.2.0 starts a new line at v0.2.0. The result is
// never behind the highest existing vX.Y.Z tag: a manual v0.2.0 tag while package.json still
// says 0.1.0 makes the next release 0.2.1 instead of an older 0.1.x.
//
// Usage: git tag --list 'v*' | node scripts/release-version.mjs   -> prints e.g. 0.1.3
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { pathToFileURL } from 'node:url'

function compare(a, b) {
  for (let i = 0; i < 3; i += 1) {
    if (a[i] !== b[i]) return a[i] - b[i]
  }
  return 0
}

export function nextVersion(packageVersion, tags) {
  const match = /^(\d+)\.(\d+)\.(\d+)$/.exec(packageVersion)
  if (!match) throw new Error(`package.json version "${packageVersion}" is not x.y.z`)
  const [, major, minor, patch] = match.map(Number)
  const line = new RegExp(`^v${major}\\.${minor}\\.(\\d+)$`)
  const taken = tags.map((tag) => line.exec(tag.trim())).filter(Boolean)
  const current = [major, minor, patch]
  if (taken.length > 0) {
    current[2] = Math.max(Math.max(...taken.map((m) => Number(m[1]))) + 1, patch)
  }
  let highest = null
  for (const tag of tags) {
    const parsed = /^v(\d+)\.(\d+)\.(\d+)$/.exec(tag.trim())
    if (!parsed) continue
    const candidate = [Number(parsed[1]), Number(parsed[2]), Number(parsed[3])]
    if (highest === null || compare(candidate, highest) > 0) highest = candidate
  }
  if (highest !== null) {
    const next = [highest[0], highest[1], highest[2] + 1]
    if (compare(next, current) > 0) return next.join('.')
  }
  return current.join('.')
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  const pkg = JSON.parse(readFileSync(resolve(import.meta.dirname, '..', 'package.json'), 'utf8'))
  const tags = readFileSync(0, 'utf8').split('\n').filter(Boolean)
  process.stdout.write(nextVersion(pkg.version, tags))
}
