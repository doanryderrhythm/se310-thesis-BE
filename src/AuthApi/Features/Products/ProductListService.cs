using AuthApi.Common;
using AuthApi.Features.Catalog;
using MongoDB.Bson;
using MongoDB.Driver;

namespace AuthApi.Features.Products;

/// <summary>
/// Public product listing: only active products of active categories. Product-level filters (category,
/// material, occasion, text) run in Mongo; size, price and "in stock" must hold on the same active variant,
/// so they are checked in memory over the candidates (fine for the catalog size of this shop).
/// </summary>
internal sealed class ProductListService(IMongoDatabase db)
{
    /// <summary>"relevance" (best text match first) is the default when a search text is given.</summary>
    public static readonly string[] Sorts = ["relevance", "newest", "price_asc", "price_desc", "name_asc"];

    private readonly IMongoCollection<ProductDocument> products = db.GetCollection<ProductDocument>("products");
    private readonly IMongoCollection<CategoryDocument> categories = db.GetCollection<CategoryDocument>("categories");
    private readonly IMongoCollection<SizeDocument> sizes = db.GetCollection<SizeDocument>("sizes");
    private readonly IMongoCollection<BsonDocument> materials = db.GetCollection<BsonDocument>("materials");
    private readonly IMongoCollection<BsonDocument> occasions = db.GetCollection<BsonDocument>("occasions");
    private readonly IMongoCollection<ColorDocument> colors = db.GetCollection<ColorDocument>("colors");
    private readonly IMongoCollection<BsonDocument> reviews = db.GetCollection<BsonDocument>("product_reviews");
    private readonly ProductCatalogService catalog = new(db);

    // ---- Lookups -------------------------------------------------------------------------------

    public async Task<PublicCategory[]> CategoriesAsync()
    {
        var list = await categories.Find(c => c.Status == null || c.Status == "active").ToListAsync();
        var counts = (await products.Aggregate().Match(p => p.Status == "active")
            .Group<BsonDocument>(new BsonDocument { { "_id", "$category_id" }, { "n", new BsonDocument("$sum", 1) } }).ToListAsync())
            .ToDictionary(r => r["_id"].ToInt64(), r => r["n"].ToInt64());
        // Menu illustration: the photo of the category's first active product (lowest id, so the picture
        // stays put when new or test products are added).
        var firstProducts = (await products.Find(p => p.Status == "active").SortBy(p => p.ProductId).ToListAsync())
            .GroupBy(p => p.CategoryId).Select(g => g.First()).ToList();
        var bundle = await catalog.LoadForProductsAsync(firstProducts);
        var covers = firstProducts.ToDictionary(p => p.CategoryId,
            p => bundle.ImagesByProduct.GetValueOrDefault(p.ProductId, []).FirstOrDefault()?.ImageUrl);
        return list.OrderBy(c => c.DisplayOrder ?? int.MaxValue).ThenBy(c => c.CategoryId)
            .Select(c => new PublicCategory(c.CategoryId, c.Name, c.Slug, c.Description,
                c.DisplayOrder ?? 0, counts.GetValueOrDefault(c.CategoryId), c.Group ?? CategoryGroups.Clothing,
                c.Gender ?? CategoryGenders.Unisex, covers.GetValueOrDefault(c.CategoryId))).ToArray();
    }

    public async Task<PublicAttribute[]> AttributesAsync(AttributeKind kind)
    {
        var rows = await db.GetCollection<BsonDocument>(kind.Collection)
            .Find(Builders<BsonDocument>.Filter.Eq("status", "active")).ToListAsync();
        var activeProducts = products.Aggregate().Match(p => p.Status == "active");
        var grouped = kind.ProductField == "occasion_ids"
            ? await activeProducts.Unwind(kind.ProductField)
                .Group(new BsonDocument { { "_id", $"${kind.ProductField}" }, { "n", new BsonDocument("$sum", 1) } }).ToListAsync()
            : await activeProducts
                .Group<BsonDocument>(new BsonDocument { { "_id", $"${kind.ProductField}" }, { "n", new BsonDocument("$sum", 1) } }).ToListAsync();
        var counts = grouped.Where(r => !r["_id"].IsBsonNull).ToDictionary(r => r["_id"].ToInt64(), r => r["n"].ToInt64());
        return rows.OrderBy(d => d.GetValue("display_order", int.MaxValue).ToInt32()).ThenBy(d => d[kind.IdField].ToInt64())
            .Select(d => new PublicAttribute(d[kind.IdField].ToInt64(), d["name"].AsString, d.GetValue("slug", "").AsString,
                d.GetValue("description", BsonNull.Value).IsBsonNull ? null : d["description"].AsString,
                d.GetValue("display_order", 0).ToInt32(), counts.GetValueOrDefault(d[kind.IdField].ToInt64()))).ToArray();
    }

