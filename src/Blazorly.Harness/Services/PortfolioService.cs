using Blazorly.Harness.Core.Portfolio;
using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Subagents;

namespace Blazorly.Harness.Services;

public sealed record PortfolioUsageRow(
    string Provider,
    string Model,
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    long Requests,
    double? EstimatedCostUsd,
    bool Priced);

public sealed record PortfolioRoleDefinition(string Id, string Label, string Description);

public sealed record PortfolioSnapshot(
    bool Enabled,
    IReadOnlyDictionary<string, ModelRoleRoute> Roles,
    IReadOnlyList<PortfolioRoleDefinition> RoleDefinitions,
    IReadOnlyList<ModelPrice> Pricing,
    IReadOnlyList<PortfolioUsageRow> Usage,
    int SessionsScanned,
    int VerifiedChanges,
    bool CostComplete,
    double? VerifiedCostUsd,
    double? KnownVerifiedCostUsd,
    double? CostPerVerifiedChangeUsd,
    IReadOnlyList<string> UnpricedModels,
    long GeneratedAt);

/// <summary>
/// Local model-economics view: role routing, token usage, user-supplied list-price estimates,
/// and cost per receipt-proven change. No usage or prices leave the machine.
/// </summary>
public sealed class PortfolioService(HarnessBootstrapper harness)
{
    public static readonly PortfolioRoleDefinition[] RoleDefinitions =
    [
        new("explorer", "Explorer subagent", "Read-only delegated searches. Inherits the chat model unless routed."),
        new("worker", "Worker subagent", "Full-access delegated work. Inherits the chat model unless routed."),
        new("compactor", "Context compactor", "Summarizes old context when the window is under pressure."),
    ];

    private sealed record Scan(SessionHeader Header, Session Session, SessionUsageCost Cost, string ReceiptStatus, IReadOnlyList<string> ChildIds);

    public async Task<PortfolioSnapshot> BuildAsync(CancellationToken ct = default)
    {
        var live = harness.Sessions.LiveSessions().ToDictionary(s => s.Id, StringComparer.Ordinal);
        var scans = new List<Scan>();
        foreach (var header in await harness.Sessions.ListPersistedAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Session session;
                if (live.TryGetValue(header.Id, out var liveSession))
                {
                    session = liveSession;
                }
                else
                {
                    if (harness.Sessions.Persistence is null) continue;
                    var (storedHeader, events) = await harness.Sessions.Persistence.LoadAsync(header.Id, ct).ConfigureAwait(false);
                    session = new Session(storedHeader, events);
                }
                var cost = UsageCostLedger.Compute(session, harness.Settings.ModelPricing);
                var status = "unverified";
                var children = new List<string>();
                if (session.Header.ParentSession is null)
                {
                    status = ReceiptProjector.Build(session).Status;
                    foreach (var e in session.Events)
                    {
                        if (e.Type != "subagent/status") continue;
                        try
                        {
                            var p = SessionEventRead.SubagentStatusOf(e);
                            if (!string.IsNullOrWhiteSpace(p.ChildSessionId)) children.Add(p.ChildSessionId);
                        }
                        catch { /* old or malformed status */ }
                    }
                }
                scans.Add(new Scan(session.Header, session, cost, status, children.Distinct(StringComparer.Ordinal).ToList()));
            }
            catch (OperationCanceledException) { throw; }
            catch { /* unreadable sessions do not break the portfolio */ }
        }
        // Live sessions that have no persisted header yet still count.
        foreach (var session in live.Values)
        {
            if (scans.Any(s => s.Header.Id == session.Id)) continue;
            var cost = UsageCostLedger.Compute(session, harness.Settings.ModelPricing);
            var status = session.Header.ParentSession is null ? ReceiptProjector.Build(session).Status : "unverified";
            scans.Add(new Scan(session.Header, session, cost, status, []));
        }

        var byId = scans.ToDictionary(s => s.Header.Id, StringComparer.Ordinal);
        var verified = scans.Where(s => s.Header.ParentSession is null && s.ReceiptStatus == "proven").ToList();
        var verifiedCostComplete = true;
        var verifiedTotal = 0d;
        var knownVerified = 0d;
        foreach (var root in verified)
        {
            var participants = new List<Scan> { root };
            participants.AddRange(root.ChildIds.Select(id => byId.GetValueOrDefault(id)).Where(x => x is not null)!);
            var complete = participants.All(p => p!.Cost.CostComplete);
            var cost = participants.Sum(p => p!.Cost.EstimatedCostUsd ?? 0);
            knownVerified += cost;
            if (complete) verifiedTotal += cost;
            else verifiedCostComplete = false;
        }

        var usage = scans
            .SelectMany(s => s.Cost.ByModel)
            .GroupBy(r => (r.Provider.ToLowerInvariant(), r.Model.ToLowerInvariant()))
            .Select(g =>
            {
                var first = g.First();
                return new PortfolioUsageRow(first.Provider, first.Model,
                    g.Sum(x => x.InputTokens), g.Sum(x => x.OutputTokens),
                    g.Sum(x => x.CacheReadTokens), g.Sum(x => x.CacheWriteTokens),
                    g.Sum(x => x.Requests),
                    g.Sum(x => x.EstimatedCostUsd ?? 0), g.All(x => x.Priced));
            })
            .OrderByDescending(r => r.EstimatedCostUsd ?? 0).ThenBy(r => r.Provider).ThenBy(r => r.Model)
            .ToList();
        var unpriced = usage.Where(r => !r.Priced && r.InputTokens + r.OutputTokens + r.CacheReadTokens + r.CacheWriteTokens > 0)
            .Select(r => $"{r.Provider}/{r.Model}").ToList();

        return new PortfolioSnapshot(
            harness.Settings.EnableModelPortfolio,
            harness.Settings.ModelPortfolio,
            RoleDefinitions,
            harness.Settings.ModelPricing,
            usage,
            scans.Count,
            verified.Count,
            verifiedCostComplete,
            verifiedCostComplete && verified.Count > 0 ? verifiedTotal : null,
            knownVerified,
            verifiedCostComplete && verified.Count > 0 ? verifiedTotal / verified.Count : null,
            unpriced,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }
}
