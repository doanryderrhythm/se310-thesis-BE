// Builds mongo-init/mock-data/catalog.json (+ catalog-sources.json) from scripts/catalog-picks.json.
// Manual refresh only: database resets read the checked-in catalog.json and never touch the network.
// Usage: node scripts/import-catalog.mjs [--force-images]
import fs from 'node:fs/promises'
import { existsSync } from 'node:fs'
import path from 'node:path'

const root = path.resolve(import.meta.dirname, '..')
const frontendPublic = path.resolve(root, '../se310-thesis-FE/public')
const imageDirectory = path.join(frontendPublic, 'images/seed-catalog')
const forceImages = process.argv.includes('--force-images')
const picks = JSON.parse(await fs.readFile(path.join(root, 'scripts/catalog-picks.json'), 'utf8'))
const dict = picks.dictionaries
const IMAGES_PER_COLOR = 2
const MAX_COLORS = 3
const USER_AGENT = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131 Safari/537.36'

// Same folding as the API (Common/Text.Fold): lower case, no accents, single spaces.
export const fold = (value) => value.trim().toLowerCase().replace(/đ/g, 'd').normalize('NFD')
  .replace(/[\u0300-\u036f]/g, '').replace(/\s+/g, ' ').trim()
const slugify = (value) => fold(value).replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '')
const roundPrice = (value) => Math.round(Number(value) / 1000) * 1000
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms))

const categoryBySlug = new Map(dict.categories.map((c) => [c.slug, c]))
const colorBySlug = new Map(dict.colors.map((c) => [c.slug, c]))
const sizeNames = dict.sizes.map((s) => s.name)
const materialBySlug = new Map(dict.materials.map((m) => [m.slug, m]))
const occasionBySlug = new Map(dict.occasions.map((o) => [o.slug, o]))

// Source colour name (folded) -> canonical colour slug. First match wins, so specific rules go first.
const colorRules = [
  [/^den/, 'den'], [/^trang phoi/, 'trang'], [/^trang/, 'trang'], [/kem/, 'kem'],
  [/^be( xam)?( v2)?$|^be kaki|^be nhat/, 'be'],
  [/xam (nhat|sang|tro|melange)|^light gray/, 'xam-nhat'],
  [/xam (dam|den|than)|dark gray|castlerock|forest night/, 'xam-dam'],
  [/xam navy|navy|xanh den|dark blue|black iris|blue night|midnight|bong dem|darkslate|twilight/, 'xanh-navy'],
  [/^xam|xam xanh|xanh xam|ghi/, 'xam'],
  [/xanh (dam|garment)/, 'xanh-jean-dam'], [/xanh (sang|nhat|wash)/, 'xanh-jean-nhat'],
  [/reu|laurel|kalamata/, 'xanh-reu'],
  [/xanh la dam|evergreen|hunter|nephrite/, 'xanh-la-dam'], [/xanh la|botanical/, 'xanh-la'],
  [/xanh ngoc|aqua|mosaic/, 'xanh-ngoc'],
  [/xanh (duong|blue|french|indigo|poseidon|colony|crystal|forever)|^xanh$/, 'xanh-duong'],
  [/nau dam|chocolate|ganache/, 'nau-dam'], [/nau|cappuccino|coffee/, 'nau'],
  [/do (dam|apple)|zifandel|dahlia/, 'do-do'], [/^do/, 'do'],
  [/hong/, 'hong'], [/cam/, 'cam'], [/vang/, 'vang'], [/tim/, 'tim'], [/phoi mau|free color/, 'nhieu-mau'],
]
function canonicalColor(sourceName, overrides = {}, categorySlug = '') {
  if (overrides[sourceName]) return overrides[sourceName]
  const folded = fold(sourceName)
  const rule = colorRules.find(([pattern]) => pattern.test(folded))
  if (!rule) throw new Error(`Unknown source colour "${sourceName}" - add a rule or an override`)
  // Denim shades only make sense for jeans; elsewhere "dark/light blue" is navy / light blue.
  if (categorySlug !== 'quan-jean' && rule[1] === 'xanh-jean-dam') return 'xanh-navy'
  if (categorySlug !== 'quan-jean' && rule[1] === 'xanh-jean-nhat') return 'xanh-duong-nhat'
  return rule[1]
}

