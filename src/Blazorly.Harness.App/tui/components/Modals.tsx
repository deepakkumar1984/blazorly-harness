import type {ReactNode} from 'react';
import {Box, Text} from 'ink';
import type {
  SessionSnapshot,
  SessionSummary,
  SettingsSnapshot,
  SlashCommand,
} from '../../src/api/types';
import {
  effortChoices,
  modelChoices,
  PERMISSION_CHOICES,
  filterSessions,
} from '../lib/commands';
import {ScrollView} from './ScrollView';
import {ProgressBar} from './RightRail';
import type {ModalState} from '../lib/modals';
import {
  formatAge,
  formatDuration,
  formatSpeed,
  formatTokens,
  humanizeTool,
  shortId,
  shortPath,
} from '../lib/format';

interface ModalViewProps {
  modal: ModalState;
  snapshot: SessionSnapshot | null;
  workspaceRoot: string;
  settings: SettingsSnapshot | null;
  commands: SlashCommand[];
  columns: number;
  rows: number;
}

const TITLES: Record<ModalState['type'], string> = {
  help: 'Help',
  status: 'Session status',
  model: 'Switch model',
  sessions: 'Resume a session',
  permission: 'Permission preset',
  effort: 'Reasoning effort',
  interaction: 'Question from the agent',
};

function modalTitle(modal: ModalState): string {
  if (modal.type === 'interaction' && modal.interaction.kind === 'approval') return 'Approval requested';
  return TITLES[modal.type];
}

function ModalFrame({
  width,
  height,
  title,
  children,
}: {
  width: number;
  height: number;
  title: string;
  children: ReactNode;
}) {
  const panelWidth = Math.max(28, Math.min(width - 4, 100));
  const panelHeight = Math.max(8, height - 4);
  return (
    <Box flexGrow={1} alignItems="center" justifyContent="center">
      <Box
        width={panelWidth}
        height={panelHeight}
        borderStyle="round"
        borderColor="gray"
        flexDirection="column"
        paddingX={1}
      >
        <Box justifyContent="space-between" flexShrink={0}>
          <Text bold>{title}</Text>
        </Box>
        <Box flexGrow={1} flexDirection="column" overflow="hidden" minHeight={0}>
          {children}
        </Box>
      </Box>
    </Box>
  );
}

export function ModalView({modal, snapshot, workspaceRoot, settings, commands, columns, rows}: ModalViewProps) {
  return (
    <ModalFrame width={columns} height={rows} title={modalTitle(modal)}>
      <ModalBody
        modal={modal}
        snapshot={snapshot}
        workspaceRoot={workspaceRoot}
        settings={settings}
        commands={commands}
        columns={columns}
        rows={rows}
      />
    </ModalFrame>
  );
}

function ModalBody({
  modal,
  snapshot,
  workspaceRoot,
  settings,
  commands,
  columns,
  rows,
}: ModalViewProps) {
  switch (modal.type) {
    case 'help':
      return <HelpBody commands={commands} />;
    case 'status':
      return <StatusBody snapshot={snapshot} workspaceRoot={workspaceRoot} />;
    case 'model':
      return (
        <ModelPicker
          modal={modal}
          snapshot={snapshot}
          settings={settings}
          rows={rows}
        />
      );
    case 'sessions':
      return <SessionPicker modal={modal} snapshot={snapshot} workspaceRoot={workspaceRoot} rows={rows} />;
    case 'permission':
      return <PermissionPicker modal={modal} snapshot={snapshot} />;
    case 'effort':
      return <EffortPicker modal={modal} snapshot={snapshot} />;
    case 'interaction':
      return (
        <InteractionBody
          modal={modal}
          rows={rows}
          columns={columns}
        />
      );
  }
}

