import { useEffect, useRef, useState } from 'react';
import {
  AlertCircle,
  ArrowDown,
  Brain,
  Check,
  ChevronDown,
  ChevronRight,
  Copy,
  GitFork,
  Loader2,
  StopCircle,
  Terminal,
} from 'lucide-react';
import type { ContentBlock, ConversationNode } from '@/api/types';
import { Button } from '@/components/ui/button';
import { cn, formatDurationMs } from '@/lib/utils';
import { MarkdownView } from './MarkdownView';
import { ToolCard } from './ToolCard';

interface MessageListProps {
  nodes: ConversationNode[];
  hiddenCount: number;
  running: boolean;
  workspaceName: string;
  onLoadEarlier: () => void;
  onForkAt?: (seq: number) => void;
}

export function MessageList({
  nodes,
  hiddenCount,
  running,
  workspaceName,
  onLoadEarlier,
  onForkAt,
}: MessageListProps) {
  const scrollRef = useRef<HTMLDivElement>(null);
  const pinnedRef = useRef(true);
  const [showJump, setShowJump] = useState(false);

  const lastKey = nodes[nodes.length - 1]?.key;
  const lastBlocksLen = nodes[nodes.length - 1]?.blocks?.length ?? 0;

  useEffect(() => {
    const el = scrollRef.current;
    if (!el || !pinnedRef.current) return;
    el.scrollTop = el.scrollHeight;
  }, [nodes.length, lastKey, lastBlocksLen, running]);

  const handleScroll = () => {
    const el = scrollRef.current;
    if (!el) return;
    const distFromBottom = el.scrollHeight - el.scrollTop - el.clientHeight;
    const isNearBottom = distFromBottom < 96;
    pinnedRef.current = isNearBottom;
    setShowJump(!isNearBottom && nodes.length > 0);
  };

  const jumpToBottom = () => {
    const el = scrollRef.current;
    if (!el) return;
    pinnedRef.current = true;
    setShowJump(false);
    el.scrollTo({ top: el.scrollHeight, behavior: 'smooth' });
  };

  return (
    <div className="relative min-h-0 flex-1 overflow-hidden">
      <div
        ref={scrollRef}
        onScroll={handleScroll}
        className="h-full overflow-y-auto px-4 py-6"
      >
        <div className="mx-auto w-full max-w-[76ch] space-y-4">
          {hiddenCount > 0 && (
            <div className="flex justify-center pb-2">
              <Button size="xs" variant="outline" onClick={onLoadEarlier}>
                Load earlier ({hiddenCount} more)
              </Button>
            </div>
          )}

          {nodes.length === 0 && !running && (
            <div className="py-16 text-center">
              <h2 className="text-lg font-semibold tracking-tight text-foreground">
                Ready in {workspaceName}
              </h2>
              <p className="mx-auto mt-2 max-w-md text-sm text-muted-foreground">
                Ask for a code change, bug investigation, or refactor. Reference workspace files with{' '}
                <code className="rounded border border-border bg-muted px-1.5 py-0.5 text-xs">@path</code> or type{' '}
                <code className="rounded border border-border bg-muted px-1.5 py-0.5 text-xs">/</code> for session
                commands.
              </p>
            </div>
          )}

          {nodes.map((node) => (
            <TranscriptRow key={node.key} node={node} onForkAt={onForkAt} />
          ))}
        </div>
      </div>

      {showJump && (
        <div className="pointer-events-none absolute bottom-4 left-1/2 -translate-x-1/2">
          <Button
            size="xs"
            variant="secondary"
            onClick={jumpToBottom}
            className="pointer-events-auto border border-border shadow-[var(--shadow-md)]"
          >
            <ArrowDown className="h-3.5 w-3.5" />
            Jump to latest
          </Button>
        </div>
      )}
    </div>
  );
}

