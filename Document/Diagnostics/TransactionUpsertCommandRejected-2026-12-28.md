# Transaction upsert command rejected by the agent tool

## Observed chat

Tenant `TenantDB_WORKFLOW11`, user 15812, App Builder session `f603a014-0162-4faf-a707-e212fff931a1`.

The latest request asks for `Generate one entity data insert query` on existing transaction 2257, `PlmImportQuery_EntityTable`. The agent resolved the correct field IDs and submitted:

```json
{
  "transactionId": 2257,
  "name": "Generate one entity data insert query",
  "actionType": 89,
  "optionsJson": {
    "tableUpsertSql": {
      "tableNameInput": { "source": "field", "fieldId": 207 },
      "jsonArrayInput": { "source": "field", "fieldId": 206 },
      "resultFieldId": 198
    }
  },
  "confirmed": true
}
```

The tool returned `actionType 89 is not a valid EmAppTransactionCommandType for Operation Task`. Dry-run attempts failed at the same gate. Attempts with types 87 and 88 correctly rejected the incompatible settings; type 90 was also rejected. One `get_commands` call omitted transactionId and failed with `No HostContext`.

Read-only inspection of saved commands confirmed that transaction 2257 contains the earlier `Execute one entity data insert query` command (42), bound to `[TF_198_QueryInsertData]`. The new generation command was not saved.

## Cause and correction

`FormConfigCommandDataTransferService.AllowedCommandActionTypes` omitted 89 even though the command options parser, UI, workflow catalog and executor support it. The shared create/update/dry-run gate now accepts the catalog's TableUpsertSql action type.

App Builder completion verification now recognizes the explicit three-field generation request and verifies the saved command's owner, type and all three field bindings. It selects the current Goal in a handoff or the latest transaction request, so historical Execute SQL requests cannot satisfy the new generation request. Existing Execute SQL verification remains covered.

## Validation and deployment boundary

The targeted backend suite passed 59 tests: TableUpsertSqlFromJsonArrayTests, BuilderCommandCompletionTests and StandaloneTransactionRequestTests. Coverage includes the allowed action gate, options serialization, binding failures, wrong command owner/type and historical request precedence. The two environment-gated SQL integration tests did not access a database because PLM_SQL_VALIDATION_CONFIG was not set for this run.

The Web project also built successfully with zero warnings/errors using an isolated output directory. The normal output directory was locked by the running service, which was left running.

Investigation accessed live chat and command metadata read-only. No live command was created, no generated SQL was executed, and no service was restarted. The source correction must be deployed or the development service restarted with rebuilt binaries before retrying the chat.