function HelpBody({commands}: {commands: SlashCommand[]}) {
  const keys: Array<[string, string]> = [
    ['Enter', 'send the message; accept the highlighted item; expand or collapse the selected thought/tool card'],
    ['Ctrl+J / Shift+Enter', 'insert a newline in the composer'],
    ['Tab', 'complete a slash command; with an empty composer, select the latest thought or tool card'],
    ['↑ / ↓', 'move in a menu or picker, prompt history, or the selected transcript card'],
    ['PgUp / PgDn, wheel', 'scroll the transcript or a full-screen list'],
    ['Shift + ↑ / ↓', 'scroll the transcript one line at a time'],
    ['Home / End', 'top / latest when the composer is empty'],
    ['← / →', 'move the composer cursor; ← goes back a question'],
    ['Ctrl+O', 'expand or collapse all thought-process blocks'],
    ['Ctrl+C', 'stop a running turn, clear input, then twice exits'],
    ['Ctrl+D', 'exit when idle'],
    ['Esc', 'close an overlay, clear a transcript selection, or return to Chat'],
  ];
  return (
    <ScrollView isActive>
      <Text wrap="wrap">
        The terminal UI uses the same React API client and session state as the web app. The current directory
        is your workspace; there is no workspace picker.
      </Text>
      <Text> </Text>
      <Text bold color="cyan">COMMANDS</Text>
      {commands.map(command => (
        <Box key={command.name}>
          <Box width={30} flexShrink={0}>
            <Text>
              <Text color="cyan">{command.name}</Text>
              <Text dimColor>{command.args ? ` ${command.args}` : ''}</Text>
            </Text>
          </Box>
          <Box flexGrow={1}>
            <Text wrap="wrap">{command.description}</Text>
          </Box>
        </Box>
      ))}
      <Text> </Text>
      <Text bold color="cyan">KEYS</Text>
      {keys.map(([key, description]) => (
        <Box key={key}>
          <Box width={20} flexShrink={0}>
            <Text color="cyan">{key}</Text>
          </Box>
          <Box flexGrow={1}>
            <Text wrap="wrap">{description}</Text>
          </Box>
        </Box>
      ))}
      <Text> </Text>
      <Text bold color="cyan">SESSIONS</Text>
      <Text wrap="wrap">
        /new starts another session in this workspace; /resume opens saved sessions. From a shell,
        `blazorly tui --continue` resumes the newest local session and `blazorly tui --resume &lt;id&gt;` opens a specific one.
      </Text>
      <Text> </Text>
      <Text bold color="cyan">MODEL &amp; PERMISSIONS</Text>
      <Text wrap="wrap">
        /model, /permission and /effort open pickers; passing an argument switches directly. Changes apply to the
        current session and are recorded through the same API as the web header.
      </Text>
      <Text> </Text>
      <Text dimColor>Long commands such as /compact run in the background; the header keeps animating.</Text>
    </ScrollView>
  );
}

function KeyValue({label, value, tone}: {label: string; value: string; tone?: string}) {
  return (
    <Box>
      <Box width={15} flexShrink={0}>
        <Text dimColor>{label}</Text>
      </Box>
      <Box flexGrow={1}>
        <Text color={tone} wrap="wrap">{value}</Text>
      </Box>
    </Box>
  );
}