function TranscriptRow({ node, onForkAt }: { node: ConversationNode; onForkAt?: (seq: number) => void }) {
  if (node.kind === 'user') return <UserRow node={node} />;
  if (node.kind === 'assistant') return <AssistantRow node={node} />;
  if (node.kind === 'tool') return <ToolCard node={node} />;
  if (node.kind === 'command') return <CommandRow node={node} />;
  if (node.kind === 'turn-ok') return <TurnOkRow node={node} onForkAt={onForkAt} />;
  if (node.kind === 'turn-end') return <TurnEndRow node={node} />;
  return null;
}

function UserRow({ node }: { node: ConversationNode }) {
  const blocks = node.message?.content ?? [];
  const textParts = blocks.filter((b): b is Extract<ContentBlock, { type: 'text' }> => b.type === 'text');
  const images = blocks.filter((b): b is Extract<ContentBlock, { type: 'image' }> => b.type === 'image');
  const text = textParts.map((b) => b.text).join('\n');

  return (
    <div className="flex justify-end">
      <div className="max-w-[85%] rounded-2xl border border-border bg-secondary/75 px-4 py-2.5 text-sm leading-relaxed text-foreground">
        {images.length > 0 && (
          <div className="mb-2 flex flex-wrap gap-2">
            {images.map((img) => (
              <a
                key={img.attachmentId}
                href={`/api/session.attachment?id=${encodeURIComponent(img.attachmentId)}`}
                target="_blank"
                rel="noopener noreferrer"
                className="block overflow-hidden rounded-lg border border-border"
              >
                <img
                  src={`/api/session.attachment?id=${encodeURIComponent(img.attachmentId)}`}
                  alt="Attached image"
                  className="max-h-48 max-w-[260px] object-contain"
                />
              </a>
            ))}
          </div>
        )}
        {text && <div className="whitespace-pre-wrap break-words">{text}</div>}
      </div>
    </div>
  );
}

function AssistantRow({ node }: { node: ConversationNode }) {
  const [copied, setCopied] = useState(false);
  const blocks = node.blocks ?? [];
  const streaming = node.stepStatus === 'streaming' || node.stepStatus === 'thinking';

  if (blocks.length === 0 && streaming) {
    return (
      <div className="flex items-center gap-2 py-1 text-xs text-muted-foreground">
        <Loader2 className="h-3.5 w-3.5 animate-spin text-primary-text" />
        <span>Thinking…</span>
      </div>
    );
  }

  const copyText = blocks
    .filter((b): b is Extract<ContentBlock, { type: 'text' }> => b.type === 'text')
    .map((b) => b.text)
    .join('\n');

  const handleCopy = async () => {
    if (!copyText) return;
    try {
      await navigator.clipboard.writeText(copyText);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 1200);
    } catch {
      // ignore
    }
  };

  return (
    <div className="group relative space-y-2 py-1">
      {blocks.map((block, idx) => (
        <BlockView key={idx} block={block} streaming={streaming} />
      ))}

      {!streaming && copyText.length > 0 && (
        <div className="flex items-center gap-1 pt-0.5 opacity-0 transition-opacity group-hover:opacity-100 focus-within:opacity-100">
          <button
            type="button"
            onClick={() => void handleCopy()}
            className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] text-muted-foreground transition-colors hover:bg-accent hover:text-foreground cursor-pointer"
          >
            {copied ? <Check className="h-3 w-3 text-success" /> : <Copy className="h-3 w-3" />}
            <span>{copied ? 'Copied' : 'Copy'}</span>
          </button>
        </div>
      )}
    </div>
  );
}

