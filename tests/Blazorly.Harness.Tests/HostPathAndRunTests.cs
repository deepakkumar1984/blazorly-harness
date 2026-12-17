using System.Runtime.Versioning;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Tests;

public sealed class HostPathAndRunTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "blazorly-path-" + Guid.NewGuid().ToString("N")[..8]);

    public HostPathAndRunTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void MergePaths_PutsShellAndFallbacksBeforeMinimalGuiPath_AndExpandsTilde()
    {
        if (OperatingSystem.IsWindows()) return;

        var merged = HostPathEnvironment.MergePaths(
            currentPath: "/usr/bin:/bin:/usr/sbin:/sbin",
            shellPath: "/opt/homebrew/bin:/usr/local/bin/:~/.dotnet/tools:/usr/bin:/bin",
            fallbackDirs: ["/usr/local/bin", "/Users/alice/.bun/bin"],
            userHome: "/Users/alice");

        var entries = merged.Split(Path.PathSeparator);
        Assert.Equal(
            ["/opt/homebrew/bin", "/usr/local/bin", "/Users/alice/.dotnet/tools", "/usr/bin", "/bin", "/Users/alice/.bun/bin", "/usr/sbin", "/sbin"],
            entries);
    }

    [Fact]
    public void MergePaths_PreservesCustomCallerPathPrecedence()
    {
        if (OperatingSystem.IsWindows()) return;

        var merged = HostPathEnvironment.MergePaths(
            currentPath: "/custom/nvm/v22/bin:/usr/bin:/bin",
            shellPath: "/opt/homebrew/bin:/usr/local/bin:/usr/bin",
            fallbackDirs: ["/Users/alice/.bun/bin"],
            userHome: "/Users/alice");

        var entries = merged.Split(Path.PathSeparator);
        Assert.Equal("/custom/nvm/v22/bin", entries[0]);
        Assert.Contains("/opt/homebrew/bin", entries);
        Assert.Contains("/usr/local/bin", entries);
        Assert.Contains("/Users/alice/.bun/bin", entries);
        Assert.Equal(entries.Length, entries.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void ExtractMarkedPath_IgnoresShellBannerNoise()
    {
        var noisy = "Welcome to zsh!\n\u001b[32moh-my-zsh loaded\u001b[0m\n"
            + HostPathEnvironment.MarkerStart
            + "/opt/homebrew/bin:/usr/local/bin:/usr/bin"
            + HostPathEnvironment.MarkerEnd
            + "\nlogout\n";

        Assert.Equal("/opt/homebrew/bin:/usr/local/bin:/usr/bin", HostPathEnvironment.ExtractMarkedPath(noisy));
        Assert.Null(HostPathEnvironment.ExtractMarkedPath("no markers here"));
        Assert.Null(HostPathEnvironment.ExtractMarkedPath(HostPathEnvironment.MarkerStart + "   " + HostPathEnvironment.MarkerEnd));
    }

    [Fact]
    public void FindLatestNvmNodeBin_PicksHighestSemanticVersion()
    {
        var fakeHome = Path.Combine(_root, "home");
        foreach (var version in new[] { "v9.11.2", "v18.20.0", "v22.9.0", "v20.19.1" })
            Directory.CreateDirectory(Path.Combine(fakeHome, ".nvm", "versions", "node", version, "bin"));

        var picked = HostPathEnvironment.FindLatestNvmNodeBin(fakeHome);

        Assert.Equal(Path.Combine(fakeHome, ".nvm", "versions", "node", "v22.9.0", "bin"), picked);
    }

    [Fact]
    public void ResolveExecutable_SkipsDirectoriesAndNonExecutables_AndFollowsExecutableSymlinks()
    {
        if (OperatingSystem.IsWindows()) return;

        var dirWithSubdir = Path.Combine(_root, "d1");
        var dirWithNonExec = Path.Combine(_root, "d2");
        var dirWithSymlink = Path.Combine(_root, "d3");
        var targetDir = Path.Combine(_root, "target");
        Directory.CreateDirectory(Path.Combine(dirWithSubdir, "tool"));
        Directory.CreateDirectory(dirWithNonExec);
        Directory.CreateDirectory(dirWithSymlink);
        Directory.CreateDirectory(targetDir);

        var nonExec = Path.Combine(dirWithNonExec, "tool");
        File.WriteAllText(nonExec, "#!/bin/sh\necho no\n");
        SetMode(nonExec, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var realScript = Path.Combine(targetDir, "tool-cli.sh");
        File.WriteAllText(realScript, "#!/bin/sh\necho yes\n");
        SetMode(realScript, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var link = Path.Combine(dirWithSymlink, "tool");
        File.CreateSymbolicLink(link, realScript);

        var searchPath = string.Join(Path.PathSeparator, dirWithSubdir, dirWithNonExec, dirWithSymlink);
        Assert.Equal(link, HostPathEnvironment.ResolveExecutable("tool", searchPath));
    }

    [Fact]
    public async Task RunSupervisor_ResolvesBareExecutableAndShebangInterpreter_WhenProcessPathIsMinimal()
    {
        if (OperatingSystem.IsWindows()) return;

        var binDir = Path.Combine(_root, "custom-bin");
        var workspace = Path.Combine(_root, "project");
        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(workspace);

        // Mirrors how /usr/local/bin/npm starts with `#!/usr/bin/env node`: both the executable
        // and its shebang interpreter live outside the minimal OS PATH (/usr/bin:/bin).
        var runtime = Path.Combine(binDir, "blazorly-test-node");
        File.WriteAllText(runtime, "#!/bin/sh\nshift\nprintf 'shebang-ok:%s\\n' \"$*\"\n");
        SetMode(runtime, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var fakeNpm = Path.Combine(binDir, "blazorly-test-npm");
        File.WriteAllText(fakeNpm, "#!/usr/bin/env blazorly-test-node\nignored\n");
        SetMode(fakeNpm, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var refreshed = false;
        using var supervisor = new RunSupervisor((ensureProbe, refresh) =>
        {
            if (refresh || ensureProbe)
            {
                refreshed = true;
                return $"{binDir}:/usr/bin:/bin";
            }
            return "/usr/bin:/bin";
        });

        var command = new ProjectCommand(
            "dev", "dev", "blazorly-test-npm run dev", "This folder",
            "blazorly-test-npm run dev", workspace, "blazorly-test-npm", ["run", "dev"]);

        var started = supervisor.Start(command);
        Assert.True(refreshed);

        var completed = await WaitUntilAsync(() => supervisor.Get(started.Id) is { Running: false });
        Assert.True(completed);

        var snapshot = supervisor.Get(started.Id)!;
        Assert.Equal(0, snapshot.ExitCode);
        Assert.Contains("shebang-ok:run dev", snapshot.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void RunSupervisor_MissingExecutable_ThrowsActionablePathError()
    {
        if (OperatingSystem.IsWindows()) return;

        using var supervisor = new RunSupervisor((_, _) => "/usr/bin:/bin");
        var command = new ProjectCommand(
            "missing", "missing", "blazorly-nonexistent-cli-xyz run", "This folder",
            "blazorly-nonexistent-cli-xyz run", _root, "blazorly-nonexistent-cli-xyz", ["run"]);

        var ex = Assert.Throws<InvalidOperationException>(() => supervisor.Start(command));
        Assert.Contains("blazorly-nonexistent-cli-xyz", ex.Message, StringComparison.Ordinal);
        Assert.Contains("PATH", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunSupervisor_DiscoveredNpmScript_SucceedsFromMinimalGuiPath()
    {
        if (OperatingSystem.IsWindows()) return;

        var hydrated = HostPathEnvironment.GetEffectivePath(ensureShellProbe: true);
        if (HostPathEnvironment.ResolveExecutable("npm", hydrated) is null)
            return; // skip cleanly on hosts without npm installed

        var workspace = Path.Combine(_root, "demo-game");
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "package.json"), """
            {
              "name": "demo-game",
              "scripts": { "smoke": "echo npm-from-minimal-path-ok" }
            }
            """);

        var command = Assert.Single(ProjectCommandDiscovery.Discover(workspace), c => c.Label == "smoke");
        Assert.Equal("npm", command.Executable);

        // Simulate launching from a macOS GUI app whose initial PATH only has /usr/bin:/bin:/usr/sbin:/sbin,
        // without mutating the test runner's process-wide PATH across parallel test classes.
        using var supervisor = new RunSupervisor((probe, refresh) =>
            HostPathEnvironment.BuildEffectivePath("/usr/bin:/bin:/usr/sbin:/sbin", probe, refresh));
        var (startInfo, missing) = supervisor.BuildStartInfo(command);
        Assert.Null(missing);
        Assert.True(Path.IsPathRooted(startInfo.FileName), $"Expected resolved absolute path for npm, got '{startInfo.FileName}'");

        var started = supervisor.Start(command);
        var completed = await WaitUntilAsync(() => supervisor.Get(started.Id) is { Running: false });
        Assert.True(completed, supervisor.Get(started.Id)?.Output);

        var snapshot = supervisor.Get(started.Id)!;
        Assert.Equal(0, snapshot.ExitCode);
        Assert.Contains("npm-from-minimal-path-ok", snapshot.Output, StringComparison.Ordinal);
    }

    [UnsupportedOSPlatform("windows")]
    private static void SetMode(string path, UnixFileMode mode) => File.SetUnixFileMode(path, mode);

    private static async Task<bool> WaitUntilAsync(Func<bool> ready)
    {
        var deadline = Environment.TickCount64 + 10_000;
        while (Environment.TickCount64 < deadline)
        {
            if (ready()) return true;
            await Task.Delay(50);
        }
        return ready();
    }
}
