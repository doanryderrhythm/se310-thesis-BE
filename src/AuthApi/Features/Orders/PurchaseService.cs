using AuthApi.Data;
using AuthApi.Features.Carts;
using AuthApi.Features.Customers;
using AuthApi.Features.Inventory;
using AuthApi.Features.Products;
using AuthApi.Features.Promotions;
using MongoDB.Driver;

namespace AuthApi.Features.Orders;

internal sealed class PurchaseService(
    IMongoDatabase db,
    CounterService counters,
    InventoryService stock,
    CouponService coupons)
{
    private readonly IMongoCollection<OrderDocument> orders = db.GetCollection<OrderDocument>("orders");
    private readonly IMongoCollection<OrderItemDocument> orderItems = db.GetCollection<OrderItemDocument>("order_items");
    private readonly IMongoCollection<OrderStatusHistoryDocument> history =
        db.GetCollection<OrderStatusHistoryDocument>("order_status_history");
    private readonly IMongoCollection<CartDocument> carts = db.GetCollection<CartDocument>("carts");
    private readonly IMongoCollection<CartItemDocument> cartItems = db.GetCollection<CartItemDocument>("cart_items");
    private readonly IMongoCollection<DeliveryAddressDocument> addresses =
        db.GetCollection<DeliveryAddressDocument>("addresses");
    private readonly ProductCatalogService catalog = new(db);

    public async Task<(PurchaseResponse? Response, IResult? Error)> PurchaseAsync(
        long userId, PurchaseRequest request, string? idempotencyKey)
    {
        idempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (idempotencyKey is { Length: > 128 })
        {
            return (null, Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["idempotencyKey"] = ["Idempotency-Key must be at most 128 characters."]
            }));
        }

        if (idempotencyKey is not null)
        {
            var existing = await orders.Find(o =>
                o.UserId == userId && o.IdempotencyKey == idempotencyKey).FirstOrDefaultAsync();
            if (existing is not null)
                return (await BuildWinnerResponseAsync(existing), null);
        }

        var (response, error) = await PlaceAsync(userId, request, idempotencyKey);
        if (error is null || string.IsNullOrWhiteSpace(idempotencyKey)) return (response, error);

        // The same request sent twice at once: this copy lost to the other one (cart emptied, coupon or stock
        // already taken), so answer with the order the other copy is saving.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var saved = await orders.Find(o =>
                o.UserId == userId && o.IdempotencyKey == idempotencyKey).FirstOrDefaultAsync();
            if (saved is not null && await orderItems.Find(i => i.OrderId == saved.OrderId).AnyAsync())
                return (await BuildResponseAsync(saved), null);
            await Task.Delay(100);
        }

        return (null, error);
    }

    private async Task<(PurchaseResponse? Response, IResult? Error)> PlaceAsync(
        long userId, PurchaseRequest request, string? idempotencyKey)
    {
        var errors = new Dictionary<string, string[]>();
        var paymentMethod = (request.PaymentMethod ?? PaymentMethods.Cod).Trim().ToLowerInvariant();
        if (paymentMethod is not (PaymentMethods.Cod or PaymentMethods.BankTransfer))
            errors["paymentMethod"] = ["paymentMethod must be cod or bank_transfer."];

        var note = string.IsNullOrWhiteSpace(request.CustomerNote) ? null : request.CustomerNote.Trim();
        if (note?.Length > 1000) errors["customerNote"] = ["Customer note must be at most 1000 characters."];

        CouponItemRequest[] items;
        // Buying from the cart only takes the lines the customer ticked (a missing flag counts as ticked).
        var fromCart = request.Items is not { Length: > 0 };
        if (request.Items is { Length: > 0 })
        {
            items = request.Items;
        }
        else
        {
            var cart = await carts.Find(c => c.UserId == userId && c.Status == "active").FirstOrDefaultAsync();
            if (cart is null)
                items = [];
            else
                items = (await cartItems.Find(i => i.CartId == cart.CartId).ToListAsync())
                    .Where(i => i.Selected != false)
                    .Select(i => new CouponItemRequest(i.VariantId, i.Quantity)).ToArray();
        }

        if (items.Length is < 1 or > CheckoutPricing.MaxCartLines)
            errors["items"] = ["The cart must contain between 1 and 50 purchasable items."];
        var normalizedItems = new List<CouponItemRequest>();
        var requested = new Dictionary<long, int>();
        foreach (var item in items)
        {
            if (item.VariantId is null or < 1)
            {
                errors["items"] = ["Each item requires a valid variantId."];
                continue;
            }
            if (item.Quantity is null or < 1 or > CartService.MaxQuantityPerAdd)
            {
                errors["items"] = ["Each item quantity must be between 1 and 99."];
                continue;
            }
            requested[item.VariantId.Value] = requested.GetValueOrDefault(item.VariantId.Value) + item.Quantity.Value;
        }
        foreach (var (variantId, quantity) in requested)
            normalizedItems.Add(new CouponItemRequest(variantId, quantity));
        if (normalizedItems.Count > CheckoutPricing.MaxCartLines)
            errors["items"] = ["The cart must contain no more than 50 distinct variants."];

        DeliveryAddressDocument? address = null;
        if (request.AddressId is { } addressId)
            address = await addresses.Find(a => a.AddressId == addressId && a.UserId == userId).FirstOrDefaultAsync();
        else
            address = await addresses.Find(a => a.UserId == userId)
                .SortByDescending(a => a.IsDefault).ThenBy(a => a.AddressId).FirstOrDefaultAsync();
        if (address is null)
            errors["addressId"] = ["A valid delivery address is required."];
        if (errors.Count > 0) return (null, Results.ValidationProblem(errors));

        var bundle = await catalog.LoadForVariantsAsync(requested.Keys.ToArray());
        var snapshots = new List<(long VariantId, long ProductId, long CategoryId, string? ProductName, string? Sku,
            string? ImageUrl, string? Size, string? Color, int Quantity, double UnitPrice, double Gross)>();
        foreach (var (variantId, quantity) in requested)
        {
            if (!bundle.VariantsById.TryGetValue(variantId, out var variant)
                || variant.Status != "active"
                || bundle.Products.GetValueOrDefault(variant.ProductId) is not { Status: "active" } product)
            {
                return (null, Results.Conflict(new { message = $"Variant {variantId} is not available." }));
            }
            var available = bundle.AvailableFor(variantId);
            if (quantity > available)
            {
                return (null, Results.Conflict(new
                {
                    message = $"Only {available} item(s) available for variant {variantId}.",
                    variantId,
                    availableQuantity = available
                }));
            }
            var price = bundle.PriceFor(variant);
            if (price is null)
                return (null, Results.Conflict(new { message = $"Variant {variantId} has no valid price." }));
            bundle.Colors.TryGetValue(variant.ColorId, out var color);
            var imageUrl = PickSnapshotImageUrl(bundle.ImagesByProduct.GetValueOrDefault(variant.ProductId), variant.ColorId);
            snapshots.Add((variantId, variant.ProductId, product.CategoryId, product.Name, variant.Sku,
                imageUrl, bundle.SizeNames.GetValueOrDefault(variant.SizeId), color?.Name,
                quantity, price.Value, price.Value * quantity));
        }

        var code = request.CouponCode ?? request.Code;
        var quote = string.IsNullOrWhiteSpace(code) && request.UserCouponId is null
            ? new CouponService.QuoteOutcome(null, null, null)
            : await coupons.QuoteAsync(userId, code, request.UserCouponId, normalizedItems);
        if (quote.ItemsError is not null)
            return (null, Results.ValidationProblem(new Dictionary<string, string[]> { ["items"] = [quote.ItemsError] }));
        if (quote.CouponError is not null)
            return (null, Results.ValidationProblem(new Dictionary<string, string[]> { ["couponCode"] = [quote.CouponError] }));
        var subtotal = snapshots.Sum(s => s.Gross);
        var discount = quote.Quote?.DiscountAmount ?? 0;
        var shippingFee = quote.Quote?.ShippingFee ?? (subtotal >= CheckoutPricing.FreeShippingThreshold ? 0 : CheckoutPricing.ShippingFee);
        var shippingDiscount = quote.Quote?.ShippingDiscount ?? 0;
        var total = subtotal - discount + shippingFee - shippingDiscount;
        var itemAllocations = OrderPricing.AllocateItemDiscounts(
            snapshots.Select(s => (s.VariantId, s.CategoryId, s.Gross)).ToArray(),
            discount,
            quote.Quote?.Coupon.AppliesTo,
            quote.Quote?.Coupon.CategoryIds);

        var now = DateTime.UtcNow;
        var orderId = await counters.NextAsync("orders");
        var orderCode = $"THM-{1000 + orderId}";
        var order = new OrderDocument
        {
            OrderId = orderId,
            OrderCode = orderCode,
            UserId = userId,
            CouponId = quote.Quote?.Coupon.CouponId,
            Status = OrderStatuses.Pending,
            PaymentMethod = paymentMethod,
            PaymentStatus = paymentMethod == PaymentMethods.Cod ? PaymentStatuses.Unpaid : PaymentStatuses.Pending,
            RecipientName = address!.RecipientName,
            RecipientPhone = address!.RecipientPhone,
            ShippingAddressLine = address!.AddressLine,
            ShippingWard = address!.Ward,
            ShippingDistrict = address!.District,
            ShippingProvince = address!.Province,
            ShippingPostalCode = null,
            ShippingProvinceCode = address!.ProvinceCode,
            ShippingDistrictCode = address!.DistrictCode,
            ShippingWardCode = address!.WardCode,
            Subtotal = subtotal,
            DiscountAmount = discount,
            ShippingFee = shippingFee,
            ShippingDiscount = shippingDiscount,
            TotalAmount = total,
            CustomerNote = note,
            PlacedAt = now,
            UpdatedAt = now,
            IdempotencyKey = idempotencyKey
        };

        var reserved = new List<(long VariantId, int Quantity)>();
        foreach (var line in snapshots)
        {
            if (!await stock.ReserveAsync(line.VariantId, line.Quantity, "order", orderId, userId))
            {
                foreach (var undo in reserved)
                    await stock.CompensateAsync(undo.VariantId, 0, -undo.Quantity, "order", orderId, userId);
                return (null, Results.Conflict(new { message = $"Stock changed for variant {line.VariantId}. Please retry." }));
            }
            reserved.Add((line.VariantId, line.Quantity));
        }

        if (quote.Quote is not null &&
            !await coupons.RedeemAsync(userId, quote.Quote.Coupon.CouponId,
                quote.Quote.UserCouponId, orderId, discount))
        {
            foreach (var undo in reserved)
                await stock.CompensateAsync(undo.VariantId, 0, -undo.Quantity, "order", orderId, userId);
            var retry = await coupons.QuoteAsync(userId, code, request.UserCouponId, normalizedItems);
            return (null, Results.ValidationProblem(new Dictionary<string, string[]>
                { ["couponCode"] = [retry.CouponError ?? "COUPON_LIMIT"] }));
        }

        var inserted = false;
        try
        {
            await orders.InsertOneAsync(order);
            inserted = true;
            var itemDocuments = new List<OrderItemDocument>(snapshots.Count);
            for (var i = 0; i < snapshots.Count; i++)
            {
                var line = snapshots[i];
                var (itemDiscount, lineTotal) = itemAllocations[i];
                itemDocuments.Add(new OrderItemDocument
                {
                    OrderItemId = await counters.NextAsync("order_items"),
                    OrderId = orderId,
                    VariantId = line.VariantId,
                    ProductId = line.ProductId,
                    ProductNameSnapshot = line.ProductName,
                    SkuSnapshot = line.Sku,
                    ImageUrlSnapshot = line.ImageUrl,
                    SizeSnapshot = line.Size,
                    ColorSnapshot = line.Color,
                    Quantity = line.Quantity,
                    UnitPrice = line.UnitPrice,
                    DiscountAmount = itemDiscount,
                    LineTotal = lineTotal
                });
            }
            await orderItems.InsertManyAsync(itemDocuments);
            await history.InsertOneAsync(new OrderStatusHistoryDocument
            {
                HistoryId = await counters.NextAsync("order_status_history"),
                OrderId = orderId,
                OldStatus = null,
                NewStatus = OrderStatuses.Pending,
                ChangedBy = userId,
                Note = "Customer placed order",
                ChangedAt = now
            });

            var activeCart = await carts.Find(c => c.UserId == userId && c.Status == "active").FirstOrDefaultAsync();
            if (activeCart is not null)
            {
                // Remove what was bought; ticked-off lines stay in the cart for later.
                var bought = snapshots.Select(l => l.VariantId).ToArray();
                await cartItems.DeleteManyAsync(i => i.CartId == activeCart.CartId
                    && (!fromCart || bought.Contains(i.VariantId)));
                if (!await cartItems.Find(i => i.CartId == activeCart.CartId).AnyAsync())
                {
                    await carts.UpdateOneAsync(c => c.CartId == activeCart.CartId,
                        MongoDB.Driver.Builders<CartDocument>.Update.Set(c => c.Status, "converted").Set(c => c.UpdatedAt, now));
                }
            }
        }
        catch (Exception exception)
        {
            if (quote.Quote is not null) await coupons.ReleaseAsync(orderId);
            foreach (var undo in reserved)
                await stock.CompensateAsync(undo.VariantId, 0, -undo.Quantity, "order", orderId, userId);
            // Same idempotency key as an order saved a moment ago; PurchaseAsync answers with that order.
            if (!inserted && exception is MongoWriteException { WriteError.Code: 11000 })
                return (null, Results.Conflict(new { message = "This order is already being placed." }));
            throw;
        }

        return (await BuildResponseAsync(order), null);
    }

    private static string? PickSnapshotImageUrl(ProductImageDocument[]? productImages, long colorId)
    {
        if (productImages is not { Length: > 0 }) return null;
        var ordered = productImages
            .Where(i => !string.IsNullOrWhiteSpace(i.ImageUrl))
            .OrderBy(i => i.SortOrder ?? int.MaxValue)
            .ThenBy(i => i.ImageId)
            .ToArray();
        if (ordered.Length == 0) return null;

        var match = ordered.FirstOrDefault(i => i.ColorId == colorId)
            ?? ordered.FirstOrDefault(i => i.IsPrimary == true)
            ?? ordered[0];
        return match.ImageUrl;
    }

    private async Task<PurchaseResponse> BuildWinnerResponseAsync(OrderDocument existing)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var response = await BuildResponseAsync(existing);
            if (response.Items.Length > 0) return response;
            await Task.Delay(25);
        }
        return await BuildResponseAsync(existing);
    }

    private async Task<PurchaseResponse> BuildResponseAsync(OrderDocument order)
    {
        var lines = await orderItems.Find(i => i.OrderId == order.OrderId).SortBy(i => i.OrderItemId).ToListAsync();
        var shippingDiscount = OrderPricing.ResolveShippingDiscount(
            order.Subtotal, order.DiscountAmount, order.ShippingFee, order.ShippingDiscount, order.TotalAmount);
        return new PurchaseResponse(
            order.OrderId, order.OrderCode, order.Status, order.PlacedAt,
            order.Subtotal, order.DiscountAmount, order.ShippingFee, shippingDiscount,
            order.TotalAmount, order.PaymentMethod ?? PaymentMethods.Cod,
            order.PaymentStatus ?? (order.PaymentMethod == PaymentMethods.Cod ? PaymentStatuses.Unpaid : PaymentStatuses.Pending),
            order.RecipientName ?? string.Empty, order.RecipientPhone ?? string.Empty,
            order.ShippingAddressLine ?? string.Empty, order.ShippingWard, order.ShippingDistrict,
            order.ShippingProvince, order.ShippingPostalCode, order.ShippingProvinceCode,
            order.ShippingDistrictCode, order.ShippingWardCode,
            lines.Select(i => new PurchaseItemResponse(
                i.VariantId, i.ProductId, i.ProductNameSnapshot, i.SkuSnapshot, i.SizeSnapshot,
                i.ColorSnapshot, i.Quantity, i.UnitPrice, i.DiscountAmount, i.LineTotal)).ToArray());
    }
}
