using Blazorly.Harness.Core.Checkpoints;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Blazorly.Harness.Tests;

[Collection("BlazorlyHome")]
public sealed class CheckpointTests : BootstrapperTestBase
{
    [Fact]
    public async Task Preview_ReportsAddedModifiedAndUnchanged_WithoutMutatingFiles()
    {
        var dir = NewWorkspace();
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.txt"), "one");
            File.WriteAllText(Path.Combine(dir, "keep.txt"), "same");
            await using var boot = new HarnessBootstrapper();
            await boot.StartAsync(default);
            var session = boot.Sessions.Create(meta: new SessionMeta(Cwd: dir));
            var checkpoints = new CheckpointService(boot, NullLogger<CheckpointService>.Instance);

            var first = await checkpoints.SnapshotAsync(session, "manual", "baseline");
            Assert.NotNull(first);
            Assert.Equal("baseline", first!.Label);
            Assert.Equal(2, first.Files.Count);

            File.WriteAllText(Path.Combine(dir, "a.txt"), "two two two");
            File.WriteAllText(Path.Combine(dir, "b.txt"), "new file");
            Directory.CreateDirectory(Path.Combine(dir, "nested"));
            File.WriteAllText(Path.Combine(dir, "nested", "c.txt"), "nested new");

            var preview = checkpoints.Preview(session, first.Id)!;
            Assert.Contains(preview.Modified, x => x.Path == "a.txt");
            Assert.Contains(preview.Added, x => x.Path == "b.txt");
            Assert.Contains(preview.Added, x => x.Path == "nested/c.txt");
            Assert.DoesNotContain(preview.Removed, x => x.Path == "keep.txt");
            Assert.Equal(1, preview.Unchanged);
            Assert.Equal("two two two", File.ReadAllText(Path.Combine(dir, "a.txt")));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task Restore_RevertsModificationsAndDeletesFilesAddedLater()
    {
        var dir = NewWorkspace();
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.txt"), "one");
            File.WriteAllText(Path.Combine(dir, "keep.txt"), "same");
            await using var boot = new HarnessBootstrapper();
            await boot.StartAsync(default);
            var session = boot.Sessions.Create(meta: new SessionMeta(Cwd: dir));
            var checkpoints = new CheckpointService(boot, NullLogger<CheckpointService>.Instance);
            var first = (await checkpoints.SnapshotAsync(session, "manual", "baseline"))!;

            File.WriteAllText(Path.Combine(dir, "a.txt"), "two two two");
            File.WriteAllText(Path.Combine(dir, "b.txt"), "new file");
            var preview = checkpoints.Preview(session, first.Id)!;
            Assert.Contains(preview.Modified, x => x.Path == "a.txt");
            Assert.Contains(preview.Added, x => x.Path == "b.txt");
            Assert.DoesNotContain(preview.Removed, x => x.Path == "keep.txt");

            var restored = await checkpoints.RestoreAsync(session, first.Id);
            Assert.Equal("one", File.ReadAllText(Path.Combine(dir, "a.txt")));
            Assert.True(File.Exists(Path.Combine(dir, "keep.txt")));
            Assert.False(File.Exists(Path.Combine(dir, "b.txt")));
            Assert.Contains(session.Events, e => e.Type == CheckpointEventTypes.Restored);

            var listed = checkpoints.List(session);
            Assert.Contains(listed, x => x.Id == restored.Safety.Id && x.Kind == "pre-restore");
            // The safety checkpoint holds the state that was about to be overwritten.
            CheckpointManifest safety = restored.Safety;
            var safetyBlob = safety.Files.First(f => f.Path == "a.txt").Blob;
            Assert.NotEqual(first.Files.First(f => f.Path == "a.txt").Blob, safetyBlob);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task IdenticalConsecutiveSnapshots_ReuseTheNewestCheckpoint()
    {
        var dir = NewWorkspace();
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.txt"), "unchanged");
            await using var boot = new HarnessBootstrapper();
            await boot.StartAsync(default);
            var session = boot.Sessions.Create(meta: new SessionMeta(Cwd: dir));
            var checkpoints = new CheckpointService(boot, NullLogger<CheckpointService>.Instance);
            var first = await checkpoints.SnapshotAsync(session, "before-turn", "Before turn 1");
            var second = await checkpoints.SnapshotAsync(session, "after-turn", "After turn 1");
            Assert.Equal(first!.Id, second!.Id);
            Assert.Single(checkpoints.List(session));
            Assert.Single(session.Events, e => e.Type == CheckpointEventTypes.Created);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    private static string NewWorkspace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-checkpoint-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
