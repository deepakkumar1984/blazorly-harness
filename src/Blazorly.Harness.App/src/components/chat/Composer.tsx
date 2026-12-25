import { useEffect, useMemo, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  ArrowUp,
  CornerDownRight,
  FileText,
  Folder,
  Image as ImageIcon,
  Loader2,
  Paperclip,
  Square,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { FileCandidate, SlashCommand } from '@/api/types';
import { DepthOutlineButton, SpinLoader, ThreeDButton } from '@/components/opensource-ui';
import { Button } from '@/components/ui/button';
import { cn, formatFileSize } from '@/lib/utils';
import { useWorkspaceStore } from '@/stores/workspace';

interface ComposerProps {
  sessionId: string;
  running: boolean;
  compacting: boolean;
  hasModelRoute: boolean;
  onSent: () => void;
  onStop: () => void;
}

const EMPTY_ATTACHMENTS: { id: string; fileName: string; kind: string }[] = [];

export function Composer({ sessionId, running, compacting, hasModelRoute, onSent, onStop }: ComposerProps) {
  const draftText = useWorkspaceStore((s) => s.drafts[sessionId]?.text ?? '');
  const attachments = useWorkspaceStore((s) => s.drafts[sessionId]?.attachments ?? EMPTY_ATTACHMENTS);
  const setDraftText = useWorkspaceStore((s) => s.setDraftText);
  const addDraftAttachment = useWorkspaceStore((s) => s.addDraftAttachment);
  const removeDraftAttachment = useWorkspaceStore((s) => s.removeDraftAttachment);
  const clearDraft = useWorkspaceStore((s) => s.clearDraft);

  const textareaRef = useRef<HTMLTextAreaElement>(null);
  const fileInputRef = useRef<HTMLInputElement>(null);

  const [sending, setSending] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [dragging, setDragging] = useState(false);
  const [slashIndex, setSlashIndex] = useState(0);
  const [slashDismissed, setSlashDismissed] = useState(false);

  const [mentionQuery, setMentionQuery] = useState<{ at: number; token: string } | null>(null);
  const [mentionFiles, setMentionFiles] = useState<FileCandidate[]>([]);
  const [mentionIndex, setMentionIndex] = useState(0);

  const { data: commandsData } = useQuery({
    queryKey: ['session-commands', sessionId],
    queryFn: () => api.listSessionCommands(sessionId),
    staleTime: 5 * 60_000,
  });

  const slashMatches: SlashCommand[] = useMemo(() => {
    if (slashDismissed) return [];
    if (!draftText.startsWith('/') || draftText.includes(' ') || draftText.includes('\n')) return [];
    const q = draftText.toLowerCase();
    return (commandsData?.commands ?? []).filter((c) => c.name.toLowerCase().startsWith(q));
  }, [commandsData?.commands, draftText, slashDismissed]);

  const showSlash = slashMatches.length > 0;
  const showMention = mentionQuery !== null && mentionFiles.length > 0;

  // Auto-grow textarea height smoothly without layout thrashing
  useEffect(() => {
    const ta = textareaRef.current;
    if (!ta) return;
    ta.style.height = 'auto';
    ta.style.height = `${Math.min(220, Math.max(44, ta.scrollHeight))}px`;
  }, [draftText]);

  // Debounced @-file mention query
  useEffect(() => {
    if (!mentionQuery || mentionQuery.token.length === 0) {
      setMentionFiles([]);
      return;
    }
    const ctrl = new AbortController();
    const timer = window.setTimeout(async () => {
      try {
        const res = await api.listFileCandidates(sessionId, mentionQuery.token, ctrl.signal);
        setMentionFiles(res.files.slice(0, 12));
        setMentionIndex(0);
      } catch {
        // ignore abort / transient error
      }
    }, 110);
    return () => {
      window.clearTimeout(timer);
      ctrl.abort();
    };
  }, [mentionQuery, sessionId]);

  const updateMentionFromCaret = (value: string, caret: number) => {
    const before = value.slice(0, caret);
    const match = before.match(/(^|\s)@([A-Za-z0-9._~/+-]+)$/);
    if (!match) {
      setMentionQuery(null);
      return;
    }
    const token = match[2];
    const at = before.length - token.length - 1;
    setMentionQuery({ at, token });
  };

  const handleChange = (e: React.ChangeEvent<HTMLTextAreaElement>) => {
    const val = e.target.value;
    setDraftText(sessionId, val);
    setSlashDismissed(false);
    setSlashIndex(0);
    updateMentionFromCaret(val, e.target.selectionStart ?? val.length);
  };

  const uploadFiles = async (files: FileList | File[]) => {
    const list = Array.from(files);
    if (list.length === 0) return;
    setUploading(true);
    try {
      for (const file of list) {
        const uploaded = await api.uploadFile(sessionId, file);
        addDraftAttachment(sessionId, {
          id: uploaded.id,
          fileName: uploaded.fileName,
          kind: uploaded.kind,
        });
      }
      textareaRef.current?.focus();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'File upload failed');
    } finally {
      setUploading(false);
    }
  };

  const pickSlash = (cmd: SlashCommand) => {
    if (cmd.args) {
      setDraftText(sessionId, `${cmd.name} `);
      textareaRef.current?.focus();
    } else {
      void sendMessage('queue', cmd.name);
    }
  };

  const pickMention = (file: FileCandidate) => {
    const ta = textareaRef.current;
    if (!ta || !mentionQuery) return;
    const caret = ta.selectionStart ?? draftText.length;
    const next = `${draftText.slice(0, mentionQuery.at)}@${file.path} ${draftText.slice(caret)}`;
    const nextCaret = mentionQuery.at + file.path.length + 2;
    setDraftText(sessionId, next);
    setMentionQuery(null);
    setMentionFiles([]);
    requestAnimationFrame(() => {
      ta.focus();
      ta.setSelectionRange(nextCaret, nextCaret);
    });
  };

  const isCommand = draftText.trimStart().startsWith('/');
  const canSend = !sending && (draftText.trim().length > 0 || attachments.length > 0) && (hasModelRoute || isCommand);

  const sendMessage = async (mode: 'queue' | 'steer', overrideText?: string) => {
    const text = (overrideText ?? draftText).trim();
    const attIds = overrideText ? [] : attachments.map((a) => a.id);
    if (text.length === 0 && attIds.length === 0) return;

    setSending(true);
    try {
      if (text.startsWith('/')) {
        clearDraft(sessionId);
        const outcome = await api.runCommand(sessionId, text);
        if (!outcome.ok) toast.error(outcome.text);
      } else {
        if (!hasModelRoute) {
          toast.error('Select a configured provider and model first.');
          return;
        }
        clearDraft(sessionId);
        await api.promptSession(sessionId, text.length > 0 ? text : 'Attached.', mode, attIds);
      }
      setMentionQuery(null);
      setMentionFiles([]);
      onSent();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not send message');
    } finally {
      setSending(false);
      requestAnimationFrame(() => textareaRef.current?.focus());
    }
  };

  const handleKeyDown = (e: React.KeyboardEvent<HTMLTextAreaElement>) => {
    if (showSlash) {
      if (e.key === 'Escape') {
        e.preventDefault();
        setSlashDismissed(true);
        return;
      }
      if (e.key === 'ArrowDown') {
        e.preventDefault();
        setSlashIndex((i) => Math.min(i + 1, slashMatches.length - 1));
        return;
      }
      if (e.key === 'ArrowUp') {
        e.preventDefault();
        setSlashIndex((i) => Math.max(i - 1, 0));
        return;
      }
      if (e.key === 'Tab' || (e.key === 'Enter' && !e.shiftKey)) {
        e.preventDefault();
        const picked = slashMatches[slashIndex];
        if (picked) pickSlash(picked);
        return;
      }
    }

    if (showMention) {
      if (e.key === 'Escape') {
        e.preventDefault();
        setMentionQuery(null);
        setMentionFiles([]);
        return;
      }
      if (e.key === 'ArrowDown') {
        e.preventDefault();
        setMentionIndex((i) => Math.min(i + 1, mentionFiles.length - 1));
        return;
      }
      if (e.key === 'ArrowUp') {
        e.preventDefault();
        setMentionIndex((i) => Math.max(i - 1, 0));
        return;
      }
      if (e.key === 'Tab' || (e.key === 'Enter' && !e.shiftKey)) {
        e.preventDefault();
        const picked = mentionFiles[mentionIndex];
        if (picked) pickMention(picked);
        return;
      }
    }

    if (e.key === 'Enter' && !e.shiftKey) {
      e.preventDefault();
      if (canSend) void sendMessage('queue');
    }
  };

  const handlePaste = (e: React.ClipboardEvent<HTMLTextAreaElement>) => {
    const items = e.clipboardData?.items;
    if (!items) return;
    const files: File[] = [];
    for (let i = 0; i < items.length; i++) {
      if (items[i].kind === 'file') {
        const f = items[i].getAsFile();
        if (f) files.push(f);
      }
    }
    if (files.length > 0) {
      e.preventDefault();
      void uploadFiles(files);
    }
  };

  const queueing = running || compacting;
  const placeholder = compacting
    ? 'Compacting context — new messages will be queued until the summary lands…'
    : !hasModelRoute
      ? 'Configure a provider in Settings (or type /help for commands)…'
      : queueing
        ? 'Queue a follow-up (Enter) or hit Steer to redirect mid-turn…'
        : 'Describe a task… paste or drop files, @mention paths, or type / for commands';

  return (
    <div
      className="mx-auto w-full max-w-[76ch] shrink-0 px-4 pb-4 pt-1"
      onDragOver={(e) => {
        if (e.dataTransfer.types.includes('Files')) {
          e.preventDefault();
          setDragging(true);
        }
      }}
      onDragLeave={() => setDragging(false)}
      onDrop={(e) => {
        if (e.dataTransfer.files.length > 0) {
          e.preventDefault();
          setDragging(false);
          void uploadFiles(e.dataTransfer.files);
        }
      }}
    >
      <div className="relative">
        {/* Slash command autocomplete popup */}
        {showSlash && (
          <div
            role="listbox"
            aria-label="Slash commands"
            className="absolute bottom-full left-0 right-0 z-30 mb-2 max-h-72 overflow-y-auto rounded-xl border border-border bg-popover p-1 shadow-[var(--shadow-lg)]"
          >
            {slashMatches.map((cmd, idx) => (
              <button
                key={cmd.name}
                type="button"
                role="option"
                aria-selected={idx === slashIndex}
                onMouseDown={(e) => {
                  e.preventDefault();
                  pickSlash(cmd);
                }}
                className={cn(
                  'flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-xs transition-colors cursor-pointer',
                  idx === slashIndex ? 'bg-accent text-foreground' : 'text-foreground/85 hover:bg-accent/60',
                )}
              >
                <code className="font-mono font-semibold text-primary-text">{cmd.name}</code>
                {cmd.args && <span className="font-mono text-[0.6875rem] text-muted-foreground">{cmd.args}</span>}
                <span className="ml-auto truncate text-muted-foreground">{cmd.description}</span>
              </button>
            ))}
          </div>
        )}

        {/* @-file mention autocomplete popup */}
        {showMention && (
          <div
            role="listbox"
            aria-label="Workspace files"
            className="absolute bottom-full left-0 right-0 z-30 mb-2 max-h-60 overflow-y-auto rounded-xl border border-border bg-popover p-1 shadow-[var(--shadow-lg)]"
          >
            {mentionFiles.map((file, idx) => (
              <button
                key={file.path}
                type="button"
                role="option"
                aria-selected={idx === mentionIndex}
                onMouseDown={(e) => {
                  e.preventDefault();
                  pickMention(file);
                }}
                className={cn(
                  'flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-xs transition-colors cursor-pointer',
                  idx === mentionIndex ? 'bg-accent text-foreground' : 'text-foreground/85 hover:bg-accent/60',
                )}
              >
                {file.isDir ? (
                  <Folder className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
                ) : (
                  <FileText className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
                )}
                <code className="min-w-0 flex-1 truncate font-mono">{file.path}</code>
                <span className="shrink-0 tabular-nums text-[0.6875rem] text-muted-foreground">
                  {file.isDir ? 'dir' : formatFileSize(file.size)}
                </span>
              </button>
            ))}
          </div>
        )}

        {/* Main composer surface — Opensource UI border-only focus */}
        <div
          className={cn(
            'rounded-2xl border bg-white transition-[border-color,background-color] duration-200',
            dragging
              ? 'border-primary bg-neutral-50'
              : 'border-neutral-200 focus-within:border-primary',
          )}
        >
          {attachments.length > 0 && (
            <div className="flex flex-wrap gap-1.5 border-b border-neutral-100 px-3.5 py-2">
              {attachments.map((att) => (
                <span
                  key={att.id}
                  className="inline-flex items-center gap-1.5 rounded-lg border border-neutral-200 bg-neutral-50 px-2 py-1 text-xs text-neutral-800"
                >
                  {att.kind === 'image' ? (
                    <ImageIcon className="h-3.5 w-3.5 text-neutral-700" />
                  ) : (
                    <FileText className="h-3.5 w-3.5 text-neutral-400" />
                  )}
                  <span className="max-w-[180px] truncate">{att.fileName}</span>
                  <button
                    type="button"
                    aria-label={`Remove ${att.fileName}`}
                    onClick={() => removeDraftAttachment(sessionId, att.id)}
                    className="flex h-4 w-4 cursor-pointer items-center justify-center rounded text-neutral-400 hover:bg-neutral-200 hover:text-neutral-900"
                  >
                    <X className="h-3 w-3" />
                  </button>
                </span>
              ))}
            </div>
          )}

          <textarea
            ref={textareaRef}
            rows={1}
            value={draftText}
            onChange={handleChange}
            onKeyDown={handleKeyDown}
            onPaste={handlePaste}
            placeholder={placeholder}
            aria-label="Message composer"
            className="block w-full resize-none bg-transparent px-4 pt-3.5 pb-2 text-sm leading-relaxed text-neutral-900 ring-0 outline-none placeholder:text-neutral-400 focus:ring-0"
          />

          <div className="flex items-center justify-between gap-2 px-3 pb-2.5">
            <div className="flex items-center gap-1.5">
              <input
                ref={fileInputRef}
                type="file"
                multiple
                className="hidden"
                onChange={(e) => {
                  if (e.target.files) void uploadFiles(e.target.files);
                  e.target.value = '';
                }}
              />
              <Button
                size="icon-sm"
                variant="ghost"
                disabled={uploading}
                onClick={() => fileInputRef.current?.click()}
                aria-label="Attach file"
                title="Attach file (or paste / drop)"
              >
                {uploading ? (
                  <SpinLoader size="xs" label="Uploading" />
                ) : (
                  <Paperclip className="h-4 w-4 text-neutral-500" />
                )}
              </Button>
              <span className="hidden text-[0.6875rem] text-neutral-400 md:inline">
                Enter to {queueing ? 'queue' : 'send'} · Shift+Enter for newline
              </span>
            </div>

            <div className="flex items-center gap-1.5">
              {running && (
                <>
                  <DepthOutlineButton
                    size="xs"
                    disabled={!canSend || isCommand}
                    onClick={() => void sendMessage('steer')}
                    title="Deliver at the next step boundary"
                  >
                    <CornerDownRight className="h-3.5 w-3.5" />
                    Steer
                  </DepthOutlineButton>
                  <Button
                    size="xs"
                    variant="secondary"
                    onClick={onStop}
                    aria-label="Stop active turn"
                    className="text-neutral-800"
                  >
                    <Square className="h-3 w-3 fill-current" />
                    Stop
                  </Button>
                </>
              )}

              <ThreeDButton
                size="sm"
                variant="solid"
                disabled={!canSend}
                onClick={() => void sendMessage('queue')}
                aria-label={queueing ? 'Queue message' : 'Send message'}
              >
                {sending ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <ArrowUp className="h-3.5 w-3.5" />}
                <span>{queueing ? 'Queue' : 'Send'}</span>
              </ThreeDButton>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}
