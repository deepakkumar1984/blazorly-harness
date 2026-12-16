import { type ClassValue, clsx } from 'clsx';
import { twMerge } from 'tailwind-merge';

export function cn(...inputs: ClassValue[]) {
  return twMerge(clsx(inputs));
}

export function formatDurationMs(ms: number): string {
  if (ms >= 60_000) {
    const mins = Math.floor(ms / 60_000);
    const secs = Math.floor((ms % 60_000) / 1000);
    return `${mins}m ${secs.toString().padStart(2, '0')}s`;
  }
  if (ms >= 1000) return `${(ms / 1000).toFixed(1)}s`;
  return `${Math.round(ms)}ms`;
}

export function formatElapsedSince(startedAtMs: number, nowMs = Date.now()): string {
  const delta = Math.max(0, nowMs - startedAtMs);
  if (delta >= 60_000) {
    const mins = Math.floor(delta / 60_000);
    const secs = Math.floor((delta % 60_000) / 1000);
    return `${mins}m ${secs.toString().padStart(2, '0')}s`;
  }
  return `${Math.floor(delta / 1000)}s`;
}

export function formatTokens(n: number): string {
  if (n >= 1_000_000) return `${(n / 1_000_000).toFixed(1)}M`;
  if (n >= 1_000) return `${(n / 1_000).toFixed(1)}K`;
  return n.toLocaleString();
}

export function formatTokenSpeed(tps: number | null | undefined): string {
  if (tps == null || !Number.isFinite(tps) || tps <= 0) return '—';
  if (tps >= 1000) return `${(tps / 1000).toFixed(1)}K`;
  return tps.toFixed(1);
}

/** Parses a token count typed as `500000`, `500,000`, `500k`, `1.5M`; null when not a number. */
export function parseTokenCount(raw: string): number | null {
  const match = /^(\d+(?:\.\d+)?)\s*([kKmM]?)$/.exec(raw.replace(/[,_\s]/g, ''));
  if (!match) return null;
  const base = Number.parseFloat(match[1]);
  const unit = match[2].toLowerCase();
  const value = unit === 'm' ? base * 1_000_000 : unit === 'k' ? base * 1_000 : base;
  return Number.isFinite(value) ? Math.round(value) : null;
}

/** Formats a token count as lossless shorthand for editable inputs (`1000000` -> `1M`, `128000` -> `128K`). */
export function formatTokenInput(n: number | null | undefined): string {
  if (n == null || !Number.isFinite(n) || n <= 0) return '';
  if (n >= 1_000_000 && n % 10_000 === 0) {
    return `${Number((n / 1_000_000).toFixed(2))}M`;
  }
  if (n >= 1_000 && n % 1_000 === 0) {
    return `${n / 1_000}K`;
  }
  return String(n);
}

export function formatFileSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

export function formatRelativeTime(unixMs: number): string {
  if (!unixMs) return '';
  const diff = Math.max(0, Date.now() - unixMs);
  const mins = Math.floor(diff / 60_000);
  if (mins < 1) return 'just now';
  if (mins < 60) return `${mins}m ago`;
  const hrs = Math.floor(mins / 60);
  if (hrs < 24) return `${hrs}h ago`;
  const days = Math.floor(hrs / 24);
  if (days < 7) return `${days}d ago`;
  return new Date(unixMs).toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
}

export function formatTimeOfDay(unixMs: number): string {
  if (!unixMs) return '';
  const date = new Date(unixMs);
  const now = new Date();
  const sameDay =
    date.getFullYear() === now.getFullYear() &&
    date.getMonth() === now.getMonth() &&
    date.getDate() === now.getDate();
  if (sameDay) {
    return date.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit' });
  }
  return date.toLocaleDateString(undefined, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
}
