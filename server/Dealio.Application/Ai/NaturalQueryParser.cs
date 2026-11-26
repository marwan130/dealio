namespace Dealio.Application.Ai;

using System.Globalization;
using System.Text.RegularExpressions;

// The structured understanding of one natural-language product query. Every
// field is optional: a query like "noise cancelling headphones" only fills
// KeyPhrase, and the vector search carries it.
public sealed record NaturalQueryFilters(
    string? Brand,
    string? Category,
    string? Storage,
    string? Color,
    string? Condition,
    decimal? MinPrice,
    decimal? MaxPrice,
    string KeyPhrase)
{
    public bool HasHardFilters =>
        Brand is not null || Category is not null || Storage is not null
        || Color is not null || Condition is not null
        || MinPrice is not null || MaxPrice is not null;
}

public sealed record ParsedNaturalQuery(
    NaturalQueryFilters Filters,
    string Parser,
    long LatencyMs,
    bool Cached);

// Deterministic query understanding. It runs when the provider is not
// configured, when the provider times out, and as a filler for fields the
// model left out. Deliberately conservative: a wrong hard filter hides
// relevant products, so only confident patterns are extracted.
public static class HeuristicQueryParser
{
    private static readonly Regex BetweenRegex = new(
        @"\bbetween\s*\$?\s*(\d[\d,\.]*)\s*(?:egp|usd|\$)?\s*(?:and|-|to)\s*\$?\s*(\d[\d,\.]*)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex MaxPriceRegex = new(
        @"\b(?:under|below|less than|cheaper than|up to|max(?:imum)?(?: of)?|budget(?: of)?)\s*\$?\s*(\d[\d,\.]*)\s*(?:egp|usd|\$|pounds?|eur)?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex MinPriceRegex = new(
        @"\b(?:over|above|more than|at least|starting (?:at|from)|from)\s*\$?\s*(\d[\d,\.]*)\s*(?:egp|usd|\$|pounds?|eur)?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex PriceSuffixRegex = new(
        @"\b(\d[\d,\.]*)\s*(?:egp|usd|pounds?|eur)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex StorageRegex = new(
        @"\b(\d{1,4})\s?(gb|tb)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static NaturalQueryFilters Parse(string query)
    {
        var text = Regex.Replace(query ?? string.Empty, @"\s+", " ").Trim();
        var lower = text.ToLowerInvariant();

        var brand = ProductVocabulary.BrandKeywords
            .Where(k => Regex.IsMatch(lower, $@"(?<![\p{{L}}\d]){Regex.Escape(k.Keyword)}(?![\p{{L}}\d])"))
            .OrderByDescending(k => k.Keyword.Length)
            .Select(k => k.Brand)
            .FirstOrDefault()
            ?? ProductVocabulary.Brands
                .Where(b => Regex.IsMatch(lower, $@"(?<![\p{{L}}\d]){Regex.Escape(b)}(?![\p{{L}}\d])"))
                .OrderByDescending(b => b.Length)
                .FirstOrDefault();

        var category = ProductVocabulary.CategoryKeywords
            .Where(k => Regex.IsMatch(lower, $@"(?<![\p{{L}}\d]){Regex.Escape(k.Keyword)}(?:s|es)?(?![\p{{L}}\d])"))
            .OrderByDescending(k => k.Keyword.Length)
            .Select(k => k.Category)
            .FirstOrDefault();

        var storageMatch = StorageRegex.Match(text);
        var storage = storageMatch.Success
            ? $"{storageMatch.Groups[1].Value}{storageMatch.Groups[2].Value.ToUpperInvariant()}"
            : null;

        var color = ProductVocabulary.Colors
            .Where(c => Regex.IsMatch(lower, $@"(?<![\p{{L}}\d]){Regex.Escape(c)}(?![\p{{L}}\d])"))
            .OrderByDescending(c => c.Length)
            .FirstOrDefault();

        string? condition = null;
        if (Regex.IsMatch(lower, @"\b(refurbished|renewed|re-manufactured)\b")) condition = "refurbished";
        else if (Regex.IsMatch(lower, @"\b(used|pre-owned|second hand)\b")) condition = "used";
        else if (Regex.IsMatch(lower, @"\bopen[ -]box\b")) condition = "open_box";

        var (minPrice, maxPrice) = ParsePrices(text, lower);

        return new NaturalQueryFilters(
            brand is null ? null : Title(brand),
            category,
            storage,
            color is null ? null : Title(color),
            condition,
            minPrice,
            maxPrice,
            text);
    }

    private static (decimal? Min, decimal? Max) ParsePrices(string text, string lower)
    {
        var between = BetweenRegex.Match(text);
        if (between.Success)
        {
            var first = ToDecimal(between.Groups[1].Value);
            var second = ToDecimal(between.Groups[2].Value);
            if (first is not null && second is not null)
                return (Math.Min(first.Value, second.Value), Math.Max(first.Value, second.Value));
        }

        decimal? min = null;
        decimal? max = null;

        var maxMatch = MaxPriceRegex.Match(text);
        if (maxMatch.Success) max = ToDecimal(maxMatch.Groups[1].Value);

        var minMatch = MinPriceRegex.Match(text);
        if (minMatch.Success) min = ToDecimal(minMatch.Groups[1].Value);

        // "5000 EGP laptop" with no comparison word: treat the suffixed
        // amount as a budget ceiling. Only when no explicit bound was found.
        if (min is null && max is null)
        {
            var suffix = PriceSuffixRegex.Match(text);
            if (suffix.Success) max = ToDecimal(suffix.Groups[1].Value);
        }

        if (min is not null && max is not null && min > max) (min, max) = (max, min);
        return (min, max);
    }

    private static decimal? ToDecimal(string value)
    {
        var cleaned = value.Replace(",", string.Empty).TrimEnd('.');
        return decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
               && parsed >= 0 && parsed <= 100_000_000
            ? parsed
            : null;
    }

    private static string Title(string value)
        => string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
}
