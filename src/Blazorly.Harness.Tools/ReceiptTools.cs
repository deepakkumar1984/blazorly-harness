using System.Text;
using System.Text.Json;
using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Core.SystemPrompt;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

/// <summary>
/// Mounts the receipt tool and its short prompt contract. Evidence is captured automatically by
/// the driver; this tool only lets the model declare criteria and cite evidence sequence numbers.
/// </summary>
public sealed class ReceiptPlugin : HarnessPlugin
{
    public override string Name => "receipts";
    public override string[] Inject { get; } = ["tools", "systemPrompt"];

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        var tools = ctx.Get<ToolRuntime>("tools");
        ctx.Effect(tools.Register(new ReceiptTool()).Dispose);
        var prompt = ctx.Get<SystemPromptService>("systemPrompt");
        var section = prompt.RegisterSection("tool:receipt", 108, c =>
            c.HasTool("receipt")
                ? """
                  ## Change Receipts
                  Keep a machine-checkable receipt for coding work:
                  - For non-trivial implementation, first call `receipt` with `action: "contract"` and 1–6 concrete, checkable criteria (plus assumptions/nonGoals when useful). For simple questions, skip it.
                  - Evidence is captured automatically from bash/write/edit tool results. Call `receipt` with `action: "list"` to see evidence event sequence numbers and whether they are fresh or stale.
                  - Before claiming completion, call `receipt` with `action: "attest"` for each criterion. Cite the `evidenceSeqs` that prove it. A `proven` claim without fresh, passing evidence is downgraded by the runtime, so never cite a stale or failed result as proof. Re-run affected checks after edits.
                  - If a criterion cannot be proven, attest it `unverified` (or `failed` if it failed) and say so in the final answer.
                  """
                : "");
        ctx.Effect(section.Dispose);
        return Task.CompletedTask;
    }
}

public sealed record ReceiptArgs(
    string Action,
    IReadOnlyList<string>? Criteria = null,
    IReadOnlyList<string>? Assumptions = null,
    IReadOnlyList<string>? NonGoals = null,
    string? CriterionId = null,
    string? Status = null,
    IReadOnlyList<int>? EvidenceSeqs = null,
    string? Note = null);

public sealed record ReceiptToolOutput(
    string Action,
    string Status,
    string Summary,
    string TreeHash,
    IReadOnlyList<ReceiptCriterionView> Criteria,
    IReadOnlyList<ReceiptEvidenceView> Evidence);

public sealed class ReceiptTool : ToolDefinition<ReceiptArgs, ReceiptToolOutput>
{
    public override string Name => "receipt";

