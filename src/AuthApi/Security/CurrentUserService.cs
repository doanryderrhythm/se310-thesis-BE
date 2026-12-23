using System.Security.Claims;
using MongoDB.Driver;

namespace AuthApi.Security;

internal sealed class CurrentUserService(IMongoCollection<User> users)
{
    public async Task<(User? User, IResult? Error)> ResolveAnyActiveAsync(HttpContext context)
    {
        var userIdClaim = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!long.TryParse(userIdClaim, out var userId))
        {
            return (null, Results.Unauthorized());
        }

        var user = await users.Find(candidate => candidate.UserId == userId)
            .FirstOrDefaultAsync();
        if (user is null || user.Status != "active")
        {
            return (null, Results.Unauthorized());
        }

        // A password change ends every session that started before it (tokens carry their issue time).
        if (user.PasswordChangedAt is { } changedAt
            && (!long.TryParse(context.User.FindFirstValue("iat"), out var issuedAt)
                || issuedAt < new DateTimeOffset(DateTime.SpecifyKind(changedAt, DateTimeKind.Utc), TimeSpan.Zero).ToUnixTimeSeconds()))
        {
            return (null, Results.Unauthorized());
        }

        return (user, null);
    }

    public Task<(User? User, IResult? Error)> ResolveAsync(
        HttpContext context, string requiredRole) =>
        ResolveAsync(context, [requiredRole]);

    public async Task<(User? User, IResult? Error)> ResolveAsync(
        HttpContext context, params string[] allowedRoles)
    {
        var (user, error) = await ResolveAnyActiveAsync(context);
        if (error is not null)
        {
            return (null, error);
        }

        if (allowedRoles.Length == 0
            || !allowedRoles.Any(role => context.User.IsInRole(role) && user!.Role == role))
        {
            return (null, Results.Forbid());
        }

        return (user, null);
    }
}
