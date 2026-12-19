using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blazorly.Harness.Core;
using Blazorly.Harness.Core.Jobs;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

/// <summary>
/// The bash tool: one fresh `bash -c` per call, confined by Landlock under the session sandbox
/// preset (workspace-write/read-only; full-access runs unconstrained, fail-closed when
/// the confinement helper is unavailable). Optional workdir + timeout; run_in_background
/// registers a job collected via job_* tools.
/// </summary>
public sealed class BashTool : ToolDefinition<BashTool.Args, BashTool.BashOutput>
{
    public sealed record Args(
        string Command,
        string? Description = null,
        int? TimeoutMs = null,
        string? Workdir = null,
        [property: JsonPropertyName("run_in_background")] bool? RunInBackground = false)
    {
        /// <summary>The UI label: the model's description, or the command itself when it gave none.</summary>
        public string Label => !string.IsNullOrWhiteSpace(Description)
            ? Description.Trim()
            : Truncate(Command.Split('\n', 2)[0].Trim(), 80);

        private static string Truncate(string text, int max) => text.Length > max ? text[..max] + "…" : text;
    }

    public sealed record BashOutput(
        string Kind, // "foreground" | "background"
        int? ExitCode,
        string? Signal,
        bool TimedOut,
        bool Aborted,
        string Stdout,
        string Stderr,
        int TruncatedAt,
        string? JobId);

    public override string Name => "bash";