    /// <summary>Turns ids or slugs from the query string into ids; unknown values are dropped.</summary>
    private static List<long> ResolveIds(IEnumerable<string> tokens, IEnumerable<BsonDocument> rows, string idField)
    {
        var list = rows.ToList();
        var result = new List<long>();
        foreach (var raw in tokens.Select(t => t.Trim()).Where(t => t.Length > 0))
        {
            if (long.TryParse(raw, out var id)) { result.Add(id); continue; }
            var match = list.FirstOrDefault(d => string.Equals(d.GetValue("slug", "").AsString, raw, StringComparison.OrdinalIgnoreCase));
            if (match is not null) result.Add(match[idField].ToInt64());
        }
        return result;
    }

    // ---- Listing -------------------------------------------------------------------------------

    /// <summary>Active products of active categories matching the product-level attribute filters.</summary>
    private async Task<List<ProductDocument>> ScopeAsync(
        string? category, string[] materialTokens, string[] occasionTokens, string? categoryGroup = null)
    {
        var activeCategories = (await categories.Find(c => c.Status == null || c.Status == "active").ToListAsync());
        if (!string.IsNullOrWhiteSpace(categoryGroup))
            activeCategories = activeCategories.Where(c => c.Group == categoryGroup).ToList();
        var allowedCategories = activeCategories.Select(c => c.CategoryId).ToList();
        if (!string.IsNullOrWhiteSpace(category))
        {
            var token = category.Trim();
            var match = long.TryParse(token, out var id)
                ? activeCategories.FirstOrDefault(c => c.CategoryId == id)
                : activeCategories.FirstOrDefault(c => string.Equals(c.Slug, token, StringComparison.OrdinalIgnoreCase));
            allowedCategories = match is null ? [] : [match.CategoryId];
        }

        var b = Builders<ProductDocument>.Filter;
        var filter = b.Eq(p => p.Status, "active") & b.In(p => p.CategoryId, allowedCategories);

        if (materialTokens.Length > 0)
        {
            var ids = ResolveIds(materialTokens, await materials.Find(Builders<BsonDocument>.Filter.Empty).ToListAsync(), "material_id");
            filter &= b.In(p => p.MaterialId, ids.Select(i => (long?)i));
        }
        if (occasionTokens.Length > 0)
        {
            var ids = ResolveIds(occasionTokens, await occasions.Find(Builders<BsonDocument>.Filter.Empty).ToListAsync(), "occasion_id");
            filter &= b.AnyIn(p => p.OccasionIds, ids);
        }
        return await products.Find(filter).ToListAsync();
    }

