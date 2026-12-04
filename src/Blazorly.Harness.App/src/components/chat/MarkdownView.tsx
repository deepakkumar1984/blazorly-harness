import { memo, useMemo, useState } from 'react';
import ReactMarkdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import hljs from 'highlight.js/lib/common';
import { Check, Copy } from 'lucide-react';
import { cn } from '@/lib/utils';
import { MermaidDiagram } from './MermaidDiagram';

interface MarkdownViewProps {
  markdown: string;
  settled?: boolean;
  className?: string;
}

function CodeBlock({ language, code, settled }: { language: string; code: string; settled: boolean }) {
  const [copied, setCopied] = useState(false);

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

  const handleCopy = async () => {
    try {
      await navigator.clipboard.writeText(code);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 1400);
    } catch {
      // clipboard unavailable
    }
  };

  return (
    <div className="my-3 overflow-hidden rounded-lg border border-border bg-card">
      <div className="flex items-center justify-between border-b border-border bg-muted/45 px-3 py-1">
        <span className="font-mono text-[11px] text-muted-foreground">{language || 'text'}</span>
        <button
          type="button"
          onClick={() => void handleCopy()}
          className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-xs text-muted-foreground transition-colors hover:bg-accent hover:text-foreground cursor-pointer"
        >
          {copied ? <Check className="h-3.5 w-3.5 text-success" /> : <Copy className="h-3.5 w-3.5" />}
          <span>{copied ? 'Copied' : 'Copy'}</span>
        </button>
      </div>
      <pre className="overflow-x-auto p-3 text-xs leading-relaxed">
        {highlighted ? (
          <code className="hljs" dangerouslySetInnerHTML={{ __html: highlighted }} />
        ) : (
          <code>{code}</code>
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
