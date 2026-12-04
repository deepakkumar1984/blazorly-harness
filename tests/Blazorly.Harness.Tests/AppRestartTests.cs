using Blazorly.Harness.Web.Services;
using Xunit;

namespace Blazorly.Harness.Tests;

/// <summary>The relaunch command is rebuilt from the process that is running, so a
/// restart keeps the port/host flags and never opens a second browser tab.</summary>
public class AppRestartTests
{
    private const string Exe = "/home/u/.blazorly/app/current/blazorly";
    private const string WebExe = "/repo/src/Blazorly.Harness.Web/bin/Debug/net11.0/Blazorly.Harness.Web";

    [Fact]
    public void InstalledCli_NoArgs_RelaunchesServeWithoutATab()
    {
        var (file, args) = AppRestartService.RelaunchCommand("blazorly", Exe, [Exe]);
        Assert.Equal(Exe, file);
        Assert.Equal(["serve", "--no-open"], args);
    }

    [Fact]
    public void CliInvokedByName_IsStillTheApphost()
    {
        var (_, args) = AppRestartService.RelaunchCommand("blazorly", Exe, ["blazorly", "serve", "--port", "5080"]);
        Assert.Equal(["serve", "--port", "5080", "--no-open"], args);
    }

    [Fact]
    public void CliServeArgs_KeepPortAndSuppressTheTab()
    {
        var (_, args) = AppRestartService.RelaunchCommand("blazorly", Exe, [Exe, "serve", "--port", "5099"]);
        Assert.Equal(["serve", "--port", "5099", "--no-open"], args);
    }

    [Fact]
    public void CliWithNoOpen_DoesNotDuplicateIt()
    {
        var (_, args) = AppRestartService.RelaunchCommand("blazorly", Exe, [Exe, "serve", "--no-open", "--port", "5080"]);
        Assert.Equal(["serve", "--no-open", "--port", "5080"], args);
    }

    [Fact]
    public void StandaloneWebHost_KeepsItsFlagsAndSuppressesTheTab()
    {
        var (file, args) = AppRestartService.RelaunchCommand(
            "Blazorly.Harness.Web", WebExe, [WebExe, "--port", "5080"]);
        Assert.Equal(WebExe, file);
        Assert.Equal(["--port", "5080", "--no-open"], args);
    }

    [Fact]
    public void DotnetHost_KeepsTheManagedEntryOnTheCommandLine()
    {
        var (file, args) = AppRestartService.RelaunchCommand(
            "Blazorly.Harness.Cli",
            "/usr/local/share/dotnet/dotnet",
            ["/app/Blazorly.Harness.Cli.dll", "serve", "--port", "5080"]);
        Assert.Equal("/usr/local/share/dotnet/dotnet", file);
        Assert.Equal(["/app/Blazorly.Harness.Cli.dll", "serve", "--port", "5080", "--no-open"], args);
    }
}
