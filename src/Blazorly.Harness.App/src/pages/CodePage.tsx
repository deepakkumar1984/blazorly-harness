import { useOutletContext } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { Code2, MessageSquarePlus } from 'lucide-react';
import { api } from '@/api/client';
import { CodeWorkspace } from '@/components/editor/CodeWorkspace';
import type { AppShellContext } from '@/components/layout/AppShell';
import { ThreeDButton } from '@/components/opensource-ui';
import { useWorkspaceStore } from '@/stores/workspace';

export function CodePage() {
  const { createNewChat } = useOutletContext<AppShellContext>();
  const activeWorkspaceId = useWorkspaceStore((s) => s.activeWorkspaceId);
  const activeFile = useWorkspaceStore((s) => s.activeFile);
  const activeGitDiff = useWorkspaceStore((s) => s.activeGitDiff);

  const { data: wsData } = useQuery({
    queryKey: ['workspaces'],
    queryFn: api.listWorkspaces,
  });

  const targetWsId = activeGitDiff?.workspaceId ?? activeFile?.workspaceId ?? activeWorkspaceId;
  const workspace = wsData?.workspaces.find((w) => w.id === targetWsId) ?? null;

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden bg-background">
      <header className="flex h-12 shrink-0 items-center justify-between gap-3 border-b border-neutral-200 bg-white px-4">
        <div className="flex min-w-0 items-center gap-2">
          <Code2 className="h-4 w-4 shrink-0 text-neutral-400" />
          <h1
            className="truncate text-sm font-semibold tracking-tight text-neutral-900"
            title={workspace?.root}
          >
            {workspace?.name ?? 'Workspace editor'}
          </h1>
        </div>
        <ThreeDButton size="xs" onClick={() => void createNewChat()}>
          <MessageSquarePlus className="h-3.5 w-3.5" />
          New chat
        </ThreeDButton>
      </header>

      <CodeWorkspace />
    </div>
  );
}
