-- V114_AppBuilder_NoMockup_On_ImportStaging_xhu.sql
-- App Builder must NOT invent mock/demo rows on Import staging tables (JsonImport___*).
-- Updates: insert_mockup_data tool description, create_hierarchy / create_transaction_from_table notes,
-- and app-builder SystemPrompt (Step 5b + IMPORT STAGING block).

SET NOCOUNT ON;

/* ── Tool: insert_mockup_data — forbid Import staging ─────────────────────── */
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Insert realistic sample/demo rows into greenfield app tables so the UI has data to show. Call AFTER create_application / execute_approved_schema and create_search_view. Only INSERT statements. Lookups → master → child. FORBIDDEN on Import staging tables (JsonImport___* / JsonImportT*___* / similar): tool refuses; staging rows come from Import Setting sample/test import or Workflow Import tasks — never fabricated mock data.'
WHERE LibraryKey = N'platform-database'
  AND ToolName = N'insert_mockup_data';

/* ── Tool: create_hierarchy_from_tables — no mockup after Import staging TX ── */
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Create a Master-Detail AppTransaction from existing tables when user/plan wants Form / parent+children. Import staging keys if present: unit PK=InternalKeyId; child Link=InternalForeginKeyId→parent InternalKeyId (SQL FK optional). If user wants List Edit, use create_transaction_from_table instead — do not mismatch. On Import staging (JsonImport___*): after TX + search views, do NOT insert_mockup_data — rows come from Import/Workflow. Pass master + childTableNames + optional grandChildMapJson.'
WHERE LibraryKey = N'platform-transaction'
  AND ToolName = N'create_hierarchy_from_tables';

/* ── Tool: create_transaction_from_table — same no-mockup rule ────────────── */
UPDATE dbo.AppAgentLibraryTool
SET ToolDescription = N'Create a single List AppTransaction when user/plan wants List Edit / flat grid (lookups or Import staging as List). Unit PK = SQL PK, else InternalKeyId when present. If user wants Master-Detail Form, use create_hierarchy_from_tables — do not mismatch. On Import staging (JsonImport___*): after List Edit + search, do NOT insert_mockup_data — rows come from Import/Workflow. EntityInfo_* browse/nav; not Path A peer.'
WHERE LibraryKey = N'platform-transaction'
  AND ToolName = N'create_transaction_from_table';

/* ── Prompt: Step 5b — greenfield only + forbid staging mockup ────────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
N'Step 5b — POPULATE MOCKUP DATA  (always do this after tables and transactions exist)
  Call insert_mockup_data once per table to seed realistic demo rows.',
N'Step 5b — POPULATE MOCKUP DATA  (greenfield app tables ONLY — after tables and transactions exist)
  Call insert_mockup_data once per table to seed realistic demo rows.
  ✗ FORBIDDEN on Import staging tables (JsonImport___* / JsonImportT*___* / similar): do NOT call insert_mockup_data
    and do NOT invent INSERT demo rows via execute_sql. Staging rows come from Import Setting sample/test import
    or Workflow Import-type tasks — never fabricated mock data.')
WHERE AgentCode = N'app-builder'
  AND SystemPrompt LIKE N'%Step 5b — POPULATE MOCKUP DATA  (always do this after tables and transactions exist)%';

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
N'Step 5b — MOCKUP
  insert_mockup_data per table using TableColumns; lookups → master → child.
  Volume ~3–5 lookup, 5–10 master, 2–4 children/master. Realistic values (not "Test 1").
  Skip table if SELECT COUNT(*) > 0. One execute_sql SELECT to verify when needed.',
N'Step 5b — MOCKUP (greenfield app tables ONLY)
  insert_mockup_data per table using TableColumns; lookups → master → child.
  Volume ~3–5 lookup, 5–10 master, 2–4 children/master. Realistic values (not "Test 1").
  Skip table if SELECT COUNT(*) > 0. One execute_sql SELECT to verify when needed.
  ✗ FORBIDDEN on Import staging (JsonImport___* / JsonImportT*___*): never insert_mockup_data / fake INSERT.
    Staging rows come from Import Setting / Workflow Import — skip mockup for those tables.')
WHERE AgentCode = N'app-builder'
  AND SystemPrompt LIKE N'%Step 5b — MOCKUP%';

/* ── Prompt: IMPORT STAGING block — append no-mockup if missing ───────────── */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
N'✗ Do not mismatch: if the plan is Master-Detail, do not emit List Edit scaffolds (and vice versa).
Ask the user when intent is ambiguous.',
N'✗ Do not mismatch: if the plan is Master-Detail, do not emit List Edit scaffolds (and vice versa).
Ask the user when intent is ambiguous.
✗ NEVER insert_mockup_data / fake INSERT on Import staging. After hierarchy/List Edit + search views: STOP mockup.
  Data for staging comes from Import/Workflow — skip Step 5b entirely for these tables.')
WHERE AgentCode = N'app-builder'
  AND SystemPrompt LIKE N'%IMPORT STAGING KEYS + CHOOSE TRANSACTION TYPE%'
  AND SystemPrompt NOT LIKE N'%NEVER insert_mockup_data / fake INSERT on Import staging%';

/* ── Prompt: append dedicated rule if older tenants lack IMPORT STAGING block ─ */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ NO MOCKUP ON IMPORT STAGING ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
✗ FORBIDDEN: insert_mockup_data or invented INSERT demo rows on Import staging tables
  (JsonImport___* / JsonImportT*___* / similar).
✓ Staging data comes from Import Setting sample/test import or Workflow Import-type tasks.
✓ After create_hierarchy_from_tables / create_transaction_from_table + search views on staging: skip Step 5b.
'
WHERE AgentCode = N'app-builder'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%NEVER insert_mockup_data / fake INSERT on Import staging%')
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%NO MOCKUP ON IMPORT STAGING%');

/* ── Prompt: greenfield step list — clarify mockup is not for Import staging ─ */
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(SystemPrompt,
N'  7) create_search_view(master TransactionId) → insert_mockup_data (lookups → master → child)',
N'  7) create_search_view(master TransactionId) → insert_mockup_data for greenfield only (lookups → master → child; NEVER on JsonImport___* staging)')
WHERE AgentCode = N'app-builder'
  AND SystemPrompt LIKE N'%create_search_view(master TransactionId) → insert_mockup_data (lookups → master → child)%';
