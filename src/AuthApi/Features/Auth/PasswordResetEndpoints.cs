namespace AuthApi.Features.Auth;

internal sealed record ForgotPasswordRequest(string? Phone);
internal sealed record ResetPasswordRequest(string? Phone, string? ResetCode, string? NewPassword);

internal static class PasswordResetEndpoints
{
    public static void MapPasswordResetEndpoints(this IEndpointRouteBuilder app, PasswordResetService resets)
    {
        app.MapPost("/api/auth/forgot-password", (ForgotPasswordRequest request, CancellationToken ct) =>
            resets.ForgotPasswordAsync(request.Phone, ct))
            .AllowAnonymous()
            .RequireRateLimiting("auth");

        app.MapPost("/api/auth/reset-password", (ResetPasswordRequest request, CancellationToken ct) =>
            resets.ResetPasswordAsync(request.Phone, request.ResetCode, request.NewPassword, ct))
            .AllowAnonymous()
            .RequireRateLimiting("auth");
    }
}
