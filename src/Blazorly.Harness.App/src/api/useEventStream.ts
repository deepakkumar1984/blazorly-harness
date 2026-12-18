import { useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { getActiveEnvironmentTarget, useEnvironmentStore } from '@/stores/environments';

export type ConnectionState = 'connecting' | 'connected' | 'reconnecting';

interface EventEnvelope {
  type?: string;
  sessionId?: string;
  event?: {
    Type?: string;
    type?: string;
    Seq?: number;
    seq?: number;
    data?: Record<string, unknown>;
  };
}

function buildEventsWebSocketUrl(): string {
  const target = getActiveEnvironmentTarget();
  const tokenParam = target.token ? `&token=${encodeURIComponent(target.token)}` : '';
  if (target.isRemote) {
    let wsBase = target.baseUrl;
    if (wsBase.startsWith('https://')) wsBase = 'wss://' + wsBase.slice('https://'.length);
    else if (wsBase.startsWith('http://')) wsBase = 'ws://' + wsBase.slice('http://'.length);
    return `${wsBase}/api/events?replay=false${tokenParam}`;
  }
  const proto = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
  return `${proto}//${window.location.host}/api/events?replay=false${tokenParam}`;
}

/**
 * Maintains a resilient WebSocket connection to /api/events with exponential backoff,
 * seamlessly following active environment switches (local, direct remote, or relay).
 */
export function useEventStream(activeSessionId?: string) {
  const queryClient = useQueryClient();
  const [status, setStatus] = useState<ConnectionState>('connecting');
  const activeSessionRef = useRef(activeSessionId);
  activeSessionRef.current = activeSessionId;

  const activeEnvId = useEnvironmentStore((s) => s.activeEnvironmentId);
  const localToken = useEnvironmentStore((s) => s.localOriginToken);
  const authRequired = useEnvironmentStore((s) => s.authRequired);
  const activeEnvUrl = useEnvironmentStore((s) =>
    s.activeEnvironmentId === 'local'
      ? ''
      : s.environments.find((e) => e.id === s.activeEnvironmentId)?.baseUrl ?? '',
  );
  const activeEnvToken = useEnvironmentStore((s) =>
    s.activeEnvironmentId === 'local'
      ? s.localOriginToken
      : s.environments.find((e) => e.id === s.activeEnvironmentId)?.token ?? null,
  );

  useEffect(() => {
    if (authRequired) {
      setStatus('reconnecting');
      return;
    }

    let closed = false;
    let socket: WebSocket | null = null;
    let reconnectTimer: number | null = null;
    let attempt = 0;

    let sessionDirtyTimer: number | null = null;
    let summaryDirtyTimer: number | null = null;
    const dirtySessions = new Set<string>();

    const flushSessions = () => {
      sessionDirtyTimer = null;
      const ids = Array.from(dirtySessions);
      dirtySessions.clear();
      for (const id of ids) {
        queryClient.invalidateQueries({ queryKey: ['session', id] });
      }
    };

    const scheduleSessionRefresh = (sessionId: string, immediate = false) => {
      dirtySessions.add(sessionId);
      if (immediate) {
        if (sessionDirtyTimer !== null) window.clearTimeout(sessionDirtyTimer);
        flushSessions();
        return;
      }
      if (sessionDirtyTimer === null) {
        sessionDirtyTimer = window.setTimeout(flushSessions, 120);
      }
    };

    const scheduleSummaryRefresh = () => {
      if (summaryDirtyTimer === null) {
        summaryDirtyTimer = window.setTimeout(() => {
          summaryDirtyTimer = null;
          queryClient.invalidateQueries({ queryKey: ['sessions'] });
        }, 450);
      }
    };

    const connect = () => {
      if (closed) return;
      const url = buildEventsWebSocketUrl();
      setStatus(attempt === 0 ? 'connecting' : 'reconnecting');

      try {
        socket = new WebSocket(url);
      } catch {
        scheduleReconnect();
        return;
      }

      socket.onopen = () => {
        attempt = 0;
        setStatus('connected');
        if (activeSessionRef.current) {
          queryClient.invalidateQueries({ queryKey: ['session', activeSessionRef.current] });
        }
        queryClient.invalidateQueries({ queryKey: ['sessions'] });
        queryClient.invalidateQueries({ queryKey: ['update-status'] });
      };

      socket.onmessage = (ev) => {
        try {
          const msg = JSON.parse(String(ev.data)) as EventEnvelope;
          const sid = msg.sessionId;
          const evType = msg.event?.Type ?? msg.event?.type ?? '';
          if (evType === 'ui/update-status') {
            void queryClient.invalidateQueries({ queryKey: ['update-status'] });
            return;
          }
          if (!sid) return;

          const isUrgent =
            evType.startsWith('ui/') ||
            evType === 'turn/start' ||
            evType === 'turn/end' ||
            evType === 'session/title' ||
            evType === 'session/route' ||
            evType === 'sandbox/mode' ||
            evType === 'llm/retry' ||
            evType === 'command/done';

          if (sid === activeSessionRef.current) {
            scheduleSessionRefresh(sid, isUrgent);
            if (evType === 'llm/retry') {
              const data = msg.event?.data;
              const fromEffort = typeof data?.reasoningEffortFrom === 'string' ? data.reasoningEffortFrom : null;
              if (fromEffort) {
                const toEffort = typeof data?.reasoningEffortTo === 'string' && data.reasoningEffortTo.length > 0
                  ? data.reasoningEffortTo
                  : null;
                const temporary = data?.temporary === true;
                if (temporary) {
                  toast.warning(
                    `Provider rejected reasoning effort "${fromEffort}" on this step; retried at ${toEffort ? `"${toEffort}"` : 'provider default'} and kept "${fromEffort}" for later steps.`,
                  );
                } else if (toEffort) {
                  toast.warning(
                    `Provider rejected reasoning effort "${fromEffort}"; stepped down to "${toEffort}" for this chat.`,
                  );
                } else {
                  toast.warning(
                    `Provider rejected reasoning effort "${fromEffort}"; fell back to provider default for this chat.`,
                  );
                }
              }
            }
          }

          if (
            evType === 'turn/start' ||
            evType === 'turn/end' ||
            evType === 'session/title' ||
            evType === 'user/message'
          ) {
            scheduleSummaryRefresh();
          }
        } catch {
          // ignore malformed frames
        }
      };

      socket.onclose = () => {
        if (!closed) scheduleReconnect();
      };

      socket.onerror = () => {
        try {
          socket?.close();
        } catch {
          // ignore
        }
      };
    };

    const scheduleReconnect = () => {
      if (closed) return;
      setStatus('reconnecting');
      const delay = Math.min(10_000, 400 * Math.pow(1.6, attempt));
      attempt += 1;
      reconnectTimer = window.setTimeout(connect, delay);
    };

    connect();

    return () => {
      closed = true;
      if (reconnectTimer !== null) window.clearTimeout(reconnectTimer);
      if (sessionDirtyTimer !== null) window.clearTimeout(sessionDirtyTimer);
      if (summaryDirtyTimer !== null) window.clearTimeout(summaryDirtyTimer);
      try {
        socket?.close();
      } catch {
        // ignore
      }
    };
  }, [queryClient, activeEnvId, activeEnvUrl, activeEnvToken, localToken, authRequired]);

  return status;
}
