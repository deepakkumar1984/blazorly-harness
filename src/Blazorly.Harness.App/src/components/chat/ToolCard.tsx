import { useEffect, useMemo, useState } from 'react';
import { AlertCircle, Check, ChevronDown, ChevronRight } from 'lucide-react';
import type { ConversationNode } from '@/api/types';
import { CopyButton, SegmentedToggleButton, SpinLoader } from '@/components/opensource-ui';
import { getToolDisplayName, getToolDisplaySummary } from '@/lib/tool-display';
import { cn, formatDurationMs, formatElapsedSince } from '@/lib/utils';
import { JsonTree } from './JsonTree';

interface ToolCardProps {
  node: ConversationNode;
}

const MAX_DISPLAY_CHARS = 8000;

function tryParseStructured(raw?: string | null): unknown | null {
  if (!raw || !raw.trim()) return null;
  try {
    const parsed = JSON.parse(raw);
    if (parsed !== null && typeof parsed === 'object') return parsed;
  } catch {
    // not structured JSON
  }
  return null;
}

const FORMAT_OPTIONS = [
  { value: 'tree', label: 'Tree' },
  { value: 'raw', label: 'Raw' },
] as const;

export function ToolCard({ node }: ToolCardProps) {
  const [expanded, setExpanded] = useState(false);
  const [rawArgs, setRawArgs] = useState(false);
  const [rawResult, setRawResult] = useState(false);
  const [now, setNow] = useState(() => Date.now());

  const isRunning = node.toolStatus === 'running';
  const isError = node.toolStatus === 'error' || node.isError === true;

  useEffect(() => {
    if (!isRunning) return;
    const id = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, [isRunning]);

  const parsedArgs = useMemo(() => tryParseStructured(node.argsJson), [node.argsJson]);
  const parsedResult = useMemo(() => tryParseStructured(node.resultText), [node.resultText]);

  const compactArgs = useMemo(() => {
    if (!node.argsJson) return '';
    const flat = node.argsJson.replace(/\s+/g, ' ').trim();
    return flat.length > 76 ? `${flat.slice(0, 76)}…` : flat;
  }, [node.argsJson]);

  const resultPreview = useMemo(() => {
    if (!node.resultText) return '';
    const firstLine = node.resultText
      .split('\n')
      .map((l) => l.trim())
      .find((l) => l.length > 0);
    if (!firstLine) return '';
    return firstLine.length > 84 ? `${firstLine.slice(0, 84)}…` : firstLine;
  }, [node.resultText]);

  const displayResult = useMemo(() => {
    const text = node.resultText ?? '';
    if (text.length <= MAX_DISPLAY_CHARS) return text;
    return `${text.slice(0, MAX_DISPLAY_CHARS)}\n… (${Math.round(text.length / 1024)} KB total — truncated in view; full text is in the session log)`;
  }, [node.resultText]);

  const prettyArgs = useMemo(() => {
    if (!node.argsJson) return '{}';
    if (parsedArgs !== null) return JSON.stringify(parsedArgs, null, 2);
    return node.argsJson;
  }, [node.argsJson, parsedArgs]);

  return (
    <div
      className={cn(
        'overflow-hidden rounded-xl border transition-colors',
        isRunning
          ? 'border-primary bg-neutral-50/50'
          : isError
            ? 'border-[var(--danger-border)] bg-[var(--danger-soft)]'
            : 'border-neutral-200 bg-white',
      )}
    >
      <button
        type="button"
        onClick={() => setExpanded((v) => !v)}
        aria-expanded={expanded}
        className="flex w-full cursor-pointer items-center gap-2 px-3 py-2 text-left text-xs transition-colors hover:bg-neutral-50"
      >
        {expanded ? (
          <ChevronDown className="h-3.5 w-3.5 shrink-0 text-neutral-400" />
        ) : (
          <ChevronRight className="h-3.5 w-3.5 shrink-0 text-neutral-400" />
        )}

        {isRunning ? (
          <SpinLoader size="xs" label="Running tool" />
        ) : isError ? (
          <AlertCircle className="h-3.5 w-3.5 shrink-0 text-[var(--danger-text)]" />
        ) : (
          <Check className="h-3.5 w-3.5 shrink-0 text-[var(--success-text)]" />
        )}

        <span
          className="shrink-0 font-semibold text-neutral-900"
          title={node.toolName ?? undefined}
        >
          {getToolDisplayName(node.toolName)}
        </span>

        <span className="min-w-0 truncate text-neutral-500">
          {getToolDisplaySummary(node) || compactArgs}
        </span>

        {!expanded && resultPreview && (
          <span className="hidden min-w-0 flex-1 truncate font-mono text-[0.6875rem] text-neutral-400 md:inline">
            · {resultPreview}
          </span>
        )}

        <span className="ml-auto shrink-0 font-mono text-[0.6875rem] tabular-nums text-neutral-400">
          {isRunning && node.startedAt
            ? formatElapsedSince(node.startedAt, now)
            : node.durationMs != null
              ? formatDurationMs(node.durationMs)
              : ''}
        </span>
      </button>

      {expanded && (
        <div className="space-y-3 border-t border-neutral-100 bg-neutral-50/60 p-3">
          {node.callView?.card === 'diff' && node.callView.diff ? (
            <div className="overflow-hidden rounded-lg border border-neutral-200 bg-white">
              <div className="border-b border-neutral-100 bg-neutral-50 px-2.5 py-1 font-mono text-[0.6875rem] text-neutral-500">
                {node.callView.diff.path}
              </div>
              {node.callView.diff.oldText && (
                <pre className="overflow-x-auto border-b border-neutral-100 bg-[var(--danger-soft)] p-2.5 font-mono text-xs text-[var(--danger-text)]">
                  {node.callView.diff.oldText}
                </pre>
              )}
              <pre className="overflow-x-auto bg-[var(--success-soft)] p-2.5 font-mono text-xs text-[var(--success-text)]">
                {node.callView.diff.newText}
              </pre>
            </div>
          ) : (
            <div className="space-y-1.5">
              <div className="flex items-center justify-between gap-2">
                <span className="font-mono text-[0.625rem] font-medium tracking-wider text-neutral-400 uppercase">
                  Arguments
                </span>
                <div className="flex items-center gap-1.5">
                  <CopyButton value={prettyArgs} label="Copy" copiedLabel="Copied" size="xs" />
                  {parsedArgs !== null && (
                    <SegmentedToggleButton
                      size="xs"
                      options={FORMAT_OPTIONS}
                      value={rawArgs ? 'raw' : 'tree'}
                      onValueChange={(v) => setRawArgs(v === 'raw')}
                    />
                  )}
                </div>
              </div>
              <div className="max-h-64 overflow-auto rounded-lg border border-neutral-200 bg-white p-2.5">
                {!rawArgs && parsedArgs !== null ? (
                  <JsonTree value={parsedArgs} />
                ) : (
                  <pre className="font-mono text-xs leading-relaxed text-neutral-800 whitespace-pre-wrap break-words">
                    {prettyArgs}
                  </pre>
                )}
              </div>
            </div>
          )}

          {node.resultText ? (
            <div className="space-y-1.5">
              <div className="flex items-center justify-between gap-2">
                <span className="font-mono text-[0.625rem] font-medium tracking-wider text-neutral-400 uppercase">
                  Result
                </span>
                <div className="flex items-center gap-1.5">
                  <CopyButton value={node.resultText} label="Copy" copiedLabel="Copied" size="xs" />
                  {parsedResult !== null && (
                    <SegmentedToggleButton
                      size="xs"
                      options={FORMAT_OPTIONS}
                      value={rawResult ? 'raw' : 'tree'}
                      onValueChange={(v) => setRawResult(v === 'raw')}
                    />
                  )}
                </div>
              </div>
              <div
                className={cn(
                  'max-h-72 overflow-auto rounded-lg border bg-white p-2.5',
                  isError ? 'border-[var(--danger-border)]' : 'border-neutral-200',
                )}
              >
                {!rawResult && parsedResult !== null ? (
                  <JsonTree value={parsedResult} />
                ) : (
                  <pre
                    className={cn(
                      'font-mono text-xs leading-relaxed whitespace-pre-wrap break-words',
                      isError ? 'text-[var(--danger-text)]' : 'text-neutral-800',
                    )}
                  >
                    {displayResult}
                  </pre>
                )}
              </div>
            </div>
          ) : (
            isRunning && (
              <p className="font-mono text-xs text-neutral-500">
                Running{node.startedAt ? ` ${formatElapsedSince(node.startedAt, now)}` : ''}…
              </p>
            )
          )}
        </div>
      )}
    </div>
  );
}
