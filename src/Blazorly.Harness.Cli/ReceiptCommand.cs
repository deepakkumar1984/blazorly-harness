using System.Text.Json;
using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Blazorly.Harness.Cli;

/// <summary>CLI access to a session's Change Receipt, including optional clean-worktree verification.</summary>
public static class ReceiptCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            Console.WriteLine("""
                blazorly receipt <sessionId> [--verify] [--json] [--markdown] [--home <dir>]

                  show the acceptance contract, evidence and receipt status for a session
                  --verify     apply the workspace diff in a clean detached worktree and re-run
                               the captured verification commands (exit 1 when that fails)
                  --json       print the full receipt JSON
                  --markdown   print a PR-comment markdown receipt
                  --home       use another Blazorly data directory
                """);
            return 0;
        }

        string? id = null;
        string? home = null;
        var verify = false;
        var json = false;
        var markdown = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--verify": verify = true; break;
                case "--json": json = true; break;
                case "--markdown": markdown = true; break;
                case "--home":
                    if (i + 1 >= args.Length) { Console.Error.WriteLine("receipt: --home needs a directory"); return 2; }
                    home = args[++i];
                    break;
                default:
                    if (args[i].StartsWith('-')) { Console.Error.WriteLine($"receipt: unknown option '{args[i]}'"); return 2; }
                    id = args[i];
                    break;
            }
        }
        if (string.IsNullOrWhiteSpace(id))
        {
            Console.Error.WriteLine("receipt: session id is required");
            return 2;
        }

        await using var boot = new HarnessBootstrapper(new HarnessBootOptions(HomeDirectory: home));
        await boot.StartAsync(default);
        Session session;
        try
        {
            session = boot.Sessions.Get(id) ?? await boot.Sessions.OpenAsync(id);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"receipt: could not open session '{id}': {ex.Message}");
            return 1;
        }

        if (verify)
        {
            var verifier = new ReceiptVerifier(NullLogger<ReceiptVerifier>.Instance);
            var result = await verifier.VerifyAsync(session);
            if (!json && !markdown)
            {
                Console.WriteLine(result.Passed ? "Clean verification: PASSED" : "Clean verification: FAILED");
                if (result.Error is { Length: > 0 }) Console.WriteLine(result.Error);
                foreach (var command in result.Results)
                {
                    Console.WriteLine($"  [{(command.Passed ? "pass" : "FAIL")}] exit {command.ExitCode?.ToString() ?? "?"} · {command.Command}");
                    if (!command.Passed) Console.WriteLine(Indent(command.Output));
                }
            }
            if (boot.Sessions.Persistence is { } persistence)
                await persistence.FlushAsync(session.Id);

            var receipt = ReceiptProjector.Build(session);
            PrintReceipt(receipt, json, markdown);
            return result.Passed ? 0 : 1;
        }

        PrintReceipt(ReceiptProjector.Build(session), json, markdown);
        return 0;
    }

    private static void PrintReceipt(ReceiptView receipt, bool json, bool markdown)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(receipt, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true,
            }));
        }
        else if (markdown)
        {
            Console.WriteLine(ReceiptMarkdown.Render(receipt));
        }
        else
        {
            Console.WriteLine($"Change receipt — {receipt.Status.ToUpperInvariant()}");
            Console.WriteLine(receipt.Summary ?? "");
            foreach (var criterion in receipt.Criteria)
            {
                Console.WriteLine($"  {criterion.Id} [{criterion.Status}] {criterion.Text}");
                if (criterion.Invalidation is { Length: > 0 } why) Console.WriteLine($"      ! {why}");
            }
            var evidence = receipt.Evidence.Where(e => e.Kind == "check").Take(5).ToList();
            if (evidence.Count > 0)
            {
                Console.WriteLine("Captured checks:");
                foreach (var e in evidence)
                    Console.WriteLine($"  seq {e.Seq} {(e.Passed ? "PASS" : "FAIL")}{(e.Stale ? " (stale)" : "")} · {e.Command ?? e.Title}");
            }
            Console.WriteLine($"Workspace seal: {receipt.TreeHash}");
        }
    }

    private static string Indent(string text)
    {
        var trimmed = text.Length > 6000 ? text[..6000] + "\n…" : text;
        return string.Join("\n", trimmed.Split('\n').Select(line => "      " + line));
    }
}
