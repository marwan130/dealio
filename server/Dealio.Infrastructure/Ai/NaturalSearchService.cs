namespace Dealio.Infrastructure.Ai;

using System.Diagnostics;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pgvector;
using Pgvector.EntityFrameworkCore;
using Dealio.Application.Ai;
using Dealio.Application.DTOs.Products;
using Dealio.Application.Interfaces.Services;
using Dealio.Domain.Entities;
using Dealio.Domain.Markets;
using Dealio.Infrastructure.Persistence;

public sealed class NaturalSearchOptions
{
    // Below this cosine similarity a neighbour is treated as unrelated. Tuned
    // against eval/search/queries.jsonl; see the README table.
    public double MinSimilarity { get; set; } = 0.55;

    // Query embeddings are deterministic, so caching them is always safe.
    public int EmbeddingCacheHours { get; set; } = 168;

    // Upper bound on HNSW neighbours pulled before filtering. Keeps the query
    // bounded regardless of catalog size.
    public int MaxCandidates { get; set; } = 200;
}

public sealed class NaturalSearchService(
    ApplicationDbContext db,
    INaturalQueryParser queryParser,
    IEmbeddingService embeddings,
    IOptions<NaturalSearchOptions> options,
    ICacheService? cache,
    ILogger<NaturalSearchService> logger) : INaturalSearchService
{
    private readonly NaturalSearchOptions _options = options.Value;

    public async Task<NaturalSearchResponse?> SearchAsync(
        NaturalSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = (request.Query ?? string.Empty).Trim();
        if (query.Length is < 2 or > 300) return null;

        var total = Stopwatch.StartNew();
        var limit = Math.Clamp(request.Limit <= 0 ? 24 : request.Limit, 1, 50);

        var parsed = await queryParser.ParseAsync(query, cancellationToken);
        var filters = parsed.Filters;
        if (!string.IsNullOrWhiteSpace(request.Brand)) filters = filters with { Brand = request.Brand.Trim() };
        if (request.MinPrice.HasValue) filters = filters with { MinPrice = Math.Max(0, request.MinPrice.Value) };
        if (request.MaxPrice.HasValue) filters = filters with { MaxPrice = Math.Max(0, request.MaxPrice.Value) };

        // The catalog is shared across markets; when the UI has a market
        // selected, keep the fast path consistent with the live feed instead
        // of returning products the client would immediately filter out.
        var market = MiddleEastMarkets.Find(request.Market);
        var marketFallback = false;

        var categoryId = request.CategoryId;
        var categoryName = filters.Category;
        if (categoryId is null && categoryName is not null)
        {
            categoryId = await db.Categories.AsNoTracking()
                .Where(c => EF.Functions.ILike(c.Name, categoryName))
                .Select(c => (long?)c.CategoryId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var retrieval = Stopwatch.StartNew();
        var embeddingCached = false;
        long embeddingMs = 0;
        float[]? vector = null;

        // Short product-name lookups are answered from the lexical index first:
        // exact tokens in a few milliseconds, then a typo-tolerant pass. Only
        // descriptive queries pay for an embedding round trip, which is the
        // slowest part of a cold search.
        var lexicalTokens = Tokenize(filters.KeyPhrase ?? query)
            .Where(t => t.Length >= 3 && !StopWords.Contains(t))
            .Where(t => !string.Equals(
                t, filters.Storage?.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var tryLexical = lexicalTokens.Length is > 0 and <= 5;

        List<RankedProduct> ranked = [];
        var source = "keyword";
        var relaxed = false;

        if (tryLexical)
        {
            ranked = await KeywordSearchAsync(
                filters, categoryId, market, limit, cancellationToken, fuzzy: false);
            if (ranked.Count == 0)
                ranked = await KeywordSearchAsync(
                    filters, categoryId, market, limit, cancellationToken, fuzzy: true);

            // A market with no local listings must not hide the shared
            // catalog. Try the unscoped lexical path before paying for an
            // embedding, so a typo like "ipjone" still answers in ~20ms.
            if (ranked.Count == 0 && market is not null
                && !await MarketHasListingsAsync(market, cancellationToken))
            {
                var unscoped = await KeywordSearchAsync(
                    filters, categoryId, null, limit, cancellationToken, fuzzy: false);
                if (unscoped.Count == 0)
                    unscoped = await KeywordSearchAsync(
                        filters, categoryId, null, limit, cancellationToken, fuzzy: true);
                if (unscoped.Count > 0)
                {
                    ranked = unscoped;
                    market = null;
                    marketFallback = true;
                }
            }
        }

        if (ranked.Count == 0)
        {
            (vector, embeddingCached, embeddingMs) =
                await QueryVectorAsync(filters.KeyPhrase ?? query, cancellationToken);

            if (vector is not null)
            {
                (ranked, relaxed) = await VectorSearchWithRelaxAsync(
                    vector, query, filters, categoryId, request.CategoryId,
                    market, limit, cancellationToken);
                source = "vector";

                // The vector token gate can still be too strict for a
                // misspelled token; a fuzzy lexical pass is a cheap last resort.
                if (ranked.Count == 0)
                {
                    ranked = await KeywordSearchAsync(
                        filters, categoryId, market, limit, cancellationToken, fuzzy: true);
                    if (ranked.Count > 0) source = "keyword";
                }
            }
            else
            {
                ranked = await KeywordSearchAsync(
                    filters, categoryId, market, limit, cancellationToken, fuzzy: true);
                source = "keyword";
            }
        }

        // Only cross the market boundary when the selected market has no
        // inventory at all. A market that has listings but no match for this
        // query or price range must stay empty rather than borrowing another
        // market's cheaper offer.
        if (ranked.Count == 0 && market is not null
            && !await MarketHasListingsAsync(market, cancellationToken))
        {
            market = null;
            marketFallback = true;
            relaxed = false;

            if (tryLexical)
            {
                ranked = await KeywordSearchAsync(
                    filters, categoryId, null, limit, cancellationToken, fuzzy: false);
                if (ranked.Count == 0)
                    ranked = await KeywordSearchAsync(
                        filters, categoryId, null, limit, cancellationToken, fuzzy: true);
            }

            if (ranked.Count == 0)
            {
                if (vector is not null)
                {
                    (ranked, relaxed) = await VectorSearchWithRelaxAsync(
                        vector, query, filters, categoryId, request.CategoryId,
                        null, limit, cancellationToken);
                    source = "vector";
                }
                else
                {
                    ranked = await KeywordSearchAsync(
                        filters, categoryId, null, limit, cancellationToken, fuzzy: true);
                    source = "keyword";
                }
            }
            else
            {
                source = "keyword";
            }
        }

        var summaries = await HydrateAsync(ranked, market, cancellationToken);
        retrieval.Stop();

        var ordered = Sort(summaries, request.SortBy);
        total.Stop();

        logger.LogInformation(
            "natural_search chars={Chars} parser={Parser} source={Source} relaxed={Relaxed} market_fallback={MarketFallback} filters_brand={Brand} filters_category={Category} min={Min} max={Max} candidates={Candidates} returned={Returned} embedding_cached={EmbeddingCached} embedding_ms={EmbeddingMs} retrieval_ms={RetrievalMs} took_ms={TookMs}",
            query.Length, parsed.Parser, source, relaxed, marketFallback,
            filters.Brand ?? "-", filters.Category ?? "-", filters.MinPrice, filters.MaxPrice,
            ranked.Count, ordered.Count, embeddingCached, embeddingMs,
            retrieval.ElapsedMilliseconds, total.ElapsedMilliseconds);

        return new NaturalSearchResponse
        {
            Query = query,
            Source = source,
            Parser = parsed.Parser,
            Filters = filters,
            Content = ordered,
            TotalElements = ranked.Count,
            TookMs = total.ElapsedMilliseconds,
            EmbeddingCached = embeddingCached,
            EmbeddingMs = embeddingMs,
            RetrievalMs = retrieval.ElapsedMilliseconds,
            ParseMs = parsed.LatencyMs,
            Relaxed = relaxed,
            MarketFallback = marketFallback,
        };
    }

    private async Task<(List<RankedProduct> Ranked, bool Relaxed)> VectorSearchWithRelaxAsync(
        float[] vector,
        string rawQuery,
        NaturalQueryFilters filters,
        long? categoryId,
        long? explicitCategoryId,
        MarketInfo? market,
        int limit,
        CancellationToken ct)
    {
        var ranked = await VectorSearchAsync(vector, rawQuery, filters, categoryId, market, limit, ct);

        // Only relax secondary attributes (category, storage, color, condition),
        // never drop an explicit or parsed Brand since that returns wrong-brand items.
        var hasSoftFilters = categoryId is not null
                             || filters.Storage is not null || filters.Color is not null
                             || filters.Condition is not null;
        if (ranked.Count == 0 && hasSoftFilters)
        {
            var relaxedFilters = filters with
            {
                Category = null,
                Storage = null,
                Color = null,
                Condition = null,
            };
            ranked = await VectorSearchAsync(
                vector, rawQuery, relaxedFilters, explicitCategoryId, market, limit, ct);
            return (ranked, ranked.Count > 0);
        }

        return (ranked, false);
    }

    private async Task<(float[]? Vector, bool Cached, long Ms)> QueryVectorAsync(
        string text, CancellationToken ct)
    {
        if (!embeddings.IsConfigured || string.IsNullOrWhiteSpace(text)) return (null, false, 0);

        var key = EmbeddingKey(text);
        if (cache is not null)
        {
            var cached = await cache.GetAsync<float[]>(key, ct);
            if (cached is { Length: > 0 }) return (cached, true, 0);
        }

        var stopwatch = Stopwatch.StartNew();
        var vector = await embeddings.EmbedAsync(text, ct);
        stopwatch.Stop();

        if (vector is { Length: > 0 } && cache is not null)
            await cache.SetAsync(
                key,
                vector,
                TimeSpan.FromHours(Math.Clamp(_options.EmbeddingCacheHours, 1, 24 * 30)),
                ct);

        return (vector, false, stopwatch.ElapsedMilliseconds);
    }

    private async Task<List<RankedProduct>> VectorSearchAsync(
        float[] values,
        string rawQuery,
        NaturalQueryFilters filters,
        long? categoryId,
        MarketInfo? market,
        int limit,
        CancellationToken ct)
    {
        var vector = new Vector(values);
        var fetch = Math.Clamp(limit * 5, 50, Math.Clamp(_options.MaxCandidates, 50, 1000));

        var query = from embedding in db.ProductEmbeddings.AsNoTracking()
                    join product in db.Products.AsNoTracking()
                        on embedding.ProductId equals product.ProductId
                    where embedding.Model == embeddings.Model
                    select new { embedding, product };

        if (!string.IsNullOrWhiteSpace(filters.Brand))
        {
            var brand = filters.Brand;
            query = query.Where(x =>
                EF.Functions.ILike(x.product.Brand!, brand)
                || EF.Functions.ILike(x.product.Name, $"%{brand}%")
                || db.ProductAttributes.Any(a => a.ProductId == x.product.ProductId
                                                 && EF.Functions.ILike(a.Brand!, brand))
                || ((x.product.Brand == null || x.product.Brand == "") && !db.ProductAttributes.Any(a => a.ProductId == x.product.ProductId && a.Brand != null && a.Brand != "")));
        }

        if (categoryId.HasValue)
        {
            var id = categoryId.Value;
            query = query.Where(x => x.product.CategoryId == id);
        }

        var scoped = market is not null;
        var country = market?.Country ?? string.Empty;
        var code = market?.Code ?? string.Empty;
        if (scoped)
        {
            // Stores created by the import path use the country name; the
            // eval seed and older rows sometimes store the market code.
            query = query.Where(x => x.product.Listings.Any(l => l.IsActive
                && (l.Store.Country == country || l.Store.Country == code)));
        }

        if (!string.IsNullOrWhiteSpace(filters.Storage))
        {
            // "256 GB" and "256GB" describe the same capacity.
            var storage = filters.Storage.Replace(" ", string.Empty);
            query = query.Where(x => db.ProductAttributes.Any(a =>
                a.ProductId == x.product.ProductId
                && a.Storage != null
                && EF.Functions.ILike(a.Storage.Replace(" ", string.Empty), storage)));
        }

        if (!string.IsNullOrWhiteSpace(filters.Color))
        {
            var color = filters.Color;
            query = query.Where(x =>
                db.ProductAttributes.Any(a => a.ProductId == x.product.ProductId
                                              && a.Color != null
                                              && EF.Functions.ILike(a.Color, color))
                || EF.Functions.ILike(x.product.Name, $"%{color}%"));
        }

        if (!string.IsNullOrWhiteSpace(filters.Condition))
        {
            var condition = filters.Condition;
            query = query.Where(x => db.ProductAttributes.Any(a =>
                a.ProductId == x.product.ProductId
                && a.Condition != null
                && EF.Functions.ILike(a.Condition, condition)));
        }

        if (filters.MinPrice.HasValue)
        {
            var min = filters.MinPrice.Value;
            query = query.Where(x => x.product.Listings.Any(l => l.IsActive
                    && (!scoped || l.Store.Country == country || l.Store.Country == code))
                && !x.product.Listings.Any(l => l.IsActive
                    && (!scoped || l.Store.Country == country || l.Store.Country == code)
                    && l.PriceHistories.OrderByDescending(h => h.RecordedAt)
                        .Select(h => (decimal?)h.Price).FirstOrDefault() < min));
        }

        if (filters.MaxPrice.HasValue)
        {
            var max = filters.MaxPrice.Value;
            query = query.Where(x => x.product.Listings.Any(l => l.IsActive
                && (!scoped || l.Store.Country == country || l.Store.Country == code)
                && l.PriceHistories.OrderByDescending(h => h.RecordedAt)
                    .Select(h => (decimal?)h.Price).FirstOrDefault() <= max));
        }

        var candidates = await query
            .OrderBy(x => x.embedding.Embedding.CosineDistance(vector))
            .Take(fetch)
            .Select(x => new
            {
                x.product.ProductId,
                x.product.Name,
                x.product.Brand,
                Distance = x.embedding.Embedding.CosineDistance(vector),
            })
            .ToListAsync(ct);

        var floor = Math.Clamp(_options.MinSimilarity, -1, 0.999);
        var semanticHighFloor = Math.Max(floor, 0.78);
        var phrase = string.IsNullOrWhiteSpace(filters.KeyPhrase) ? rawQuery : filters.KeyPhrase;
        var searchTokens = Tokenize(phrase)
            .Where(t => !StopWords.Contains(t))
            .Where(t => !string.Equals(t, filters.Storage?.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var modelTokens = searchTokens.Where(t => t.Any(char.IsDigit)).ToArray();
        var textTokens = searchTokens.Where(t => t.Length >= 3 && !t.Any(char.IsDigit)).ToArray();

        return candidates
            .Select(c =>
            {
                var similarity = 1 - c.Distance;
                if (similarity < floor) return null;

                var productText = $"{c.Name} {c.Brand}";
                var productTokens = Tokenize(productText).ToHashSet(StringComparer.OrdinalIgnoreCase);

                if (modelTokens.Length > 0 && !modelTokens.All(mt => productTokens.Contains(mt)))
                    return null;

                var matchRatio = 0.0;
                if (textTokens.Length > 0)
                {
                    var hits = textTokens.Count(t => productTokens.Any(pt =>
                        pt.Contains(t, StringComparison.OrdinalIgnoreCase)
                        || (t.Length >= 4 && pt.Length >= 4 && Similarity(t, pt) >= FuzzyThreshold)));
                    matchRatio = hits / (double)textTokens.Length;
                    if (hits == 0 && similarity < semanticHighFloor)
                        return null;
                }

                return new
                {
                    Product = new RankedProduct(c.ProductId, similarity),
                    Score = similarity + (0.25 * matchRatio),
                };
            })
            .Where(x => x is not null)
            .OrderByDescending(x => x!.Score)
            .Take(limit)
            .Select(x => x!.Product)
            .ToList();
    }

    private static readonly char[] TokenSeparators =
        [' ', ',', '-', '/', '|', '(', ')', '.', ':', ';', '+', '_', '\'', '"', '&'];

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "for", "with", "and", "from", "under", "below", "over", "above",
        "less", "than", "cheap", "best", "good", "price", "deal", "deals", "new",
    };

    // A token matches when it is a substring of a product token, or when the
    // two are close enough that a single keystroke/transposition explains the
    // difference ("ipjone" -> "iphone", "headfones" -> "headphones").
    private const double FuzzyThreshold = 0.7;

    private static string[] Tokenize(string input)
        => input.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private Task<bool> MarketHasListingsAsync(MarketInfo market, CancellationToken ct)
    {
        var country = market.Country;
        var code = market.Code;
        return db.StoreProductListings.AsNoTracking()
            .AnyAsync(l => l.IsActive
                && (l.Store.Country == country || l.Store.Country == code), ct);
    }

    // Text search for short product-name queries and the fallback when the
    // embedding provider is unavailable. It keeps search usable (and the UI
    // honest, via Source=keyword) instead of returning an empty grid.
    private async Task<List<RankedProduct>> KeywordSearchAsync(
        NaturalQueryFilters filters,
        long? categoryId,
        MarketInfo? market,
        int limit,
        CancellationToken ct,
        bool fuzzy)
    {
        var tokens = Tokenize(filters.KeyPhrase ?? string.Empty)
            .Select(t => t.ToLowerInvariant())
            .Where(t => t.Length >= 3 && !StopWords.Contains(t))
            .Where(t => !string.Equals(
                t, filters.Storage?.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (tokens.Length == 0) return [];

        var query = db.Products.AsNoTracking();

        if (categoryId.HasValue)
        {
            var id = categoryId.Value;
            query = query.Where(p => p.CategoryId == id);
        }

        var scoped = market is not null;
        var country = market?.Country ?? string.Empty;
        var code = market?.Code ?? string.Empty;
        if (scoped)
        {
            query = query.Where(p => p.Listings.Any(l => l.IsActive
                && (l.Store.Country == country || l.Store.Country == code)));
        }

        if (!string.IsNullOrWhiteSpace(filters.Brand))
        {
            var brand = filters.Brand;
            query = query.Where(p => EF.Functions.ILike(p.Brand!, brand)
                                     || db.ProductAttributes.Any(a => a.ProductId == p.ProductId
                                                                      && EF.Functions.ILike(a.Brand!, brand)));
        }

        if (!string.IsNullOrWhiteSpace(filters.Storage))
        {
            var storage = filters.Storage.Replace(" ", string.Empty);
            query = query.Where(p => db.ProductAttributes.Any(a =>
                a.ProductId == p.ProductId
                && a.Storage != null
                && EF.Functions.ILike(a.Storage.Replace(" ", string.Empty), storage)));
        }

        if (!string.IsNullOrWhiteSpace(filters.Color))
        {
            var color = filters.Color;
            query = query.Where(p =>
                db.ProductAttributes.Any(a => a.ProductId == p.ProductId
                                              && a.Color != null
                                              && EF.Functions.ILike(a.Color, color))
                || EF.Functions.ILike(p.Name, $"%{color}%"));
        }

        if (!string.IsNullOrWhiteSpace(filters.Condition))
        {
            var condition = filters.Condition;
            query = query.Where(p => db.ProductAttributes.Any(a =>
                a.ProductId == p.ProductId
                && a.Condition != null
                && EF.Functions.ILike(a.Condition, condition)));
        }

        if (filters.MinPrice.HasValue)
        {
            var min = filters.MinPrice.Value;
            query = query.Where(p => p.Listings.Any(l => l.IsActive
                    && (!scoped || l.Store.Country == country || l.Store.Country == code))
                && !p.Listings.Any(l => l.IsActive
                    && (!scoped || l.Store.Country == country || l.Store.Country == code)
                    && l.PriceHistories.OrderByDescending(h => h.RecordedAt)
                        .Select(h => (decimal?)h.Price).FirstOrDefault() < min));
        }

        if (filters.MaxPrice.HasValue)
        {
            var max = filters.MaxPrice.Value;
            query = query.Where(p => p.Listings.Any(l => l.IsActive
                && (!scoped || l.Store.Country == country || l.Store.Country == code)
                && l.PriceHistories.OrderByDescending(h => h.RecordedAt)
                    .Select(h => (decimal?)h.Price).FirstOrDefault() <= max));
        }

        // Prefilter in Postgres so a large catalog never streams into memory.
        // The exact pass uses the trigram index; the fuzzy pass lowers the bar
        // to catch misspellings before the in-memory score confirms them.
        // An explicit OR chain keeps the SQL flat; an unnest-based `Any` over
        // the token array confuses Npgsql's type-mapping inference.
        Expression<Func<Product, bool>>? tokenPredicate = null;
        foreach (var token in tokens)
        {
            var t = token;
            tokenPredicate = Or(tokenPredicate, p =>
                EF.Functions.ILike(p.Name, "%" + t + "%")
                || (p.Brand != null && EF.Functions.ILike(p.Brand, "%" + t + "%"))
                || (fuzzy && (
                    EF.Functions.TrigramsWordSimilarity(t, p.Name) >= 0.3
                    || (p.Brand != null && EF.Functions.TrigramsWordSimilarity(t, p.Brand) >= 0.3))));
        }

        if (tokenPredicate is not null) query = query.Where(tokenPredicate);

        var rows = await query
            .OrderByDescending(p => p.CreatedAt)
            .Take(Math.Clamp(limit * 20, 200, 1000))
            .Select(p => new { p.ProductId, p.Name, p.Brand })
            .ToListAsync(ct);

        return rows
            .Select(r =>
            {
                var score = ScoreName(r.Name, r.Brand, tokens, fuzzy);
                return score > 0 ? new RankedProduct(r.ProductId, score) : null;
            })
            .Where(r => r is not null)
            .OrderByDescending(r => r!.Similarity)
            .Take(limit)
            .Select(r => r!)
            .ToList();
    }

    private static double ScoreName(string name, string? brand, string[] tokens, bool fuzzy)
    {
        var productTokens = Tokenize($"{name} {brand}")
            .Select(t => t.ToLowerInvariant())
            .Where(t => t.Length > 0)
            .ToArray();

        var matched = 0;
        var scoreSum = 0.0;
        foreach (var token in tokens)
        {
            var best = 0.0;
            foreach (var productToken in productTokens)
            {
                if (productToken.Contains(token, StringComparison.Ordinal))
                {
                    best = 1;
                    break;
                }

                if (fuzzy && token.Length >= 4 && productToken.Length >= 4)
                {
                    var similarity = Similarity(token, productToken);
                    if (similarity > best) best = similarity;
                }
            }

            if (best >= FuzzyThreshold) matched++;
            scoreSum += best;
        }

        if (matched == 0) return 0;

        var coverage = matched / (double)tokens.Length;
        if (tokens.Length > 1 && coverage < 0.5) return 0;

        // Coverage decides the order; the small tie-breaker keeps closer
        // spellings ahead of looser ones.
        return coverage + (scoreSum / tokens.Length) * 0.01;
    }

    private static Expression<Func<T, bool>>? Or<T>(
        Expression<Func<T, bool>>? left,
        Expression<Func<T, bool>> right)
    {
        if (left is null) return right;

        var parameter = Expression.Parameter(typeof(T), "p");
        var body = Expression.OrElse(
            new ParameterReplacer(left.Parameters[0], parameter).Visit(left.Body)!,
            new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body)!);
        return Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to)
        : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == from ? to : base.VisitParameter(node);
    }

    // Optimal string alignment (Levenshtein plus adjacent transpositions), so
    // "iphnoe" is one edit away from "iphone" instead of two.
    private static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        if (string.Equals(a, b, StringComparison.Ordinal)) return 1;

        var rows = a.Length + 1;
        var cols = b.Length + 1;
        var matrix = new int[rows, cols];
        for (var i = 0; i < rows; i++) matrix[i, 0] = i;
        for (var j = 0; j < cols; j++) matrix[0, j] = j;

        for (var i = 1; i < rows; i++)
        {
            for (var j = 1; j < cols; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var value = Math.Min(
                    Math.Min(matrix[i - 1, j] + 1, matrix[i, j - 1] + 1),
                    matrix[i - 1, j - 1] + cost);
                if (i > 1 && j > 1
                    && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    value = Math.Min(value, matrix[i - 2, j - 2] + 1);
                }

                matrix[i, j] = value;
            }
        }

        var distance = matrix[a.Length, b.Length];
        return 1.0 - distance / (double)Math.Max(a.Length, b.Length);
    }

    private async Task<List<ProductSummaryResponse>> HydrateAsync(
        IReadOnlyList<RankedProduct> ranked, MarketInfo? market, CancellationToken ct)
    {
        if (ranked.Count == 0) return [];

        var ids = ranked.Select(r => r.ProductId).ToList();

        var products = await db.Products.AsNoTracking()
            .Where(p => ids.Contains(p.ProductId))
            .Select(p => new
            {
                p.ProductId,
                p.Name,
                p.Brand,
                Category = p.Category != null ? p.Category.Name : null,
                Image = p.Images.OrderByDescending(i => i.IsPrimary).Select(i => i.Url).FirstOrDefault(),
            })
            .ToListAsync(ct);

        // One row per active listing with only its latest observation, so the
        // price summary needs two round trips total instead of one query per
        // product (the N+1 the catalog feed used to have). A market-scoped
        // search also scopes the price and store count to that market.
        var scoped = market is not null;
        var country = market?.Country ?? string.Empty;
        var code = market?.Code ?? string.Empty;
        var listings = await db.StoreProductListings.AsNoTracking()
            .Where(l => ids.Contains(l.ProductId) && l.IsActive
                && (!scoped || l.Store.Country == country || l.Store.Country == code))
            .Select(l => new
            {
                l.ProductId,
                l.StoreId,
                Latest = l.PriceHistories
                    .OrderByDescending(h => h.RecordedAt)
                    .Select(h => new { h.Price, h.CurrencyCode })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);

        var listingsByProduct = listings
            .GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var productsById = products.ToDictionary(p => p.ProductId);

        var summaries = new List<ProductSummaryResponse>(ranked.Count);
        foreach (var candidate in ranked)
        {
            if (!productsById.TryGetValue(candidate.ProductId, out var product)) continue;
            var productListings = listingsByProduct.GetValueOrDefault(candidate.ProductId) ?? [];
            var latest = productListings
                .Where(l => l.Latest is not null)
                .Select(l => l.Latest!)
                .ToList();
            var currencies = latest.Select(l => l.CurrencyCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var comparable = currencies.Count == 1 ? currencies[0] : null;
            var lowest = comparable is null ? (decimal?)null : latest.Min(l => l.Price);

            summaries.Add(new ProductSummaryResponse
            {
                ProductId = product.ProductId,
                Name = product.Name,
                Brand = product.Brand,
                Category = product.Category,
                PrimaryImage = product.Image,
                LowestPrice = lowest,
                Currency = comparable,
                CurrencyCode = comparable,
                StoreCount = productListings.Select(l => l.StoreId).Distinct().Count(),
            });
        }

        return summaries;
    }

    private static List<ProductSummaryResponse> Sort(
        IReadOnlyList<ProductSummaryResponse> summaries, string? sortBy)
    {
        // Relevance = the order the vector index returned; the list already
        // arrives ranked, so sorting is only applied when asked for.
        return sortBy switch
        {
            "price_asc" => summaries.OrderBy(s => s.LowestPrice ?? decimal.MaxValue).ToList(),
            "price_desc" => summaries.OrderByDescending(s => s.LowestPrice ?? decimal.MinValue).ToList(),
            "name" => summaries.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            "stores" or "store" => summaries.OrderByDescending(s => s.StoreCount).ToList(),
            _ => summaries.ToList(),
        };
    }

    private string EmbeddingKey(string text)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Trim().ToLowerInvariant())));
        return $"qemb:v1:{embeddings.Model}:{hash.ToLowerInvariant()}";
    }

    private sealed record RankedProduct(Guid ProductId, double Similarity);
}
