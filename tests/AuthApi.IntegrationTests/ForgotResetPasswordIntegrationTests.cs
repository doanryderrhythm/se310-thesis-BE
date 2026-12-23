using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using AuthApi.Features.Auth;
using AuthApi.Features.Email;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AuthApi.IntegrationTests;

public sealed class ForgotResetPasswordIntegrationTests(ApiTestFactory factory) : IClassFixture<ApiTestFactory>
{
    [Fact]
    public async Task ForgotAndResetPassword_ValidatesOtp_RevokesOldToken_AndAllowsNewPasswordLogin()
    {
        const string phone = "0933445566";
        const string email = "reset.flow@themis.local";
        const string initialPassword = "InitialPassword1!";
        const string newPassword = "ResetPassword2!";

        using var anon = factory.CreateClient();
        var registerRes = await anon.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("Khách Quên Mật Khẩu", phone, initialPassword, email));
        Assert.Equal(HttpStatusCode.OK, registerRes.StatusCode);

        var oldToken = await factory.LoginAsync(phone, initialPassword);
        using var oldClient = factory.CreateAuthorizedClient(oldToken);
        Assert.Equal(HttpStatusCode.OK, (await oldClient.GetAsync("/api/auth/me")).StatusCode);

        var forgotRes = await anon.PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest(phone));
        Assert.Equal(HttpStatusCode.OK, forgotRes.StatusCode);

        var emailQueue = factory.Services.GetRequiredService<EmailQueue>();
        string? otp = null;
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            await foreach (var queued in emailQueue.ReadAllAsync(cts.Token))
            {
                if (!string.Equals(queued.To, email, StringComparison.OrdinalIgnoreCase)
                    || !queued.Subject.Contains("mật khẩu", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var match = Regex.Match(queued.HtmlBody, @"<b>(\d{6})</b>");
                if (match.Success)
                {
                    otp = match.Groups[1].Value;
                    break;
                }
            }
        }

        Assert.NotNull(otp);
        Assert.Equal(6, otp.Length);

        var wrongCode = otp == "000000" ? "111111" : "000000";
        var wrongResetRes = await anon.PostAsJsonAsync("/api/auth/reset-password",
            new ResetPasswordRequest(phone, wrongCode, newPassword));
        Assert.Equal(HttpStatusCode.BadRequest, wrongResetRes.StatusCode);

        using var problemDoc = await wrongResetRes.Content.ReadFromJsonAsync<JsonDocument>();
        Assert.True(problemDoc!.RootElement.GetProperty("errors").TryGetProperty("resetCode", out _));

        var resetRes = await anon.PostAsJsonAsync("/api/auth/reset-password",
            new ResetPasswordRequest(phone, otp, newPassword));
        Assert.Equal(HttpStatusCode.OK, resetRes.StatusCode);

        // Old JWT must be invalidated by password_changed_at.
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldClient.GetAsync("/api/auth/me")).StatusCode);

        var newToken = await factory.LoginAsync(phone, newPassword);
        using var newClient = factory.CreateAuthorizedClient(newToken);
        Assert.Equal(HttpStatusCode.OK, (await newClient.GetAsync("/api/auth/me")).StatusCode);
    }
}
