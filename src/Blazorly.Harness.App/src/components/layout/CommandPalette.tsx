import { useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import {
  FolderCode,
  FolderPlus,
  FolderRoot,
  GitBranch,
  MessageSquare,
  Monitor,
  Moon,
  Play,
  Plus,
  Settings,
  Sun,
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
import { useAppearanceStore } from '@/stores/appearance';
import { useWorkspaceStore } from '@/stores/workspace';

interface CommandPaletteProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onNewChat: () => void;
  onAddWorkspace: () => void;
  onSwitchWorkspace: (workspaceId: string) => void;
}

export function CommandPalette({
  open,
  onOpenChange,
  onNewChat,
  onAddWorkspace,
  onSwitchWorkspace,
}: CommandPaletteProps) {
  const navigate = useNavigate();
  const setTheme = useAppearanceStore((s) => s.setTheme);
  const setSidebarOpen = useWorkspaceStore((s) => s.setSidebarOpen);
  const setSidebarSection = useWorkspaceStore((s) => s.setSidebarSection);
  const openDockTab = useWorkspaceStore((s) => s.openDockTab);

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
      <CommandInput placeholder="Jump to chat, workspace, or action…" />
      <CommandList>
        <CommandEmpty>No matching chats or commands.</CommandEmpty>

        <CommandGroup heading="Actions">
          <CommandItem onSelect={() => run(onNewChat)}>
            <Plus className="h-4 w-4 text-muted-foreground" />
            <span>New chat</span>
          </CommandItem>
          <CommandItem onSelect={() => run(onAddWorkspace)}>
            <FolderPlus className="h-4 w-4 text-muted-foreground" />
            <span>Add workspace…</span>
          </CommandItem>
          <CommandItem onSelect={() => run(() => navigate('/settings'))}>
            <Settings className="h-4 w-4 text-muted-foreground" />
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
            <FolderCode className="h-4 w-4 text-muted-foreground" />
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
            <GitBranch className="h-4 w-4 text-muted-foreground" />
            <span>Open source control</span>
          </CommandItem>
          <CommandItem onSelect={() => run(() => openDockTab('terminal'))}>
            <Terminal className="h-4 w-4 text-muted-foreground" />
            <span>Open interactive terminal</span>
          </CommandItem>
          <CommandItem onSelect={() => run(() => openDockTab('run'))}>
            <Play className="h-4 w-4 text-muted-foreground" />
            <span>Open project Run panel</span>
          </CommandItem>
        </CommandGroup>

        {liveSessions.length > 0 && (
          <CommandGroup heading="Recent chats">
            {liveSessions.map((s) => (
              <CommandItem key={s.id} value={`${s.title} ${s.workspaceName ?? ''} ${s.id}`} onSelect={() => run(() => navigate(`/session/${s.id}`))}>
                <MessageSquare className="h-4 w-4 text-muted-foreground" />
                <span className="truncate">{s.title}</span>
                {s.workspaceName && <span className="ml-auto text-xs text-muted-foreground">{s.workspaceName}</span>}
              </CommandItem>
            ))}
          </CommandGroup>
        )}

        {(wsData?.workspaces.length ?? 0) > 0 && (
          <CommandGroup heading="Workspaces">
            {wsData!.workspaces.map((ws) => (
              <CommandItem key={ws.id} value={`workspace ${ws.name} ${ws.root}`} onSelect={() => run(() => onSwitchWorkspace(ws.id))}>
                <FolderRoot className="h-4 w-4 text-muted-foreground" />
                <span className="truncate">{ws.name}</span>
                <span className="ml-auto max-w-[200px] truncate font-mono text-xs text-muted-foreground">{ws.root}</span>
              </CommandItem>
            ))}
          </CommandGroup>
        )}

        <CommandGroup heading="Appearance">
          <CommandItem onSelect={() => run(() => setTheme('light'))}>
            <Sun className="h-4 w-4 text-muted-foreground" />
            <span>Theme: Light</span>
          </CommandItem>
          <CommandItem onSelect={() => run(() => setTheme('dark'))}>
            <Moon className="h-4 w-4 text-muted-foreground" />
            <span>Theme: Dark</span>
          </CommandItem>
          <CommandItem onSelect={() => run(() => setTheme('system'))}>
            <Monitor className="h-4 w-4 text-muted-foreground" />
            <span>Theme: Match system</span>
          </CommandItem>
        </CommandGroup>
      </CommandList>
    </CommandDialog>
  );
}
