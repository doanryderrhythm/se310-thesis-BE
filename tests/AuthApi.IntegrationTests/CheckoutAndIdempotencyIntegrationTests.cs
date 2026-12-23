using System.Net;
using System.Net.Http.Json;
using AuthApi.Common;
using AuthApi.Features.Carts;
using AuthApi.Features.Orders;
using AuthApi.Features.Promotions;
using AuthApi.Features.Reports;
using MongoDB.Driver;
using Xunit;

namespace AuthApi.IntegrationTests;

public sealed class CheckoutAndIdempotencyIntegrationTests(ApiTestFactory factory) : IClassFixture<ApiTestFactory>
{
    [Fact]
    public async Task CheckoutWithCartAndPercentCoupon_PersistsImageSnapshotAndItemDiscounts()
    {
        var token = await factory.LoginAsync(ApiTestFactory.CustomerPhone);
        using var client = factory.CreateAuthorizedClient(token);

        var add1 = await client.PostAsJsonAsync("/api/cart/items", new AddCartItemRequest(1, 1));
        Assert.Equal(HttpStatusCode.OK, add1.StatusCode);
        var add2 = await client.PostAsJsonAsync("/api/cart/items", new AddCartItemRequest(3, 2));
        Assert.Equal(HttpStatusCode.OK, add2.StatusCode);

        using var orderRequest = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new PurchaseRequest(
                AddressId: null, Items: null, Code: "SALE10", CouponCode: null,
                UserCouponId: null, PaymentMethod: PaymentMethods.Cod, CustomerNote: "Giao giờ hành chính"))
        };
        orderRequest.Headers.Add("Idempotency-Key", "idem-cart-coupon-1");

        var orderRes = await client.SendAsync(orderRequest);
        Assert.Equal(HttpStatusCode.Created, orderRes.StatusCode);

        var purchase = await orderRes.Content.ReadFromJsonAsync<PurchaseResponse>(ApiTestFactory.JsonOptions);
        Assert.NotNull(purchase);
        Assert.Equal(500_000, purchase.Subtotal);
        Assert.Equal(50_000, purchase.DiscountAmount);
        Assert.Equal(50_000, purchase.Items.Sum(i => i.DiscountAmount));
        Assert.All(purchase.Items, item =>
            Assert.Equal(item.UnitPrice * item.Quantity - item.DiscountAmount, item.LineTotal));

        var dbItems = await factory.Database.GetCollection<OrderItemDocument>("order_items")
            .Find(i => i.OrderId == purchase.OrderId)
            .ToListAsync();
        Assert.Equal(2, dbItems.Count);
        Assert.All(dbItems, item => Assert.False(string.IsNullOrWhiteSpace(item.ImageUrlSnapshot)));
    }

    [Fact]
    public async Task ConcurrentDuplicateOrderWithSameIdempotencyKey_ReturnsSameOrderAndReservesStockOnce()
    {
        var token = await factory.LoginAsync(ApiTestFactory.CustomerPhone);
        using var client1 = factory.CreateAuthorizedClient(token);
        using var client2 = factory.CreateAuthorizedClient(token);

        var invBefore = await factory.Database.GetCollection<InventoryDocument>("inventory")
            .Find(i => i.VariantId == 2).FirstAsync();
        var reservedBefore = invBefore.QuantityReserved ?? 0;

        async Task<HttpResponseMessage> SendDuplicateAsync(HttpClient c)
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
            {
                Content = JsonContent.Create(new PurchaseRequest(
                    AddressId: 1,
                    Items: [new CouponItemRequest(2, 1)],
                    Code: null, CouponCode: null, UserCouponId: null,
                    PaymentMethod: PaymentMethods.Cod, CustomerNote: null))
            };
            msg.Headers.Add("Idempotency-Key", "idem-concurrent-key-99");
            return await c.SendAsync(msg);
        }

        var responses = await Task.WhenAll(SendDuplicateAsync(client1), SendDuplicateAsync(client2));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));

        var p1 = await responses[0].Content.ReadFromJsonAsync<PurchaseResponse>(ApiTestFactory.JsonOptions);
        var p2 = await responses[1].Content.ReadFromJsonAsync<PurchaseResponse>(ApiTestFactory.JsonOptions);
        Assert.Equal(p1!.OrderCode, p2!.OrderCode);
        Assert.Equal(p1.OrderId, p2.OrderId);

        var invAfter = await factory.Database.GetCollection<InventoryDocument>("inventory")
            .Find(i => i.VariantId == 2).FirstAsync();
        Assert.Equal(reservedBefore + 1, invAfter.QuantityReserved ?? 0);
    }

    [Fact]
    public async Task FreeShippingOrderDelivered_HasShippingDiscountAndConsistentReportRevenue()
    {
        var customerToken = await factory.LoginAsync(ApiTestFactory.CustomerPhone);
        using var customerClient = factory.CreateAuthorizedClient(customerToken);

        var orderRes = await customerClient.PostAsJsonAsync("/api/orders", new PurchaseRequest(
            AddressId: 1,
            Items: [new CouponItemRequest(2, 1)], // 200,000 VND (< 500k free-ship threshold)
            Code: "FREESHIPTEST", CouponCode: null, UserCouponId: null,
            PaymentMethod: PaymentMethods.Cod, CustomerNote: null));
        Assert.Equal(HttpStatusCode.Created, orderRes.StatusCode);

        var purchase = await orderRes.Content.ReadFromJsonAsync<PurchaseResponse>(ApiTestFactory.JsonOptions);
        Assert.Equal(30_000, purchase!.ShippingFee);
        Assert.Equal(30_000, purchase.ShippingDiscount);
        Assert.Equal(200_000, purchase.TotalAmount);

        var adminToken = await factory.LoginAsync(ApiTestFactory.AdminPhone);
        using var adminClient = factory.CreateAuthorizedClient(adminToken);

        foreach (var status in new[] { OrderStatuses.Confirmed, OrderStatuses.Packing, OrderStatuses.Shipping, OrderStatuses.Delivered })
        {
            var transitionRes = await adminClient.PostAsJsonAsync(
                $"/api/admin/orders/{purchase.OrderCode}/transitions",
                new TransitionRequest(status, null, null, null, null, null, null, null));
            Assert.Equal(HttpStatusCode.OK, transitionRes.StatusCode);
        }

        var today = VnTime.Today().ToString("yyyy-MM-dd");
        var reportRes = await adminClient.GetAsync($"/api/admin/reports?from={today}&to={today}&groupBy=day");
        Assert.Equal(HttpStatusCode.OK, reportRes.StatusCode);

        var report = await reportRes.Content.ReadFromJsonAsync<ReportResponse>(ApiTestFactory.JsonOptions);
        Assert.NotNull(report);
        Assert.Equal(report.Kpis.GrossRevenue, report.Kpis.MerchandiseRevenue + report.Kpis.ShippingRevenue);
        Assert.Equal(0, report.Kpis.ShippingRevenue);
        Assert.True(report.Kpis.DeliveredCount >= 1);
    }
}
