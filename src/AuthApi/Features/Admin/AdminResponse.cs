
namespace AuthApi.Features.Admin;
internal sealed record AdminResponse(
    long UserId, string FullName, string Phone, string? Email, string Role, string Status,
    DateTime CreatedAt);

internal sealed record StaffAccountItem(
    long UserId, string FullName, string Phone, string? Email, string Role, string Status,
    DateTime CreatedAt);