    public override string Description =>
        "Maintain the session's Change Receipt. action=contract sets checkable acceptance criteria; "
        + "action=list returns criteria and captured evidence (including event seq and freshness); "
        + "action=attest records proven/failed/unverified per criterion with cited evidence seqs. "
        + "Evidence is captured by the runtime from bash/write/edit results — never fabricate evidence.";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String("contract | list | attest", values:
                [JsonSerializer.SerializeToElement("contract"), JsonSerializer.SerializeToElement("list"), JsonSerializer.SerializeToElement("attest")]),
            ["criteria"] = JsonSchema.Array(JsonSchema.String(), "Checkable acceptance criteria for action=contract."),
            ["assumptions"] = JsonSchema.Array(JsonSchema.String(), "Optional assumptions behind the contract."),
            ["nonGoals"] = JsonSchema.Array(JsonSchema.String(), "Optional explicit non-goals."),
            ["criterionId"] = JsonSchema.String("Criterion id for action=attest, e.g. c1."),
            ["status"] = JsonSchema.String("proven | failed | unverified", values:
                [JsonSerializer.SerializeToElement("proven"), JsonSerializer.SerializeToElement("failed"), JsonSerializer.SerializeToElement("unverified")]),
            ["evidenceSeqs"] = JsonSchema.Array(JsonSchema.Integer(), "Evidence event sequence numbers from action=list."),
            ["note"] = JsonSchema.String("Optional short explanation for an attestation."),
        },
        required: ["action"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Raw(JsonSerializer.SerializeToElement(new { type = "object" }));

    protected override bool IsConcurrencySafeTyped(ReceiptArgs args) => false;

    protected override ToolCallView? PresentCallTyped(ReceiptArgs args)
    {
        var action = (args.Action ?? "").Trim().ToLowerInvariant();
        return action switch
        {
            "contract" => new()
            {
                Card = "generic",
                Kind = "other",
                Title = args.Criteria is { Count: > 0 }
                    ? $"Set {args.Criteria.Count} acceptance criteria"
                    : "Set acceptance criteria",
                Description = args.Criteria?.FirstOrDefault(),
            },
            "list" => new()
            {
                Card = "generic",
                Kind = "read",
                Title = "Review acceptance criteria and evidence",
            },
            "attest" => new()
            {
                Card = "generic",
                Kind = "other",
                Title = !string.IsNullOrWhiteSpace(args.CriterionId) && !string.IsNullOrWhiteSpace(args.Status)
                    ? $"Mark {args.CriterionId} {args.Status}"
                    : "Record an attestation",
                Description = args.Note,
            },
            _ => new()
            {
                Card = "generic",
                Kind = "other",
                Title = "Update change receipt",
            },
        };
    }

    protected override Task<ReceiptToolOutput> ExecuteTyped(ReceiptArgs args, ToolRunContext exec)
    {
        var session = exec.Session;
        var action = (args.Action ?? "").Trim().ToLowerInvariant();
        string? extra = null;
        switch (action)
        {
            case "contract":
                if (args.Criteria is null || args.Criteria.Count == 0)
                    throw new ToolException("INVALID_ARGS", "contract requires at least one criterion");
                ReceiptLedger.AppendContract(session, args.Criteria, args.Assumptions, args.NonGoals,
                    "agent", session.LatestTurnNumber());
                break;
            case "attest":
                if (string.IsNullOrWhiteSpace(args.CriterionId))
                    throw new ToolException("INVALID_ARGS", "attest requires criterionId");
                if (args.Status is not ("proven" or "failed" or "unverified"))
                    throw new ToolException("INVALID_ARGS", "attest requires status proven, failed, or unverified");
                var seqs = args.EvidenceSeqs ?? [];
                if (args.Status == "proven" && seqs.Count == 0)
                    throw new ToolException("INVALID_ARGS", "proven requires at least one evidenceSeq from receipt action=list");
                ReceiptLedger.AppendAttestation(
                    session, args.CriterionId.Trim(), args.Status, seqs, args.Note,
                    WorkspaceFingerprint.Compute(session.Header.Cwd), session.LatestTurnNumber());
                extra = "If the claim you just recorded is not fresh and supported by passing evidence, the runtime has downgraded it to unverified.";
                break;
            case "list":
                break;
            default:
                throw new ToolException("INVALID_ARGS", "action must be contract, list, or attest");
        }
        var receipt = ReceiptProjector.Build(session);
        var summary = (receipt.Summary ?? "Receipt updated.") + (extra is null ? "" : " " + extra);
        return Task.FromResult(new ReceiptToolOutput(
            action, receipt.Status, summary, receipt.TreeHash,
            receipt.Criteria, receipt.Evidence.Take(25).ToList()));
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(ReceiptArgs args, ReceiptToolOutput value)
    {
        var sb = new StringBuilder();
        sb.Append("CHANGE RECEIPT — ").Append(value.Status.ToUpperInvariant()).AppendLine();
        sb.AppendLine(value.Summary);
        sb.AppendLine("Criteria:");
        foreach (var c in value.Criteria)
        {
            sb.Append("- ").Append(c.Id).Append(" [").Append(c.Status).Append("] ").AppendLine(c.Text);
            if (c.Invalidation is { Length: > 0 } why) sb.Append("    ! ").AppendLine(why);
        }
        if (value.Evidence.Count > 0)
        {
            sb.AppendLine("Captured evidence (latest first):");
            foreach (var e in value.Evidence.Take(15))
            {
                sb.Append("- seq ").Append(e.Seq).Append(" · ").Append(e.Kind).Append(" · ")
                    .Append(e.Passed ? "PASS" : "FAIL").Append(" · ").AppendLine(e.Title);
                sb.Append("    ").Append(e.Summary);
                if (e.Stale) sb.Append(" · STALE");
                sb.AppendLine();
            }
        }
        sb.Append("Workspace seal: ").Append(value.TreeHash.Length > 16 ? value.TreeHash[..16] : value.TreeHash);
        return [new TextBlock(sb.ToString().TrimEnd())];
    }
}

internal static class ReceiptSessionHelpers
{
    public static int LatestTurnNumber(this Core.Sessions.Session session)
    {
        for (var i = session.Seq - 1; i >= 0; i--)
        {
            var e = session.ReadEvents(i, 1)[0];
            if (e.Type == Core.Sessions.SessionEventTypes.TurnStart) return Core.Sessions.SessionEventRead.TurnOf(e);
        }
        return 0;
    }
}
