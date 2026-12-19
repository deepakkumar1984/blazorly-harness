import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import {
  AlertCircle,
  ArrowDown,
  Brain,
  ChevronDown,
  ChevronRight,
  GitFork,
  StopCircle,
  Terminal,
} from 'lucide-react';
import type { ContentBlock, ConversationNode } from '@/api/types';
import {
  CopyButton,
  DepthOutlineButton,
  DotGridPattern,
  SoftPillButton,
  SpinLoader,
  TextLoader,
} from '@/components/opensource-ui';
import { cn, formatDurationMs, formatTokenSpeed } from '@/lib/utils';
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

const BOTTOM_SNAP_PX = 24;

function isOverflowing(el: HTMLElement): boolean {
  return el.scrollHeight > el.clientHeight + 1;
}

/**
 * True when a nested scroller under the pointer will consume an upward scroll before it
 * chains to the chat. Without this, wheeling inside an expanded tool result would unpin
 * the transcript and flash "Jump to latest" even though the chat itself never moved.
 */
function innerConsumesUpScroll(target: EventTarget | null, root: HTMLElement): boolean {
  let node = target instanceof Element ? target : null;
  while (node && node !== root) {
    const el = node as HTMLElement;
    if (el.clientHeight > 0 && isOverflowing(el)) {
      const style = getComputedStyle(el);
      if (style.overflowY === 'auto' || style.overflowY === 'scroll') {
        if (el.scrollTop > 0) return true;
        if (style.overscrollBehaviorY === 'contain' || style.overscrollBehaviorY === 'none') return true;
      }
    }
    node = node.parentElement;
  }
  return false;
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
  const contentRef = useRef<HTMLDivElement>(null);
  const pinnedRef = useRef(true);
  const lastScrollTopRef = useRef(0);
  const touchStartYRef = useRef<number | null>(null);
  const [showJump, setShowJump] = useState(false);

  const pinToBottom = useCallback(() => {
    const el = scrollRef.current;
    if (!el) return;
    el.scrollTop = el.scrollHeight;
    lastScrollTopRef.current = el.scrollTop;
  }, []);

  const unpin = useCallback(() => {
    pinnedRef.current = false;
    setShowJump(true);
  }, []);

  // Follow the live edge on actual rendered size changes (streamed tokens, images, diagrams,
  // a pending question shrinking the viewport), not on a hand-picked list of props. Content
  // growth alone never fires a scroll event, so this is the reliable source of truth.
  useLayoutEffect(() => {
    const el = scrollRef.current;
    const content = contentRef.current;
    if (!el || !content) return;

    const sync = () => {
      if (pinnedRef.current) {
        pinToBottom();
        return;
      }
      const distFromBottom = el.scrollHeight - el.scrollTop - el.clientHeight;
      setShowJump(isOverflowing(el) && distFromBottom > BOTTOM_SNAP_PX);
    };

    sync();
    const observer = new ResizeObserver(sync);
    observer.observe(el);
    observer.observe(content);
    return () => observer.disconnect();
  }, [pinToBottom]);

  const handleWheel = (e: React.WheelEvent<HTMLDivElement>) => {
    if (e.deltaY >= 0 || e.ctrlKey) return;
    const el = scrollRef.current;
    if (!el || !isOverflowing(el) || el.scrollTop <= 0) return;
    if (innerConsumesUpScroll(e.target, el)) return;
    unpin();
  };

  const handleTouchStart = (e: React.TouchEvent<HTMLDivElement>) => {
    touchStartYRef.current = e.touches.item(0)?.clientY ?? null;
  };

  const handleTouchMove = (e: React.TouchEvent<HTMLDivElement>) => {
    const startY = touchStartYRef.current;
    const touch = e.touches.item(0);
    if (startY === null || !touch || touch.clientY - startY <= 2) return;
    const el = scrollRef.current;
    if (!el || !isOverflowing(el) || el.scrollTop <= 0) return;
    if (innerConsumesUpScroll(e.target, el)) return;
    touchStartYRef.current = null;
    unpin();
  };

  const handleScroll = () => {
    const el = scrollRef.current;
    if (!el) return;
    const top = el.scrollTop;
    const prev = lastScrollTopRef.current;
    lastScrollTopRef.current = top;

    if (!isOverflowing(el)) {
      pinnedRef.current = true;
      setShowJump(false);
      return;
    }

    const distFromBottom = el.scrollHeight - top - el.clientHeight;
    if (top < prev - 1) {
      // Any upward movement means the reader deliberately left the live edge: wheel,
      // touch, keyboard, or scrollbar drag. Check this before the near-bottom snap so
      // a stream of tiny trackpad deltas cannot be re-pinned before it accumulates.
      pinnedRef.current = false;
      setShowJump(distFromBottom > BOTTOM_SNAP_PX);
    } else if (distFromBottom <= BOTTOM_SNAP_PX) {
      pinnedRef.current = true;
      setShowJump(false);
    } else if (!pinnedRef.current) {
      setShowJump(true);
    }
  };

  const jumpToBottom = () => {
    const el = scrollRef.current;
    if (!el) return;
    pinnedRef.current = true;
    setShowJump(false);
    el.scrollTo({ top: el.scrollHeight, behavior: 'smooth' });
  };

  return (
    <div className="relative min-h-0 flex-1 overflow-hidden bg-white">
      <div
        ref={scrollRef}
        onScroll={handleScroll}
        onWheel={handleWheel}
        onTouchStart={handleTouchStart}
        onTouchMove={handleTouchMove}
        onTouchEnd={() => {
          touchStartYRef.current = null;
        }}
        onTouchCancel={() => {
          touchStartYRef.current = null;
        }}
        className="absolute inset-0 overflow-y-auto px-4 pt-6 pb-10 [overflow-anchor:none]"
      >
        <div ref={contentRef} className="mx-auto w-full max-w-[76ch] space-y-2.5">
          {hiddenCount > 0 && (
            <div className="flex justify-center pb-2">
              <DepthOutlineButton size="xs" onClick={onLoadEarlier}>
                Load earlier ({hiddenCount} more)
              </DepthOutlineButton>
            </div>
          )}

          {nodes.length === 0 && !running && (
            <DotGridPattern className="my-8 rounded-2xl border border-neutral-200 px-6 py-12 text-center">
              <h2 className="font-serif text-3xl leading-tight font-normal text-neutral-900">
                Ready in {workspaceName}
              </h2>
              <p className="mx-auto mt-2 max-w-md text-sm text-neutral-500">
                Ask for a code change, bug investigation, or refactor. Reference workspace files with{' '}
                <kbd className="rounded-md border border-neutral-200 bg-white px-1.5 py-0.5 font-mono text-[0.6875rem] text-neutral-700">
                  @path
                </kbd>{' '}
                or type{' '}
                <kbd className="rounded-md border border-neutral-200 bg-white px-1.5 py-0.5 font-mono text-[0.6875rem] text-neutral-700">
                  /
                </kbd>{' '}
                for session commands.
              </p>
            </DotGridPattern>
          )}

          {nodes.map((node) => (
            <TranscriptRow key={node.key} node={node} onForkAt={onForkAt} />
          ))}
        </div>
      </div>

      {showJump && (
        <div className="pointer-events-none absolute bottom-4 left-1/2 -translate-x-1/2">
          <SoftPillButton
            size="xs"
            variant="light"
            onClick={jumpToBottom}
            className="pointer-events-auto"
          >
            <ArrowDown className="h-3.5 w-3.5" />
            Jump to latest
          </SoftPillButton>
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
    <div className="flex justify-end pt-2 first:pt-0">
      <div className="max-w-[85%] rounded-2xl border border-neutral-200 bg-neutral-50 px-4 py-2.5 text-sm leading-relaxed text-neutral-900">
        {images.length > 0 && (
          <div className="mb-2 flex flex-wrap gap-2">
            {images.map((img) => (
              <a
                key={img.attachmentId}
                href={`/api/session.attachment?id=${encodeURIComponent(img.attachmentId)}`}
                target="_blank"
                rel="noopener noreferrer"
                className="block overflow-hidden rounded-lg border border-neutral-200 bg-white"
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
  const blocks = node.blocks ?? [];
  const streaming = node.stepStatus === 'streaming' || node.stepStatus === 'thinking';

  // Always show reasoning before visible response text, and drop whitespace-only blocks so
  // thinking-only steps never render phantom spacing or an empty Copy button.
  const reasoningBlocks = blocks.filter(
    (b): b is Extract<ContentBlock, { type: 'reasoning' }> =>
      b.type === 'reasoning' && b.text.trim().length > 0,
  );
  const bodyBlocks = blocks.filter((b) => {
    if (b.type === 'reasoning') return false;
    if (b.type === 'text') return b.text.trim().length > 0;
    return b.type === 'tool-call';
  });

  if (reasoningBlocks.length === 0 && bodyBlocks.length === 0) {
    if (!streaming) return null;
    return (
      <div className="py-1">
        <TextLoader text="Thinking" variant="ocean" />
      </div>
    );
  }

  const copyText = bodyBlocks
    .filter((b): b is Extract<ContentBlock, { type: 'text' }> => b.type === 'text')
    .map((b) => b.text)
    .join('\n')
    .trim();

  const activeThinking = streaming && bodyBlocks.length === 0;

  return (
    <div className="space-y-2">
      {reasoningBlocks.map((block, idx) => (
        <ReasoningBlockView key={`r-${idx}`} text={block.text} active={activeThinking} />
      ))}

      {bodyBlocks.length > 0 && (
        <div className="group/response relative">
          <div className="space-y-2">
            {bodyBlocks.map((block, idx) => (
              <BodyBlockView key={`${block.type}-${idx}`} block={block} streaming={streaming} />
            ))}
          </div>

          {!streaming && copyText.length > 0 && (
            <div className="pointer-events-none absolute right-0 top-full z-10 pt-1 opacity-0 transition-opacity group-hover/response:pointer-events-auto group-hover/response:opacity-100 focus-within:pointer-events-auto focus-within:opacity-100">
              <CopyButton value={copyText} label="Copy" copiedLabel="Copied" size="xs" />
            </div>
          )}
        </div>
      )}
    </div>
  );
}

function ReasoningBlockView({ text, active }: { text: string; active: boolean }) {
  const [open, setOpen] = useState(active);

  useEffect(() => {
    setOpen(active);
  }, [active]);

  const trimmed = text.trim();

  return (
    <div className="rounded-xl border border-neutral-200 bg-neutral-50/70">
      <button
        type="button"
        onClick={() => setOpen((v) => !v)}
        aria-expanded={open}
        className="flex w-full cursor-pointer items-center gap-1.5 px-3 py-1.5 text-left text-xs text-neutral-500 transition-colors hover:text-neutral-900"
      >
        {open ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}
        <Brain className="h-3.5 w-3.5" />
        <span>{active ? 'Thinking…' : 'Thought process'}</span>
      </button>
      {open && (
        <div className="border-t border-neutral-100 px-3 py-2">
          <MarkdownView markdown={trimmed} settled={!active} compact />
        </div>
      )}
    </div>
  );
}

function BodyBlockView({ block, streaming }: { block: ContentBlock; streaming: boolean }) {
  if (block.type === 'text') {
    return <MarkdownView markdown={block.text} settled={!streaming} />;
  }

  if (block.type === 'tool-call') {
    return (
      <div className="inline-flex items-center gap-2 rounded-lg border border-neutral-200 bg-neutral-50 px-2.5 py-1 text-xs text-neutral-600">
        <SpinLoader size="xs" label={`Calling ${block.name}`} />
        <span>Calling</span>
        <code className="font-mono font-medium text-neutral-900">{block.name}</code>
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
        'rounded-xl border px-3.5 py-2.5 text-xs',
        isError
          ? 'border-[var(--danger-border)] bg-[var(--danger-soft)]'
          : 'border-neutral-200 bg-neutral-50',
      )}
    >
      <div className="flex items-center gap-1.5 font-mono text-neutral-900">
        <Terminal className="h-3.5 w-3.5 text-neutral-400" />
        <span className="font-semibold">{node.commandName}</span>
        {node.commandArgs && <span className="text-neutral-500">{node.commandArgs}</span>}
      </div>
      {node.commandText && (
        <pre
          className={cn(
            'mt-1.5 whitespace-pre-wrap font-mono text-xs leading-relaxed',
            isError ? 'text-[var(--danger-text)]' : 'text-neutral-600',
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
    <div className="group flex items-center gap-2 py-0.5 text-[0.6875rem] tabular-nums text-neutral-400">
      <div className="h-px flex-1 bg-neutral-100" />
      <span className="font-mono">
        {node.durationMs != null ? formatDurationMs(node.durationMs) : 'Done'}
        {node.tokensPerSecond != null && ` · ${formatTokenSpeed(node.tokensPerSecond)} tok/s`}
      </span>
      {seq !== null && onForkAt && (
        <button
          type="button"
          onClick={() => onForkAt(seq)}
          title="Fork chat from this turn"
          className="inline-flex cursor-pointer items-center gap-1 rounded-md px-1.5 py-0.5 opacity-0 transition-opacity hover:bg-neutral-100 hover:text-neutral-900 group-hover:opacity-100 focus:opacity-100"
        >
          <GitFork className="h-3 w-3" />
          <span>Fork</span>
        </button>
      )}
      <div className="h-px flex-1 bg-neutral-100" />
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
        'flex items-start gap-2 rounded-xl border px-3.5 py-2.5 text-xs',
        isError
          ? 'border-[var(--danger-border)] bg-[var(--danger-soft)] text-[var(--danger-text)]'
          : 'border-neutral-200 bg-neutral-50 text-neutral-600',
      )}
    >
      {isError ? (
        <AlertCircle className="mt-0.5 h-3.5 w-3.5 shrink-0 text-[var(--danger-text)]" />
      ) : (
        <StopCircle className="mt-0.5 h-3.5 w-3.5 shrink-0 text-neutral-400" />
      )}
      <span className="leading-relaxed">{label}</span>
    </div>
  );
}