    /// <summary>Searches product text and the catalog values attached to each product; best match first.</summary>
    private async Task<List<ProductDocument>> SearchAsync(
        List<ProductDocument> candidates, string? text, CatalogBundle bundle)
    {
        if (!ProductSearch.HasTerms(text) || candidates.Count == 0) return candidates;

        var categoryIds = candidates.Select(p => p.CategoryId).Distinct().ToArray();
        var categoryDocs = (await categories.Find(Builders<CategoryDocument>.Filter.In(c => c.CategoryId, categoryIds))
                .ToListAsync())
            .ToDictionary(c => c.CategoryId);
        var materialDocs = (await materials.Find(Builders<BsonDocument>.Filter.Empty).ToListAsync())
            .ToDictionary(d => d["material_id"].ToInt64());
        var occasionDocs = (await occasions.Find(Builders<BsonDocument>.Filter.Empty).ToListAsync())
            .ToDictionary(d => d["occasion_id"].ToInt64());

        // Newest first, sold-out products last: the order kept between equally good matches.
        var ordered = candidates
            .OrderByDescending(p => bundle.VariantsByProduct.GetValueOrDefault(p.ProductId, [])
                .Any(v => v.Status == "active" && bundle.AvailableFor(v.VariantId) > 0))
            .ThenByDescending(p => p.CreatedAt).ThenByDescending(p => p.ProductId).ToList();
        return ProductSearch.Rank(ordered, text, product =>
        {
            var category = categoryDocs.GetValueOrDefault(product.CategoryId);
            var attributes = new List<string>
            {
                product.Material ?? "",
                (category?.Gender ?? CategoryGenders.Unisex) switch { "male" => "nam", "female" => "nữ", _ => "nam nữ" }
            };
            var texts = new List<string>
            {
                product.Slug ?? "", product.Description ?? "", product.CareInstructions ?? "", product.SearchText ?? "",
                category?.Slug ?? "", category?.Description ?? ""
            };
            var linked = new List<BsonDocument>();
            if (product.MaterialId is { } materialId && materialDocs.TryGetValue(materialId, out var material)) linked.Add(material);
            linked.AddRange((product.OccasionIds ?? []).Where(occasionDocs.ContainsKey).Select(id => occasionDocs[id]));
            foreach (var document in linked)
            {
                attributes.Add(document["name"].AsString);
                texts.Add(SearchableAttributeText(document));
            }

            foreach (var variant in bundle.VariantsByProduct.GetValueOrDefault(product.ProductId, [])
                         .Where(v => v.Status == "active"))
            {
                attributes.Add(bundle.SizeNames.GetValueOrDefault(variant.SizeId, ""));
                if (bundle.Colors.TryGetValue(variant.ColorId, out var color)) attributes.Add(color.Name);
            }

            var details = string.Join(' ', attributes.Distinct());
            return new ProductSearch.Entry(product.Name, category?.Name ?? "", details,
                string.Join(' ', texts.Prepend(details).Prepend(category?.Name ?? "").Prepend(product.Name)));
        });
    }

    private static string SearchableAttributeText(BsonDocument document) =>
        string.Join(" ", new[] { "name", "slug", "description" }
            .Where(document.Contains)
            .Select(field => document[field].IsString ? document[field].AsString : ""));

    /// <summary>Colour tokens are ids, slugs ("xanh-navy") or names ("Xanh navy", accents optional).</summary>
    private async Task<HashSet<long>> ResolveColorIdsAsync(IEnumerable<string> tokens)
    {
        var all = await colors.Find(Builders<ColorDocument>.Filter.Empty).ToListAsync();
        var result = new HashSet<long>();
        foreach (var raw in tokens.Select(t => t.Trim()).Where(t => t.Length > 0))
        {
            if (long.TryParse(raw, out var id)) { result.Add(id); continue; }
            var key = DictionaryNames.Key(raw);
            foreach (var c in all.Where(c => DictionaryNames.Key(c.Slug ?? c.Name) == key || DictionaryNames.Key(c.Name) == key))
                result.Add(c.ColorId);
        }
        return result;
    }

