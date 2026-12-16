import { createContext, memo, useContext, useMemo } from 'react';
import ReactMarkdown, { type Components, type Options } from 'react-markdown';
import remarkGfm from 'remark-gfm';
import hljs from 'highlight.js/lib/common';
import { CopyButton } from '@/components/opensource-ui';
import { cn } from '@/lib/utils';
import { MermaidDiagram } from './MermaidDiagram';

interface MarkdownViewProps {
  markdown: string;
  settled?: boolean;
  compact?: boolean;
  className?: string;
}

const REMARK_PLUGINS: Options['remarkPlugins'] = [[remarkGfm, { singleTilde: false }]];

const InsidePreContext = createContext(false);
const SettledContext = createContext(true);

const PLAIN_TEXT_LANGUAGES = new Set([
  'text',
  'txt',
  'plaintext',
  'plain',
  'tree',
  'ascii',
  'output',
  'log',
  'console',
]);

function looksLikeAsciiTree(code: string): boolean {
  return /^[│├└─\s]*[├└]──/m.test(code);
}

function CodeBlock({ language, code }: { language: string; code: string }) {
  const normalizedLang = language.toLowerCase();

  const highlighted = useMemo(() => {
    if (PLAIN_TEXT_LANGUAGES.has(normalizedLang)) return null;
    if (!normalizedLang && looksLikeAsciiTree(code)) return null;
    try {
      if (normalizedLang && hljs.getLanguage(normalizedLang)) {
        return hljs.highlight(code, { language: normalizedLang, ignoreIllegals: true }).value;
      }
      if (!normalizedLang && code.length <= 16_000) {
        return hljs.highlightAuto(code).value;
      }
    } catch {
      // fall back to plain text
    }
    return null;
  }, [code, normalizedLang]);

  return (
    <div className="my-3 overflow-hidden rounded-xl border border-neutral-200 bg-white">
      <div className="flex items-center justify-between border-b border-neutral-100 bg-neutral-50 px-3 py-1.5">
        <span className="font-mono text-[0.6875rem] text-neutral-500">{language || 'text'}</span>
        <CopyButton value={code} label="Copy" copiedLabel="Copied" size="xs" />
      </div>
      <pre className="overflow-x-auto bg-white p-3.5 text-xs leading-relaxed">
        {highlighted ? (
          <code className="hljs" dangerouslySetInnerHTML={{ __html: highlighted }} />
        ) : (
          <code className="text-neutral-800">{code}</code>
        )}
      </pre>
    </div>
  );
}

function PreNode({ children }: React.ComponentPropsWithoutRef<'pre'>) {
  return <InsidePreContext.Provider value={true}>{children}</InsidePreContext.Provider>;
}

function CodeNode({ className: codeClass, children, ...props }: React.ComponentPropsWithoutRef<'code'>) {
  const insidePre = useContext(InsidePreContext);
  const settled = useContext(SettledContext);
  const match = /language-([^\s]+)/.exec(codeClass ?? '');
  const raw = String(children);
  const isBlock = insidePre || Boolean(match);

  if (isBlock) {
    const language = match?.[1] ?? '';
    const text = raw.replace(/\n$/, '');
    if (language.toLowerCase() === 'mermaid') {
      return <MermaidDiagram code={text} settled={settled} />;
    }
    return <CodeBlock language={language} code={text} />;
  }

  return (
    <code className={codeClass} {...props}>
      {children}
    </code>
  );
}

function LinkNode({ href, children, ...props }: React.ComponentPropsWithoutRef<'a'>) {
  const external = href && /^https?:\/\//i.test(href);
  return (
    <a
      href={href}
      target={external ? '_blank' : undefined}
      rel={external ? 'noopener noreferrer' : undefined}
      {...props}
    >
      {children}
    </a>
  );
}

const MARKDOWN_COMPONENTS: Components = {
  pre: PreNode,
  code: CodeNode,
  a: LinkNode,
};

export const MarkdownView = memo(function MarkdownView({
  markdown,
  settled = true,
  compact = false,
  className,
}: MarkdownViewProps) {
  return (
    <SettledContext.Provider value={settled}>
      <div className={cn('harness-prose', compact && 'harness-prose-compact', className)}>
        <ReactMarkdown remarkPlugins={REMARK_PLUGINS} components={MARKDOWN_COMPONENTS}>
          {markdown}
        </ReactMarkdown>
      </div>
    </SettledContext.Provider>
  );
});
