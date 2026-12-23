using System.Net;
using System.Security.Cryptography;
using System.Text;
using AuthApi.Common;
using AuthApi.Data;
using AuthApi.Features.Email;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace AuthApi.Features.Auth;

[BsonIgnoreExtraElements]
internal sealed class PasswordResetTokenDocument
{
    [BsonId] public ObjectId Id { get; set; }
    [BsonElement("reset_id")] public long ResetId { get; set; }
    [BsonElement("user_id")] public long UserId { get; set; }
    [BsonElement("token_hash")] public string TokenHash { get; set; } = string.Empty;
    [BsonElement("expires_at")] public DateTime ExpiresAt { get; set; }
    [BsonElement("used_at")] [BsonIgnoreIfNull] public DateTime? UsedAt { get; set; }
    [BsonElement("attempts")] public int Attempts { get; set; }
    [BsonElement("created_at")] public DateTime CreatedAt { get; set; }
}

internal sealed class PasswordResetService(IMongoDatabase db, CounterService counters, EmailQueue emails)
{
    private const int MaxAttempts = 5;
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(15);

    private readonly IMongoCollection<User> users = db.GetCollection<User>("users");
    private readonly IMongoCollection<PasswordResetTokenDocument> tokens =
        db.GetCollection<PasswordResetTokenDocument>("password_reset_tokens");

    public static async Task SetupAsync(IMongoDatabase db, CounterService counters)
    {
        var tokens = db.GetCollection<PasswordResetTokenDocument>("password_reset_tokens");
        await tokens.Indexes.CreateOneAsync(new CreateIndexModel<PasswordResetTokenDocument>(
            Builders<PasswordResetTokenDocument>.IndexKeys.Ascending(t => t.ResetId),
            new CreateIndexOptions { Unique = true, Name = "reset_id_1" }));
        await tokens.Indexes.CreateOneAsync(new CreateIndexModel<PasswordResetTokenDocument>(
            Builders<PasswordResetTokenDocument>.IndexKeys.Ascending(t => t.UserId),
            new CreateIndexOptions { Name = "user_id_1" }));
        await tokens.Indexes.CreateOneAsync(new CreateIndexModel<PasswordResetTokenDocument>(
            Builders<PasswordResetTokenDocument>.IndexKeys.Ascending(t => t.ExpiresAt),
            new CreateIndexOptions { ExpireAfter = TimeSpan.Zero, Name = "expires_at_ttl" }));
        await IdCounters.SyncAsync(db, counters, "password_reset_tokens", "password_reset_tokens", "reset_id");
    }

