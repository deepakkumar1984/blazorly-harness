// Hydrate PATH for macOS/Linux GUI launches.
//
// Packaged Electron apps launched from Finder, Dock, or Spotlight inherit only
// minimal OS directories (/usr/bin:/bin:/usr/sbin:/sbin), which hides npm, node,
// dotnet, Homebrew, bun, cargo, nvm, etc. from the spawned blazorly engine.

import { spawn } from 'node:child_process';
import fs from 'node:fs';
import { homedir } from 'node:os';
import path from 'node:path';

const MARKER_START = '__BLAZORLY_PATH_BEGIN__';
const MARKER_END = '__BLAZORLY_PATH_END__';

const POSIX_PROBE_SCRIPT =
  "printf '%s%s%s%s%s' '__BLAZORLY_' 'PATH_BEGIN__' \"$PATH\" '__BLAZORLY_' 'PATH_END__'";

const FISH_PROBE_SCRIPT =
  "printf '%s%s%s%s%s' '__BLAZORLY_' 'PATH_BEGIN__' (string join : $PATH) '__BLAZORLY_' 'PATH_END__'";

const MINIMAL_SYSTEM_DIRS = new Set([
  '/usr/bin',
  '/bin',
  '/usr/sbin',
  '/sbin',
  '/System/Cryptexes/App/usr/bin',
  '/Library/Apple/usr/bin',
]);

const SUPPORTED_POSIX_SHELLS = new Set(['zsh', 'bash', 'sh', 'dash', 'ksh', 'mksh', 'ash']);

function normalizeEntry(raw, home) {
  let entry = (raw ?? '').trim();
  if (!entry) return '';
  if (home) {
    if (entry === '~') entry = home;
    else if (entry.startsWith('~/')) entry = path.join(home, entry.slice(2));
  }
  if (entry.length > 1) entry = entry.replace(/\/+$/, '');
  return entry;
}

function splitAndNormalize(raw, home) {
  if (!raw) return [];
  return String(raw)
    .split(path.delimiter)
    .map((part) => normalizeEntry(part, home))
    .filter(Boolean);
}

export function isMinimalSystemPath(pathValue, home = process.env.HOME || homedir()) {
  const entries = splitAndNormalize(pathValue, home);
  return entries.length === 0 || entries.every((dir) => MINIMAL_SYSTEM_DIRS.has(dir));
}

export function extractMarkedPath(output) {
  if (!output) return null;
  const end = output.lastIndexOf(MARKER_END);
  if (end < 0) return null;
  const start = output.lastIndexOf(MARKER_START, end);
  if (start < 0) return null;
  const value = output
    .slice(start + MARKER_START.length, end)
    .replace(/[\r\n]/g, '')
    .trim();
  if (!value || value.includes('\0')) return null;
  return value;
}

export function mergePaths(currentPath, shellPath, fallbackDirs = [], home = process.env.HOME || homedir()) {
  const currentEntries = splitAndNormalize(currentPath, home);
  const shellEntries = splitAndNormalize(shellPath, home);
  const fallbackEntries = fallbackDirs.flatMap((d) => splitAndNormalize(d, home));

  const minimal = currentEntries.length === 0 || currentEntries.every((dir) => MINIMAL_SYSTEM_DIRS.has(dir));
  const ordered = minimal
    ? [...shellEntries, ...fallbackEntries, ...currentEntries]
    : [...currentEntries, ...shellEntries, ...fallbackEntries];

  const seen = new Set();
  const merged = [];
  for (const entry of ordered) {
    if (entry && !seen.has(entry)) {
      seen.add(entry);
      merged.push(entry);
    }
  }
  return merged.join(path.delimiter);
}

function resolveUserShell() {
  const envShell = (process.env.SHELL ?? '').trim();
  if (envShell && path.isAbsolute(envShell) && fs.existsSync(envShell)) {
    const base = path.basename(envShell);
    if (SUPPORTED_POSIX_SHELLS.has(base) || base === 'fish') return envShell;
  }
  const candidates = process.platform === 'darwin'
    ? ['/bin/zsh', '/bin/bash', '/bin/sh']
    : ['/bin/bash', '/bin/zsh', '/bin/sh'];
  return candidates.find((candidate) => fs.existsSync(candidate)) ?? null;
}

function runShellProbe(shell, args, timeoutMs) {
  return new Promise((resolve) => {
    let settled = false;
    let stdout = '';
    const finish = (value) => {
      if (settled) return;
      settled = true;
      resolve(value);
    };

    let child;
    try {
      child = spawn(shell, args, {
        stdio: ['ignore', 'pipe', 'ignore'],
        detached: true,
        env: {
          ...process.env,
          DISABLE_AUTO_UPDATE: 'true',
          ZSH_DISABLE_COMPFIX: 'true',
        },
      });
    } catch {
      finish(null);
      return;
    }

    const timer = setTimeout(() => {
      try {
        process.kill(-child.pid, 'SIGKILL');
      } catch {
        try { child.kill('SIGKILL'); } catch { /* ignore */ }
      }
      finish(null);
    }, timeoutMs);
    timer.unref();

    child.stdout?.on('data', (chunk) => {
      stdout += chunk.toString('utf8');
    });
    child.once('error', () => {
      clearTimeout(timer);
      finish(null);
    });
    child.once('close', () => {
      clearTimeout(timer);
      finish(extractMarkedPath(stdout));
    });
  });
}

