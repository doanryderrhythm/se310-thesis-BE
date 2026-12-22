using AuthApi.Common;
using AuthApi.Features.Catalog;
using AuthApi.Features.Promotions;
using AuthApi.Features.Returns;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AuthApi.Features.Products;

internal sealed record ProductDetailVariantResponse(
    long VariantId, string? Sku, string? Size, string? Color, string? HexCode,
    double? Price, string? Status, int QuantityOnHand, int QuantityReserved,
    int AvailableQuantity, bool InStock, long SizeId = 0, long ColorId = 0);

internal sealed record SizeChartItemResponse(
    string? SizeLabel, double? ChestCm, double? WaistCm, double? HipCm, double? LengthCm, string? Notes,
    double? HeightMinCm = null, double? HeightMaxCm = null, double? WeightMinKg = null, double? WeightMaxKg = null);

internal sealed record SizeChartResponse(
    long SizeChartId, string? Name, string? Description, SizeChartItemResponse[] Items);

internal sealed record ProductDetailResponse(
    long ProductId, long CategoryId, string? CategoryName, string Name, string? Description,
    string? Material, double? BasePrice, string? Status,
    PublicImage[] Images, ProductDetailVariantResponse[] Variants,
    int TotalAvailableQuantity, SizeChartResponse? SizeChart,
    string? Slug = null, PublicRef? MaterialGroup = null, PublicRef[]? Occasions = null, string? CareInstructions = null,
    double? CompareAtPrice = null, int? DiscountPercent = null);

internal sealed record ChatRequest(string Message, string? ProductId = null);

internal sealed record ChatProduct(
    long ProductId, string? Slug, string Name, double? PriceMin, double? PriceMax,
    string? ImageUrl, string[] Sizes, bool InStock, ChatSizeRecommendation? SizeRecommendation = null);

internal sealed record ChatSizeRecommendation(
    string? SuggestedSize, string MatchType, bool InStock, SizeSuggestionCandidate[] Candidates);

internal sealed record ChatResponse(
    string Reply, ChatProduct[] Products, ChatSizeRecommendation? SizeRecommendation);

