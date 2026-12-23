using AuthApi.Common;
using AuthApi.Features.Auth;
using AuthApi.Security;
using MongoDB.Driver;

namespace AuthApi.Features.Admin;

internal static class AdminEndpoints
{
    public static void MapAdminEndpoints(
        this IEndpointRouteBuilder app, IMongoDatabase db, IMongoCollection<User> users, IMongoCollection<Counter> counters)
    {
        var currentUsers = new CurrentUserService(users);
        var spend = new AuthApi.Features.Promotions.OrderSpendService(db);
        var admins = new AdminService(users, spend);
        var customerAdmin = new AdminCustomerService(db, spend);
        var accounts = new AccountService(users, counters);
        var group = app.MapGroup("/api/admin").RequireAuthorization();
        group.MapGet("/customers", (HttpContext context, int? page, int? pageSize, string? q, string? status) =>
            GetCustomersAsync(context, page, pageSize, q, status, currentUsers, admins));
        group.MapGet("/customers/{userId:long}", async (HttpContext context, long userId) =>
        {
            var (_, error) = await currentUsers.ResolveAsync(context, UserRoles.Backoffice);
            if (error is not null) return error;
            var detail = await customerAdmin.GetAsync(userId);
            return detail is null ? Results.NotFound() : Results.Ok(detail);
        });
        group.MapPost("/customers/{userId:long}/lock", async (HttpContext context, long userId, LockCustomerRequest request) =>
        {
            var (_, error) = await currentUsers.ResolveAsync(context, UserRoles.Admin);
            if (error is not null) return error;
            var (detail, lockError) = await customerAdmin.SetLockedAsync(userId, true, request.Reason);
            return lockError ?? Results.Ok(detail);
        });
        group.MapPost("/customers/{userId:long}/unlock", async (HttpContext context, long userId) =>
        {
            var (_, error) = await currentUsers.ResolveAsync(context, UserRoles.Admin);
            if (error is not null) return error;
            var (detail, unlockError) = await customerAdmin.SetLockedAsync(userId, false, null);
            return unlockError ?? Results.Ok(detail);
        });
        group.MapPost("/admins", (HttpContext context, global::RegisterRequest request) =>
            CreateBackofficeUserAsync(context, request, UserRoles.Admin, currentUsers, accounts));
        group.MapGet("/staff", async (HttpContext context, string? role, string? status, string? q, int? page, int? pageSize) =>
        {
            var (_, error) = await currentUsers.ResolveAsync(context, UserRoles.Admin);
            if (error is not null) return error;
            var errors = new Dictionary<string, string[]>();
            if (!string.IsNullOrWhiteSpace(role) && role.Trim() is not (UserRoles.Staff or UserRoles.Admin))
                errors["role"] = ["Role must be staff or admin."];
            if (!string.IsNullOrWhiteSpace(status) && status.Trim() is not ("active" or "locked"))
                errors["status"] = ["Status must be active or locked."];
            var bad = Paging.TryGet(page, pageSize, out var p, out var ps);
            if (bad is not null) return bad;
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            return Results.Ok(await admins.GetStaffAsync(p, ps, role?.Trim(), status?.Trim(), q));
        });
        group.MapPost("/staff", (HttpContext context, global::RegisterRequest request) =>
            CreateBackofficeUserAsync(context, request, UserRoles.Staff, currentUsers, accounts));
        group.MapPost("/staff/{userId:long}/lock", async (HttpContext context, long userId, LockCustomerRequest request) =>
        {
            var (admin, error) = await currentUsers.ResolveAsync(context, UserRoles.Admin);
            if (error is not null) return error;
            var (staff, lockError) = await admins.SetStaffLockedAsync(admin!.UserId, userId, true, request.Reason);
            return lockError ?? Results.Ok(staff);
        });
        group.MapPost("/staff/{userId:long}/unlock", async (HttpContext context, long userId) =>
        {
            var (admin, error) = await currentUsers.ResolveAsync(context, UserRoles.Admin);
            if (error is not null) return error;
            var (staff, unlockError) = await admins.SetStaffLockedAsync(admin!.UserId, userId, false, null);
            return unlockError ?? Results.Ok(staff);
        });
    }

    private static async Task<IResult> GetCustomersAsync(
        HttpContext context, int? page, int? pageSize, string? q, string? status,
        CurrentUserService currentUsers, AdminService admins)
    {
        var (_, error) = await currentUsers.ResolveAsync(context, UserRoles.Backoffice);
        if (error is not null)
        {
            return error;
        }

        var currentPage = 1;
        if (page.HasValue)
        {
            currentPage = page.Value;
        }

        var currentPageSize = 20;
        if (pageSize.HasValue)
        {
            currentPageSize = pageSize.Value;
        }
        if (currentPage < 1 || currentPageSize < 1 || currentPageSize > 100 ||
            (long)(currentPage - 1) * currentPageSize > int.MaxValue)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["page"] = ["page must be at least 1 and pageSize must be between 1 and 100."]
            });
        }

        if (status is not (null or "" or "active" or "locked"))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Status must be active or locked."] });
        }

        return Results.Ok(await admins.GetCustomersAsync(currentPage, currentPageSize, q, status));
    }

    private static async Task<IResult> CreateBackofficeUserAsync(
        HttpContext context, global::RegisterRequest request, string role,
        CurrentUserService currentUsers, AccountService accounts)
    {
        var (_, error) = await currentUsers.ResolveAsync(context, UserRoles.Admin);
        if (error is not null)
        {
            return error;
        }

        request = AccountValidator.Normalize(request);
        var validationErrors = AccountValidator.ValidateRegistration(request);
        if (validationErrors.Count > 0)
        {
            return Results.ValidationProblem(validationErrors);
        }

        if (await accounts.PhoneExistsAsync(request.Phone))
        {
            return Results.Conflict(new { message = "A user with this phone number already exists." });
        }

        try
        {
            var created = await accounts.CreateAsync(request, role);
            if (role == UserRoles.Staff)
            {
                var item = new StaffAccountItem(created.UserId, created.FullName, created.Phone, created.Email,
                    created.Role, created.Status, created.CreatedAt);
                return Results.Created($"/api/admin/staff/{created.UserId}", item);
            }

            return Results.Json(
                new AdminResponse(created.UserId, created.FullName, created.Phone, created.Email, created.Role,
                    created.Status, created.CreatedAt),
                statusCode: StatusCodes.Status201Created);
        }
        catch (MongoWriteException exception) when (exception.WriteError?.Code == 11000)
        {
            return Results.Conflict(new { message = "A user with this phone number already exists." });
        }
    }
}
