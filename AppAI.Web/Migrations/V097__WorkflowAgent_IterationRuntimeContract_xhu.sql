-- V097: Workflow Agent Iteration contract — preferred Workflow shell LOOP + KEY→External RID;
-- legacy peer-DM Iteration remains valid. Idempotent: appends once; safe to re-run.
-- (Supersedes the earlier peer-DM-only wording and the former V098 shell-path append.)

UPDATE dbo.AppAgentSkillSet
SET SystemPrompt = ISNULL(SystemPrompt, N'') + N'

ITERATION TASK CONTRACT (DUAL PATH)
- IsBatchCommand=true is necessary but not enough. Set a real source and the KEY field, then confirm via workflow_get_one_task_config + workflow_validate / section=iteration of workflow_get_module_and_task_config_guide.
- Preferred commercial model: IsBatchCommand on a Workflow Composition (outer shell). DataSet/Search yields KEYS only. Each tick keeps Workflow form context and passes the KEY as TransactionRId to External children (runtime: BatchCommandIterationRecordKey). Peer Style/Product commands process ONE record per KEY — they must NOT query/search the full KEY list.
- Legacy peer-DM path (still supported): IsBatchCommand on Style/Product Composition reloads that DM by KEY then runs internal children. Do not break or forcibly migrate existing configs.
- Configure preferred path with workflow_config_one_task on the Workflow Composition: IsBatchCommand=true, BatchCommandSourceFromType=1|2|3, and matching source id/field. attach_external peer commands under that Composition. Read workflow_get_module_and_task_config_guide section=iteration.
- KEY column: BatchCommandSourceDataSetFieldName (DataSet) or BatchCommandSourceViewFieldId (Search) or ChildUnit row key — typically the peer Data Model root PK (StyleNumber only if it IS the root PK; otherwise Id).
- External edges without a shell KEY still get an empty record key unless ExternalTransactionRId is set. Never claim Iteration is done until IsBatchCommand and source fields are present on the saved command.
- Supersedes any earlier instruction that Iteration MUST live on the peer Data Model when looping peer keys.
'
WHERE AgentCode = N'app-workflow-configurator'
  AND (SystemPrompt IS NULL OR SystemPrompt NOT LIKE N'%ITERATION TASK CONTRACT (DUAL PATH)%');
GO
