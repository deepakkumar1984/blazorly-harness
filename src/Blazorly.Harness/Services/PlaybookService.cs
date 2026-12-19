using System.Diagnostics;
using System.Text;
using Blazorly.Harness.Core.Playbooks;
using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Core.Sessions;

namespace Blazorly.Harness.Services;

/// <summary>
/// Earns workspace playbooks from fresh receipt evidence. A proposed verification command is
/// only adopted after it runs successfully against the current tree; adopted playbooks are
/// injected into future prompt context and can be revoked at any time.
/// </summary>
public sealed class PlaybookService(HarnessBootstrapper harness, ILogger<PlaybookService> logger)
{
    private static readonly TimeSpan GateTimeout = TimeSpan.FromMinutes(3);

    public IReadOnlyList<PlaybookRecord> List(Session session)
    {
        Sync(session);
        return harness.Playbooks.List(session.Header.Cwd ?? "");
    }

    /// <summary>Fold new check evidence into proposals. Does not modify adopted status.</summary>
    public int Sync(Session session)
    {
        var root = session.Header.Cwd;
        if (string.IsNullOrWhiteSpace(root)) return 0;
        var groups = ReceiptLedger.Evidence(session)
            .Where(x => x.Payload.Kind == "check" && !string.IsNullOrWhiteSpace(x.Payload.Command))
            .GroupBy(x => (x.Payload.Command ?? "").Trim(), StringComparer.Ordinal);
        var changed = 0;
        foreach (var group in groups)
        {
            var items = group.OrderBy(x => x.Event.Seq).ToList();
            if (!items.Any(x => x.Payload.Passed)) continue;
            var command = group.Key;
            var label = command.Length > 86 ? command[..86] + "…" : command;
            var refs = items.Select(x => new PlaybookEvidenceRef(
                session.Id, x.Event.Seq, x.Payload.Title, x.Payload.Command, x.Payload.Passed,
                x.Payload.CapturedAt, x.Payload.Turn)).ToList();
            var passed = items.Count(x => x.Payload.Passed);
            var turns = items.Select(x => x.Payload.Turn).Distinct().Count();
            var rule = $"Run this workspace check before claiming completion. It passed {passed} time{(passed == 1 ? "" : "s")} across {turns} turn{(turns == 1 ? "" : "s")} captured by Change Receipts.";
            harness.Playbooks.Upsert(root, $"Verify with {label}", rule, command, refs);
            changed++;
        }
        return changed;
    }

    public async Task<PlaybookGate> SetGateAsync(Session session, string id, CancellationToken ct = default)
    {
        var playbook = Require(session, id);
        var gate = await RunGateAsync(session, playbook, ct).ConfigureAwait(false);
        harness.Playbooks.SetGate(session.Header.Cwd ?? "", id, gate);
        return gate;
    }

    public async Task<(PlaybookRecord Record, PlaybookGate Gate)> AdoptAsync(Session session, string id, CancellationToken ct = default)
    {
        var playbook = Require(session, id);
        var root = session.Header.Cwd ?? "";
        var currentTree = WorkspaceFingerprint.Compute(root);
        var gate = playbook.Gate is { Passed: true } existing && existing.TreeHash == currentTree
            ? existing
            : await RunGateAsync(session, playbook, ct).ConfigureAwait(false);
        harness.Playbooks.SetGate(root, id, gate);
        if (!gate.Passed)
            throw new PlaybookGateFailedException("The verification command failed in the adoption gate. The playbook stays proposed.", gate);
        var adopted = harness.Playbooks.SetStatus(root, id, PlaybookStatus.Adopted)!;
        return (adopted, gate);
    }

    public PlaybookRecord? Reject(Session session, string id)
        => harness.Playbooks.SetStatus(session.Header.Cwd ?? "", id, PlaybookStatus.Rejected);

    private PlaybookRecord Require(Session session, string id)
        => harness.Playbooks.Get(session.Header.Cwd ?? "", id)
           ?? throw new KeyNotFoundException("playbook not found for this workspace");

    private async Task<PlaybookGate> RunGateAsync(Session session, PlaybookRecord playbook, CancellationToken ct)
    {
        var root = session.Header.Cwd;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return new PlaybookGate(false, null, "Workspace folder is missing.", 0, Now(), WorkspaceFingerprint.Compute(root));
        if (string.IsNullOrWhiteSpace(playbook.Command))
            return new PlaybookGate(false, null, "This playbook has no runnable command.", 0, Now(), WorkspaceFingerprint.Compute(root));

        var started = Stopwatch.StartNew();
        var psi = new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/bash")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (OperatingSystem.IsWindows())
        {
            psi.ArgumentList.Add("/d"); psi.ArgumentList.Add("/s"); psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(playbook.Command);
        }
        else
        {
            psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(playbook.Command);
        }
        try
        {
            using var process = new Process { StartInfo = psi };
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(GateTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                return new PlaybookGate(false, -1, $"Gate timed out after {(int)GateTimeout.TotalMinutes} minute(s).",
                    started.ElapsedMilliseconds, Now(), WorkspaceFingerprint.Compute(root));
            }
            var output = (await stdout + await stderr).Trim();
            if (output.Length > 12_000) output = output[..12_000] + "\n…";
            return new PlaybookGate(process.ExitCode == 0, process.ExitCode, output,
                started.ElapsedMilliseconds, Now(), WorkspaceFingerprint.Compute(root));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Playbook gate failed for {Playbook}", playbook.Id);
            return new PlaybookGate(false, null, "Could not run the gate: " + ex.Message,
                started.ElapsedMilliseconds, Now(), WorkspaceFingerprint.Compute(root));
        }
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

public sealed class PlaybookGateFailedException(string message, PlaybookGate gate) : InvalidOperationException(message)
{
    public PlaybookGate Gate { get; } = gate;
}
