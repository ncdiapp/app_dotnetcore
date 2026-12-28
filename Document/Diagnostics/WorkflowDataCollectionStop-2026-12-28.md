# DataCollection Workflow stopped during configuration

Read-only audit: `workflow-config:15812:2251:editor:workflow:2251`, updated 2026-12-28 18:41:03 UTC. The run log identifies run `019b62cf4bb04f8888eff51289840fb4`.

## Saved state and stop

Workflow 2251 has root 15, Call API 16 (type 59) and Execute SQL 17 (type 42). Call API has no DataTransferSettingId. The saved SQL contains `[GlobalTF_UserDefinedField2_DbName]` and `[GlobalTF_UserDefinedField1_DbName]`, which are placeholders, not executable field references. The actual input/output fields are 102/UserDefinedField1 and 103/UserDefinedField2.

The editor continuation called five tools: hierarchy, list providers, list APIs, upsert API and capture sample. API operation 7 (`PLM_GetEntityDataCollection`) was created with a parameterized URL but an empty entityId sample path value. Capture returned `capturedCount=0`, `failedCount=1`, with an unresolved/empty entityId error inside results. Its top-level `ok` and `IsSuccess` were nevertheless true.

The run log shows the capture result at 13:36:54 local and an empty FINAL at 13:41:03, then RUN_DONE. There is no logged successful binding, validation or publication. The log establishes that an empty model response ended this run; it does not identify the upstream reason for that empty response.

The request assigns entityId to UserDefinedField1 and JSON to UserDefinedField2 in its task descriptions, but its last sentence assigns JSON to UserDefinedField1. The approved plan chose the former roles. The input should consistently say JSON goes to UserDefinedField2; contradictory roles should be resolved explicitly before ambiguous mappings are written.

## Application changes

- Capture result envelopes now fail if any requested capture fails, preserving per-request errors and counts, including partial successes.
- API setup guidance requires concrete sample path/query inputs and a successful live capture. Whole-array or whole-object response mapping uses `$` and `autoCompleteResponseMappings=false`, with a separate dynamic runtime input mapping.
- Active Workflow builds retry an empty reply once on the same conversation thread. Deliberate user-interaction/hand-off boundaries and background runs are excluded. A second empty reply reports an explicit incomplete state instead of silently ending blank.
- Fresh fill continuation supports Call API -> Execute SQL and other typed task configurations, without requiring an LLM or external child.
- Workflow validation rejects reserved field-token placeholders missing positive field IDs. This prevents placeholder SQL from passing final validation/publication.
- Agent rules explicitly cover field roles, actual input/output IDs, whole JSON arrays, parameterized UPDATE SQL, final validation and menu publication.

## Verification and limits

Focused tests after the follow-up fix: 84 passed, including GET body rejection without response/config mutation, concrete path/query sample preparation, malformed/missing samples, POST/PUT compatibility, observed bad SQL tokens, capture failure/partial-success reporting, bounded empty-reply recovery, two-task continuation, existing API/LLM/SQL, child Workflow and build-approval regressions. Release backend build passed with zero warnings/errors.

This investigation did not modify live Workflow 2251 or business table data and did not execute a Workflow. Deploy the backend changes and resume the existing approved plan to complete the saved bindings; do not claim 2251 is already runnable.

## Follow-up: request body persisted as a fake GET response

The captured tool arguments explain the screenshot: `api_cfg_capture_sample` was called for GET API 7 with `samplePayloadJson={"entityId":"4"}`. The handler assigned this value to `JsonSampleData` for every HTTP method. `GenerateSampleJsonDataFromApiConfig` saves the DTO before sending HTTP, so the request-shaped object was persisted even though the call then failed because the path value was empty. This was not a successful response from PLM.

Capture now accepts explicit `samplePathParamsJson` and `sampleQueryParamsJson`, saves concrete sample inputs for Send Request, and rejects GET `samplePayloadJson` before persistence. The shared import auto-capture path uses the same guard. Invalid sample inputs leave the DTO unchanged. Agent instructions require a genuine successful capture and keep the Workflow's dynamic field mapping separate. The earlier suggestion to skip capture for whole-JSON mapping has been removed.

A direct read-only GET to the supplied `/DataCollection/Entity/4` URL using the saved API headers returned HTTP 200, a JSON array with 20 records, and 5,294 characters. This verifies the supplied example against PLM; it does not update the saved API configuration. API 7 still requires its sample path value set to `4` and a fresh Send Request to replace the incorrect saved object. No live configuration or business data was changed.

## Mandatory provider GET capture

The user requires every agent-created provider GET API to have a genuine response for future mapping. `api_cfg_upsert_api` now performs live capture automatically for provider GET operations on creation, update and reuse. Concrete sample inputs are required. Newly saved GET configurations clear any previous response/schema before capture so a failed request cannot leave stale samples usable in a later chat. A saved operation whose capture failed returns overall failure, its existing settingParameterId, and `configurationComplete=false` / `readyForMapping=false`; retries update/capture that operation rather than create duplicates.

Successful capture saves the response and schema and completes setup in the same tool call, without another capture confirmation. Workflow/Form Data Transfer types 3/4 and table-import creation refuse provider GET mappings without a saved valid response sample/schema or while capture is pending. Generated App data APIs and POST/PUT request-body handling retain their existing paths.

Focused regression suite after mandatory capture: 115 passed. This includes save invalidation, input preservation on validation failure, capture failure/readiness reporting, persistent missing-sample/schema checks across chats, and existing provider, import, Workflow and approval checks. Live API/workflow configuration was not changed by this source-code update.
