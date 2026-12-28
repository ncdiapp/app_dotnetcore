# Workflow / API Provider / hand-off investigation

Tenant: `TenantDB_WORKFLOW11`. Investigation date: 2026-12-28.

## Observed failure

The PLM entity-list import created Workflow 2246 and its REST Import placeholder, then failed during API configuration. The investigation found no successful PLM sample capture, destination table creation, or Workflow run for this request.

The Import branch (`7e4bc7be-f61d-437b-aa36-052699b30d29`) could list/read APIs but lacked `api_cfg_upsert_provider`: V118 subscribed the API library while explicitly excluding provider creation. The integration provider table was empty. Built-in provider initialization and DTO reads dereferenced a missing entity, so list/get calls failed. The agent then tried guessed provider IDs; saving the API failed with a foreign-key error.

These are two separate problems: an unavailable provider-creation capability and runtime failures in tools that were available. A runtime failure alone must not trigger agent switching.

## Why there was no recovery hand-off

The failed branch did not propose an API Agent hand-off; the evidence does not establish that an actual API hand-off call was rejected.

The code and registered instructions left a recovery gap:

- The default single-import Workflow plan assigned configuration to the Import Agent, and the engine explicitly instructed Workflow to hand API/Import work to leaves.
- Import leaf instructions required completion before Return and prohibited unrelated branches, without distinguishing a related missing prerequisite.
- `ApiIntegrationConfigBL.Fail` told the agent to STOP and report the error; it did not give a capability-recovery path.
- `AgentPlanRuntimeBL.DriveRecoverOutgoingAsync` is a Workflow plan recovery mechanism and explicitly skips API and Import owners. It is not a tool-error recovery mechanism for an Import leaf.
- Interactive hand-off availability depended on library registration. Unlike `ask_user`, it had no unconditional runtime fallback when a subscription was missing.

Thus, the hand-off mechanism existed, but no rule or runtime path reliably converted this missing prerequisite into an API hand-off. It would be inaccurate to describe the original incident as simply "the hand-off tool was absent."

## Changes

- Provider initialization/read methods now handle absent records. A new tenant reserves built-in provider ID 1 before creating its first third-party provider.
- API preview and save both validate the actual provider record, including updates. Errors instruct the agent to resolve/create a provider and use the returned ID.
- V124 exposes provider creation to Import. V125 repairs Workflow's API library registrations, subscriptions and exclusions, including `api_cfg_get_provider`, and exposes API/Import configuration locally. Both migrations are versioned, idempotent tenant upgrades; historical migrations are unchanged.
- Workflow plan creation and legacy Workflow construction-plan normalization keep ordinary API/Import configuration in Workflow. Forms/Search and other specialist owners remain intact.
- Shell detection no longer misclassifies the later "bind settings on scaffolded tasks" step as shell creation, which would otherwise hide binding tools.
- Every interactive agent gets a hand-off fallback when library registration omitted it, except during scaffold-only execution. Deterministic/background behavior is preserved.
- A missing prerequisite can use `requiredToolName`. The platform verifies that it is absent from the caller's actual current tool inventory and registered on the target before relaxing completion/bind ordering gates. Shell-first and user hand-off confirmation remain enforced.
- Prerequisite hand-offs persist a dedicated source stamp. Their Return resumes the exact caller session and preserves the current step and sub-step. It does not complete a later planned branch owned by the same specialist. Legacy full-branch Return detectors also ignore prerequisite returns.
- Available-tool database/HTTP/input failures remain local blockers; they are not evidence of a missing capability and must not cause agent bouncing.

## Validation and rollout

- A disposable database was created empty and the complete tenant migration chain was run using `AppTenantMigrationRunnerBL`, the same runner called by `AppTenantProvisioningBL.ProvisionNewTenant`. A second run applied zero scripts.
- The migration test also removed a Workflow subscription/tool registration, disabled a tool/library, reinstated a historical exclusion, and applied V125 twice. Required API/Import/hand-off tools and prompt markers were verified afterward.
- Separate disposable-database tests cover empty-provider initialization, direct first-provider creation, missing-provider preview/save rejection, update rejection without changing the existing API, and external-API rejection under the built-in provider.
- Routing tests cover local integration tools, preserved Forms hand-off, missing-capability inventory validation, fallback registration/invocation, legacy-plan progress preservation, and prerequisite returns.
- V124 and V125 are applied and recorded in `_SchemaMigrations` on `TenantDB_WORKFLOW11`. V125 is included automatically in web build output and future tenant provisioning.
- Backend code must run the rebuilt application for the C# changes to take effect. This validation did not execute the user's live PLM import or restart the running backend.

SQL validation tests opt in with `PLM_SQL_VALIDATION_CONFIG` pointing to the web app settings file. Provider validation also uses `API_PROVIDER_VALIDATION_DATABASE` as the source of disposable table schemas. Test databases are removed in `finally`; credentials, tokens, and connection strings are not recorded here.