    internal static string HashCode(string code)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(code));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    internal static string GenerateOtpCode() =>
        RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    public async Task<IResult> ForgotPasswordAsync(string? rawPhone, CancellationToken ct = default)
    {
        var phone = PhoneNumbers.Normalize(rawPhone);
        if (!PhoneNumbers.IsTenDigits(phone))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["phone"] = ["Phone must contain exactly 10 digits."]
            });
        }

        var user = await users.Find(u => u.Phone == phone && u.Status == "active")
            .FirstOrDefaultAsync(ct);
        if (user is not null && !string.IsNullOrWhiteSpace(user.Email))
        {
            var now = DateTime.UtcNow;
            await tokens.UpdateManyAsync(
                t => t.UserId == user.UserId && t.UsedAt == null,
                Builders<PasswordResetTokenDocument>.Update.Set(t => t.UsedAt, now),
                cancellationToken: ct);

            var otp = GenerateOtpCode();
            var tokenDoc = new PasswordResetTokenDocument
            {
                ResetId = await counters.NextAsync("password_reset_tokens"),
                UserId = user.UserId,
                TokenHash = HashCode(otp),
                ExpiresAt = now.Add(TokenLifetime),
                Attempts = 0,
                CreatedAt = now
            };
            await tokens.InsertOneAsync(tokenDoc, cancellationToken: ct);

            emails.Enqueue(new EmailMessage(
                user.Email,
                "[Themis] Mã đặt lại mật khẩu",
                BuildResetEmailBody(user.FullName, otp)));
        }

        return Results.Ok(new
        {
            message = "Nếu tài khoản có đăng ký email, mã xác nhận 6 chữ số đã được gửi. Vui lòng kiểm tra hộp thư."
        });
    }

    public async Task<IResult> ResetPasswordAsync(
        string? rawPhone, string? resetCode, string? newPassword, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var phone = PhoneNumbers.Normalize(rawPhone);
        if (!PhoneNumbers.IsTenDigits(phone))
        {
            errors["phone"] = ["Phone must contain exactly 10 digits."];
        }

        var trimmedCode = resetCode?.Trim();
        if (string.IsNullOrEmpty(trimmedCode) || trimmedCode.Length != 6 || !trimmedCode.All(char.IsAsciiDigit))
        {
            errors["resetCode"] = ["Mã xác nhận phải gồm đúng 6 chữ số."];
        }

        if (!AccountValidator.IsValidPassword(newPassword))
        {
            errors["newPassword"] = ["Password must be at least 8 characters and no more than 72 UTF-8 bytes."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var user = await users.Find(u => u.Phone == phone && u.Status == "active")
            .FirstOrDefaultAsync(ct);
        var now = DateTime.UtcNow;
        var token = user is null
            ? null
            : await tokens.Find(t =>
                    t.UserId == user.UserId && t.UsedAt == null && t.ExpiresAt > now && t.Attempts < MaxAttempts)
                .SortByDescending(t => t.CreatedAt)
                .ThenByDescending(t => t.ResetId)
                .FirstOrDefaultAsync(ct);

        if (user is null || token is null)
        {
            return InvalidResetCode();
        }

        var candidateBytes = Encoding.ASCII.GetBytes(HashCode(trimmedCode!));
        var expectedBytes = Encoding.ASCII.GetBytes(token.TokenHash);
        var matched = candidateBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes);

        if (!matched)
        {
            var updated = await tokens.FindOneAndUpdateAsync(
                t => t.ResetId == token.ResetId && t.UsedAt == null,
                Builders<PasswordResetTokenDocument>.Update.Inc(t => t.Attempts, 1),
                new FindOneAndUpdateOptions<PasswordResetTokenDocument> { ReturnDocument = ReturnDocument.After },
                ct);
            if (updated is { Attempts: >= MaxAttempts, UsedAt: null })
            {
                await tokens.UpdateOneAsync(
                    t => t.ResetId == token.ResetId && t.UsedAt == null,
                    Builders<PasswordResetTokenDocument>.Update.Set(t => t.UsedAt, now),
                    cancellationToken: ct);
            }

            return InvalidResetCode();
        }

        var claimed = await tokens.UpdateOneAsync(
            t => t.ResetId == token.ResetId && t.UsedAt == null && t.Attempts < MaxAttempts && t.ExpiresAt > now,
            Builders<PasswordResetTokenDocument>.Update.Set(t => t.UsedAt, now),
            cancellationToken: ct);
        if (claimed.ModifiedCount == 0)
        {
            return InvalidResetCode();
        }

        var prevChangedSeconds = user.PasswordChangedAt is { } prev
            ? new DateTimeOffset(DateTime.SpecifyKind(prev, DateTimeKind.Utc), TimeSpan.Zero).ToUnixTimeSeconds()
            : 0L;
        var changedAtSeconds = Math.Max(new DateTimeOffset(now, TimeSpan.Zero).ToUnixTimeSeconds() + 1, prevChangedSeconds + 1);
        var changedAt = DateTimeOffset.FromUnixTimeSeconds(changedAtSeconds).UtcDateTime;
        var passwordHash = BCrypt.Net.BCrypt.HashPassword(newPassword!, workFactor: 12);

        await users.UpdateOneAsync(
            u => u.UserId == user.UserId,
            Builders<User>.Update
                .Set(u => u.PasswordHash, passwordHash)
                .Set(u => u.PasswordChangedAt, changedAt)
                .Set(u => u.UpdatedAt, now),
            cancellationToken: ct);

        return Results.Ok(new { message = "Đặt lại mật khẩu thành công. Vui lòng đăng nhập lại." });
    }

    private static IResult InvalidResetCode() =>
        Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["resetCode"] = ["Mã xác nhận không đúng hoặc đã hết hạn."]
        });

    private static string BuildResetEmailBody(string fullName, string otp)
    {
        var encodedName = WebUtility.HtmlEncode(fullName);
        var encodedOtp = WebUtility.HtmlEncode(otp);
        return $"""
            <div style="font-family:Arial,sans-serif;max-width:480px;margin:auto">
              <h2>Chào {encodedName},</h2>
              <p>Bạn vừa yêu cầu đặt lại mật khẩu tài khoản Themis Fashion Studio. Mã xác nhận của bạn là:</p>
              <p style="font-size:26px;letter-spacing:4px;border:2px dashed #333;padding:12px;text-align:center">
                <b>{encodedOtp}</b>
              </p>
              <p>Mã có hiệu lực trong vòng <b>15 phút</b>. Vui lòng không chia sẻ mã này cho bất kỳ ai.</p>
              <p>Nếu bạn không thực hiện yêu cầu này, hãy bỏ qua email này.</p>
            </div>
            """;
    }
}
