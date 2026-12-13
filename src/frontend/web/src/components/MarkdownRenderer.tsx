import React from 'react';
import ReactMarkdown, { defaultUrlTransform, type Components } from 'react-markdown';
import remarkGfm from 'remark-gfm';

interface MarkdownRendererProps {
  content: string;
  resolveDownload?: (name: string) => (() => void) | undefined;
}

// A model's sandbox URI is never a network location or a workspace path.
const sandboxFileName = (url: string) => {
  const match = /^sandbox:\/mnt\/(?:files|data)\/([^/]+)$/.exec(url);
  if (!match) return;
  try {
    const name = decodeURIComponent(match[1]);
    if (name === '.' || name === '..' || /[\\/?:#%]|[\u0000-\u001f\u007f]/.test(name)) return;
    return name;
  } catch {
    return;
  }
};

const DownloadContext = React.createContext<MarkdownRendererProps['resolveDownload']>(undefined);

const components: Components = {
  a: function MarkdownLink({ node: _node, href, children, ...props }) {
    const resolveDownload = React.useContext(DownloadContext);
    if (!href || !/^sandbox:/i.test(href)) return <a {...props} href={href}>{children}</a>;
    const name = sandboxFileName(href);
    const download = name && resolveDownload?.(name);
    if (!download) return <>{children}</>;
    return (
      <button type="button" className="text-primary underline" title={'Download ' + name} onClick={download}>
        {children}
      </button>
    );
  },
};

export const MarkdownRenderer: React.FC<MarkdownRendererProps> = ({ content, resolveDownload }) => {
  return (
    <div className="chat-markdown wrap-break-word leading-relaxed">
      <DownloadContext.Provider value={resolveDownload}>
        <ReactMarkdown
          remarkPlugins={[remarkGfm]}
          urlTransform={(url, key, node) =>
            node.tagName === 'a' && key === 'href' && /^sandbox:/i.test(url)
              ? url
              : defaultUrlTransform(url)
          }
          components={components}
        >
          {content}
        </ReactMarkdown>
      </DownloadContext.Provider>
    </div>
  );
};
