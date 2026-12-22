import type {ReactNode} from 'react';
import {Box, Text} from 'ink';
import type {SlashCommand} from '../../src/api/types';
import {toneColor, type UITone} from '../lib/theme';

export interface FlashState {
  text: string;
  tone: UITone;
}

interface ComposerProps {
  input: string;
  cursor: number;
  suggestions: SlashCommand[];
  menuIndex: number;
  menuVisible: boolean;
  busyText: string | null;
  flash: FlashState | null;
  queueCount: number;
  queueText: string | null;
  pendingHidden: number;
  footerNote?: string | null;
}

export function Composer({
  input,
  cursor,
  suggestions,
  menuIndex,
  menuVisible,
  busyText,
  flash,
  queueCount,
  queueText,
  pendingHidden,
  footerNote,
}: ComposerProps) {
  const menuRows = menuVisible && suggestions.length > 0
    ? menuWindow(suggestions, menuIndex, 7)
    : {rows: [], start: 0, end: 0};
  return (
    <Box flexDirection="column" flexShrink={0}>
      {busyText ? <Text color="yellow">◌ {busyText}…</Text> : null}
      {flash ? <Text color={toneColor(flash.tone)} wrap="wrap">{flash.text}</Text> : null}
      {queueCount > 0 ? (
        <Text color="yellow" wrap="truncate-end">
          QUEUED {queueCount}  {queueText ?? ''}
        </Text>
      ) : null}
      {pendingHidden > 0 ? (
        <Text color="yellow">
          {pendingHidden} pending request{pendingHidden === 1 ? '' : 's'} hidden · /pending to answer
        </Text>
      ) : null}
      {footerNote ? <Text dimColor wrap="truncate-end">{footerNote}</Text> : null}
      {menuRows.rows.map(({command, index}) => {
        const selected = index === menuIndex;
        const text = `› ${command.name}${command.args ? ` ${command.args}` : ''}  ${command.description}`;
        return selected ? (
          <Text key={command.name} inverse wrap="truncate-end">{text}</Text>
        ) : (
          <Text key={command.name} wrap="truncate-end">
            {'  '}
            <Text color="cyan">{command.name}</Text>
            {command.args ? <Text dimColor> {command.args}</Text> : null}
            <Text dimColor>  {command.description}</Text>
          </Text>
        );
      })}
      {menuVisible && suggestions.length > 7 ? (
        <Text dimColor>  /  {menuRows.start + 1}–{menuRows.end} of {suggestions.length}</Text>
      ) : null}
      <Box
        borderStyle="single"
        borderLeft={false}
        borderRight={false}
        borderBottom={false}
        borderColor="gray"
        paddingX={1}
        minHeight={4}
      >
        {input.length === 0 ? (
          <Text>
            <Text color="cyan">› </Text>
            <Text inverse> </Text>
            <Text dimColor> Ask Blazorly to do something…  (/ for commands)</Text>
          </Text>
        ) : (
          <Text wrap="wrap">
            <Text color="cyan">› </Text>
            <InputWithCursor input={input} cursor={cursor} />
          </Text>
        )}
      </Box>
    </Box>
  );
}

function menuWindow(suggestions: SlashCommand[], index: number, max: number): {rows: Array<{command: SlashCommand; index: number}>; start: number; end: number} {
  const start = Math.max(0, Math.min(index - Math.floor(max / 2), Math.max(0, suggestions.length - max)));
  const end = Math.min(suggestions.length, start + max);
  return {
    rows: suggestions.slice(start, end).map((command, offset) => ({command, index: start + offset})),
    start,
    end,
  };
}

export function InputWithCursor({input, cursor}: {input: string; cursor: number}) {
  const safe = Math.max(0, Math.min(cursor, input.length));
  const before = input.slice(0, safe);
  let rest = input.slice(safe);
  const children: ReactNode[] = [];
  if (before) children.push(before);
  if (rest.length === 0) {
    children.push(<Text key="cursor" inverse> </Text>);
  } else {
    const length = rest[0] === '\n' ? 0 : isHighSurrogate(rest) ? 2 : 1;
    if (length === 0) {
      children.push(<Text key="cursor" inverse> </Text>);
      children.push('\n');
      rest = rest.slice(1);
    } else {
      children.push(<Text key="cursor" inverse>{rest.slice(0, length)}</Text>);
      rest = rest.slice(length);
    }
    if (rest) children.push(rest);
  }
  return <>{children}</>;
}

function isHighSurrogate(text: string): boolean {
  const code = text.charCodeAt(0);
  return code >= 0xd800 && code <= 0xdbff && text.length > 1 && text.charCodeAt(1) >= 0xdc00 && text.charCodeAt(1) <= 0xdfff;
}
