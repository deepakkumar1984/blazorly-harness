using System.Diagnostics;
using System.Text.Json;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Services;
using Blazorly.Harness.Tools;
using Microsoft.Extensions.Logging.Abstractions;

namespace Blazorly.Harness.Tests;

public sealed class ReceiptTests : IDisposable
{
    private readonly List<string> _dirs = [];

    [Fact]
    public void CallView_DescribesReceiptActionsInPlainLanguage()
    {
        var receipt = new ReceiptTool();
        var contract = receipt.PresentCall(JsonSerializer.SerializeToElement(new
        {
            action = "contract",
            criteria = new[] { "Tests pass", "Build passes" },
        }));
        var listed = receipt.PresentCall(JsonSerializer.SerializeToElement(new { action = "list" }));
        var attested = receipt.PresentCall(JsonSerializer.SerializeToElement(new
        {
            action = "attest",
            criterionId = "c1",
            status = "proven",
        }));

        Assert.Equal("Set 2 acceptance criteria", contract?.Title);
        Assert.Equal("Review acceptance criteria and evidence", listed?.Title);
        Assert.Equal("Mark c1 proven", attested?.Title);
    }

    [Fact]
    public void DefaultContract_UsesPromptChecklist_WhenPresent()
    {
        var contract = ReceiptContractFactory.FromPrompt(
            "Please implement the change:\n- the endpoint returns 201\n- invalid input returns 400\n- existing tests pass");
        Assert.Equal(3, contract.Criteria.Count);
        Assert.Equal("c1", contract.Criteria[0].Id);
        Assert.Contains("returns 201", contract.Criteria[0].Text);
        Assert.DoesNotContain("Please implement", string.Join(" ", contract.Criteria.Select(c => c.Text)));
        Assert.Equal("prompt", contract.Source);
    }

