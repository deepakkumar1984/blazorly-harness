import {existsSync, realpathSync} from 'node:fs';
import {homedir} from 'node:os';
import path from 'node:path';

export function resolveWorkspaceRoot(input?: string): string {
  const absolute = path.resolve(input ?? process.cwd());
  try {
    return realpathSync.native(absolute);
  } catch {
    return absolute;
  }
}

export function samePath(a: string, b: string): boolean {
  const normalize = (value: string): string => {
    const absolute = path.resolve(value);
    try {
      return realpathSync.native(absolute);
    } catch {
      return absolute;
    }
  };
  return normalize(a) === normalize(b);
}

export function shortPath(value: string | null | undefined, max = 48): string {
  if (!value) return '';
  let text = value;
  const home = homedir();
  if (home && text.startsWith(home)) text = `~${text.slice(home.length)}`;
  if (text.length <= max) return text;
  const parts = text.split(/[\\/]/).filter(Boolean);
  let tail = parts.at(-1) ?? text;
  for (let take = 2; take <= parts.length; take++) {
    const candidate = `…/${parts.slice(-take).join('/')}`;
    if (candidate.length > max) break;
    tail = candidate;
  }
  const result = `…/${tail}`;
  return result.length > max ? `…${result.slice(-(max - 1))}` : result;
}

export function shortId(id: string | null | undefined): string {
  if (!id) return '';
  const prefix = 'session-';
  if (id.startsWith(prefix)) {
    const core = id.slice(prefix.length);
    return core.length <= 16 ? id : `${prefix}${core.slice(0, 12)}…`;
  }
  return id.length <= 16 ? id : `${id.slice(0, 12)}…`;
}

export function formatTokens(value: number | null | undefined): string {
  if (value == null || value < 0) return '?';
  if (value < 1000) return String(value);
  if (value < 1_000_000) {
    const k = value / 1000;
    return `${k.toFixed(value < 10_000 ? 1 : 0)}k`;
  }
  return `${(value / 1_000_000).toFixed(1)}M`;
}

export function formatDuration(ms: number | null | undefined): string {
  if (ms == null) return '';
  const value = Math.max(0, ms);
  if (value < 1000) return `${value}ms`;
  if (value < 60_000) return `${(value / 1000).toFixed(1)}s`;
  if (value < 3_600_000) return `${Math.floor(value / 60_000)}m ${Math.floor((value % 60_000) / 1000)}s`;
  return `${Math.floor(value / 3_600_000)}h ${Math.floor((value % 3_600_000) / 60_000)}m`;
}

export function formatSpeed(value: number | null | undefined): string {
  if (value == null || value <= 0) return '';
  return value >= 100 ? value.toFixed(0) : value.toFixed(1);
}

export function formatAge(timestampMs: number, nowMs = Date.now()): string {
  if (!timestampMs) return '';
  const delta = Math.max(0, nowMs - timestampMs);
  const minutes = Math.floor(delta / 60_000);
  if (minutes < 1) return 'just now';
  if (minutes < 60) return `${minutes}m ago`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours}h ago`;
  const days = Math.floor(hours / 24);
  if (days < 7) return `${days}d ago`;
  return new Date(timestampMs).toLocaleDateString();
}

export function humanizeTool(name: string | null | undefined): string {
  if (!name) return 'Tool';
  const text = name.replaceAll('_', ' ').trim();
  return text.charAt(0).toUpperCase() + text.slice(1);
}

export function formatTimeOfDay(timestampMs: number): string {
  if (!timestampMs) return '';
  return new Date(timestampMs).toLocaleTimeString([], {hour: '2-digit', minute: '2-digit'});
}

export function describeError(error: unknown): string {
  if (error instanceof Error) return error.message;
  return String(error);
}

export function workspaceExists(root: string): boolean {
  return existsSync(root);
}
