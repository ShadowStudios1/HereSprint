import { memo, useState } from 'react';
import Markdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import rehypeHighlight from 'rehype-highlight';
import { Check, Copy } from '@phosphor-icons/react';

function textOf(node) {
  return node?.type === 'text' ? node.value : (node?.children || []).map(textOf).join('');
}

function CodeBlock({ node, children }) {
  const [status, setStatus] = useState('');
  const code = node?.children?.find(child => child.tagName === 'code');
  const language = code?.properties?.className?.find(name => name.startsWith('language-'))?.slice(9);
  return <div className="snippet">
    <div className="snippet-bar"><span>{language || 'Code'}</span>
      <button className="text-btn" type="button" onClick={async () => {
        try { await navigator.clipboard.writeText(textOf(code || node).replace(/\n$/, '')); setStatus('Copied'); }
        catch { setStatus('Select to copy'); }
      }}>{status === 'Copied' ? <Check size={15} /> : <Copy size={15} />}{status || 'Copy code'}</button>
    </div>
    <pre>{children}</pre>
  </div>;
}

export const MarkdownReply = memo(function MarkdownReply({ text }) {
  return <Markdown skipHtml remarkPlugins={[remarkGfm]} rehypePlugins={[rehypeHighlight]} components={{
    a: ({ children }) => <span className="inactive-link">{children}</span>,
    img: ({ alt }) => <span>[{alt || 'Image'}]</span>,
    table: ({ children }) => <div className="markdown-table" role="region" aria-label="Table" tabIndex={0}>
      <table>{children}</table>
    </div>,
    pre: CodeBlock,
  }}>{text}</Markdown>;
});
