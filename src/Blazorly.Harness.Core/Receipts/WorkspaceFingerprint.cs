using System.Security.Cryptography;
using System.Text;

namespace Blazorly.Harness.Core.Receipts;

/// <summary>
/// Cheap consistency seal for a workspace: path, size and mtime for every non-ignored file.
/// It deliberately avoids reading file bodies; the receipt is invalidation evidence, not a
/// backup format (workspace checkpoints own content snapshots).
/// </summary>
public static class WorkspaceFingerprint
{
    public static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".venv", "venv", "__pycache__", "dist",
        ".next", "target", ".cache", "vendor", "out", "coverage", ".turbo",
    };

    public static string Compute(string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return "missing";
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var count = 0;
            foreach (var file in EnumerateFiles(root))
            {
                var info = new FileInfo(file);
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                var record = $"{relative}\0{info.Length}\0{info.LastWriteTimeUtc.Ticks}\n";
                sha.AppendData(Encoding.UTF8.GetBytes(record));
                if (++count >= 200_000) break;
            }
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }
        catch
        {
            return "unreadable";
        }
    }

    public static IEnumerable<string> EnumerateFiles(string root)
    {
        var stack = new Stack<string>();
        stack.Push(Path.GetFullPath(root));
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(dir); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var entry in entries)
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(entry); }
                catch { continue; }
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!IgnoredDirectories.Contains(Path.GetFileName(entry))) stack.Push(entry);
                }
                else
                {
                    yield return entry;
                }
            }
        }
    }
}
