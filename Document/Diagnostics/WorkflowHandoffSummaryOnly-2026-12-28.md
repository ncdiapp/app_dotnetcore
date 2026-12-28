# Hand off selection returned prose instead of opening a specialist

Session: `workflow-config:15812:2254:editor:workflow:2254`, updated 2026-12-28 20:10:47 UTC.

## Evidence

- The approved six-step plan includes the App Builder prerequisite, but Current remains scaffold. Only Workflow 2254 and root Composition 23 were saved.
- Three `workflow_plan_configuration` attempts to add the loop Composition failed with `CHILD_WORKFLOW_REFERENCE_MISSING`.
- The agent then called ordinary `ask_user` with option `hand_off_app_builder`. The callback returned that selected ID, and the following assistant response contained a “Handoff Details” summary. There was no `propose_specialist_handoff` call or `handoff_proposal` event/card, hence no actionable frontend handoff and no target session creation.

## Causes and changes

`WorkflowLoopChildContract` inferred a child Workflow from the approved plan's `attach_external` instruction. That operation also invokes commands on ordinary business transactions. An unrelated “existing” table plus “call” and “Workflow” elsewhere in the text reinforced the false match. Intent recognition now requires a child/external Workflow reference or an actual call/attach phrase whose target is a Workflow/Automation. The real child-Workflow reference gate remains enforced for those requests.

An `ask_user` option label has no handoff action. For a single-choice question with one explicit recognized Hand off target, the shared ask-user plugin now routes through `SpecialistHandoffPlugin.ProposeSpecialistHandoff` before displaying a question. The existing real card performs session creation/navigation when clicked. Normal shell, active-specialist, branch and approval gates remain in effect; a refusal is returned as a refusal. Multi-target choices, data-entry questions, negative choices, unknown targets and the platform's existing dedicated confirmation gate retain their original behavior.

Workflow instructions explicitly require the real handoff tool/card and prohibit a preceding plain confirmation or prose-only handoff.

## Operational limits

Validation: 123 focused regression tests passed in Release, including the observed handoff choice, preservation of genuine choices, specialist refusal propagation, peer-command scaffold acceptance and real child-Workflow detection. The backend Release build succeeded with zero warnings/errors; `git diff --check` passed.

This investigation reads the saved chat and changes source/tests only. It does not modify live Workflow definitions or execute the stored SQL. After the updated backend is running, continue the existing Workflow 2254 chat so its loop shell can be saved and its planned App Builder prerequisite can open through the real card. Workflow 2254 has not been completed by this investigation.
