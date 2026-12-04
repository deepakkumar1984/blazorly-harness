import { useLocation, useNavigate } from 'react-router-dom';
import { FileCode2, MessageSquare, Plus, X } from 'lucide-react';
import { useWorkspaceStore, type OpenTab } from '@/stores/workspace';
import { Button } from '@/components/ui/button';
import { cn } from '@/lib/utils';

interface WorkspaceTabsProps {
  onNewChat: () => void;
}

export function WorkspaceTabs({ onNewChat }: WorkspaceTabsProps) {
  const navigate = useNavigate();
  const location = useLocation();
  const openTabs = useWorkspaceStore((s) => s.openTabs);
  const activeTabKey = useWorkspaceStore((s) => s.activeTabKey);
  const closeTab = useWorkspaceStore((s) => s.closeTab);
  const closeAllTabs = useWorkspaceStore((s) => s.closeAllTabs);
  const setSessionView = useWorkspaceStore((s) => s.setSessionView);

  const openFileTab = useWorkspaceStore((s) => s.openFileTab);

  if (openTabs.length === 0) return null;

  const activate = (tab: OpenTab) => {
    if (tab.kind === 'chat' && tab.sessionId) {
      setSessionView('chat');
      navigate(`/session/${tab.sessionId}`);
    } else if (tab.kind === 'file' && tab.workspaceId && tab.filePath) {
      openFileTab(tab.workspaceId, tab.filePath);
      if (!location.pathname.startsWith('/session/') && location.pathname !== '/code') {
        navigate('/code');
      }
    }
  };

  const handleClose = (e: React.MouseEvent, tab: OpenTab) => {
    e.stopPropagation();
    const next = closeTab(tab.key);
    if (activeTabKey === tab.key) {
      if (next?.kind === 'chat' && next.sessionId) {
        navigate(`/session/${next.sessionId}`);
      } else if (next?.kind === 'file') {
        if (!location.pathname.startsWith('/session/')) {
          navigate('/code');
        }
      } else {
        navigate('/');
      }
    }
  };

  const handleCloseAll = () => {
    closeAllTabs();
    navigate('/');
  };

  return (
    <div className="flex h-9 shrink-0 items-center justify-between gap-2 border-b border-border bg-sidebar/60 px-2">
      <div className="flex min-w-0 flex-1 items-center gap-1 overflow-x-auto py-1" role="tablist" aria-label="Open tabs">
        {openTabs.map((tab) => {
          const isActive = tab.key === activeTabKey;
          return (
            <div
              key={tab.key}
              role="tab"
              aria-selected={isActive}
              tabIndex={isActive ? 0 : -1}
              onClick={() => activate(tab)}
              onKeyDown={(e) => {
                if (e.key === 'Enter' || e.key === ' ') {
                  e.preventDefault();
                  activate(tab);
                }
              }}
              className={cn(
                'group flex h-7 max-w-[200px] shrink-0 items-center gap-1.5 rounded-md border px-2.5 text-xs transition-colors cursor-pointer select-none',
                isActive
                  ? 'border-border bg-card font-medium text-foreground shadow-[var(--shadow-sm)]'
                  : 'border-transparent text-muted-foreground hover:bg-accent/70 hover:text-foreground',
              )}
            >
              {tab.kind === 'chat' ? (
                <MessageSquare className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
              ) : (
                <FileCode2 className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
              )}
              <span className="truncate">{tab.title}</span>
              {tab.dirty && <span className="h-1.5 w-1.5 shrink-0 rounded-full bg-primary" title="Unsaved changes" />}
              <button
                type="button"
                aria-label={`Close ${tab.title}`}
                onClick={(e) => handleClose(e, tab)}
                className="ml-0.5 flex h-5 w-5 shrink-0 items-center justify-center rounded text-muted-foreground opacity-65 transition-colors hover:bg-muted hover:text-foreground hover:opacity-100 cursor-pointer"
              >
                <X className="h-3 w-3" />
              </button>
            </div>
          );
        })}
      </div>

      <div className="flex shrink-0 items-center gap-1">
        <Button size="icon-sm" variant="ghost" onClick={onNewChat} aria-label="New chat" title="New chat">
          <Plus className="h-3.5 w-3.5" />
        </Button>
        {openTabs.length > 1 && (
          <Button size="xs" variant="ghost" onClick={handleCloseAll} className="text-muted-foreground">
            Close all
          </Button>
        )}
      </div>
    </div>
  );
}