    public override string Description =>
        "Execute a bash command (bash -c) and return stdout/stderr. Each call is a fresh shell — pass workdir instead of cd. "
        + "Non-zero exits report [exit code: N]; long output truncates to its tail. "
        + "Never background with shell operators (&, nohup, disown): for servers/watchers set run_in_background: true "
        + "and manage the returned job id with the job tool (output/kill).";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["command"] = JsonSchema.String("The bash command to execute."),
            ["description"] = JsonSchema.String("Concise active-voice summary (5-10 words, shown in UI)."),
            ["timeoutMs"] = JsonSchema.Number("Timeout in milliseconds; kills the command on expiry."),
            ["workdir"] = JsonSchema.String("Working directory (defaults to session workspace)."),
            ["run_in_background"] = JsonSchema.Boolean("Start in background and return a job id immediately (manage via job tool; no timeout)."),
        },
        required: ["command"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["kind"] = JsonSchema.String(values: [JsonSerializer.SerializeToElement("foreground"), JsonSerializer.SerializeToElement("background")]),
            ["exitCode"] = JsonSchema.Integer(),
            ["signal"] = JsonSchema.String(),
            ["timedOut"] = JsonSchema.Boolean(),
            ["aborted"] = JsonSchema.Boolean(),
            ["stdout"] = JsonSchema.String(),
            ["stderr"] = JsonSchema.String(),
            ["truncatedAt"] = JsonSchema.Integer(),
            ["jobId"] = JsonSchema.String(),
        },
        required: ["kind", "timedOut", "aborted", "stdout", "stderr", "truncatedAt"]);

    private const int MaxOutputChars = 30_000;

    protected override async Task<BashOutput> ExecuteTyped(Args args, ToolRunContext exec)
    {
        var startInfo = BuildStartInfo(args, exec, foreground: true, forceUnconfined: false);
        if (startInfo is null)
        {
            var approval = exec.Agent?.Ctx.TryGet<ApprovalService>("approval");
            if (approval is null)
                throw new ToolException("SANDBOX_UNAVAILABLE",
                    SandboxPolicy.ConfinementUnavailable("bash", SandboxPolicy.WorkspaceWrite));

            var outcome = await approval.RequestAsync(
                new ApprovalRequest(exec.Agent!, "bash", exec.CallId ?? "",
                    $"bash needs to run without sandbox confinement (Linux Landlock is not available on this host). Allow this command to run unconfined?"),
                exec.Signal).ConfigureAwait(false);

            if (outcome is not ApprovalOutcome.AllowedOnce)
                throw new ToolException("SANDBOX_DENIED",
                    $"[sandbox: bash cannot run under '{SandboxPolicy.WorkspaceWrite}' — Linux Landlock is not available. "
                    + "The user declined to run the command unconfined. Ask the user to switch to full access "
                    + "(/permission full-access) if they want bash to run without prompting.]");

            startInfo = BuildStartInfo(args, exec, foreground: true, forceUnconfined: true)
                ?? throw new ToolException("SANDBOX_UNAVAILABLE",
                    SandboxPolicy.ConfinementUnavailable("bash", SandboxPolicy.WorkspaceWrite));
        }
        if (args.RunInBackground == true)
        {
            var jobs = BackgroundJobs(exec);
            if (jobs is null)
            {
                throw new ToolException("NO_JOBS", "no jobs runtime is mounted for background execution");
            }
            // Reuse the sandbox-resolved startInfo above so background jobs run under the same
            // confinement (and approval outcome) as a foreground call — never silently unconfined.
            var jobId = jobs.StartProcess("bash", args.Label, startInfo, owner: exec.Agent);
            return new BashOutput("background", null, null, false, false, "", "", -1, jobId);
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        var cwd = startInfo.WorkingDirectory;
        var timeout = args.TimeoutMs is > 0 ? TimeSpan.FromMilliseconds(args.TimeoutMs.Value) : TimeSpan.FromMinutes(10);

        var stdoutTask = process.StandardOutput.ReadToEndAsync(exec.Signal);
        var stderrTask = process.StandardError.ReadToEndAsync(exec.Signal);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(exec.Signal);
        timeoutCts.CancelAfter(timeout);
        int? exitCode = null;
        string? signal = null;
        var timedOut = false;
        var aborted = false;
        try
        {
            process.EnableRaisingEvents = true;
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            exitCode = process.ExitCode;
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !exec.Signal.IsCancellationRequested)
        {
            timedOut = true;
            KillTree(process);
            signal = "SIGKILL";
        }
        catch (OperationCanceledException)
        {
            aborted = true;
            KillTree(process);
            signal = "SIGKILL";
        }

        // A shell-backgrounded child (command &, nohup, disown) inherits the redirected pipes,
        // so ReadToEndAsync would wait forever even though the shell itself already exited.
        // Bound the drain: normal output closes with the process and returns immediately, while a
        // leaked pipe trips the grace timeout, kills the orphaned tree, and tells the model to use
        // run_in_background instead. Without this, "start a server with &" hangs the call.
        string stdout = "", stderr = "";
        var drainStalled = false;
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(5), exec.Signal).ConfigureAwait(false);
            stdout = await stdoutTask.ConfigureAwait(false);
            stderr = await stderrTask.ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            drainStalled = true;
            KillTree(process);
        }
        catch (OperationCanceledException) when (!exec.Signal.IsCancellationRequested)
        {
            drainStalled = true;
            KillTree(process);
        }
        catch (OperationCanceledException)
        {
            aborted = true;
            KillTree(process);
        }
        if (drainStalled)
        {
            stderr += (stderr.Length > 0 && !stderr.EndsWith('\n') ? "\n" : "")
                + "[bash: output pipes stayed open after the shell exited — a shell-backgrounded child (&, nohup, disown) "
                + "is holding them. The process tree was terminated. Re-run servers/watchers with run_in_background: true "
                + "and manage them with the job tool (output/kill).]";
        }

        var (truncatedOut, truncatedAt) = Truncate(stdout);
        return new BashOutput("foreground", exitCode, signal, timedOut, aborted, truncatedOut, Truncate(stderr).Text, truncatedAt, null);
    }

    /// <summary>
    /// Landlock-wraps argv under the session's resolved sandbox preset; fails closed for confining
    /// modes the host cannot enforce, and runs directly where no sandbox was configured and Landlock
    /// is unavailable (macOS/Windows dev hosts).
    /// </summary>
    internal static ProcessStartInfo? BuildStartInfo(Args args, ToolRunContext exec, bool foreground, bool forceUnconfined)
    {
        var cwd = ResolveWorkdir(args, exec);
        var startInfo = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            CreateNoWindow = true,
            WorkingDirectory = cwd,
        };
        startInfo.Environment["BLAZORLY_SESSION"] = exec.Agent?.Id ?? "";

        var sandbox = exec.Agent?.Ctx.TryGet<SandboxPolicy>("sandboxPolicy");
        var mode = SandboxPolicy.ResolveProcessMode(
            exec.Session.LatestSandboxMode(),
            sandbox?.DefaultMode,
            sandbox?.AllowUnconfinedFallback ?? true);
        var command = args.Command;
        if (forceUnconfined)
        {
            startInfo.FileName = "/bin/bash";
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(command);
        }
        else if (mode is null || mode == SandboxPolicy.WorkspaceWrite)
        {
            var helper = LandlockSandbox.HelperPath();
            if (helper is null) return null;
            startInfo.FileName = helper;
            startInfo.ArgumentList.Add(SandboxPolicy.WorkspaceWrite);
            startInfo.ArgumentList.Add(cwd);
            startInfo.ArgumentList.Add("--");
            startInfo.ArgumentList.Add("/bin/bash");
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(command);
        }
        else if (mode == SandboxPolicy.ReadOnly)
        {
            var helper = LandlockSandbox.HelperPath();
            if (helper is null) return null;
            startInfo.FileName = helper;
            startInfo.ArgumentList.Add(SandboxPolicy.ReadOnly);
            startInfo.ArgumentList.Add(cwd);
            startInfo.ArgumentList.Add("--");
            startInfo.ArgumentList.Add("/bin/bash");
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(command);
        }
        else // full-access
        {
            startInfo.FileName = "/bin/bash";
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(command);
        }
        return startInfo;
    }

    private static JobsRuntime? BackgroundJobs(ToolRunContext exec)
        => (exec.Agent?.Ctx ?? throw new ToolException("NO_AGENT", "background execution requires an owning agent"))
            .TryGet<JobsRuntime>("jobs");

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // best-effort teardown
        }
    }

    private static string ResolveWorkdir(Args args, ToolRunContext exec)
    {
        if (!string.IsNullOrWhiteSpace(args.Workdir))
        {
            return Path.GetFullPath(args.Workdir, exec.Session.Header.Cwd ?? Directory.GetCurrentDirectory());
        }
        return exec.Session.Header.Cwd ?? Directory.GetCurrentDirectory();
    }

    internal static (string Text, int TruncatedAt) Truncate(string text)
    {
        if (text.Length <= MaxOutputChars) return (text, -1);
        return (text[^MaxOutputChars..], text.Length - MaxOutputChars);
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(Args args, BashOutput output)
    {
        if (output.Kind == "background")
        {
            return [new TextBlock($"Started background job {output.JobId}: {args.Label}. Read its output with job (action: \"output\"); stop it with job (action: \"kill\").")];
        }
        var builder = new StringBuilder();
        if (output.Stdout.Length > 0)
        {
            builder.Append(output.Stdout);
            if (!output.Stdout.EndsWith('\n')) builder.Append('\n');
        }
        if (output.Stderr.Length > 0)
        {
            builder.Append(output.Stderr);
            if (!output.Stderr.EndsWith('\n')) builder.Append('\n');
        }
        if (output.TimedOut)
        {
            builder.Append("[timed out]");
        }
        else if (output.Aborted)
        {
            builder.Append("[aborted]");
        }
        else if (output.ExitCode is not 0)
        {
            builder.Append($"[exit code: {output.ExitCode?.ToString() ?? "unknown"}]");
        }
        if (output.TruncatedAt > 0)
        {
            builder.Append($"[output truncated: first {output.TruncatedAt} characters dropped]");
        }
        var text = builder.ToString().TrimEnd();
        return [new TextBlock(text.Length > 0 ? text : "(no output)")];
    }

    protected override ToolCallView? PresentCallTyped(Args args) => new()
    {
        Card = "terminal",
        Kind = "execute",
        Title = args.Command,
        Description = args.Label,
    };

    protected override ToolResultView? PresentResultTyped(Args args, ToolExecutionResult result)
    {
        var text = result.Content.OfType<TextBlock>().FirstOrDefault()?.Text;
        return new ToolResultView { Card = "terminal", Title = args.Label, Text = text };
    }

    protected override JsonElement? PresentationMetaTyped(Args args, BashOutput value)
        => JsonSerializer.SerializeToElement(new
        {
            kind = value.Kind,
            exitCode = value.ExitCode,
            timedOut = value.TimedOut,
            aborted = value.Aborted,
            jobId = value.JobId,
        });
}
