import {expect, test} from 'bun:test';
import {parseTuiArgs} from '../lib/args';
import {
  commandSuggestions,
  effortChoices,
  filterSessions,
  findConfiguredModel,
  isExactCommandInput,
  mergeCommands,
  modelChoices,
  parseModelRoute,
  splitCommand,
} from '../lib/commands';
import {
  formatDuration,
  formatTokens,
  resolveWorkspaceRoot,
  samePath,
  shortId,
  shortPath,
} from '../lib/format';
import {createInkTuiClient} from '../lib/http';
import {buildTranscript, listDetailItems} from '../lib/transcript';
import {createFakeHarness, makeSettings, makeSnapshot, WORKSPACE_ROOT} from './fake-client';

test('parseTuiArgs accepts a host URL and session flags', () => {
  const parsed = parseTuiArgs([
    '--url', 'http://127.0.0.1:1234/', '--token', 'tok', '--continue',
    '--model', 'openai/gpt-5', '--permission', 'workspace-write', '--effort', 'high', '--no-color',
  ]);
  expect(parsed.kind).toBe('run');
  if (parsed.kind !== 'run') return;
  expect(parsed.options.url).toBe('http://127.0.0.1:1234');
  expect(parsed.options.token).toBe('tok');
  expect(parsed.options.continue).toBe(true);
  expect(parsed.options.model).toBe('openai/gpt-5');
  expect(parsed.options.permission).toBe('workspace-write');
  expect(parsed.options.effort).toBe('high');
  expect(parsed.options.noColor).toBe(true);
});

test('parseTuiArgs reports help and invalid combinations', () => {
  expect(parseTuiArgs(['--help'])).toEqual({kind: 'help'});
  expect(parseTuiArgs(['--new']).kind).toBe('error');
  expect(parseTuiArgs(['--url']).kind).toBe('error');
  expect(parseTuiArgs(['--url', 'http://x', '--continue', '--resume', 's1']).kind).toBe('error');
  const parsed = parseTuiArgs(['--url', 'http://x', '--continue', '--resume', 's1', '--new']);
  expect(parsed.kind).toBe('run');
  if (parsed.kind === 'run') {
    expect(parsed.options.resume).toBeUndefined();
    expect(parsed.options.continue).toBe(false);
  }
});

test('commands merge local UI commands with server skills without duplicates', () => {
  const harness = createFakeHarness();
  const merged = mergeCommands(harness.commands);
  expect(merged.filter(command => command.name === '/model')).toHaveLength(1);
  expect(merged.some(command => command.name === '/deploy')).toBe(true);
  expect(merged).toContainEqual({name: '/new', args: '', description: 'start a new session in this workspace'});
  expect(commandSuggestions('/mo', merged).map(command => command.name)).toEqual(['/model']);
  expect(commandSuggestions('/model ', merged)).toEqual([]);
  expect(isExactCommandInput('/model', merged)).toBe(true);
  expect(isExactCommandInput('/mo', merged)).toBe(false);
  expect(splitCommand('  /model openai/gpt-5  ')).toEqual({name: '/model', args: 'openai/gpt-5'});
});

test('settings model helpers preserve filtering and configured route checks', () => {
  const settings = makeSettings();
  expect(modelChoices(settings)).toHaveLength(4);
  expect(modelChoices(settings, 'claude').map(choice => choice.model.id)).toEqual(['claude-sonnet-4', 'claude-opus-4']);
  expect(modelChoices(settings, 'o3').map(choice => choice.model.id)).toEqual(['o3-mini']);
  expect(findConfiguredModel(settings, 'openai', 'gpt-5')?.model.name).toBe('GPT-5');
  expect(findConfiguredModel(settings, 'openai', 'nope')).toBeNull();
  expect(parseModelRoute('openrouter/anthropic/claude')).toEqual({provider: 'openrouter', model: 'anthropic/claude'});
  expect(parseModelRoute('not-a-route')).toBeNull();
  expect(effortChoices(makeSnapshot('x'))).toEqual(['default', 'low', 'high']);
});

test('session filtering and identifiers are stable and unique', () => {
  const harness = createFakeHarness();
  const alpha = makeSnapshot('alpha', {title: 'Alpha session'});
  const beta = makeSnapshot('beta', {title: 'Beta session'});
  harness.addSnapshot(alpha);
  harness.addSnapshot(beta);
  expect(filterSessions([alpha, beta], 'alpha').map(session => session.id)).toEqual(['alpha']);
  expect(filterSessions([alpha, beta], '')).toHaveLength(2);
  expect(filterSessions([alpha, beta], 'BETA')).toHaveLength(1);
  expect(shortId('session-1a29d09f985f1971907')).not.toBe(shortId('session-1a29d09f9a040d50e91'));
  expect(shortId('short')).toBe('short');
  expect(shortPath('/Users/example/projects/hr/very-long-name/here', 28)).toContain('…/');
});

test('formatters produce compact terminal values', () => {
  expect(formatTokens(512)).toBe('512');
  expect(formatTokens(1536)).toBe('1.5k');
  expect(formatTokens(12_800)).toBe('13k');
  expect(formatTokens(1_500_000)).toBe('1.5M');
  expect(formatDuration(450)).toBe('450ms');
  expect(formatDuration(2530)).toBe('2.5s');
  expect(formatDuration(62_000)).toBe('1m 2s');
});

