using Blazorly.Harness.Core.Portfolio;
using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Tests;

[Collection("BlazorlyHome")]
public sealed class PortfolioTests : BootstrapperTestBase
{
    [Fact]
    public void UsageCostLedger_PricesUsagePerModel_AndNeverTreatsMissingPriceAsZero()
    {
        var dir = NewWorkspace();
        try
        {
            var session = new Session(new SessionHeader { Id = "session-cost-unit", CreatedAt = 1, Cwd = dir });
            AppendUsage(session, "priced", "model-a", new TokenUsage(1_000_000, 1_000_000));
            AppendCompactionUsage(session, "priced", "model-a", new TokenUsage(1_000_000, 0));

            var missing = UsageCostLedger.Compute(session, []);
            Assert.False(missing.CostComplete);
            Assert.Null(missing.EstimatedCostUsd);

            var prices = new List<ModelPrice>
            {
                new("priced", "model-a", InputUsdPerMillion: 1, OutputUsdPerMillion: 2),
            };
            var priced = UsageCostLedger.Compute(session, prices);
            Assert.True(priced.CostComplete);
            Assert.Equal(4.0, priced.EstimatedCostUsd!.Value, 5);
            var row = Assert.Single(priced.ByModel);
            Assert.Equal(2_000_000, row.InputTokens);
            Assert.Equal(1_000_000, row.OutputTokens);
            Assert.Equal(1, row.Requests);
            Assert.Equal(1, row.CompactionCalls);
        }
        finally { TryDelete(dir); }
    }

    [Fact]
    public async Task PortfolioService_ReportsCostPerProvenChange_OnlyWhenPricingIsComplete()
    {
        var dir = NewWorkspace();
        try
        {
            await using var boot = new HarnessBootstrapper();
            await boot.StartAsync(default);
            boot.Settings.ModelPricing =
            [
                new ModelPrice("priced", "model-a", InputUsdPerMillion: 1, OutputUsdPerMillion: 2),
            ];
            var session = boot.Sessions.Create(meta: new SessionMeta(Cwd: dir));
            ReceiptLedger.AppendContract(session, ["The thing works"], [], [], "user");
            var tree = WorkspaceFingerprint.Compute(dir);
            var evidence = session.Append(ReceiptEventTypes.Evidence, new ReceiptEvidencePayload(
                "ev", "check", "check", "true", 0, true, "exit 0 · passed", "ok", 0, 1, 1,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), tree, []), new Session.AppendOptions(Ignorable: true));
            ReceiptLedger.AppendAttestation(session, "c1", "proven", [evidence.Seq], null, tree, 1);
            AppendUsage(session, "priced", "model-a", new TokenUsage(1_000_000, 1_000_000));
            Assert.Equal("proven", ReceiptProjector.Build(session, dir).Status);
            await boot.Sessions.Persistence!.FlushAllAsync();

            var snapshot = await new PortfolioService(boot).BuildAsync();
            Assert.Equal(1, snapshot.VerifiedChanges);
            Assert.True(snapshot.CostComplete);
            Assert.Equal(3.0, snapshot.VerifiedCostUsd!.Value, 5);
            Assert.Equal(3.0, snapshot.CostPerVerifiedChangeUsd!.Value, 5);

            AppendUsage(session, "unpriced", "mystery", new TokenUsage(1000, 10));
            await boot.Sessions.Persistence.FlushAllAsync();
            var incomplete = await new PortfolioService(boot).BuildAsync();
            Assert.Equal(1, incomplete.VerifiedChanges);
            Assert.False(incomplete.CostComplete);
            Assert.Null(incomplete.CostPerVerifiedChangeUsd);
            Assert.Contains(incomplete.UnpricedModels, m => m.Contains("mystery"));
            Assert.Equal(3.0, incomplete.KnownVerifiedCostUsd!.Value, 5);
        }
        finally { TryDelete(dir); }
    }

    [Fact]
    public async Task PortfolioRouting_ResolvesOnlyEnabledConfiguredRoles_AndDoesNotLeakAcrossRoleNames()
    {
        var dir = NewWorkspace();
        try
        {
            await using var boot = new HarnessBootstrapper();
            await boot.StartAsync(default);
            boot.Settings.EnableModelPortfolio = true;
            boot.Settings.ModelPortfolio["explorer"] = new ModelRoleRoute("cheap", "fast");
            Assert.Equal(("cheap", "fast"), boot.ResolvePortfolioRole("explorer"));
            Assert.Equal((null, null), boot.ResolvePortfolioRole("worker"));
            boot.Settings.EnableModelPortfolio = false;
            Assert.Equal((null, null), boot.ResolvePortfolioRole("explorer"));
        }
        finally { TryDelete(dir); }
    }

    private static void AppendUsage(Session session, string provider, string model, TokenUsage usage)
    {
        var turn = NextTurn(session);
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(turn));
        session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(turn, 1));
        session.Append(SessionEventTypes.AssistantMessage,
            new SessionPayloads.AssistantMessage(turn, 1,
                Message.CreateAssistant(provider, model, [new TextBlock("worked")]), usage),
            new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(turn, 1));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(turn, new TurnEndReason.Completed()));
    }

    private static void AppendCompactionUsage(Session session, string provider, string model, TokenUsage usage)
    {
        var eventJson = System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            compactionId = "compact-1",
            summary = "summary",
            provider,
            model,
            usage,
        }, SessionJson.Options);
        session.Append(SessionEventTypes.CompactionSummary, eventJson);
    }

    private static int NextTurn(Session session)
    {
        for (var i = session.Seq - 1; i >= 0; i--)
        {
            var e = session.ReadEvents(i, 1)[0];
            if (e.Type == SessionEventTypes.TurnStart) return SessionEventRead.TurnOf(e) + 1;
        }
        return 1;
    }

    private static string NewWorkspace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-portfolio-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
    }
}
