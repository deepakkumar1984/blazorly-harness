import { useState } from 'react';
import { ArrowUpRight, Check, Pencil, Trash2, X } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { QueueItem } from '@/api/types';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';

interface QueueBarProps {
  sessionId: string;
  nextTurn: QueueItem[];
  nextStep: QueueItem[];
  onMutated: () => void;
}

export function QueueBar({ sessionId, nextTurn, nextStep, onMutated }: QueueBarProps) {
  const [editingId, setEditingId] = useState<string | null>(null);
  const [draft, setDraft] = useState('');
  const [busyId, setBusyId] = useState<string | null>(null);

  const items = [
    ...nextStep.map((item) => ({ ...item, lane: 'next-step' as const })),
    ...nextTurn.map((item) => ({ ...item, lane: 'next-turn' as const })),
  ];

  if (items.length === 0) return null;

  const handleSaveEdit = async (id: string) => {
    if (!draft.trim()) return;
    setBusyId(id);
    try {
      await api.editQueuedMessage(sessionId, id, draft.trim());
      setEditingId(null);
      onMutated();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to update queued message');
    } finally {
      setBusyId(null);
    }
  };

  const handleSteer = async (id: string) => {
    setBusyId(id);
    try {
      await api.steerQueuedMessage(sessionId, id);
      onMutated();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to promote message');
    } finally {
      setBusyId(null);
    }
  };

  const handleRemove = async (id: string) => {
    setBusyId(id);
    try {
      await api.removeQueuedMessage(sessionId, id);
      onMutated();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to remove message');
    } finally {
      setBusyId(null);
    }
  };

  return (
    <div className="mx-auto mb-2 w-full max-w-[76ch] shrink-0 px-4">
      <div className="divide-y divide-border overflow-hidden rounded-xl border border-border bg-card">
        {items.map((item) => {
          const isEditing = editingId === item.id;
          const busy = busyId === item.id;
          return (
            <div key={item.id} className="flex items-center gap-2 px-3 py-2 text-xs">
              <Badge variant={item.lane === 'next-step' ? 'default' : 'secondary'} className="shrink-0">
                {item.lane === 'next-step' ? 'Steering' : 'Queued'}
              </Badge>

              {isEditing ? (
                <form
                  className="flex min-w-0 flex-1 items-center gap-1.5"
                  onSubmit={(e) => {
                    e.preventDefault();
                    void handleSaveEdit(item.id);
                  }}
                >
                  <Input
                    value={draft}
                    onChange={(e) => setDraft(e.target.value)}
                    className="h-7 text-xs"
                    autoFocus
                  />
                  <Button size="icon-sm" type="submit" disabled={busy || !draft.trim()} aria-label="Save edit">
                    <Check className="h-3.5 w-3.5" />
                  </Button>
                  <Button
                    size="icon-sm"
                    variant="ghost"
                    onClick={() => setEditingId(null)}
                    aria-label="Cancel edit"
                  >
                    <X className="h-3.5 w-3.5" />
                  </Button>
                </form>
              ) : (
                <>
                  <span className="min-w-0 flex-1 truncate text-foreground">{item.text}</span>
                  <div className="flex shrink-0 items-center gap-0.5">
                    {item.lane === 'next-turn' && (
                      <Button
                        size="xs"
                        variant="ghost"
                        disabled={busy}
                        onClick={() => void handleSteer(item.id)}
                        title="Send at next step (steer)"
                      >
                        <ArrowUpRight className="h-3.5 w-3.5" />
                        Steer
                      </Button>
                    )}
                    {item.editable && (
                      <Button
                        size="icon-sm"
                        variant="ghost"
                        disabled={busy}
                        aria-label="Edit queued message"
                        onClick={() => {
                          setEditingId(item.id);
                          setDraft(item.text);
                        }}
                      >
                        <Pencil className="h-3.5 w-3.5 text-muted-foreground" />
                      </Button>
                    )}
                    <Button
                      size="icon-sm"
                      variant="ghost"
                      disabled={busy}
                      aria-label="Remove queued message"
                      onClick={() => void handleRemove(item.id)}
                    >
                      <Trash2 className="h-3.5 w-3.5 text-muted-foreground hover:text-destructive-text" />
                    </Button>
                  </div>
                </>
              )}
            </div>
          );
        })}
      </div>
    </div>
  );
}
