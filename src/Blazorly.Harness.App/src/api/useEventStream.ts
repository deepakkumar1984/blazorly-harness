import { useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';

export type ConnectionState = 'connecting' | 'connected' | 'reconnecting';

interface EventEnvelope {
  type?: string;
  sessionId?: string;
  event?: {
    Type?: string;
    type?: string;
    Seq?: number;
    seq?: number;
  };
}

/**
 * Maintains a resilient WebSocket connection to /api/events with exponential backoff.
 * Coalesces high-frequency streaming chunks into ~120ms snapshot refreshes so React stays
 * buttery smooth without dropping live updates or pending interactions.
 */
export function useEventStream(activeSessionId?: string) {
  const queryClient = useQueryClient();
  const [status, setStatus] = useState<ConnectionState>('connecting');
  const activeSessionRef = useRef(activeSessionId);
  activeSessionRef.current = activeSessionId;

  useEffect(() => {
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
      const proto = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
      const url = `${proto}//${window.location.host}/api/events?replay=false`;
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
        // Refresh active view after reconnect so nothing was missed while offline.
        if (activeSessionRef.current) {
          queryClient.invalidateQueries({ queryKey: ['session', activeSessionRef.current] });
        }
        queryClient.invalidateQueries({ queryKey: ['sessions'] });
      };

      socket.onmessage = (ev) => {
        try {
          const msg = JSON.parse(String(ev.data)) as EventEnvelope;
          const sid = msg.sessionId;
          const evType = msg.event?.Type ?? msg.event?.type ?? '';
          if (!sid) return;

          const isUrgent =
            evType.startsWith('ui/') ||
            evType === 'turn/start' ||
            evType === 'turn/end' ||
            evType === 'session/title' ||
            evType === 'sandbox/mode' ||
            evType === 'command/done';

          if (sid === activeSessionRef.current) {
            scheduleSessionRefresh(sid, isUrgent);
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
  }, [queryClient]);

  return status;
}
