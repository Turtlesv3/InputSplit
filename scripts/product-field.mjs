// Prints one product.json field (or computed field) for scripts and workflows.
// Usage: node scripts/product-field.mjs <field> [args...]
//   node scripts/product-field.mjs desktopAssetName 1.2.3
import { loadProduct } from './product.mjs'

const [field, ...args] = process.argv.slice(2)
if (!field) {
  console.error('usage: node scripts/product-field.mjs <field> [args...]')
  process.exit(1)
}
const product = loadProduct()
const value = product[field]
const resolved = typeof value === 'function' ? value(...args) : value
if (resolved === undefined || resolved === null) {
  console.error(`product-field: unknown field "${field}"`)
  process.exit(1)
}
process.stdout.write(String(resolved))