function StatusBody({snapshot, workspaceRoot}: {snapshot: SessionSnapshot | null; workspaceRoot: string}) {
  if (!snapshot) return <Text dimColor>No session loaded.</Text>;
  const context = snapshot.context;
  const route = snapshot.route;
  const contextWindow =
    context?.contextWindowTokens ?? route.modelContextWindowTokens ?? route.configuredContextWindowTokens;
  const stats = snapshot.stats;
  return (
    <ScrollView isActive>
      <Text bold color="cyan">SESSION</Text>
      <KeyValue label="Title" value={snapshot.title} />
      <KeyValue label="Id" value={snapshot.id} tone="dim" />
      <KeyValue label="Workspace" value={`${snapshot.workspaceName} · ${shortPath(workspaceRoot, 60)}`} />
      <KeyValue
        label="Status"
        value={snapshot.running ? (snapshot.compacting ? 'running · compacting' : 'running') : snapshot.compacting ? 'compacting' : 'idle'}
        tone={snapshot.running || snapshot.compacting ? 'yellow' : 'green'}
      />
      <KeyValue
        label="Permission"
        value={snapshot.effectiveSandboxMode + (snapshot.sandboxDegraded ? ' (host confinement unavailable)' : '')}
      />
      {snapshot.planMode && snapshot.planMode !== 'off' ? <KeyValue label="Plan mode" value={snapshot.planMode} tone="yellow" /> : null}
      {snapshot.parentSession ? <KeyValue label="Parent" value={snapshot.parentSession} tone="dim" /> : null}
      <Text> </Text>
      <Text bold color="cyan">MODEL ROUTE</Text>
      <KeyValue
        label="Model"
        value={route.hasModelRoute
          ? `${route.provider}/${route.model}${route.modelName && route.modelName !== route.model ? ` (${route.modelName})` : ''}`
          : 'not configured'}
        tone={route.hasModelRoute ? 'cyan' : 'yellow'}
      />
      {route.hasModelRoute ? (
        <>
          <KeyValue label="Effort" value={route.reasoningEffort ?? `default (${route.defaultReasoningEffort ?? 'model default'})`} />
          <KeyValue label="Output cap" value={formatTokens(route.maxTokens)} />
          {route.supportedEfforts.length > 0 ? <KeyValue label="Efforts" value={route.supportedEfforts.join(', ')} tone="dim" /> : null}
        </>
      ) : null}
      <Text> </Text>
      <Text bold color="cyan">CONTEXT</Text>
      {context ? (
        <>
          <ProgressBar percent={context.occupancyPercent} width={28} />
          <KeyValue label="Pressure" value={`${formatTokens(context.pressureTokens)} / ${formatTokens(contextWindow)} tokens`} />
          <KeyValue
            label="Composition"
            value={`system ${formatTokens(context.systemTokens)} · tools ${formatTokens(context.toolsTokens)} · messages ${formatTokens(context.messageTokens)}`}
            tone="dim"
          />
          <KeyValue
            label="Token totals"
            value={`in ${formatTokens(context.totalInputTokens)} · out ${formatTokens(context.totalOutputTokens)} · cache read ${formatTokens(context.totalCacheReadTokens)}`}
            tone="dim"
          />
        </>
      ) : (
        <Text dimColor>No context reading yet.</Text>
      )}
      <Text> </Text>
      <Text bold color="cyan">SESSION STATS</Text>
      <KeyValue label="Turns" value={`${stats.turns} total · ${stats.completed} completed · ${stats.errored} errored · ${stats.cancelled} stopped`} />
      <KeyValue label="Active time" value={formatDuration(stats.conversationMs)} />
      <KeyValue
        label="Speed"
        value={snapshot.speed?.averageTokensPerSecond ? `${formatSpeed(snapshot.speed.averageTokensPerSecond)} tok/s average` : 'not measured yet'}
      />
      <KeyValue label="Events" value={String(stats.events)} />
      <KeyValue label="Maintenance" value={`${stats.compactions} compactions · ${stats.retries} retries`} />
      {stats.tools.length > 0 ? (
        <KeyValue label="Tool calls" value={stats.tools.map(tool => `${tool.name} ×${tool.count}`).join('  ')} tone="dim" />
      ) : null}
      <Text> </Text>
      <Text bold color="cyan">QUEUE &amp; PENDING</Text>
      <KeyValue
        label="Queued"
        value={snapshot.queue.nextTurn.length === 0 && snapshot.queue.nextStep.length === 0
          ? 'none'
          : `${snapshot.queue.nextTurn.length} next-turn · ${snapshot.queue.nextStep.length} next-step`}
      />
      <KeyValue label="Requests" value={snapshot.pendingInteractions.length === 0 ? 'none' : `${snapshot.pendingInteractions.length} pending`} />
      {snapshot.activeGoal ? (
        <>
          <Text> </Text>
          <Text bold color="cyan">GOAL</Text>
          <KeyValue label="Objective" value={snapshot.activeGoal.objective} />
          <KeyValue label="Rounds" value={`${snapshot.activeGoal.roundsStarted} / ${snapshot.activeGoal.maxRounds}`} />
        </>
      ) : null}
    </ScrollView>
  );
}

function FilterLine({filter, placeholder}: {filter: string; placeholder: string}) {
  return (
    <Text>
      <Text bold color="cyan">Filter  </Text>
      {filter}
      <Text inverse> </Text>
      {filter.length === 0 ? <Text dimColor> {placeholder}</Text> : null}
    </Text>
  );
}

