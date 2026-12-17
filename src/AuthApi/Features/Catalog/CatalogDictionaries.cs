using AuthApi.Common;

namespace AuthApi.Features.Catalog;

/// <summary>Storefront menu groups a category can belong to.</summary>
internal static class CategoryGroups
{
    public const string Clothing = "clothing";
    public const string Accessory = "accessory";

    public static bool IsValid(string? value) => value is Clothing or Accessory;
}

/// <summary>Who a category is for; the storefront shows one menu tab per gender that has clothing.</summary>
internal static class CategoryGenders
{
    public const string Male = "male";
    public const string Female = "female";
    public const string Unisex = "unisex";

    public static bool IsValid(string? value) => value is Male or Female or Unisex;
}

/// <summary>
/// Size families. Letter sizes (S..3XL) are for clothing; accessories use a single "Free size",
/// belt lengths or sock ranges, so a filter never mixes "M" with "110 cm".
/// </summary>
internal static class SizeGroups
{
    public const string Clothing = "clothing";
    public const string OneSize = "one_size";
    public const string Belt = "belt";
    public const string Socks = "socks";

    public static bool IsValid(string? value) => value is Clothing or OneSize or Belt or Socks;
}

internal static class DictionaryNames
{
    /// <summary>
    /// Key used to detect duplicate dictionary names: accent-free, lower case and without spaces or
    /// dashes, so "Xám Nhạt", "xam nhat" and "Free size" / "freesize" / "FREE-SIZE" collide.
    /// </summary>
    public static string Key(string name) =>
        new(Text.Fold(name.Replace('–', '-').Replace('—', '-')).Where(c => c is not (' ' or '-' or '_')).ToArray());

    /// <summary>Trimmed, single-spaced name with the first letter upper-cased ("xanh  navy" → "Xanh navy").</summary>
    public static string Tidy(string name)
    {
        var clean = Text.Clean(name) ?? string.Empty;
        return clean.Length == 0 ? clean : char.ToUpper(clean[0]) + clean[1..];
    }
}
