import {type ReactNode, useEffect, useRef, useState} from 'react';
import {Box, useBoxMetrics, useInput, useStdin} from 'ink';

interface ScrollViewProps {
  children: ReactNode;
  /** Whether this viewport owns PgUp/PgDn/Home/End plus non-follow arrow scrolling. */
  isActive?: boolean;
  /** Increment to pin a following viewport back to the newest content. */
  follow?: number;
  /** Chat-style auto-follow: starts pinned at the bottom and keeps following new output. */
  followBottom?: boolean;
  height?: number;
  flexGrow?: number;
  paddingX?: number;
  allowEdgeJumpRef?: {current: boolean};
  onScrollBackChange?: (lines: number) => void;
}

/**
 * Ink 8 scroll container built on measured layout and contentOffsetY. Using Ink's own
 * layout means wrapped markdown/tool output scrolls correctly without manual line math.
 */
export function ScrollView({
  children,
  isActive = true,
  follow = 0,
  followBottom = false,
  height,
  flexGrow = 1,
  paddingX = 0,
  allowEdgeJumpRef,
  onScrollBackChange,
}: ScrollViewProps) {
  const {stdin} = useStdin();
  const viewportRef = useRef(null);
  const contentRef = useRef(null);
  const viewport = useBoxMetrics(viewportRef);
  const content = useBoxMetrics(contentRef);
  const maxScroll = Math.max(0, content.height - viewport.clientHeight);
  const [scroll, setScroll] = useState(0);
  const [pinned, setPinned] = useState(followBottom);

  useEffect(() => {
    onScrollBackChange?.(followBottom ? Math.max(0, maxScroll - scroll) : 0);
  }, [followBottom, maxScroll, onScrollBackChange, scroll]);

  useEffect(() => {
    if (followBottom && follow > 0) {
      setPinned(true);
      setScroll(maxScroll);
    }
  }, [follow, followBottom, maxScroll]);

  useEffect(() => {
    if (followBottom && pinned) setScroll(maxScroll);
    else setScroll(current => Math.min(current, maxScroll));
  }, [followBottom, pinned, maxScroll]);

  useEffect(() => {
    if (!isActive) return;
    const onData = (chunk: string | Buffer): void => {
      const raw = typeof chunk === 'string' ? chunk : chunk.toString('utf8');
      // SGR mouse wheel reports: ESC [ < 64/65 ; col ; row M/m. Wheel up is 64.
      for (const match of raw.matchAll(/\x1b\[<(\d+);\d+;\d+[Mm]/g)) {
        const button = Number(match[1]);
        if (button === 64) {
          setPinned(false);
          setScroll(current => Math.max(0, Math.min(current, maxScroll) - 3));
        } else if (button === 65) {
          setScroll(current => {
            const next = Math.min(maxScroll, Math.min(current, maxScroll) + 3);
            if (followBottom && next >= maxScroll) setPinned(true);
            return next;
          });
        }
      }
    };
    stdin.on('data', onData);
    return () => {
      stdin.off('data', onData);
    };
  }, [followBottom, isActive, maxScroll, stdin]);

  useInput(
    (_input, key) => {
      if (key.pageUp) {
        setPinned(false);
        setScroll(current => Math.max(0, Math.min(current, maxScroll) - 12));
      } else if (key.pageDown) {
        setScroll(current => {
          const next = Math.min(maxScroll, Math.min(current, maxScroll) + 12);
          if (followBottom && next >= maxScroll) setPinned(true);
          return next;
        });
      } else if (key.home && (!followBottom || (allowEdgeJumpRef?.current ?? true))) {
        if (followBottom) setPinned(false);
        setScroll(0);
      } else if (key.end && (!followBottom || (allowEdgeJumpRef?.current ?? true))) {
        if (followBottom) setPinned(true);
        setScroll(maxScroll);
      } else if (followBottom && key.shift && key.upArrow) {
        setPinned(false);
        setScroll(current => Math.max(0, Math.min(current, maxScroll) - 1));
      } else if (followBottom && key.shift && key.downArrow) {
        setScroll(current => {
          const next = Math.min(maxScroll, Math.min(current, maxScroll) + 1);
          if (next >= maxScroll) setPinned(true);
          return next;
        });
      } else if (!followBottom && key.upArrow) {
        setScroll(current => Math.max(0, current - 1));
      } else if (!followBottom && key.downArrow) {
        setScroll(current => Math.min(maxScroll, current + 1));
      }
    },
    {isActive},
  );

  return (
    <Box
      ref={viewportRef}
      height={height}
      flexGrow={height === undefined ? flexGrow : undefined}
      flexShrink={1}
      minHeight={0}
      overflow="hidden"
      contentOffsetY={scroll}
      flexDirection="column"
      paddingX={paddingX}
    >
      <Box ref={contentRef} flexDirection="column" flexShrink={0}>
        {children}
      </Box>
    </Box>
  );
}