function ModelPicker({
  modal,
  snapshot,
  settings,
  rows,
}: {
  modal: Extract<ModalState, {type: 'model'}>;
  snapshot: SessionSnapshot | null;
  settings: SettingsSnapshot | null;
  rows: number;
}) {
  const items = modelChoices(settings, modal.filter);
  const listRows = Math.max(3, rows - 14);
  const start = Math.max(0, Math.min(modal.index - Math.floor(listRows / 2), Math.max(0, items.length - listRows)));
  const end = Math.min(items.length, start + listRows);
  const route = snapshot?.route;
  return (
    <>
      <Text dimColor>
        Current  {route?.hasModelRoute ? `${route.provider}/${route.model}${route.reasoningEffort ? ` · ${route.reasoningEffort}` : ''}` : 'no model route configured'}
      </Text>
      <FilterLine filter={modal.filter} placeholder="type provider or model…" />
      <Text> </Text>
      {items.length === 0 ? (
        <>
          <Text color="yellow">No configured models match.</Text>
          <Text dimColor wrap="wrap">
            Run `blazorly` to open the web UI, add a provider and discover or enter its models under Settings → Providers,
            then reopen /model.
          </Text>
        </>
      ) : (
        items.slice(start, end).map((choice, offset) => {
          const index = start + offset;
          const isCurrent = route?.provider === choice.provider && route.model === choice.model.id;
          const context = choice.model.contextWindowTokens ? `  ·  ${formatTokens(choice.model.contextWindowTokens)} ctx` : '';
          const alias = choice.model.name && choice.model.name !== choice.model.id ? `  ${choice.model.name}` : '';
          const prefix = index === modal.index ? '› ' : '  ';
          const text = `${prefix}${choice.provider} / ${choice.model.id}${alias}${context}${isCurrent ? '  ·  current' : ''}`;
          return index === modal.index ? (
            <Text key={`${choice.provider}/${choice.model.id}`} inverse wrap="truncate-end">{text}</Text>
          ) : (
            <Text key={`${choice.provider}/${choice.model.id}`} wrap="truncate-end">
              <Text>{'  '}</Text>
              <Text dimColor>{choice.provider} / </Text>
              <Text color={isCurrent ? 'cyan' : undefined}>{choice.model.id}</Text>
              <Text dimColor>{alias}{context}{isCurrent ? '  ·  current' : ''}</Text>
            </Text>
          );
        })
      )}
      {items.length > listRows ? (
        <Text dimColor>  {start + 1}–{end} of {items.length}  ·  type to filter</Text>
      ) : null}
      {modal.error ? <Text color="red" wrap="wrap">{modal.error}</Text> : null}
    </>
  );
}

function SessionPicker({
  modal,
  snapshot,
  workspaceRoot,
  rows,
}: {
  modal: Extract<ModalState, {type: 'sessions'}>;
  snapshot: SessionSnapshot | null;
  workspaceRoot: string;
  rows: number;
}) {
  const items = filterSessions(modal.sessions, modal.filter);
  const listRows = Math.max(3, rows - 14);
  const start = Math.max(0, Math.min(modal.index - Math.floor(listRows / 2), Math.max(0, items.length - listRows)));
  const end = Math.min(items.length, start + listRows);
  const now = Date.now();
  return (
    <>
      <Text dimColor wrap="truncate-end">Workspace  {shortPath(workspaceRoot, 70)}</Text>
      <FilterLine filter={modal.filter} placeholder="type a title or session id…" />
      <Text> </Text>
      {items.length === 0 ? (
        <>
          <Text color="yellow">No saved sessions match in this workspace.</Text>
          <Text dimColor>Use /new to start a fresh session here.</Text>
        </>
      ) : (
        items.slice(start, end).map((session: SessionSummary, offset: number) => {
          const index = start + offset;
          const isCurrent = session.id === snapshot?.id;
          const badges = `${isCurrent ? '  ·  current' : ''}${session.running ? '  ·  running' : ''}`;
          const title = session.title.replace(/\s+/g, ' ');
          const text = `${index === modal.index ? '› ' : '  '}${title}  ·  ${shortId(session.id)}  ·  ${formatAge(session.updatedAt, now)}${badges}`;
          return index === modal.index ? (
            <Text key={session.id} inverse wrap="truncate-end">{text}</Text>
          ) : (
            <Text key={session.id} wrap="truncate-end">
              {'  '}<Text color={isCurrent ? 'cyan' : undefined}>{title}</Text>
              <Text dimColor>{`  ·  ${shortId(session.id)}  ·  ${formatAge(session.updatedAt, now)}${badges}`}</Text>
            </Text>
          );
        })
      )}
      {items.length > listRows ? (
        <Text dimColor>  {start + 1}–{end} of {items.length}  ·  type to filter</Text>
      ) : null}
      {modal.error ? <Text color="red" wrap="wrap">{modal.error}</Text> : null}
    </>
  );
}

