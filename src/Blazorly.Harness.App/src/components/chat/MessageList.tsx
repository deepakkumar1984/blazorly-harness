import { useEffect, useRef, useState } from 'react';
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
    <div className="relative min-h-0 flex-1 overflow-hidden bg-white">
      <div
        ref={scrollRef}
        onScroll={handleScroll}
        className="h-full overflow-y-auto px-4 py-6"
      >
        <div className="mx-auto w-full max-w-[76ch] space-y-4">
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
                <kbd className="rounded-md border border-neutral-200 bg-white px-1.5 py-0.5 font-mono text-[11px] text-neutral-700">
                  @path
                </kbd>{' '}
                or type{' '}
                <kbd className="rounded-md border border-neutral-200 bg-white px-1.5 py-0.5 font-mono text-[11px] text-neutral-700">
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
    <div className="flex justify-end">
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

  if (blocks.length === 0 && streaming) {
    return (
      <div className="py-1.5">
        <TextLoader text="Thinking" variant="ocean" />
      </div>
    );
  }

  const copyText = blocks
    .filter((b): b is Extract<ContentBlock, { type: 'text' }> => b.type === 'text')
    .map((b) => b.text)
    .join('\n');

  return (
    <div className="group relative space-y-2 py-1">
      {blocks.map((block, idx) => (
        <BlockView key={idx} block={block} streaming={streaming} />
      ))}

      {!streaming && copyText.length > 0 && (
        <div className="flex items-center gap-1 pt-0.5 opacity-0 transition-opacity group-hover:opacity-100 focus-within:opacity-100">
          <CopyButton value={copyText} label="Copy" copiedLabel="Copied" size="xs" />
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
      <div className="rounded-xl border border-neutral-200 bg-neutral-50/70">
        <button
          type="button"
          onClick={() => setReasonOpen((v) => !v)}
          aria-expanded={reasonOpen}
          className="flex w-full cursor-pointer items-center gap-1.5 px-3 py-1.5 text-left text-xs text-neutral-500 transition-colors hover:text-neutral-900"
        >
          {reasonOpen ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}
          <Brain className="h-3.5 w-3.5" />
          <span>{streaming ? 'Thinking…' : 'Thought process'}</span>
        </button>
        {reasonOpen && (
          <div className="border-t border-neutral-100 px-3 py-2 text-xs leading-relaxed text-neutral-600 whitespace-pre-wrap">
            {block.text}
          </div>
        )}
      </div>
    );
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
    <div className="group flex items-center gap-2 py-0.5 text-[11px] tabular-nums text-neutral-400">
      <div className="h-px flex-1 bg-neutral-100" />
      <span className="font-mono">{node.durationMs != null ? formatDurationMs(node.durationMs) : 'Done'}</span>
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
