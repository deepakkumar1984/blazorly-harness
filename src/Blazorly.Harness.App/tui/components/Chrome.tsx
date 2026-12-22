import {memo} from 'react';
import {Box, Text} from 'ink';
import type {SessionSnapshot} from '../../src/api/types';
import {SPINNER_FRAMES} from '../lib/commands';
import {formatSandbox, typeTone} from '../lib/theme';
import {shortId, shortPath} from '../lib/format';

export type Screen = 'chat' | 'tasks' | 'agents';

interface HeaderProps {
  snapshot: SessionSnapshot | null;
  workspaceRoot: string;
  screen: Screen;
  columns: number;
  spinnerFrame: number;
  busyText: string | null;
  compactingUi: boolean;
}

export const Header = memo(function Header({
  snapshot,
  workspaceRoot,
  screen,
  columns,
  spinnerFrame,
  busyText,
  compactingUi,
}: HeaderProps) {
  const tabs = (
    <Box flexShrink={0}>
      <Tab label="Chat" active={screen === 'chat'} />
      <Text>  </Text>
      <Tab
        label={snapshot && snapshot.todos.length > 0 ? `Tasks ${snapshot.todos.filter(t => t.status === 'completed').length}/${snapshot.todos.length}` : 'Tasks'}
        active={screen === 'tasks'}
      />
      <Text>  </Text>
      <Tab
        label={snapshot && snapshot.delegations.length > 0 ? `Agents ${snapshot.delegations.length}` : 'Agents'}
        active={screen === 'agents'}
      />
    </Box>
  );

  const route = snapshot?.route;
  const running = snapshot?.running || snapshot?.compacting || snapshot?.delegations.some(d => d.isInProgress);
  const spinner = SPINNER_FRAMES[Math.abs(spinnerFrame) % SPINNER_FRAMES.length]!;

  return (
    <Box flexDirection="column" flexShrink={0}>
      <Box justifyContent="space-between">
        <Box flexGrow={1} flexShrink={1} marginRight={1}>
          <Text bold color="cyan">BLZORLY</Text>
          <Text dimColor> / </Text>
          <Text bold wrap="truncate-end">{snapshot?.title ?? 'New session'}</Text>
        </Box>
        {columns >= 68 ? tabs : null}
      </Box>
      <Box justifyContent="space-between">
        <Box flexGrow={1} flexShrink={1} marginRight={1}>
          <Text dimColor wrap="truncate-end">
            {shortPath(workspaceRoot, 60)}
            {snapshot ? `  ·  session ${shortId(snapshot.id)}` : ''}
          </Text>
        </Box>
        <Box flexShrink={0}>
          {route?.hasModelRoute ? (
            <>
              <Text color="cyan">
                {route.provider}/{route.model}
              </Text>
              {route.reasoningEffort ? <Text dimColor> · {route.reasoningEffort}</Text> : null}
            </>
          ) : (
            <Text color="yellow">no model route</Text>
          )}
          {snapshot ? <Text dimColor>  ·  {formatSandbox(snapshot.effectiveSandboxMode)}</Text> : null}
          {snapshot?.planMode && snapshot.planMode !== 'off' ? (
            <Text color="yellow">  ·  plan {snapshot.planMode}</Text>
          ) : null}
          {busyText ? (
            <Text color="yellow">  ·  {spinner} {busyText}</Text>
          ) : compactingUi ? (
            <Text color="yellow">  ·  {spinner} compacting</Text>
          ) : running ? (
            <Text color="yellow">  ·  {spinner} working</Text>
          ) : null}
        </Box>
      </Box>
      <Text dimColor>{'─'.repeat(Math.max(20, columns))}</Text>
    </Box>
  );
});

function Tab({label, active}: {label: string; active: boolean}) {
  return active ? (
    <Text bold inverse> {label} </Text>
  ) : (
    <Text dimColor> {label} </Text>
  );
}

interface FooterProps {
  columns: number;
  screen: Screen;
  menuVisible: boolean;
  modalKind: string | null;
  interactionKind?: string | null;
  editingOther?: boolean;
  questionMulti?: boolean;
  scrollBack?: number;
  detailSelected?: boolean;
}

export function Footer({
  columns,
  screen,
  menuVisible,
  modalKind,
  interactionKind,
  editingOther,
  questionMulti,
  scrollBack = 0,
  detailSelected = false,
}: FooterProps) {
  let hint: string;
  if (modalKind === 'help' || modalKind === 'status') {
    hint = '↑↓ scroll  ·  PgUp/PgDn page  ·  Home/End top/bottom  ·  Esc close';
  } else if (detailSelected) {
    hint = '↑↓ / Tab choose  ·  Enter expand/collapse  ·  Esc back to composer  ·  PgUp/PgDn scroll';
  } else if (scrollBack > 0) {
    hint = `↑ ${scrollBack} lines back  ·  End returns to latest  ·  PgUp/PgDn or wheel to scroll`;
  } else if (modalKind === 'model') {
    hint = 'Type to filter  ·  ↑↓ select  ·  Enter switch  ·  Esc close';
  } else if (modalKind === 'sessions') {
    hint = 'Type to filter  ·  ↑↓ select  ·  Enter open  ·  Esc close';
  } else if (modalKind === 'permission' || modalKind === 'effort') {
    hint = '↑↓ choose  ·  Enter apply  ·  Esc close';
  } else if (modalKind === 'interaction' && interactionKind === 'approval') {
    hint = '↑↓ choose  ·  Enter confirm  ·  A allow  ·  R reject  ·  X cancel  ·  Esc hide';
  } else if (modalKind === 'interaction' && editingOther) {
    hint = 'Type answer  ·  Enter save  ·  Esc back';
  } else if (modalKind === 'interaction' && questionMulti) {
    hint = '↑↓ choose  ·  Space toggle  ·  Enter continue  ·  ← back  ·  Esc hide';
  } else if (modalKind === 'interaction') {
    hint = '↑↓ choose  ·  Enter select  ·  ← back  ·  Esc hide';
  } else if (screen === 'tasks') {
    hint = 'Esc Chat  ·  ↑↓ / PgUp PgDn scroll  ·  c clear completed';
  } else if (screen === 'agents') {
    hint = 'Esc Chat  ·  ↑↓ select  ·  Enter open agent session';
  } else if (menuVisible) {
    hint = '↑↓ select  ·  Tab complete  ·  Enter accept  ·  Esc close';
  } else if (columns < 78) {
    hint = 'Enter send · / commands · PgUp/PgDn scroll · Tab details';
  } else {
    hint = 'Enter send · Ctrl+J newline · / commands · Tab details · PgUp/PgDn scroll · Ctrl+C stop';
  }
  return (
    <Box flexShrink={0}>
      <Text dimColor wrap="truncate-end"> {hint}</Text>
    </Box>
  );
}

export function BootScreen({error, rows}: {error: string | null; rows: number}) {
  if (error) {
    return (
      <Box height={rows} flexDirection="column" justifyContent="center" alignItems="center">
        <Text bold color="red">Could not start the terminal UI</Text>
        <Text>{error}</Text>
        <Text dimColor>Run `blazorly` to check providers, or `blazorly tui --help`.</Text>
      </Box>
    );
  }
  return (
    <Box height={rows} alignItems="center" justifyContent="center">
      <Text dimColor>Starting Blazorly terminal UI…</Text>
    </Box>
  );
}

export {typeTone};
