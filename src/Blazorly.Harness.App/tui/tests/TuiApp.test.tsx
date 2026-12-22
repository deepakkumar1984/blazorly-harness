import {afterEach, expect, test} from 'bun:test';
import {cleanup, render} from 'ink-testing-library';
import {TuiApp} from '../TuiApp';
import type {TuiRunOptions} from '../lib/args';
import {createFakeHarness, makeSnapshot, WORKSPACE_ROOT} from './fake-client';

afterEach(() => cleanup());

const sleep = (ms: number) => new Promise<void>(resolve => setTimeout(resolve, ms));

function options(): TuiRunOptions {
  return {url: 'http://fake.test', continue: false, noColor: true, workspace: WORKSPACE_ROOT};
}

async function waitFor(app: ReturnType<typeof render>, predicate: (frame: string) => boolean, timeout = 5000): Promise<void> {
  const end = Date.now() + timeout;
  let frame = app.lastFrame() ?? '';
  while (Date.now() < end) {
    frame = app.lastFrame() ?? '';
    if (predicate(frame)) return;
    await sleep(25);
  }
  throw new Error(`Timed out waiting for frame.\n${app.lastFrame() ?? ''}`);
}

async function type(app: ReturnType<typeof render>, text: string, enter = false, delay = 5): Promise<void> {
  for (const char of text) {
    app.stdin.write(char);
    await sleep(delay);
  }
  if (enter) {
    await sleep(35);
    app.stdin.write('\r');
  }
}

test('boots into the session-first layout with no workspace picker', async () => {
  const harness = createFakeHarness();
  const app = render(<TuiApp client={harness.client} options={options()} />);
  await waitFor(app, frame => frame.includes('BLZORLY') && frame.includes('Chat'));
  const frame = app.lastFrame() ?? '';
  expect(frame).toContain('BLZORLY');
  expect(frame).toContain('Tasks');
  expect(frame).toContain('Agents');
  expect(frame).toContain('New session');
  expect(frame).toContain('openai/gpt-5');
  expect(frame).not.toContain('workspace picker');
  app.unmount();
});

test('composer reserves three visible text rows', async () => {
  const harness = createFakeHarness();
  const app = render(<TuiApp client={harness.client} options={options()} />);
  await waitFor(app, frame => frame.includes('Ask Blazorly'));
  const lines = (app.lastFrame() ?? '').split('\n');
  const promptRow = lines.findIndex(line => line.includes('Ask Blazorly'));
  const footerRow = lines.findIndex(line => line.trimStart().startsWith('Enter send'));
  expect(promptRow).toBeGreaterThan(-1);
  expect(footerRow - promptRow).toBe(3);
  app.unmount();
});

test('slash commands open local overlays', async () => {
  const harness = createFakeHarness();
  const app = render(<TuiApp client={harness.client} options={options()} />);
  await waitFor(app, frame => frame.includes('BLZORLY') && frame.includes('Chat'));
  await type(app, '/help', true);
  await waitFor(app, frame => frame.includes('COMMANDS') && frame.includes('/model'));
  expect(app.lastFrame()).toContain('/thinking');
  app.stdin.write('\u001b');
  await waitFor(app, frame => !frame.includes('COMMANDS'));
  app.unmount();
});

test('Ctrl+O toggles every thought-process block', async () => {
  const harness = createFakeHarness();
  const thought = 'Inspecting the retry loop carefully and checking every failure branch.';
  harness.snapshots.set('s1', makeSnapshot('s1', {
    totalNodes: 1,
    nodes: [{
      key: 'a1',
      kind: 'assistant',
      stepStatus: 'settled',
      reasoningDurationMs: 740,
      blocks: [
        {type: 'reasoning', text: thought},
        {type: 'text', text: 'The retry bug is fixed.'},
      ],
    }],
  }));
  const app = render(<TuiApp client={harness.client} options={{...options(), resume: 's1'}} />);
  await waitFor(app, frame => frame.includes('Thought process'));
  expect(app.lastFrame()).not.toContain(thought);
  app.stdin.write('\u000f');
  await waitFor(app, frame => frame.includes(thought));
  app.stdin.write('\u000f');
  await waitFor(app, frame => frame.includes('Thought process') && !frame.includes(thought));
  app.unmount();
});

