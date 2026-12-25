using System.Collections.Concurrent;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blazorly.Harness.Core.Tools;

namespace Blazorly.Harness.Tools;

public sealed record CodeGraphOptions
{
    public const string DefaultVersion = "1.6.7";
    public const string DefaultDownloadBaseUrl = "https://github.com/colbymchenry/codegraph/releases/download";

    public string Version { get; init; } = DefaultVersion;
    public required string HomeDirectory { get; init; }
    public bool AutoInstall { get; init; } = true;
    public string? Command { get; init; }
    public string? NodePath { get; init; }
    public string? EntryPoint { get; init; }
    public string DownloadBaseUrl { get; init; } = DefaultDownloadBaseUrl;
    public int CallTimeoutMs { get; init; } = 120_000;
    public int IndexTimeoutMs { get; init; } = 1_200_000;

    public static CodeGraphOptions FromEnvironment(string homeDirectory, bool autoInstall = true, string? command = null)
    {
        var envCommand = Environment.GetEnvironmentVariable("BLAZORLY_CODEGRAPH");
        var autoRaw = Environment.GetEnvironmentVariable("BLAZORLY_CODEGRAPH_AUTOINSTALL");
        var auto = autoInstall;
        if (autoRaw is not null && (autoRaw == "0" || autoRaw.Equals("false", StringComparison.OrdinalIgnoreCase)))
            auto = false;

        return new CodeGraphOptions
        {
            Version = Environment.GetEnvironmentVariable("BLAZORLY_CODEGRAPH_VERSION") is { Length: > 0 } v ? v : DefaultVersion,
            HomeDirectory = homeDirectory,
            AutoInstall = auto,
            Command = !string.IsNullOrWhiteSpace(command) ? command
                : !string.IsNullOrWhiteSpace(envCommand) ? envCommand : null,
            NodePath = Environment.GetEnvironmentVariable("BLAZORLY_CODEGRAPH_NODE"),
            EntryPoint = Environment.GetEnvironmentVariable("BLAZORLY_CODEGRAPH_ENTRY"),
            DownloadBaseUrl = Environment.GetEnvironmentVariable("BLAZORLY_CODEGRAPH_DOWNLOAD_BASE") is { Length: > 0 } dl
                ? dl : DefaultDownloadBaseUrl,
        };
    }
}

public sealed record CodeGraphSidecarStatusSnapshot(
    string State,
    string Progress,
    long BytesDownloaded,
    long? TotalBytes,
    string? Error,
    string? InstallPath,
    string Version);

public sealed record CodeGraphIndexRunResult(string Mode, long ElapsedMs, IReadOnlyList<string> OutputTail);

public sealed class CodeGraphSidecarService : IAsyncDisposable
{
    public const string ServiceKey = "codeGraph";

    private static readonly string[] NodeFlags =
        ["--liftoff-only", "--disable-warning=ExperimentalWarning", "--max-semi-space-size=16"];

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly Regex AnsiRegex = new(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled);

    private readonly CodeGraphOptions _options;
    private readonly SemaphoreSlim _installGate = new(1, 1);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _repoGates = new(StringComparer.Ordinal);
    private CodeGraphMcpClient? _mcp;
    private readonly object _mcpLock = new();
    private readonly CancellationTokenSource _lifetimeCts = new();

    private int _provisionState; // 0 = idle/not installed, 1 = provisioning, 2 = installed, 3 = error
    private string _provisionProgress = "";
    private long _bytesDownloaded;
    private long _totalBytes;
    private string? _provisionError;

    public CodeGraphSidecarService(CodeGraphOptions options)
    {
        _options = options;
    }

    public CodeGraphOptions Options => _options;

