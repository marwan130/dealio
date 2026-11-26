namespace Dealio.Application.Ai;

using System.Text.RegularExpressions;

// A strict, provider-independent shape for title attributes. The LLM and the
// local fallback both produce this, so callers never branch on the source.
public sealed record ProductAttributesResult(
    string? Brand,
    string? Model,
    string? Storage,
    string? Color,
    string? Condition,
    string Source,
    string ModelName,
    int PromptTokens,
    int CompletionTokens,
    long LatencyMs,
    bool Cached)
{
    public static ProductAttributesResult Heuristic(string title, string modelName = "heuristic")
    {
        var parsed = HeuristicAttributeParser.Parse(title);
        return new ProductAttributesResult(
            parsed.Brand,
            parsed.Model,
            parsed.Storage,
            parsed.Color,
            parsed.Condition,
            "heuristic",
            modelName,
            0,
            0,
            0,
            false);
    }
}

// Used when the provider is down or returns malformed JSON. This is the
// non-breaking fallback required by the feature: every call still returns a
// usable object, and the caller records source=heuristic.
public static class HeuristicAttributeParser
{
    private static readonly string[] Brands = ProductVocabulary.Brands;

    private static readonly string[] Colors = ProductVocabulary.Colors;

    private static readonly Regex StorageRegex = new(
        @"\b(\d{1,4})\s?(gb|tb)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ModelNoise = new(
        @"\b(new|sealed|unlocked|refurbished|renewed|used|pre-owned|open box|with|and|for|the|edition|wireless|bluetooth|smart|portable|original|genuine|official|latest model)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static ProductAttributesResult Parse(string title)
    {
        var normalized = Regex.Replace(title.Trim(), @"\s+", " ");
        var lower = normalized.ToLowerInvariant();

        var brand = Brands
            .Where(b => Regex.IsMatch(lower, $@"(?<![\p{{L}}\d]){Regex.Escape(b)}(?![\p{{L}}\d])"))
            .OrderByDescending(b => b.Length)
            .FirstOrDefault();
        brand = brand is null ? null : ToTitle(brand);

        var storageMatches = StorageRegex.Matches(normalized);
        string? storage = null;
        var largest = 0.0;
        foreach (Match match in storageMatches)
        {
            if (!double.TryParse(match.Groups[1].Value, out var value)) continue;
            var unit = match.Groups[2].Value.ToUpperInvariant();
            var gigabytes = unit == "TB" ? value * 1024 : value;
            if (gigabytes <= largest) continue;
            largest = gigabytes;
            storage = $"{match.Groups[1].Value}{unit}";
        }

        var color = Colors
            .Where(c => Regex.IsMatch(lower, $@"(?<![\p{{L}}\d]){Regex.Escape(c)}(?![\p{{L}}\d])"))
            .OrderByDescending(c => c.Length)
            .FirstOrDefault();
        color = color is null ? null : ToTitle(color);

        string condition;
        if (Regex.IsMatch(lower, @"\b(refurbished|renewed|re-manufactured)\b")) condition = "refurbished";
        else if (Regex.IsMatch(lower, @"\b(used|pre-owned|second hand)\b")) condition = "used";
        else if (Regex.IsMatch(lower, @"\b(open box|open-box)\b")) condition = "open_box";
        else if (Regex.IsMatch(lower, @"\b(new|sealed|brand new)\b")) condition = "new";
        else condition = "unknown";

        var model = normalized;
        if (brand is not null)
            model = Regex.Replace(model, Regex.Escape(brand), " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        model = StorageRegex.Replace(model, " ");
        if (color is not null)
            model = Regex.Replace(model, Regex.Escape(color), " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        model = ModelNoise.Replace(model, " ");
        model = Regex.Replace(model, @"[\s\-–—,|/]+", " ").Trim(' ', '-', ',', '|', '/');
        if (model.Length > 160) model = model[..160].Trim();

        return new ProductAttributesResult(
            brand,
            string.IsNullOrWhiteSpace(model) ? null : model,
            storage,
            color,
            condition,
            "heuristic",
            "heuristic",
            0,
            0,
            0,
            false);
    }

    private static string ToTitle(string value)
        => string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
}
