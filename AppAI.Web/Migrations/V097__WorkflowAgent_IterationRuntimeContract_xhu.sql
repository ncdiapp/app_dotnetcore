-- V097: Teach App Workflow Agent the Iteration Task runtime contract
-- (TransactionRId = root PK, per-row form reload, child context, peer-DM placement).
-- Idempotent: appends once; safe to re-run.

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

ITERATION TASK RUNTIME CONTRACT (MUST READ)
- IsBatchCommand=true is necessary but not enough. You must also set a real source and the id field, then confirm via workflow_get_one_task_config + workflow_validate / section=iteration of workflow_get_module_and_task_config_guide.
- Loop key semantics: BatchCommandSourceDataSetFieldName (DataSet) or BatchCommandSourceViewFieldId (Search) or ChildUnit row key is TransactionRId — the ROOT PRIMARY KEY of the Transaction that OWNS the Iteration command. It is NOT a free-named loop variable injected into children.
- Runtime (AppTransactionCommandBL): for each source row → targetPkValue from that column → GetMasterDetailFormData(aformData.TransactionId, targetPkValue) → re-run the same Composition/command with isForceNotRunAsBatch=true. Children see that record''s RootPrimaryKeyValue and DictOneToOneFields.
- Example StyleNumber A1/A2/A3: use StyleNumber as BatchCommandSourceDataSetFieldName ONLY if StyleNumber is that Data Model''s root PK; otherwise the DataSet must expose Id (or the real PK) and that column is the TransactionRId field. Children use Style fields from the loaded form, not a separate "current StyleNumber" parameter.
- Placement: for peer Data Model loops (Style/Product), put IsBatchCommand on that Data Model''s Composition (Workflow tree uses attach_external for Assign→Call API→Save under it). Do NOT enable Iteration on the Workflow Composition while feeding peer-DM keys — TransactionId would stay the Workflow and loads would fail or hit the wrong table.
- External edges alone still pass an empty record key; only Iteration/Batch on the owner Transaction supplies real keys. ExternalTransactionRId on the edge is not consumed by the composition runner.
- Configure with workflow_config_one_task optionsJson.actionAttribute e.g. { "IsBatchCommand": true, "BatchCommandSourceFromType": 1, "BatchCommandDataSetId": 2362, "BatchCommandSourceDataSetFieldName": "StyleNumber" }. Never claim Iteration is done until IsBatchCommand and source fields are present on the saved command.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%ITERATION TASK RUNTIME CONTRACT (MUST READ)%');
GO
