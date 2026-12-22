using System.Text;
using System.Text.RegularExpressions;
using AuthApi.Common;

namespace AuthApi.Features.Products;

/// <summary>
/// Text matching and ranking for the product search. A term typed with accents ("ví") only matches the same
/// accented word; a term without accents ("vi") matches the folded word. The name, category and attributes are
/// tried first, and long texts such as the description only when nothing matches there.
/// </summary>
internal static class ProductSearch
{
    /// <summary><c>Attributes</c> are colours, sizes, materials, occasions and gender; <c>Everything</c> adds descriptions.</summary>
    public sealed record Entry(string Name, string Category, string Attributes, string Everything);

    private readonly record struct Word(string Raw, string Folded);
    private sealed record Term(Word[] Alternatives);

    // Two-word names customers use for the same item; replaced before the query is split.
    private static readonly (string From, string To)[] Phrases =
    [
        ("ba lô", "balo"), ("ba lo", "balo"), ("dây nịt", "thắt lưng"), ("day nit", "that lung"),
        ("áo phông", "áo thun"), ("ao phong", "ao thun"), ("quần bò", "quần jean"), ("quan bo", "quan jean")
    ];

    private static readonly Dictionary<string, string> Synonyms = new()
    {
        ["mũ"] = "nón", ["mu"] = "non", ["nón"] = "mũ", ["non"] = "mu",
        ["vớ"] = "tất", ["vo"] = "tat", ["bóp"] = "ví", ["bop"] = "vi", ["jeans"] = "jean"
    };

    private static string Clean(string? value) => " " + Text.Clean(
        Regex.Replace((value ?? "").Normalize(NormalizationForm.FormC).ToLowerInvariant(), @"[\p{P}\p{S}]+", " ")) + " ";

    public static string NormalizePhrase(string? value)
    {
        var text = Clean(value);
        foreach (var (from, to) in Phrases) text = text.Replace($" {from} ", $" {to} ");
        return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(Text.Fold)
            .Select(word => word switch
            {
                "mu" => "non",
                "bop" => "vi",
                "vo" => "tat",
                "jeans" => "jean",
                _ => word
            }));
    }

    private static Word[] Words(string? value) => Clean(value)
        .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new Word(w, Text.Fold(w))).ToArray();

    private static Term[] Terms(string? query)
    {
        var text = Clean(query);
        foreach (var (from, to) in Phrases) text = text.Replace($" {from} ", $" {to} ");
        return Words(text).DistinctBy(w => w.Raw).Select(w => new Term(
            Synonyms.TryGetValue(w.Raw, out var other) ? [w, new Word(other, Text.Fold(other))] : [w])).ToArray();
    }

    public static bool HasTerms(string? query) => Terms(query).Length > 0;

    private static bool Same(Term term, Word word) => term.Alternatives.Any(t =>
        t.Raw == t.Folded ? word.Folded == t.Folded : word.Raw == t.Raw);

    private static bool Similar(Term term, Word word) => term.Alternatives.Any(t =>
        word.Folded == t.Folded || (t.Folded.Length >= 3 && word.Folded.StartsWith(t.Folded, StringComparison.Ordinal)));

    /// <summary>Best matches first; items with the same score keep their incoming order.</summary>
    public static List<T> Rank<T>(IReadOnlyList<T> items, string? query, Func<T, Entry> describe)
    {
        var terms = Terms(query);
        if (terms.Length == 0) return [.. items];
        var rows = items.Select(item =>
        {
            var entry = describe(item);
            var (name, category) = (Words(entry.Name), Words(entry.Category));
            return (Item: item, Entry: entry, Name: name, Category: category,
                Main: (Word[])[.. name, .. category, .. Words(entry.Attributes)]);
        }).ToList();

        Func<Term, Word, bool> match = Same;
        var found = rows.Where(r => terms.All(t => r.Main.Any(w => Same(t, w)))).ToList();
        if (found.Count == 0)
        {
            match = Similar;
            found = rows.Where(r => terms.All(t => r.Main.Any(w => Similar(t, w)))).ToList();
        }
        if (found.Count == 0)
        {
            found = rows.Where(r =>
            {
                var words = Words(r.Entry.Everything);
                var text = string.Join(' ', words.Select(w => w.Folded));
                return terms.All(t => t.Alternatives.Any(a => a.Folded.Length == 1
                    ? words.Any(w => w.Folded == a.Folded)
                    : text.Contains(a.Folded, StringComparison.Ordinal)));
            }).ToList();
        }

        var phrase = $" {string.Join(' ', terms.Select(t => t.Alternatives[0].Folded))} ";
        return found.OrderByDescending(r =>
        {
            var inCategory = terms.Count(t => r.Category.Any(w => match(t, w)));
            var inName = terms.Count(t => r.Name.Any(w => match(t, w)));
            var wholeName = $" {string.Join(' ', r.Name.Select(w => w.Folded))} ";
            return (inCategory == terms.Length ? 100 : inCategory * 10) + inName * 5
                + (wholeName.Contains(phrase, StringComparison.Ordinal) ? 20 : 0);
        }).Select(r => r.Item).ToList();
    }
}
