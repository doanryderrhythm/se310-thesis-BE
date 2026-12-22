using AuthApi.Features.Catalog;

namespace AuthApi.Features.Products;

/// <summary>Image of a product for the storefront. <c>Srcset</c> keys are w400, w800, w1200 (uploads only).</summary>
internal sealed record PublicImage(
    long ImageId, string? ImageUrl, string? AltText, long? ColorId = null, int SortOrder = 0, bool IsPrimary = false,
    int? Width = null, int? Height = null, double? FocalX = null, double? FocalY = null,
    Dictionary<string, string>? Srcset = null);

internal sealed record PublicRef(long Id, string Name, string Slug);

/// <summary>A colour a product sells; <c>ImageUrl</c> is that colour's first photo (listing swatches swap to it).</summary>
internal sealed record PublicColor(long ColorId, string? Name, string? HexCode, string? Slug = null, string? ImageUrl = null);

internal sealed record ProductListItem(
    long ProductId, string? Slug, string Name, long CategoryId, string? CategoryName,
    double? PriceMin, double? PriceMax, PublicImage? Image, PublicImage? HoverImage,
    PublicColor[] Colors, string[] Sizes, bool InStock, string? Material, PublicRef? MaterialGroup,
    PublicRef[] Occasions, DateTime? CreatedAt,
    double? CompareAtPrice = null, int? DiscountPercent = null, double? RatingAverage = null, int RatingCount = 0);

internal sealed record PublicCategory(
    long CategoryId, string Name, string? Slug, string? Description, int DisplayOrder, long ProductCount,
    string Group = CategoryGroups.Clothing, string Gender = CategoryGenders.Unisex, string? ImageUrl = null);

internal sealed record PublicAttribute(
    long Id, string Name, string Slug, string? Description, int DisplayOrder, long ProductCount);

internal sealed record SizeSuggestionCandidate(string SizeLabel, double Distance);

internal sealed record SizeSuggestionResponse(
    string? SuggestedSize, string MatchType, bool InStock, SizeSuggestionCandidate[] Candidates);

internal sealed record ProductListQuery(
    string? Q, string? Category, string[] Sizes, string[] Materials, string[] Occasions,
    double? MinPrice, double? MaxPrice, bool InStock, string Sort, int Page, int PageSize, string[]? Colors = null,
    string? CategoryGroup = null);

// ---- Facets (filter options for the current category / search) ------------------------------------------

internal sealed record FacetSize(long SizeId, string Name, string SizeGroup, int ProductCount);
internal sealed record FacetColor(long ColorId, string Name, string? Slug, string? HexCode, int ProductCount);
internal sealed record FacetAttribute(long Id, string Name, string Slug, int ProductCount);

/// <summary>Only values that at least one active product of the scope actually sells.</summary>
internal sealed record CatalogFacetsResponse(
    FacetSize[] Sizes, FacetColor[] Colors, FacetAttribute[] Materials, FacetAttribute[] Occasions,
    double? PriceMin, double? PriceMax, int ProductCount);

internal static class Discounts
{
    /// <summary>Whole-percent saving of <paramref name="price"/> against the "was" price, or null when there is none.</summary>
    public static int? Percent(double? compareAtPrice, double? price) =>
        compareAtPrice is { } was && price is { } now && was > now && was > 0
            ? (int)Math.Round((was - now) / was * 100, MidpointRounding.AwayFromZero)
            : null;
}
