# WORKFLOW12 Call API configuration failure

Tenant: `TenantDB_WORKFLOW12`. Inspected/repaired on 2026-12-29 (America/Toronto).

## Evidence and root causes

The last two editor chats belong to Workflow 2247 and Workflow 2248. Both saved an API operation and task-level attributes, but neither created a type-4 Data Transfer or populated the Call API task's `DataTransferSettingId`. In 2247 the agent claimed completion before a later user question exposed `API_BINDING_MISSING`. In 2248 the pipeline verifier repeatedly returned `valid=false`, yet `agent_plan_advance` accepted prose evidence and moved the plan to Done. The final response reported a missing tool and left manual editor instructions.

The required `upsert_data_transfer` registration was active, subscribed to Workflow Agent 16, and not excluded. `AgentPlanBL.IsFillPhaseToolAllowed` removed it (and its readback tools) from the actual fill-turn inventory. This was a runtime phase-filter defect, not a missing database registration.

Three adjacent defects were confirmed while configuring through the application service:

- `ApplyCommandOptions` accepted API operation/path/output attributes, or silently ignored invented nested Data Transfer options, without establishing the binding that executor 59 reads.
- Whole-response JSON mapping was accepted by the save path but reported `mappingReady=false` because coverage still demanded mappings for 17 unrelated workflow fields. Coverage now respects the existing whole/node JSON mode while retaining request-parameter checks.
- `BindDataTransferSettingToCommand` unconditionally changed Call API (59) to Execute Data Transfer (43). The binding now preserves type 59. A saved readback exposed this during repair; the final task was restored to 59 and verified again.

## Source changes

- Permit `get_data_transfers`, `get_data_transfer_detail` and `upsert_data_transfer` during Workflow-owned fill. Scaffold and specialist-owned restrictions remain enforced for these tools.
- Reject the observed misplaced API mapping options with instructions for the real type-4 setting. Rest API Import (71) keeps its supported attribute-level path mappings.
- Correct whole-JSON coverage and preserve the Call API executor when binding. Data Transfer next-step text now follows the approved plan rather than always instructing the agent to create a peer Composition/Iteration.
- Before Workflow Agent moves its plan to Done (or confirms an already-Done plan), run the saved `workflow_validate` and refuse completion on errors. Earlier steps may still advance with future work incomplete. This check is scoped to Workflow Agent and does not validate the whole trunk when a leaf specialist finishes. It is structural validation; the recipe-specific verifier remains separately required for full data-flow checks.

No migration is required: the tenant already has the required tool registrations. The running backend was not restarted; deploy/restart it to activate the code changes for subsequent chats.

## Saved repair

Workflow 2247 is no longer present in `AppTransaction`; it was not recreated. The existing Workflow 2248, **Create Entity Table from PLM Metadata**, was repaired through `FormConfigCommandDataTransferService` and the normal command save path. A private pre-repair command/settings snapshot is retained under the local user's temporary directory; no token or complete chat transcript is included here.

| Item | Saved configuration |
| --- | --- |
| Input | `entityId`, field 56 (`entityId_56`), default `4` |
| API task | Command 10, ActionType **59**, DataTransferSettingId **1**, open-new-form false |
| API mapping | Type **4**, owned by Workflow **2248**, InternalCode `3` (existing API operation) |
| Request row | `Path Parameter - entityId`, source field **56**, MappingUnitId **3** |
| Response row | Empty Name, `IsBlankTargetField=true`, JSON path `$`, target field **41** (Description) |
| Save tasks | Commands **11**, **13**, ActionType 49 |
| LLM task | Command **12**, ActionType 88, actual saved skill `{{Skill.2110.1}}`, Description field **41**, result field **48** |
| SQL task | Command **14**, ActionType 42, `NotificationMessage=[GlobalTF_48_UserDefinedField1]` alone |

The existing API's combined BaseUrl/Url is `http://localhost/PlmAg/webapi/Metadata/Entity/{{PathParams.entityId}}`, method Get. Its saved `IntergrationAccessToken` was compared to the original request in memory and matches; the value is omitted from diagnostics. The input default also matches.

Misleading API-task `ParamId1`, `ExternalMethodRegisterId`, `AssignSqlResultToFiledId`, and attribute-level request maps were cleared. The real request/response maps live in the bound Data Transfer.

## Verification and limits

- Saved `workflow_verify_api_llm_sql_pipeline`: **valid=true**, errors `[]`, executionTested=false. Includes the actual skill loader and prompt parser without calling an LLM.
- Saved `workflow_validate`: **valid=true**, 0 errors, 0 warnings.
- Separate read-only process: saved pipeline still valid, header/default match, mapping coverage Ready=true with one request and one response row. Direct database readback confirms type 59, setting 1/type 4/owner 2248, and the two mapping rows.
- Focused regression suite: **43 passed**, 0 failed. Covers actual kernel tool filtering, fake API mappings, preserving type 59, whole-JSON request validation, completion refusal for a missing API binding, successful completion after correction, and specialist scoping.
- Expanded WorkflowConfig/routing/plan suite: **364 passed, 4 failed**, 368 total. The four failures match those already documented in `WorkflowApiLlmSqlBindings-2026-12-28.md`: invalid task key, type-71 shell binding, menu wording, and raw LLM reply fence preservation. Their implementation files are unchanged by this patch; the pre-change full suite was not rerun in this session.
- Final backend Release build: **passed**, 0 warnings/errors. `git diff --check`: passed.

The repair did not run the Workflow, request PLM, call an LLM, execute generated SQL, or create any entity table. These checks verify the saved configuration only. No online model-behavior evaluation or backend restart was performed.
