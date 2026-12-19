import { create } from 'zustand';
import { persist } from 'zustand/middleware';

export type SidebarSection = 'chats' | 'files' | 'changes';
export type SessionViewMode = 'chat' | 'trajectory' | 'code' | 'receipt';
export type DockTab = 'terminal' | 'run';

export interface PendingAttachment {
  id: string;
  fileName: string;
  kind: string;
}

export interface ChatDraft {
  text: string;
  attachments: PendingAttachment[];
}

export interface OpenTab {
  key: string;
  kind: 'chat' | 'file';
  title: string;
  sessionId?: string;
  filePath?: string;
  workspaceId?: string;
  dirty?: boolean;
}

export interface ActiveGitDiff {
  workspaceId: string;
  path: string;
  staged: boolean;
  untracked: boolean;
}

interface WorkspaceUiStore {
  sidebarOpen: boolean;
  sidebarSection: SidebarSection;
  rightRailOpen: boolean;
  sessionView: SessionViewMode;
  activeWorkspaceId: string | null;
  openTabs: OpenTab[];
  activeTabKey: string | null;
  activeFile: { workspaceId: string; path: string } | null;
  activeGitDiff: ActiveGitDiff | null;
  drafts: Record<string, ChatDraft>;

  // Bottom dock (Terminal / Run)
  dockOpen: boolean;
  dockTab: DockTab;
  dockHeight: number;
  selectedRunId: string | null;

  setSidebarOpen: (open: boolean) => void;
  setSidebarSection: (section: SidebarSection) => void;
  setRightRailOpen: (open: boolean) => void;
  setSessionView: (view: SessionViewMode) => void;
  setActiveWorkspaceId: (id: string | null) => void;

  openChatTab: (sessionId: string, title: string, workspaceId?: string) => void;
  updateChatTabTitle: (sessionId: string, title: string) => void;
  openFileTab: (workspaceId: string, filePath: string) => void;
  setFileTabDirty: (workspaceId: string, filePath: string, dirty: boolean) => void;
  renameFileTab: (workspaceId: string, oldPath: string, newPath: string) => void;
  closeFileTabByPath: (workspaceId: string, filePath: string) => void;
  closeTab: (key: string) => OpenTab | null;
  closeAllTabs: () => void;

  openGitDiff: (diff: ActiveGitDiff) => void;
  closeGitDiff: () => void;

  setDockOpen: (open: boolean) => void;
  openDockTab: (tab: DockTab) => void;
  setDockHeight: (height: number) => void;
  setSelectedRunId: (runId: string | null) => void;

  setDraftText: (sessionId: string, text: string) => void;
  addDraftAttachment: (sessionId: string, att: PendingAttachment) => void;
  removeDraftAttachment: (sessionId: string, attId: string) => void;
  clearDraft: (sessionId: string) => void;
}

export const chatTabKey = (sessionId: string) => `chat:${sessionId}`;
export const fileTabKey = (workspaceId: string, filePath: string) => `file:${workspaceId}:${filePath}`;

function fileBaseName(p: string) {
  const parts = p.split('/');
  return parts[parts.length - 1] || p;
}