internal static class ProductEndpoints
{
    private static readonly HashSet<string> ChatRequestWords = new(StringComparer.Ordinal)
    {
        "tim", "kiem", "san", "pham", "cho", "toi", "minh", "muon", "xem", "giup",
        "voi", "shop", "loai", "hang", "nao", "nhe", "hay", "co", "khong", "duoc",
        "mot", "vai", "cac", "nhung", "the", "cua", "ban", "dang", "can"
    };

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    public static void MapProductEndpoints(this IEndpointRouteBuilder app, IMongoDatabase db, IConfiguration configuration)
    {
        var catalog = new ProductCatalogService(db);
        var listing = new ProductListService(db);
        var categoryCollection = db.GetCollection<CategoryDocument>("categories");
        var sizeCollection = db.GetCollection<SizeDocument>("sizes");
        var materials = db.GetCollection<BsonDocument>("materials");
        var occasions = db.GetCollection<BsonDocument>("occasions");

        async Task<ProductDetailResponse?> BuildDetailAsync(ProductDocument product)
        {
            var bundle = await catalog.LoadForProductsAsync([product]);
            var variants = bundle.VariantsByProduct.GetValueOrDefault(product.ProductId, [])
                .Where(v => v.Status == "active")
                .Select(v =>
                {
                    bundle.Colors.TryGetValue(v.ColorId, out var color);
                    bundle.Inventory.TryGetValue(v.VariantId, out var stock);
                    var available = bundle.AvailableFor(v.VariantId);
                    return new ProductDetailVariantResponse(
                        v.VariantId, v.Sku, bundle.SizeNames.GetValueOrDefault(v.SizeId),
                        color?.Name, color?.HexCode, v.Price ?? product.BasePrice, v.Status,
                        stock?.QuantityOnHand ?? 0, stock?.QuantityReserved ?? 0,
                        available, available > 0, v.SizeId, v.ColorId);
                }).ToArray();

            SizeChartResponse? chartResponse = null;
            var chart = await catalog.LoadSizeChartForProductAsync(product);
            if (chart is { } found)
            {
                chartResponse = new SizeChartResponse(
                    found.Chart.SizeChartId, found.Chart.Name, found.Chart.Description,
                    found.Items.Select(i => new SizeChartItemResponse(
                        i.SizeLabel, i.ChestCm, i.WaistCm, i.HipCm, i.LengthCm, i.Notes,
                        i.HeightMinCm, i.HeightMaxCm, i.WeightMinKg, i.WeightMaxKg)).ToArray());
            }

            PublicRef? materialGroup = null;
            if (product.MaterialId is { } mid)
            {
                var doc = await materials.Find(Builders<BsonDocument>.Filter.Eq("material_id", mid)).FirstOrDefaultAsync();
                if (doc is not null) materialGroup = ProductListService.Ref(doc, "material_id");
            }
            var occasionRefs = Array.Empty<PublicRef>();
            if (product.OccasionIds is { Count: > 0 } ids)
            {
                var docs = await occasions.Find(Builders<BsonDocument>.Filter.In("occasion_id", ids)).ToListAsync();
                occasionRefs = [.. docs.OrderBy(d => d.GetValue("display_order", int.MaxValue).ToInt32())
                    .Select(d => ProductListService.Ref(d, "occasion_id"))];
            }

            return new ProductDetailResponse(
                product.ProductId, product.CategoryId, bundle.CategoryNames.GetValueOrDefault(product.CategoryId),
                product.Name, product.Description, product.Material, product.BasePrice, product.Status,
                bundle.ImagesByProduct.GetValueOrDefault(product.ProductId, [])
                    .Select((i, index) => PublicImages.From(i, index)).ToArray(),
                variants, variants.Sum(v => v.AvailableQuantity), chartResponse,
                product.Slug, materialGroup, occasionRefs, product.CareInstructions,
                product.CompareAtPrice,
                Discounts.Percent(product.CompareAtPrice, variants.Select(v => v.Price).Where(x => x is not null).DefaultIfEmpty(product.BasePrice).Min()));
        }

        // ---- Product list and lookups -------------------------------------------------------------

        app.MapGet("/api/categories", async () => Results.Ok(await listing.CategoriesAsync()));
        app.MapGet("/api/materials", async () => Results.Ok(await listing.AttributesAsync(AttributeKind.Material)));
        app.MapGet("/api/occasions", async () => Results.Ok(await listing.AttributesAsync(AttributeKind.Occasion)));

        app.MapGet("/api/products", async (HttpContext context, string? q, string? category, double? minPrice,
            double? maxPrice, bool? inStock, string? sort, int? page, int? pageSize) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (q is { Length: > 100 }) errors["q"] = ["Search text must be at most 100 characters."];
            if (minPrice is < 0) errors["minPrice"] = ["Minimum price must be 0 or greater."];
            if (maxPrice is < 0) errors["maxPrice"] = ["Maximum price must be 0 or greater."];
            if (minPrice is not null && maxPrice is not null && minPrice > maxPrice)
                errors["maxPrice"] = ["Maximum price must not be lower than the minimum price."];
            var sortKey = !string.IsNullOrWhiteSpace(sort) ? sort.Trim()
                : string.IsNullOrWhiteSpace(q) ? "newest" : "relevance";
            if (!ProductListService.Sorts.Contains(sortKey))
                errors["sort"] = [$"Sort must be one of: {string.Join(", ", ProductListService.Sorts)}."];
            var badPaging = Paging.TryGet(page, pageSize, out var p, out var ps, defaultSize: 12, maxSize: 48);
            if (badPaging is not null) return badPaging;
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            string[] Many(string key) => context.Request.Query[key].SelectMany(v => (v ?? "").Split(',')).ToArray();
            var query = new ProductListQuery(q, category, Many("size"), Many("material"), Many("occasion"),
                minPrice, maxPrice, inStock == true, sortKey, p, ps, Many("color"));
            return Results.Ok(await listing.ListAsync(query));
        });

