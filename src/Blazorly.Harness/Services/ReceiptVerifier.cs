using System.Diagnostics;
using System.Text;
using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Services;

/// <summary>
/// Re-runs the checks recorded in a receipt against a clean detached worktree of the repo's
/// HEAD plus the current working-tree diff and untracked files. It never runs inside the live
/// workspace, so generated files cannot make a failed patch appear to pass.
/// </summary>
public sealed class ReceiptVerifier(ILogger<ReceiptVerifier> logger)
{
    private const int MaxCommands = 4;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(3);

    public async Task<ReceiptCleanVerifyPayload> VerifyAsync(Session session, CancellationToken ct = default)
    {
        var startedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var sw = Stopwatch.StartNew();
        var treeHash = WorkspaceFingerprint.Compute(session.Header.Cwd);
        var contract = ReceiptLedger.ResolveContract(session);
        var commands = ReceiptLedger.Evidence(session, contract.Seq)
            .Where(x => x.Payload.Kind == "check" && !string.IsNullOrWhiteSpace(x.Payload.Command))
            .Select(x => x.Payload.Command!.Trim())
            .Distinct(StringComparer.Ordinal)
            .TakeLast(MaxCommands)
            .ToList();
        if (commands.Count == 0)
            return Append(session, Failed(treeHash, startedAt, sw, "No verification command was captured for the current receipt. Run a check (for example `dotnet test`) and try again."));

        var root = session.Header.Cwd;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return Append(session, Failed(treeHash, startedAt, sw, "This session has no existing workspace folder."));

        string? repoRoot = null;
        string? worktree = null;
        var results = new List<ReceiptVerifyResult>();
        try
        {
            repoRoot = (await CaptureAsync("git", ["-C", root, "rev-parse", "--show-toplevel"], root, ct)).Trim();
            if (string.IsNullOrWhiteSpace(repoRoot) || !Directory.Exists(repoRoot))
                return Append(session, Failed(treeHash, startedAt, sw, "Clean verification needs a Git repository with at least one commit."));
            var commit = (await CaptureAsync("git", ["-C", repoRoot, "rev-parse", "--verify", "HEAD"], root, ct)).Trim();
            if (commit.Length == 0)
                return Append(session, Failed(treeHash, startedAt, sw, "This repository has no HEAD commit to verify against."));

            worktree = Path.Combine(Path.GetTempPath(), "blazorly-verify-" + Ids.New());
            var add = await RunAsync("git", ["-C", repoRoot, "worktree", "add", "--detach", worktree, "HEAD"], repoRoot, ct, TimeSpan.FromMinutes(2));
            if (add.ExitCode != 0)
                return Append(session, Failed(treeHash, startedAt, sw, "Could not create a clean worktree: " + Short(add.Output, 800), commit));

            // Apply the complete tracked delta (staged + unstaged), including binary changes.
            var patchPath = Path.Combine(Path.GetTempPath(), "blazorly-verify-" + Ids.New() + ".patch");
            try
            {
                await using (var patch = new FileStream(patchPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var diff = await RunBytesAsync("git", ["-C", repoRoot, "diff", "--binary", "HEAD", "--"], repoRoot, ct);
                    await patch.WriteAsync(diff.Stdout, ct);
                }
                if (new FileInfo(patchPath).Length > 0)
                {
                    var apply = await RunAsync("git", ["-C", worktree, "apply", "--binary", patchPath], worktree, ct, TimeSpan.FromMinutes(1));
                    if (apply.ExitCode != 0)
                        return Append(session, Failed(treeHash, startedAt, sw, "The workspace diff could not be applied to the clean worktree: " + Short(apply.Output, 800), commit));
                }
            }
            finally
            {
                try { File.Delete(patchPath); } catch { /* best effort */ }
            }

            foreach (var relative in await UntrackedAsync(repoRoot, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (relative.Length == 0) continue;
                var source = Path.GetFullPath(Path.Combine(repoRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!source.StartsWith(Path.GetFullPath(repoRoot) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
                if (!File.Exists(source)) continue;
                var target = Path.GetFullPath(Path.Combine(worktree, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(Path.GetFullPath(worktree) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target, overwrite: true);
            }

            foreach (var command in commands)
            {
                ct.ThrowIfCancellationRequested();
                var run = await RunAsync(
                    OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/bash",
                    OperatingSystem.IsWindows() ? ["/d", "/s", "/c", command] : ["-c", command],
                    worktree, ct, CommandTimeout);
                results.Add(new ReceiptVerifyResult(command, run.ExitCode, run.ExitCode == 0, Short(run.Output, 12_000), run.DurationMs));
            }

            var passed = results.Count > 0 && results.All(r => r.Passed);
            return Append(session, new ReceiptCleanVerifyPayload(
                "cv_" + Ids.New(), treeHash, passed, results, startedAt, sw.ElapsedMilliseconds, commit,
                passed ? null : "At least one verification command failed in the clean worktree."));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Clean receipt verification failed for {Session}", session.Id);
            return Append(session, Failed(treeHash, startedAt, sw, "Clean verification could not complete: " + ex.Message));
        }
        finally
        {
            if (repoRoot is not null && worktree is not null)
            {
                try { await RunAsync("git", ["-C", repoRoot, "worktree", "remove", "--force", worktree], repoRoot, CancellationToken.None, TimeSpan.FromSeconds(30)); }
                catch { /* best effort */ }
                try { if (Directory.Exists(worktree)) Directory.Delete(worktree, recursive: true); } catch { /* best effort */ }
            }
        }
    }

    private static ReceiptCleanVerifyPayload Failed(string treeHash, long startedAt, Stopwatch sw, string message, string? commit = null)
        => new("cv_" + Ids.New(), treeHash, false, [], startedAt, sw.ElapsedMilliseconds, commit, message);

    private static ReceiptCleanVerifyPayload Append(Session session, ReceiptCleanVerifyPayload payload)
    {
        session.Append(ReceiptEventTypes.CleanVerify, payload, new Session.AppendOptions(Ignorable: true));
        return payload;
    }

    private async Task<IReadOnlyList<string>> UntrackedAsync(string repoRoot, CancellationToken ct)
    {
        var bytes = await RunBytesAsync("git", ["-C", repoRoot, "ls-files", "--others", "--exclude-standard", "-z"], repoRoot, ct);
        return Encoding.UTF8.GetString(bytes.Stdout).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Replace('\\', '/')).Where(x => !x.Contains("/.git/", StringComparison.Ordinal)).ToList();
    }

    private static string Short(string text, int max)
        => text.Length <= max ? text : text[..max] + "\n…";

    private sealed record CommandResult(int ExitCode, string Output, long DurationMs);

    private static async Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, string cwd, CancellationToken ct, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        var psi = new ProcessStartInfo(file)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = psi };
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            return new CommandResult(-1, "Timed out after " + (int)timeout.TotalSeconds + "s.", sw.ElapsedMilliseconds);
        }
        var output = (await stdout) + (await stderr);
        return new CommandResult(process.ExitCode, output, sw.ElapsedMilliseconds);
    }

    private static async Task<string> CaptureAsync(string file, IReadOnlyList<string> args, string cwd, CancellationToken ct)
    {
        var result = await RunAsync(file, args, cwd, ct, TimeSpan.FromSeconds(30));
        return result.ExitCode == 0 ? result.Output.Trim() : "";
    }

    private static async Task<ProcessBytes> RunBytesAsync(string file, IReadOnlyList<string> args, string cwd, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = psi };
        process.Start();
        using var ms = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(ms, ct);
        var err = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0) throw new InvalidOperationException(err.Trim());
        return new ProcessBytes(ms.ToArray());
    }

    private sealed record ProcessBytes(byte[] Stdout);
}
