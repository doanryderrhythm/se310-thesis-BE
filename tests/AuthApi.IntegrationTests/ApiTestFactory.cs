using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AuthApi.Features.Catalog;
using AuthApi.Features.Email;
using AuthApi.Features.Locations;
using AuthApi.Features.Promotions;
using AuthApi.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using SkiaSharp;
using Xunit;

namespace AuthApi.IntegrationTests;

public sealed class ApiTestFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string DefaultPassword = "TestPassword123!";
    public const string AdminPhone = "0900000001";
    public const string StaffPhone = "0900000002";
    public const string CustomerPhone = "0900000011";
    public const string CustomerEmail = "customer@themis.local";
    public const string SigningKey = "themis-integration-test-jwt-signing-key-2026!";

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly MongoClient _mongoClient;

    public string ConnectionString { get; }
    public string DatabaseName { get; }
    public string UploadDirectory { get; }
    public IMongoDatabase Database { get; }

    public ApiTestFactory()
    {
        ConnectionString = Environment.GetEnvironmentVariable("TEST_MONGODB_URI")
            ?? "mongodb://root:example@mongodb:27017/?authSource=admin";

        var configuredDb = Environment.GetEnvironmentVariable("TEST_MONGODB_DATABASE");
        DatabaseName = string.IsNullOrWhiteSpace(configuredDb)
            ? $"themis_it_{Guid.NewGuid():N}"
            : $"{configuredDb}_{Guid.NewGuid():N}";

        UploadDirectory = Path.Combine(Path.GetTempPath(), $"themis-it-uploads-{Guid.NewGuid():N}");
        Directory.CreateDirectory(UploadDirectory);

        _mongoClient = new MongoClient(ConnectionString);
        Database = _mongoClient.GetDatabase(DatabaseName);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // UseSetting populates host configuration before top-level Program.<Main> reads builder.Configuration.
        builder.UseSetting("MONGODB_URI", ConnectionString);
        builder.UseSetting("MONGODB_DATABASE", DatabaseName);
        builder.UseSetting("Jwt:SigningKey", SigningKey);
        builder.UseSetting("RateLimit:AuthPerMinute", "0");
        builder.UseSetting("Smtp:Host", "");
        builder.UseSetting("Uploads:Path", UploadDirectory);

        builder.ConfigureServices(services =>
        {
            // Keep queued emails in EmailQueue so tests can read generated OTPs deterministically.
            var workerDescriptor = services.FirstOrDefault(
                d => d.ImplementationType == typeof(EmailSenderWorker));
            if (workerDescriptor is not null)
            {
                services.Remove(workerDescriptor);
            }
        });
    }

    public async Task InitializeAsync()
    {
        await SeedBaselineDataAsync();
        // Trigger host startup now so Program.cs creates indexes and syncs counters after seeding.
        _ = CreateClient();
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _mongoClient.DropDatabaseAsync(DatabaseName);
        if (Directory.Exists(UploadDirectory))
        {
            Directory.Delete(UploadDirectory, recursive: true);
        }
    }

    public HttpClient CreateAuthorizedClient(string accessToken)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    public async Task<string> LoginAsync(string phone, string password = DefaultPassword)
    {
        using var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(phone, password));
        response.EnsureSuccessStatusCode();
        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        return auth!.AccessToken;
    }

    public static byte[] CreateValidPng(int width = 300, int height = 200)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.SteelBlue);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private async Task SeedBaselineDataAsync()
    {
        var now = DateTime.UtcNow;

        await Database.GetCollection<ProvinceDocument>("provinces").InsertOneAsync(new ProvinceDocument
        {
            ProvinceCode = 79,
            Name = "Thành phố Hồ Chí Minh"
        });
        await Database.GetCollection<DistrictDocument>("districts").InsertOneAsync(new DistrictDocument
        {
            DistrictCode = 760,
            ProvinceCode = 79,
            Name = "Quận 1"
        });
        await Database.GetCollection<WardDocument>("wards").InsertOneAsync(new WardDocument
        {
            WardCode = 26734,
            DistrictCode = 760,
            ProvinceCode = 79,
            Name = "Phường Bến Nghé"
        });

        await Database.GetCollection<CategoryDocument>("categories").InsertManyAsync(
        [
            new CategoryDocument
            {
                CategoryId = 1, Name = "Áo thun", Slug = "ao-thun",
                Group = CategoryGroups.Clothing, Gender = CategoryGenders.Male,
                Status = "active", DisplayOrder = 1, CreatedAt = now, UpdatedAt = now
            },
            new CategoryDocument
            {
                CategoryId = 2, Name = "Quần short", Slug = "quan-short",
                Group = CategoryGroups.Clothing, Gender = CategoryGenders.Male,
                Status = "active", DisplayOrder = 2, CreatedAt = now, UpdatedAt = now
            }
        ]);

        await Database.GetCollection<SizeDocument>("sizes").InsertManyAsync(
        [
            new SizeDocument { SizeId = 1, Name = "M", SizeGroup = SizeGroups.Clothing, Status = "active", DisplayOrder = 1 },
            new SizeDocument { SizeId = 2, Name = "L", SizeGroup = SizeGroups.Clothing, Status = "active", DisplayOrder = 2 }
        ]);

        await Database.GetCollection<ColorDocument>("colors").InsertOneAsync(new ColorDocument
        {
            ColorId = 1, Name = "Đen", Slug = "den", HexCode = "#111111", Status = "active"
        });

        await Database.GetCollection<BsonDocument>("materials").InsertOneAsync(new BsonDocument
        {
            { "material_id", 1L },
            { "name", "Cotton" },
            { "slug", "cotton" },
            { "display_order", 1 },
            { "status", "active" },
            { "created_at", now },
            { "updated_at", now }
        });

        await Database.GetCollection<BsonDocument>("occasions").InsertOneAsync(new BsonDocument
        {
            { "occasion_id", 1L },
            { "name", "Đi chơi" },
            { "slug", "di-choi" },
            { "display_order", 1 },
            { "status", "active" },
            { "created_at", now },
            { "updated_at", now }
        });

        await Database.GetCollection<ProductDocument>("products").InsertManyAsync(
        [
            new ProductDocument
            {
                ProductId = 1, CategoryId = 1, Name = "Áo thun Themis Basic", Slug = "ao-thun-themis-basic",
                Description = "Áo thun cotton thoáng mát mặc hằng ngày.", Material = "100% Cotton",
                MaterialId = 1, OccasionIds = [1], BasePrice = 200_000, Status = "active",
                SearchText = "ao thun themis basic", CreatedAt = now, UpdatedAt = now
            },
            new ProductDocument
            {
                ProductId = 2, CategoryId = 2, Name = "Quần short Themis Kaki", Slug = "quan-short-themis-kaki",
                Description = "Quần short kaki co giãn nhẹ mặc thoải mái.", Material = "Kaki",
                MaterialId = 1, OccasionIds = [1], BasePrice = 150_000, Status = "active",
                SearchText = "quan short themis kaki", CreatedAt = now, UpdatedAt = now
            }
        ]);

        await Database.GetCollection<ProductImageDocument>("product_images").InsertManyAsync(
        [
            new ProductImageDocument
            {
                ImageId = 1, ProductId = 1, ImageUrl = "/images/seed-catalog/ao-thun-basic.jpg",
                AltText = "Áo thun đen", ColorId = 1, SortOrder = 1, IsPrimary = true
            },
            new ProductImageDocument
            {
                ImageId = 2, ProductId = 2, ImageUrl = "/images/seed-catalog/quan-short-kaki.jpg",
                AltText = "Quần short đen", ColorId = 1, SortOrder = 1, IsPrimary = true
            }
        ]);

        await Database.GetCollection<ProductVariantDocument>("product_variants").InsertManyAsync(
        [
            new ProductVariantDocument { VariantId = 1, ProductId = 1, SizeId = 1, ColorId = 1, Sku = "AT01-DEN-M", Price = 200_000, Status = "active" },
            new ProductVariantDocument { VariantId = 2, ProductId = 1, SizeId = 2, ColorId = 1, Sku = "AT01-DEN-L", Price = 200_000, Status = "active" },
            new ProductVariantDocument { VariantId = 3, ProductId = 2, SizeId = 1, ColorId = 1, Sku = "QS01-DEN-M", Price = 150_000, Status = "active" }
        ]);

        await Database.GetCollection<InventoryDocument>("inventory").InsertManyAsync(
        [
            new InventoryDocument { InventoryId = 1, VariantId = 1, QuantityOnHand = 50, QuantityReserved = 0, LowStockThreshold = 5, UpdatedAt = now },
            new InventoryDocument { InventoryId = 2, VariantId = 2, QuantityOnHand = 50, QuantityReserved = 0, LowStockThreshold = 5, UpdatedAt = now },
            new InventoryDocument { InventoryId = 3, VariantId = 3, QuantityOnHand = 50, QuantityReserved = 0, LowStockThreshold = 5, UpdatedAt = now }
        ]);

        await Database.GetCollection<CampaignDocument>("campaigns").InsertManyAsync(
        [
            new CampaignDocument
            {
                CampaignId = 1, Name = "Giảm 10%", Description = "Giảm 10% tối đa 100k",
                Trigger = Triggers.None, Distribution = Distributions.PublicCode,
                Status = CampaignStatuses.Active, StartsAt = now.AddDays(-1), EndsAt = now.AddDays(30),
                CreatedBy = 1, CreatedAt = now, UpdatedAt = now
            },
            new CampaignDocument
            {
                CampaignId = 2, Name = "Miễn phí vận chuyển", Description = "Miễn phí ship 30k",
                Trigger = Triggers.None, Distribution = Distributions.PublicCode,
                Status = CampaignStatuses.Active, StartsAt = now.AddDays(-1), EndsAt = now.AddDays(30),
                CreatedBy = 1, CreatedAt = now, UpdatedAt = now
            }
        ]);

        await Database.GetCollection<CouponDocument>("coupons").InsertManyAsync(
        [
            new CouponDocument
            {
                CouponId = 1, CampaignId = 1, Code = "SALE10", DiscountType = DiscountTypes.Percent,
                DiscountValue = 10, MaxDiscountAmount = 100_000, MinimumOrderAmount = 100_000,
                AppliesTo = "all", CategoryIds = [], UsageLimit = 100, UsageCount = 0, PerUserLimit = 10,
                StartsAt = now.AddDays(-1), ExpiresAt = now.AddDays(30), Status = "active",
                CreatedAt = now, UpdatedAt = now
            },
            new CouponDocument
            {
                CouponId = 2, CampaignId = 2, Code = "FREESHIPTEST", DiscountType = DiscountTypes.FreeShipping,
                DiscountValue = 0, MinimumOrderAmount = 0, AppliesTo = "all", CategoryIds = [],
                UsageLimit = 100, UsageCount = 0, PerUserLimit = 10,
                StartsAt = now.AddDays(-1), ExpiresAt = now.AddDays(30), Status = "active",
                CreatedAt = now, UpdatedAt = now
            }
        ]);

        var passwordHash = BCrypt.Net.BCrypt.HashPassword(DefaultPassword, workFactor: 12);
        await Database.GetCollection<User>("users").InsertManyAsync(
        [
            new User
            {
                UserId = 1, FullName = "Admin Seed", Phone = AdminPhone, Email = "admin@themis.local",
                PasswordHash = passwordHash, Role = UserRoles.Admin, Status = "active",
                CreatedAt = now, UpdatedAt = now
            },
            new User
            {
                UserId = 2, FullName = "Staff Seed", Phone = StaffPhone, Email = "staff@themis.local",
                PasswordHash = passwordHash, Role = UserRoles.Staff, Status = "active",
                CreatedAt = now, UpdatedAt = now
            },
            new User
            {
                UserId = 3, FullName = "Customer Seed", Phone = CustomerPhone, Email = CustomerEmail,
                PasswordHash = passwordHash, Role = UserRoles.Customer, Status = "active",
                CreatedAt = now, UpdatedAt = now
            }
        ]);

        await Database.GetCollection<DeliveryAddressDocument>("addresses").InsertOneAsync(new DeliveryAddressDocument
        {
            AddressId = 1,
            UserId = 3,
            RecipientName = "Customer Seed",
            RecipientPhone = CustomerPhone,
            AddressLine = "123 Lê Lợi",
            ProvinceCode = 79,
            Province = "Thành phố Hồ Chí Minh",
            DistrictCode = 760,
            District = "Quận 1",
            WardCode = 26734,
            Ward = "Phường Bến Nghé",
            IsDefault = true,
            CreatedAt = now
        });
    }
}
