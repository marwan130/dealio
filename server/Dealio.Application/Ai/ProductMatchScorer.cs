namespace Dealio.Application.Ai;

using System.Text;
using System.Text.RegularExpressions;

public static class ProductMatchScorer
{
    public static double CosineSimilarity(IReadOnlyList<float> a, IReadOnlyList<float> b)
    {
        if (a.Count == 0 || a.Count != b.Count) return 0;

        double dot = 0, normA = 0, normB = 0;
        for (var i = 0; i < a.Count; i++)
        {
            dot += a[i] * (double)b[i];
            normA += a[i] * (double)a[i];
            normB += b[i] * (double)b[i];
        }

        if (normA == 0 || normB == 0) return 0;
        return dot / (Math.Sqrt(normA) * Math.Sqrt(normB));
    }

    // Guard against the obvious false positive: two different brands with
    // near-identical model names ("Galaxy Buds" sold by two OEMs).
    public static bool BrandsConflict(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        return !string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMatch(double similarity, double threshold)
        => similarity >= threshold && threshold > 0;

    // Embeddings cluster by brand and product family, so "iPhone 15 256GB"
    // and "iPhone 15 512GB" sit almost on top of each other. A cosine
    // threshold alone cannot separate them without also dropping real
    // matches, so a pair that disagrees on a hard, checkable fact is rejected
    // before the similarity gate. Mirrors eval/matching/evaluate.py's
    // spec_conflict() and is covered by the same cases.
    public static bool SpecConflict(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;

        var a = FeatureSet.From(left);
        var b = FeatureSet.From(right);

        foreach (var unit in a.Capacities.Keys.Intersect(b.Capacities.Keys))
        {
            if (!a.Capacities[unit].SetEquals(b.Capacities[unit])) return true;
        }

        if (a.Pure.Count > 0 && b.Pure.Count > 0
            && !a.Pure.IsSubsetOf(b.Pure) && !b.Pure.IsSubsetOf(a.Pure))
            return true;

        foreach (var leftToken in a.LetterNumber)
        {
            var (leftLetters, leftDigits) = Skeleton(leftToken);
            foreach (var rightToken in b.LetterNumber)
            {
                var (rightLetters, rightDigits) = Skeleton(rightToken);
                if (leftLetters.Length > 0 && leftLetters == rightLetters && leftDigits != rightDigits)
                    return true;
            }
        }

        foreach (var token in a.LetterNumber.Concat(b.LetterNumber))
        {
            var suffix = SuffixRegex.Match(token);
            if (!suffix.Success) continue;
            var suffixLetters = suffix.Groups[2].Value;
            if (Ordinals.Contains(suffixLetters)) continue;

            var other = a.LetterNumber.Contains(token) ? b.Pure : a.Pure;
            if (other.Contains(suffix.Groups[1].Value)) return true;
        }

        if (a.Platform.Count > 0 && b.Platform.Count > 0
            && !a.Platform.Overlaps(b.Platform))
            return true;

        if (!a.Words.Intersect(Qualifiers).ToHashSet().SetEquals(b.Words.Intersect(Qualifiers)))
            return true;
        if (a.Words.Contains("without") != b.Words.Contains("without")) return true;

        return false;
    }

    private static readonly HashSet<string> Qualifiers =
    [
        "pro", "max", "plus", "ultra", "lite", "mini", "air", "fe", "se", "edge",
        "slim", "mate", "oled", "submarine", "signature", "master", "anywhere",
    ];

    private static readonly HashSet<string> Platforms =
    [
        "i3", "i5", "i7", "i9", "ryzen", "intel", "amd", "snapdragon", "exynos",
        "dimensity", "mediatek",
    ];

    private static readonly HashSet<string> Ordinals = ["st", "nd", "rd", "th"];

    private static readonly Dictionary<string, string> Roman = new()
    {
        ["ii"] = "2", ["iii"] = "3", ["iv"] = "4", ["vi"] = "6",
    };

    private static readonly Regex UnitRegex = new(
        @"^(\d+(?:\.\d+)?)(tb|gb|mb|ml|kg|mah|hz|mm|cm|inch|l|w|pack)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SuffixRegex = new(
        @"^(\d+(?:\.\d+)?)([a-z]+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TokenRegex = new(
        @"[a-z0-9]+(?:\.[0-9]+)?\+?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex YearRegex = new(
        @"^20[2-3]\d$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static string Prepare(string text)
    {
        var value = text.ToLowerInvariant().Replace("\u2019", "'");
        value = value.Replace("\"", " inch ");

        foreach (var (roman, digit) in Roman)
            value = Regex.Replace(value, $@"\b{roman}\b", digit, RegexOptions.CultureInvariant);

        value = Regex.Replace(value, @"(\d+)\s*-?\s*pack\b", "${1}pack", RegexOptions.CultureInvariant);
        value = Regex.Replace(
            value,
            @"(\d+(?:\.\d+)?)\s*(inches|inch|tb|gb|mb|ml|kg|mah|hz|mm|cm|l|w)\b",
            "${1}${2}",
            RegexOptions.CultureInvariant);
        return value.Replace("inches", "inch");
    }

    private static (string Letters, string Digits) Skeleton(string token)
    {
        var letters = new StringBuilder();
        var digits = new StringBuilder();
        foreach (var c in token)
        {
            if (char.IsLetter(c)) letters.Append(c);
            else if (char.IsDigit(c)) digits.Append(c);
        }
        return (letters.ToString(), digits.ToString());
    }

    private sealed class FeatureSet
    {
        public Dictionary<string, HashSet<string>> Capacities { get; } = new();
        public HashSet<string> Pure { get; } = new(StringComparer.Ordinal);
        public HashSet<string> LetterNumber { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Words { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Platform { get; } = new(StringComparer.Ordinal);

        public static FeatureSet From(string text)
        {
            var features = new FeatureSet();
            foreach (Match match in TokenRegex.Matches(Prepare(text)))
            {
                var token = match.Value;
                var unitMatch = UnitRegex.Match(token);
                if (unitMatch.Success)
                {
                    var value = unitMatch.Groups[1].Value;
                    var unit = unitMatch.Groups[2].Value;
                    if (unit == "gb" && double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var gb) && gb <= 64)
                        features.AddCapacity("ram", value);
                    else if (unit is "gb" or "tb")
                        features.AddCapacity("storage", $"{value}{unit}");
                    else
                        features.AddCapacity(unit, value);
                    continue;
                }

                var stripped = token.TrimEnd('+');
                if (stripped.All(char.IsDigit) && !YearRegex.IsMatch(stripped))
                    features.Pure.Add(stripped);
                else if (stripped.Any(char.IsDigit) && stripped.Any(char.IsLetter))
                    features.LetterNumber.Add(stripped);
                else
                    features.Words.Add(stripped);

                if (Qualifiers.Contains(stripped)) features.Words.Add(stripped);
                if (Platforms.Contains(stripped)) features.Platform.Add(stripped);
            }

            return features;
        }

        private void AddCapacity(string unit, string value)
        {
            if (!Capacities.TryGetValue(unit, out var values))
            {
                values = new HashSet<string>(StringComparer.Ordinal);
                Capacities[unit] = values;
            }
            values.Add(value);
        }
    }
}
