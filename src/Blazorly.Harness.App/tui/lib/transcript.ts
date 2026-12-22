import type {
  ContentBlock,
  ConversationNode,
  SessionSnapshot,
  SystemInfo,
} from '../../src/api/types';
import {
  getToolDisplayName,
  getToolDisplaySummary,
} from '../../src/lib/tool-display';
import {formatDuration, formatSpeed, shortPath} from './format';

export interface SpanStyle {
  color?: string;
  bold?: boolean;
  dim?: boolean;
  inverse?: boolean;
}

export interface Span {
  text: string;
  style?: SpanStyle;
}

/** One terminal row. Empty arrays render as a blank line. */
export type ScreenLine = Span[];

const DIM: SpanStyle = {dim: true};
const BOLD: SpanStyle = {bold: true};
const CYAN: SpanStyle = {color: 'cyan'};
const BOLD_CYAN: SpanStyle = {color: 'cyan', bold: true};
const YELLOW: SpanStyle = {color: 'yellow'};
const GREEN: SpanStyle = {color: 'green'};
const RED: SpanStyle = {color: 'red'};

/** An expandable transcript item: one thought block or one tool call. */
export interface DetailItem {
  key: string;
  kind: 'reasoning' | 'tool';
}

function reasoningDetailKey(nodeKey: string, index: number): string {
  return `r:${nodeKey}:${index}`;
}

function toolDetailKey(nodeKey: string): string {
  return `t:${nodeKey}`;
}

/**
 * The stable keys, in transcript order, of every thought and tool card that can be
 * expanded. TuiApp uses this list for selection; the builder uses the same keys.
 */
export function listDetailItems(snapshot: SessionSnapshot): DetailItem[] {
  const items: DetailItem[] = [];
  for (const node of snapshot.nodes) {
    if (node.kind === 'assistant') {
      (node.blocks ?? []).forEach((block, index) => {
        if (block.type === 'reasoning' && block.text?.trim()) {
          items.push({key: reasoningDetailKey(node.key, index), kind: 'reasoning'});
        }
      });
    } else if (node.kind === 'tool') {
      items.push({key: toolDetailKey(node.key), kind: 'tool'});
    }
  }
  return items;
}

function runeWidth(cp: number): number {
  if (cp === 0) return 0;
  if (cp < 32 || (cp >= 0x7f && cp < 0xa0)) return 0;
  if (
    (cp >= 0x0300 && cp <= 0x036f) ||
    (cp >= 0x200b && cp <= 0x200f) ||
    (cp >= 0x202a && cp <= 0x202e) ||
    (cp >= 0x2060 && cp <= 0x206f) ||
    (cp >= 0xfe00 && cp <= 0xfe0f) ||
    (cp >= 0xfe20 && cp <= 0xfe2f) ||
    (cp >= 0x1f3fb && cp <= 0x1f3ff) ||
    cp === 0x20e3
  ) {
    return 0;
  }
  if (
    (cp >= 0x1100 && cp <= 0x115f) ||
    cp === 0x2329 ||
    cp === 0x232a ||
    (cp >= 0x2e80 && cp <= 0xa4cf) ||
    (cp >= 0xac00 && cp <= 0xd7a3) ||
    (cp >= 0xf900 && cp <= 0xfaff) ||
    (cp >= 0xfe10 && cp <= 0xfe19) ||
    (cp >= 0xfe30 && cp <= 0xfe6f) ||
    (cp >= 0xff00 && cp <= 0xff60) ||
    (cp >= 0xffe0 && cp <= 0xffe6) ||
    (cp >= 0x1f300 && cp <= 0x1faff) ||
    (cp >= 0x20000 && cp <= 0x3fffd)
  ) {
    return 2;
  }
  return 1;
}

export function displayWidth(text: string): number {
  let total = 0;
  for (const char of text) total += runeWidth(char.codePointAt(0)!);
  return total;
}

function spanWidth(spans: Span[]): number {
  let total = 0;
  for (const span of spans) total += displayWidth(span.text);
  return total;
}

