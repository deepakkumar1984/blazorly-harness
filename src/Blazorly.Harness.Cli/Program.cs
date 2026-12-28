using Blazorly.Harness.Cli;
using Blazorly.Harness.Cli.Tui;
using Blazorly.Harness;

// blazorly — the product launcher (dsh apps/cli parity).
//   blazorly                   the UI (same as `serve`)
//   blazorly serve             the UI, explicitly (--port N, --host IP, --no-open)
//   blazorly run "job"         one headless task over the invoking directory
//   blazorly tui               React/Ink terminal UI over the shared session API (alias: chat)
//   blazorly sessions          list persisted sessions (also: sessions import / sessions seed)
//   blazorly init              AI-drafted AGENTS.md docs for a workspace (dry run; --write to create)
//
// Exit codes for `run`: 0 completed/max-tokens · 2 turn error/blocked · 3 aborted · 1 failure.

return args.Length == 0 ? await ServeAsync([]) : args[0] switch
{
    "serve" => await ServeAsync(args[1..]),
    "up" => await RemoteCliCommands.UpAsync(args[1..]),
    "pair" => await RemoteCliCommands.PairAsync(args[1..]),
    "login" => await RemoteCliCommands.LoginAsync(args[1..]),
    "logout" => await RemoteCliCommands.LogoutAsync(args[1..]),
    "service" => RemoteCliCommands.Service(args[1..]),
    "devices" => await RemoteCliCommands.DevicesAsync(args[1..]),
    "status" => RemoteCliCommands.Status(),
    "relay" => await RemoteCliCommands.RelayAsync(args[1..]),
    "init" => await Blazorly.Harness.Cli.InitCommand.RunAsync(args[1..]),
    "tui" or "chat" => await TuiCommand.RunAsync(args[1..]),
    "run" => await RunAsync(args[1..]),
    "sessions" => await SessionsAsync(args[1..]),
    "receipt" => await ReceiptCommand.RunAsync(args[1..]),
    "mcp" => await McpCliCommand.RunAsync(args[1..]),
    "eval" => await EvalAsync(args[1..]),
    "profiles" => HarnessingCommand.Profiles(args[1..]),
    "experience" => HarnessingCommand.Experience(args[1..]),
    "serve-stdio" => await ServeStdioAsync(args[1..]),
    "serve-acp" => await ServeAcpAsync(args[1..]),
    "update" => await Blazorly.Harness.Cli.SelfUpdate.RunAsync(args[1..]),
    "--version" or "-v" or "version" => Version(),
    "--help" or "-h" or "help" => Help(),
    var unknown => Unknown(unknown),
};

static async Task<int> ServeAsync(string[] rest) => await UiHost.RunAsync(rest);

static int Version()
{
    Console.WriteLine(Blazorly.Harness.UiVersion.Text);
    return 0;
}

