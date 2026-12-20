using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Core.Schedule;

public sealed record ScheduleOptions
{
    /// <summary>Fixed-rate floor in seconds (dsh: 5 minutes; tests lower it).</summary>
    public int MinEverySeconds { get; set; } = 300;
    public int TickMs { get; set; } = 2_000;
}

public sealed record ScheduleRecord(
    string Id,
    string Kind, // after | at | every
    string Text,
    long CreatedAtMs,
    long DueMs,
    int? EverySeconds,
    bool Done,
    long? LastDeliveredMs);

/// <summary>
/// Session-local reminders: three rule kinds (after_seconds / at / every_seconds), durable
/// state folded from schedule/change events, delivery as ordinary followup turns when the
/// owning agent goes idle. Forked sessions do not inherit (the fold starts at SeedLength);
/// delivery is at-least-once; recurring catch-up contributes only the latest overdue tick.
/// </summary>
public sealed class ScheduleService : IAsyncDisposable
{
    public const string ServiceKey = "schedule";

    private readonly HarnessContext _ctx;
    private readonly AgentRuntime _agents;
    private readonly SessionStore _sessions;
    private readonly ConcurrentDictionary<string, (int Seq, Dictionary<string, ScheduleRecord> Records)> _folds = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _loopCts = new();
    private int _counter;

    public ScheduleService(HarnessContext ctx, ScheduleOptions options)
    {
        _ctx = ctx;
        _agents = ctx.Get<AgentRuntime>(AgentRuntime.ServiceKey);
        _sessions = ctx.Get<SessionStore>(SessionStore.ServiceKey);
        Options = options;
    }

    public ScheduleOptions Options { get; set; }

    public static ScheduleService Mount(HarnessContext ctx, ScheduleOptions? options = null)
    {
        var service = new ScheduleService(ctx, options ?? new ScheduleOptions());
        ctx.Provide(ServiceKey, service);
        SchedulePlugin.Apply(ctx, service);
        _ = Task.Run(() => service.DeliveryLoop(service._loopCts.Token));
        return service;
    }

    public IReadOnlyList<ScheduleRecord> List(string sessionId)
        => [.. Fold(Session(sessionId)).Records.Values.OrderBy(r => r.DueMs)];

    public ScheduleRecord Create(string sessionId, string text, int? afterSeconds, string? at, int? everySeconds)
    {
        var rules = new[] { afterSeconds.HasValue, !string.IsNullOrWhiteSpace(at), everySeconds.HasValue }.Count(v => v);
        if (rules != 1)
            throw new ToolException("SCHEDULE_RULE_REQUIRED", "provide exactly one of after_seconds, at, or every_seconds");
        if (everySeconds is { } every && every < Options.MinEverySeconds)
            throw new ToolException("SCHEDULE_TOO_FREQUENT", $"every_seconds must be at least {Options.MinEverySeconds}");

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long due;
        string kind;
        if (afterSeconds is { } seconds)
        {
            kind = "after";
            due = now + seconds * 1000L;
        }
        else if (!string.IsNullOrWhiteSpace(at))
        {
            if (!DateTimeOffset.TryParse(at, out var when))
                throw new ToolException("SCHEDULE_INVALID_AT", $"'{at}' is not a parseable ISO-8601 timestamp");
            kind = "at";
            due = when.ToUnixTimeMilliseconds();
        }
        else
        {
            kind = "every";
            due = now + everySeconds!.Value * 1000L;
        }

        var record = new ScheduleRecord($"sched_{++_counter}", kind, text, now, due, everySeconds, Done: false, LastDeliveredMs: null);
        Append(sessionId, "create", record);
        return record;
    }

    public void Delete(string sessionId, string id)
    {
        var current = Fold(Session(sessionId)).Records.GetValueOrDefault(id)
            ?? throw new ToolException("SCHEDULE_NOT_FOUND", $"no schedule named '{id}'");
        Append(sessionId, "delete", current);
    }

    private Session Session(string sessionId)
        => _sessions.Get(sessionId) ?? throw new ToolException("SCHEDULE_NO_SESSION", $"session '{sessionId}' is not live");

    private void Append(string sessionId, string action, ScheduleRecord record)
    {
        _folds.TryRemove(sessionId, out _); // force a re-fold from the log
        Session(sessionId).Append(SessionEventTypes.ScheduleChange, new { action, record });
    }

