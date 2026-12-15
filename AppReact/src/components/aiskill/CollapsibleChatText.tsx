import React, { useMemo, useState } from 'react';
import { useTheme } from '../../redux/hooks/useTheme';

const COLLAPSE_CHAR_THRESHOLD = 280;
const COLLAPSE_LINE_THRESHOLD = 5;
const PREVIEW_CHARS = 140;

/** Long handoff transfer blobs and long original user prompts — collapse by default. */
export function shouldCollapseChatText(
    content: string,
    opts?: { sourceAgent?: string; askUserAnswer?: boolean; askUserSummary?: boolean },
): boolean {
    if (opts?.askUserAnswer || opts?.askUserSummary) return false;
    const text = (content || '').trim();
    if (!text) return false;
    if (/^Transferred from\b/i.test(text)) return true;
    if (/^Returned from\b/i.test(text)) return true;
    if ((opts?.sourceAgent || '').trim()) return true;
    if (/IMPORT_BRANCH_MODE\s*=/i.test(text)) return true;
    if (/Original user request/i.test(text) && text.length > 120) return true;
    const lines = text.split(/\n/).length;
    return text.length >= COLLAPSE_CHAR_THRESHOLD || lines >= COLLAPSE_LINE_THRESHOLD;
}

function collapseTitle(content: string): string {
    const text = (content || '').trim();
    if (!text) return 'Message';
    const firstLine = (text.split(/\n/).find(l => l.trim()) || text).trim();
    if (/^Transferred from\b/i.test(firstLine)) return firstLine.length > 80 ? firstLine.slice(0, 79) + '…' : firstLine;
    if (/^Returned from\b/i.test(firstLine)) return firstLine.length > 80 ? firstLine.slice(0, 79) + '…' : firstLine;
    if (/Original user request/i.test(text)) return 'Original user request / agent plan';
    if (firstLine.length > 80) return firstLine.slice(0, 79) + '…';
    return firstLine;
}

function collapsePreview(content: string): string {
    const text = (content || '').replace(/\s+/g, ' ').trim();
    if (text.length <= PREVIEW_CHARS) return text;
    return text.slice(0, PREVIEW_CHARS - 1) + '…';
}

interface Props {
    content: string;
    className?: string;
    /** Force collapsed default (caller already decided). */
    defaultCollapsed?: boolean;
}

/**
 * Chat bubble body: long handoff / user text starts collapsed (short height, full width);
 * click expands height only — width stays the bubble width.
 */
export const CollapsibleChatText: React.FC<Props> = ({
    content,
    className,
    defaultCollapsed = true,
}) => {
    const { theme, t } = useTheme();
    const [expanded, setExpanded] = useState(!defaultCollapsed);
    const title = useMemo(() => collapseTitle(content), [content]);
    const preview = useMemo(() => collapsePreview(content), [content]);

    if (expanded) {
        return (
            <div className={`w-full min-w-0 ${className || ''}`}>
                <div className="whitespace-pre-wrap break-words leading-relaxed max-h-64 overflow-y-auto">
                    {content}
                </div>
                <button
                    type="button"
                    className={`mt-1.5 text-xs ${theme.label} hover:underline`}
                    onClick={() => setExpanded(false)}
                >
                    <i className="fa-solid fa-chevron-up mr-1" aria-hidden />
                    Collapse
                </button>
            </div>
        );
    }

    // Collapsed = one horizontal strip (full bubble width); only height is reduced.
    return (
        <button
            type="button"
            className={`block w-full min-w-0 text-left ${className || ''}`}
            onClick={() => setExpanded(true)}
            title="Click to expand"
            aria-expanded={false}
        >
            <div className="flex items-center gap-2 w-full min-w-0">
                <i className={`fa-solid fa-chevron-right shrink-0 opacity-50 ${t('text_label')}`} aria-hidden />
                <div className="min-w-0 w-1 flex-auto overflow-hidden">
                    <div className={`font-medium truncate whitespace-nowrap ${t('text_default')}`}>{title}</div>
                    <div className={`text-xs truncate whitespace-nowrap opacity-80 ${theme.label}`}>
                        {preview}
                    </div>
                </div>
                <span className={`shrink-0 text-xs whitespace-nowrap ${theme.label}`}>Show more</span>
            </div>
        </button>
    );
};

export default CollapsibleChatText;