test('thought and tool cards stay compact until selected, then expand individually', async () => {
  const harness = createFakeHarness();
  const thought = 'Checking the parser branches before reading the file.';
  harness.snapshots.set('s1', makeSnapshot('s1', {
    totalNodes: 3,
    nodes: [
      {
        key: 'a1',
        kind: 'assistant',
        stepStatus: 'settled',
        reasoningDurationMs: 740,
        blocks: [
          {type: 'reasoning', text: thought},
          {type: 'text', text: 'Reading the file next.'},
        ],
      },
      {
        key: 't1',
        kind: 'tool',
        toolName: 'read',
        toolStatus: 'done',
        durationMs: 1200,
        argsJson: '{"file_path":"src/app.ts"}',
        callView: {card: 'generic', kind: 'read', title: 'app.ts', description: 'src/app.ts'},
        resultText: 'FIRST_OUTPUT_LINE\nSECOND_TOOL_OUTPUT_LINE\nTHIRD_TOOL_OUTPUT_LINE',
      },
      {
        key: 'a2',
        kind: 'assistant',
        stepStatus: 'settled',
        blocks: [{type: 'text', text: 'Done.'}],
      },
    ] as never,
  }));
  const app = render(<TuiApp client={harness.client} options={{...options(), resume: 's1'}} />);
  await waitFor(app, frame => frame.includes('Thought process') && frame.includes('Read file'));
  let frame = app.lastFrame() ?? '';
  expect(frame).not.toContain(thought);
  expect(frame).not.toContain('SECOND_TOOL_OUTPUT_LINE');
  expect(frame).toContain('FIRST_OUTPUT_LINE');
  expect(frame).not.toContain('Arguments');

  // Tab selects the most recent card (the tool call); Enter expands or collapses it.
  app.stdin.write('\t');
  await sleep(30);
  app.stdin.write('\r');
  await waitFor(app, frame => frame.includes('Arguments') && frame.includes('SECOND_TOOL_OUTPUT_LINE'));
  expect(app.lastFrame()).toContain('src/app.ts');
  app.stdin.write('\r');
  await waitFor(app, frame => !frame.includes('Arguments') && !frame.includes('SECOND_TOOL_OUTPUT_LINE'));
  expect(app.lastFrame()).toContain('FIRST_OUTPUT_LINE');

  // ↑ moves the selection to the previous card (the thought) and Enter expands it.
  app.stdin.write('\u001b[A');
  await sleep(30);
  app.stdin.write('\r');
  await waitFor(app, frame => frame.includes(thought));
  app.stdin.write('\r');
  await waitFor(app, frame => !frame.includes(thought) && frame.includes('Thought process'));

  // Esc leaves selection mode so the composer accepts input again.
  app.stdin.write('\u001b');
  await sleep(30);
  await type(app, 'hello');
  await waitFor(app, frame => frame.includes('hello'));
  app.unmount();
});

