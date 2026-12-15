import React from 'react';
import { useTheme } from '../../redux/hooks/useTheme';

const FOLLOWUPS_FENCE = /```followups\s*\n([\s\S]*?)```/i;
const FOLLOWUPS_FENCE_OPEN = /```followups\b/i;

/** Split assistant content into display markdown + optional followup chip labels. */
export function splitFollowups(content: string, isStreaming?: boolean): {
    body: string;
    followups: string[];
} {
    const raw = content ?? '';
    if (isStreaming && FOLLOWUPS_FENCE_OPEN.test(raw) && !FOLLOWUPS_FENCE.test(raw)) {
        // Incomplete fence while streaming — hide the partial block from the body.
        const idx = raw.search(FOLLOWUPS_FENCE_OPEN);
        return { body: idx >= 0 ? raw.slice(0, idx).trimEnd() : raw, followups: [] };
    }
    const m = raw.match(FOLLOWUPS_FENCE);
    if (!m) return { body: raw, followups: [] };
    let followups: string[] = [];
    try {
        const parsed = JSON.parse(m[1].trim()) as unknown;
        if (Array.isArray(parsed)) {
            followups = parsed
                .map(x => {
                    if (typeof x === 'string') return x.trim();
                    if (x && typeof x === 'object' && typeof (x as { text?: string }).text === 'string') {
                        return String((x as { text: string }).text).trim();
                    }
                    return '';
                })
                .filter(Boolean)
                .slice(0, 5);
        }
    } catch {
        followups = [];
    }
    const body = raw.replace(FOLLOWUPS_FENCE, '').trimEnd();
    return { body, followups };
}

const escapeHtml = (s: string) =>
    s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');

export type AgentFileLink = { name: string; path: string };

const escapeRegExp = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/** Inline: **bold**, *italic*, `code`, and download links for exported file names. */
const formatInline = (
    text: string,
    files?: AgentFileLink[],
    opts?: { emphasis?: 'default' | 'light' | 'subtle' },
): string => {
    let s = escapeHtml(text);
    const tokens: string[] = [];
    const sorted = [...(files ?? [])].filter(f => f.name).sort((a, b) => b.name.length - a.name.length);
    for (const f of sorted) {
        const re = new RegExp(escapeRegExp(escapeHtml(f.name)), 'g');
        s = s.replace(re, () => {
            const id = tokens.length;
            tokens.push(
                `<a href="#" data-agent-file="${escapeHtml(f.path)}" class="underline cursor-pointer">${escapeHtml(f.name)}</a>`,
            );
            return `\u0000${id}\u0000`;
        });
    }
    s = s.replace(/`([^`]+)`/g, '<code class="agent-md-code">$1</code>');
    // default (chat): medium. light: medium. subtle (Help body): same color as body, slight weight — won't fight headings.
    const strongCls =
        opts?.emphasis === 'subtle'
            ? 'agent-md-em'
            : opts?.emphasis === 'light'
              ? 'font-medium'
              : 'font-medium opacity-95';
    s = s.replace(/\*\*([^*]+)\*\*/g, `<strong class="${strongCls}">$1</strong>`);
    s = s.replace(/(^|[^*])\*([^*]+)\*(?!\*)/g, '$1<em>$2</em>');
    if (tokens.length) {
        s = s.replace(/\u0000(\d+)\u0000/g, (_, n) => tokens[Number(n)] ?? '');
    }
    return s;
};

type Block =
    | { type: 'p'; text: string }
    | { type: 'h'; level: number; text: string }
    | { type: 'hr' }
    | { type: 'ul'; items: string[] }
    | { type: 'ol'; items: string[]; start?: number }
    | { type: 'table'; headers: string[]; rows: string[][] }
    | { type: 'pre'; text: string };

const isHrLine = (line: string) => /^(-{3,}|\*{3,}|_{3,})\s*$/.test(line.trim());

