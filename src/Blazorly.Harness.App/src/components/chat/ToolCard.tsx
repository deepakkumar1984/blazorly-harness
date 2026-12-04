import { useEffect, useMemo, useState } from 'react';
import { AlertCircle, Check, ChevronDown, ChevronRight, Copy, Loader2 } from 'lucide-react';
import type { ConversationNode } from '@/api/types';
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

export function ToolCard({ node }: ToolCardProps) {
  const [expanded, setExpanded] = useState(false);
  const [rawArgs, setRawArgs] = useState(false);
  const [rawResult, setRawResult] = useState(false);
  const [copiedPart, setCopiedPart] = useState<'args' | 'result' | null>(null);
  const [now, setNow] = useState(() => Date.now());

  const copyText = (part: 'args' | 'result', value: string) => {
    void navigator.clipboard.writeText(value);
    setCopiedPart(part);
    window.setTimeout(() => setCopiedPart((cur) => (cur === part ? null : cur)), 1300);
  };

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
        'my-1.5 overflow-hidden rounded-lg border transition-colors',
        isRunning
          ? 'border-primary/35 bg-primary/[0.03]'
          : isError
            ? 'border-destructive/35 bg-destructive/[0.04]'
            : 'border-border bg-card',
      )}
    >
      <button
        type="button"
        onClick={() => setExpanded((v) => !v)}
        aria-expanded={expanded}
        className="flex w-full items-center gap-2 px-3 py-2 text-left text-xs transition-colors hover:bg-accent/45 cursor-pointer"
      >
        {expanded ? (
          <ChevronDown className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
        ) : (
          <ChevronRight className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
        )}

        {isRunning ? (
          <Loader2 className="h-3.5 w-3.5 shrink-0 animate-spin text-primary-text" />
        ) : isError ? (
          <AlertCircle className="h-3.5 w-3.5 shrink-0 text-destructive-text" />
        ) : (
          <Check className="h-3.5 w-3.5 shrink-0 text-success" />
        )}

        <span className="shrink-0 font-mono font-medium text-foreground">{node.toolName ?? 'tool'}</span>

        <span className="min-w-0 truncate text-muted-foreground">{node.callView?.title || compactArgs}</span>

        {!expanded && resultPreview && (
          <span className="hidden min-w-0 flex-1 truncate font-mono text-[11px] text-muted-foreground/80 sm:inline">
            · {resultPreview}
          </span>
        )}

        <span className="ml-auto shrink-0 font-mono text-[11px] tabular-nums text-muted-foreground">
          {isRunning && node.startedAt
            ? formatElapsedSince(node.startedAt, now)
            : node.durationMs != null
              ? formatDurationMs(node.durationMs)
              : ''}
        </span>
      </button>

      {expanded && (
        <div className="space-y-3 border-t border-border bg-background/60 p-3">
          {node.callView?.card === 'diff' && node.callView.diff ? (
            <div className="overflow-hidden rounded-md border border-border bg-card">
              <div className="border-b border-border bg-muted/50 px-2.5 py-1 font-mono text-[11px] text-muted-foreground">
                {node.callView.diff.path}
              </div>
              {node.callView.diff.oldText && (
                <pre className="overflow-x-auto border-b border-border bg-destructive/8 p-2.5 font-mono text-xs text-destructive-text">
                  {node.callView.diff.oldText}
                </pre>
              )}
              <pre className="overflow-x-auto bg-[var(--success-soft)] p-2.5 font-mono text-xs text-success">
                {node.callView.diff.newText}
              </pre>
            </div>
          ) : (
            <div className="space-y-1.5">
              <div className="flex items-center justify-between gap-2">
                <span className="text-[11px] font-medium text-muted-foreground">Arguments</span>
                <div className="flex items-center gap-1.5">
                  <button
                    type="button"
                    onClick={() => copyText('args', prettyArgs)}
                    className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] text-muted-foreground transition-colors hover:bg-accent hover:text-foreground cursor-pointer"
                    title="Copy arguments"
                  >
                    {copiedPart === 'args' ? <Check className="h-3 w-3 text-success" /> : <Copy className="h-3 w-3" />}
                    <span>{copiedPart === 'args' ? 'Copied' : 'Copy'}</span>
                  </button>
                  {parsedArgs !== null && (
                    <div className="inline-flex rounded-md border border-border bg-card p-0.5 text-[11px]">
                      <button
                        type="button"
                        onClick={() => setRawArgs(false)}
                        className={cn(
                          'rounded px-1.5 py-0.5 cursor-pointer',
                          !rawArgs ? 'bg-muted font-medium text-foreground' : 'text-muted-foreground',
                        )}
                      >
                        Tree
                      </button>
                      <button
                        type="button"
                        onClick={() => setRawArgs(true)}
                        className={cn(
                          'rounded px-1.5 py-0.5 cursor-pointer',
                          rawArgs ? 'bg-muted font-medium text-foreground' : 'text-muted-foreground',
                        )}
                      >
                        Raw
                      </button>
                    </div>
                  )}
                </div>
              </div>
              <div className="max-h-64 overflow-auto rounded-md border border-border bg-card p-2.5">
                {!rawArgs && parsedArgs !== null ? (
                  <JsonTree value={parsedArgs} />
                ) : (
                  <pre className="font-mono text-xs leading-relaxed text-foreground whitespace-pre-wrap break-words">
                    {prettyArgs}
                  </pre>
                )}
              </div>
            </div>
          )}

          {node.resultText ? (
            <div className="space-y-1.5">
              <div className="flex items-center justify-between gap-2">
                <span className="text-[11px] font-medium text-muted-foreground">Result</span>
                <div className="flex items-center gap-1.5">
                  <button
                    type="button"
                    onClick={() => copyText('result', node.resultText ?? '')}
                    className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] text-muted-foreground transition-colors hover:bg-accent hover:text-foreground cursor-pointer"
                    title="Copy result"
                  >
                    {copiedPart === 'result' ? <Check className="h-3 w-3 text-success" /> : <Copy className="h-3 w-3" />}
                    <span>{copiedPart === 'result' ? 'Copied' : 'Copy'}</span>
                  </button>
                  {parsedResult !== null && (
                    <div className="inline-flex rounded-md border border-border bg-card p-0.5 text-[11px]">
                      <button
                        type="button"
                        onClick={() => setRawResult(false)}
                        className={cn(
                          'rounded px-1.5 py-0.5 cursor-pointer',
                          !rawResult ? 'bg-muted font-medium text-foreground' : 'text-muted-foreground',
                        )}
                      >
                        Tree
                      </button>
                      <button
                        type="button"
                        onClick={() => setRawResult(true)}
                        className={cn(
                          'rounded px-1.5 py-0.5 cursor-pointer',
                          rawResult ? 'bg-muted font-medium text-foreground' : 'text-muted-foreground',
                        )}
                      >
                        Raw
                      </button>
                    </div>
                  )}
                </div>
              </div>
              <div
                className={cn(
                  'max-h-72 overflow-auto rounded-md border bg-card p-2.5',
                  isError ? 'border-destructive/35' : 'border-border',
                )}
              >
                {!rawResult && parsedResult !== null ? (
                  <JsonTree value={parsedResult} />
                ) : (
                  <pre
                    className={cn(
                      'font-mono text-xs leading-relaxed whitespace-pre-wrap break-words',
                      isError ? 'text-destructive-text' : 'text-foreground',
                    )}
                  >
                    {displayResult}
                  </pre>
                )}
              </div>
            </div>
          ) : (
            isRunning && (
              <p className="font-mono text-xs text-muted-foreground">
                Running{node.startedAt ? ` ${formatElapsedSince(node.startedAt, now)}` : ''}…
              </p>
            )
          )}
        </div>
      )}
    </div>
  );
}
