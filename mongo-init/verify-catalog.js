// Read-only integrity check of the catalog dictionaries and products (runs after the seeds).
// Fails loudly on the kinds of junk the old fixtures produced: duplicate names, mixed size groups,
// photos of colours a product does not sell, variants without stock rows.
(() => {
  let checks = 0;
  function check(ok, message) { if (!ok) throw new Error("[verify-catalog] " + message); checks++; }
  const fold = (value) => String(value).trim().toLowerCase().replace(/đ/g, "d").normalize("NFD")
    .replace(/[\u0300-\u036f]/g, "").replace(/\s+/g, "");

  function unique(collection, field, label) {
    const seen = new Map();
    for (const doc of db.getCollection(collection).find().toArray()) {
      const key = fold(doc[field] ?? "");
      check(!seen.has(key), `Duplicate ${label} "${doc[field]}" in ${collection}`);
      seen.set(key, doc);
    }
    return seen.size;
  }
  check(db.products.countDocuments({ seed_suite: { $exists: false } }) > 0, "No catalog products: run 02-seed-products.js first");
  const counts = {
    categories: unique("categories", "name", "name"),
    sizes: unique("sizes", "name", "name"),
    colors: unique("colors", "name", "name"),
    materials: unique("materials", "name", "name"),
  };
  unique("colors", "hex_code", "hex code");

  const categories = new Map(db.categories.find().toArray().map((c) => [c.category_id, c]));
  for (const c of categories.values()) check(["clothing", "accessory"].includes(c.group), `Category ${c.name} has no group`);
  for (const c of categories.values()) check(["male", "female", "unisex"].includes(c.gender), `Category ${c.name} has no gender`);
  const sizes = new Map(db.sizes.find().toArray().map((s) => [s.size_id, s]));
  for (const s of sizes.values()) check(typeof s.size_group === "string" && s.size_group.length > 0, `Size ${s.name} has no group`);
  const colorIds = new Set(db.colors.find().toArray().map((c) => c.color_id));
  const materialIds = new Set(db.materials.find().toArray().map((m) => m.material_id));
  const occasionIds = new Set(db.occasions.find().toArray().map((o) => o.occasion_id));
  const chartIds = new Set(db.size_charts.find().toArray().map((c) => c.size_chart_id));
  const skus = new Set();

  let products = 0, variants = 0;
  for (const p of db.products.find({ status: "active" }).toArray()) {
    products++;
    const category = categories.get(p.category_id);
    check(category, `Product ${p.product_id} has an unknown category`);
    check(materialIds.has(p.material_id), `Product ${p.product_id} has an unknown material`);
    check((p.occasion_ids || []).length > 0 && p.occasion_ids.every((id) => occasionIds.has(id)), `Product ${p.product_id} occasions`);
    check(p.compare_at_price == null || Number(p.compare_at_price) > Number(p.base_price), `Product ${p.product_id} compare-at price must exceed the price`);
    if (category.group === "clothing") check(chartIds.has(p.size_chart_id), `Clothing product ${p.product_id} needs a size chart`);
    const productVariants = db.product_variants.find({ product_id: p.product_id }).toArray();
    check(productVariants.length > 0, `Product ${p.product_id} has no variants`);
    const variantColors = new Set();
    for (const v of productVariants) {
      variants++;
      const size = sizes.get(v.size_id);
      check(size, `Variant ${v.sku} has an unknown size`);
      check((size.size_group === "clothing") === (category.group === "clothing"), `Variant ${v.sku} size ${size.name} does not fit category ${category.name}`);
      check(colorIds.has(v.color_id), `Variant ${v.sku} has an unknown colour`);
      check(v.sku === v.sku.toUpperCase() && !skus.has(v.sku), `SKU ${v.sku} is lower case or duplicated`);
      skus.add(v.sku);
      check(db.inventory.countDocuments({ variant_id: v.variant_id }) === 1, `Variant ${v.sku} has no inventory row`);
      variantColors.add(v.color_id);
    }
    const images = db.product_images.find({ product_id: p.product_id }).toArray();
    check(images.length > 0, `Product ${p.product_id} has no images`);
    check(images.every((i) => i.color_id == null || variantColors.has(i.color_id)), `Product ${p.product_id} shows a colour it does not sell`);
  }
  print(JSON.stringify({ verifyCatalog: "ok", checks, ...counts, products, variants }));
})();
