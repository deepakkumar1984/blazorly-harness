using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blazorly.Harness.Core.Jobs;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

public sealed record JobArgs(
    string Action,
    [property: JsonPropertyName("job_id")] string? JobId = null,
    [property: JsonPropertyName("tail_chars")] int? TailChars = null);

public sealed record JobSummary(string Id, string Kind, string Description, string Status, int? ExitCode, DateTimeOffset StartedAt);

public sealed record JobToolOutput(
    string Action,
    IReadOnlyList<JobSummary>? Jobs = null,
    string? JobId = null,
    string? Status = null,
    string? Output = null,
    bool? Killed = null);

/// <summary>job: list background jobs, read captured output, or terminate a job.</summary>
public sealed class JobTool(JobsRuntime jobs) : ToolDefinition<JobArgs, JobToolOutput>
{
    private const int DefaultTailChars = 8000;

    public override string Name => "job";

    public override string Description =>
        "Manage background jobs started in this session (e.g. bash with run_in_background: true): "
        + "'list' shows all jobs, 'output' reads tail_chars (default 8000) of captured output for job_id, "
        + "'kill' terminates job_id's process tree.";

    public override int? TimeoutMs => 10_000;

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String("Operation: 'list', 'output', or 'kill'.", values:
            [
                JsonSerializer.SerializeToElement("list"),
                JsonSerializer.SerializeToElement("output"),
                JsonSerializer.SerializeToElement("kill"),
            ]),
            ["job_id"] = JsonSchema.String("Job id (e.g. job_1). Required for 'output' and 'kill'."),
            ["tail_chars"] = JsonSchema.Integer("Max trailing characters to return for 'output'. Defaults to 8000."),
        },
        required: ["action"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String(),
            ["jobs"] = JsonSchema.Array(new JsonSchema.Schema
            {
                Type = "object",
                Properties = new Dictionary<string, JsonSchema.Schema>
                {
                    ["id"] = JsonSchema.String(),
                    ["kind"] = JsonSchema.String(),
                    ["description"] = JsonSchema.String(),
                    ["status"] = JsonSchema.String(),
                    ["exitCode"] = JsonSchema.Integer(),
                    ["startedAt"] = JsonSchema.String(),
                },
                Required = ["id", "kind", "description", "status", "startedAt"],
                AdditionalProperties = false,
            }),
            ["jobId"] = JsonSchema.String(),
            ["status"] = JsonSchema.String(),
            ["output"] = JsonSchema.String(),
            ["killed"] = JsonSchema.Boolean(),
        },
        required: ["action"]);

    protected override bool IsConcurrencySafeTyped(JobArgs args) => args.Action is "list" or "output";

    protected override Task<JobToolOutput> ExecuteTyped(JobArgs args, ToolRunContext exec)
    {
        switch (args.Action)
        {
            case "list":
                var listed = jobs.List()
                    .Select(j => new JobSummary(j.Id, j.Kind, j.Description, j.Status, j.ExitCode, j.StartedAt))
                    .ToList();
                return Task.FromResult(new JobToolOutput("list", Jobs: listed));

            case "output":
            {
                var jobId = RequireJobId(args.JobId);
                var info = jobs.Get(jobId) ?? throw new ToolException("UNKNOWN_JOB", $"job '{jobId}' is not known");
                var output = jobs.ReadOutput(jobId, args.TailChars is > 0 ? args.TailChars.Value : DefaultTailChars) ?? "";
                return Task.FromResult(new JobToolOutput("output", JobId: info.Id, Status: info.Status, Output: output));
            }

            case "kill":
            {
                var jobId = RequireJobId(args.JobId);
                return Task.FromResult(new JobToolOutput("kill", JobId: jobId, Killed: jobs.KillJob(jobId)));
            }

            default:
                throw new ToolException(ToolErrorCodes.InvalidArgs, $"unknown job action '{args.Action}'");
        }
    }

    private static string RequireJobId(string? jobId)
        => string.IsNullOrWhiteSpace(jobId)
            ? throw new ToolException(ToolErrorCodes.InvalidArgs, "job_id is required for this action")
            : jobId.Trim();

    protected override IReadOnlyList<ContentBlock> RenderTyped(JobArgs args, JobToolOutput output)
    {
        switch (output.Action)
        {
            case "list":
            {
                if (output.Jobs is null || output.Jobs.Count == 0) return [new TextBlock("No background jobs.")];
                var builder = new StringBuilder();
                foreach (var job in output.Jobs)
                {
                    builder.Append(job.Id).Append(" [").Append(job.Status).Append("] ").Append(job.Kind)
                        .Append(" — ").AppendLine(job.Description);
                }
                return [new TextBlock(builder.ToString().TrimEnd())];
            }
            case "output":
            {
                var text = (output.Output ?? "").TrimEnd();
                return [new TextBlock(text.Length > 0 ? text : $"(job {output.JobId} has no output yet)")];
            }
            case "kill":
                return [new TextBlock(output.Killed == true ? $"Job {output.JobId} killed." : $"No job '{output.JobId}' to kill.")];
            default:
                return [new TextBlock("(no output)")];
        }
    }

    protected override ToolCallView? PresentCallTyped(JobArgs args) => args.Action switch
    {
        "list" => new() { Card = "generic", Kind = "other", Title = "List background jobs" },
        "output" => new() { Card = "terminal", Kind = "read", Title = args.JobId ?? "job", Description = "read job output" },
        "kill" => new() { Card = "terminal", Kind = "delete", Title = args.JobId ?? "job", Description = "kill background job" },
        _ => new() { Card = "generic", Kind = "other", Title = $"job {args.Action}" },
    };
}

/// <summary>
/// Mounts the consolidated job tool over ctx.jobs. The orchestrator normally mounts the runtime;
/// this plugin mounts it itself when absent.
/// </summary>
public sealed class JobsPlugin : HarnessPlugin
{
    public override string Name => "jobs";
    public override string[] Inject { get; } = [ToolRuntime.ServiceKey];

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        var jobs = ctx.TryGet<JobsRuntime>(JobsRuntime.ServiceKey) ?? JobsRuntime.Mount(ctx);
        var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceKey);
        ctx.Effect(tools.Register(new JobTool(jobs)).Dispose);
        return Task.CompletedTask;
    }
}