    public async Task<PageResponse<ProductListItem>> ListAsync(ProductListQuery q)
    {
        var candidates = await ScopeAsync(q.Category, q.Materials, q.Occasions, q.CategoryGroup);
        var bundle = await catalog.LoadForProductsAsync(candidates);
        candidates = await SearchAsync(candidates, q.Q, bundle);

        var wantedSizes = q.Sizes.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var sizeIdSet = new HashSet<long>(wantedSizes.Where(s => long.TryParse(s, out _)).Select(long.Parse));
        var sizeKeySet = wantedSizes.Where(s => !long.TryParse(s, out _)).Select(DictionaryNames.Key).ToHashSet();
        var colorTokens = (q.Colors ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
        var colorIdSet = colorTokens.Length > 0 ? await ResolveColorIdsAsync(colorTokens) : null;

        var matches = new List<(ProductDocument Product, List<ProductVariantDocument> Active)>();
        foreach (var product in candidates)
        {
            var active = bundle.VariantsByProduct.GetValueOrDefault(product.ProductId, []).Where(v => v.Status == "active").ToList();
            var eligible = active.Any(v =>
            {
                if (wantedSizes.Count > 0 && !sizeIdSet.Contains(v.SizeId)
                    && !sizeKeySet.Contains(DictionaryNames.Key(bundle.SizeNames.GetValueOrDefault(v.SizeId, "")))) return false;
                if (colorIdSet is not null && !colorIdSet.Contains(v.ColorId)) return false;
                var price = bundle.PriceFor(v) ?? 0;
                if (q.MinPrice is { } min && price < min) return false;
                if (q.MaxPrice is { } max && price > max) return false;
                return !q.InStock || bundle.AvailableFor(v.VariantId) > 0;
            });
            if (eligible) matches.Add((product, active));
        }

        double Lowest((ProductDocument Product, List<ProductVariantDocument> Active) m) =>
            m.Active.Select(v => bundle.PriceFor(v) ?? double.MaxValue).DefaultIfEmpty(m.Product.BasePrice ?? double.MaxValue).Min();

        IEnumerable<(ProductDocument Product, List<ProductVariantDocument> Active)> sorted = q.Sort switch
        {
            "relevance" when ProductSearch.HasTerms(q.Q) => matches, // SearchAsync already put the best match first
            "price_asc" => matches.OrderBy(Lowest).ThenByDescending(m => m.Product.ProductId),
            "price_desc" => matches.OrderByDescending(Lowest).ThenByDescending(m => m.Product.ProductId),
            "name_asc" => matches.OrderBy(m => Text.Fold(m.Product.Name), StringComparer.Ordinal).ThenBy(m => m.Product.ProductId),
            _ => matches.OrderByDescending(m => m.Product.CreatedAt).ThenByDescending(m => m.Product.ProductId)
        };

        var total = matches.Count;
        var pageItems = sorted.Skip((q.Page - 1) * q.PageSize).Take(q.PageSize).ToList();

        var materialDocs = (await materials.Find(Builders<BsonDocument>.Filter.Empty).ToListAsync())
            .ToDictionary(d => d["material_id"].ToInt64());
        var occasionDocs = (await occasions.Find(Builders<BsonDocument>.Filter.Empty).ToListAsync())
            .ToDictionary(d => d["occasion_id"].ToInt64());
        var sizeOrder = (await sizes.Find(Builders<SizeDocument>.Filter.Empty).ToListAsync())
            .ToDictionary(s => s.SizeId, s => s.DisplayOrder ?? (int)s.SizeId);
        var ratings = await RatingsAsync(pageItems.Select(m => m.Product.ProductId));

        var items = pageItems.Select(m =>
        {
            var p = m.Product;
            var prices = m.Active.Select(v => bundle.PriceFor(v)).Where(x => x is not null).Select(x => x!.Value).ToArray();
            var images = bundle.ImagesByProduct.GetValueOrDefault(p.ProductId, []);
            // When the shopper filters by colour, the card opens on a photo of that colour.
            if (colorIdSet is not null)
                images = [.. images.Where(i => i.ColorId is { } c && colorIdSet.Contains(c)), .. images.Where(i => i.ColorId is not { } c || !colorIdSet.Contains(c))];
            var priceMin = prices.Length > 0 ? prices.Min() : p.BasePrice;
            ratings.TryGetValue(p.ProductId, out var rating);
            return new ProductListItem(
                p.ProductId, p.Slug, p.Name, p.CategoryId, bundle.CategoryNames.GetValueOrDefault(p.CategoryId),
                priceMin, prices.Length > 0 ? prices.Max() : p.BasePrice,
                images.Length > 0 ? PublicImages.From(images[0], 0) : null,
                images.Length > 1 ? PublicImages.From(images[1], 1) : null,
                m.Active.Select(v => v.ColorId).Distinct().Where(bundle.Colors.ContainsKey)
                    .Select(id => new PublicColor(id, bundle.Colors[id].Name, bundle.Colors[id].HexCode, bundle.Colors[id].Slug,
                        images.FirstOrDefault(i => i.ColorId == id)?.ImageUrl)).ToArray(),
                m.Active.Select(v => v.SizeId).Distinct().OrderBy(id => sizeOrder.GetValueOrDefault(id, int.MaxValue))
                    .Select(id => bundle.SizeNames.GetValueOrDefault(id, "")).Where(n => n.Length > 0).ToArray(),
                m.Active.Any(v => bundle.AvailableFor(v.VariantId) > 0), p.Material,
                p.MaterialId is { } mid && materialDocs.TryGetValue(mid, out var material) ? Ref(material, "material_id") : null,
                (p.OccasionIds ?? []).Where(occasionDocs.ContainsKey).Select(id => Ref(occasionDocs[id], "occasion_id")).ToArray(),
                p.CreatedAt, p.CompareAtPrice, Discounts.Percent(p.CompareAtPrice, priceMin),
                rating.Count > 0 ? rating.Average : null, rating.Count);
        }).ToArray();

        return new PageResponse<ProductListItem>(items, q.Page, q.PageSize, total);
    }

    /// <summary>Average stars (1 decimal) and count of published reviews per product.</summary>
    private async Task<Dictionary<long, (double Average, int Count)>> RatingsAsync(IEnumerable<long> productIds)
    {
        var ids = productIds.Distinct().Select(id => (BsonValue)id).ToArray();
        if (ids.Length == 0) return [];
        var rows = await reviews.Aggregate()
            .Match(new BsonDocument { { "product_id", new BsonDocument("$in", new BsonArray(ids)) }, { "status", "published" } })
            .Group(new BsonDocument { { "_id", "$product_id" }, { "avg", new BsonDocument("$avg", "$rating") }, { "n", new BsonDocument("$sum", 1) } })
            .ToListAsync();
        return rows.ToDictionary(r => r["_id"].ToInt64(), r => (Math.Round(r["avg"].ToDouble(), 1), r["n"].ToInt32()));
    }

    // ---- Facets -----------------------------------------------------------------------------------

    /// <summary>Filter options for a category and/or search text: sizes, colours, materials and occasions that
    /// at least one active product in that scope sells, with product counts, plus the price range.</summary>
    public async Task<CatalogFacetsResponse> FacetsAsync(string? category, string? text)
    {
        var scope = await ScopeAsync(category, [], []);
        var bundle = await catalog.LoadForProductsAsync(scope);
        scope = await SearchAsync(scope, text, bundle);
        var sizeDocs = (await sizes.Find(Builders<SizeDocument>.Filter.Empty).ToListAsync()).ToDictionary(s => s.SizeId);
        var sizeCounts = new Dictionary<long, int>();
        var colorCounts = new Dictionary<long, int>();
        var prices = new List<double>();
        var counted = new List<ProductDocument>();
        foreach (var product in scope)
        {
            var active = bundle.VariantsByProduct.GetValueOrDefault(product.ProductId, []).Where(v => v.Status == "active").ToList();
            if (active.Count == 0) continue;
            counted.Add(product);
            foreach (var id in active.Select(v => v.SizeId).Distinct()) sizeCounts[id] = sizeCounts.GetValueOrDefault(id) + 1;
            foreach (var id in active.Select(v => v.ColorId).Distinct()) colorCounts[id] = colorCounts.GetValueOrDefault(id) + 1;
            prices.AddRange(active.Select(v => bundle.PriceFor(v)).Where(x => x is not null).Select(x => x!.Value));
        }

        FacetAttribute[] Attributes(IEnumerable<BsonDocument> docs, string idField, Func<ProductDocument, IEnumerable<long>> idsOf)
        {
            var counts = counted.SelectMany(p => idsOf(p).Distinct()).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
            return docs.Where(d => (d.GetValue("status", "active") is { IsString: true } st ? st.AsString : "active") == "active"
                    && counts.ContainsKey(d[idField].ToInt64()))
                .OrderBy(d => d.GetValue("display_order", int.MaxValue).ToInt32())
                .Select(d => new FacetAttribute(d[idField].ToInt64(), d["name"].AsString, d.GetValue("slug", "").AsString,
                    counts[d[idField].ToInt64()])).ToArray();
        }

        return new CatalogFacetsResponse(
            sizeCounts.Keys.Where(sizeDocs.ContainsKey).Select(id => sizeDocs[id])
                .OrderBy(s => s.DisplayOrder ?? (int)s.SizeId).ThenBy(s => s.SizeId)
                .Select(s => new FacetSize(s.SizeId, s.Name, s.SizeGroup ?? SizeGroups.Clothing, sizeCounts[s.SizeId])).ToArray(),
            colorCounts.Keys.Where(bundle.Colors.ContainsKey).Select(id => bundle.Colors[id]).OrderBy(c => c.ColorId)
                .Select(c => new FacetColor(c.ColorId, c.Name, c.Slug, c.HexCode, colorCounts[c.ColorId])).ToArray(),
            Attributes(await materials.Find(Builders<BsonDocument>.Filter.Empty).ToListAsync(), "material_id",
                p => p.MaterialId is { } m ? [m] : []),
            Attributes(await occasions.Find(Builders<BsonDocument>.Filter.Empty).ToListAsync(), "occasion_id",
                p => p.OccasionIds ?? []),
            prices.Count > 0 ? prices.Min() : null, prices.Count > 0 ? prices.Max() : null, counted.Count);
    }

    public static PublicRef Ref(BsonDocument d, string idField) =>
        new(d[idField].ToInt64(), d["name"].AsString, d.GetValue("slug", "").AsString);

    // ---- Size suggestion ---------------------------------------------------------------------------

    public async Task<SizeSuggestionResponse> SuggestSizeAsync(ProductDocument product, double? heightCm, double? weightKg)
    {
        var chart = await catalog.LoadSizeChartForProductAsync(product);
        var bundle = await catalog.LoadForProductsAsync([product]);
        var active = bundle.VariantsByProduct.GetValueOrDefault(product.ProductId, []).Where(v => v.Status == "active").ToList();
        var sold = active.Select(v => bundle.SizeNames.GetValueOrDefault(v.SizeId, "").ToUpperInvariant()).ToHashSet();
        var inStock = active.Where(v => bundle.AvailableFor(v.VariantId) > 0)
            .Select(v => bundle.SizeNames.GetValueOrDefault(v.SizeId, "").ToUpperInvariant()).ToHashSet();

        static double Gap(double value, double? min, double? max)
        {
            if (min is not null && value < min) return min.Value - value;
            if (max is not null && value > max) return value - max.Value;
            return 0;
        }

        var rows = (chart?.Items ?? []).Where(i => i.SizeLabel is not null).ToList();
        var usable = rows.Where(i => sold.Contains(i.SizeLabel!.ToUpperInvariant())).ToList();
        if (usable.Count == 0) usable = rows;

        var scored = new List<(SizeChartItemDocument Row, double Distance)>();
        foreach (var row in usable)
        {
            var hasHeight = row.HeightMinCm is not null || row.HeightMaxCm is not null;
            var hasWeight = row.WeightMinKg is not null || row.WeightMaxKg is not null;
            var asked = (heightCm is not null && hasHeight) || (weightKg is not null && hasWeight);
            if (!asked) continue; // this row has no range for what was asked
            var distance = 0.0;
            if (heightCm is { } h && hasHeight) distance += Gap(h, row.HeightMinCm, row.HeightMaxCm);
            if (weightKg is { } w && hasWeight) distance += Gap(w, row.WeightMinKg, row.WeightMaxKg);
            scored.Add((row, distance));
        }

        if (scored.Count == 0) return new SizeSuggestionResponse(null, "none", false, []);
        var ordered = scored.OrderBy(x => x.Distance).ThenByDescending(x => x.Row.DisplayOrder ?? 0).ThenByDescending(x => x.Row.SizeChartItemId).ToList();
        var best = ordered[0];
        return new SizeSuggestionResponse(best.Row.SizeLabel, best.Distance == 0 ? "exact" : "closest",
            inStock.Contains(best.Row.SizeLabel!.ToUpperInvariant()),
            ordered.Take(3).Select(x => new SizeSuggestionCandidate(x.Row.SizeLabel!, Math.Round(x.Distance, 1))).ToArray());
    }
}

internal static class PublicImages
{
    public static PublicImage From(ProductImageDocument i, int index) => new(
        i.ImageId, i.ImageUrl, i.AltText, i.ColorId, i.SortOrder ?? index, i.IsPrimary ?? index == 0,
        i.Width, i.Height, i.FocalX, i.FocalY, MediaEndpoints.Srcset(i.MediaFile, i.Widths));
}
