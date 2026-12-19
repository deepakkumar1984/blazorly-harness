import { useNavigate } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { AlertTriangle, ArrowRight, CheckCircle2, HelpCircle, Inbox, WalletCards } from 'lucide-react';
import { api } from '@/api/client';
import { InteractionPanel } from '@/components/chat/InteractionPanel';
import { Button } from '@/components/ui/button';
import { cn } from '@/lib/utils';
import { useWorkspaceStore } from '@/stores/workspace';

export function InboxPage() {
  const navigate = useNavigate();
  const setSessionView = useWorkspaceStore((s) => s.setSessionView);
  const { data, isLoading, refetch } = useQuery({
    queryKey: ['inbox'],
    queryFn: () => api.getInbox(),
    refetchInterval: 3000,
  });
  const items = data?.items ?? [];

  const open = (item: (typeof items)[number]) => {
    setSessionView(item.type === 'mission' ? 'receipt' : 'chat');
    navigate(`/session/${item.sessionId}`);
  };

  return (
    <div className="flex min-h-0 flex-1 overflow-y-auto bg-background">
      <div className="mx-auto w-full max-w-3xl px-5 py-8">
        <div className="flex items-start gap-3">
          <div className="rounded-xl border border-neutral-200 bg-white p-2 shadow-sm">
            <Inbox className="h-5 w-5 text-neutral-700" />
          </div>
          <div>
            <h1 className="font-serif text-3xl leading-tight text-neutral-900">Needs you</h1>
            <p className="mt-1 max-w-xl text-sm leading-relaxed text-neutral-500">
              Questions, approvals, and exhausted mission budgets from every active chat — with a path straight back to the place where you can act on them.
            </p>
          </div>
        </div>

        {isLoading && items.length === 0 ? (
          <p className="mt-8 text-sm text-neutral-500">Checking active chats…</p>
        ) : items.length === 0 ? (
          <div className="mt-8 flex flex-col items-center rounded-2xl border border-dashed border-neutral-300 bg-white/50 px-6 py-12 text-center">
            <CheckCircle2 className="h-8 w-8 text-emerald-600" />
            <h2 className="mt-3 text-sm font-semibold text-neutral-900">Nothing needs you right now</h2>
            <p className="mt-1 max-w-md text-xs leading-relaxed text-neutral-500">
              When an agent asks a question, waits for approval, or pauses because it reached a mission budget, it will appear here.
            </p>
          </div>
        ) : (
          <div className="mt-7 space-y-2.5">
            {items.map((item) => {
              return (
                <article key={item.id} className="rounded-2xl border border-neutral-200 bg-white p-4 shadow-sm">
                  <div className="flex items-start gap-3">
                    <div className={cn(
                      'mt-0.5 flex h-8 w-8 shrink-0 items-center justify-center rounded-lg border',
                      item.type === 'mission' ? 'border-amber-200 bg-amber-50 text-amber-700' : item.kind === 'approval' ? 'border-rose-200 bg-rose-50 text-rose-700' : 'border-blue-200 bg-blue-50 text-blue-700',
                    )}>
                      {item.type === 'mission' ? <WalletCards className="h-4 w-4" /> : item.kind === 'approval' ? <AlertTriangle className="h-4 w-4" /> : <HelpCircle className="h-4 w-4" />}
                    </div>
                    <div className="min-w-0 flex-1">
                      <div className="flex flex-wrap items-center gap-2">
                        <span className="rounded-full border border-neutral-200 bg-neutral-50 px-1.5 py-0.5 text-[0.625rem] font-medium uppercase tracking-wide text-neutral-500">
                          {item.type === 'mission' ? 'Budget paused' : item.kind}
                        </span>
                        <span className="truncate text-[0.6875rem] text-neutral-400">
                          {[item.workspaceName, item.sessionTitle].filter(Boolean).join(' · ')}
                        </span>
                      </div>
                      <h2 className="mt-1.5 text-sm font-medium leading-snug text-neutral-900">{item.title}</h2>
                      <p className="mt-1 text-xs leading-relaxed text-neutral-600">{item.detail}</p>
                      {item.interaction && (
                        <div className="-mx-4 -mb-1 mt-1 max-w-none">
                          <InteractionPanel interactions={[item.interaction]} onAnswered={() => void refetch()} />
                        </div>
                      )}
                    </div>
                    <Button size="sm" variant="outline" onClick={() => open(item)}>
                      Open <ArrowRight className="h-3.5 w-3.5" />
                    </Button>
                  </div>
                </article>
              );
            })}
          </div>
        )}
      </div>
    </div>
  );
}