test('workspace paths compare through symlinks', () => {
  expect(resolveWorkspaceRoot('/tmp')).toBe(resolveWorkspaceRoot('/private/tmp'));
  expect(samePath('/tmp', '/private/tmp')).toBe(true);
  expect(samePath('/tmp', '/private/var')).toBe(false);
});

test('the shared transport hits the shared core endpoints with bearer auth and error messages', async () => {
  const requests: Array<{url: string; init?: RequestInit}> = [];
  const fakeFetch = (async (url: string | URL | Request, init?: RequestInit) => {
    requests.push({url: String(url), init});
    if (String(url).endsWith('/api/settings')) {
      return new Response(JSON.stringify({activeProvider: 'openai'}), {status: 200, headers: {'Content-Type': 'application/json'}});
    }
    return new Response(JSON.stringify({error: 'unknown workspace'}), {status: 400});
  }) as unknown as typeof fetch;
  const client = createInkTuiClient('http://127.0.0.1:9999/', 'secret-token', fakeFetch);
  const settings = await client.getSettings();
  expect((settings as unknown as {activeProvider: string}).activeProvider).toBe('openai');
  expect(requests[0]?.url).toBe('http://127.0.0.1:9999/api/settings');
  expect((requests[0]?.init?.headers as Record<string, string>).Authorization).toBe('Bearer secret-token');
  await expect(client.createSession('gone')).rejects.toThrow('unknown workspace');
});

function transcriptText(args: Parameters<typeof buildTranscript>[0]): string {
  return buildTranscript(args).lines
    .map(line => line.map(span => span.text).join(''))
    .join('\n');
}

test('tool cards stay one compact summary until their details are expanded', () => {
  const snapshot = makeSnapshot('tools', {
    totalNodes: 1,
    nodes: [{
      key: 't1',
      kind: 'tool',
      toolName: 'read',
      toolStatus: 'done',
      durationMs: 1200,
      argsJson: '{"file_path":"src/app.ts"}',
      callView: {card: 'generic', kind: 'read', title: 'app.ts', description: 'src/app.ts'},
      resultText: 'output line one\nHIDDEN_RESULT_LINE\noutput line three',
    }] as never,
  });
  const base = {snapshot, workspaceRoot: WORKSPACE_ROOT, systemInfo: null, width: 80};
  const compact = transcriptText(base);
  expect(compact).toContain('Read file');
  expect(compact).toContain('app.ts');
  expect(compact).toContain('output line one');
  expect(compact).toContain('1.2s');
  expect(compact).not.toContain('HIDDEN_RESULT_LINE');
  expect(compact).not.toContain('Arguments');

  const detail = listDetailItems(snapshot).find(item => item.kind === 'tool');
  expect(detail).toBeDefined();
  if (!detail) return;
  const expanded = buildTranscript({...base, expandedKeys: new Set([detail.key]), selectedKey: detail.key});
  const expandedText = expanded.lines.map(line => line.map(span => span.text).join('')).join('\n');
  expect(expandedText).toContain('Arguments');
  expect(expandedText).toContain('HIDDEN_RESULT_LINE');
  expect(expanded.anchors.get(detail.key)).toBeDefined();
  expect(expanded.lines[expanded.anchors.get(detail.key)!]?.some(span => span.text.includes('Read file'))).toBe(true);
});

test('a streaming thought keeps a stable one-line header until it is expanded', () => {
  const snapshot = makeSnapshot('thinking', {
    totalNodes: 1,
    nodes: [{
      key: 'a1',
      kind: 'assistant',
      stepStatus: 'thinking',
      blocks: [{type: 'reasoning', text: 'THOUGHT_DETAIL_MARKER still streaming'}],
    }] as never,
  });
  const base = {snapshot, workspaceRoot: WORKSPACE_ROOT, systemInfo: null, width: 80};
  const compact = transcriptText(base);
  expect(compact).toContain('Thinking…');
  expect(compact).not.toContain('THOUGHT_DETAIL_MARKER');

  const detail = listDetailItems(snapshot).find(item => item.kind === 'reasoning');
  expect(detail).toBeDefined();
  if (!detail) return;
  expect(transcriptText({...base, expandedKeys: new Set([detail.key])})).toContain('THOUGHT_DETAIL_MARKER');

  const settled = makeSnapshot('thinking-settled', {
    totalNodes: 1,
    nodes: [{
      key: 'a1',
      kind: 'assistant',
      stepStatus: 'settled',
      reasoningDurationMs: 740,
      blocks: [
        {type: 'reasoning', text: 'THOUGHT_DETAIL_MARKER'},
        {type: 'text', text: 'The answer is ready.'},
      ],
    }] as never,
  });
  const collapsed = transcriptText({...base, snapshot: settled});
  expect(collapsed).toContain('Thought process');
  expect(collapsed).toContain('740ms');
  expect(collapsed).not.toContain('THOUGHT_DETAIL_MARKER');
  expect(collapsed).toContain('The answer is ready.');
});