        app.MapGet("/api/catalog/facets", async (string? category, string? q) =>
        {
            if (q is { Length: > 100 }) return Invalid("q", "Search text must be at most 100 characters.");
            return Results.Ok(await listing.FacetsAsync(category, q));
        });

        // ---- Detail ----------------------------------------------------------------------------------

        app.MapGet("/api/products/{productId:long}", async (long productId) =>
        {
            var product = await catalog.FindProductAsync(productId);
            if (product is null || product.Status != "active")
                return Results.NotFound(new { message = "Product not found." });
            return Results.Ok(await BuildDetailAsync(product));
        });

        app.MapGet("/api/products/slug/{slug}", async (string slug) =>
        {
            var product = await db.GetCollection<ProductDocument>("products")
                .Find(x => x.Slug == slug && x.Status == "active").FirstOrDefaultAsync();
            return product is null
                ? Results.NotFound(new { message = "Product not found." })
                : Results.Ok(await BuildDetailAsync(product));
        });

        app.MapGet("/api/products/{productId:long}/size-suggestion", async (long productId, double? heightCm, double? weightKg) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (heightCm is null && weightKg is null) errors["heightCm"] = ["Send heightCm, weightKg or both."];
            if (heightCm is < 50 or > 250) errors["heightCm"] = ["Height must be between 50 and 250 cm."];
            if (weightKg is < 10 or > 250) errors["weightKg"] = ["Weight must be between 10 and 250 kg."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            var product = await catalog.FindProductAsync(productId);
            if (product is null || product.Status != "active")
                return Results.NotFound(new { message = "Product not found." });
            return Results.Ok(await listing.SuggestSizeAsync(product, heightCm, weightKg));
        });

        app.MapGet("/api/size-charts/{id:long}", async (long id) =>
        {
            var chart = await catalog.LoadSizeChartAsync(id);
            if (chart is not { } found) return Results.NotFound(new { message = "Size chart not found." });
            return Results.Ok(new SizeChartResponse(found.Chart.SizeChartId, found.Chart.Name, found.Chart.Description,
                found.Items.Select(i => new SizeChartItemResponse(i.SizeLabel, i.ChestCm, i.WaistCm, i.HipCm, i.LengthCm,
                    i.Notes, i.HeightMinCm, i.HeightMaxCm, i.WeightMinKg, i.WeightMaxKg)).ToArray()));
        });

