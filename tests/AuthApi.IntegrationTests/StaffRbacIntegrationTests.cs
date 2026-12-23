using System.Net;
using System.Net.Http.Json;
using AuthApi.Features.Admin;
using AuthApi.Features.Catalog;
using AuthApi.Features.Inventory;
using Xunit;

namespace AuthApi.IntegrationTests;

public sealed class StaffRbacIntegrationTests(ApiTestFactory factory) : IClassFixture<ApiTestFactory>
{
    [Fact]
    public async Task StaffPermissions_AllowOperations_BlockAdminOnly_AndLockRevokesJwtImmediately()
    {
        const string staffPhone = "0988776655";
        const string staffPass1 = "StaffPassword1!";
        const string staffPass2 = "StaffPassword2!";

        var adminToken = await factory.LoginAsync(ApiTestFactory.AdminPhone);
        using var adminClient = factory.CreateAuthorizedClient(adminToken);

        var createStaffRes = await adminClient.PostAsJsonAsync("/api/admin/staff",
            new RegisterRequest("Nhân Viên Kiểm Thử", staffPhone, staffPass1, "staff.rbac@themis.local"));
        Assert.Equal(HttpStatusCode.Created, createStaffRes.StatusCode);
        var staffAccount = await createStaffRes.Content.ReadFromJsonAsync<StaffAccountItem>(ApiTestFactory.JsonOptions);
        Assert.NotNull(staffAccount);
        Assert.Equal("staff", staffAccount.Role);

        var staffToken = await factory.LoginAsync(staffPhone, staffPass1);
        using var staffClient = factory.CreateAuthorizedClient(staffToken);

        // Allowed for staff (200)
        Assert.Equal(HttpStatusCode.OK, (await staffClient.GetAsync("/api/admin/orders")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staffClient.GetAsync("/api/admin/returns")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staffClient.GetAsync("/api/admin/reviews")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staffClient.GetAsync("/api/admin/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staffClient.GetAsync("/api/admin/inventory")).StatusCode);

        // Admin-only endpoints (403 for staff)
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.GetAsync("/api/admin/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.GetAsync("/api/admin/reports")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.GetAsync("/api/admin/campaigns")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsJsonAsync(
            "/api/admin/customers/3/lock",
            new LockCustomerRequest("Staff attempting customer lock"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsJsonAsync(
            "/api/admin/inventory/1/adjustments",
            new AdjustmentRequest("decrease", 1, "Staff attempting inventory adjustment", "damaged"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsJsonAsync(
            "/api/admin/admins",
            new RegisterRequest("Unauthorized Admin", "0988776644", "Password123!"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsJsonAsync(
            "/api/admin/staff",
            new RegisterRequest("Unauthorized Staff", "0988776633", "Password123!"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staffClient.PostAsJsonAsync(
            "/api/admin/categories",
            new CategoryRequest("Blocked Category", null, null, 1, "active"))).StatusCode);

        // Staff can change their own password and get a fresh working token.
        var changePassRes = await staffClient.PostAsJsonAsync("/api/admin/me/password",
            new ChangePasswordRequest(staffPass1, staffPass2));
        Assert.Equal(HttpStatusCode.OK, changePassRes.StatusCode);
        var freshStaffAuth = await changePassRes.Content.ReadFromJsonAsync<AuthResponse>(ApiTestFactory.JsonOptions);
        using var freshStaffClient = factory.CreateAuthorizedClient(freshStaffAuth!.AccessToken);

        // Admin locks staff => current staff JWT immediately becomes 401.
        var lockRes = await adminClient.PostAsJsonAsync(
            $"/api/admin/staff/{staffAccount.UserId}/lock",
            new LockCustomerRequest("Khóa tài khoản nhân viên để kiểm thử"));
        Assert.Equal(HttpStatusCode.OK, lockRes.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await freshStaffClient.GetAsync("/api/admin/orders")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await freshStaffClient.GetAsync("/api/auth/me")).StatusCode);

        // Admin unlocks staff => staff can log in again.
        var unlockRes = await adminClient.PostAsync($"/api/admin/staff/{staffAccount.UserId}/unlock", content: null);
        Assert.Equal(HttpStatusCode.OK, unlockRes.StatusCode);

        var reloginToken = await factory.LoginAsync(staffPhone, staffPass2);
        using var reloginClient = factory.CreateAuthorizedClient(reloginToken);
        Assert.Equal(HttpStatusCode.OK, (await reloginClient.GetAsync("/api/admin/orders")).StatusCode);
    }
}