function sameStyle(a?: SpanStyle, b?: SpanStyle): boolean {
  return (
    a?.color === b?.color &&
    Boolean(a?.bold) === Boolean(b?.bold) &&
    Boolean(a?.dim) === Boolean(b?.dim) &&
    Boolean(a?.inverse) === Boolean(b?.inverse)
  );
}

function appendSpan(line: ScreenLine, text: string, style?: SpanStyle): void {
  if (!text) return;
  if (line.length > 0 && sameStyle(line[line.length - 1]!.style, style)) {
    line[line.length - 1] = {...line[line.length - 1]!, text: line[line.length - 1]!.text + text};
  } else {
    line.push(style ? {text, style} : {text});
  }
}

function plain(text: string, style?: SpanStyle): Span[] {
  return text ? [{text, ...(style ? {style} : {})}] : [];
}

function trimTrailingWhitespace(line: ScreenLine): ScreenLine {
  const result = [...line];
  while (result.length > 0 && /\s+$/.test(result[result.length - 1]!.text)) {
    const last = result[result.length - 1]!;
    const trimmed = last.text.replace(/\s+$/, '');
    if (trimmed) {
      result[result.length - 1] = {...last, text: trimmed};
      break;
    }
    result.pop();
  }
  return result;
}

function splitParagraphs(spans: Span[]): Span[][] {
  const paragraphs: Span[][] = [[]];
  for (const span of spans) {
    const parts = span.text.split('\n');
    parts.forEach((part, index) => {
      if (part) paragraphs[paragraphs.length - 1]!.push({...span, text: part});
      if (index < parts.length - 1) paragraphs.push([]);
    });
  }
  return paragraphs;
}

function wrapHard(spans: Span[], width: number): ScreenLine[] {
  const safeWidth = Math.max(1, width);
  const output: ScreenLine[] = [];
  let current: ScreenLine = [];
  let used = 0;
  for (const span of spans) {
    for (const char of span.text) {
      if (char === '\n') {
        output.push(current);
        current = [];
        used = 0;
        continue;
      }
      const w = runeWidth(char.codePointAt(0)!);
      if (w === 0) {
        appendSpan(current, char, span.style);
        continue;
      }
      if (used + w > safeWidth) {
        output.push(current);
        current = [];
        used = 0;
      }
      appendSpan(current, char, span.style);
      used += w;
    }
  }
  output.push(current);
  return output;
}

function wrapWords(spans: Span[], width: number): ScreenLine[] {
  const safeWidth = Math.max(1, width);
  interface Token {
    text: string;
    style?: SpanStyle;
    whitespace: boolean;
  }
  const tokens: Token[] = [];
  for (const span of spans) {
    let whitespace: boolean | null = null;
    let buffer = '';
    const flush = (): void => {
      if (buffer) tokens.push({text: buffer, style: span.style, whitespace: whitespace ?? false});
      buffer = '';
    };
    for (const char of span.text.replace(/\t/g, ' ')) {
      const isWhitespace = /\s/.test(char);
      if (whitespace !== null && whitespace !== isWhitespace) flush();
      whitespace = isWhitespace;
      buffer += char;
    }
    flush();
  }
  if (tokens.length === 0) return [[]];

  const output: ScreenLine[] = [];
  let current: ScreenLine = [];
  let currentWidth = 0;
  const flushLine = (): void => {
    const trimmed = trimTrailingWhitespace(current);
    output.push(trimmed);
    current = [];
    currentWidth = 0;
  };

  for (const token of tokens) {
    const tokenWidth = displayWidth(token.text);
    if (token.whitespace) {
      if (currentWidth === 0) continue;
      if (currentWidth + tokenWidth <= safeWidth) {
        appendSpan(current, token.text, token.style);
        currentWidth += tokenWidth;
      } else {
        flushLine();
      }
      continue;
    }
    if (tokenWidth <= safeWidth) {
      if (currentWidth > 0 && currentWidth + tokenWidth > safeWidth) flushLine();
      appendSpan(current, token.text, token.style);
      currentWidth += tokenWidth;
      continue;
    }
    if (currentWidth > 0) flushLine();
    let remainder = token.text;
    while (displayWidth(remainder) > safeWidth) {
      let piece = '';
      let rest = '';
      let used = 0;
      let split = false;
      for (const char of remainder) {
        const w = runeWidth(char.codePointAt(0)!);
        if (!split && used + w <= safeWidth) {
          piece += char;
          used += w;
        } else {
          split = true;
          rest += char;
        }
      }
      if (!piece) piece = remainder[0]!;
      output.push(plain(piece, token.style));
      remainder = rest || remainder.slice(piece.length);
    }
    if (remainder) {
      appendSpan(current, remainder, token.style);
      currentWidth = displayWidth(remainder);
    }
  }
  if (current.length > 0 || output.length === 0) flushLine();
  return output;
}