const parseBlocks = (md: string): Block[] => {
    const lines = (md || '').replace(/\r\n/g, '\n').split('\n');
    const blocks: Block[] = [];
    let i = 0;
    while (i < lines.length) {
        const line = lines[i];
        if (!line.trim()) { i++; continue; }

        // fenced code (non-followups already stripped)
        if (line.trim().startsWith('```')) {
            const lang = line.trim().slice(3).trim();
            i++;
            const buf: string[] = [];
            while (i < lines.length && !lines[i].trim().startsWith('```')) {
                buf.push(lines[i]);
                i++;
            }
            if (i < lines.length) i++; // closing fence
            if (lang.toLowerCase() !== 'followups') {
                blocks.push({ type: 'pre', text: buf.join('\n') });
            }
            continue;
        }

        // table
        if (line.includes('|') && i + 1 < lines.length && /^\s*\|?[\s-:|]+\|?\s*$/.test(lines[i + 1])) {
            const splitRow = (r: string) =>
                r.replace(/^\s*\|/, '').replace(/\|\s*$/, '').split('|').map(c => c.trim());
            const headers = splitRow(line);
            i += 2; // skip header + separator
            const rows: string[][] = [];
            while (i < lines.length && lines[i].includes('|') && lines[i].trim()) {
                rows.push(splitRow(lines[i]));
                i++;
            }
            blocks.push({ type: 'table', headers, rows });
            continue;
        }

        // heading (# … ######)
        const hm = line.match(/^(#{1,6})\s+(.+)$/);
        if (hm) {
            blocks.push({ type: 'h', level: hm[1].length, text: hm[2].trim() });
            i++;
            continue;
        }

        // thematic break (--- / *** / ___)
        if (isHrLine(line)) {
            blocks.push({ type: 'hr' });
            i++;
            continue;
        }

        // unordered list
        if (/^\s*[-*]\s+/.test(line)) {
            const items: string[] = [];
            while (i < lines.length && /^\s*[-*]\s+/.test(lines[i])) {
                items.push(lines[i].replace(/^\s*[-*]\s+/, ''));
                i++;
            }
            blocks.push({ type: 'ul', items });
            continue;
        }

        // ordered list — keep source start so a break (detail line) does not reset every block to "1."
        if (/^\s*\d+\.\s+/.test(line)) {
            const startMatch = line.match(/^\s*(\d+)\.\s+/);
            const start = Math.max(1, Number(startMatch?.[1] || 1));
            const items: string[] = [];
            while (i < lines.length && /^\s*\d+\.\s+/.test(lines[i])) {
                items.push(lines[i].replace(/^\s*\d+\.\s+/, ''));
                i++;
            }
            blocks.push({ type: 'ol', items, start });
            continue;
        }

        // paragraph (merge consecutive non-empty non-special lines)
        const para: string[] = [line];
        i++;
        while (
            i < lines.length
            && lines[i].trim()
            && !lines[i].trim().startsWith('```')
            && !/^(#{1,6})\s+/.test(lines[i])
            && !isHrLine(lines[i])
            && !/^\s*[-*]\s+/.test(lines[i])
            && !/^\s*\d+\.\s+/.test(lines[i])
            && !(lines[i].includes('|') && i + 1 < lines.length && /^\s*\|?[\s-:|]+\|?\s*$/.test(lines[i + 1]))
        ) {
            para.push(lines[i]);
            i++;
        }
        blocks.push({ type: 'p', text: para.join('\n') });
    }
    return blocks;
};

export const FollowupChips: React.FC<{
    items: string[];
    disabled?: boolean;
    onSelect: (text: string) => void;
}> = ({ items, disabled, onSelect }) => {
    const { theme, t } = useTheme();
    if (!items.length) return null;
    const borderCls = t('border_mainContentSection');
    return (
        <div className="mt-1.5 flex flex-wrap gap-1.5 opacity-80">
            {items.slice(0, 3).map((q, i) => (
                <button
                    key={`${i}-${q.slice(0, 24)}`}
                    type="button"
                    disabled={disabled}
                    className={`text-left text-[11px] px-2.5 py-1 rounded-[4px] border transition-opacity ${borderCls} ${theme.label} bg-transparent ${disabled ? 'opacity-50 cursor-not-allowed' : 'hover:opacity-100'}`}
                    onClick={() => onSelect(q)}
                    title={q}
                >
                    {q}
                </button>
            ))}
        </div>
    );
};

/** Lightweight markdown for assistant chat bubbles (no extra npm deps). */
export const AgentMarkdown: React.FC<{
    content: string;
    className?: string;
    /** `document` = Help manuals: clearer chapter title, quieter body, tighter lists — no extra chrome. */
    variant?: 'default' | 'document';
    fileLinks?: AgentFileLink[];
    onFileDownload?: (relativePath: string) => void;
}> = ({ content, className, variant = 'default', fileLinks, onFileDownload }) => {
    const { theme, t } = useTheme();
    const borderCls = t('border_mainContentSection');
    const blocks = parseBlocks(content);
    const isDoc = variant === 'document';
    // Help body: subtle emphasis (won't fight headings). Tables use light for Control column.
    const bodyInline = (text: string) =>
        formatInline(text, fileLinks, isDoc ? { emphasis: 'subtle' } : undefined);
    const tableInline = (text: string) =>
        formatInline(text, fileLinks, isDoc ? { emphasis: 'light' } : undefined);

    return (
        <div
            className={`agent-md ${isDoc ? 'agent-md--document' : ''} ${className || 'text-sm leading-6'}`}
            onClick={e => {
                const a = (e.target as HTMLElement).closest('a[data-agent-file]');
                if (!a) return;
                e.preventDefault();
                const path = a.getAttribute('data-agent-file');
                if (path) onFileDownload?.(path);
            }}
        >
            {blocks.map((b, idx) => {
                if (b.type === 'p') {
                    return (
                        <p
                            key={idx}
                            className={`${isDoc ? 'mb-2' : 'mb-2'} last:mb-0 whitespace-pre-wrap ${theme.label}`}
                            dangerouslySetInnerHTML={{ __html: bodyInline(b.text) }}
                        />
                    );
                }
                if (b.type === 'h') {
                    // document: chapter > section label > body
                    const headingCls =
                        b.level <= 1
                            ? `mb-3 mt-1 text-xl font-semibold ${theme.title}`
                            : b.level === 2
                              ? isDoc
                                ? `mb-2.5 mt-7 first:mt-0 text-lg font-semibold tracking-tight ${theme.title}`
                                : `mb-2.5 mt-4 first:mt-0 text-lg font-semibold ${theme.title}`
                              : b.level === 3
                                ? isDoc
                                  ? `mb-2.5 mt-5 first:mt-0 text-lg font-semibold tracking-tight ${theme.title}`
                                  : `mb-2 mt-3 text-base font-semibold ${theme.title}`
                                : isDoc
                                  ? `mb-1.5 mt-4 first:mt-0 text-[13px] font-semibold tracking-wide ${theme.title}`
                                  : `mb-1.5 mt-2.5 text-sm font-semibold ${theme.title}`;
                    const Tag = (b.level <= 1 ? 'h1' : b.level === 2 ? 'h2' : b.level === 3 ? 'h3' : 'h4') as
                        | 'h1'
                        | 'h2'
                        | 'h3'
                        | 'h4';
                    return (
                        <Tag
                            key={idx}
                            className={headingCls}
                            dangerouslySetInnerHTML={{ __html: bodyInline(b.text) }}
                        />
                    );
                }
                if (b.type === 'hr') {
                    return (
                        <hr
                            key={idx}
                            className={`${isDoc ? 'my-6' : 'my-4'} border-0 border-t opacity-20`}
                        />
                    );
                }
                if (b.type === 'ul') {
                    return (
                        <ul
                            key={idx}
                            className={`${isDoc ? 'mb-2 space-y-1' : 'mb-2 space-y-1'} pl-4 list-disc ${theme.label}`}
                        >
                            {b.items.map((it, j) => (
                                <li key={j} dangerouslySetInnerHTML={{ __html: bodyInline(it) }} />
                            ))}
                        </ul>
                    );
                }
                if (b.type === 'ol') {
                    return (
                        <ol
                            key={idx}
                            start={b.start && b.start > 1 ? b.start : undefined}
                            className={`${isDoc ? 'mb-2 space-y-1' : 'mb-2 space-y-1'} pl-4 list-decimal ${theme.label}`}
                        >
                            {b.items.map((it, j) => (
                                <li key={j} dangerouslySetInnerHTML={{ __html: bodyInline(it) }} />
                            ))}
                        </ol>
                    );
                }
                if (b.type === 'pre') {
                    return (
                        <pre
                            key={idx}
                            className={`mb-2 p-2 text-xs overflow-x-auto rounded-[4px] border whitespace-pre-wrap ${borderCls} ${theme.mainContentSection} ${theme.label}`}
                        >
                            {b.text}
                        </pre>
                    );
                }
                // table — Control column keeps light emphasis; description column stays quiet
                return (
                    <div key={idx} className={`mb-4 overflow-x-auto rounded-[4px] border ${borderCls}`}>
                        <table className={`w-full border-collapse ${isDoc ? 'text-[13px]' : 'text-xs'}`}>
                            <thead className={theme.mainContentSection}>
                                <tr>
                                    {b.headers.map((h, hi) => (
                                        <th
                                            key={hi}
                                            className={`px-3 py-2 text-left font-medium border-b ${borderCls} ${theme.title} whitespace-nowrap`}
                                            dangerouslySetInnerHTML={{ __html: tableInline(h) }}
                                        />
                                    ))}
                                </tr>
                            </thead>
                            <tbody>
                                {b.rows.map((row, ri) => (
                                    <tr key={ri} className={`border-b last:border-b-0 ${borderCls}`}>
                                        {row.map((cell, ci) => (
                                            <td
                                                key={ci}
                                                className={`px-3 py-2 ${
                                                    isDoc && ci === 0
                                                        ? `font-medium ${theme.title}`
                                                        : theme.label
                                                } ${/^-?\$?[\d,.]+%?$/.test(cell.trim()) ? 'text-right' : 'text-left'}`}
                                                dangerouslySetInnerHTML={{
                                                    __html: ci === 0 ? tableInline(cell) : bodyInline(cell),
                                                }}
                                            />
                                        ))}
                                    </tr>
                                ))}
                            </tbody>
                        </table>
                    </div>
                );
            })}
            <style>{`
                .agent-md .agent-md-code {
                    font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
                    font-size: 0.85em;
                    padding: 0.1em 0.35em;
                    border-radius: 3px;
                    opacity: 0.95;
                }
                .agent-md--document .agent-md-em {
                    font-weight: inherit;
                    color: inherit;
                }
            `}</style>
        </div>
    );
};
