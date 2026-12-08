-- V110: Import Setting Configurator — AI sample size limits for JSON/Excel file import.
-- Hard limits (code): JSON file sample 500 KB; Excel file sample 500 KB. API Import Setting unchanged.
-- Prompt: teach ask_user copy when the sample is oversized. Runtime bulk import may still use large filePath.
-- Idempotent via marker: V110 IMPORT SAMPLE SIZE LIMITS
-- If an earlier draft of V110 wrote 100 KB for JSON, the REPLACE blocks below upgrade it to 500 KB.

-- 1) Tool descriptions (library tools)
UPDATE dbo.AppAgentTool
SET ToolDescription = N'Resolve JSON sample for create_from_json_file. AI sample hard limit: 500 KB. Pass suggestedPath when user gave an absolute path: if APP server can read it, returns localFilePath (no upload dialog); else opens browser picker with file-name hint (browsers cannot auto-select from a path). Never ask to paste JSON. Then create_from_json_file(fileId or localFilePath).'
WHERE ToolName = N'import_cfg_pick_json_sample'
  AND (ToolDescription IS NULL
       OR ToolDescription NOT LIKE N'%AI sample hard limit: 500 KB%'
       OR ToolDescription LIKE N'%AI sample hard limit: 100 KB%');

UPDATE dbo.AppAgentTool
SET ToolDescription = N'Create blank JsonFileTableImportSetting from fileId (preferred after pick), localFilePath, or sampleJson. AI sample hard limit: 500 KB (structure only; runtime bulk import may use a larger filePath later). Preview → ask_user → confirmed=true. ask_user: omit Table Prefix; confirm label = Confirm & Start Creating Import Setting (+ Cancel).'
WHERE ToolName = N'import_cfg_create_from_json_file'
  AND (ToolDescription IS NULL
       OR ToolDescription NOT LIKE N'%AI sample hard limit: 500 KB%'
       OR ToolDescription LIKE N'%AI sample hard limit: 100 KB%');

UPDATE dbo.AppAgentTool
SET ToolDescription = N'Replace JsonSampleData from sampleJson or fileId. JSON file Import Setting AI sample limit: 500 KB. API Import Setting keeps prior 500KB cap. Preview → ask_user → confirmed=true.'
WHERE ToolName = N'import_cfg_update_sample'
  AND (ToolDescription IS NULL
       OR ToolDescription NOT LIKE N'%JSON file Import Setting AI sample limit: 500 KB%'
       OR ToolDescription LIKE N'%JSON file Import Setting AI sample limit: 100 KB%');

UPDATE dbo.AppAgentTool
SET ToolDescription = N'Test Excel Import Setting from filePath (disk/http/ftp). Runtime bulk import — large files allowed. Do NOT use as an AI structure sample (Excel AI sample limit is 500 KB). Preview → ask_user → confirmed=true. Phase 2.'
WHERE ToolName = N'import_cfg_test_excel_import'
  AND (ToolDescription IS NULL OR ToolDescription NOT LIKE N'%Excel AI sample limit is 500 KB%');

-- 2) Replace short "keep sample small" bullets with explicit limits
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    SystemPrompt,
    N'✓ Keep JsonSampleData small; bulk test uses filePath/folderPath — do not paste 50MB into sample',
    N'✓ SAMPLE SIZE (JSON/Excel file import): JSON AI sample ≤500 KB; Excel AI sample ≤500 KB. API Import Setting unchanged. Bulk/runtime import may still use large filePath/folderPath — never paste multi-MB into JsonSampleData')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%✓ Keep JsonSampleData small; bulk test uses filePath/folderPath — do not paste 50MB into sample%';

-- Upgrade earlier V110 draft that used 100 KB for JSON
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = REPLACE(
    REPLACE(
    REPLACE(
    REPLACE(
    REPLACE(SystemPrompt,
        N'JSON AI sample ≤100 KB',
        N'JSON AI sample ≤500 KB'),
        N'• JSON file Import Setting sample: ≤ 100 KB',
        N'• JSON file Import Setting sample: ≤ 500 KB'),
        N'(limit: 100 KB).',
        N'(limit: 500 KB).'),
        N'minimized JSON sample (≤ 100 KB)',
        N'minimized JSON sample (≤ 500 KB)'),
        N'JSON file Import Setting AI sample limit: 100 KB',
        N'JSON file Import Setting AI sample limit: 500 KB')
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%V110 IMPORT SAMPLE SIZE LIMITS%'
  AND SystemPrompt LIKE N'%100 KB%';

-- 3) Append ask_user copy + behavior (idempotent)
UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

━━━ SAMPLE SIZE LIMITS (JSON/EXCEL FILE IMPORT) — V110 IMPORT SAMPLE SIZE LIMITS ━━━
Hard limits for AI-assisted Import Setting setup (tools enforce):
• JSON file Import Setting sample: ≤ 500 KB
• Excel file Import Setting sample: ≤ 500 KB
• API Import Setting / apiOperation samples: unchanged (not these file limits)
Purpose: AI only configures Import Setting + field/table mapping. Do NOT ingest full production dumps.
Runtime test_import / test_excel_import / Workflow filePath may still use the full large file later.

When a JSON/Excel sample exceeds the limit (tool Error or obvious huge file), STOP create/analyze and ask_user.
Do NOT read, paste, or upload the oversized file into JsonSampleData.

JSON ask_user Question (adapt file name/size from the tool Error):
Your file `{name}` is too large for AI-assisted Import Setting setup (limit: 500 KB).
Right now we only need a small structure sample so AI can configure the Import Setting and map JSON properties to tables/columns — not the full dataset.
Please provide a minimized JSON sample that:
• Keeps every property/field you intend to import
• Includes at least 1 record (ideally 1–5) so field data types can be inferred
• Omits bulk rows and unnecessary payload
You can use the full file later when you run the actual import.
How would you like to continue?
Options (exactly these two):
A) Upload a minimized JSON sample (≤ 500 KB)
B) Provide a path to a minimized JSON sample (≤ 500 KB)

Excel ask_user Question (adapt name/size):
Your Excel file is too large for AI-assisted Import Setting setup (limit: 500 KB).
We only need a small sample to detect sheets, columns, and data types — not the full workbook.
Please provide a minimized Excel sample that:
• Keeps all sheets/columns you intend to import
• Includes the header row plus about 5–20 data rows per sheet
• Omits bulk historical rows
Use the full Excel file later for the real import run.
How would you like to continue?
Options (exactly these two):
A) Upload a minimized Excel sample (≤ 500 KB)
B) Provide a path to a minimized Excel sample (≤ 500 KB)
'
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt NOT LIKE N'%V110 IMPORT SAMPLE SIZE LIMITS%';

UPDATE dbo.AppAgentSkillSet
SET Version = CASE WHEN Version < 110 THEN 110 ELSE Version END
WHERE AgentCode = N'app-import-configurator'
  AND SystemPrompt LIKE N'%V110 IMPORT SAMPLE SIZE LIMITS%';
GO
