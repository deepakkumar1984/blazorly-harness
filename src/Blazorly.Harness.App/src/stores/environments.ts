import { create } from 'zustand';
import { persist } from 'zustand/middleware';

export interface SavedEnvironment {
  id: string;
  name: string;
  baseUrl: string;
  token: string;
  platform?: string;
  version?: string;
  via: 'direct' | 'relay';
  online?: boolean;
  lanUrl?: string;
  lastSeenAtMs?: number;
}

export interface RelayClientAccount {
  relayUrl: string;
  token: string;
  email: string;
  displayName?: string;
  syncedAt?: number;
}

interface EnvironmentState {
  activeEnvironmentId: string; // 'local' for current origin, or SavedEnvironment.id
  localOriginToken: string | null;
  environments: SavedEnvironment[];
  relayAccount: RelayClientAccount | null;
  authRequired: boolean;

  setActiveEnvironment: (id: string) => void;
  setLocalOriginToken: (token: string | null) => void;
  upsertEnvironment: (env: SavedEnvironment) => void;
  removeEnvironment: (id: string) => void;
  setRelayAccount: (account: RelayClientAccount | null) => void;
  mergeRelayEnvironments: (
    relayEnvs: {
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
  setAuthRequired: (required: boolean) => void;
}

export const useEnvironmentStore = create<EnvironmentState>()(
  persist(
    (set, get) => ({
      activeEnvironmentId: 'local',
      localOriginToken: null,
      environments: [],
      relayAccount: null,
      authRequired: false,

      setActiveEnvironment: (id) =>
        set({
          activeEnvironmentId: id,
          authRequired: false,
        }),

      setLocalOriginToken: (token) =>
        set({
          localOriginToken: token,
          authRequired: false,
        }),

      upsertEnvironment: (env) =>
        set((state) => {
          const cleanUrl = env.baseUrl.replace(/\/+$/, '');
          const normalized: SavedEnvironment = { ...env, baseUrl: cleanUrl };
          const idx = state.environments.findIndex((e) => e.id === normalized.id);
          const next = [...state.environments];
          if (idx >= 0) next[idx] = { ...next[idx], ...normalized };
          else next.push(normalized);
          return { environments: next, authRequired: false };
        }),

      removeEnvironment: (id) =>
        set((state) => {
          const next = state.environments.filter((e) => e.id !== id);
          return {
            environments: next,
            activeEnvironmentId: state.activeEnvironmentId === id ? 'local' : state.activeEnvironmentId,
          };
        }),

      setRelayAccount: (account) =>
        set((state) => {
          if (!account) {
            const directOnly = state.environments.filter((e) => e.via !== 'relay');
            const activeStillExists =
              state.activeEnvironmentId === 'local' || directOnly.some((e) => e.id === state.activeEnvironmentId);
            return {
              relayAccount: null,
              environments: directOnly,
              activeEnvironmentId: activeStillExists ? state.activeEnvironmentId : 'local',
            };
          }
          return {
            relayAccount: {
              ...account,
              relayUrl: account.relayUrl.replace(/\/+$/, ''),
            },
          };
        }),

      mergeRelayEnvironments: (relayEnvs, accountToken) =>
        set((state) => {
          const directOnly = state.environments.filter((e) => e.via !== 'relay');
          const synced: SavedEnvironment[] = relayEnvs.map((re) => ({
            id: `relay:${re.id}`,
            name: re.name,
            baseUrl: re.proxyBaseUrl.replace(/\/+$/, ''),
            token: accountToken,
            platform: re.platform,
            version: re.version,
            via: 'relay',
            online: re.online,
            lanUrl: re.lanUrl,
            lastSeenAtMs: re.lastSeenAtMs,
          }));
          const combined = [...synced, ...directOnly];
          const activeValid =
            state.activeEnvironmentId === 'local' ||
            combined.some((e) => e.id === state.activeEnvironmentId);
          return {
            environments: combined,
            activeEnvironmentId: activeValid ? state.activeEnvironmentId : 'local',
            relayAccount: state.relayAccount
              ? { ...state.relayAccount, syncedAt: Date.now() }
              : null,
          };
        }),

      setAuthRequired: (required) => {
        if (get().authRequired !== required) {
          set({ authRequired: required });
        }
      },
    }),
    {
      name: 'blazorly.app.environments',
      partialize: (state) => ({
        activeEnvironmentId: state.activeEnvironmentId,
        localOriginToken: state.localOriginToken,
        environments: state.environments,
        relayAccount: state.relayAccount,
      }),
    },
  ),
);

export function getActiveEnvironmentTarget(): {
  isRemote: boolean;
  id: string;
  name: string;
  baseUrl: string;
  token: string | null;
  via: 'local' | 'direct' | 'relay';
} {
  const state = useEnvironmentStore.getState();
  if (state.activeEnvironmentId !== 'local') {
    const found = state.environments.find((e) => e.id === state.activeEnvironmentId);
    if (found) {
      return {
        isRemote: true,
        id: found.id,
        name: found.name,
        baseUrl: found.baseUrl.replace(/\/+$/, ''),
        token: found.token,
        via: found.via,
      };
    }
  }
  return {
    isRemote: false,
    id: 'local',
    name: 'This machine',
    baseUrl: '',
    token: state.localOriginToken,
    via: 'local',
  };
}
