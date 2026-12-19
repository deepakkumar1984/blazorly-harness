using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Core.Portfolio;

/// <summary>User-entered list price for a model, in USD per million tokens.</summary>
public sealed record ModelPrice(
    string Provider,
    string Model,
    double InputUsdPerMillion,
    double OutputUsdPerMillion,
    double? CacheReadUsdPerMillion = null,
    double? CacheWriteUsdPerMillion = null);

/// <summary>Route selected for a named role by the model portfolio.</summary>
public sealed record ModelRoleRoute(string Provider, string Model);

public sealed record ModelUsageSummary(
    string Provider,
    string Model,
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    long Requests,
    long CompactionCalls,
    double? EstimatedCostUsd,
    bool Priced)
{
    public long TotalTokens => InputTokens + OutputTokens + CacheReadTokens + CacheWriteTokens;
}

public sealed record SessionUsageCost(
    IReadOnlyList<ModelUsageSummary> ByModel,
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    double? EstimatedCostUsd,
    bool CostComplete)
{
    public long TotalTokens => InputTokens + OutputTokens + CacheReadTokens + CacheWriteTokens;
}

/// <summary>
/// Sums durable assistant/compaction usage per provider/model and prices it from the user's
/// explicit table. Missing prices leave cost unknown (never zero) and CostComplete false.
/// </summary>
public static class UsageCostLedger
{
    private sealed class Bucket(string provider, string model)
    {
        public readonly string Provider = provider;
        public readonly string Model = model;
        public long InputTokens;
        public long OutputTokens;
        public long CacheReadTokens;
        public long CacheWriteTokens;
        public long Requests;
        public long CompactionCalls;
    }

    public static SessionUsageCost Compute(Session session, IReadOnlyList<ModelPrice>? pricing, long? sinceUnixMs = null)
    {
        var buckets = new Dictionary<(string, string), Bucket>(PriceKeyComparer.Instance);
        foreach (var e in session.Events)
        {
            if (sinceUnixMs is { } since && e.Time < since) continue;
            if (e.Type == SessionEventTypes.AssistantMessage)
            {
                try
                {
                    var payload = SessionEventRead.AssistantMessageOf(e);
                    if (payload.Usage is not { } usage) continue;
                    var provider = string.IsNullOrWhiteSpace(payload.Message.Source.Provider) ? "unknown" : payload.Message.Source.Provider!;
                    var model = string.IsNullOrWhiteSpace(payload.Message.Source.Model) ? "unknown" : payload.Message.Source.Model!;
                    Add(buckets, provider, model, usage, compaction: false);
                }
                catch { /* malformed usage rows are ignored */ }
            }
            else if (e.Type == SessionEventTypes.CompactionSummary)
            {
                try
                {
                    if (!e.Data.TryGetProperty("usage", out var usageEl) || usageEl.ValueKind is System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined) continue;
                    var usage = SessionJson.FromElement<TokenUsage>(usageEl);
                    var provider = e.Data.TryGetProperty("provider", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.String ? p.GetString() ?? "unknown" : "unknown";
                    var model = e.Data.TryGetProperty("model", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.String ? m.GetString() ?? "unknown" : "unknown";
                    Add(buckets, provider, model, usage, compaction: true);
                }
                catch { /* old/malformed compaction summaries are ignored */ }
            }
        }

        var rows = new List<ModelUsageSummary>();
        foreach (var bucket in buckets.Values)
        {
            var price = Find(pricing, bucket.Provider, bucket.Model);
            var cost = price is null ? (double?)null
                : bucket.InputTokens / 1_000_000d * price.InputUsdPerMillion
                  + bucket.OutputTokens / 1_000_000d * price.OutputUsdPerMillion
                  + bucket.CacheReadTokens / 1_000_000d * (price.CacheReadUsdPerMillion ?? price.InputUsdPerMillion)
                  + bucket.CacheWriteTokens / 1_000_000d * (price.CacheWriteUsdPerMillion ?? price.InputUsdPerMillion);
            rows.Add(new ModelUsageSummary(bucket.Provider, bucket.Model, bucket.InputTokens, bucket.OutputTokens,
                bucket.CacheReadTokens, bucket.CacheWriteTokens, bucket.Requests, bucket.CompactionCalls, cost, price is not null));
        }
        rows.Sort((a, b) => string.CompareOrdinal(a.Provider, b.Provider) is var c && c != 0 ? c : string.CompareOrdinal(a.Model, b.Model));
        var totalInput = rows.Sum(r => r.InputTokens);
        var totalOutput = rows.Sum(r => r.OutputTokens);
        var totalCacheRead = rows.Sum(r => r.CacheReadTokens);
        var totalCacheWrite = rows.Sum(r => r.CacheWriteTokens);
        var complete = rows.All(r => r.Priced || r.TotalTokens == 0);
        var totalCost = rows.Sum(r => r.EstimatedCostUsd ?? 0);
        return new SessionUsageCost(rows, totalInput, totalOutput, totalCacheRead, totalCacheWrite,
            rows.Any(r => r.Priced) ? totalCost : null, complete);
    }

    public static ModelPrice? Find(IReadOnlyList<ModelPrice>? pricing, string provider, string model)
    {
        if (pricing is null) return null;
        foreach (var p in pricing)
        {
            if (string.Equals(p.Provider.Trim(), provider, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.Model.Trim(), model, StringComparison.OrdinalIgnoreCase))
                return p;
        }
        return null;
    }

    private static void Add(Dictionary<(string, string), Bucket> buckets, string provider, string model, TokenUsage usage, bool compaction)
    {
        var key = (provider.Trim().ToLowerInvariant(), model.Trim().ToLowerInvariant());
        if (!buckets.TryGetValue(key, out var bucket))
        {
            bucket = new Bucket(provider, model);
            buckets[key] = bucket;
        }
        bucket.InputTokens += usage.InputTokens;
        bucket.OutputTokens += usage.OutputTokens;
        bucket.CacheReadTokens += usage.CacheReadTokens ?? 0;
        bucket.CacheWriteTokens += usage.CacheWriteTokens ?? 0;
        if (compaction) bucket.CompactionCalls++;
        else bucket.Requests++;
    }

    private sealed class PriceKeyComparer : IEqualityComparer<(string, string)>
    {
        public static readonly PriceKeyComparer Instance = new();
        public bool Equals((string, string) x, (string, string) y)
            => string.Equals(x.Item1, y.Item1, StringComparison.OrdinalIgnoreCase)
               && string.Equals(x.Item2, y.Item2, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string, string) obj)
            => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Item1), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Item2));
    }
}
