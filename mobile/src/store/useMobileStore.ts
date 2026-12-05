import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import { Platform } from 'react-native';
import * as SecureStore from 'expo-secure-store';
import { OBSIDIAN_PALETTE, PAPER_PALETTE, type MobilePalette } from '../theme';
import type { MobileEnvironment, RelayAccount } from '../api/types';

const STORAGE_KEY = 'blazorly_mobile_state_v1';

interface PersistedMobileState {
  themeMode: 'dark' | 'light';
  activeEnvironmentId: string | null;
  environments: MobileEnvironment[];
  relayAccount: RelayAccount | null;
  activeWorkspaceByEnv: Record<string, string>;
  activeSessionByEnv: Record<string, string>;
}

const DEFAULT_STATE: PersistedMobileState = {
  themeMode: 'dark',
  activeEnvironmentId: null,
  environments: [],
  relayAccount: null,
  activeWorkspaceByEnv: {},
  activeSessionByEnv: {},
};

async function readPersistentState(): Promise<PersistedMobileState> {
  try {
    if (Platform.OS === 'web') {
      const raw = typeof localStorage !== 'undefined' ? localStorage.getItem(STORAGE_KEY) : null;
      return raw ? { ...DEFAULT_STATE, ...(JSON.parse(raw) as Partial<PersistedMobileState>) } : DEFAULT_STATE;
    }
    const raw = await SecureStore.getItemAsync(STORAGE_KEY);
    return raw ? { ...DEFAULT_STATE, ...(JSON.parse(raw) as Partial<PersistedMobileState>) } : DEFAULT_STATE;
  } catch {
    return DEFAULT_STATE;
  }
}

async function writePersistentState(state: PersistedMobileState): Promise<void> {
  try {
    const serialized = JSON.stringify(state);
    if (Platform.OS === 'web') {
      if (typeof localStorage !== 'undefined') localStorage.setItem(STORAGE_KEY, serialized);
      return;
    }
    await SecureStore.setItemAsync(STORAGE_KEY, serialized);
  } catch {
    // SecureStore item size / simulator fallback
  }
}

interface MobileStoreContextValue {
  hydrated: boolean;
  palette: MobilePalette;
  themeMode: 'dark' | 'light';
  toggleTheme: () => void;
  environments: MobileEnvironment[];
  activeEnv: MobileEnvironment | null;
  relayAccount: RelayAccount | null;
  activeWorkspaceId: string | null;
  activeSessionId: string | null;
  selectEnvironment: (id: string) => void;
  upsertEnvironment: (env: MobileEnvironment, makeActive?: boolean) => void;
  removeEnvironment: (id: string) => void;
  setRelayAccount: (account: RelayAccount | null) => void;
  mergeRelayEnvironments: (
    envs: {
      id: string;
      name: string;
      platform: string;
      version: string;
      lanUrl?: string;
      online: boolean;
      lastSeenAtMs: number;
      proxyBaseUrl: string;
    }[],
    accountToken: string,
  ) => void;
  setActiveWorkspace: (workspaceId: string) => void;
  setActiveSession: (sessionId: string | null) => void;
}

const MobileStoreContext = createContext<MobileStoreContextValue | null>(null);