function PermissionPicker({
  modal,
  snapshot,
}: {
  modal: Extract<ModalState, {type: 'permission'}>;
  snapshot: SessionSnapshot | null;
}) {
  return (
    <>
      <Text dimColor>Current preset  {snapshot?.effectiveSandboxMode ?? 'full-access'}</Text>
      <Text dimColor wrap="wrap">Applies to this session. Confinement limits tools, not the model.</Text>
      <Text> </Text>
      {PERMISSION_CHOICES.map((choice, index) => {
        const selected = index === modal.index;
        const current = choice.id === snapshot?.effectiveSandboxMode;
        const text = `${selected ? '› ' : '  '}${current ? '●' : '○'} ${choice.label}  ·  ${choice.id}  —  ${choice.description}`;
        return selected ? (
          <Text key={choice.id} inverse wrap="truncate-end">{text}</Text>
        ) : (
          <Text key={choice.id} wrap="wrap">
            {'  '}<Text color={current ? 'green' : undefined}>{current ? '●' : '○'} </Text>
            <Text bold>{choice.label}</Text>
            <Text dimColor>{`  ·  ${choice.id}  —  ${choice.description}`}</Text>
          </Text>
        );
      })}
      {snapshot?.sandboxDegraded ? (
        <Text color="yellow" wrap="wrap">
          This host has no Landlock confinement; shell commands may run directly unless your OS sandbox applies.
        </Text>
      ) : null}
      {modal.error ? <Text color="red" wrap="wrap">{modal.error}</Text> : null}
    </>
  );
}

function EffortPicker({
  modal,
  snapshot,
}: {
  modal: Extract<ModalState, {type: 'effort'}>;
  snapshot: SessionSnapshot | null;
}) {
  const route = snapshot?.route;
  const choices = effortChoices(snapshot);
  const active = route?.reasoningEffort ?? 'default';
  return (
    <>
      <Text dimColor>{route?.hasModelRoute ? `Model  ${route.provider}/${route.model}` : 'Pick a model before choosing reasoning effort.'}</Text>
      <Text dimColor>Current  {active}</Text>
      <Text> </Text>
      {choices.map((effort, index) => {
        const selected = index === modal.index;
        const current = effort.toLowerCase() === active.toLowerCase();
        const text = `${selected ? '› ' : '  '}${current ? '●' : '○'} ${effort}${effort === 'default' ? `  —  model default${route?.defaultReasoningEffort ? ` (${route.defaultReasoningEffort})` : ''}` : ''}`;
        return selected ? (
          <Text key={effort} inverse wrap="truncate-end">{text}</Text>
        ) : (
          <Text key={effort}>
            {'  '}<Text color={current ? 'green' : undefined}>{current ? '●' : '○'} </Text>{effort}
          </Text>
        );
      })}
      {choices.length === 1 && route?.hasModelRoute && route.supportedEfforts.length === 0 ? (
        <Text dimColor>This model does not declare extra reasoning effort levels.</Text>
      ) : null}
      {modal.error ? <Text color="red" wrap="wrap">{modal.error}</Text> : null}
    </>
  );
}

function InteractionBody({
  modal,
  rows,
}: {
  modal: Extract<ModalState, {type: 'interaction'}>;
  rows: number;
  columns: number;
}) {
  const interaction = modal.interaction;
  if (interaction.kind === 'approval') return <ApprovalBody modal={modal} />;
  const questions = interaction.questions ?? [];
  if (questions.length === 0) return <Text dimColor>The agent asked a question without any prompts.</Text>;
  const questionIndex = Math.max(0, Math.min(modal.questionIndex, questions.length - 1));
  const question = questions[questionIndex]!;
  const options = question.options ?? [];
  const picked = modal.answers[question.id] ?? [];
  const multi = question.multiSelect;

  return (
    <>
      {interaction.document?.title ? (
        <>
          <Text bold color="cyan">Document  {interaction.document.title}</Text>
          {interaction.document.preview ? <Text dimColor wrap="wrap">{interaction.document.preview.slice(0, 400)}</Text> : null}
          <Text> </Text>
        </>
      ) : null}
      <Text bold color="cyan">QUESTION {questionIndex + 1} OF {questions.length}</Text>
      {question.header ? <Text dimColor>{question.header}</Text> : null}
      <Text bold wrap="wrap">{question.question}</Text>
      <Text> </Text>
      {modal.editingOther ? (
        <>
          <Text dimColor>{options.length > 0 ? 'Your own answer (replaces the selected option):' : 'Your answer:'}</Text>
          <Text>{modal.otherText}<Text inverse> </Text></Text>
          {modal.error ? <Text color="red" wrap="wrap">{modal.error}</Text> : null}
        </>
      ) : (
        <QuestionOptions
          modal={modal}
          questionIndex={questionIndex}
          questionCount={questions.length}
          options={options}
          picked={picked}
          multi={multi}
          totalRows={rows}
        />
      )}
    </>
  );
}

