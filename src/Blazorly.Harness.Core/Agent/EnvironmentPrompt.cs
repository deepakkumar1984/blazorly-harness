using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Blazorly.Harness.Core.Agent;

/// <summary>
/// The "# Environment" system-prompt section: the session's working directory, whether it is
/// a git repository, the platform, and a snapshot of the workspace's top-level entries.
/// Without it the model has to guess where it is — small models then invent project paths
/// from words in the prompt (e.g. "Blazorly-Harness-Workspace/.../Program.cs") and burn
/// several steps on FILE_NOT_FOUND before listing the directory.
/// The text is computed once per session and cwd so the system prompt stays byte-stable
/// across steps (provider prompt caches key on the exact prefix).
/// </summary>
public static class EnvironmentPrompt
{
    /// <summary>Upper bound on listed top-level entries; the rest collapse into a count.</summary>
    public const int MaxTopLevelEntries = 50;

    private static readonly HashSet<string> HiddenEntries = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".DS_Store", "Thumbs.db", "desktop.ini",
    };

    private static readonly ConditionalWeakTable<object, CachedText> Cache = new();

    private sealed record CachedText(string Cwd, string Text);

    /// <summary>
    /// Returns the cached section for <paramref name="owner"/> (normally the agent's session),
    /// rendering it on first use or when the working directory changed. A null owner renders
    /// uncached (used by one-off assemblies with no session).
    /// </summary>
    public static string For(object? owner, string? cwd)
    {
        if (owner is null) return Render(cwd);
        var key = cwd ?? "";
        if (Cache.TryGetValue(owner, out var cached) && string.Equals(cached.Cwd, key, StringComparison.Ordinal))
            return cached.Text;
        var text = Render(cwd);
        Cache.AddOrUpdate(owner, new CachedText(key, text));
        return text;
    }

    /// <summary>Renders the section; empty when there is no usable working directory.</summary>
    public static string Render(string? cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd)) return "";
        string full;
        try
        {
            full = Path.GetFullPath(cwd);
        }
        catch (Exception)
        {
            return "";
        }
        if (!Directory.Exists(full)) return "";

        var sb = new StringBuilder();
        sb.AppendLine("# Environment");
        sb.Append("Primary working directory: ").AppendLine(full);
        sb.AppendLine("Relative paths in tool calls resolve against this directory. Use it, or paths you have confirmed under it, instead of guessing project locations.");
        sb.Append("Is a git repository: ").AppendLine(IsGitRepository(full) ? "yes" : "no");
        sb.Append("Platform: ").Append(PlatformName()).Append(" (").Append(RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()).AppendLine(")");
        if (!OperatingSystem.IsWindows()) sb.AppendLine("Shell: bash");

        var listing = TopLevelEntries(full);
        if (listing is not null)
        {
            sb.Append("Top-level entries at session start (may change as you work): ");
            sb.Append(listing.Count == 0 ? "(empty directory)" : string.Join(", ", listing));
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    private static string PlatformName()
    {
        if (OperatingSystem.IsMacOS()) return "macOS";
        if (OperatingSystem.IsWindows()) return "Windows";
        if (OperatingSystem.IsLinux()) return "Linux";
        return RuntimeInformation.OSDescription;
    }

    /// <summary>True when <paramref name="dir"/> or an ancestor holds a <c>.git</c> directory or file (worktrees/submodules).</summary>
    private static bool IsGitRepository(string dir)
    {
        try
        {
            for (var current = new DirectoryInfo(dir); current is not null; current = current.Parent)
            {
                var marker = Path.Combine(current.FullName, ".git");
                if (Directory.Exists(marker) || File.Exists(marker)) return true;
            }
        }
        catch (Exception)
        {
            // Permission errors while walking up: treat as unknown/no.
        }
        return false;
    }

    /// <summary>Sorted top-level names (directories suffixed with "/"), capped; null when unreadable.</summary>
    private static List<string>? TopLevelEntries(string dir)
    {
        try
        {
            var entries = new DirectoryInfo(dir)
                .EnumerateFileSystemInfos()
                .Where(e => !HiddenEntries.Contains(e.Name))
                .Select(e => e is DirectoryInfo ? e.Name + "/" : e.Name)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (entries.Count <= MaxTopLevelEntries) return entries;
            var shown = entries.Take(MaxTopLevelEntries).ToList();
            shown.Add($"… and {entries.Count - MaxTopLevelEntries} more");
            return shown;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