export function MobileStoreProvider({ children }: { children: React.ReactNode }) {
  const [hydrated, setHydrated] = useState(false);
  const [state, setState] = useState<PersistedMobileState>(DEFAULT_STATE);

  useEffect(() => {
    readPersistentState().then((loaded) => {
      setState(loaded);
      setHydrated(true);
    });
  }, []);

  const update = useCallback((updater: (prev: PersistedMobileState) => PersistedMobileState) => {
    setState((prev) => {
      const next = updater(prev);
      void writePersistentState(next);
      return next;
    });
  }, []);

  const activeEnv = useMemo(
    () =>
      state.environments.find((e) => e.id === state.activeEnvironmentId) ??
      state.environments[0] ??
      null,
    [state.environments, state.activeEnvironmentId],
  );

  const activeWorkspaceId = activeEnv ? state.activeWorkspaceByEnv[activeEnv.id] ?? null : null;
  const activeSessionId = activeEnv ? state.activeSessionByEnv[activeEnv.id] ?? null : null;

  const value = useMemo<MobileStoreContextValue>(
    () => ({
      hydrated,
      palette: state.themeMode === 'dark' ? OBSIDIAN_PALETTE : PAPER_PALETTE,
      themeMode: state.themeMode,
      toggleTheme: () =>
        update((prev) => ({ ...prev, themeMode: prev.themeMode === 'dark' ? 'light' : 'dark' })),
      environments: state.environments,
      activeEnv,
      relayAccount: state.relayAccount,
      activeWorkspaceId,
      activeSessionId,
      selectEnvironment: (id) => update((prev) => ({ ...prev, activeEnvironmentId: id })),
      upsertEnvironment: (env, makeActive = true) =>
        update((prev) => {
          const idx = prev.environments.findIndex((e) => e.id === env.id);
          const next = [...prev.environments];
          if (idx >= 0) next[idx] = { ...next[idx], ...env };
          else next.push(env);
          return {
            ...prev,
            environments: next,
            activeEnvironmentId: makeActive ? env.id : prev.activeEnvironmentId ?? env.id,
          };
        }),
      removeEnvironment: (id) =>
        update((prev) => {
          const next = prev.environments.filter((e) => e.id !== id);
          return {
            ...prev,
            environments: next,
            activeEnvironmentId:
              prev.activeEnvironmentId === id ? next[0]?.id ?? null : prev.activeEnvironmentId,
          };
        }),
      setRelayAccount: (account) =>
        update((prev) => {
          if (!account) {
            const directOnly = prev.environments.filter((e) => e.via !== 'relay');
            return {
              ...prev,
              relayAccount: null,
              environments: directOnly,
              activeEnvironmentId: directOnly.some((e) => e.id === prev.activeEnvironmentId)
                ? prev.activeEnvironmentId
                : directOnly[0]?.id ?? null,
            };
          }
          return { ...prev, relayAccount: account };
        }),
      mergeRelayEnvironments: (relayEnvs, accountToken) =>
        update((prev) => {
          const directOnly = prev.environments.filter((e) => e.via !== 'relay');
          const synced: MobileEnvironment[] = relayEnvs.map((re) => ({
            id: `relay:${re.id}`,
            name: re.name,
            baseUrl: re.proxyBaseUrl.replace(/\/+$/, ''),
            token: accountToken,
            via: 'relay',
            platform: re.platform,
            version: re.version,
            online: re.online,
            lanUrl: re.lanUrl,
            lastSeenAtMs: re.lastSeenAtMs,
          }));
          const combined = [...synced, ...directOnly];
          return {
            ...prev,
            environments: combined,
            activeEnvironmentId:
              combined.some((e) => e.id === prev.activeEnvironmentId)
                ? prev.activeEnvironmentId
                : combined[0]?.id ?? null,
          };
        }),
      setActiveWorkspace: (workspaceId) => {
        if (!activeEnv) return;
        update((prev) => ({
          ...prev,
          activeWorkspaceByEnv: { ...prev.activeWorkspaceByEnv, [activeEnv.id]: workspaceId },
        }));
      },
      setActiveSession: (sessionId) => {
        if (!activeEnv) return;
        update((prev) => {
          const nextMap = { ...prev.activeSessionByEnv };
          if (sessionId) nextMap[activeEnv.id] = sessionId;
          else delete nextMap[activeEnv.id];
          return { ...prev, activeSessionByEnv: nextMap };
        });
      },
    }),
    [hydrated, state, activeEnv, activeWorkspaceId, activeSessionId, update],
  );

  return React.createElement(MobileStoreContext.Provider, { value }, children);
}

export function useMobileStore(): MobileStoreContextValue {
  const ctx = useContext(MobileStoreContext);
  if (!ctx) throw new Error('useMobileStore must be used inside MobileStoreProvider');
  return ctx;
}