export const useWorkspaceStore = create<WorkspaceUiStore>()(
  persist(
    (set, get) => ({
      sidebarOpen: true,
      sidebarSection: 'chats',
      rightRailOpen: true,
      sessionView: 'chat',
      activeWorkspaceId: null,
      openTabs: [],
      activeTabKey: null,
      activeFile: null,
      activeGitDiff: null,
      drafts: {},
      dockOpen: false,
      dockTab: 'terminal',
      dockHeight: 260,
      selectedRunId: null,

      setSidebarOpen: (sidebarOpen) => set({ sidebarOpen }),
      setSidebarSection: (sidebarSection) => set({ sidebarSection }),
      setRightRailOpen: (rightRailOpen) => set({ rightRailOpen }),
      setSessionView: (sessionView) =>
        set((state) => ({
          sessionView,
          activeGitDiff: sessionView === 'code' ? state.activeGitDiff : null,
        })),
      setActiveWorkspaceId: (activeWorkspaceId) => set({ activeWorkspaceId }),

      openChatTab: (sessionId, title, workspaceId) =>
        set((state) => {
          const key = chatTabKey(sessionId);
          const existing = state.openTabs.find((t) => t.key === key);
          if (existing) {
            const openTabs =
              existing.title !== title || existing.workspaceId !== workspaceId
                ? state.openTabs.map((t) => (t.key === key ? { ...t, title, workspaceId } : t))
                : state.openTabs;
            return { openTabs, activeTabKey: key };
          }
          return {
            openTabs: [...state.openTabs, { key, kind: 'chat', title, sessionId, workspaceId }],
            activeTabKey: key,
          };
        }),

      updateChatTabTitle: (sessionId, title) =>
        set((state) => {
          const key = chatTabKey(sessionId);
          if (!state.openTabs.some((t) => t.key === key && t.title !== title)) return state;
          return {
            openTabs: state.openTabs.map((t) => (t.key === key ? { ...t, title } : t)),
          };
        }),

      openFileTab: (workspaceId, filePath) =>
        set((state) => {
          const key = fileTabKey(workspaceId, filePath);
          const title = fileBaseName(filePath);
          const exists = state.openTabs.some((t) => t.key === key);
          return {
            openTabs: exists
              ? state.openTabs
              : [...state.openTabs, { key, kind: 'file', title, filePath, workspaceId, dirty: false }],
            activeTabKey: key,
            activeFile: { workspaceId, path: filePath },
            activeGitDiff: null,
            sessionView: 'code',
          };
        }),

      setFileTabDirty: (workspaceId, filePath, dirty) =>
        set((state) => {
          const key = fileTabKey(workspaceId, filePath);
          if (!state.openTabs.some((t) => t.key === key && t.dirty !== dirty)) return state;
          return {
            openTabs: state.openTabs.map((t) => (t.key === key ? { ...t, dirty } : t)),
          };
        }),

      renameFileTab: (workspaceId, oldPath, newPath) =>
        set((state) => {
          const oldKey = fileTabKey(workspaceId, oldPath);
          const newKey = fileTabKey(workspaceId, newPath);
          const newTitle = fileBaseName(newPath);
          const openTabs = state.openTabs.map((t) => {
            if (t.key === oldKey) {
              return { ...t, key: newKey, filePath: newPath, title: newTitle };
            }
            if (t.kind === 'file' && t.workspaceId === workspaceId && t.filePath?.startsWith(`${oldPath}/`)) {
              const remapped = `${newPath}${t.filePath.slice(oldPath.length)}`;
              return { ...t, key: fileTabKey(workspaceId, remapped), filePath: remapped, title: fileBaseName(remapped) };
            }
            return t;
          });
          const activeTabKey = state.activeTabKey === oldKey ? newKey : state.activeTabKey;
          const activeFile =
            state.activeFile?.workspaceId === workspaceId && state.activeFile.path === oldPath
              ? { workspaceId, path: newPath }
              : state.activeFile;
          return { openTabs, activeTabKey, activeFile };
        }),

      closeFileTabByPath: (workspaceId, filePath) =>
        set((state) => {
          const prefix = `${filePath}/`;
          const openTabs = state.openTabs.filter(
            (t) =>
              !(
                t.kind === 'file' &&
                t.workspaceId === workspaceId &&
                (t.filePath === filePath || t.filePath?.startsWith(prefix))
              ),
          );
          const activeStillOpen = openTabs.some((t) => t.key === state.activeTabKey);
          const nextTab = activeStillOpen ? null : openTabs[openTabs.length - 1] ?? null;
          const activeFileStillOpen =
            state.activeFile &&
            openTabs.some(
              (t) =>
                t.kind === 'file' &&
                t.workspaceId === state.activeFile!.workspaceId &&
                t.filePath === state.activeFile!.path,
            );
          return {
            openTabs,
            activeTabKey: activeStillOpen ? state.activeTabKey : nextTab?.key ?? null,
            activeFile: activeFileStillOpen
              ? state.activeFile
              : nextTab?.kind === 'file' && nextTab.workspaceId && nextTab.filePath
                ? { workspaceId: nextTab.workspaceId, path: nextTab.filePath }
                : null,
          };
        }),

      closeTab: (key) => {
        const state = get();
        const idx = state.openTabs.findIndex((t) => t.key === key);
        if (idx < 0) return null;
        const nextTabs = state.openTabs.filter((t) => t.key !== key);
        let nextActiveKey = state.activeTabKey;
        let nextActiveTab: OpenTab | null = null;
        if (state.activeTabKey === key) {
          nextActiveTab = nextTabs[Math.min(idx, nextTabs.length - 1)] ?? null;
          nextActiveKey = nextActiveTab?.key ?? null;
        } else {
          nextActiveTab = nextTabs.find((t) => t.key === nextActiveKey) ?? null;
        }
        const nextActiveFile =
          nextActiveTab?.kind === 'file' && nextActiveTab.workspaceId && nextActiveTab.filePath
            ? { workspaceId: nextActiveTab.workspaceId, path: nextActiveTab.filePath }
            : state.activeFile &&
                nextTabs.some(
                  (t) =>
                    t.kind === 'file' &&
                    t.workspaceId === state.activeFile!.workspaceId &&
                    t.filePath === state.activeFile!.path,
                )
              ? state.activeFile
              : null;
        set({
          openTabs: nextTabs,
          activeTabKey: nextActiveKey,
          activeFile: nextActiveFile,
          sessionView:
            nextActiveTab?.kind === 'chat'
              ? 'chat'
              : nextActiveTab?.kind === 'file'
                ? 'code'
                : state.sessionView,
        });
        return nextActiveTab;
      },

      closeAllTabs: () => set({ openTabs: [], activeTabKey: null, activeFile: null, activeGitDiff: null }),

      openGitDiff: (diff) => set({ activeGitDiff: diff, sessionView: 'code' }),
      closeGitDiff: () => set({ activeGitDiff: null }),

      setDockOpen: (dockOpen) => set({ dockOpen }),
      openDockTab: (dockTab) => set({ dockOpen: true, dockTab }),
      setDockHeight: (height) => set({ dockHeight: Math.min(560, Math.max(160, Math.round(height))) }),
      setSelectedRunId: (selectedRunId) => set({ selectedRunId }),

      setDraftText: (sessionId, text) =>
        set((state) => ({
          drafts: {
            ...state.drafts,
            [sessionId]: { text, attachments: state.drafts[sessionId]?.attachments ?? [] },
          },
        })),

      addDraftAttachment: (sessionId, att) =>
        set((state) => {
          const cur = state.drafts[sessionId] ?? { text: '', attachments: [] };
          if (cur.attachments.some((a) => a.id === att.id)) return state;
          return {
            drafts: {
              ...state.drafts,
              [sessionId]: { ...cur, attachments: [...cur.attachments, att] },
            },
          };
        }),

      removeDraftAttachment: (sessionId, attId) =>
        set((state) => {
          const cur = state.drafts[sessionId];
          if (!cur) return state;
          return {
            drafts: {
              ...state.drafts,
              [sessionId]: { ...cur, attachments: cur.attachments.filter((a) => a.id !== attId) },
            },
          };
        }),

      clearDraft: (sessionId) =>
        set((state) => {
          if (!state.drafts[sessionId]) return state;
          const next = { ...state.drafts };
          delete next[sessionId];
          return { drafts: next };
        }),
    }),
    {
      name: 'blazorly.app.workspace',
      partialize: (state) => ({
        sidebarOpen: state.sidebarOpen,
        rightRailOpen: state.rightRailOpen,
        activeWorkspaceId: state.activeWorkspaceId,
        openTabs: state.openTabs,
        activeTabKey: state.activeTabKey,
        activeFile: state.activeFile,
        dockHeight: state.dockHeight,
        drafts: state.drafts,
      }),
    },
  ),
);