test('chat history scrolls with PageUp and returns to the latest with End', async () => {
  const harness = createFakeHarness();
  const nodes: Array<Record<string, unknown>> = [];
  for (let i = 0; i < 35; i++) {
    nodes.push({key: `u${i}`, kind: 'user', message: {id: `u${i}`, role: 'user', source: {kind: 'user'}, content: [{type: 'text', text: `History request ${i}`}]}});
    nodes.push({key: `a${i}`, kind: 'assistant', stepStatus: 'settled', blocks: [{type: 'text', text: `History answer ${i} with enough detail to fill one or two rows.`}]});
  }
  harness.addSnapshot(makeSnapshot('history', {title: 'History session', nodes: nodes as never, totalNodes: nodes.length}));
  const app = render(<TuiApp client={harness.client} options={{...options(), resume: 'history'}} />);
  await waitFor(app, frame => frame.includes('BLZORLY / History session') && frame.includes('History answer 34'));
  app.stdin.write('\u001b[5~');
  await waitFor(app, frame => !frame.includes('History answer 34') && frame.includes('History '), 2000);
  expect(app.lastFrame()).not.toContain('History answer 34');
  expect(app.lastFrame()).toContain('lines back');
  app.stdin.write('\u001b[F');
  await waitFor(app, frame => frame.includes('History answer 34') && !frame.includes('lines back'), 2000);

  // Mouse-wheel records arrive as SGR sequences on stdin; scrolling up reveals older history.
  app.stdin.emit('data', '\u001b[<64;20;20M');
  await waitFor(app, frame => !frame.includes('History answer 34') && frame.includes('lines back'), 2000);
  for (let i = 0; i < 12; i++) app.stdin.emit('data', '\u001b[<65;20;20M');
  await waitFor(app, frame => frame.includes('History answer 34') && !frame.includes('lines back'), 2000);
  app.unmount();
});

test('/model filters and switches through the shared session model endpoint', async () => {
  const harness = createFakeHarness();
  const app = render(<TuiApp client={harness.client} options={options()} />);
  await waitFor(app, frame => frame.includes('BLZORLY') && frame.includes('Chat'));
  await type(app, '/model', true);
  await waitFor(app, frame => frame.includes('Switch model') && frame.includes('gpt-5'));
  expect(app.lastFrame()).toContain('o3-mini');
  await type(app, 'claude');
  await waitFor(app, frame => frame.includes('claude-sonnet-4') && frame.includes('claude-opus-4'));
  expect(app.lastFrame()).not.toContain('o3-mini');
  app.stdin.write('\r');
  await waitFor(app, frame => frame.includes('anthropic/claude-sonnet-4'));
  await waitFor(app, () => harness.modelCalls.length === 1);
  expect(harness.modelCalls[0]).toMatchObject({
    provider: 'anthropic',
    model: 'claude-sonnet-4',
    effort: undefined,
  });
  app.unmount();
});

test('/resume opens a saved session and /tasks plus /agents open their views', async () => {
  const harness = createFakeHarness();
  harness.addSnapshot(makeSnapshot('alpha', {
    title: 'Alpha session',
    totalNodes: 1,
    nodes: [{key: 'u1', kind: 'user', message: {id: 'u1', role: 'user', source: {kind: 'user'}, content: [{type: 'text', text: 'fix tests'}]}}],
    todos: [
      {content: 'Write tests', status: 'in_progress'},
      {content: 'Run tests', status: 'pending'},
    ],
    delegations: [{
      childSessionId: 'child-1',
      description: 'Review the patch',
      status: 'running',
      startedAt: 1000,
      startedSeq: 2,
      isInProgress: true,
      activity: 'reading files',
    }],
  }));
  harness.addSnapshot(makeSnapshot('child-1', {title: 'Child session', parentSession: 'alpha'}));
  const app = render(<TuiApp client={harness.client} options={options()} />);
  await waitFor(app, frame => frame.includes('BLZORLY') && frame.includes('Chat'));

  await type(app, '/resume', true);
  await waitFor(app, frame => frame.includes('Resume a session') && frame.includes('Alpha session'));
  await type(app, 'Alpha');
  app.stdin.write('\r');
  await waitFor(app, frame => frame.includes('BLZORLY / Alpha session') && !frame.includes('Resume a session'));

  await type(app, '/tasks', true);
  await waitFor(app, frame => frame.includes('IN PROGRESS') && frame.includes('Write tests'));
  app.stdin.write('\u001b');
  await waitFor(app, frame => frame.includes('›   Ask Blazorly'));

  await type(app, '/agents', true);
  await waitFor(app, frame => frame.includes('Review the patch') && frame.includes('reading files'));
  app.stdin.write('\r');
  await waitFor(app, frame => frame.includes('BLZORLY / Child session'));
  app.unmount();
});