export function wrapSpans(spans: Span[], width: number, preserveWhitespace = false): ScreenLine[] {
  const safeWidth = Math.max(1, width);
  if (preserveWhitespace) return wrapHard(spans, safeWidth);
  const output: ScreenLine[] = [];
  for (const paragraph of splitParagraphs(spans)) {
    if (paragraph.length === 0) {
      output.push([]);
      continue;
    }
    output.push(...wrapWords(paragraph, safeWidth));
  }
  return output.length > 0 ? output : [[]];
}

function prefixLines(lines: ScreenLine[], prefix: Span[]): ScreenLine[] {
  const blank = plain(' '.repeat(spanWidth(prefix)));
  return lines.map((line, index) => (index === 0 ? [...prefix, ...line] : [...blank, ...line]));
}

function hanging(prefix: Span[], body: Span[], width: number): ScreenLine[] {
  const prefixWidth = spanWidth(prefix);
  const wrapped = wrapSpans(body, Math.max(1, width - prefixWidth));
  const padding = plain(' '.repeat(prefixWidth));
  return wrapped.map((line, index) => (index === 0 ? [...prefix, ...line] : [...padding, ...line]));
}

const INLINE_PATTERN = /(\*\*|__)(.+?)\1|`([^`]+)`|!\[([^\]]*)\]\(([^)]+)\)|\[([^\]]+)\]\(([^)]+)\)|\*([^*\n]+)\*/g;

function inline(text: string, base: SpanStyle = {}): Span[] {
  const spans: Span[] = [];
  let cursor = 0;
  for (const match of text.matchAll(INLINE_PATTERN)) {
    const index = match.index ?? 0;
    if (index > cursor) spans.push({text: text.slice(cursor, index), style: base});
    if (match[2] !== undefined) spans.push({text: match[2], style: {...base, bold: true}});
    else if (match[3] !== undefined) spans.push({text: match[3], style: {...base, color: 'cyan'}});
    else if (match[4] !== undefined) spans.push({text: `[image${match[4] ? `: ${match[4]}` : ''}]`, style: {...base, dim: true}});
    else if (match[6] !== undefined) {
      spans.push({text: match[6], style: base});
      spans.push({text: ` (${match[7]})`, style: {...base, dim: true}});
    } else if (match[8] !== undefined) spans.push({text: match[8], style: {...base, dim: true}});
    cursor = index + match[0].length;
  }
  if (cursor < text.length) spans.push({text: text.slice(cursor), style: base});
  return spans.length > 0 ? spans : [{text: ' ', style: base}];
}

export function markdownLines(text: string, width: number): ScreenLine[] {
  const lines = text.replace(/\r/g, '').split('\n');
  const output: ScreenLine[] = [];
  let code: string[] | null = null;

  const flushCode = (): void => {
    if (!code) return;
    const block = code;
    code = null;
    for (const source of block) {
      const wrapped = wrapSpans(plain(source || ' ', {color: 'cyan'}), Math.max(1, width - 4), true);
      for (const line of wrapped) output.push([...plain('  │ ', DIM), ...line]);
    }
  };

  for (const raw of lines) {
    if (/^\s*(```|~~~)/.test(raw)) {
      if (code === null) code = [];
      else flushCode();
      continue;
    }
    if (code !== null) {
      code.push(raw);
      continue;
    }
    if (!raw.trim()) {
      output.push([]);
      continue;
    }
    if (/^\s*\|?(\s*:?-{3,}:?\s*\|)+\s*:?-*:?\s*\|?\s*$/.test(raw)) continue;
    const heading = /^\s{0,3}(#{1,6})\s+(.*)$/.exec(raw);
    if (heading) {
      output.push(...wrapSpans(inline(heading[2]!.replace(/\s+#+\s*$/, ''), BOLD), width));
      continue;
    }
    if (/^\s*([-*_])\1{2,}\s*$/.test(raw)) {
      output.push(plain('─'.repeat(Math.min(36, width)), DIM));
      continue;
    }
    const quote = /^\s*>\s?(.*)$/.exec(raw);
    if (quote) {
      output.push(...hanging(plain('│ ', DIM), inline(quote[1]!, DIM), width));
      continue;
    }
    const bullet = /^(\s*)[-*+]\s+(.*)$/.exec(raw);
    if (bullet) {
      const prefix = [...plain('  '), ...plain(`${bullet[1] ?? ''}• `, CYAN)];
      output.push(...hanging(prefix, inline(bullet[2]!, {}), width));
      continue;
    }
    const ordered = /^(\s*)(\d+[.)])\s+(.*)$/.exec(raw);
    if (ordered) {
      const prefix = [...plain('  '), ...plain(`${ordered[1] ?? ''}${ordered[2]!} `), ...plain('', DIM)];
      output.push(...hanging(prefix, inline(ordered[3]!, {}), width));
      continue;
    }
    output.push(...wrapSpans(inline(raw), width));
  }
  flushCode();
  return output;
}

function welcomeLines(
  snapshot: SessionSnapshot,
  workspaceRoot: string,
  systemInfo: SystemInfo | null,
  width: number,
): ScreenLine[] {
  const output: ScreenLine[] = [];
  output.push(plain('A local coding agent with receipts.', BOLD));
  output.push(...wrapSpans(plain(`Workspace  ${shortPath(workspaceRoot, Math.max(12, width - 11))}`, DIM), width));
  output.push(...wrapSpans(plain(`Session    ${snapshot.id}`, DIM), width));
  output.push([]);
  output.push(...wrapSpans(plain('Type a task below. /help lists every command and shortcut.'), width));
  output.push([]);
  output.push(plain('  /resume   open a saved session here', DIM));
  output.push(plain('  /model    select a configured model', DIM));
  output.push(plain('  /tasks    see the current task list', DIM));
  output.push(plain('  /agents   see delegated agents', DIM));
  if (!snapshot.route.hasModelRoute) {
    output.push([]);
    output.push(plain('No model route configured.', YELLOW));
    output.push(...wrapSpans(plain('Run `blazorly` to open Settings → Providers and add a provider, then use /model here.', YELLOW), width));
  }
  if (systemInfo?.settingsLoadError) {
    output.push([]);
    output.push(...wrapSpans(plain(`Settings could not be loaded: ${systemInfo.settingsLoadError}`, RED), width));
  }
  return output;
}

function userNode(node: ConversationNode, width: number): ScreenLine[] {
  const output: ScreenLine[] = [plain('YOU', BOLD_CYAN)];
  for (const block of node.message?.content ?? []) {
    if (block.type === 'text' && block.text?.trim()) {
      for (const line of wrapSpans(plain(block.text), Math.max(1, width - 2), true)) {
        output.push([...plain('  '), ...line]);
      }
    } else if (block.type === 'image') {
      output.push(plain('  [image attachment]', DIM));
    }
  }
  return output;
}

interface NodeRender {
  lines: ScreenLine[];
  details: Array<{key: string; offset: number}>;
}

function selectedLines(lines: ScreenLine[]): ScreenLine[] {
  return lines.map(line =>
    line.map(span => ({...span, style: {...(span.style ?? {}), inverse: true}})),
  );
}

function reasoningHeaderLines(
  active: boolean,
  expanded: boolean,
  durationMs: number | null,
  width: number,
  selected: boolean,
): ScreenLine[] {
  const spans: Span[] = [
    {text: `${expanded ? '▾' : '▸'} `, style: DIM},
    {text: active ? 'Thinking…' : 'Thought process', style: active ? YELLOW : DIM},
  ];
  if (!active && durationMs != null) spans.push({text: ` · ${formatDuration(durationMs)}`, style: DIM});
  const lines = wrapSpans(spans, width);
  return selected ? selectedLines(lines) : lines;
}

function assistantNode(
  node: ConversationNode,
  width: number,
  expandedKeys: ReadonlySet<string>,
  selectedKey: string | null,
): NodeRender {
  const blocks = node.blocks ?? [];
  const active = node.stepStatus === 'streaming' || node.stepStatus === 'thinking';
  const reasoningBlocks = blocks
    .map((block, index) => ({block, index}))
    .filter(
      (entry): entry is {block: Extract<ContentBlock, {type: 'reasoning'}>; index: number} =>
        entry.block.type === 'reasoning' && Boolean(entry.block.text?.trim()),
    );
  const body = blocks.filter(
    block => block.type !== 'reasoning' && (block.type !== 'text' || Boolean(block.text?.trim())),
  );
  if (reasoningBlocks.length === 0 && body.length === 0) {
    return {lines: active ? [plain('◌ Thinking…', YELLOW)] : [], details: []};
  }
  const activeThinking = active && body.length === 0;
  const output: ScreenLine[] = [];
  const details: Array<{key: string; offset: number}> = [];

  reasoningBlocks.forEach(({block, index}, position) => {
    if (position > 0) output.push([]);
    const key = reasoningDetailKey(node.key, index);
    details.push({key, offset: output.length});
    const expanded = expandedKeys.has(key);
    output.push(
      ...reasoningHeaderLines(
        activeThinking,
        expanded,
        node.reasoningDurationMs ?? null,
        width,
        selectedKey === key,
      ),
    );
    if (expanded) {
      output.push(
        ...prefixLines(
          markdownLines(block.text.trim(), Math.max(1, width - 2)),
          plain('  '),
        ),
      );
    }
  });

  if (body.length > 0) {
    if (reasoningBlocks.length > 0) output.push([]);
    output.push(plain('BLZORLY', BOLD_CYAN));
    for (const block of body) {
      if (block.type === 'text' && block.text?.trim()) {
        for (const line of markdownLines(block.text, Math.max(1, width - 2))) {
          output.push([...plain('  '), ...line]);
        }
      } else if (block.type === 'tool-call') {
        output.push(plain(`  → calling ${block.name ?? 'tool'}`, DIM));
      }
    }
  }
  return {lines: output, details};
}

const MAX_TOOL_DISPLAY_CHARS = 8000;

function flattenArgs(argsJson?: string | null): string {
  const flat = (argsJson ?? '').replace(/\s+/g, ' ').trim();
  return flat.length > 120 ? `${flat.slice(0, 119)}…` : flat;
}

function prettyArgs(argsJson?: string | null): string | null {
  if (!argsJson?.trim()) return null;
  try {
    const parsed: unknown = JSON.parse(argsJson);
    if (parsed !== null && typeof parsed === 'object') return JSON.stringify(parsed, null, 2);
  } catch {
    // Not JSON: show the raw argument text.
  }
  return argsJson.trim();
}

function firstResultLine(resultText?: string | null): string {
  if (!resultText) return '';
  const line = resultText
    .split('\n')
    .map(entry => entry.trim())
    .find(Boolean) ?? '';
  return line.length > 84 ? `${line.slice(0, 84)}…` : line;
}

function clipDisplayText(text: string): {text: string; note: string | null} {
  if (text.length <= MAX_TOOL_DISPLAY_CHARS) return {text, note: null};
  return {
    text: text.slice(0, MAX_TOOL_DISPLAY_CHARS),
    note: `… (${Math.round(text.length / 1024)} KB total — truncated in view; full text is in the session log)`,
  };
}

function toolNode(
  node: ConversationNode,
  width: number,
  expanded: boolean,
  selected: boolean,
): ScreenLine[] {
  const status = node.toolStatus ?? 'done';
  const failed = node.isError || status === 'error';
  const running = status === 'running';
  const marker = running ? '◌' : failed ? '✗' : '✓';
  const markerStyle: SpanStyle = {color: running ? 'yellow' : failed ? 'red' : 'green'};
  const name = getToolDisplayName(node.toolName);
  const summary = getToolDisplaySummary(node) || (node.callView?.path
    ? `${node.callView.path}${node.callView.line != null ? `:${node.callView.line}` : ''}`
    : flattenArgs(node.argsJson));
  const duration = running ? '' : formatDuration(node.durationMs);
  const preview = firstResultLine(node.resultText);
  const header: Span[] = [
    {text: `${marker} `, style: markerStyle},
    {text: name, style: BOLD},
  ];
  if (summary) appendSpan(header, `  ${summary}`, DIM);
  if (preview && !expanded) appendSpan(header, `  · ${preview}`, DIM);
  if (duration) appendSpan(header, `  · ${duration}`, DIM);
  const headerLines = wrapSpans(header, width);
  const output = selected ? selectedLines(headerLines) : headerLines;
  if (!expanded) return output;

  const details: ScreenLine[] = [];
  const gap = (): void => {
    if (details.length > 0 && details[details.length - 1]!.length > 0) details.push([]);
  };
  const heading = (label: string): void => {
    gap();
    details.push(plain(`  ${label}`, DIM));
  };
  const block = (text: string, color?: string): void => {
    const {text: clipped, note} = clipDisplayText(text);
    for (const source of clipped.replace(/\r/g, '').split('\n')) {
      for (const line of wrapSpans(plain(source || ' ', color ? {color} : undefined), Math.max(1, width - 2), true)) {
        details.push([...plain('  '), ...line]);
      }
    }
    if (note) {
      for (const line of wrapSpans(plain(note, DIM), Math.max(1, width - 2))) {
        details.push([...plain('  '), ...line]);
      }
    }
  };
  const diff = node.callView?.card === 'diff' ? node.callView.diff : null;
  if (diff) {
    gap();
    if (diff.path) details.push(...wrapSpans(plain(`  ${diff.path}`, DIM), width));
    if (diff.oldText) {
      for (const source of diff.oldText.replace(/\r/g, '').split('\n')) {
        details.push(...hanging(plain('  - ', RED), plain(source || ' ', RED), width));
      }
    }
    for (const source of (diff.newText ?? '').replace(/\r/g, '').split('\n')) {
      details.push(...hanging(plain('  + ', GREEN), plain(source || ' ', GREEN), width));
    }
  } else if (node.argsJson) {
    heading('Arguments');
    block(prettyArgs(node.argsJson) ?? node.argsJson);
  }
  if (node.resultText) {
    heading('Result');
    block(node.resultText, failed ? 'red' : undefined);
  } else if (running) {
    heading('Running…');
  } else if (!diff && !node.argsJson) {
    gap();
    details.push(plain('  No arguments or output recorded.', DIM));
  }
  return [...output, ...details];
}

function commandNode(node: ConversationNode, width: number): ScreenLine[] {
  const output: ScreenLine[] = [plain(`${node.commandName ?? '/command'}${node.commandArgs ? ` ${node.commandArgs}` : ''}`, BOLD_CYAN)];
  if (node.commandText) {
    const failed = node.commandOk === false;
    for (const source of node.commandText.split('\n').slice(0, 24)) {
      for (const line of wrapSpans(plain(source, failed ? RED : DIM), Math.max(1, width - 2), true)) {
        output.push([...plain('  '), ...line]);
      }
    }
  }
  return output;
}

function turnEndNode(node: ConversationNode, width: number): ScreenLine[] {
  const reason = node.reason;
  let text = 'Turn ended.';
  if (reason?.kind === 'error') text = reason.message || `Error (${reason.code})`;
  else if (reason?.kind === 'aborted' && reason.cause === 'user') text = 'Stopped by you.';
  else if (reason?.kind === 'aborted') text = `Aborted (${reason.cause}).`;
  else if (reason?.kind === 'max-tokens') text = 'Reached max output tokens.';
  else if (reason?.kind === 'blocked') text = 'Turn blocked.';
  else if (reason?.kind === 'interrupted') text = 'Turn interrupted.';
  const style = reason?.kind === 'error' ? RED : YELLOW;
  return wrapSpans(plain(`! ${text}`, style), width);
}

function turnOkLine(node: ConversationNode, width: number): ScreenLine {
  const summary = [
    node.durationMs != null ? formatDuration(node.durationMs) : 'Done',
    node.tokensPerSecond != null ? `${formatSpeed(node.tokensPerSecond)} tok/s` : null,
  ].filter(Boolean).join('  ·  ');
  const available = Math.max(0, width - displayWidth(summary) - 2);
  const left = Math.floor(available / 2);
  const right = available - left;
  return [
    ...plain('─'.repeat(left), DIM),
    ...plain(` ${summary} `, DIM),
    ...plain('─'.repeat(right), DIM),
  ];
}

function nodeRender(
  node: ConversationNode,
  width: number,
  expandedKeys: ReadonlySet<string>,
  selectedKey: string | null,
): NodeRender {
  switch (node.kind) {
    case 'user':
      return {lines: userNode(node, width), details: []};
    case 'assistant':
      return assistantNode(node, width, expandedKeys, selectedKey);
    case 'tool': {
      const key = toolDetailKey(node.key);
      return {
        lines: toolNode(node, width, expandedKeys.has(key), selectedKey === key),
        details: [{key, offset: 0}],
      };
    }
    case 'command':
      return {lines: commandNode(node, width), details: []};
    case 'turn-ok':
      return {lines: [turnOkLine(node, width)], details: []};
    case 'turn-end':
      return {lines: turnEndNode(node, width), details: []};
    default:
      return {lines: [], details: []};
  }
}

export interface TranscriptBuild {
  lines: ScreenLine[];
  /** Start line (from the top of the transcript) of each expandable item's header. */
  anchors: Map<string, number>;
}

export function buildTranscript(args: {
  snapshot: SessionSnapshot;
  workspaceRoot: string;
  systemInfo: SystemInfo | null;
  width: number;
  expandedKeys?: ReadonlySet<string>;
  selectedKey?: string | null;
}): TranscriptBuild {
  const width = Math.max(16, args.width);
  const {snapshot} = args;
  const expandedKeys = args.expandedKeys ?? new Set<string>();
  const selectedKey = args.selectedKey ?? null;
  const output: ScreenLine[] = [];
  const anchors = new Map<string, number>();

  if (snapshot.hiddenCount > 0) {
    output.push(...wrapSpans(plain(`${snapshot.hiddenCount} earlier entries hidden  ·  /earlier to load`, DIM), width));
    output.push([]);
  }

  if (snapshot.nodes.length === 0) {
    output.push(...welcomeLines(snapshot, args.workspaceRoot, args.systemInfo, width));
    if (snapshot.pendingInteractions.length > 0) {
      output.push(...wrapSpans(plain(`${snapshot.pendingInteractions.length} pending request${snapshot.pendingInteractions.length === 1 ? '' : 's'}`, YELLOW), width));
    }
    return {lines: output, anchors};
  }

  for (const node of snapshot.nodes) {
    const rendered = nodeRender(node, width, expandedKeys, selectedKey);
    if (rendered.lines.length === 0) continue;
    if (output.length > 0 && output[output.length - 1]!.length > 0) output.push([]);
    const base = output.length;
    output.push(...rendered.lines);
    for (const detail of rendered.details) anchors.set(detail.key, base + detail.offset);
  }
  if (snapshot.running || snapshot.compacting) {
    if (output.length > 0 && output[output.length - 1]!.length > 0) output.push([]);
    output.push(...wrapSpans(plain(`◌ ${snapshot.compacting ? 'Compacting context…' : 'Working…'}`, YELLOW), width));
  }
  return {lines: output, anchors};
}

export function buildTranscriptLines(args: Parameters<typeof buildTranscript>[0]): ScreenLine[] {
  return buildTranscript(args).lines;
}
