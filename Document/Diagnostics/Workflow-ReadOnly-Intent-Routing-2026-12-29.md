# Workflow intent routing and analysis-only turns

## Incident

In WORKFLOW11, the Workflow chat treated an analysis-only question about
`PlmImportQuery_EntityTable`, imported `Plm_` tables and AppEntityInfo as a request
to construct a Workflow. The follow-up `only answer question, dno't create workflow.`
produced another construction approval card.

The legacy gate combined the current request with user AND assistant history and
matched words such as entity/import/workflow, including negated and past-tense
mentions. It then selected a construction planner whose system instructions
mandate a `Create Automation + placeholder tasks` first step. Historical plan
recovery and automatic continuation could also preempt a new read-only question.

## Change

- Interactive Workflow turns now call a separate LLM intent classifier BEFORE
  standalone transaction handoff, construction planning or historical plan recovery.
- The classifier distinguishes analyze, inspect, create, modify, continue,
  schedule/run, other action and unclear. Its prompt has no shell-first rules.
  The current request is preserved separately from role-labelled history;
  an interaction answer is not labelled as plan approval.
- Only create/continue may enter construction planning. Historical return/resume
  branches require continuation intent. A fresh create request needs fresh plan
  approval instead of inheriting an unrelated stored plan.
- Analyze/inspect/unclear skip construction approvals, plan reconciliation,
  outgoing specialist recovery, scaffold/fill gates and automatic build continuation.
  An invalid response or model failure becomes unclear; it does not fall back to
  keyword-based construction. Cancellation still propagates.
- Read-only turns expose reviewed local BuiltIn methods by their actual configured
  type/method identity, rather than trusting tool names. This includes schema,
  SELECT, saved transaction/command and Workflow inspection. Mutation, execution,
  plan-advance and construction handoff tools are absent. Unknown ExternalDll/MCP
  tools are not exposed in this mode; adding another read capability requires
  reviewing its implementation.
- SQL inspection additionally parses the statement and rejects executable batches,
  SELECT INTO and sequence increments before dispatch.
- A late current-turn instruction overrides historical build prompts. Existing
  configuration modifications do not inherit old construction phase/recovery gates.

The existing pattern matchers remain available for plan hints and the unchanged
non-Workflow/deterministic/background paths. They no longer decide whether an
interactive Workflow request authorizes construction. Each such turn adds one
classification model call.

## Validation

- Focused routing, permission and adjacent build/transaction regression suite:
  97 passed. Expanded AIAgent + WorkflowConfig suite: 460 passed, 4 failed out
  of 464. All 4 failures were reproduced with the pre-change `HEAD` version of
  SharedAgentEngine substituted through a temporary MSBuild compile override;
  tracked source files were not replaced. The failures are the invalid-key,
  missing-import-setting and menu-preview assertions in WorkflowChangeSetTests,
  and the unmodified-reply assertion in PromptAiLlmTests. Their implementation
  files are unchanged by this patch.
- Regression tests use both exact incident requests and a fake chat-completion
  service to verify model invocation, prompt boundaries, intent-driven routing
  flags and conservative failure behavior. They cover genuine creation with
  `do not run`, Chinese creation, modifications, inspection, continuation and a
  standalone transaction request. These are integration-boundary tests, not a
  claim that the real model's semantic accuracy has been measured.
- Tool tests verify retained reads, removal of writes/handoffs/plan advancement,
  rejection of a remote tool impersonating a local read, and SQL write rejection.
- A read-only query of WORKFLOW11's actual registrations confirmed the reviewed
  identities for execute_sql, schema tools, file_read, get_commands and Workflow
  hierarchy/list reads. No tenant records were modified.
- Real-model evaluation is not completed. The sandbox could not reach the model;
  the escalation was rejected by automatic approval review because the evaluation
  would send chat text to the tenant-configured external Google Gemini service
  without explicit permission for that test. No successful external evaluation
  is claimed. Obtain that permission before retrying.

This change does not restart/deploy the running backend or rewrite saved chats.
Rebuild/restart the backend to activate the new routing.
