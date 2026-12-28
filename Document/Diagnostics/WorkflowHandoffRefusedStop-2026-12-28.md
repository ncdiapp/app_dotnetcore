# Refused planned handoff incorrectly stopped the agent

Session: `workflow-config:15812:2255:editor:workflow:2255`, updated 2026-12-28 20:20:44 UTC.

## Observed state

Workflow 2255 has root Composition 24 and loop Composition 25. Its approved `workflow_led_construction` plan is on step 1, owned by `app-builder`, to create the requested Master-Detail transaction. The latest turn read the Workflow, searched the platform, listed transactions and called `propose_specialist_handoff` with `targetSkillKey=app-builder` and `requiredToolName=create_hierarchy_from_tables`.

The tool refused the missing-capability claim because that tool was exposed in the turn. The assistant then ended with empty text. The server log explicitly records `ok=False`, followed immediately by `terminate=true after=propose_specialist_handoff`. No real handoff card was shown.

## Fixes

- Tool-loop termination now checks successful structured handoff/return evidence. A handoff tool name alone is insufficient. `ok=false` or `IsSuccess=false` keeps the loop running so the agent can correct its call or report a concrete blocker. Real displayed cards still request termination through the existing HITL bridge.
- A handoff to the current specialist owner in an approved Workflow plan uses normal planned-branch rules. An unnecessary `requiredToolName` argument no longer converts it into a missing-capability exception. No normal handoff/order/approval gates are relaxed. Other missing-capability requests retain inventory and target-capability validation.
- The approved-plan phase gate now recognizes all Workflow trunk templates, including `workflow_led_construction`, rather than only the two legacy import templates.
- MCP functions receive the same scaffold/fill filtering as registered tools before exposure to the model. The capability inventory is rebuilt from the final exposed kernel functions.
- The scaffold continuation notification also recognizes the actual `EvaluateCurrent` result with a `nextSkillKey`, so a saved shell can resume with the inventory required for its planned branch.
- Recovery instructions distinguish normal planned branches from missing tools and tell the agent to omit `requiredToolName` for a planned branch.

## Operational scope

Validation: 137 focused regression tests passed in Release. Coverage includes failed/successful handoff turn boundaries, unrelated proposal results, current/future specialist ownership, MCP phase filtering, retained missing-capability checks, and the actual scaffold `EvaluateCurrent` continuation. The backend Release build succeeded with zero warnings/errors; `git diff --check` passed.

The saved chat and logs were read for diagnosis. Source and regression tests were updated. No live Workflow, transaction or business data was changed, and no stored insert SQL was executed. The existing Workflow 2255 chat can resume after the updated backend starts; it does not need another Workflow shell.
