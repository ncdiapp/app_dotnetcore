# app-workflow-configurator starter files

`commands-knowledge.md` is shared with Form Config (`upsert_data_transfer` / Operation rules).
Copied from `app-configurator` so Workflow chats can satisfy the Commands KB gate without depending on the model calling `file_read` first (server also auto-loads / falls back to app-configurator).

`iteration-task-runtime.md` documents Iteration Task (IsBatchCommand) runtime: TransactionRId = root PK, per-row form reload, child context, peer-DM placement. Prefer `workflow_get_module_and_task_config_guide` section=`iteration`; this file is an offline/KB copy of the same contract.
