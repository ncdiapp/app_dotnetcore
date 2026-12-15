/**
 * Sticky agent-plan rail — always shows Current step/sub-step; expandable full plan (read-only).
 */
import React, { useEffect, useState } from 'react';
import { useTheme } from '../../redux/hooks/useTheme';

export type AgentPlanRailStep = {
  index: number;
  title: string;
  detail?: string;
  ownerSkillKey?: string;
  ownerName?: string;
  doneWhen?: string;
  kind?: string;
  taskKey?: string;
  taskName?: string;
  workflowKey?: string;
  workflowName?: string;
  repeatFor?: string;
  subSteps?: Array<{ index: number; title: string; detail?: string; doneWhen?: string }>;
};

export type AgentPlanRailModel = {
  title: string;
  summary?: string;
  currentStepIndex: number;
  /** 1-based sub-step on Current; 0 = whole step. */
  currentSubStepIndex?: number;
  steps: AgentPlanRailStep[];
};

export type AgentPlanRailProps = {
  plan: AgentPlanRailModel;
  compact?: boolean;
  /** Start expanded (e.g. Plan tab in leaf dock). */
  defaultExpanded?: boolean;
  /** Force expanded and hide collapse (Plan panel). */
  forceExpanded?: boolean;
  /**
   * When set (leaf/dock Chat tab), "Plan" opens the full Plan panel instead of
   * expanding a second tree above the transcript.
   */
  onRequestFullPlan?: () => void;
  /** Show Resume when Return auto-continue stalled. */
  showResume?: boolean;
  resumeBusy?: boolean;
  onResume?: () => void;
  className?: string;
};

export function formatAgentPlanPointer(plan: AgentPlanRailModel): string {
  const steps = plan.steps || [];
  const total = steps.length;
  if (total === 0) return '';
  const cur = Math.max(0, Number(plan.currentStepIndex) || 0);
  if (cur >= total) return `Plan Done (${total}/${total})`;
  const step = steps.find((s) => s.index === cur) || steps[Math.min(cur, total - 1)];
  const title = (step?.title || `Step ${cur + 1}`).trim();
  let s = `Plan ${Math.min(cur + 1, total)}/${total} · ${title}`;
  const subIdx = Number(plan.currentSubStepIndex) || 0;
  if (subIdx > 0 && step?.subSteps?.length) {
    const sub = step.subSteps.find((x) => x.index === subIdx) || step.subSteps[0];
    if (sub) {
      s += ` · ${cur + 1}.${sub.index} ${(sub.title || '').trim()}`;
    }
  }
  return s;
}