    /// <summary>Folds the durable schedule/change log for one session (fork-safe: seed events excluded).</summary>
    public (int Seq, Dictionary<string, ScheduleRecord> Records) Fold(Session session)
    {
        var events = session.Events;
        if (_folds.GetValueOrDefault(session.Id) is { } cached && cached.Seq == events.Count) return cached;

        var records = new Dictionary<string, ScheduleRecord>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            if (e.Seq < session.Header.SeedLength) continue; // forked sessions do not inherit
            if (e.Type != SessionEventTypes.ScheduleChange) continue;
            var action = e.Data.GetProperty("action").GetString();
            var record = e.Data.GetProperty("record").Deserialize<ScheduleRecord>(SessionJson.Options)!;
            switch (action)
            {
                case "create":
                case "deliver":
                    records[record.Id] = record;
                    break;
                case "delete":
                    records.Remove(record.Id);
                    break;
            }
        }
        var state = (events.Count, records);
        _folds[session.Id] = state;
        return state;
    }

    private async Task DeliveryLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Options.TickMs, ct).ConfigureAwait(false);
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                foreach (var agent in _agents.LiveAgents())
                {
                    if (agent.Status != AgentStatus.Idle) continue;
                    foreach (var record in Fold(agent.Session).Records.Values.ToList())
                    {
                        if (record.Done || record.DueMs > now) continue;
                        var due = record.DueMs;
                        if (record.Kind == "every" && record.LastDeliveredMs is not null)
                        {
                            // Catch-up advances to the latest overdue tick, anchored on the period.
                            var period = record.EverySeconds!.Value * 1000L;
                            var ticks = Math.Max(1, (now - record.DueMs) / period);
                            due = record.DueMs + ticks * period;
                        }
                        var updated = record with { DueMs = due, Done = record.Kind != "every", LastDeliveredMs = now };
                        Append(agent.Session.Id, "deliver", updated);
                        agent.Followup(Message.CreateUserText($"Scheduled reminder: {record.Text}"));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // a failed delivery tick retries on the next tick
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _loopCts.Cancel();
        _loopCts.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Model-facing schedule tool (create/list/delete).</summary>
public static class SchedulePlugin
{
    public static void Apply(HarnessContext ctx, ScheduleService service)
    {
        var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceKey);
        ctx.Effect(tools.Register(new ScheduleTool(service)).Dispose);
    }
}

public sealed record ScheduleToolOutput(
    string Action,
    ScheduleRecord? Record = null,
    IReadOnlyList<ScheduleRecord>? Records = null,
    string? DeletedId = null);

public sealed class ScheduleTool(ScheduleService service) : ToolDefinition<ScheduleTool.Args, ScheduleToolOutput>
{
    public sealed record Args(
        string Action,
        string? Text = null,
        [property: JsonPropertyName("after_seconds")] int? AfterSeconds = null,
        string? At = null,
        [property: JsonPropertyName("every_seconds")] int? EverySeconds = null,
        string? Id = null);

    public override string Name => "schedule";

    public override string Description =>
        "Manage session-local reminders delivered as follow-up turns when idle: "
        + "'create' requires text and exactly one rule (after_seconds, at ISO-8601, or every_seconds >= "
        + service.Options.MinEverySeconds + "), 'list' shows pending schedules, 'delete' cancels by id.";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String("Operation: 'create', 'list', or 'delete'.", values:
            [
                JsonSerializer.SerializeToElement("create"),
                JsonSerializer.SerializeToElement("list"),
                JsonSerializer.SerializeToElement("delete"),
            ]),
            ["text"] = JsonSchema.String("Reminder text ('create')."),
            ["after_seconds"] = JsonSchema.Integer("One-shot delay in seconds ('create')."),
            ["at"] = JsonSchema.String("Absolute ISO-8601 timestamp ('create')."),
            ["every_seconds"] = JsonSchema.Integer("Fixed-rate period in seconds ('create')."),
            ["id"] = JsonSchema.String("Schedule id to delete ('delete')."),
        },
        required: ["action"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String(),
            ["record"] = JsonSchema.Object(additionalProperties: true),
            ["records"] = JsonSchema.Array(JsonSchema.Object(additionalProperties: true)),
            ["deletedId"] = JsonSchema.String(),
        },
        required: ["action"]);

    protected override bool IsConcurrencySafeTyped(Args args) => args.Action == "list";

    protected override ToolCallView? PresentCallTyped(Args args)
    {
        switch (args.Action)
        {
            case "create":
            {
                var text = (args.Text ?? "").Trim();
                if (text.Length > 80) text = text[..80] + "…";
                return new()
                {
                    Card = "generic",
                    Kind = "other",
                    Title = text.Length > 0 ? text : "Set a reminder",
                };
            }
            case "list":
                return new() { Card = "generic", Kind = "read", Title = "View pending reminders" };
            case "delete":
                return new() { Card = "generic", Kind = "delete", Title = "Remove a reminder" };
            default:
                return new() { Card = "generic", Kind = "other", Title = "Update reminders" };
        }
    }

    protected override Task<ScheduleToolOutput> ExecuteTyped(Args args, ToolRunContext exec)
    {
        var sessionId = exec.Agent?.Session.Id ?? throw new ToolException("NO_AGENT", "schedule tool requires an owning agent");
        switch (args.Action)
        {
            case "create":
                if (string.IsNullOrWhiteSpace(args.Text))
                    throw new ToolException(ToolErrorCodes.InvalidArgs, "text is required for action 'create'");
                return Task.FromResult(new ScheduleToolOutput("create",
                    Record: service.Create(sessionId, args.Text, args.AfterSeconds, args.At, args.EverySeconds)));
            case "list":
                return Task.FromResult(new ScheduleToolOutput("list", Records: service.List(sessionId)));
            case "delete":
                if (string.IsNullOrWhiteSpace(args.Id))
                    throw new ToolException(ToolErrorCodes.InvalidArgs, "id is required for action 'delete'");
                service.Delete(sessionId, args.Id);
                return Task.FromResult(new ScheduleToolOutput("delete", DeletedId: args.Id));
            default:
                throw new ToolException(ToolErrorCodes.InvalidArgs, $"unknown schedule action '{args.Action}'");
        }
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(Args args, ScheduleToolOutput output) => output.Action switch
    {
        "create" when output.Record is { } v =>
            [new TextBlock($"scheduled {v.Id} ({v.Kind}) due at {DateTimeOffset.FromUnixTimeMilliseconds(v.DueMs):u}: {v.Text}")],
        "list" =>
            [new TextBlock(output.Records is null || output.Records.Count == 0
                ? "(no schedules)"
                : string.Join("\n", output.Records.Select(r => $"{r.Id} {r.Kind} due {DateTimeOffset.FromUnixTimeMilliseconds(r.DueMs):u}{(r.Done ? " done" : "")}: {r.Text}")))],
        "delete" => [new TextBlock($"deleted {output.DeletedId}")],
        _ => [new TextBlock("(no output)")],
    };
}
