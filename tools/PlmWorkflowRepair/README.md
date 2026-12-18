# TenantDB_WORKFLOW10 PLM Workflow repair

This tenant-specific tool repairs the 443-row dataset audited on 2026-12-18.
It does not call PLM APIs or an LLM. It defaults to a read-only plan.

```powershell
dotnet run --project tools/PlmWorkflowRepair -- AppAI.Web/appsettings.json TenantDB_WORKFLOW10 "$env:TEMP\plm-plan.json"
dotnet run --project tools/PlmWorkflowRepair -- AppAI.Web/appsettings.json TenantDB_WORKFLOW10 "$env:TEMP\plm-repair.json" --apply --validate-imports
```

`--apply` uses one serializable transaction to resolve target name collisions,
create missing entity/relation tables, add missing relation PKs, configure the
PLM insert commands, and save regenerated SQL for every source row.
Existing relation keys are checked for nulls, length and duplicates first.
Numeric key types and text collations are retained; text keys are bounded to
fit a clustered composite PK. Existing relation rows are preserved.

`--validate-imports` executes all generated scripts inside a savepoint, verifies
every supplied key exists after the full batch, and rolls back the trial data
before committing the structure/configuration/query-text repair. Failure rolls
back the entire repair. It does not commit imported business data.

A timestamped `.before.*.json` file beside the report stores the staging source
and affected command configuration before their changes. It contains tenant data;
keep it in a private local directory. The report contains only counts and schema
change metadata. No credentials are logged. After applying, rerunning the plan
should report an empty Changes array.

The runtime external DLL must also be rebuilt and deployed. Since the host caches
loaded assemblies, restart the local backend after replacing APP.TechPack.dll.
The updated host BL is also needed for the generic generator's comment removal.

The historical LLM create workflow (transaction 2246) uses WorkflowAutomation
fields rather than entity fields, so this tool does not switch its command to an
entity-form external method. Regenerated QueryCreateTable values and physical
structures are repaired directly; the PLM external create methods remain available
for transactions containing EntityMetaData and QueryCreateTable.
