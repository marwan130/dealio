namespace Dealio.Application.Ai;

using System.Security.Cryptography;
using System.Text;

// The text that gets embedded is the single biggest quality lever in
// cross-store matching, so it is built in one place and unit tested.
public static class EmbeddingTextBuilder
{
    private const int MaxLength = 1200;

    public static string Build(
        string name,
        string? brand = null,
        string? category = null,
        IEnumerable<string>? attributes = null)
    {
        var builder = new StringBuilder();
        Append(builder, "title", name);
        Append(builder, "brand", brand);
        Append(builder, "category", category);

        if (attributes is not null)
        {
            foreach (var attribute in attributes.Where(a => !string.IsNullOrWhiteSpace(a)).Take(12))
                Append(builder, "attribute", attribute);
        }

        var text = builder.ToString().Trim();
        return text.Length <= MaxLength ? text : text[..MaxLength];
    }

    public static string Fingerprint(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    // Lowercase, collapse punctuation to spaces, and drop duplicate tokens.
    // Keeps "Sony WH-1000XM5" and "sony wh1000xm5" close without destroying
    // the word order the model needs.
    public static string Normalize(string value)
    {
        var cleaned = new StringBuilder(value.Length);
        foreach (var c in value.Normalize(NormalizationForm.FormKC).ToLowerInvariant())
            cleaned.Append(char.IsLetterOrDigit(c) ? c : ' ');

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tokens = cleaned.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => seen.Add(t));
        return string.Join(' ', tokens);
    }

    private static void Append(StringBuilder builder, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        builder.Append(label)
            .Append(": ")
            .Append(Normalize(value))
            .Append('\n');
    }
}