// Waist sizes map to letter sizes by the source's own height/weight rows (29 = 155-160 cm like S).
const waistToLetter = { 29: 'S', 30: 'M', 31: 'L', 32: 'XL', 33: '2XL', 34: '3XL' }
function canonicalSize(sourceName) {
  const value = sourceName.trim().toUpperCase().replace(/[–—]/g, '-')
  if (waistToLetter[value]) return waistToLetter[value]
  if (value === 'XXL') return '2XL'
  if (value === 'FREESIZE' || value === 'FREE SIZE') return 'Free size'
  return sizeNames.find((name) => name.toUpperCase() === value) ?? null
}

async function fetchText(url) {
  const response = await fetch(url, { headers: { 'user-agent': USER_AGENT }, signal: AbortSignal.timeout(60000) })
  if (!response.ok) throw new Error(`${response.status}: ${url}`)
  return response.text()
}

// Decodes the Next.js flight chunks of a product page and cuts out the product object.
function extractProduct(html, handle) {
  const flight = [...html.matchAll(/self\.__next_f\.push\(\[1,("(?:[^"\\]|\\.)*")\]\)/g)]
    .map((match) => { try { return JSON.parse(match[1]) } catch { return '' } }).join('')
  const anchor = flight.indexOf(`"seo_alias":"${handle}"`)
  if (anchor < 0) return null
  const start = flight.lastIndexOf('{"_id"', anchor)
  let depth = 0, inString = false, escaped = false, end = start
  for (; end < flight.length; end++) {
    const c = flight[end]
    if (inString) { if (escaped) escaped = false; else if (c === '\\') escaped = true; else if (c === '"') inString = false; continue }
    if (c === '"') inString = true
    else if (c === '{') depth++
    else if (c === '}' && --depth === 0) break
  }
  return JSON.parse(flight.slice(start, end + 1))
}

async function downloadImage(sourcePath, fileName) {
  const target = path.join(imageDirectory, fileName)
  const urls = [
    `https://n7media.coolmate.me/uploads/${sourcePath.replace(/^\/image\//, '')}?aio=w-900`,
    `https://mcdn.coolmate.me${sourcePath}`,
  ]
  if (!forceImages && existsSync(target)) return { url: `/images/seed-catalog/${fileName}`, source: urls[0] }
  for (const url of urls) {
    try {
      const response = await fetch(url, { headers: { 'user-agent': USER_AGENT }, signal: AbortSignal.timeout(60000) })
      if (!response.ok) continue
      const bytes = Buffer.from(await response.arrayBuffer())
      if (bytes.length < 5000 || bytes[0] !== 0xff || bytes[1] !== 0xd8) continue
      await fs.writeFile(target, bytes)
      await sleep(150)
      return { url: `/images/seed-catalog/${fileName}`, source: url }
    } catch { /* try the next host */ }
  }
  throw new Error(`Image download failed: ${sourcePath}`)
}

function parseRange(value) {
  const numbers = String(value).match(/\d+(\.\d+)?/g)?.map(Number) ?? []
  if (!numbers.length) return null
  return { min: numbers[0], max: numbers[numbers.length - 1] }
}

// Converts a source size guide (rows x size columns) into Themis size chart items.
function convertSizeGuide(guide) {
  if (!guide?.rows?.length || !guide?.matrix?.length) return null
  const rows = Object.fromEntries(guide.rows.map((r) => [r.id, fold(r.name)]))
  const columns = Object.fromEntries(guide.columns.map((c) => [c.id, canonicalSize(c.name)]))
  const items = new Map()
  for (const cell of guide.matrix) {
    const size = columns[cell.columnId], row = rows[cell.rowId], range = parseRange(cell.value)
    if (!size || !row || !range) continue
    const item = items.get(size) ?? { size }
    const half = row.startsWith('1/2')
    const measure = half ? range.max * 2 : range.max
    // Some guides give half chest/waist without saying so; full body measures are never this small.
    const circumference = (limit) => (measure < limit ? measure * 2 : measure)
    if (row.startsWith('chieu cao')) { item.heightMinCm = range.min; item.heightMaxCm = range.max }
    else if (row.startsWith('can nang')) { item.weightMinKg = range.min; item.weightMaxKg = range.max }
    else if (/nguc/.test(row)) item.chestCm = circumference(70)
    else if (/(vong|ngang) eo|(^| )eo$/.test(row)) item.waistCm = circumference(55)
    else if (/mong/.test(row)) item.hipCm = circumference(65)
    else if (/^dai (than|ao|quan)/.test(row)) item.lengthCm = measure
    items.set(size, item)
  }
  const ordered = sizeNames.filter((name) => items.has(name)).map((name) => items.get(name))
  return ordered.length && ordered.every((i) => i.heightMinCm && i.weightMinKg) ? ordered : null
}

await fs.mkdir(imageDirectory, { recursive: true })
const drafts = [], sources = [], sizeChartsByCategory = new Map()

for (const pick of picks.coolmate) {
  const category = categoryBySlug.get(pick.category)
  if (!category) throw new Error(`Unknown category ${pick.category} for ${pick.code}`)
  const url = `https://www.coolmate.me/product/${pick.handle}`
  const product = extractProduct(await fetchText(url), pick.handle)
  if (!product) throw new Error(`Product data not found: ${url}`)
  await sleep(300)

  // Colours: prefer the per-colour galleries, fall back to the plain option list + product gallery.
  const colorOptions = (product.options_value ?? []).find((o) => o.options_id === 'color')?.options ?? []
  const optionNames = (product.options ?? []).find((o) => o.option_id === 'color')?.values ?? []
  const sourceColors = colorOptions.length
    ? colorOptions.map((o) => ({ name: o.title, images: (o.image ?? []).map((i) => i.src) }))
    : optionNames.map((name) => ({ name, images: [] }))
  if (!sourceColors.length && pick.fallbackColor) sourceColors.push({ name: pick.fallbackColor, images: [] })
  const generalImages = (product.images ?? []).map((i) => i.src)
  const colors = []
  for (const source of sourceColors) {
    const slug = colorBySlug.has(source.name) ? source.name : canonicalColor(source.name, pick.colorOverrides, pick.category)
    if (colors.some((c) => c.colorSlug === slug)) continue
    const images = source.images.length ? source.images : colors.length ? [] : generalImages
    if (!images.length) continue
    colors.push({ colorSlug: slug, sourceName: source.name, sourceImages: images })
    if (colors.length === (pick.maxColors ?? MAX_COLORS)) break
  }
  if (!colors.length) throw new Error(`No usable colours with photos: ${pick.code}`)

  const sizeOption = (product.options ?? []).find((o) => o.option_id !== 'color')
  const sizes = pick.sizes ?? sizeNames.filter((name) =>
    (sizeOption?.values ?? []).map(canonicalSize).includes(name))
  if (!sizes.length) throw new Error(`No usable sizes: ${pick.code}`)

  const price = roundPrice(product.price)
  const compare = roundPrice(product.compare_price)
  const sourceImageLog = []
  for (const color of colors) {
    color.images = []
    // Some source photos are dead links: keep trying the colour's next photo until enough are saved.
    for (const sourcePath of color.sourceImages) {
      if (color.images.length === IMAGES_PER_COLOR) break
      try {
        const saved = await downloadImage(sourcePath, `${pick.code.toLowerCase()}-${color.colorSlug}-${color.images.length + 1}.jpg`)
        color.images.push(saved.url)
        sourceImageLog.push(saved.source)
      } catch (error) {
        console.warn(`[import-catalog] ${pick.code}: ${error.message}`)
      }
    }
    if (!color.images.length) throw new Error(`No photo could be saved for ${pick.code}/${color.colorSlug}`)
  }

  // The category chart comes from the product whose guide covers the most sizes.
  if (category.group === 'clothing') {
    const items = convertSizeGuide(product.size_guide)
    const current = sizeChartsByCategory.get(category.slug)
    if (items && (!current || items.length > current.items.length))
      sizeChartsByCategory.set(category.slug, { items, sourceCode: pick.code })
  }

  drafts.push({
    ...pick, source: 'coolmate', price, compareAtPrice: compare > price ? compare : null, sizes,
    colors: colors.map(({ colorSlug, images, sourceName }) => ({ colorSlug, images, sourceName })),
  })
  sources.push({ code: pick.code, url, originalTitle: product.title, price: product.price,
    compareAtPrice: product.compare_price, images: sourceImageLog, retrievedAt: new Date().toISOString() })
  console.log(`[import-catalog] ${pick.code} ${colors.length} colours x ${sizes.length} sizes`)
}

for (const pick of picks.local) {
  const colors = pick.colors.map(([colorSlug, key]) => {
    const images = [0, 1].map((i) => `/images/seed-accessories/${key}-${i}.jpg`)
      .filter((url) => existsSync(path.join(frontendPublic, url)))
    if (!images.length) throw new Error(`Missing local images for ${pick.code}/${key}`)
    return { colorSlug, images }
  })
  drafts.push({ ...pick, source: 'local', compareAtPrice: pick.compareAtPrice ?? null, colors })
}

// Validate everything against the dictionaries before writing.
const order = new Map(dict.displayOrder.map((slug, index) => [slug, index]))
drafts.sort((a, b) => order.get(a.category) - order.get(b.category) || a.code.localeCompare(b.code))
const usedSlugs = new Set()
const baseDate = Date.parse('2026-12-01T03:00:00.000Z')
const products = drafts.map((draft, index) => {
  if (!categoryBySlug.has(draft.category)) throw new Error(`Unknown category ${draft.category}`)
  if (!materialBySlug.has(draft.material)) throw new Error(`Unknown material ${draft.material} (${draft.code})`)
  for (const o of draft.occasions) if (!occasionBySlug.has(o)) throw new Error(`Unknown occasion ${o} (${draft.code})`)
  for (const s of draft.sizes) if (!sizeNames.includes(s)) throw new Error(`Unknown size ${s} (${draft.code})`)
  for (const c of draft.colors) if (!colorBySlug.has(c.colorSlug)) throw new Error(`Unknown colour ${c.colorSlug} (${draft.code})`)
  if (draft.description.length < 20) throw new Error(`Description too short: ${draft.code}`)
  let slug = slugify(draft.name)
  while (usedSlugs.has(slug)) slug += '-' + draft.code.toLowerCase()
  usedSlugs.add(slug)
  return {
    id: index + 1, code: draft.code, slug, category: draft.category, name: draft.name,
    description: draft.description, material: draft.material, materialDetail: draft.materialDetail,
    occasions: draft.occasions, care: dict.care[draft.material], price: draft.price,
    compareAtPrice: draft.compareAtPrice, sizes: draft.sizes,
    colors: draft.colors.map(({ colorSlug, images }) => ({ colorSlug, images })),
    createdAt: new Date(baseDate - index * 86400000).toISOString(), source: draft.source,
  }
})

export const skuOf = (code, colorSlug, size) =>
  `${code}-${colorSlug}-${size}`.toUpperCase().replace(/\s+/g, '')

// Stock fixtures per category: 2nd product has one sold-out variant, 3rd product is low on its first colour;
// the last T-shirt and the last cap are completely sold out.
const soldOut = [], lowStock = []
for (const category of dict.categories) {
  const list = products.filter((p) => p.category === category.slug)
  if (list[1]) {
    const p = list[1], size = p.sizes.includes('M') ? 'M' : p.sizes[0]
    soldOut.push(skuOf(p.code, p.colors[0].colorSlug, size))
  }
  if (list[2]) for (const size of list[2].sizes) lowStock.push(skuOf(list[2].code, list[2].colors[0].colorSlug, size))
  if ((category.slug === 'ao-thun' || category.slug === 'non') && list.length > 3) {
    const p = list[list.length - 1]
    for (const color of p.colors) for (const size of p.sizes) soldOut.push(skuOf(p.code, color.colorSlug, size))
  }
}

const sizeCharts = dict.categories.filter((c) => c.group === 'clothing').map((category) => {
  const chart = sizeChartsByCategory.get(category.slug)
  if (!chart) throw new Error(`No size guide found for ${category.slug}`)
  return { id: category.id, category: category.slug, name: `Bảng size ${category.name.toLowerCase()}`, items: chart.items }
})

const catalog = {
  version: 1,
  generatedAt: new Date().toISOString(),
  dictionaries: { ...dict, care: undefined },
  sizeCharts,
  products,
  stockOverrides: { soldOut, lowStock, lowStockQuantity: 2, defaultQuantity: 12, lowStockThreshold: 5 },
}
await fs.writeFile(path.join(root, 'mongo-init/mock-data/catalog.json'), JSON.stringify(catalog, null, 2) + '\n')
await fs.writeFile(path.join(root, 'mongo-init/mock-data/catalog-sources.json'), JSON.stringify(sources, null, 2) + '\n')
const variants = products.reduce((sum, p) => sum + p.colors.length * p.sizes.length, 0)
console.log(`[import-catalog] Saved ${products.length} products, ${variants} variants, ${sizeCharts.length} size charts.`)
