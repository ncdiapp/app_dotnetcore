/**
 * Sticky agent-plan rail — always shows the canonical Current step so users
 * in leaf docks / scrolled chats still know where the trunk is.
 */
import React from 'react';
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
  steps: AgentPlanRailStep[];
};

export type AgentPlanRailProps = {
  plan: AgentPlanRailModel;
  compact?: boolean;
  /** Show Resume when Return auto-continue stalled. */
  showResume?: boolean;
  resumeBusy?: boolean;
  onResume?: () => void;
  className?: string;
};

const AgentPlanRail: React.FC<AgentPlanRailProps> = ({
  plan,
  compact,
  showResume,
  resumeBusy,
  onResume,
  className,
}) => {
  const { theme, t } = useTheme();
  const steps = plan.steps || [];
  if (steps.length === 0) return null;

  const cur = Math.max(0, Number(plan.currentStepIndex) || 0);
  const current = steps.find((s) => s.index === cur) || steps[Math.min(cur, steps.length - 1)];
  const doneCount = steps.filter((s) => s.index < cur).length;
  const total = steps.length;
  const isDone =
    cur >= total
    || (current && (/^finish$/i.test(current.kind || '') || /^done$/i.test(current.title || '')));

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
          </div>
          {current && (
            <div className={`text-xs mt-0.5 truncate ${t('text_default')}`} title={current.title}>
              {current.title}
              {current.ownerName ? (
                <span className={`ml-1 ${theme.label}`}>· {current.ownerName}</span>
              ) : null}
            </div>
          )}
          {(current?.workflowName || current?.workflowKey) && (
            <div
              className={`text-[10px] mt-0.5 truncate ${theme.label}`}
              title={current.workflowName || current.workflowKey}
            >
              WF: {current.workflowName || current.workflowKey}
            </div>
          )}
          {current?.taskName && (
            <div className={`text-[10px] mt-0.5 truncate ${theme.label}`} title={current.taskName}>
              Workflow task: {current.taskName}
            </div>
          )}
          {current?.repeatFor && (
            <div className={`text-[10px] mt-0.5 truncate ${theme.label}`} title={current.repeatFor}>
              Repeat: {current.repeatFor}
            </div>
          )}
          {!compact && current?.detail && (
            <div className={`text-[10px] mt-0.5 line-clamp-2 ${theme.label}`}>{current.detail}</div>
          )}
          {!compact && (current?.subSteps?.length ?? 0) > 0 && (
            <div className={`text-[10px] mt-0.5 truncate ${theme.label}`}>
              Sub-steps: {current!.subSteps!.map((s) => `${(cur + 1)}.${s.index} ${s.title}`).join(' · ')}
            </div>
          )}
          {!compact && (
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
    </div>
  );
};

export default AgentPlanRail;
