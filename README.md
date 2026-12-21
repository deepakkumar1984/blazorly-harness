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
- **Single binary, six platforms** — self-contained install (no SDK, no Docker) for Linux, macOS, and Windows on both x64 and arm64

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

**What you get:** a self-contained `blazorly` binary. Data lives in `~/.blazorly` (Windows: `%USERPROFILE%\.blazorly`), or the directory specified by `BLAZORLY_HOME`. No Docker, no Python, no .NET SDK.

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

Everything else (feature toggles, retry policy, MCP servers, custom providers) is on the Settings page and in `settings.json`. Enable features by name and disable plugins you don't need:

```json
{
  "enableTeams": true,
  "disabledPlugins": ["terminals", "lsp"]
}
```

---

## 🎯 Skills

Skills are reusable instruction packs the model loads when your task matches. Drop a `SKILL.md` folder into any of these — the harness scans **all three**:

| Location | Scope |
|---|---|
| `~/.blazorly/skills/` | global, harness-native (wins name collisions) |
| `~/.agents/skills/` | the shared convention other agent tools read — one collection serves them all |
| `<workspace>/.blazorly/skills/` | this project only |

Each skill is a folder with a `SKILL.md`: `name` + `description` frontmatter, markdown body with the instructions. The system prompt carries only the installed count — never the catalog — so prompt size stays flat as skills grow. When your brief matches one, the model calls `skill` with `query` keywords to discover matches, then `skill` with `name` to load the body, and follows the loaded instructions. You can also invoke an installed skill directly by starting a chat message with its name, for example `/impeccable audit the interface`; the slash menu lists installed skills beside the built-in commands. The harness appends that skill's instructions to the same step deterministically — the model does not have to call the `skill` tool first.

## 🤖 Multi-agent & delegation

Blazorly runs sub-agents — each with its own session, provider, and workspace — behind these surfaces:

- **`subagent`** — start, message, list, or interrupt child agents (`role`: `worker`, `explorer` read-only, or `reviewer` independent once-per-session verdict); background children cold-resume later
- **`swarm` & `workflow` & `review`** *(opt-in in Settings → Capabilities)* — structured multi-step orchestration routines
- **Teams** *(opt-in)* — `team` (`spawn`, `list`, `send`, `interrupt`, `wait`) and `team_task` shared board; batch sends to run teammates in parallel

**Delegation runs inside one chat.** Sub-agent sessions don't clutter your sidebar. The **Agents panel** (beside the task list) shows live status per worker — pulsing while running, a checkmark when done, each row links to the child session for full inspection. Interactive-only tools (`ask_user_question`, `exit_plan_mode`) are hidden from delegated children so they never hang waiting for you.

The system prompt reserves delegation for genuinely large or parallelizable work — a file edit or quick lookup stays inline with the lead.

---

## 🔧 Build from source

Requires .NET SDK 10.0. Linux needs `cc`/`gcc` for the Landlock sandbox helper (auto-compiled on first use); macOS and Windows build and run fine without it — the confining presets just can't jail `bash`/`run_code` there.

```bash
git clone https://github.com/deepakkumar1984/blazorly-harness.git
cd blazorly-harness
dotnet build Blazorly.Harness.slnx
dotnet test

dotnet run --project src/Blazorly.Harness              # API + UI at http://localhost:5080
dotnet run --project src/Blazorly.Harness.Cli -- run "hello"
```

Browser appearance logic also has dependency-free JavaScript tests: `node --test tests/web/appearance.test.mjs` (Node.js 18+).

---

## 📄 License

MIT — see [LICENSE](LICENSE).