    [Fact]
    public async Task BashResult_IsCapturedAsEvidence_AndAttestationMustBelongToTheCurrentTree()
    {
        var dir = NewDir();
        var calls = 0;
        await using var harness = TestHarness.Create(_ =>
        {
            calls++;
            return calls == 1
                ? Scripted.ToolCall("bash", new { command = "echo check", description = "Run check" })
                : Scripted.Text("done");
        });
        var agent = harness.CreateAgent(cwd: dir, options: new AgentOptions("scripted", "test"));
        ReceiptLedger.AppendContract(agent.Session, ["The check command succeeds"], [], [], "user");
        agent.Followup(Message.CreateUserText("make the check pass"));
        await agent.WhenIdleAsync();

        var evidenceEvent = Assert.Single(agent.Session.Events, e => e.Type == ReceiptEventTypes.Evidence);
        var evidence = ReceiptJson.Evidence(evidenceEvent);
        Assert.Equal("check", evidence.Kind);
        Assert.Equal(0, evidence.ExitCode);
        Assert.True(evidence.Passed);
        Assert.True(evidence.SourceSeq < evidenceEvent.Seq);
        Assert.Equal(SessionEventTypes.ToolResult, agent.Session.Events[evidence.SourceSeq].Type);
        Assert.Equal(WorkspaceFingerprint.Compute(dir), evidence.TreeHash);

        ReceiptLedger.AppendAttestation(
            agent.Session, "c1", "proven", [evidenceEvent.Seq], "echo check passed",
            WorkspaceFingerprint.Compute(dir), 1);
        var proven = ReceiptProjector.Build(agent.Session, dir);
        Assert.Equal("proven", proven.Status);
        Assert.Equal("proven", Assert.Single(proven.Criteria).Status);

        File.WriteAllText(Path.Combine(dir, "later-edit.txt"), "the tree changed");
        var stale = ReceiptProjector.Build(agent.Session, dir);
        Assert.Equal("unverified", stale.Status);
        Assert.Contains("changed", Assert.Single(stale.Criteria).Invalidation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FailedEvidence_CannotBackAProvenClaim()
    {
        var dir = NewDir();
        await using var harness = TestHarness.Create();
        var session = harness.Sessions.Create(meta: new SessionMeta(Cwd: dir));
        ReceiptLedger.AppendContract(session, ["The test passes"], [], [], "user");
        var tree = WorkspaceFingerprint.Compute(dir);
        var failed = session.Append(ReceiptEventTypes.Evidence, new ReceiptEvidencePayload(
            "ev_test", "check", "dotnet test", "dotnet test", 1, false, "exit 1 · failed", "failed", 99,
            1, 1, 1, tree, []), new Session.AppendOptions(Ignorable: true));
        ReceiptLedger.AppendAttestation(session, "c1", "proven", [failed.Seq], "trust me", tree, 1);
        var receipt = ReceiptProjector.Build(session, dir);
        Assert.Equal("unverified", Assert.Single(receipt.Criteria).Status);
        Assert.Contains("failed result", receipt.Criteria[0].Invalidation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("downgraded", receipt.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExitCodeText_IsRecoveredFromHistoricBashRendering()
    {
        Assert.Equal(3, ReceiptRecorder.ParseExitCode("boom\nmore\n[exit code: 3]"));
        Assert.Null(ReceiptRecorder.ParseExitCode("all good"));
    }

    [Fact]
    public async Task CleanVerification_RunsCapturedCheck_InDetachedWorktree_AndRecordsResult()
    {
        var dir = NewDir();
        Git(dir, "init");
        Git(dir, "config", "user.email", "receipt-test@example.invalid");
        Git(dir, "config", "user.name", "Receipt Test");
        File.WriteAllText(Path.Combine(dir, "check.sh"), "echo clean-check-ok\n");
        Git(dir, "add", "check.sh");
        Git(dir, "commit", "-m", "seed");

        await using var harness = TestHarness.Create();
        var session = harness.Sessions.Create(meta: new SessionMeta(Cwd: dir));
        ReceiptLedger.AppendContract(session, ["Clean verification passes"], [], [], "user");
        var tree = WorkspaceFingerprint.Compute(dir);
        session.Append(ReceiptEventTypes.Evidence, new ReceiptEvidencePayload(
            "ev_check", "check", "run check.sh", "sh check.sh", 0, true, "exit 0 · passed", "clean-check-ok",
            99, 1, 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), tree, []), new Session.AppendOptions(Ignorable: true));

        File.WriteAllText(Path.Combine(dir, "uncommitted.txt"), "still part of the submitted change\n");
        var verifier = new ReceiptVerifier(NullLogger<ReceiptVerifier>.Instance);
        var result = await verifier.VerifyAsync(session);
        Assert.True(result.Passed, result.Error + " " + string.Join(" | ", result.Results.Select(r => r.Output)));
        Assert.Contains("clean-check-ok", Assert.Single(result.Results).Output);
        Assert.False(string.IsNullOrWhiteSpace(result.Commit));
        Assert.NotNull(ReceiptProjector.Build(session, dir).CleanVerification);
        Assert.True(Directory.Exists(dir));

        // The main worktree still has its uncommitted file; verification never touches it.
        Assert.True(File.Exists(Path.Combine(dir, "uncommitted.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "check.sh") + ".orig"));
    }

    [Fact]
    public async Task CleanVerification_WithoutCapturedChecks_ReportsAnHonestFailure()
    {
        var dir = NewDir();
        await using var harness = TestHarness.Create();
        var session = harness.Sessions.Create(meta: new SessionMeta(Cwd: dir));
        var result = await new ReceiptVerifier(NullLogger<ReceiptVerifier>.Instance).VerifyAsync(session);
        Assert.False(result.Passed);
        Assert.Contains("No verification command", result.Error);
        Assert.Single(session.Events, e => e.Type == ReceiptEventTypes.CleanVerify);
    }

    private string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-receipt-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        return dir;
    }

    private static void Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)} failed: {output}");
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }
}