const AgentPlanRail: React.FC<AgentPlanRailProps> = ({
  plan,
  compact,
  defaultExpanded,
  forceExpanded,
  onRequestFullPlan,
  showResume,
  resumeBusy,
  onResume,
  className,
}) => {
  const { theme, t } = useTheme();
  const steps = plan.steps || [];
  const [expanded, setExpanded] = useState(!!(forceExpanded || defaultExpanded));
  /** Read-only peek — does not change plan Current. */
  const [peekIndex, setPeekIndex] = useState<number | null>(null);
  const preferPlanTab = !!onRequestFullPlan && !forceExpanded;

  useEffect(() => {
    if (forceExpanded) setExpanded(true);
  }, [forceExpanded]);

  useEffect(() => {
    setPeekIndex(null);
  }, [plan.currentStepIndex, plan.currentSubStepIndex, plan.title]);

  if (steps.length === 0) return null;

  const cur = Math.max(0, Number(plan.currentStepIndex) || 0);
  const current = steps.find((s) => s.index === cur) || steps[Math.min(cur, steps.length - 1)];
  const doneCount = steps.filter((s) => s.index < cur).length;
  const total = steps.length;
  const isDone =
    cur >= total
    || (current && (/^finish$/i.test(current.kind || '') || /^done$/i.test(current.title || '')));
  const pointer = formatAgentPlanPointer(plan);
  // Full step tree only on Plan tab (forceExpanded) or rare non-dock expand — not a wall above Chat.
  const showBody = forceExpanded || (!preferPlanTab && expanded);
  const peek = peekIndex != null ? steps.find((s) => s.index === peekIndex) : null;
  const regionBorder = t('border_mainContentSection');

  return (
    <div
      className={`w-full shrink-0 border-b px-2 py-1.5 ${theme.mainContentSection} ${className || ''}`}
      data-testid="agent-plan-rail"
    >
      <div className="flex items-start gap-2 min-w-0">
        <div
          className={`w-6 h-6 rounded-[4px] flex items-center justify-center shrink-0 text-xs ${theme.button_default}`}
          title="Agent plan"
        >
          <i className="fa-solid fa-diagram-project" aria-hidden />
        </div>
        <div className="min-w-0 w-1 flex-auto">
          <div className="flex items-center gap-1.5 min-w-0 flex-wrap">
            <span className={`text-xs font-medium truncate ${t('text_default')}`}>
              {plan.title || 'Agent plan'}
            </span>
            <span className={`text-[10px] ${theme.label}`}>
              {isDone ? 'Done' : `Step ${Math.min(cur + 1, total)}/${total}`}
            </span>
            {!isDone && (
              <span className={`text-[10px] px-1.5 py-0.5 rounded-[4px] ${theme.button_default}`}>
                Current
              </span>
            )}
            {!forceExpanded && (
              <button
                type="button"
                className={`text-[10px] px-1.5 py-0.5 rounded-[4px] ${theme.button_default}`}
                title={preferPlanTab
                  ? 'Open full plan (read-only)'
                  : (expanded ? 'Collapse plan' : 'Expand full plan (read-only)')}
                onClick={() => {
                  if (preferPlanTab) {
                    onRequestFullPlan?.();
                    return;
                  }
                  setExpanded((v) => !v);
                }}
              >
                <i
                  className={`fa-solid ${preferPlanTab ? 'fa-table-list' : (expanded ? 'fa-chevron-up' : 'fa-chevron-down')} mr-0.5`}
                  aria-hidden
                />
                {preferPlanTab ? 'Plan' : (expanded ? 'Hide' : 'Plan')}
              </button>
            )}
          </div>
          <div className={`text-xs mt-0.5 truncate ${t('text_default')}`} title={pointer}>
            {pointer}
          </div>
          {current?.taskName && (
            <div className={`text-[10px] mt-0.5 truncate ${theme.label}`} title={current.taskName}>
              Workflow task: {current.taskName}
            </div>
          )}
          {!compact && !showBody && (current?.subSteps?.length ?? 0) > 0 && (
            <div className={`text-[10px] mt-0.5 truncate ${theme.label}`}>
              Sub-steps:{' '}
              {current!.subSteps!.map((s) => {
                const on = (plan.currentSubStepIndex || 0) === s.index;
                return (
                  <span key={s.index} className={on ? t('text_default') : undefined}>
                    {on ? ' ▶ ' : ' '}
                    {cur + 1}.{s.index}
                  </span>
                );
              })}
            </div>
          )}
          {!showBody && (
            <div className="mt-1 flex items-center gap-0.5 min-w-0 overflow-hidden">
              {steps.map((s) => {
                const done = s.index < cur;
                const on = s.index === cur;
                return (
                  <div
                    key={`${s.index}-${s.title}`}
                    title={`Step ${s.index + 1}: ${s.title}`}
                    className={`h-1 w-1 flex-auto max-w-[28px] rounded-full ${
                      done || on ? theme.button_default : 'opacity-30 border'
                    }`}
                  />
                );
              })}
              <span className={`text-[10px] ml-1 shrink-0 ${theme.label}`}>
                {doneCount}/{total}
              </span>
            </div>
          )}
        </div>
        {showResume && onResume && (
          <button
            type="button"
            className={`px-2 py-1 rounded-[4px] text-xs shrink-0 ${theme.button_default}`}
            disabled={!!resumeBusy}
            title="Resume the Workflow trunk after Return"
            onClick={onResume}
          >
            {resumeBusy ? (
              <i className="fa-solid fa-spinner fa-spin mr-1" aria-hidden />
            ) : (
              <i className="fa-solid fa-play mr-1" aria-hidden />
            )}
            Resume
          </button>
        )}
      </div>

      {showBody && (
        <div className={`mt-2 flex flex-col gap-1 max-h-[40vh] overflow-y-auto pr-0.5`}>
          {steps.map((step) => {
            const done = step.index < cur;
            const on = step.index === cur;
            const peeked = peekIndex === step.index;
            return (
              <button
                key={`${step.index}-${step.title}`}
                type="button"
                className={`text-left rounded-[4px] border px-2 py-1.5 ${regionBorder} ${
                  on ? theme.button_default : peeked ? theme.mainContentSection : 'opacity-90'
                }`}
                title="Read-only — view step details (does not change Current)"
                onClick={() => setPeekIndex((p) => (p === step.index ? null : step.index))}
              >
                <div className="flex items-center gap-1.5 min-w-0">
                  <span className={`text-[10px] shrink-0 ${theme.label}`}>Step {step.index + 1}</span>
                  <span className={`text-xs truncate ${t('text_default')}`}>{step.title}</span>
                  {done && <span className={`text-[10px] ${theme.label}`}>Done</span>}
                  {on && <span className={`text-[10px] ${theme.label}`}>Current</span>}
                </div>
                {step.taskName && (
                  <div className={`text-[10px] mt-0.5 truncate ${theme.label}`}>Task: {step.taskName}</div>
                )}
                {on && (step.subSteps?.length ?? 0) > 0 && (
                  <div className={`mt-1 ml-1 pl-2 border-l flex flex-col gap-0.5 ${regionBorder}`}>
                    {step.subSteps!.map((sub) => {
                      const onSub = (plan.currentSubStepIndex || 0) === sub.index;
                      return (
                        <div
                          key={sub.index}
                          className={`text-[10px] ${onSub ? t('text_default') : theme.label}`}
                        >
                          {onSub ? '▶ ' : ''}
                          {step.index + 1}.{sub.index} {sub.title}
                        </div>
                      );
                    })}
                  </div>
                )}
              </button>
            );
          })}
          {peek && peek.index !== cur && (
            <div className={`mt-1 rounded-[4px] border px-2 py-1.5 ${regionBorder} ${theme.mainContentSection}`}>
              <div className={`text-[10px] ${theme.label}`}>Peek (read-only) — Step {peek.index + 1}</div>
              <div className={`text-xs ${t('text_default')}`}>{peek.title}</div>
              {peek.detail && <div className={`text-[10px] mt-0.5 ${theme.label}`}>{peek.detail}</div>}
              {peek.doneWhen && (
                <div className={`text-[10px] mt-0.5 ${theme.label}`}>Done when: {peek.doneWhen}</div>
              )}
            </div>
          )}
        </div>
      )}
    </div>
  );
};

export default AgentPlanRail;