static int Help()
{
    Console.WriteLine("""
        blazorly — agentic coding harness (blazorly-harness CLI)

        Commands:
          profiles         Validate or snapshot a portable harness profile (--help).
          experience       Record, list or revoke scoped lessons with execution evidence (--help).
          eval compare     Compare profiles against baseline with repeated trials (--help).
          eval refine      Propose, probe and compose a harness profile (--help).
          (no command)     Start the local UI (alias: `serve`). Flags:
                             --port <n>           bind this port (default 5080)
                             --host <ip|name>     bind address (default localhost;
                                                  0.0.0.0 = all interfaces)
                             --token <secret>     pin the console access token
                                                  (default: fresh random token each boot,
                                                  printed in the startup URL)
                             --no-open            do not open a browser tab
                           The UI is also how settings, sessions, and workspaces are managed.

          run "job"        Run one headless task. The invoking directory becomes the
                           session workspace on first use. Streams the assistant text.
                           Flags:
                             --workspace <path>   workspace root (default: current dir)
                             --profile <file>     instructions, skills and behavioral settings
                             --provider <name>    deepseek | openai | anthropic | ... any built-in
                                                  provider, or a configured custom route
                             --model <id>         model id for the run
                             --resume <id>        continue a persisted session
                             --timeout <seconds>  cancel the run after N seconds (exit 3)
                             --json               print one JSON envelope instead of the stream
                             --quiet              suppress streamed output
          tui               React/Ink terminal UI over the shared client and API (alias: chat).
                           The invoking directory is the workspace;
                           there is no workspace picker. Inside, /help lists commands:
                           /new, /resume, /model, /permission, /tasks, /agents, /status.
                           Flags:
                             -c, --continue       resume the newest session in this workspace
                                 --resume <id>    resume a specific session
                                 --new            start a new session (default)
                                 --model <p/m>    switch the model route for this session
                                 --permission <p> read-only | workspace-write | full-access
                                 --effort <level> reasoning effort for the session model
                                 --workspace <p>  use this folder instead of the current one
                                 --url <url>      connect to an already-running Blazorly host
                                 --token <secret> bearer token for --url
                                 --no-color       omit color (also honors NO_COLOR)
          mcp              Add, configure, and manage MCP servers (stdio, HTTP, SSE, OAuth).
                           Subcommands: list, get, add, add-json, remove, enable, disable,
                           restart, test, import. Run `blazorly mcp --help` for flags and examples.
          sessions         List persisted sessions (newest last). Subcommands:
                            sessions import [--home PATH]   migrate jsonl sessions → sessions.db
                            sessions seed [--turns N] [--persistence sqlite|jsonl] [--home PATH]
                                                           synthetic long-session load test
                            Flag:
                              --workspace <path>   only sessions for this root
           receipt          Show a session's Change Receipt. Flags:
                              --verify             re-run captured checks in a clean worktree
                              --json / --markdown  export the receipt
           eval             Run a task benchmark: each <tasks>/<id>/task.json runs
                            headless in an isolated workspace + fresh pinned home,
                            once per execution backend, then shell checks score it.
                            Writes results.json/summary.md/environment.json.
                            Flags:
                              --tasks <dir>        task directory (default: eval/tasks)
                              --out <dir>          output directory (default:
                                                   eval/results-<timestamp>)
                              --provider <name>    route override for all tasks
                              --model <id>         model override for all tasks
                              --profile <file>     evaluate this harness profile
                              --timeout <seconds>  per-task timeout override
                              --sandbox <list>     comma-separated backend matrix:
                                                   landlock,e2b,none (default: the
                                                   task's own `sandbox`, else landlock
                                                   where available, else none).
                                                   Unavailable backends are recorded as
                                                   skipped, never as passes.
          init            AI-drafted AGENTS.md docs for a workspace (grounded
                           repo brief, drafts path-verified). Dry run by
                           default; --write creates the files. Flags:
                             --root <path>      workspace (default: current dir)
                             --depth <n>        subdir depth (default: 0, root only)
                             --provider/--model route override
                             --write            create/refresh the files
                             --force            replace instead of merge
                             --deterministic    offline template, no model calls
          update          Self-update from GitHub Releases (checksum-verified, swaps
                           ~/.blazorly/app/current in place). Env:
                             BLAZORLY_INSTALL_BASE  install from a local dist/ folder
                             BLAZORLY_REPO          github repo (owner/name)
          up              Start remote host mode (--lan, --port N, --relay URL, --daemon)
                           and print a scannable pairing QR code.
          pair            Generate a 10-minute 6-digit pairing code & QR for Mobile/Desktop.
          login           Sign into a Blazorly Connect relay (--relay https://host) to sync
                           this machine across Desktop, Web & Mobile without port forwarding.
          service         Manage the persistent background daemon (install | uninstall |
                           start | stop | restart | status | logs).
          devices         List, approve (`approve <code>`), or revoke (`revoke <id>`) devices.
          status          Show host identity, daemon status, relay link & reachable URLs.
          relay           Run a self-hosted Blazorly Connect relay server (--port 5090).
          serve-stdio      Serve the JSON-RPC automation protocol on stdin/stdout                           (initialize, session/new, session/prompt, session/cancel,
                           shutdown; session.event + session.status notifications).
                           Flag:
                             --workspace <path>   default session workspace
          serve-acp        Serve the Agent Client Protocol (ACP) on stdin/stdout for
                           editors and SDK clients (initialize, session/new,
                           session/prompt, session/load, session/cancel,
                           session/set_config_option; session/update notifications,
                           session/request_permission in ask mode). Flags:
                             --workspace <path>     default session workspace
                             --permission <mode>    auto (default) or ask: route every
                                                    tool call to the client as a
                                                    session/request_permission prompt

        Provider keys resolve from ~/.blazorly/settings.json, then the provider's environment
        variable (DEEPSEEK_API_KEY / OPENAI_API_KEY / ANTHROPIC_API_KEY and per-provider
        equivalents like XAI_API_KEY / GEMINI_API_KEY).

        Exit codes (run): 0 completed · 2 error · 3 aborted · 1 harness failure.
        `blazorly --version` prints the build stamp.
        """);
    return 0;
}

static int Unknown(string command)
{
    Console.Error.WriteLine($"unknown command '{command}' — try `blazorly --help`");
    return 1;
}

