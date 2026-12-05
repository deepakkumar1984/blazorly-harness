# Blazorly Harness — Mobile Companion App (Expo)

Native iOS & Android companion app (built with Expo + React Native + TypeScript, matching T3 Code's `apps/mobile` architecture) for controlling local and remote Blazorly Harness machines.

## Features

- **Blazorly Connect (Relay Sync):** Sign in once against your `blazorly relay` server to automatically sync and connect to all your machines through NAT with zero port-forwarding.
- **Direct / Tailscale QR Pairing:** Scan the QR code shown by `blazorly pair`, `blazorly up`, or **Settings → Sharing & Remote**, or pair with a 6-digit device approval code (`blazorly devices approve <code>`).
- **Chats & On-the-Go Approvals:** Real-time WebSocket streaming, prompt composer, and inline tool permission & question approval cards.
- **Remote Folders, Files & Git Diffs:** Browse remote directories (`/api/host.browse`) to open workspaces, view & edit workspace files, and inspect unified Git diffs.
- **Interactive PTY Terminal & Project Runs:** Live remote shell with mobile modifier keys (`Ctrl+C`, `Tab`, `Esc`, `Ctrl+D`, `Clear`) plus project command supervisor.
- **Remote Updates & Service Manager:** Check, install, and restart remote **Blazorly**, control the persistent `systemd`/`launchd` background daemon, update **Docker Compose / systemd / custom services**, and update agent CLIs (`claude`, `codex`, `gemini`).

## Quick Start

```bash
cd mobile
npm install
npm start          # Opens Expo Metro bundler (scan with Expo Go on iOS/Android)
npm run typecheck  # TypeScript verification
```
