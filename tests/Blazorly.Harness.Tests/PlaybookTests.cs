using Blazorly.Harness.Core.Playbooks;
using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Blazorly.Harness.Tests;

[Collection("BlazorlyHome")]
public sealed class PlaybookTests : BootstrapperTestBase
{
    [Fact]
    public async Task PassedCheckEvidence_BecomesAProposal_AndAdoptionNeedsAFreshPassingGate()
    {
        var dir = NewWorkspace();
        try
        {
            File.WriteAllText(Path.Combine(dir, "check.sh"), "echo gate-ok\n");
            await using var boot = new HarnessBootstrapper();
            await boot.StartAsync(default);
            var session = boot.Sessions.Create(meta: new SessionMeta(Cwd: dir));
            AppendCheck(session, dir, "sh check.sh", true);
            var service = new PlaybookService(boot, NullLogger<PlaybookService>.Instance);

            var proposed = Assert.Single(service.List(session));
            Assert.Equal(PlaybookStatus.Proposed, proposed.Status);
            Assert.Contains("Verify with sh check.sh", proposed.Title);
            Assert.Equal(1, proposed.UseCount);

            var (adopted, gate) = await service.AdoptAsync(session, proposed.Id);
            Assert.True(gate.Passed);
            Assert.Equal(PlaybookStatus.Adopted, adopted.Status);
            Assert.Contains("gate-ok", gate.Output);
            Assert.Single(boot.Playbooks.Adopted(dir));
            // The on-disk JSON round-trips through a fresh store (the boot rehydrates at startup).
            Assert.Single(new PlaybookStore(Home).Adopted(dir));

            var rejected = service.Reject(session, proposed.Id)!;
            Assert.Equal(PlaybookStatus.Rejected, rejected.Status);
            Assert.Empty(boot.Playbooks.Adopted(dir));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task FailedGate_DoesNotAdopt_AndKeepsPlaybookProposed()
    {
        var dir = NewWorkspace();
        try
        {
            File.WriteAllText(Path.Combine(dir, "fail.sh"), "echo broken\nexit 7\n");
            await using var boot = new HarnessBootstrapper();
            await boot.StartAsync(default);
            var session = boot.Sessions.Create(meta: new SessionMeta(Cwd: dir));
            AppendCheck(session, dir, "sh fail.sh", true);
            var service = new PlaybookService(boot, NullLogger<PlaybookService>.Instance);
            var proposed = Assert.Single(service.List(session));
            var ex = await Assert.ThrowsAsync<PlaybookGateFailedException>(() => service.AdoptAsync(session, proposed.Id));
            Assert.False(ex.Gate.Passed);
            Assert.Equal(7, ex.Gate.ExitCode);
            Assert.Equal(PlaybookStatus.Proposed, boot.Playbooks.Get(dir, proposed.Id)!.Status);
            Assert.Empty(boot.Playbooks.Adopted(dir));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task AdoptedPlaybook_IsScopedToItsWorkspace()
    {
        var dir = NewWorkspace();
        var other = NewWorkspace();
        try
        {
            File.WriteAllText(Path.Combine(dir, "check.sh"), "echo ok\n");
            File.WriteAllText(Path.Combine(other, "check.sh"), "echo ok\n");
            await using var boot = new HarnessBootstrapper();
            await boot.StartAsync(default);
            var session = boot.Sessions.Create(meta: new SessionMeta(Cwd: dir));
            AppendCheck(session, dir, "sh check.sh", true);
            var service = new PlaybookService(boot, NullLogger<PlaybookService>.Instance);
            var proposed = service.List(session).Single();
            await service.AdoptAsync(session, proposed.Id);
            Assert.Single(boot.Playbooks.Adopted(dir));
            Assert.Empty(boot.Playbooks.Adopted(other));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
            try { Directory.Delete(other, recursive: true); } catch { /* best effort */ }
        }
    }

    private static void AppendCheck(Session session, string dir, string command, bool passed)
    {
        ReceiptLedger.AppendContract(session, ["The check passes"], [], [], "user");
        session.Append(ReceiptEventTypes.Evidence, new ReceiptEvidencePayload(
            "ev_" + Guid.NewGuid().ToString("N")[..8], "check", command, command, passed ? 0 : 1, passed,
            passed ? "exit 0 · passed" : "exit 1 · failed", "output", session.Seq - 1, 1, 1,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), WorkspaceFingerprint.Compute(dir), []),
            new Session.AppendOptions(Ignorable: true));
    }

    private static string NewWorkspace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-playbook-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