static (HeadlessOptions Options, List<string> Positional) Parse(string[] args)
{
    var options = new HeadlessOptions();
    var positional = new List<string>();
    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--profile" when i + 1 < args.Length:
                options = options with { ProfilePath = args[++i] };
                break;
            case "--home" when i + 1 < args.Length:
                options = options with { HomeDirectory = args[++i] };
                break;
            case "--isolated-skills":
                options = options with { SkillRoots = [] };
                break;
            case "--evidence-dir" when i + 1 < args.Length:
                options = options with { EvidenceDirectory = args[++i] };
                break;
            case "--workspace" when i + 1 < args.Length:
                options = options with { WorkspacePath = args[++i] };
                break;
            case "--provider" when i + 1 < args.Length:
                options = options with { Provider = args[++i] };
                break;
            case "--model" when i + 1 < args.Length:
                options = options with { Model = args[++i] };
                break;
            case "--effort" when i + 1 < args.Length:
                options = options with { Effort = args[++i] };
                break;
            case "--resume" when i + 1 < args.Length:
                options = options with { ResumeSessionId = args[++i] };
                break;
            case "--timeout" when i + 1 < args.Length && int.TryParse(args[++i], out var seconds):
                options = options with { TimeoutSeconds = seconds };
                break;
            case "--permission" when i + 1 < args.Length:
                options = options with { Permission = args[++i] };
                break;
            case "--json":
                options = options with { Json = true };
                break;
            case "--quiet":
                options = options with { Quiet = true };
                break;
            default:
                positional.Add(args[i]);
                break;
        }
    }
    return (options, positional);
}

static async Task<int> RunAsync(string[] args)
{
    var (options, positional) = Parse(args);
    var job = string.Join(' ', positional);
    if (string.IsNullOrWhiteSpace(job))
    {
        Console.Error.WriteLine("usage: blazorly run \"job text\" [--workspace <path>] [--provider <p>] [--model <m>] [--resume <id>] [--timeout <s>] [--json] [--quiet]");
        return 1;
    }
    var result = await HeadlessRunner.RunAsync(options with { Job = job });
    if (result.Error is not null) Console.Error.WriteLine($"error: {result.Error}");
    return result.ExitCode;
}

static async Task<int> SessionsAsync(string[] args)
{
    if (args.Length > 0 && args[0] == "import")
        return await Blazorly.Harness.Cli.SessionCommands.ImportAsync(args[1..]);
    if (args.Length > 0 && args[0] == "seed")
        return await Blazorly.Harness.Cli.SessionSeeder.RunAsync(args[1..]);
    var (options, positional) = Parse(args);
    return await HeadlessRunner.ListSessionsAsync(options);
}

static async Task<int> EvalAsync(string[] args)
{
    if (args.Length > 0 && args[0] == "compare") return await HarnessingCommand.CompareAsync(args[1..]);
    if (args.Length > 0 && args[0] == "refine") return await HarnessingCommand.RefineAsync(args[1..]);
    var tasksDir = "eval/tasks";
    string? outDir = null;
    string? provider = null;
    string? model = null;
    string? sandbox = null;
    string? profile = null;
    var timeout = 0;
    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--profile" when i + 1 < args.Length:
                profile = args[++i];
                break;
            case "--tasks" when i + 1 < args.Length:
                tasksDir = args[++i];
                break;
            case "--out" when i + 1 < args.Length:
                outDir = args[++i];
                break;
            case "--provider" when i + 1 < args.Length:
                provider = args[++i];
                break;
            case "--model" when i + 1 < args.Length:
                model = args[++i];
                break;
            case "--timeout" when i + 1 < args.Length && int.TryParse(args[++i], out var seconds):
                timeout = seconds;
                break;
            case "--sandbox" when i + 1 < args.Length:
                sandbox = args[++i];
                break;
            default:
                Console.Error.WriteLine($"unknown eval flag '{args[i]}'");
                return 1;
        }
    }
    outDir ??= Path.Combine("eval", "results-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
    try
    {
        var summary = await EvalRunner.RunAsync(new EvalOptions
        {
            TasksDir = tasksDir,
            OutDir = outDir,
            Provider = provider,
            Model = model,
            ProfilePath = profile,
            DefaultTimeoutSeconds = timeout,
            Sandbox = EvalSandbox.ParseMatrix(sandbox),
        });
        if (summary.Skipped > 0)
            Console.Error.WriteLine($"eval: {summary.Skipped} row(s) skipped — see environment.json (a skip is a measurement gap, not a pass)");
        return summary.Failed == 0 ? 0 : 1;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"eval failed: {ex.Message}");
        return 1;
    }
}

static async Task<int> ServeStdioAsync(string[] args)
{
    var (options, _) = Parse(args);
    Console.Error.WriteLine("[blazorly] jsonrpc server on stdio; logs here");
    return await JsonRpcServer.RunAsync(
        new JsonRpcServerOptions { WorkspacePath = options.WorkspacePath },
        Console.In,
        Console.Out,
        Console.Error,
        CancellationToken.None);
}

static async Task<int> ServeAcpAsync(string[] args)
{
    var (options, _) = Parse(args);
    Console.Error.WriteLine("[blazorly] acp server on stdio; logs here");
    return await AcpServer.RunAsync(
        new AcpServerOptions
        {
            WorkspacePath = options.WorkspacePath,
            Permission = options.Permission ?? "auto",
        },
        Console.In,
        Console.Out,
        Console.Error,
        CancellationToken.None);
}
