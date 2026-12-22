import {memo, useCallback, useEffect, useMemo, useRef, useState} from 'react';
import {Box, Text, useBoxMetrics, useInput, useStdin} from 'ink';
import type {SessionSnapshot, SystemInfo} from '../../src/api/types';
import {buildTranscript} from '../lib/transcript';

interface TranscriptProps {
  snapshot: SessionSnapshot;
  workspaceRoot: string;
  systemInfo: SystemInfo | null;
  isActive: boolean;
  follow: number;
  allowEdgeJumpRef: {current: boolean};
  expandedKeys: ReadonlySet<string>;
  selectedKey: string | null;
  onScrollBackChange?: (lines: number) => void;
}

/**
 * Virtualized transcript.
 *
 * A long session can hold thousands of wrapped rows. Rendering all of them through Ink
 * makes every keystroke and scroll event pay for Yoga layout and frame serialization over
 * the whole history. Instead we pre-wrap the conversation into terminal rows once per
 * snapshot/width and mount only the visible window, so history size no longer affects
 * typing latency.
 */
function TranscriptView({
  snapshot,
  workspaceRoot,
  systemInfo,
  isActive,
  follow,
  allowEdgeJumpRef,
  expandedKeys,
  selectedKey,
  onScrollBackChange,
}: TranscriptProps) {
  const viewportRef = useRef(null);
  const {width, height} = useBoxMetrics(viewportRef);
  const {stdin} = useStdin();
  const contentWidth = Math.max(16, Math.floor((width || 82) - 4));
  const {lines, anchors} = useMemo(
    () =>
      buildTranscript({
        snapshot,
        workspaceRoot,
        systemInfo,
        width: contentWidth,
        expandedKeys,
        selectedKey,
      }),
    [contentWidth, expandedKeys, selectedKey, snapshot, systemInfo, workspaceRoot],
  );
  const viewportHeight = Math.max(1, height || 24);
  const maxBack = Math.max(0, lines.length - viewportHeight);
  const [linesBack, setLinesBack] = useState(0);

  useEffect(() => {
    setLinesBack(0);
  }, [follow]);

  useEffect(() => {
    setLinesBack(current => Math.min(current, maxBack));
  }, [maxBack]);

  useEffect(() => {
    onScrollBackChange?.(Math.min(linesBack, maxBack));
  }, [linesBack, maxBack, onScrollBackChange]);

  // Bring a newly selected detail item into view, and keep its header visible while
  // expanding it. This intentionally runs only on selection/expansion changes — ordinary
  // streaming snapshot updates must not yank the reader back to a selection.
  useEffect(() => {
    if (!selectedKey) return;
    const anchor = anchors.get(selectedKey);
    if (anchor === undefined) return;
    setLinesBack(current => {
      const currentMax = Math.max(0, lines.length - viewportHeight);
      const clamped = Math.max(0, Math.min(current, currentMax));
      const viewStart = lines.length - viewportHeight - clamped;
      if (anchor >= viewStart && anchor < viewStart + viewportHeight) return clamped;
      const desiredStart =
        anchor < viewStart ? anchor : Math.max(0, anchor - Math.floor(viewportHeight / 3));
      return Math.max(0, Math.min(currentMax, lines.length - viewportHeight - desiredStart));
    });
  }, [selectedKey, expandedKeys, viewportHeight]);

  const scrollBy = useCallback(
    (delta: number) => {
      setLinesBack(current => Math.max(0, Math.min(maxBack, Math.min(current, maxBack) + delta)));
    },
    [maxBack],
  );

  const pageSize = Math.max(1, viewportHeight - 2);

  useInput(
    (_input, key) => {
      if (key.pageUp) {
        scrollBy(pageSize);
      } else if (key.pageDown) {
        scrollBy(-pageSize);
      } else if (key.home && allowEdgeJumpRef.current) {
        setLinesBack(maxBack);
      } else if (key.end && allowEdgeJumpRef.current) {
        setLinesBack(0);
      } else if (key.shift && key.upArrow) {
        scrollBy(1);
      } else if (key.shift && key.downArrow) {
        scrollBy(-1);
      }
    },
    {isActive},
  );

  // Ink 8 has no mouse hook. TuiApp enables SGR mouse mode; the active scroll surface parses
  // wheel records here. 64 = wheel up, 65 = wheel down.
  useEffect(() => {
    if (!isActive) return;
    const onData = (chunk: string | Buffer): void => {
      const raw = typeof chunk === 'string' ? chunk : chunk.toString('utf8');
      for (const match of raw.matchAll(/\x1b\[<(\d+);\d+;\d+[Mm]/g)) {
        const button = Number(match[1]);
        if (button === 64) scrollBy(3);
        else if (button === 65) scrollBy(-3);
      }
    };
    stdin.on('data', onData);
    return () => {
      stdin.off('data', onData);
    };
  }, [isActive, scrollBy, stdin]);

  const clampedBack = Math.min(linesBack, maxBack);
  const start = Math.max(0, lines.length - viewportHeight - clampedBack);
  const visible = lines.slice(start, start + viewportHeight);

  return (
    <Box
      ref={viewportRef}
      flexGrow={1}
      flexShrink={1}
      minHeight={0}
      overflow="hidden"
      flexDirection="column"
      paddingX={2}
    >
      {visible.map((line, index) => {
        const lineKey = start + index;
        if (line.length === 0) return <Text key={lineKey}> </Text>;
        return (
          <Text key={lineKey} wrap="truncate-end">
            {line.map((span, spanIndex) => (
              <Text
                key={spanIndex}
                color={span.style?.color}
                dimColor={span.style?.dim}
                bold={span.style?.bold}
                inverse={span.style?.inverse}
              >
                {span.text}
              </Text>
            ))}
          </Text>
        );
      })}
    </Box>
  );
}

export const Transcript = memo(TranscriptView);
