using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace AuthApi.IntegrationTests;

public sealed class HealthAndAuthIntegrationTests(ApiTestFactory factory) : IClassFixture<ApiTestFactory>
{
    [Fact]
    public async Task HealthEndpoint_ReturnsOkAndConnectedDatabase()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = await response.Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal("ok", doc!.RootElement.GetProperty("status").GetString());
        Assert.Equal("connected", doc.RootElement.GetProperty("database").GetString());
    }

    [Fact]
    public async Task RegisterLoginChangePassword_RevokesOldTokenAndAcceptsNewToken()
    {
        const string phone = "0912345678";
        const string password = "Password123!";
        const string newPassword = "NewPassword456!";

        using var anon = factory.CreateClient();
        var registerRes = await anon.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("Nguyễn Văn Test", phone, password, "testuser@themis.local"));
        Assert.Equal(HttpStatusCode.OK, registerRes.StatusCode);

        var loginRes = await anon.PostAsJsonAsync("/api/auth/login", new LoginRequest(phone, password));
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        var loginAuth = await loginRes.Content.ReadFromJsonAsync<AuthResponse>(ApiTestFactory.JsonOptions);
        var oldToken = loginAuth!.AccessToken;

        using var oldClient = factory.CreateAuthorizedClient(oldToken);
        var meRes = await oldClient.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, meRes.StatusCode);

        var changeRes = await oldClient.PostAsJsonAsync("/api/customers/me/password",
            new ChangePasswordRequest(password, newPassword));
        Assert.Equal(HttpStatusCode.OK, changeRes.StatusCode);
        var changedAuth = await changeRes.Content.ReadFromJsonAsync<AuthResponse>(ApiTestFactory.JsonOptions);
        var newToken = changedAuth!.AccessToken;

        // Old JWT must be rejected immediately on both /api/auth/me and /api/customers/me.
        var oldMeRes = await oldClient.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, oldMeRes.StatusCode);
        var oldCustomerMeRes = await oldClient.GetAsync("/api/customers/me");
        Assert.Equal(HttpStatusCode.Unauthorized, oldCustomerMeRes.StatusCode);

        using var newClient = factory.CreateAuthorizedClient(newToken);
        var newMeRes = await newClient.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, newMeRes.StatusCode);
    }
}
