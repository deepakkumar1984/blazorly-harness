import { css } from '@codemirror/lang-css';
import { go } from '@codemirror/lang-go';
import { html } from '@codemirror/lang-html';
import { javascript } from '@codemirror/lang-javascript';
import { json } from '@codemirror/lang-json';
import { markdown } from '@codemirror/lang-markdown';
import { python } from '@codemirror/lang-python';
import { rust } from '@codemirror/lang-rust';
import { sql } from '@codemirror/lang-sql';
import { xml } from '@codemirror/lang-xml';
import { yaml } from '@codemirror/lang-yaml';
import { HighlightStyle, StreamLanguage, syntaxHighlighting } from '@codemirror/language';
import { csharp } from '@codemirror/legacy-modes/mode/clike';
import { dockerFile } from '@codemirror/legacy-modes/mode/dockerfile';
import { shell } from '@codemirror/legacy-modes/mode/shell';
import { toml } from '@codemirror/legacy-modes/mode/toml';
import type { Extension } from '@codemirror/state';
import { EditorView } from '@codemirror/view';
import { tags } from '@lezer/highlight';

export const harnessEditorTheme = EditorView.theme({
  '&': {
    height: '100%',
    backgroundColor: 'var(--background)',
    color: 'var(--foreground)',
    fontFamily: 'var(--font-mono)',
    fontSize: '0.875rem',
  },
  '.cm-scroller': {
    fontFamily: 'var(--font-mono)',
    lineHeight: '1.6',
    overflow: 'auto',
  },
  '.cm-content': {
    padding: '12px 0',
    caretColor: 'var(--primary)',
  },
  '.cm-cursor, .cm-dropCursor': {
    borderLeftColor: 'var(--primary)',
    borderLeftWidth: '2px',
  },
  '.cm-gutters': {
    backgroundColor: 'var(--surface-sidebar)',
    color: 'var(--muted-foreground)',
    borderRight: '1px solid var(--border)',
    paddingRight: '4px',
  },
  '.cm-lineNumbers .cm-gutterElement': {
    padding: '0 10px 0 12px',
    minWidth: '42px',
    fontVariantNumeric: 'tabular-nums',
  },
  '.cm-activeLine': {
    backgroundColor: 'color-mix(in srgb, var(--accent) 55%, transparent)',
  },
  '.cm-activeLineGutter': {
    backgroundColor: 'var(--accent)',
    color: 'var(--foreground)',
  },
  '&.cm-focused .cm-selectionBackground, .cm-selectionBackground, .cm-content ::selection': {
    backgroundColor: 'color-mix(in srgb, var(--primary) 24%, transparent)',
  },
  '.cm-matchingBracket': {
    backgroundColor: 'color-mix(in srgb, var(--primary) 18%, transparent)',
    outline: '1px solid color-mix(in srgb, var(--primary) 45%, transparent)',
  },
  '.cm-panels': {
    backgroundColor: 'var(--surface-sidebar)',
    color: 'var(--foreground)',
    borderColor: 'var(--border)',
  },
  '.cm-searchMatch': {
    backgroundColor: 'var(--warning-soft)',
    outline: '1px solid var(--warning)',
  },
  '.cm-searchMatch.cm-searchMatch-selected': {
    backgroundColor: 'color-mix(in srgb, var(--primary) 28%, transparent)',
  },
  '.cm-foldPlaceholder': {
    backgroundColor: 'var(--muted)',
    border: '1px solid var(--border)',
    color: 'var(--muted-foreground)',
  },
});

const harnessHighlightStyle = HighlightStyle.define([
  { tag: [tags.comment, tags.lineComment, tags.blockComment], color: 'var(--hl-comment)', fontStyle: 'italic' },
  { tag: [tags.keyword, tags.modifier, tags.controlKeyword, tags.operatorKeyword], color: 'var(--hl-keyword)' },
  { tag: [tags.string, tags.special(tags.string)], color: 'var(--hl-string)' },
  { tag: [tags.number, tags.bool, tags.null, tags.atom], color: 'var(--hl-number)' },
  { tag: [tags.function(tags.variableName), tags.definition(tags.variableName), tags.className], color: 'var(--hl-title)' },
  { tag: [tags.typeName, tags.attributeName, tags.propertyName], color: 'var(--hl-attr)' },
  { tag: [tags.meta, tags.tagName], color: 'var(--hl-meta)' },
  { tag: tags.deleted, color: 'var(--hl-del)' },
  { tag: tags.inserted, color: 'var(--hl-add)' },
  { tag: tags.heading, fontWeight: '600', color: 'var(--hl-title)' },
]);

export const harnessSyntaxHighlighting = syntaxHighlighting(harnessHighlightStyle);

export function languageForPath(relativePath: string): { label: string; extension: Extension | null } {
  const lower = relativePath.toLowerCase();
  const base = lower.split('/').pop() ?? lower;

  if (base === 'dockerfile' || base.startsWith('dockerfile.')) {
    return { label: 'Dockerfile', extension: StreamLanguage.define(dockerFile) };
  }

  const dot = base.lastIndexOf('.');
  const ext = dot >= 0 ? base.slice(dot) : '';

  switch (ext) {
    case '.ts':
      return { label: 'TypeScript', extension: javascript({ typescript: true }) };
    case '.tsx':
      return { label: 'TSX', extension: javascript({ typescript: true, jsx: true }) };
    case '.js':
    case '.mjs':
    case '.cjs':
      return { label: 'JavaScript', extension: javascript() };
    case '.jsx':
      return { label: 'JSX', extension: javascript({ jsx: true }) };
    case '.cs':
      return { label: 'C#', extension: StreamLanguage.define(csharp) };
    case '.razor':
    case '.cshtml':
      return { label: 'Razor', extension: html() };
    case '.json':
    case '.jsonc':
      return { label: 'JSON', extension: json() };
    case '.html':
    case '.htm':
      return { label: 'HTML', extension: html() };
    case '.css':
    case '.scss':
      return { label: 'CSS', extension: css() };
    case '.md':
    case '.mdx':
      return { label: 'Markdown', extension: markdown() };
    case '.py':
      return { label: 'Python', extension: python() };
    case '.rs':
      return { label: 'Rust', extension: rust() };
    case '.go':
      return { label: 'Go', extension: go() };
    case '.sql':
      return { label: 'SQL', extension: sql() };
    case '.xml':
    case '.csproj':
    case '.fsproj':
    case '.slnx':
    case '.props':
    case '.targets':
    case '.svg':
    case '.xaml':
      return { label: 'XML', extension: xml() };
    case '.yml':
    case '.yaml':
      return { label: 'YAML', extension: yaml() };
    case '.sh':
    case '.bash':
    case '.zsh':
      return { label: 'Shell', extension: StreamLanguage.define(shell) };
    case '.toml':
      return { label: 'TOML', extension: StreamLanguage.define(toml) };
    default:
      return { label: ext ? ext.slice(1).toUpperCase() : 'Plain text', extension: null };
  }
}
