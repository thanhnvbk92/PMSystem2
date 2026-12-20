import React from 'react';
import ReactMarkdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import { tidyPartialMarkdown } from './chatUtils';

// Câu trả lời của trợ lý: markdown + bảng (GFM). Không bật HTML thô.
const components = {
  a: ({ node: _node, ...props }) => <a {...props} target="_blank" rel="noreferrer" className="text-indigo-600 underline break-all" />,
  img: ({ node: _node, alt, ...props }) => <img {...props} alt={alt || ''} className="max-w-full rounded-md border border-slate-200 my-2" loading="lazy" />,
  table: ({ node: _node, ...props }) => (
    <div className="overflow-x-auto my-2">
      <table {...props} className="text-xs border-collapse min-w-full" />
    </div>
  ),
  th: ({ node: _node, ...props }) => <th {...props} className="border border-slate-300 bg-slate-100 px-2 py-1 text-left font-semibold" />,
  td: ({ node: _node, ...props }) => <td {...props} className="border border-slate-200 px-2 py-1 align-top" />,
  p: ({ node: _node, ...props }) => <p {...props} className="my-1.5 leading-relaxed" />,
  ul: ({ node: _node, ...props }) => <ul {...props} className="list-disc pl-5 my-1.5" />,
  ol: ({ node: _node, ...props }) => <ol {...props} className="list-decimal pl-5 my-1.5" />,
  h1: ({ node: _node, ...props }) => <h3 {...props} className="font-bold text-base mt-2 mb-1" />,
  h2: ({ node: _node, ...props }) => <h3 {...props} className="font-bold text-base mt-2 mb-1" />,
  h3: ({ node: _node, ...props }) => <h4 {...props} className="font-semibold mt-2 mb-1" />,
  code: ({ node: _node, ...props }) => <code {...props} className="bg-slate-100 rounded px-1 text-[0.85em]" />,
  pre: ({ node: _node, ...props }) => <pre {...props} className="bg-slate-100 rounded p-2 overflow-x-auto text-xs my-2" />,
};

export default function Markdown({ text }) {
  return (
    <div className="text-sm text-slate-800 break-words">
      <ReactMarkdown remarkPlugins={[remarkGfm]} components={components}>{tidyPartialMarkdown(text)}</ReactMarkdown>
    </div>
  );
}
