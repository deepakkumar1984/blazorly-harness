# Blazorly Harness

An agentic coding harness — give it a task and it reads, writes, runs commands, searches the web, and orchestrates sub-agents to get it done. Serves a web UI you use from any browser, or runs headless for automation and CI.

Site: [Blazorly Harness](https://harness.blazorly.com/) — features, install, and guides.

> **🔒 Permission presets** control what the agent can touch:
> `full-access` (default) runs tools directly on your host; `workspace-write` confines writes
> to the session folder; `read-only` denies all mutations. Switch mid-session with
> `/permission <preset>`.

---

## ✨ Features

- **Chat web UI** — streaming agent turns, live tool cards, tasks, context usage, and delegated agents. The resizable Terminal / Run panel sits below the chat composer
- **Terminal UI (`blazorly tui`)** — a React/Ink terminal client sharing the web app's TypeScript API client and types, with the same model, task, agent, permission, approval and slash-command state. It opens in the current directory, skips the workspace sidebar, and uses `/new`, `/resume`, `/model`, `/tasks` and `/agents` inside the transcript
- **Change Receipts** — every coding task can carry a checkable acceptance contract. The runtime captures bash/file evidence automatically, binds it to the current workspace seal, and downgrades `proven` claims that cite missing, failed, or stale evidence. Open **Receipt** in a chat to see the proof, verify the submitted diff in a clean detached worktree, copy a PR-comment receipt, or export JSON/Markdown with `blazorly receipt <session-id> [--verify]`
- **Workspace checkpoints** — content-addressed snapshots of the whole workspace (not just Git) before and after turns. Compare, restore with an automatic safety checkpoint, or fork the chat from a completed-turn checkpoint
- **Earned playbooks** — verification commands that passed in receipts become reviewable proposals. Adoption requires a fresh gate run against the current tree; adopted playbooks are scoped to their workspace, injected into future prompt context, and revocable
- **Missions and a Needs-you inbox** — give a chat a stated objective and optional token, wall-clock, or estimated-cost budget. The harness stops the next model request at the limit. Pending questions, approvals, and paused missions from every active chat collect under **Needs you**
- **Model portfolio and cost per verified change** — optionally route explorer/worker subagents and context compaction to other models. Enter list prices in **Settings → Portfolio & cost** to see estimated cost and cost per receipt-proven change; unpriced usage is reported as unknown, never $0
- **Synchronized context compaction** — manual `/compact` and automatic threshold/overflow compaction share one per-session gate. While a summary is running, the next model step or tool call cannot start and new messages stay queued; `/compact` returns only after the durable summary lands
- **Plain-language answers** — answers lead with a short, plain result (**What happened**) that a non-technical reader can stop at, with exact files/tests/errors in a **Technical details** part below. Processes with three or more steps can include a Mermaid diagram, drawn as a picture in the chat (vendored, works offline). Pick plain-only or the full engineer report instead in **Settings → Answers** (`answerStyle` in `settings.json`); the choice applies to every workspace from the next message, no restart
- **Token saver (opt-in)** — four independent switches in **Settings → Token saver**, all off by default: built-in RTK-style tool-output filtering (git/search/listings/logs reshaped before the model reads them, file contents never touched, failures keep full errors, savings counted on the settings page), Caveman-style terse output (pauses the answer style while on), Ponytail-style minimal-code bias, and routing through an external [Headroom](https://github.com/chopratejas/headroom) proxy you run (`x-headroom-base-url` carries each route's real provider; the settings page can check the proxy answers). Prompt texts follow [Caveman](https://github.com/JuliusBrussee/caveman) (Apache-2.0) and [Ponytail](https://github.com/DietrichGebert/ponytail) (MIT)
- **Personal appearance** — twelve theme palettes or your device theme, ten accent presets or any custom colour, seven type pairs, a separate code font, four text sizes, four corner styles, reduced motion, six one-click looks, and optional CSS with a live preview. Open **Appearance** in the sidebar; preferences are saved in this browser and every bundled font works offline
- **Workspace navigation** — one sidebar with Chats / Files tabs, workspace switching, rename, and workspace-scoped search. Folders are registered explicitly; the harness installation is never added as a default workspace
- **Workspace deletion** — confirmation shows the local folder and session count, then stops owned work and permanently deletes the folder, chats, child sessions, and attachments
- **Open chats and files** — one tab strip with individual close buttons and Close all. Chat drafts, attachments, and file edits survive tab switches; closing a chat tab preserves its saved history. Close all offers save or discard for unsaved files
- **Workspace editor** — text editing with Ctrl+S / Cmd+S, unsaved-change prompts, automatic file refresh, and protection against overwriting external edits. Supports UTF-8 files up to 512 KB; syntax highlighting and IntelliSense are still pending
- **Run controls** — start and stop commands detected from package.json, plain Node entry points, .NET, Python, PHP, Go, Rust, and Make, including nested projects. Processes remain tracked across browser refreshes while the host runs; Windows job objects keep child processes under the host's control. The bash tool, interactive terminal, and shell hooks currently expect `/bin/bash`; native Windows shell support is pending
- **Multi-agent orchestration** — spawn sub-agents, build teams, fan out parallel swarms with review gates; children run inside the parent chat with live progress
- **Full workspace toolset** — bash, file read/write/edit, grep/glob, web search & fetch, LSP diagnostics, tmux awareness, session search, run_code, and any tool your MCP servers expose
- **Durable sessions** — every turn, chat, and tool call is saved; sessions survive app restarts, browser closes, and cold-resume of sub-agents days later
- **Harness profiles and refinement** — portable instruction/skill profiles, repeated eval comparisons, one bounded Propose–Probe–Compose round, and scoped lessons backed by execution evidence. See [commands and examples](eval/README.md)
- **Self-contained install, six platforms** — the release archive contains the `blazorly` launcher and its compiled Ink sidecar; no SDK, Docker, Node runtime, or browser is needed for Linux, macOS, and Windows on both x64 and arm64

---

## 🔎 Verify work, not just read the answer

Open a chat and switch to **Receipt**. The acceptance contract can be edited by you at any time; the agent can also set one with the `receipt` tool. As the turn runs, the harness records evidence from actual tool results (command, exit code, output excerpt, time, workspace seal). The agent cites evidence sequence numbers to attest each criterion. A claim turns green only when its evidence is fresh and passing for the current workspace state — editing the workspace after a test invalidates the proof.

**Verify clean** applies the uncommitted diff (staged, unstaged, and untracked files) to a detached `git worktree` of `HEAD` in a temporary directory and re-runs the captured verification commands there. It never uses the live workspace as the proving ground.

From the terminal:

```bash
blazorly receipt <session-id>                 # contract, status, captured checks
blazorly receipt <session-id> --markdown      # paste-ready PR comment receipt
blazorly receipt <session-id> --verify        # clean-worktree check; exit 1 on failure
```

The same **Receipt** view contains:

- **Workspace history** — turn-boundary snapshots. *Restore workspace* previews exactly which files will be overwritten, deleted, or added and takes a safety checkpoint first. *Fork chat* starts a new chat from that checkpoint.
- **Earned playbooks** — passed checks accumulate as proposed workspace rules. Nothing is applied on the model's word: *Adopt* runs the command now and only succeeds if it passes. Adopted playbooks appear in future system context for that workspace and can be revoked.
- **Mission** — objective plus token, wall-time, and (when every used model has a price) cost limits. Saving a budget restarts its window. Reaching a limit pauses the next request and puts the mission in **Needs you**.

---

## 📦 Install

Pick your platform — a single command, no prerequisites:

### Linux & macOS

```bash
curl -fsSL https://short.do/R971z- | bash
```

### Windows

```powershell
powershell -c "irm https://short.do/4Au6Nz | iex"
```

That puts `blazorly` on your PATH. Run it again to upgrade to the latest release — it verifies the checksum and atomically swaps the binary.

**What you get:** the self-contained `blazorly` launcher plus `blazorly-tui`, its compiled Ink terminal sidecar. Data lives in `~/.blazorly` (Windows: `%USERPROFILE%\.blazorly`), or the directory specified by `BLAZORLY_HOME`. No Docker, no Python, no .NET SDK, and no Node runtime.

---

## 🚀 Quick start

```bash
blazorly                            # starts the web UI at http://localhost:5080
```

Open the browser. A fresh installation has no provider, model, workspace, or session configured. In **Settings → Providers**, add your provider and key, then use **Discover** or enter model IDs. Settings are written to `<home>/settings.json` when you save. The page displays the actual path.

For example, to configure an OpenAI route explicitly, create `settings.json` with your model ID and key:

```json
{
  "provider": "openai",
  "model": "your-model-id",
  "apiKey": "your-api-key"
}
```

Works with DeepSeek, OpenAI, Anthropic, xAI, Ollama, LM Studio, and OpenAI-compatible endpoints (custom routes in Settings → Providers). Model pickers list only discovered or manually configured IDs. The built-in catalog supplies metadata for those IDs; it does not establish account access or server availability.

Removing a provider removes its route and clears the default selection if necessary. Deleting the harness home resets its saved configuration, workspace registrations, and session data; workspace folders stored elsewhere remain on disk. Browser appearance preferences are stored separately in the browser.

The [startup and behavior audit](audits/2026-09-25-startup-integrity.md) records the fixes and verification limits.

For a gateway that serves the Responses API, choose **OpenAI Responses** as its API type in **Settings → Providers**. Automatic OpenAI-compatible routes also use Responses for GPT-5 and GPT-6 models, including OpenAI-prefixed ids such as `openai/gpt-6-astra`. Other provider-prefixed ids (`az/…`, `azure/…`, `cf/…`) stay on Chat Completions because that prefix selects a gateway route, not a wire protocol; choose **OpenAI Responses** explicitly if the route really serves it.

Personalize the UI in **Settings → Appearance**. Palette, accent, type, text size, corner style and motion changes save automatically; custom CSS uses **Apply CSS** and can be disabled without losing your code. **Reset appearance** restores defaults. If a custom style hides the controls, open `/settings?tab=appearance&reset-appearance=1` on your running instance to reset them.

The appearance system is built on a token layer (`wwwroot/appearance.css`) whose variable names are the ones custom CSS already uses — `--bg`, `--bg-raised`, `--bg-overlay`, `--text`, `--text-dim`, `--text-faint`, `--border`, `--border-strong`, `--accent`, `--accent-contrast`, `--danger`, `--success`, `--warn`, `--radius`, `--shadow-1`… — so a stylesheet written for an earlier version keeps working. Every corner derives from `--radius` (Sharp / Soft / Round / Bubbly) and every type size is in `rem`, so one text-size choice scales the whole interface. Preferences saved by an earlier version are migrated on load: old palettes and fonts map to their nearest current choice, and a saved accent colour is kept exactly as picked.

```
blazorly run "summarize this repo"      # headless task (current directory becomes the workspace)
blazorly --version                       # build stamp
```

### ⌨️ Terminal UI

For an interactive session that stays in the terminal:

```bash
blazorly tui                              # new session in the current directory
blazorly tui --continue                   # resume the newest session here
blazorly tui --resume <session-id>        # resume a specific session
blazorly tui --model openai/gpt-5         # switch before the first turn
```

To run it from source in **any** folder, use the absolute path to the CLI project.
The folder you are currently in becomes the workspace:

```bash
# One-time in the checkout (Node 22+ and Bun are needed for source runs)
(cd /absolute/path/to/blazorly-harness/src/Blazorly.Harness.App && npm ci && npm run tui:build)

cd /path/to/your/project
dotnet run --project /absolute/path/to/blazorly-harness/src/Blazorly.Harness.Cli -- tui

# Resume from another folder too
dotnet run --project /absolute/path/to/blazorly-harness/src/Blazorly.Harness.Cli -- tui --continue
```

The current directory is registered as the workspace — there is no workspace picker or
left sidebar. Everything session-scoped is a command you can type:

| Command | What it does |
|---|---|
| `/new` | Start a new session in this workspace |
| `/resume` (or `/sessions`) | Pick a saved session in this workspace; `/resume <id>` works too |
| `/model` | Pick a configured model; `/model <provider>/<model>` switches directly |
| `/permission` / `/effort` | Pick a preset or reasoning level for this session |
| `/tasks` / `/agents` | Open the task list or delegated-agent list; `Enter` on an agent opens its child session |
| `/status` | Session status, context pressure, usage, queue and stats |
| `/pending` | Answer a pending approval or agent question |
| `/stop` | Stop the running turn |
| `/compact`, `/plan`, `/goal`, `/review`, `/security-audit`, `/<skill>` | The same harness commands and installed skills as the web UI |

Keys: `Enter` sends (and toggles the selected transcript card), `Ctrl+J` inserts a newline,
`Tab` completes slash commands and — with an empty composer — selects the latest thought or
tool card (`Tab`/`Shift+Tab` or `↑/↓` cycle cards, `Esc` returns to the composer), and `↑/↓`
moves through menus/history/pickers. `PgUp/PgDn`, `Shift+↑/↓`, or the mouse wheel scrolls
the transcript (`End` jumps back to the latest; the footer shows how many lines back you are).
`Ctrl+C` stops a turn (then clears input; twice exits), `Ctrl+O` expands or collapses all
thought-process blocks (`/thinking` does the same), and `Esc` closes an overlay. The inline menu appears as you type `/`;
use `/help` inside the TUI for the full command and key reference.
Thought blocks and tool calls stay compact like the web app's cards: a thought shows its
duration and a tool shows its name, summary, first result line and duration. Raw output is
not dumped into the transcript; select a card with `Tab` and press `Enter` to expand it.
Streaming thoughts keep a one-line header instead of growing or collapsing the transcript.
Long server commands such as `/compact` continue in the background: the header and
composer animate with `Running /compact…`, scrolling and `/help`/`/tasks`/`/agents`/`/status`
stay available, and the result appears when summarizing finishes.
Long restored sessions are virtualized to the visible rows, so typing and paging through
history stay responsive even when the transcript contains thousands of lines.
The embedded host lists saved sessions from persistence metadata and opens only the one you
choose — it does not preload every session's event log into memory at startup.

`blazorly tui` is an [Ink](https://github.com/vadimdemedes/ink) (React for terminals)
application. It imports the same session/model/workspace/interaction methods from
`src/Blazorly.Harness.App/src/api/core-client.ts` and the same TypeScript DTOs used by the
web app; the web client spreads that shared core client into its existing `api` object.
Ink cannot render DOM or Tailwind CSS, so the view layer lives separately in
`src/Blazorly.Harness.App/tui` as terminal React components — the same split used by
Claude Code-style TUIs. There is no second hand-written C# client.

Release installs run a compiled `blazorly-tui` sidecar, so end users do not need Node.
From a source checkout, Bun compiles or runs that sidecar after `npm ci`. The launcher
starts an ephemeral loopback host and passes its URL to Ink. `--url <url>` attaches to an
already-running host (add `--token` for a non-loopback host); `--workspace <path>` overrides
the directory. See `blazorly tui --help` for all flags.

### 🖥️ Desktop app

The same engine in a native window — tray, menu bar, `blazorly://` links, and a
branded startup screen. It attaches to an engine that is already running, or
starts and stops its own. Tagged releases publish a macOS build with the engine
bundled; install it with:

```bash
curl -fsSL https://short.do/MnM5gG | bash
```

Or run it from source:

```bash
cd desktop && npm install && npm start
```

See [desktop/README.md](desktop/README.md) for flags, packaging, and
[desktop/docs/architecture.md](desktop/docs/architecture.md) for the design.

---

## ⚙️ Essential configuration

| Setting | Default | What it does |
|---|---|---|
| `provider` / `model` | Unconfigured | Your explicitly selected LLM route |
| `apiKey` | — | API key, or that provider's own environment variable |
| `sandboxMode` | `full-access` | Tool sandbox: `full-access`, `workspace-write`, or `read-only` |
| `answerStyle` | `layered` | How answers are written: `layered` (plain result first, technical details below), `simple` (plain only), or `technical` (engineer report). Set it in **Settings → Answers** |
| `tokenSaverToolOutput` | `false` | RTK-style built-in filtering of tool output (git status/log/diff, grouped search, listings, repetitive logs) before the model reads it. **Settings → Token saver** |
| `tokenSaverTerseOutput` | `false` | Caveman-style terse answers; pauses `answerStyle` while on |
| `tokenSaverMinimalCode` | `false` | Ponytail-style minimal-code bias (YAGNI, reuse, stdlib first) |
| `tokenSaverHeadroom` / `tokenSaverHeadroomUrl` | `false` / `http://localhost:8787` | Route model requests through a Headroom proxy you install and run; the real provider URL travels in the `x-headroom-base-url` header |
| `contextWindowTokens` | `262144` | Fallback compaction/context window when API/catalog metadata is absent |

Saved keys take precedence over the provider's own environment variable (for example `OPENAI_API_KEY` for OpenAI and `DEEPSEEK_API_KEY` for DeepSeek). Custom gateways use their saved key or explicitly named `apiKeyEnv`. An environment key authenticates an explicitly configured route; it does not add a provider automatically.

Everything else (feature toggles, retry policy, custom providers) is on the Settings page and in `settings.json`. MCP servers live in **Settings → MCP servers**, `<home>/mcp.json` (global), `<workspace>/.blazorly/mcp.json` (per-project), `blazorly mcp`, or `/mcp` inside a chat. Enable features by name and disable plugins you don't need:

```json
{
  "enableTeams": true,
  "disabledPlugins": ["terminals", "lsp"]
}
```

### MCP servers (Model Context Protocol)

Connect external tools — local servers run as child processes (`npx`, `uvx`, `python3`, …) over stdio, remote servers over Streamable HTTP or SSE. Changes apply **live without restarting** Blazorly.

- **Settings → MCP servers** — quick-add presets (Filesystem, Fetch, GitHub, Playwright, Postgres, Context7, Linear, Sentry), a simple form for command/arguments/env or URL/headers, JSON import for Claude/Codex `{"mcpServers": {...}}` blocks, **Test connection** before saving, per-server on/off switches, reconnect, and logs. Add servers at **Global** scope (`~/.blazorly/mcp.json`, all workspaces) or **Project** scope (`<workspace>/.blazorly/mcp.json`, that workspace only; a same-named project server overrides the global one inside that project).
- **Remote auth** — choose **None**, **Bearer token** (saved token, `${ENV_VAR}` reference, or saved credential name), or **OAuth** for browser sign-in (Linear, Sentry, ElevenLabs, etc.). OAuth providers that do not support dynamic client registration (ElevenLabs hosted MCP) use Blazorly's published [Client ID Metadata Document](https://harness.blazorly.com/oauth/mcp-client.json) and the stable loopback redirects listed there. ElevenLabs' hosted MCP accepts only OAuth — an ElevenLabs API key does not work as a Bearer token. OAuth tokens are cached privately under `~/.blazorly/mcp-oauth/` (`0600`); if the browser runs on another machine, paste the redirect URL back into the sign-in card (an interactive sign-in stays valid for 5 minutes). Background reconnects never open a browser or create extra sign-in cards — only **Sign in** starts a flow. Set `BLAZORLY_MCP_NO_BROWSER=1` on headless hosts to keep the server from launching a browser automatically; the card still shows the authorization URL.
- **CLI** — manage servers from the terminal (`blazorly mcp --help` lists every flag):
  ```bash
  blazorly mcp add filesystem -- npx -y @modelcontextprotocol/server-filesystem ~/code
  blazorly mcp add context7 --url https://mcp.context7.com/mcp
  blazorly mcp add linear --url https://mcp.linear.app/mcp --auth oauth
  blazorly mcp list                  # live status and tool counts
  blazorly mcp disable context7      # stops it immediately; mcp enable turns it back on
  blazorly mcp test context7         # connect without saving and print discovered tools
  blazorly mcp remove filesystem
  ```
- **In chat** — run `/mcp` to list configured servers and their status, or `/mcp enable|disable|restart <name>`.
- **Tool discovery & safety** — MCP tools are named `mcp__<server>__<tool>`. By default they load on demand via `tool_search` + `tool_invoke` so large servers do not bloat the tool prefix (turn off **Defer loading** per server if you prefer direct wire tools). `readOnlyHint` marks tools safe for parallel execution; in `read-only` permission mode, non-read-only MCP tools ask for confirmation, and plan mode blocks non-read-only MCP tools until the plan is approved. Set a server's **Tool approval** to *Always ask* to confirm every call. Tools can still be filtered per workspace or in **Settings → Capabilities**.

### Code graph (`code_graph` and `/graph`)

Built-in multi-language code intelligence powered by a local [CodeGraph](https://github.com/colbymchenry/codegraph) sidecar (MIT license). It indexes TypeScript/JavaScript/TSX, Python, PHP, C#, Go, Rust, Java, Kotlin, C/C++, Ruby, Swift and ~20 other languages with tree-sitter + a Rust parsing kernel — functions, classes, calls, inheritance, instantiation, imports and HTTP routes.

- **Agent tool (`code_graph`)** — enabled by default (`enableCodeGraph: true`). `operation: "explore"` is the primary call (symbol/file names or a short question in `query`; returns verbatim current source of relevant symbols plus call paths and blast radius in one call). Also `callers`, `callees`, `impact`, `search`, `node` (symbol body or file read), `files`, and `status`. The first query auto-builds the index; CodeGraph's file watcher keeps it synced as files change.
- **Visual explorer (`/graph`)** — click **Code graph** in the sidebar footer. A WebGL 3D scene (with optional 2D view) provides orbit/zoom, animated dependency direction, automatic camera framing, and connection highlighting or isolation. Use **⌘/Ctrl+K** or **/** for symbol search, arrow keys to navigate results, and arrow keys on the scene to select nodes (**Enter** expands, **F** fits). Includes Packages → Modules → Symbols drill-down, bounded caller/callee/member subgraphs, edge-kind/depth/direction controls, a multi-framework Routes list, and a source inspector with Open in editor; on phones the inspector opens as a bottom sheet. If your `defaultEnabledTools` is an explicit list, switch `code_graph` on in **Settings → Capabilities → Files & code** (applies immediately) or per workspace in **Agent setup**.
- **Self-contained sidecar** — on first use (or in a background warm-up when enabled at boot) Blazorly downloads the official pinned CodeGraph release (`codegraph-darwin-arm64`, `darwin-x64`, `linux-x64`, `linux-arm64`, `win32-x64`, `win32-arm64`) into `~/.blazorly/tools/codegraph/<version>/`, verifies its SHA-256 against the release `SHA256SUMS`, and runs the bundled Node + Rust kernel + WASM grammars — no system Node.js or build step required. MCP runs direct-mode (`CODEGRAPH_NO_DAEMON=1`, `--no-telemetry`) as a child process owned by Blazorly, so it leaves no detached daemons behind. You do not need to run `codegraph install`, and it never edits `CLAUDE.md`, `.mcp.json` or `.gitignore`.
- **Privacy & repo hygiene** — every child process is forced to `CODEGRAPH_TELEMETRY=0` and `DO_NOT_TRACK=1` (CodeGraph's own default is opt-out). Indexes live in `<workspace>/.codegraph/` with CodeGraph's self-contained `.gitignore` (`init -y --local-only`), so `git status` stays clean. The workspace folder must be writable. UI layout positions are stored separately in `~/.blazorly/codegraph/ui-positions.db`, never inside CodeGraph's database.
- **Overrides** — `codeGraphAutoInstall: false` (or `BLAZORLY_CODEGRAPH_AUTOINSTALL=0`) disables downloads; `codeGraphCommand` / `BLAZORLY_CODEGRAPH` points at your own `codegraph` executable; `BLAZORLY_CODEGRAPH_VERSION` and `BLAZORLY_CODEGRAPH_DOWNLOAD_BASE` (HTTP base URL or local release directory containing `v<version>/SHA256SUMS`) override source. For compiler-exact C#/LSP definitions, references and diagnostics, use the `lsp` tool alongside the graph (tree-sitter is static analysis, not a full type checker). Disabling **Code graph** in Settings → Capabilities stops both the tool and `/graph` indexing on next restart (or after toggling in Capabilities).

---

## 🎯 Skills

Skills are reusable instruction packs the model loads when your task matches. Drop a `SKILL.md` folder into any of these — the harness scans **all four** (earlier rows win name collisions, so project skills override global ones):

| Location | Scope |
|---|---|
| `<workspace>/.blazorly/skills/` | this project only, harness-native |
| `<workspace>/.agents/skills/` | this project only, shared convention |
| `~/.blazorly/skills/` | global, harness-native |
| `~/.agents/skills/` | global, the shared convention other agent tools read — one collection serves them all |

Each skill is a folder with a `SKILL.md`: `name` + `description` frontmatter, markdown body with the instructions. The system prompt lists every skill's name and short description (cached until skill files change), so the model picks by exact name and calls `skill` with `name` — no blind keyword guessing. Keyword `skill` search (`query`) is still available and ranks partial matches. Loading a skill returns its markdown body (frontmatter stripped) plus its **base directory** (`dir` / `<skill-base-dir>`), so relative `reference/...` files and scripts resolve immediately without the model running `find` across your home directory. You can also invoke an installed skill directly by starting a chat message with its name, for example `/impeccable audit the interface`; the slash menu lists installed skills (including the session's workspace skills) beside the built-in commands. The harness appends that skill's instructions to the same step deterministically — the model does not have to call the `skill` tool first. Explicit `SkillRoots` overrides (such as `--isolated-skills` in evals) disable workspace skill roots.

## 🤖 Multi-agent & delegation

Blazorly runs sub-agents — each with its own session, provider, and workspace — behind these surfaces:

- **`subagent`** — start, message, list, or interrupt child agents (`role`: `worker`, `explorer` read-only, or `reviewer` independent once-per-session verdict); background children cold-resume later
- **`swarm` & `workflow` & `review`** *(opt-in in Settings → Capabilities)* — structured multi-step orchestration routines
- **Teams** *(opt-in)* — `team` (`spawn`, `list`, `send`, `interrupt`, `wait`) and `team_task` shared board; batch sends to run teammates in parallel

**Delegation runs inside one chat.** Sub-agent sessions don't clutter your sidebar. The **Agents panel** (beside the task list) shows live status per worker — pulsing while running, a checkmark when done, each row links to the child session for full inspection. Interactive-only tools (`ask_user_question`, `exit_plan_mode`) are hidden from delegated children so they never hang waiting for you.

The system prompt reserves delegation for genuinely large or parallelizable work — a file edit or quick lookup stays inline with the lead.

---

## 🔧 Build from source

Requires .NET SDK 11.0. The terminal UI also needs Node 22+ and Bun to build its Ink
sidecar. Linux needs `cc`/`gcc` for the Landlock sandbox helper (auto-compiled on first use);
macOS and Windows build and run fine without it — the confining presets just can't jail
`bash`/`run_code` there.

```bash
git clone https://github.com/deepakkumar1984/blazorly-harness.git
cd blazorly-harness
dotnet build Blazorly.Harness.slnx
dotnet test

dotnet run --project src/Blazorly.Harness              # API + UI at http://localhost:5080
dotnet run --project src/Blazorly.Harness.Cli -- run "hello"
```

For the terminal UI, build the React/Ink sidecar once and run it from any folder:

```bash
(cd src/Blazorly.Harness.App && npm ci && npm run tui:build)
dotnet run --project src/Blazorly.Harness.Cli -- tui
```

With Bun installed, the launcher also has a source-run fallback that executes the Ink
entry point directly after `npm ci`. Run the Ink tests with
`(cd src/Blazorly.Harness.App && bun test tui)` and the typecheck with
`(cd src/Blazorly.Harness.App && npm run tui:typecheck)`.

Browser appearance logic also has dependency-free JavaScript tests: `node --test tests/web/appearance.test.mjs` (Node.js 18+).

---

## 📄 License

MIT — see [LICENSE](LICENSE).
