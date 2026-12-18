// Checks the seeded catalog from outside the database:
//   node scripts/verify-catalog.mjs [--fe ../se310-thesis-FE] [--api http://localhost:8082/api]
// 1. every image in mongo-init/mock-data/catalog.json exists in the front end's public/ folder;
// 2. with --api, the public endpoints serve the catalog (category groups, facets, colour filter,
//    compare-at prices, per-colour swatch images).
import { readFileSync, existsSync, statSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const repo = resolve(dirname(fileURLToPath(import.meta.url)), '..')
const arg = (name, fallback) => {
  const i = process.argv.indexOf(name)
  return i > 0 ? process.argv[i + 1] : fallback
}
const fe = resolve(repo, arg('--fe', '../se310-thesis-FE'))
const api = arg('--api', null)
const catalog = JSON.parse(readFileSync(join(repo, 'mongo-init/mock-data/catalog.json'), 'utf8'))

let checks = 0
function check(ok, message) {
  if (!ok) throw new Error(`[verify-catalog] ${message}`)
  checks++
}

// 1. Images on disk.
for (const product of catalog.products) {
  for (const color of product.colors) {
    check(color.images.length > 0, `${product.code} ${color.colorSlug} has no image`)
    for (const url of color.images) {
      const file = join(fe, 'public', url)
      check(existsSync(file) && statSync(file).size > 1000, `Missing image ${url} (${product.code})`)
    }
  }
}

// 2. Public API.
async function get(path) {
  const response = await fetch(api + path)
  check(response.ok, `GET ${path} returned ${response.status}`)
  return response.json()
}
if (api) {
  const categories = await get('/categories')
  const bySlug = Object.fromEntries(categories.map((c) => [c.slug, c]))
  for (const c of catalog.dictionaries.categories) {
    check(bySlug[c.slug]?.group === c.group, `Category ${c.slug} missing or wrong group`)
  }

  const facets = await get('/catalog/facets?category=ao-thun')
  check(facets.sizes.every((s) => s.sizeGroup === 'clothing'), 'T-shirt facets list non-clothing sizes')
  check(facets.colors.length > 1 && facets.priceMin > 0, 'T-shirt facets have no colours or prices')
  const socks = await get('/catalog/facets?category=tat')
  check(socks.sizes.some((s) => s.sizeGroup === 'socks'), 'Sock facets have no sock sizes')

  const navy = await get('/products?color=xanh-navy&pageSize=48')
  check(navy.totalCount > 0, 'Colour filter xanh-navy returned nothing')
  for (const item of navy.items) {
    const swatch = item.colors.find((c) => c.slug === 'xanh-navy')
    check(swatch, `${item.slug} does not sell xanh-navy`)
    // A navy photo, when the product has one, must open the card.
    check(!swatch.imageUrl || item.image?.colorId === swatch.colorId, `${item.slug} card image is not navy under the navy filter`)
  }

  const first = catalog.products.find((p) => p.compareAtPrice)
  const listed = await get(`/products?q=${encodeURIComponent(first.name)}&pageSize=12`)
  const item = listed.items.find((i) => i.slug === first.slug)
  check(item, `${first.slug} not found by name`)
  check(item.compareAtPrice === first.compareAtPrice && item.discountPercent > 0, `${first.slug} has no compare-at price`)
  check(item.colors.every((c) => c.imageUrl), `${first.slug} has a swatch without image`)
  const detail = await get(`/products/slug/${first.slug}`)
  check(detail.compareAtPrice === first.compareAtPrice, `${first.slug} detail has no compare-at price`)

  const structured = catalog.products.find((p) => p.code === 'PL05')
  check(structured, 'PL05 search fixture is missing')
  const attributeQuery = `linen xanh-la 3XL casual`
  const attributeResults = await get(`/products?q=${encodeURIComponent(attributeQuery)}&pageSize=48`)
  check(attributeResults.items.some((i) => i.slug === structured.slug),
    `${structured.slug} not found by material, colour, size and occasion terms`)
  const attributeFacets = await get(`/catalog/facets?q=${encodeURIComponent(attributeQuery)}`)
  check(attributeFacets.productCount > 0 && attributeFacets.sizes.some((s) => s.name === '3XL'),
    'Search facets do not include products found through catalog attributes')

  const materialOnly = catalog.products.find((p) => {
    const material = catalog.dictionaries.materials.find((m) => m.slug === p.material)
    return material && !`${p.name} ${p.description}`.toLowerCase().includes(material.slug)
  })
  check(materialOnly, 'No product fixture found for material-only search')
  const material = catalog.dictionaries.materials.find((m) => m.slug === materialOnly.material)
  const materialResults = await get(`/products?q=${encodeURIComponent(material.slug)}&pageSize=48`)
  check(materialResults.items.some((i) => i.slug === materialOnly.slug),
    `${materialOnly.slug} not found by material metadata (${material.name})`)
}

console.log(JSON.stringify({ verifyCatalog: 'ok', checks, products: catalog.products.length, api: api ?? 'skipped' }))
