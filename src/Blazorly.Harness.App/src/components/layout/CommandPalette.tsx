import { useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import {
  Check,
  FolderCode,
  FolderPlus,
  FolderRoot,
  GitBranch,
  Globe,
  MessageSquare,
  Palette,
  Play,
  Plus,
  Server,
  Settings,
  Terminal,
} from 'lucide-react';
import { api } from '@/api/client';
import {
  CommandDialog,
  CommandEmpty,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
} from '@/components/ui/command';
import { SURFACE_THEMES, useAppearanceStore } from '@/stores/appearance';
import { useWorkspaceStore } from '@/stores/workspace';

interface CommandPaletteProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onNewChat: () => void;
  onAddWorkspace: () => void;
  onSwitchWorkspace: (workspaceId: string) => void;
  onOpenEnvironments?: () => void;
}

export function CommandPalette({
  open,
  onOpenChange,
  onNewChat,
  onAddWorkspace,
  onSwitchWorkspace,
  onOpenEnvironments,
}: CommandPaletteProps) {
  const navigate = useNavigate();
  const setSidebarOpen = useWorkspaceStore((s) => s.setSidebarOpen);
  const setSidebarSection = useWorkspaceStore((s) => s.setSidebarSection);
  const openDockTab = useWorkspaceStore((s) => s.openDockTab);
  const activeSurface = useAppearanceStore((s) => s.surface);
  const setSurface = useAppearanceStore((s) => s.setSurface);

  const { data: wsData } = useQuery({
    queryKey: ['workspaces'],
    queryFn: api.listWorkspaces,
    enabled: open,
  });

  const { data: sessionsData } = useQuery({
    queryKey: ['sessions'],
    queryFn: () => api.listSessionSummaries(),
    enabled: open,
  });

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        onOpenChange(!open);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [open, onOpenChange]);

  const run = (fn: () => void) => {
    onOpenChange(false);
    fn();
  };

  const liveSessions = (sessionsData?.sessions ?? [])
    .filter((s) => !s.archived)
    .sort((a, b) => b.updatedAt - a.updatedAt)
    .slice(0, 12);

  return (
    <CommandDialog open={open} onOpenChange={onOpenChange}>
      <CommandInput placeholder="Search chats, workspaces, or actions…" />
      <CommandList>
        <CommandEmpty>No matching chats or commands.</CommandEmpty>

        <CommandGroup heading="Actions">
          <CommandItem onSelect={() => run(onNewChat)}>
            <Plus className="h-4 w-4 text-neutral-400" />
            <span>New chat</span>
          </CommandItem>
          <CommandItem onSelect={() => run(onAddWorkspace)}>
            <FolderPlus className="h-4 w-4 text-neutral-400" />
            <span>Add workspace…</span>
          </CommandItem>
          {onOpenEnvironments && (
            <CommandItem onSelect={() => run(onOpenEnvironments)}>
              <Globe className="h-4 w-4 text-neutral-400" />
              <span>Switch or connect remote machine…</span>
            </CommandItem>
          )}
          <CommandItem onSelect={() => run(() => navigate('/settings?tab=remote'))}>
            <Globe className="h-4 w-4 text-neutral-400" />
            <span>Server, background service &amp; domain setup…</span>
          </CommandItem>
          <CommandItem onSelect={() => run(() => navigate('/settings?tab=services'))}>
            <Server className="h-4 w-4 text-neutral-400" />
            <span>Manage &amp; update remote services…</span>
          </CommandItem>
          <CommandItem onSelect={() => run(() => navigate('/settings'))}>
            <Settings className="h-4 w-4 text-neutral-400" />
            <span>Open settings</span>
          </CommandItem>
          <CommandItem
            onSelect={() =>
              run(() => {
                setSidebarOpen(true);
                setSidebarSection('files');
              })
            }
          >
            <FolderCode className="h-4 w-4 text-neutral-400" />
            <span>Browse workspace files</span>
          </CommandItem>
          <CommandItem
            onSelect={() =>
              run(() => {
                setSidebarOpen(true);
                setSidebarSection('changes');
              })
            }
          >
            <GitBranch className="h-4 w-4 text-neutral-400" />
            <span>Open source control</span>
          </CommandItem>
          <CommandItem onSelect={() => run(() => openDockTab('terminal'))}>
            <Terminal className="h-4 w-4 text-neutral-400" />
            <span>Open interactive terminal</span>
          </CommandItem>
          <CommandItem onSelect={() => run(() => openDockTab('run'))}>
            <Play className="h-4 w-4 text-neutral-400" />
            <span>Open project Run panel</span>
          </CommandItem>
          <CommandItem onSelect={() => run(() => navigate('/settings?tab=appearance'))}>
            <Palette className="h-4 w-4 text-neutral-400" />
            <span>Customize theme &amp; accent colors…</span>
          </CommandItem>
        </CommandGroup>

        <CommandGroup heading="Theme">
          {SURFACE_THEMES.map((theme) => {
            const active = theme.id === activeSurface;
            return (
              <CommandItem
                key={theme.id}
                value={`theme appearance color ${theme.label} ${theme.mode} ${theme.description}`}
                onSelect={() => run(() => setSurface(theme.id))}
              >
                <span
                  aria-hidden="true"
                  className="inline-flex h-4 w-4 shrink-0 overflow-hidden rounded-full border"
                  style={{ borderColor: theme.preview.border, backgroundColor: theme.preview.canvas }}
                >
                  <span className="h-full w-1/2" style={{ backgroundColor: theme.preview.sidebar }} />
                  <span className="h-full w-1/2" style={{ backgroundColor: theme.preview.canvas }} />
                </span>
                <span className="truncate">{theme.label}</span>
                <span className="ml-auto flex items-center gap-1.5 text-xs text-neutral-400">
                  <span className="font-mono text-[0.625rem] uppercase">{theme.mode}</span>
                  {active && <Check className="h-3.5 w-3.5 text-primary-text" />}
                </span>
              </CommandItem>
            );
          })}
        </CommandGroup>

        {liveSessions.length > 0 && (
          <CommandGroup heading="Recent chats">
            {liveSessions.map((s) => (
              <CommandItem
                key={s.id}
                value={`${s.title} ${s.workspaceName ?? ''} ${s.id}`}
                onSelect={() => run(() => navigate(`/session/${s.id}`))}
              >
                <MessageSquare className="h-4 w-4 text-neutral-400" />
                <span className="truncate">{s.title}</span>
                {s.workspaceName && <span className="ml-auto text-xs text-neutral-400">{s.workspaceName}</span>}
              </CommandItem>
            ))}
          </CommandGroup>
        )}

        {(wsData?.workspaces.length ?? 0) > 0 && (
          <CommandGroup heading="Workspaces">
            {wsData!.workspaces.map((ws) => (
              <CommandItem
                key={ws.id}
                value={`workspace ${ws.name} ${ws.root}`}
                onSelect={() => run(() => onSwitchWorkspace(ws.id))}
              >
                <FolderRoot className="h-4 w-4 text-neutral-400" />
                <span className="truncate">{ws.name}</span>
                <span className="ml-auto max-w-[200px] truncate font-mono text-xs text-neutral-400">{ws.root}</span>
              </CommandItem>
            ))}
          </CommandGroup>
        )}
      </CommandList>
    </CommandDialog>
  );
}
