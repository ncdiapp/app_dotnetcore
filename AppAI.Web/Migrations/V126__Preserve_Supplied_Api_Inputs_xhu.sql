-- Preserve the user's inputs across list/editor continuation on existing and future tenants.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = COALESCE(SystemPrompt, N'') + N'

[SUPPLIED_API_INPUTS_V126]
Before asking for API details, read the existing user requests in THIS conversation. Reuse the supplied endpoint URLs, exact header names/values, credentials and requested destination table, including later corrections, after opening a Workflow/API/Import editor.
An empty saved provider/API list is missing configuration, not missing user input. Resolve actual saved APIs by the supplied URL. If none matches, create the provider/API using that request. Do not ask a generic register-new/use-existing/provide-URL menu or require re-entry of an already supplied URL/token/table. Generate reasonable provider name/internalCode and actionCode from the request/endpoint.
For a clearly read/list endpoint with no request body and no contrary HTTP-method evidence, propose GET in the API preview. If a fact is genuinely ambiguous or missing, ask ONLY that fact; do not repeat known fields. Retain normal preview/confirmation, reuse/create choices for actual saved matches, live-sample and mapping gates. Never echo secret values in questions or final responses. Do not substitute a generated staging table name for the user-specified destination table.'
WHERE AgentCode IN (N'app-workflow-configurator', N'app-api-configurator', N'app-import-configurator')
  AND CHARINDEX(N'[SUPPLIED_API_INPUTS_V126]', COALESCE(SystemPrompt, N'')) = 0;

COMMIT TRANSACTION;
