// Reads the repository root product.json and derives the URLs and asset names used by
// scripts, workflows and the website. Node, CMake and .NET all consume the same file.
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'

export const repoRoot = resolve(import.meta.dirname, '..')

const REQUIRED_FIELDS = [
  'name',
  'id',
  'version',
  'runtime',
  'description',
  'author',
  'repository',
  'license',
  'copyright',
  'donateUrl',
  'defaultEmergencyHotkey',
  'installDirName',
  'uninstallGuid',
  'helperExe',
  'padExe',
  'hookDll64',
  'hookDll32',
  'nativeFiles',
]

export function loadProduct(root = repoRoot) {
  const raw = JSON.parse(readFileSync(resolve(root, 'product.json'), 'utf8'))
  for (const field of REQUIRED_FIELDS) {
    if (raw[field] === undefined) throw new Error(`product.json is missing "${field}"`)
  }
  if (!/^\d+\.\d+\.\d+$/.test(String(raw.version))) {
    throw new Error(`product.json version "${raw.version}" is not x.y.z`)
  }
  const [owner, repositoryName] = String(raw.repository).split('/')
  if (!owner || !repositoryName) throw new Error('product.json repository must be owner/repo')
  const repositoryUrl = `https://github.com/${raw.repository}`
  const pagesUrl = `https://${owner.toLowerCase()}.github.io/${repositoryName}/`
  const recorded = [raw.helperExe, raw.padExe, raw.hookDll64, raw.hookDll32]
  const listed = [...raw.nativeFiles]
  if (
    recorded.length !== listed.length ||
    recorded.some((file, index) => listed[index] !== file)
  ) {
    throw new Error('product.json nativeFiles must match helperExe, padExe, hookDll64, hookDll32')
  }
  return {
    ...raw,
    owner,
    repositoryName,
    repositoryUrl,
    pagesUrl,
    issuesUrl: `${repositoryUrl}/issues`,
    licenseUrl: `${repositoryUrl}/blob/main/LICENSE`,
    docsUrl: `${repositoryUrl}/tree/main/docs`,
    releasesUrl: `${repositoryUrl}/releases`,
    latestReleaseUrl: `${repositoryUrl}/releases/latest`,
    releasesApiUrl: `https://api.github.com/repos/${raw.repository}/releases/latest`,
    appUserModelId: `io.github.${owner.toLowerCase()}.${raw.id.toLowerCase()}`,
    appExeName: `${raw.name}.exe`,
    desktopRuntime: raw.runtime,
    desktopAssetName(version = raw.version) {
      return `${raw.name}-Desktop-${version}-${raw.runtime}.zip`
    },
    desktopChecksumName(version = raw.version) {
      return `${this.desktopAssetName(version)}.sha256`
    },
  }
}

export function updateProductVersion(version, root = repoRoot) {
  if (!/^\d+\.\d+\.\d+$/.test(version)) throw new Error(`version "${version}" is not x.y.z`)
  const path = resolve(root, 'product.json')
  const raw = JSON.parse(readFileSync(path, 'utf8'))
  raw.version = version
  return `${JSON.stringify(raw, null, 2)}\n`
}
