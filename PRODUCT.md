# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

Developers and technical teams who run coding agents on their own machines. They need an agent that can finish real work in a workspace, show evidence for what it changed, and let them take control without losing the session. Some work from the browser UI, some from the macOS desktop app, and some from the CLI or CI.

## Product Purpose

Blazorly is a local agentic coding harness: a self-contained runtime that turns a prompt into file edits, commands, searches, and verified work. It owns the loop, tools, durable session log, permissions, and stop control. You bring the model route and API key. It is MIT licensed, open source, and has no hosted control plane.

## Positioning

**Proof, not promises.** Blazorly is built around verifiable autonomy: work should be checkable, reversible, and measured by what it actually proved. Change Receipts bind claims to runtime-captured evidence and a workspace seal; checkpoints make the workspace state reversible; earned playbooks turn a passing check into a gated workspace rule; missions enforce token, time, and cost budgets; and the portfolio reports cost per receipt-proven change.

This is not another chat wrapper. The harness controls the whole loop and records the consequences, while the model remains replaceable and the workspace remains yours.

## Operating Context

- The primary interactive surface is the browser UI at `localhost:5080`, with a native macOS desktop shell as the desktop counterpart.
- The CLI covers Linux, macOS, and Windows on x64 and arm64; the desktop app is currently macOS Apple Silicon only.
- The CLI also runs headlessly for CI and serves ACP and JSON-RPC for editors and automation.
- Providers include DeepSeek, OpenAI, Anthropic, xAI, Ollama, LM Studio, and custom OpenAI-compatible routes. Keys and session data stay on the operator's machine.
- Permission presets are `full-access`, `workspace-write`, and `read-only`; Linux adds a Landlock helper for confined command execution.
- A session is a workspace-scoped agent with durable history, live tool activity, checkpoints, and optional sub-agents.

## Capabilities and Constraints

- **Change Receipts** — editable acceptance contracts, runtime-captured evidence (bash, run_code, write, edit), evidence-gated criterion status, clean-worktree verification, and Markdown/JSON export via UI or CLI.
- **Workspace checkpoints** — automatic before/after-turn snapshots, previews, restore with a safety checkpoint, and chat forking from a completed-turn checkpoint. Restoration refuses while an agent is running.
- **Earned playbooks** — verification commands that passed in receipts become workspace-scoped proposals; adoption requires a fresh passing gate run; adopted playbooks are injected into future system context and can be revoked.
- **Missions, budgets, and the Needs-you inbox** — an objective plus token, wall-time, and estimated-cost budgets. Budget exhaustion durably pauses the mission and appears in the inbox with pending questions and approvals.
- **Model portfolio and cost per verified change** — optional routing for explorer/worker subagents and compaction; an explicit price table; cost is reported only when complete and a change is receipt-proven. Unpriced usage stays unknown rather than becoming $0.
- **Synchronized context compaction** — manual `/compact`, threshold compaction, and overflow recovery share one per-session gate. The next turn or tool call waits; queued messages stay queued.
- **Goal tool** — optional long-running session objectives with continuation rounds, pause/resume/complete/block, and partial updates that preserve prior fields.
- **Existing harness** — chat-first UI, trajectory view, durable sessions, live tool cards, sub-agents/swarms/teams, skills, permissions, MCP, headless runs, and restart-safe history.

V1 limits that must stay honest: clean verification needs a Git repository and a captured check command; playbook adoption runs one verification command, not a full eval suite; portfolio role routing covers explorer, worker, and compaction only; the native desktop app is macOS Apple Silicon only.

## Brand Commitments

- Name: Blazorly (the desktop product appears as Blazorly Harness).
- Open-source MIT license; no hosted account or control plane.
- Local ownership: the user's machine, keys, workspace, and logs.
- Evidence over slogans: claims should be attributable to the repository, tests, or release artifacts. Do not invent customers, testimonials, benchmarks, or availability.

## Evidence on Hand

- Current product screenshots in `website/static/img/ui-*.webp` and the demo in `website/static/video/`.
- The shipped feature set and release narrative in `release-notes/v0.27.0.md`, `release-notes/v0.27.1.md`, `release-notes/v0.28.0.md`, `release-notes/v0.29.0.md`, `release-notes/v0.29.1.md`, `release-notes/v0.30.0.md`, `release-notes/v0.31.0.md`, `release-notes/v0.31.1.md`, and `release-notes/v0.31.2.md`.
- The public repository at `github.com/deepakkumar1984/blazorly-harness`, including tests, installer scripts, and desktop packaging docs.
- Live release `v0.31.2` with platform archives, checksums, installers, and macOS desktop `.dmg`/`.zip`.
- No customer testimonials, case studies, pricing, or independent benchmarks exist. Do not fabricate them.

## Product Principles

1. **The artifact proves the work.** A confident answer is not evidence. Claims should carry captured evidence, and stale evidence should lose its status.
2. **Every consequential action should be reversible or refuse to proceed.** Checkpoint before restoring, gate before adopting a rule, pause before spending past a budget.
3. **The user keeps control.** Local files, local keys, visible tools, explicit permissions, and an honest stop button are part of the product, not enterprise add-ons.
4. **Limits are stated, not hidden.** Unknown cost stays unknown; unsupported platforms are named; failed gates remain failed.
5. **The harness is the differentiator.** The model is replaceable; the loop, evidence, durability, and user control are the product.