function ApprovalBody({modal}: {modal: Extract<ModalState, {type: 'interaction'}>}) {
  const actions = [
    ['Allow once', 'approve this call; ask again next time'],
    ['Reject', 'deny this call and let the agent continue'],
    ['Cancel', 'cancel this request / tool call'],
  ] as const;
  return (
    <>
      <Text dimColor wrap="wrap">The running turn is paused until you answer. Allow once only approves this request.</Text>
      <Text> </Text>
      <Text bold>{humanizeTool(modal.interaction.toolName)}</Text>
      {modal.interaction.reason ? <Text wrap="wrap">{modal.interaction.reason}</Text> : null}
      <Text> </Text>
      {actions.map(([label, description], index) => {
        const selected = index === modal.index;
        const text = `${selected ? '› ' : '  '}[ ${label} ]  —  ${description}`;
        return selected ? (
          <Text key={label} inverse wrap="truncate-end">{text}</Text>
        ) : (
          <Text key={label} wrap="truncate-end">
            {'  '}<Text bold>[ {label} ]</Text><Text dimColor>{`  —  ${description}`}</Text>
          </Text>
        );
      })}
      {modal.error ? <Text color="red" wrap="wrap">{modal.error}</Text> : null}
    </>
  );
}

function QuestionOptions({
  modal,
  questionIndex,
  questionCount,
  options,
  picked,
  multi,
  totalRows,
}: {
  modal: Extract<ModalState, {type: 'interaction'}>;
  questionIndex: number;
  questionCount: number;
  options: Array<{label: string; description?: string | null}>;
  picked: string[];
  multi: boolean;
  totalRows: number;
}) {
  const itemCount = options.length + 1 + (multi ? 1 : 0);
  const listRows = Math.max(3, totalRows - 15);
  const start = Math.max(0, Math.min(modal.index - Math.floor(listRows / 2), Math.max(0, itemCount - listRows)));
  const end = Math.min(itemCount, start + listRows);
  const rows: Array<{key: string; text: string; chosen?: boolean; accent?: boolean}> = [];
  for (let i = 0; i < itemCount; i++) {
    if (i < options.length) {
      const option = options[i]!;
      const chosen = picked.includes(option.label);
      const marker = multi ? (chosen ? '[x] ' : '[ ] ') : chosen ? '◉ ' : '○ ';
      rows.push({
        key: `${i}`,
        text: `${i === modal.index ? '› ' : '  '}${marker}${option.label}${option.description ? `  —  ${option.description}` : ''}`,
        chosen,
      });
    } else if (i === options.length) {
      rows.push({key: 'other', text: `${i === modal.index ? '› ' : '  '}  Other / type an answer…`, accent: true});
    } else {
      rows.push({
        key: 'done',
        text: `${i === modal.index ? '› ' : '  '}  ${questionIndex === questionCount - 1 ? 'Submit answers →' : 'Continue →'}`,
        accent: true,
      });
    }
  }
  return (
    <>
      {rows.slice(start, end).map((row, offset) => {
        const index = start + offset;
        if (index === modal.index) {
          return <Text key={row.key} inverse wrap="truncate-end">{row.text}</Text>;
        }
        return (
          <Text key={row.key} color={row.chosen ? 'green' : row.accent ? 'cyan' : undefined} wrap="truncate-end">
            {row.text}
          </Text>
        );
      })}
      {itemCount > listRows ? (
        <Text dimColor>  {start + 1}–{end} of {itemCount}  ·  ↑↓ select</Text>
      ) : null}
      {modal.error ? <Text color="red" wrap="wrap">{modal.error}</Text> : null}
    </>
  );
}
