using AuthApi.Common;
using AuthApi.Security;
using MongoDB.Bson;
using MongoDB.Driver;

namespace AuthApi.Features.Admin;

internal sealed class AdminService(IMongoCollection<User> users, AuthApi.Features.Promotions.OrderSpendService spend)
{
    public async Task<CustomerPageResponse> GetCustomersAsync(int page, int pageSize, string? q = null, string? status = null)
    {
        var filter = Builders<User>.Filter.Eq(user => user.Role, UserRoles.Customer);
        filter = ApplyCommonUserFilters(filter, status, q);

        var totalCount = await users.CountDocumentsAsync(filter);
        var customers = await users.Find(filter)
            .Sort(Builders<User>.Sort.Descending(user => user.CreatedAt).Descending(user => user.UserId))
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync();
        var stats = await spend.StatsForUsersAsync(customers.Select(user => user.UserId));
        return new CustomerPageResponse(
            customers.Select(user => new CustomerListItem(user.UserId, user.FullName, user.Phone, user.Email,
                user.Status, user.CreatedAt,
                stats.GetValueOrDefault(user.UserId)?.OrderCount ?? 0,
                stats.GetValueOrDefault(user.UserId)?.TotalSpent ?? 0)).ToArray(),
            page, pageSize, totalCount);
    }

    public async Task<PageResponse<StaffAccountItem>> GetStaffAsync(
        int page, int pageSize, string? role = null, string? status = null, string? q = null)
    {
        var b = Builders<User>.Filter;
        var filter = !string.IsNullOrWhiteSpace(role)
            ? b.Eq(user => user.Role, role.Trim())
            : b.In(user => user.Role, UserRoles.Backoffice);
        filter = ApplyCommonUserFilters(filter, status, q);

        var totalCount = await users.CountDocumentsAsync(filter);
        var staff = await users.Find(filter)
            .Sort(Builders<User>.Sort.Descending(user => user.CreatedAt).Descending(user => user.UserId))
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync();

        return new PageResponse<StaffAccountItem>(staff.Select(ToStaffItem).ToArray(), page, pageSize, totalCount);
    }

    public async Task<(StaffAccountItem? Staff, IResult? Error)> SetStaffLockedAsync(
        long actorId, long userId, bool locked, string? reason)
    {
        var trimmed = reason?.Trim();
        if (locked && (trimmed is null || trimmed.Length is < 10 or > 300))
        {
            return (null, Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["reason"] = ["Reason must be between 10 and 300 characters."]
            }));
        }

        var target = await users.Find(u => u.UserId == userId).FirstOrDefaultAsync();
        if (target is null) return (null, Results.NotFound());
        if (target.UserId == actorId || target.Role != UserRoles.Staff)
        {
            return (null, Results.Conflict(new
            {
                message = locked ? "Chỉ có thể khóa tài khoản nhân viên." : "Chỉ có thể mở khóa tài khoản nhân viên."
            }));
        }

        var now = DateTime.UtcNow;
        var from = locked ? "active" : "locked";
        var update = Builders<User>.Update.Set(u => u.Status, locked ? "locked" : "active")
            .Set(u => u.StatusChangedAt, now).Set(u => u.UpdatedAt, now);
        update = locked ? update.Set(u => u.StatusReason, trimmed) : update.Unset(u => u.StatusReason);

        var updated = await users.FindOneAndUpdateAsync(
            u => u.UserId == userId && u.Role == UserRoles.Staff && u.Status == from,
            update,
            new FindOneAndUpdateOptions<User> { ReturnDocument = ReturnDocument.After });
        if (updated is null)
        {
            return (null, Results.Conflict(new
            {
                message = locked ? "The account is already locked." : "The account is not locked."
            }));
        }

        return (ToStaffItem(updated), null);
    }

    private static FilterDefinition<User> ApplyCommonUserFilters(
        FilterDefinition<User> filter, string? status, string? q)
    {
        if (!string.IsNullOrWhiteSpace(status)) filter &= Builders<User>.Filter.Eq(user => user.Status, status);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = new BsonRegularExpression(System.Text.RegularExpressions.Regex.Escape(q.Trim()), "i");
            filter &= Builders<User>.Filter.Regex(user => user.FullName, pattern)
                | Builders<User>.Filter.Regex(user => user.Phone, pattern)
                | Builders<User>.Filter.Regex(user => user.Email, pattern);
        }
        return filter;
    }

    private static StaffAccountItem ToStaffItem(User user) =>
        new(user.UserId, user.FullName, user.Phone, user.Email, user.Role, user.Status, user.CreatedAt);
}
