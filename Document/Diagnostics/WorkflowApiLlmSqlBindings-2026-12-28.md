# Workflow API -> LLM -> SQL configuration

Tenant inspected: `TenantDB_WORKFLOW11`. Existing Workflow: `2249`. Inspection and source changes: 2026-12-28.

## Actual token contract

`PromptAiLlmSection.tsx` inserts `{{Skill.DataSourceId.SkillId}}` into `ActionAttribute.LlmPrompt.PromptTemplate`. Its separate Add skill button saves ordered `{DataSourceId,SkillId,Name}` references to `LlmPrompt.Skills`; both modes are supported. An inline token does not require a duplicate entry in Skills.

`PromptLlmSkillSnapshot` resolves the saved active Skill Management record on a tenant-accessible data source. `PromptLlmExecutionBL` captures referenced content at workflow start, uses one snapshot during the run, and logs content hashes. A skill name in prompt prose does not load that record. No change to this runtime contract was needed.

The inspected tenant's active record is `SQL Server Entity Table Generator`, SkillId `1`, DataSourceId `2109`: **`{{Skill.2109.1}}`**. This token is tenant-specific; the agent should discover it rather than invent or globally hard-code IDs.

Prompt input values use `{{Field.ID}}` or `[TF_ID_DbName]`. On Workflow 2249, Description is field `58`, and the separate SQL destination UserDefinedField1 is field `65`. Both physical columns are `nvarchar(max)`. Execute SQL reads `NotificationMessage`; setting it to `[GlobalTF_65_UserDefinedField1]` alone makes the existing executor unwrap and execute that field's SQL batch. Field IDs must be resolved again for a new Workflow.

## Causes and changes

- Approved shell creation filtered out API/mapping configuration tools, while type 59 creation required an existing Data Transfer setting. This forced an impossible prerequisite order. Approved scaffold now permits unconfigured real types 59/88/42; missing configuration remains an error in validation. Malformed provided configuration and invented setting IDs are still rejected. Ordinary creation/binding rules remain strict.
- The agent had no dedicated saved-skill discovery tool. `workflow_find_prompt_skills` now searches authorized sources, matches display names and slugs, and returns exact tokens for active nonempty saved skills.
- `workflow_verify_api_llm_sql_pipeline` reads saved tasks/mapping/fields and checks real operation types, whole-body `$` response mapping, input path mapping, input and required Skill tokens, output field, generated SQL field binding, Save steps, reachability and sequential stop-on-error edges. It also runs the actual prompt parser/skill loader using sample field values, without calling an LLM. These checks establish saved configuration, not successful HTTP/LLM/SQL execution.
- The restricted scaffold turn cannot gain its fill tools mid-invocation. A scoped scaffold-ready event now queues a new hidden continuation turn for this typed pipeline when the next step is Workflow-owned. Finished plans and specialist/import-only branches do not trigger this continuation.
- Unbound API and empty-SQL tasks previously could silently do nothing. They now report configuration errors at runtime.
- Added platform instructions and V127 registrations/subscriptions for existing and fresh tenants. The task hierarchy includes the saved LLM prompt settings. The sectioned guide includes the two implemented tools; verbose traps were shortened to stay below the tested tool-result cap. Contract revision is `wf-contract-13`.

## Validation

- Backend web Release build: passed, 0 warnings/errors.
- Frontend TypeScript check: passed.
- Existing PromptAiLlmSection UI tests: 11 passed, including actual Skill-token insertion and selected-skill behavior.
- Focused pipeline/catalog/tenant-migration coverage: 29 cases, all passing within the expanded run. Migration test used a disposable empty database, the complete normal migration chain, and repeated upgrade application.
- Expanded WorkflowConfig/PromptLlm/AgentPlan/migration run: **234 passed, 4 failed, 238 total**. The remaining failures concern existing expectations outside this change:
  - Invalid task-key test expects rejection, while the existing applier derives a key from the task name.
  - Type-71 test expects missing import binding to be rejected, while existing shell-first creation allows deferred binding.
  - Menu preview test expects older `navigation menu` wording.
  - Raw LLM reply test expects Markdown fences preserved, while the existing runtime strips surrounding fences.
- `git diff --check`: passed.

## Rollout and limits

Changes are in source and the versioned V127 migration. The running application was not restarted/deployed, V127 was not applied to the inspected live tenant, and Workflow 2249 was not modified or executed. Deploy backend and frontend together, apply normal pending tenant migrations, then retry the chat. No live PLM request, LLM generation or CREATE TABLE execution was performed for validation. One-shot agent behavior still needs an online chat test after deployment.

## Runtime follow-up: missing entityId in the API URL

The subsequent live test reached Skill snapshot capture successfully but failed at API task 8 with `/Metadata/Entity/` (no ID). Saved operation 6 contains `{{PathParams.entityId}}` and sample `4`; Data Transfer 1 maps workflow field 73 to `Path Parameter - entityId`; field 73 (`entityId_73`) has default `4` and is temporary.

The runtime form loader initialized non-column fields to null even when they had defaults. The request mapping then replaced the API sample with that empty value. This was a runtime initialization defect missed by the earlier static pipeline checks.

- New forms and reloaded records now initialize missing temporary fields using declared defaults and types. Existing supplied values and persisted nulls are preserved.
- API path substitution now rejects empty, missing or unresolved referenced parameters before HTTP, naming the parameter in the error.
- Focused regression: **29 passed** (9 new input-default/path cases, 5 existing URL cases, 15 pipeline cases); test build passed with no warnings/errors. Includes default-to-mapping-to-final-URL coverage and persisted-null/explicit-input preservation.
- These follow-up changes require a backend rebuild/restart, with no new migration or initial-chat change. They were not deployed, and the live workflow was not rerun.

## Suggested initial chat

```text
Create and save Workflow "Create Entity Table from PLM Metadata" with input entityId, default 4.

Sequence: Call API -> Save -> Prompt AI LLM -> Save -> Execute SQL.

Call API: GET http://localhost/PlmAg/webapi/Metadata/Entity/{entityId}
Header: IntergrationAccessToken=<PLM_ACCESS_TOKEN>
Bind entityId from the workflow input. Map the entire response JSON ($) to this workflow instance's Description using a type-4 API mapping.

Prompt AI LLM: include {{Skill.2109.1}} and the actual Description field token in promptTemplate. Generate SQL Server CREATE TABLE SQL only. Set resultFieldId to UserDefinedField1 and preserve Description.

Execute SQL: set notificationMessage to the actual UserDefinedField1 SQL field token alone, so its saved SQL runs against the app database.

Complete all real task settings and bindings; no Composition substitutes, SELECT 1 placeholders or ApiTableImport. Verify the saved pipeline and save it without running it.
```

The header value is intentionally not stored in this report.