    public static string CurrentTarget
    {
        get
        {
            var os = OperatingSystem.IsWindows() ? "win32" : OperatingSystem.IsMacOS() ? "darwin" : "linux";
            var arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => "arm64",
                Architecture.X64 => "x64",
                var other => throw new PlatformNotSupportedException($"CodeGraph does not support {other}."),
            };
            return $"{os}-{arch}";
        }
    }

    public string InstallDirectory => Path.Combine(_options.HomeDirectory, "tools", "codegraph", _options.Version);

    private string MarkerPath => Path.Combine(InstallDirectory, ".blazorly-codegraph.json");

    private string BundledNodePath => Path.Combine(InstallDirectory, OperatingSystem.IsWindows() ? "node.exe" : "node");

    private string BundledEntryPath => Path.Combine(InstallDirectory, "lib", "dist", "bin", "codegraph.js");

    public bool IsInstalled
    {
        get
        {
            if (ResolveCustomLaunch() is not null) return true;
            return File.Exists(MarkerPath) && File.Exists(BundledNodePath) && File.Exists(BundledEntryPath);
        }
    }

    public CodeGraphSidecarStatusSnapshot GetStatus()
    {
        var state = _provisionState switch
        {
            1 => "provisioning",
            2 => "installed",
            3 => "error",
            _ => IsInstalled ? "installed" : "not_installed",
        };
        var total = Interlocked.Read(ref _totalBytes);
        return new CodeGraphSidecarStatusSnapshot(
            state,
            _provisionProgress,
            Interlocked.Read(ref _bytesDownloaded),
            total > 0 ? total : null,
            _provisionError,
            IsInstalled ? InstallDirectory : null,
            _options.Version);
    }

    public CodeGraphMcpClient GetMcpClient()
    {
        lock (_mcpLock)
        {
            _mcp ??= new CodeGraphMcpClient(this);
            return _mcp;
        }
    }

    private sealed record LaunchSpec(string Executable, IReadOnlyList<string> PrefixArgs, string Source);

    private LaunchSpec? ResolveCustomLaunch()
    {
        if (!string.IsNullOrWhiteSpace(_options.Command))
            return new LaunchSpec(_options.Command, [], "command");

        if (!string.IsNullOrWhiteSpace(_options.NodePath) && !string.IsNullOrWhiteSpace(_options.EntryPoint))
            return new LaunchSpec(_options.NodePath, [.. NodeFlags, _options.EntryPoint], "custom-node");

        return null;
    }

    private LaunchSpec ResolveLaunch()
    {
        if (ResolveCustomLaunch() is { } custom) return custom;
        if (File.Exists(BundledNodePath) && File.Exists(BundledEntryPath))
            return new LaunchSpec(BundledNodePath, [.. NodeFlags, BundledEntryPath], "bundled");

        throw new ToolException("CODEGRAPH_UNAVAILABLE",
            "CodeGraph sidecar is not installed yet. Enable auto-install or set BLAZORLY_CODEGRAPH to a codegraph executable.");
    }

    public async Task EnsureInstalledAsync(CancellationToken ct = default)
    {
        if (ResolveCustomLaunch() is not null) return;
        if (IsInstalled)
        {
            Volatile.Write(ref _provisionState, 2);
            return;
        }
        if (!_options.AutoInstall)
            throw new ToolException("CODEGRAPH_UNAVAILABLE",
                "CodeGraph auto-install is disabled and no sidecar is installed — set BLAZORLY_CODEGRAPH or BLAZORLY_CODEGRAPH_AUTOINSTALL=1.");

        await _installGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsInstalled)
            {
                Volatile.Write(ref _provisionState, 2);
                return;
            }

            var parent = Path.GetDirectoryName(InstallDirectory)!;
            Directory.CreateDirectory(parent);
            var lockPath = Path.Combine(parent, ".install.lock");

            using var processLock = await AcquireFileLockAsync(lockPath, TimeSpan.FromMinutes(10), ct).ConfigureAwait(false);
            if (IsInstalled) return;

            Volatile.Write(ref _provisionState, 1);
            _provisionError = null;
            _provisionProgress = $"Downloading CodeGraph {_options.Version} ({CurrentTarget})…";
            Interlocked.Exchange(ref _bytesDownloaded, 0);
            Interlocked.Exchange(ref _totalBytes, 0);

            await ProvisionFromReleaseAsync(parent, ct).ConfigureAwait(false);
            Volatile.Write(ref _provisionState, 2);
            _provisionProgress = "Installed";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Volatile.Write(ref _provisionState, 3);
            _provisionError = ex.Message;
            _provisionProgress = "Install failed";
            throw new ToolException("CODEGRAPH_INSTALL_FAILED", $"CodeGraph install failed: {ex.Message}");
        }
        finally
        {
            _installGate.Release();
        }
    }

    public async Task WarmupInBackgroundAsync(CancellationToken ct)
    {
        try
        {
            await EnsureInstalledAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Host shutting down.
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[code-graph] sidecar warm-up failed: {ex.Message}");
        }
    }

    private async Task ProvisionFromReleaseAsync(string parent, CancellationToken ct)
    {
        var target = CurrentTarget;
        var ext = OperatingSystem.IsWindows() ? ".zip" : ".tar.gz";
        var archiveName = $"codegraph-{target}{ext}";
        var baseSource = ResolveReleaseBase(_options.DownloadBaseUrl);

        var sumsText = await ReadSourceTextAsync(baseSource, "SHA256SUMS", TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        string? expectedSha = null;
        foreach (var rawLine in sumsText.Split('\n'))
        {
            var line = rawLine.Trim();
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[^1].TrimStart('*') == archiveName)
            {
                expectedSha = parts[0].ToLowerInvariant();
                break;
            }
        }
        if (expectedSha is null || expectedSha.Length != 64)
            throw new InvalidOperationException($"SHA256SUMS for CodeGraph {_options.Version} has no entry for {archiveName}.");

        var archivePath = Path.Combine(parent, $".download-{Guid.NewGuid():N}{ext}");
        var stagingDir = Path.Combine(parent, $".extract-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            await DownloadToFileWithHashAsync(baseSource, archiveName, archivePath, TimeSpan.FromMinutes(10), ct).ConfigureAwait(false);

            var actualHash = await ComputeFileSha256Async(archivePath, ct).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualHash), Convert.FromHexString(expectedSha)))
            {
                throw new InvalidOperationException($"SHA-256 mismatch for {archiveName}: expected {expectedSha}, got {actualHash}.");
            }

            Volatile.Write(ref _provisionState, 1);
            _provisionProgress = "Verifying SHA-256 and extracting CodeGraph…";

            if (ext == ".zip")
            {
                ZipFile.ExtractToDirectory(archivePath, stagingDir, overwriteFiles: false);
            }
            else
            {
                await using var fs = File.OpenRead(archivePath);
                await using var gz = new GZipStream(fs, CompressionMode.Decompress);
                TarFile.ExtractToDirectory(gz, stagingDir, overwriteFiles: false);
            }

            var entryFiles = Directory.EnumerateFiles(stagingDir, "codegraph.js", SearchOption.AllDirectories)
                .Where(p => p.Replace('\\', '/').EndsWith("/lib/dist/bin/codegraph.js", StringComparison.Ordinal))
                .ToList();
            if (entryFiles.Count != 1)
                throw new InvalidOperationException($"Archive did not contain lib/dist/bin/codegraph.js (found {entryFiles.Count}).");

            var fullEntry = Path.GetFullPath(entryFiles[0]);
            var relSuffix = Path.DirectorySeparatorChar + "lib" + Path.DirectorySeparatorChar
                + "dist" + Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar + "codegraph.js";
            if (!fullEntry.EndsWith(relSuffix, StringComparison.Ordinal))
                throw new InvalidOperationException($"Unexpected entry path layout: {fullEntry}");
            var bundleRoot = fullEntry[..^relSuffix.Length];
            var nodeName = OperatingSystem.IsWindows() ? "node.exe" : "node";
            if (!File.Exists(Path.Combine(bundleRoot, nodeName)))
                throw new InvalidOperationException($"Archive bundle root is missing bundled {nodeName}.");

            if (Directory.Exists(InstallDirectory)) Directory.Delete(InstallDirectory, recursive: true);
            if (File.Exists(InstallDirectory)) File.Delete(InstallDirectory);
            Directory.Move(bundleRoot, InstallDirectory);

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(BundledNodePath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            var noticePath = Path.Combine(InstallDirectory, "THIRD-PARTY-NOTICES.txt");
            await File.WriteAllTextAsync(noticePath, BuildThirdPartyNotice(), ct).ConfigureAwait(false);

            var marker = new { version = _options.Version, target, installedAtUtc = DateTimeOffset.UtcNow };
            await File.WriteAllTextAsync(MarkerPath, JsonSerializer.Serialize(marker), ct).ConfigureAwait(false);
        }
        finally
        {
            try { if (File.Exists(archivePath)) File.Delete(archivePath); } catch { }
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
        }
    }

    private string ResolveReleaseBase(string configured)
    {
        if (configured.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || configured.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return $"{configured.TrimEnd('/')}/v{_options.Version}";
        }

        var localDir = configured.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
            ? new Uri(configured).LocalPath
            : Path.GetFullPath(configured);
        if (!File.Exists(Path.Combine(localDir, "SHA256SUMS")))
            localDir = Path.Combine(localDir, $"v{_options.Version}");
        return new Uri(localDir).AbsoluteUri.TrimEnd('/');
    }

    private static async Task<string> ReadSourceTextAsync(string releaseBaseUrl, string fileName, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        if (releaseBaseUrl.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            var path = Path.Combine(new Uri(releaseBaseUrl).LocalPath, fileName);
            return await File.ReadAllTextAsync(path, cts.Token).ConfigureAwait(false);
        }
        using var resp = await Http.GetAsync($"{releaseBaseUrl}/{fileName}", HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }

    private async Task DownloadToFileWithHashAsync(string releaseBaseUrl, string fileName, string destPath, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        if (releaseBaseUrl.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            var src = Path.Combine(new Uri(releaseBaseUrl).LocalPath, fileName);
            await using var input = File.OpenRead(src);
            await CopyCountingAsync(input, destPath, cts.Token).ConfigureAwait(false);
            return;
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, $"{releaseBaseUrl}/{fileName}");
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        Interlocked.Exchange(ref _totalBytes, resp.Content.Headers.ContentLength ?? 0);
        await using var net = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        await CopyCountingAsync(net, destPath, cts.Token).ConfigureAwait(false);
    }

    private async Task CopyCountingAsync(Stream input, string destPath, CancellationToken ct)
    {
        await using var output = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131_072, useAsync: true);
        var buffer = new byte[131_072];
        long total = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            total += read;
            Interlocked.Exchange(ref _bytesDownloaded, total);
        }
    }

    private static async Task<string> ComputeFileSha256Async(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131_072, useAsync: true);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<FileStream> AcquireFileLockAsync(string path, TimeSpan timeout, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (sw.Elapsed < timeout)
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
    }

    private static string BuildThirdPartyNotice() =>
        "CodeGraph sidecar\n"
        + "https://github.com/colbymchenry/codegraph\n\n"
        + "MIT License\n\n"
        + "Copyright (c) 2026 Colby Mchenry\n\n"
        + "Permission is hereby granted, free of charge, to any person obtaining a copy\n"
        + "of this software and associated documentation files (the \"Software\"), to deal\n"
        + "in the Software without restriction, including without limitation the rights\n"
        + "to use, copy, modify, merge, publish, distribute, sublicense, and/or sell\n"
        + "copies of the Software, and to permit persons to whom the Software is\n"
        + "furnished to do so, subject to the following conditions:\n\n"
        + "The above copyright notice and this permission notice shall be included in all\n"
        + "copies or substantial portions of the Software.\n\n"
        + "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR\n"
        + "IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,\n"
        + "FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE\n"
        + "AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER\n"
        + "LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,\n"
        + "OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE\n"
        + "SOFTWARE.\n\n"
        + "The CodeGraph bundle also includes the official Node.js runtime (MIT License and\n"
        + "its bundled third-party dependencies: https://github.com/nodejs/node/blob/main/LICENSE),\n"
        + "and web-tree-sitter / tree-sitter grammars (MIT License).\n";

    public ProcessStartInfo BuildStartInfo(IReadOnlyList<string> args, string? workingDirectory, bool redirectStdin)
    {
        var launch = ResolveLaunch();
        var psi = new ProcessStartInfo
        {
            FileName = launch.Executable,
            UseShellExecute = false,
            RedirectStandardInput = redirectStdin,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? _options.HomeDirectory,
        };
        foreach (var a in launch.PrefixArgs) psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);

        psi.Environment["CODEGRAPH_TELEMETRY"] = "0";
        psi.Environment["DO_NOT_TRACK"] = "1";
        psi.Environment["CODEGRAPH_NO_DAEMON"] = "1";
        psi.Environment["CODEGRAPH_MCP_TOOLS"] = "explore,node,search,callers,callees,impact,files,status";
        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["CODEGRAPH_HOST_PPID"] = Environment.ProcessId.ToString();
        psi.Environment.Remove("NODE_OPTIONS");
        psi.Environment.Remove("CODEGRAPH_UI");
        return psi;
    }

    public static bool IsSafeIndexRoot(string repoRoot)
    {
        static string TrimSep(string p) => p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = TrimSep(Path.GetFullPath(repoRoot));
        var root = TrimSep(Path.GetPathRoot(Path.GetFullPath(repoRoot)) ?? "");
        var home = TrimSep(Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (full.Equals(root, cmp)) return false;
        if (full.Equals(home, cmp)) return false;
        if (home.StartsWith(full + Path.DirectorySeparatorChar, cmp)) return false;
        return true;
    }

    public static bool HasIndexFiles(string repoRoot)
    {
        var db = Path.Combine(repoRoot, ".codegraph", "codegraph.db");
        return File.Exists(db) && new FileInfo(db).Length > 4096;
    }

    public async Task<CodeGraphIndexRunResult> RunIndexAsync(
        string repoRoot, string mode, Action<string>? onLog, CancellationToken ct)
    {
        var fullRoot = Path.GetFullPath(repoRoot);
        if (!Directory.Exists(fullRoot))
            throw new DirectoryNotFoundException($"Workspace folder '{fullRoot}' does not exist.");
        if (!IsSafeIndexRoot(fullRoot))
            throw new InvalidOperationException($"'{fullRoot}' is the filesystem root or your home directory — open a project subfolder as the workspace.");

        var gate = _repoGates.GetOrAdd(fullRoot, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureInstalledAsync(ct).ConfigureAwait(false);

            var normalizedMode = mode == "full" ? "full" : "incremental";
            var hasIndex = HasIndexFiles(fullRoot);
            var effectiveMode = !hasIndex ? "full" : normalizedMode;
            IReadOnlyList<string> args = effectiveMode == "full"
                ? ["init", fullRoot, "-y", "--local-only"]
                : ["sync", fullRoot];

            var sw = Stopwatch.StartNew();
            var psi = BuildStartInfo(args, fullRoot, redirectStdin: true);
            using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!proc.Start()) throw new InvalidOperationException("Failed to start CodeGraph CLI process.");

            var tail = new List<string>();
            var tailGate = new object();
            void AddLine(string? line, bool err)
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                var clean = AnsiRegex.Replace(line, "").TrimEnd();
                if (clean.Length == 0) return;
                lock (tailGate)
                {
                    tail.Add(clean);
                    if (tail.Count > 80) tail.RemoveAt(0);
                }
                onLog?.Invoke(clean);
            }

            proc.StandardInput.Close();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_options.IndexTimeoutMs);

            var stdoutTask = Task.Run(async () =>
            {
                while (true)
                {
                    var line = await proc.StandardOutput.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
                    if (line is null) break;
                    AddLine(line, false);
                }
            }, CancellationToken.None);
            var stderrTask = Task.Run(async () =>
            {
                while (true)
                {
                    var line = await proc.StandardError.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
                    if (line is null) break;
                    AddLine(line, true);
                }
            }, CancellationToken.None);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKillTree(proc);
                if (!ct.IsCancellationRequested)
                    throw new TimeoutException($"CodeGraph {effectiveMode} index timed out after {_options.IndexTimeoutMs / 1000}s.");
                throw;
            }

            sw.Stop();
            List<string> snapshot;
            lock (tailGate) snapshot = [.. tail];

            if (proc.ExitCode != 0)
            {
                var detail = string.Join(" | ", snapshot.TakeLast(6));
                throw new ToolException("CODEGRAPH_INDEX_FAILED",
                    $"CodeGraph {effectiveMode} exited with code {proc.ExitCode}: {detail}");
            }

            return new CodeGraphIndexRunResult(effectiveMode, sw.ElapsedMilliseconds, snapshot);
        }
        finally
        {
            gate.Release();
        }
    }

    public static void TryKillTree(Process? proc)
    {
        if (proc is null) return;
        try
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
        }
        catch
        {
            // Process already exited or OS teardown in progress.
        }
    }

    private int _disposed;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _lifetimeCts.Cancel();
        CodeGraphMcpClient? mcp;
        lock (_mcpLock)
        {
            mcp = _mcp;
            _mcp = null;
        }
        if (mcp is not null) await mcp.DisposeAsync().ConfigureAwait(false);
        _lifetimeCts.Dispose();
        _installGate.Dispose();
    }

    public CancellationToken LifetimeToken => _lifetimeCts.Token;

    public static string CurrentAssemblyVersion()
        => typeof(CodeGraphSidecarService).Assembly.GetName().Version?.ToString() ?? "1.0.0";
}