function BlockView({ block, streaming }: { block: ContentBlock; streaming: boolean }) {
  const [reasonOpen, setReasonOpen] = useState(streaming);

  useEffect(() => {
    setReasonOpen(streaming);
  }, [streaming]);

  if (block.type === 'text') {
    return <MarkdownView markdown={block.text} settled={!streaming} />;
  }

  if (block.type === 'reasoning' && block.text.trim().length > 0) {
    return (
      <div className="rounded-lg border border-border bg-muted/35">
        <button
          type="button"
          onClick={() => setReasonOpen((v) => !v)}
          aria-expanded={reasonOpen}
          className="flex w-full items-center gap-1.5 px-3 py-1.5 text-left text-xs text-muted-foreground transition-colors hover:text-foreground cursor-pointer"
        >
          {reasonOpen ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}
          <Brain className="h-3.5 w-3.5" />
          <span>{streaming ? 'Thinking…' : 'Thought process'}</span>
        </button>
        {reasonOpen && (
          <div className="border-t border-border px-3 py-2 text-xs leading-relaxed text-muted-foreground whitespace-pre-wrap">
            {block.text}
          </div>
        )}
      </div>
    );
  }

  if (block.type === 'tool-call') {
    return (
      <div className="inline-flex items-center gap-1.5 rounded-md border border-border bg-muted/40 px-2.5 py-1 text-xs text-muted-foreground">
        <Loader2 className="h-3 w-3 animate-spin text-primary-text" />
        <span>Calling</span>
        <code className="font-mono text-foreground">{block.name}</code>
      </div>
    );
  }

  return null;
}

function CommandRow({ node }: { node: ConversationNode }) {
  const isError = node.commandOk === false;
  return (
    <div
      className={cn(
        'rounded-lg border px-3 py-2 text-xs',
        isError ? 'border-destructive/35 bg-destructive/8' : 'border-border bg-muted/40',
      )}
    >
      <div className="flex items-center gap-1.5 font-mono text-foreground">
        <Terminal className="h-3.5 w-3.5 text-muted-foreground" />
        <span className="font-semibold">{node.commandName}</span>
        {node.commandArgs && <span className="text-muted-foreground">{node.commandArgs}</span>}
      </div>
      {node.commandText && (
        <pre
          className={cn(
            'mt-1.5 whitespace-pre-wrap font-mono text-xs leading-relaxed',
            isError ? 'text-destructive-text' : 'text-muted-foreground',
          )}
        >
          {node.commandText}
        </pre>
      )}
    </div>
  );
}

function TurnOkRow({ node, onForkAt }: { node: ConversationNode; onForkAt?: (seq: number) => void }) {
  const seqMatch = /^te-(\d+)$/.exec(node.key);
  const seq = seqMatch ? Number(seqMatch[1]) : null;

  return (
    <div className="group flex items-center gap-2 py-0.5 text-[11px] tabular-nums text-muted-foreground">
      <div className="h-px flex-1 bg-border/70" />
      <span>{node.durationMs != null ? formatDurationMs(node.durationMs) : 'Done'}</span>
      {seq !== null && onForkAt && (
        <button
          type="button"
          onClick={() => onForkAt(seq)}
          title="Fork chat from this turn"
          className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 opacity-0 transition-opacity hover:bg-accent hover:text-foreground group-hover:opacity-100 focus:opacity-100 cursor-pointer"
        >
          <GitFork className="h-3 w-3" />
          <span>Fork</span>
        </button>
      )}
      <div className="h-px flex-1 bg-border/70" />
    </div>
  );
}

function TurnEndRow({ node }: { node: ConversationNode }) {
  const reason = node.reason;
  const isUserStop = reason?.kind === 'aborted' && reason.cause === 'user';
  const isError = reason?.kind === 'error';

  const label = !reason
    ? 'Turn ended'
    : isUserStop
      ? 'Stopped by you'
      : reason.kind === 'aborted'
        ? `Aborted (${reason.cause})`
        : reason.kind === 'error'
          ? reason.message || `Error (${reason.code})`
          : reason.kind === 'max-tokens'
            ? 'Reached max output tokens'
            : reason.kind === 'blocked'
              ? 'Turn blocked'
              : 'Turn interrupted';

  return (
    <div
      className={cn(
        'flex items-start gap-2 rounded-lg border px-3 py-2 text-xs',
        isError
          ? 'border-destructive/35 bg-destructive/8 text-destructive-text'
          : 'border-border bg-muted/45 text-muted-foreground',
      )}
    >
      {isError ? (
        <AlertCircle className="mt-0.5 h-3.5 w-3.5 shrink-0" />
      ) : (
        <StopCircle className="mt-0.5 h-3.5 w-3.5 shrink-0" />
      )}
      <span className="leading-relaxed">{label}</span>
    </div>
  );
}
