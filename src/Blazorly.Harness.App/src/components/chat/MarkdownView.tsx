import { memo, useMemo } from 'react';
import ReactMarkdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import hljs from 'highlight.js/lib/common';
import { CopyButton } from '@/components/opensource-ui';
import { cn } from '@/lib/utils';
import { MermaidDiagram } from './MermaidDiagram';

interface MarkdownViewProps {
  markdown: string;
  settled?: boolean;
  className?: string;
}

function CodeBlock({ language, code, settled }: { language: string; code: string; settled: boolean }) {
  const highlighted = useMemo(() => {
    try {
      if (language && hljs.getLanguage(language)) {
        return hljs.highlight(code, { language, ignoreIllegals: true }).value;
      }
      if (code.length <= 16_000) {
        return hljs.highlightAuto(code).value;
      }
    } catch {
      // fall back to plain text
    }
    return null;
  }, [code, language]);

  if (language.toLowerCase() === 'mermaid') {
    return <MermaidDiagram code={code} settled={settled} />;
  }

  return (
    <div className="my-3 overflow-hidden rounded-xl border border-neutral-200 bg-white">
      <div className="flex items-center justify-between border-b border-neutral-100 bg-neutral-50 px-3 py-1.5">
        <span className="font-mono text-[11px] text-neutral-500">{language || 'text'}</span>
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

export const MarkdownView = memo(function MarkdownView({
  markdown,
  settled = true,
  className,
}: MarkdownViewProps) {
  return (
    <div className={cn('harness-prose', className)}>
      <ReactMarkdown
        remarkPlugins={[remarkGfm]}
        components={{
          pre({ children }) {
            return <>{children}</>;
          },
          code({ className: codeClass, children, ...props }) {
            const match = /language-([^\s]+)/.exec(codeClass ?? '');
            const text = String(children).replace(/\n$/, '');
            const isBlock = Boolean(match) || text.includes('\n');
            if (isBlock) {
              return <CodeBlock language={match?.[1] ?? ''} code={text} settled={settled} />;
            }
            return (
              <code className={codeClass} {...props}>
                {children}
              </code>
            );
          },
          a({ href, children, ...props }) {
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
          },
        }}
      >
        {markdown}
      </ReactMarkdown>
    </div>
  );
});