function readPathsFile(filePath, target) {
  try {
    if (!fs.existsSync(filePath)) return;
    for (const raw of fs.readFileSync(filePath, 'utf8').split(/\r?\n/)) {
      const line = raw.trim();
      if (line && !line.startsWith('#')) target.push(line);
    }
  } catch {
    // ignore unreadable files
  }
}

function findLatestNvmNodeBin(home) {
  try {
    const versionsDir = path.join(home, '.nvm', 'versions', 'node');
    if (!fs.existsSync(versionsDir)) return null;
    const dirs = fs.readdirSync(versionsDir, { withFileTypes: true })
      .filter((d) => d.isDirectory())
      .map((d) => d.name)
      .filter((name) => fs.existsSync(path.join(versionsDir, name, 'bin')));
    if (dirs.length === 0) return null;
    dirs.sort((a, b) => {
      const pa = a.replace(/^v/i, '').split('.').map(Number);
      const pb = b.replace(/^v/i, '').split('.').map(Number);
      for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
        const diff = (pb[i] || 0) - (pa[i] || 0);
        if (diff !== 0 && !Number.isNaN(diff)) return diff;
      }
      return b.localeCompare(a);
    });
    return path.join(versionsDir, dirs[0], 'bin');
  } catch {
    return null;
  }
}

function discoverFallbackDirectories(home) {
  const candidates = [
    '/opt/homebrew/bin',
    '/opt/homebrew/sbin',
    '/usr/local/bin',
    '/usr/local/sbin',
    '/usr/local/share/dotnet',
    '/usr/local/go/bin',
  ];

  if (home) {
    candidates.push(
      path.join(home, '.local', 'bin'),
      path.join(home, '.bun', 'bin'),
      path.join(home, '.cargo', 'bin'),
      path.join(home, '.dotnet'),
      path.join(home, '.dotnet', 'tools'),
      path.join(home, 'go', 'bin'),
      path.join(home, '.volta', 'bin'),
      path.join(home, '.asdf', 'shims'),
      path.join(home, '.local', 'share', 'mise', 'shims'),
      path.join(home, '.fnm', 'current', 'bin'),
      path.join(home, '.nodenv', 'shims'),
      path.join(home, '.pyenv', 'shims'),
      path.join(home, '.rbenv', 'shims'),
      process.platform === 'darwin'
        ? path.join(home, 'Library', 'pnpm')
        : path.join(home, '.local', 'share', 'pnpm'),
    );
    const nvmBin = findLatestNvmNodeBin(home);
    if (nvmBin) candidates.push(nvmBin);
  }

  if (process.platform === 'darwin') {
    try {
      if (fs.existsSync('/etc/paths.d')) {
        for (const entry of fs.readdirSync('/etc/paths.d').sort()) {
          readPathsFile(path.join('/etc/paths.d', entry), candidates);
        }
      }
    } catch {
      // ignore
    }
    readPathsFile('/etc/paths', candidates);
  }

  const existing = [];
  const seen = new Set();
  for (const raw of candidates) {
    const dir = normalizeEntry(raw, home);
    if (!dir || seen.has(dir)) continue;
    seen.add(dir);
    try {
      if (fs.statSync(dir).isDirectory()) existing.push(dir);
    } catch {
      // ignore missing/unreadable directories
    }
  }
  return existing;
}

/**
 * Hydrate `process.env.PATH` from the user's login shell and well-known tool
 * locations on macOS/Linux. Safe no-op on Windows.
 */
export async function hydrateProcessPath({ logger = null } = {}) {
  if (process.platform === 'win32') return { updated: false, shellProbed: false };

  const home = process.env.HOME || homedir();
  const current = process.env.PATH ?? '';
  const shell = resolveUserShell();
  let shellPath = null;
  if (shell) {
    const script = path.basename(shell) === 'fish' ? FISH_PROBE_SCRIPT : POSIX_PROBE_SCRIPT;
    shellPath = (await runShellProbe(shell, ['-i', '-l', '-c', script], 2500))
      ?? (await runShellProbe(shell, ['-l', '-c', script], 1500));
  }

  const fallbacks = discoverFallbackDirectories(home);
  const merged = mergePaths(current, shellPath, fallbacks, home);
  const updated = Boolean(merged) && merged !== current;
  if (updated) process.env.PATH = merged;

  logger?.info('env.path-hydrated', {
    updated,
    shellProbed: Boolean(shellPath),
    entryCount: merged ? merged.split(path.delimiter).length : 0,
  });
  return { updated, shellProbed: Boolean(shellPath) };
}
