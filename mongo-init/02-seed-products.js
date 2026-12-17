// Seeds the storefront catalog from mock-data/catalog.json (built by scripts/import-catalog.mjs).
// Every dictionary (categories, sizes, colours, materials, occasions) uses fixed ids, so the
// script is idempotent on a database that was seeded from the same catalog.
const fs = require("fs");
const fixtureDirectory = "/docker-entrypoint-initdb.d/mock-data";
const catalog = JSON.parse(fs.readFileSync(`${fixtureDirectory}/catalog.json`, "utf8"));
const dict = catalog.dictionaries;
const stock = catalog.stockOverrides;

// Same folding as the API (Common/Text.Fold): lower case, no accents, single spaces.
function fold(value) {
  return value.trim().toLowerCase().replace(/đ/g, "d").normalize("NFD")
    .replace(/[\u0300-\u036f]/g, "").replace(/\./g, " ").replace(/\s+/g, " ").trim();
}
function skuOf(code, colorSlug, size) {
  return `${code}-${colorSlug}-${size}`.toUpperCase().replace(/\s+/g, "");
}
function upsert(collectionName, idField, document) {
  db.getCollection(collectionName).updateOne(
    { [idField]: document[idField] },
    { $set: document },
    { upsert: true }
  );
}

// Refuse to mix catalogs: the older YaMe catalog reused ids 1..24 (with other slugs) and seeded
// accessories as suite "accessories-v1"; upserting over it would leave its variants, sizes and colours behind.
const slugById = new Map(catalog.products.map((p) => [p.id, p.slug]));
const olderCatalog = db.products.find(
  { $or: [{ seed_suite: { $exists: false } }, { seed_suite: "accessories-v1" }] },
  { product_id: 1, slug: 1, seed_suite: 1 }
).toArray().some((p) => p.seed_suite === "accessories-v1" || slugById.get(p.product_id) !== p.slug);
if (olderCatalog) {
  throw new Error("The database holds products from an older catalog; reset it (scripts/reset-test-data.ps1) before seeding.");
}

const categoryBySlug = Object.fromEntries(dict.categories.map((c) => [c.slug, c]));
const sizeByName = Object.fromEntries(dict.sizes.map((s) => [s.name, s]));
const colorBySlug = Object.fromEntries(dict.colors.map((c) => [c.slug, c]));
const materialBySlug = Object.fromEntries(dict.materials.map((m) => [m.slug, m]));
const occasionBySlug = Object.fromEntries(dict.occasions.map((o) => [o.slug, o]));
const seededAt = new Date("2026-11-01T03:00:00.000Z");

dict.categories.forEach((category) => upsert("categories", "category_id", {
  category_id: category.id, name: category.name, slug: category.slug, group: category.group,
  // The catalog is menswear; accessories are shared by everyone.
  gender: category.gender ?? (category.group === "accessory" ? "unisex" : "male"),
  description: null, display_order: dict.displayOrder.indexOf(category.slug) + 1, status: "active",
  created_at: seededAt, updated_at: seededAt
}));
dict.sizes.forEach((size, index) => upsert("sizes", "size_id", {
  size_id: size.id, name: size.name, size_group: size.group, status: "active", display_order: index + 1
}));
dict.colors.forEach((color) => upsert("colors", "color_id", {
  color_id: color.id, name: color.name, slug: color.slug, hex_code: color.hex.toUpperCase(), status: "active"
}));
dict.materials.forEach((material, index) => upsert("materials", "material_id", {
  material_id: material.id, name: material.name, slug: material.slug, description: null,
  display_order: index + 1, status: "active", created_at: seededAt, updated_at: seededAt
}));
dict.occasions.forEach((occasion, index) => upsert("occasions", "occasion_id", {
  occasion_id: occasion.id, name: occasion.name, slug: occasion.slug, description: null,
  display_order: index + 1, status: "active", created_at: seededAt, updated_at: seededAt
}));

// One default size chart per clothing category; accessories have none.
const chartByCategory = {};
for (const chart of catalog.sizeCharts) {
  const category = categoryBySlug[chart.category];
  chartByCategory[chart.category] = chart.id;
  upsert("size_charts", "size_chart_id", {
    size_chart_id: chart.id, name: chart.name, description: `Số đo tham khảo cho ${category.name.toLowerCase()}`,
    category_id: category.id, is_default: true, created_at: seededAt, updated_at: seededAt
  });
  chart.items.forEach((item, index) => upsert("size_chart_items", "size_chart_item_id", {
    size_chart_item_id: chart.id * 100 + index + 1, size_chart_id: chart.id, size_label: item.size,
    chest_cm: item.chestCm ?? null, waist_cm: item.waistCm ?? null, hip_cm: item.hipCm ?? null,
    length_cm: item.lengthCm ?? null, notes: "Số đo thành phẩm (cm), chiều cao/cân nặng tham khảo",
    height_min_cm: item.heightMinCm, height_max_cm: item.heightMaxCm,
    weight_min_kg: item.weightMinKg, weight_max_kg: item.weightMaxKg, display_order: index
  }));
}

const soldOut = new Set(stock.soldOut);
const lowStock = new Set(stock.lowStock);
let nextVariantId = 1;
for (const product of catalog.products) {
  const category = categoryBySlug[product.category];
  const createdAt = new Date(product.createdAt);
  upsert("products", "product_id", {
    product_id: product.id,
    category_id: category.id,
    size_chart_id: chartByCategory[product.category] ?? null,
    name: product.name,
    slug: product.slug,
    description: product.description,
    material: product.materialDetail,
    material_id: materialBySlug[product.material].id,
    occasion_ids: product.occasions.map((slug) => occasionBySlug[slug].id),
    care_instructions: product.care,
    search_text: fold(`${product.name} ${product.description}`),
    base_price: product.price,
    compare_at_price: product.compareAtPrice,
    status: "active",
    created_at: createdAt,
    updated_at: createdAt
  });

  let sortOrder = 0;
  for (const color of product.colors) {
    const colorDoc = colorBySlug[color.colorSlug];
    color.images.forEach((imageUrl, index) => {
      upsert("product_images", "image_id", {
        image_id: product.id * 100 + sortOrder + 1,
        product_id: product.id,
        image_url: imageUrl,
        alt_text: `${product.name} - ${colorDoc.name.toLowerCase()} - ảnh ${index + 1}`,
        color_id: colorDoc.id,
        sort_order: sortOrder,
        is_primary: sortOrder === 0
      });
      sortOrder++;
    });

    for (const sizeName of product.sizes) {
      const variantId = nextVariantId++;
      const sku = skuOf(product.code, color.colorSlug, sizeName);
      upsert("product_variants", "variant_id", {
        variant_id: variantId, product_id: product.id, size_id: sizeByName[sizeName].id,
        color_id: colorDoc.id, sku, price: product.price, status: "active"
      });
      upsert("inventory", "inventory_id", {
        inventory_id: variantId,
        variant_id: variantId,
        quantity_on_hand: soldOut.has(sku) ? 0 : lowStock.has(sku) ? stock.lowStockQuantity : stock.defaultQuantity,
        quantity_reserved: 0,
        low_stock_threshold: stock.lowStockThreshold,
        updated_at: createdAt
      });
    }
  }
}

print(`Seeded ${catalog.products.length} products and ${nextVariantId - 1} variants in ${dict.categories.length} categories.`);
