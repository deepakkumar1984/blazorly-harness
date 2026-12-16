import { useQuery } from '@tanstack/react-query';
import { api } from './client';
import type { UpdateStatus } from './types';

export interface UpdateStatusInfo {
  data: UpdateStatus | undefined;
  state: string;
  isAvailable: boolean;
  isReadyToRestart: boolean;
  isUpdating: boolean;
  hasUpdate: boolean;
  latestVersion: string | null;
  currentVersion: string | null;
}

export function useUpdateStatus(): UpdateStatusInfo {
  const { data } = useQuery({
    queryKey: ['update-status'],
    queryFn: api.getUpdateStatus,
    staleTime: 60_000,
    refetchOnWindowFocus: true,
    refetchInterval: (q) => {
      const st = q.state.data?.state?.toLowerCase();
      if (st === 'updating') return 1_500;
      if (!st || st === 'unknown' || st === 'checking') return 15_000;
      return 15 * 60_000;
    },
  });

  const state = (data?.state ?? 'unknown').toLowerCase();
  const isAvailable = state === 'available';
  const isReadyToRestart = state === 'ready_to_restart' || state === 'readytorestart';
  const isUpdating = state === 'updating';
  const hasUpdate = isAvailable || isReadyToRestart;

  return {
    data,
    state,
    isAvailable,
    isReadyToRestart,
    isUpdating,
    hasUpdate,
    latestVersion: data?.latestVersion ?? null,
    currentVersion: data?.displayVersion ?? null,
  };
}