test('/compact runs in the background and local views stay usable until it finishes', async () => {
  const harness = createFakeHarness();
  let resolveGate: () => void = () => {};
  const gate = new Promise<void>(resolve => { resolveGate = resolve; });
  harness.commandGate = {promise: gate, resolve: () => resolveGate()};
  const app = render(<TuiApp client={harness.client} options={options()} />);
  await waitFor(app, frame => frame.includes('BLZORLY') && frame.includes('Chat'));

  await type(app, '/compact', true);
  await waitFor(app, frame => frame.includes('Running /compact'));
  expect(harness.commandCalls).toEqual(['/compact']);
  expect(app.lastFrame()).toContain('Ask Blazorly');

  // The command is still pending, but a local overlay opens and remains usable.
  await type(app, '/help', true);
  await waitFor(app, frame => frame.includes('COMMANDS') && frame.includes('Running /compact'), 2000);
  app.stdin.write('\u001b');
  await waitFor(app, frame => !frame.includes('COMMANDS') && frame.includes('Running /compact'));

  // Complete the server command and verify the result reaches the transcript/flash.
  resolveGate();
  await waitFor(app, frame => frame.includes('context compacted') && !frame.includes('Running /compact'), 4000);
  expect(app.lastFrame()).toContain('context compacted');
  app.unmount();
});

test('pending approvals auto-open and send the web-compatible answer', async () => {
  const harness = createFakeHarness();
  harness.snapshots.set('s1', makeSnapshot('s1', {
    pendingInteractions: [{
      id: 'approval-1',
      sessionId: 's1',
      kind: 'approval',
      toolName: 'bash',
      reason: 'Run the tests',
    }],
  }));
  const app = render(<TuiApp client={harness.client} options={{...options(), resume: 's1'}} />);
  await waitFor(app, frame => frame.includes('Approval requested') && frame.includes('Run the tests'));
  app.stdin.write('a');
  await waitFor(app, frame => !frame.includes('Approval requested'));
  await waitFor(app, () => harness.answers.length === 1);
  expect(harness.answers[0]).toBe('allowed');
  app.unmount();
});

test('question picker navigates options and posts the shared qid=value payload', async () => {
  const harness = createFakeHarness();
  harness.snapshots.set('s1', makeSnapshot('s1', {
    pendingInteractions: [{
      id: 'question-1',
      sessionId: 's1',
      kind: 'question',
      questions: [{
        id: 'q1',
        question: 'Which database?',
        multiSelect: false,
        options: [{label: 'SQLite'}, {label: 'Postgres'}],
      }],
    }],
  }));
  const app = render(<TuiApp client={harness.client} options={{...options(), resume: 's1'}} />);
  await waitFor(app, frame => frame.includes('QUESTION 1 OF 1') && frame.includes('Which database?'));
  app.stdin.write('\u001b[B');
  await sleep(40);
  app.stdin.write('\r');
  await waitFor(app, __filename => harness.answers.length === 1);
  expect(harness.answers[0]).toBe('q1=Postgres');
  app.unmount();
});

test('/new creates and adopts a fresh session after a non-empty one', async () => {
  const harness = createFakeHarness();
  harness.snapshots.set('s1', makeSnapshot('s1', {
    totalNodes: 1,
    stats: {turns: 1, completed: 1, errored: 0, cancelled: 0, conversationMs: 20, events: 2, compactions: 0, retries: 0, tools: []},
  }));
  const app = render(<TuiApp client={harness.client} options={{...options(), resume: 's1'}} />);
  await waitFor(app, frame => frame.includes('BLZORLY') && frame.includes('Chat'));
  await type(app, '/new', true);
  await waitFor(app, () => harness.createCalls.length === 1);
  await waitFor(app, frame => frame.includes('session s2'));
  expect(app.lastFrame()).toContain('New session');
  app.unmount();
});