        app.MapPost("/api/chat", async (ChatRequest request) =>
        {
            var message = (request.Message ?? "").Trim();
            if (message.Length == 0)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["message"] = ["Nhập nội dung tin nhắn."] });
            if (message.Length > 500)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["message"] = ["Tin nhắn tối đa 500 ký tự."] });

            static double? ParseMeasurement(string text, params string[] patterns)
            {
                foreach (var pattern in patterns)
                {
                    var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
                    if (match.Success && double.TryParse(match.Groups["value"].Value,
                        CultureInfo.InvariantCulture, out var value))
                        return value;
                }
                return null;
            }

            static string FormatMeasurement(double? value) =>
                value?.ToString(CultureInfo.InvariantCulture) ?? "—";

            static double? ParseHeight(string text)
            {
                var compact = Regex.Match(text,
                    @"(?<!\d)(?<meters>\d)\s*m(?:et(?:re|er)?)?\s*(?<centimeters>\d{1,2})(?!\d)",
                    RegexOptions.IgnoreCase);
                if (compact.Success
                    && int.TryParse(compact.Groups["meters"].Value, out var meters)
                    && int.TryParse(compact.Groups["centimeters"].Value, out var centimeters))
                {
                    var result = meters * 100 + centimeters;
                    if (result is >= 50 and <= 250) return result;
                }

                var decimalMeter = Regex.Match(text,
                    @"(?<!\d)(?<value>\d+(?:[.,]\d+)?)\s*(?:m|met(?:re|er)?)(?![a-z])",
                    RegexOptions.IgnoreCase);
                if (decimalMeter.Success)
                {
                    var valueText = decimalMeter.Groups["value"].Value.Replace(',', '.');
                    if (double.TryParse(valueText, NumberStyles.Float, CultureInfo.InvariantCulture, out var decimalMeters))
                    {
                        var result = decimalMeters * 100;
                        if (result is >= 50 and <= 250) return result;
                    }
                }

                return null;
            }

            var folded = Text.Fold(message).ToLowerInvariant();
            var asksForSize = folded.Contains("size") || folded.Contains("kich thuoc") || folded.Contains("kich co")
                || folded.Contains("nen mac") || folded.Contains("recommend")
                || folded.Contains("fit me") || folded.Contains("what size");
            var heightCm = ParseMeasurement(folded,
                @"(?<value>\d{2,3})\s*(cm|centimet)",
                @"cao\s*(?<value>\d{2,3})") ?? ParseHeight(message);
            var weightKg = ParseMeasurement(folded,
                @"(?<value>\d{2,3})\s*(kg|kilo|kilogram)",
                @"(?:nang|can nang)\s*(?<value>\d{2,3})");

            ProductDocument? selectedProduct = null;
            if (!string.IsNullOrWhiteSpace(request.ProductId))
            {
                selectedProduct = long.TryParse(request.ProductId, out var productId)
                    ? await catalog.FindProductAsync(productId)
                    : await db.GetCollection<ProductDocument>("products")
                        .Find(p => p.Slug == request.ProductId && p.Status == "active").FirstOrDefaultAsync();
            }

            ChatSizeRecommendation? recommendation = null;
            if (selectedProduct is not null && (heightCm is not null || weightKg is not null))
            {
                var suggested = await listing.SuggestSizeAsync(selectedProduct, heightCm, weightKg);
                recommendation = new ChatSizeRecommendation(
                    suggested.SuggestedSize, suggested.MatchType, suggested.InStock, suggested.Candidates);
            }

            static bool ContainsPhrase(string text, string phrase) =>
                phrase.Length > 0 && $" {text} ".Contains($" {phrase} ", StringComparison.Ordinal);

            var categorySearchMessage = Regex.Replace(folded,
                @"(?<![\p{L}\p{N}])cho\s+tui(?![\p{L}\p{N}])", " ");
            var normalizedMessage = ProductSearch.NormalizePhrase(categorySearchMessage);
            var sizeTokens = Array.Empty<string>();
            var sizeMatchText = string.Empty;
            var sizePatternPrefix = @"(?<![\p{L}\p{N}])(?:size|co|kich thuoc|kich co)\s+";
            if (Regex.IsMatch(normalizedMessage, sizePatternPrefix, RegexOptions.CultureInvariant))
            {
                var activeSizes = await sizeCollection.Find(s => s.Status == null || s.Status == "active").ToListAsync();
                foreach (var size in activeSizes
                    .Select(s => (Size: s, Label: Regex.Replace(Text.Fold(s.Name), @"[\p{P}\p{S}]+", " ").Trim()))
                    .Where(s => s.Label.Length > 0)
                    .OrderByDescending(s => s.Label.Length))
                {
                    var match = Regex.Match(normalizedMessage,
                        sizePatternPrefix + Regex.Escape(size.Label) + @"(?![\p{L}\p{N}])",
                        RegexOptions.CultureInvariant);
                    if (!match.Success) continue;
                    sizeTokens = [size.Size.Name];
                    sizeMatchText = match.Value;
                    break;
                }
            }
            if (sizeTokens.Length > 0) asksForSize = true;
            var categories = await categoryCollection.Find(c => c.Status == null || c.Status == "active").ToListAsync();
            var categoryMatches = categories
                .SelectMany(category => new[]
                {
                    (Category: category, Phrase: ProductSearch.NormalizePhrase(category.Name)),
                    (Category: category, Phrase: ProductSearch.NormalizePhrase(category.Slug))
                })
                .Where(candidate => ContainsPhrase(normalizedMessage, candidate.Phrase))
                .OrderByDescending(candidate => candidate.Phrase.Length)
                .ToList();
            var matchedCategory = categoryMatches.Count > 0 ? categoryMatches[0].Category : null;
            var isAccessoryRequest = ContainsPhrase(normalizedMessage, "phu kien")
                || ContainsPhrase(normalizedMessage, "accessory")
                || ContainsPhrase(normalizedMessage, "accessories");

            var remainingQuery = normalizedMessage;
            if (sizeMatchText.Length > 0)
                remainingQuery = remainingQuery.Replace(sizeMatchText, " ", StringComparison.Ordinal);
            if (categoryMatches.Count > 0)
                remainingQuery = remainingQuery.Replace(categoryMatches[0].Phrase, " ", StringComparison.Ordinal);
            if (isAccessoryRequest)
            {
                remainingQuery = remainingQuery
                    .Replace("phu kien", " ", StringComparison.Ordinal)
                    .Replace("accessory", " ", StringComparison.Ordinal)
                    .Replace("accessories", " ", StringComparison.Ordinal);
            }

            var searchText = string.Join(' ', remainingQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(word => !ChatRequestWords.Contains(word)));
            if (searchText.Length == 0 && matchedCategory is not null)
                searchText = matchedCategory.Name;
            if (searchText.Length == 0) searchText = null;
            var categorySlug = matchedCategory?.Slug;
            var categoryId = matchedCategory?.CategoryId;

            var page = await listing.ListAsync(new ProductListQuery(
                searchText, categorySlug ?? categoryId?.ToString(), sizeTokens, [], [], null, null, false,
                searchText is null ? "newest" : "relevance", 1, 6,
                CategoryGroup: matchedCategory is null && isAccessoryRequest ? CategoryGroups.Accessory : null));
            var chatProductList = new List<ChatProduct>();
            foreach (var item in page.Items.Take(5))
            {
                ChatSizeRecommendation? productRecommendation = null;
                if (string.IsNullOrWhiteSpace(request.ProductId) && asksForSize
                    && (heightCm is not null || weightKg is not null))
                {
                    var product = await catalog.FindProductAsync(item.ProductId);
                    if (product is not null)
                    {
                        var suggested = await listing.SuggestSizeAsync(product, heightCm, weightKg);
                        productRecommendation = new ChatSizeRecommendation(
                            suggested.SuggestedSize, suggested.MatchType, suggested.InStock, suggested.Candidates);
                    }
                }

                chatProductList.Add(new ChatProduct(
                    item.ProductId, item.Slug, item.Name, item.PriceMin, item.PriceMax,
                    item.Image?.ImageUrl, item.Sizes, item.InStock, productRecommendation));
            }
            var chatProducts = chatProductList.ToArray();

            string reply;
            if (recommendation is not null)
            {
                reply = recommendation.SuggestedSize is null
                    ? $"Mình chưa có dữ liệu size phù hợp cho sản phẩm này. Chiều cao/cân nặng của bạn: {FormatMeasurement(heightCm)} cm / {FormatMeasurement(weightKg)} kg."
                    : $"Với {FormatMeasurement(heightCm)} cm và {FormatMeasurement(weightKg)} kg, size gợi ý là {recommendation.SuggestedSize}" +
                      (recommendation.MatchType == "exact" ? " (phù hợp số đo)." : " (gần nhất với số đo).") +
                      (recommendation.InStock ? " Size này đang còn hàng." : " Size này hiện hết hàng.");
            }
            else if (selectedProduct is null && asksForSize && (heightCm is not null || weightKg is not null))
            {
                reply = "Size phụ thuộc vào từng thiết kế và bảng số đo của sản phẩm. " +
                        "Bạn hãy mở hoặc chọn một sản phẩm cụ thể, rồi gửi lại chiều cao (cm) và cân nặng (kg), " +
                        "ví dụ: cao 165 cm, nặng 55 kg.";
            }
            else if (selectedProduct is null && (heightCm is not null || weightKg is not null))
            {
                reply = "Để gợi ý size chính xác, bạn hãy mở hoặc chọn một sản phẩm cụ thể trước. " +
                        "Sau đó hãy cho mình biết chiều cao (cm) và cân nặng (kg), ví dụ: cao 165 cm, nặng 55 kg.";
            }
            else if (selectedProduct is null && asksForSize)
            {
                reply = "Bạn hãy mở hoặc chọn sản phẩm cụ thể cần tư vấn, sau đó cho mình chiều cao (cm) " +
                        "và cân nặng (kg), ví dụ: cao 165 cm, nặng 55 kg.";
            }
            else if (selectedProduct is not null)
            {
                reply = "Bạn cho mình biết chiều cao (cm) và cân nặng (kg), ví dụ: cao 165 cm, nặng 55 kg.";
            }
            else if (asksForSize && (heightCm is not null || weightKg is not null) && chatProducts.Length > 0)
            {
                reply = $"Dựa trên số đo của bạn ({FormatMeasurement(heightCm)} cm / {FormatMeasurement(weightKg)} kg), mình đã thêm gợi ý size cho từng sản phẩm bên dưới.";
            }
            else if (sizeTokens.Length > 0 && chatProducts.Length > 0)
            {
                reply = $"Mình tìm thấy một số sản phẩm có size {string.Join(", ", sizeTokens)} phù hợp:";
            }
            else if (chatProducts.Length > 0)
            {
                reply = searchText is null
                    ? isAccessoryRequest
                        ? "Mình tìm thấy một số phụ kiện phù hợp:"
                        : "Mình đã tìm một số sản phẩm phù hợp để bạn tham khảo:"
                    : $"Mình tìm thấy một số {searchText} phù hợp:";
            }
            else
            {
                reply = sizeTokens.Length > 0
                    ? $"Hiện mình chưa tìm thấy sản phẩm có size {string.Join(", ", sizeTokens)} phù hợp. Bạn thử đổi kích cỡ nhé."
                    : "Hiện mình chưa tìm thấy sản phẩm phù hợp. Bạn mô tả loại sản phẩm, ví dụ: áo sơ mi, váy, quần denim hoặc phụ kiện.";
            }

            return Results.Ok(new ChatResponse(reply, chatProducts, recommendation));
        });

        // ---- Store policies ----------------------------------------------------------------------------

        app.MapGet("/api/storefront/policies", () =>
        {
            string? Setting(string key) => string.IsNullOrWhiteSpace(configuration[$"Store:{key}"]) ? null : configuration[$"Store:{key}"];
            var hasBank = Setting("BankAccountNumber") is not null;
            return Results.Ok(new
            {
                currency = "VND",
                shippingFee = CheckoutPricing.ShippingFee,
                freeShippingThreshold = CheckoutPricing.FreeShippingThreshold,
                returnWindowDays = ReturnService.ReturnWindowDays,
                maxDeliveryAttempts = Orders.OrderStateMachine.MaxDeliveryAttempts,
                customerCancelStatuses = new[] { "pending", "confirmed" },
                paymentMethods = new object[]
                {
                    new { code = "cod", label = "Thanh toán khi nhận hàng" },
                    new { code = "bank_transfer", label = "Chuyển khoản ngân hàng" }
                },
                bankTransfer = hasBank
                    ? new
                    {
                        bankName = Setting("BankName"), accountNumber = Setting("BankAccountNumber"),
                        accountName = Setting("BankAccountName"),
                        note = "Ghi mã đơn hàng vào nội dung chuyển khoản. Shop xác nhận thanh toán thủ công."
                    }
                    : null,
                store = new { name = Setting("Name") ?? "Themis Fashion Studio", address = Setting("Address"), phone = Setting("Phone") },
                imageStandard = ImageStandard.Describe()
            });
        });
    }
}
