using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AuthApi.Features.Catalog;
using AuthApi.Features.Orders;
using AuthApi.Features.Promotions;
using AuthApi.Features.Returns;
using Xunit;

namespace AuthApi.IntegrationTests;

public sealed class ReturnEvidenceAndRefundIntegrationTests(ApiTestFactory factory) : IClassFixture<ApiTestFactory>
{
    [Fact]
    public async Task DeliveredDiscountedOrder_ReturnWithEvidenceImage_ServesWebpAndRefundsPostDiscountAmount()
    {
        var customerToken = await factory.LoginAsync(ApiTestFactory.CustomerPhone);
        using var customerClient = factory.CreateAuthorizedClient(customerToken);

        // 2 units * 200,000 = 400,000 subtotal; SALE10 => 40,000 discount => paid 360,000 (180,000 / unit).
        var orderRes = await customerClient.PostAsJsonAsync("/api/orders", new PurchaseRequest(
            AddressId: 1,
            Items: [new CouponItemRequest(1, 2)],
            Code: "SALE10", CouponCode: null, UserCouponId: null,
            PaymentMethod: PaymentMethods.Cod, CustomerNote: null));
        Assert.Equal(HttpStatusCode.Created, orderRes.StatusCode);
        var order = await orderRes.Content.ReadFromJsonAsync<PurchaseResponse>(ApiTestFactory.JsonOptions);

        var adminToken = await factory.LoginAsync(ApiTestFactory.AdminPhone);
        using var adminClient = factory.CreateAuthorizedClient(adminToken);

        foreach (var status in new[] { OrderStatuses.Confirmed, OrderStatuses.Packing, OrderStatuses.Shipping, OrderStatuses.Delivered })
        {
            var transitionRes = await adminClient.PostAsJsonAsync(
                $"/api/admin/orders/{order!.OrderCode}/transitions",
                new TransitionRequest(status, null, null, null, null, null, null, null));
            Assert.Equal(HttpStatusCode.OK, transitionRes.StatusCode);
        }

        var detailRes = await adminClient.GetAsync($"/api/admin/orders/{order!.OrderCode}");
        Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);
        var orderDetail = await detailRes.Content.ReadFromJsonAsync<AdminOrderDetail>(ApiTestFactory.JsonOptions);
        var orderItemId = orderDetail!.Items[0].OrderItemId;

        // Upload real in-memory PNG as return evidence.
        var pngBytes = ApiTestFactory.CreateValidPng(300, 200);
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(pngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "file", "defect-evidence.png");

        var uploadRes = await customerClient.PostAsync("/api/customers/me/uploads/images", form);
        Assert.Equal(HttpStatusCode.Created, uploadRes.StatusCode);
        var uploaded = await uploadRes.Content.ReadFromJsonAsync<EvidenceUploadResponse>(ApiTestFactory.JsonOptions);
        Assert.NotNull(uploaded);
        Assert.EndsWith(".webp", uploaded.Url);

        // Create return for 1 unit (post-discount refund = 180,000, NOT pre-discount 200,000).
        var createReturnRes = await customerClient.PostAsJsonAsync("/api/customers/me/returns",
            new CreateReturnRequest(
                order.OrderCode,
                "defective",
                "Sản phẩm bị lỗi đường may ở tay áo cần hoàn trả.",
                [new ReturnItemInput(orderItemId, 1)],
                [uploaded.MediaId]));
        Assert.Equal(HttpStatusCode.Created, createReturnRes.StatusCode);
        var createdReturn = await createReturnRes.Content.ReadFromJsonAsync<ReturnDetailResponse>(ApiTestFactory.JsonOptions);
        Assert.NotNull(createdReturn);
        Assert.Equal(180_000, createdReturn.EstimatedRefund);
        Assert.Single(createdReturn.EvidenceImages!);
        Assert.Equal(uploaded.MediaId, createdReturn.EvidenceImages![0].MediaId);

        // Customer detail and admin detail both include evidenceImages and post-discount refund.
        var myReturnRes = await customerClient.GetAsync($"/api/customers/me/returns/{createdReturn.ReturnCode}");
        Assert.Equal(HttpStatusCode.OK, myReturnRes.StatusCode);
        var myReturn = await myReturnRes.Content.ReadFromJsonAsync<ReturnDetailResponse>(ApiTestFactory.JsonOptions);
        Assert.Single(myReturn!.EvidenceImages!);
        Assert.Equal(180_000, myReturn.EstimatedRefund);

        var adminReturnRes = await adminClient.GetAsync($"/api/admin/returns/{createdReturn.ReturnCode}");
        Assert.Equal(HttpStatusCode.OK, adminReturnRes.StatusCode);
        var adminReturn = await adminReturnRes.Content.ReadFromJsonAsync<ReturnDetailResponse>(ApiTestFactory.JsonOptions);
        Assert.Single(adminReturn!.EvidenceImages!);
        Assert.Equal(uploaded.Url, adminReturn.EvidenceImages![0].Url);

        // Serving the uploaded WebP returns 200 image/webp.
        using var anonClient = factory.CreateClient();
        var mediaRes = await anonClient.GetAsync(uploaded.Url);
        Assert.Equal(HttpStatusCode.OK, mediaRes.StatusCode);
        Assert.Equal("image/webp", mediaRes.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task UploadEvidence_LargerThan5Mb_IsRejected()
    {
        using var client = factory.CreateAuthorizedClient(await factory.LoginAsync(ApiTestFactory.CustomerPhone));
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(new byte[5 * 1024 * 1024 + 1]), "file", "huge.png");

        var response = await client.PostAsync("/api/customers/me/uploads/images", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
