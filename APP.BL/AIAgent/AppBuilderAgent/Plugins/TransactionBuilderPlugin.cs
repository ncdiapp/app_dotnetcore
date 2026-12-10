using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using App.BL.DbGenie;
using APP.Components.EntityDto;
using DatabaseSchemaMrg;
using DatabaseSchemaMrg.DataSchema;
using Newtonsoft.Json;
using APP.Framework.Plugin;

namespace App.BL.AppBuilderAgent.Plugins
{
    public class TransactionBuilderPlugin
    {
        private readonly int?   _dataSourceId;
        private readonly string _schemaOwner;

        public TransactionBuilderPlugin(int? dataSourceId = null, string schemaOwner = "dbo")
        {
            _dataSourceId = dataSourceId;
            _schemaOwner  = schemaOwner ?? "dbo";
        }

        // Legacy: Generic Agent reads tool description from AppAgentToolRegister DB; this attribute is used by AppBuilderAgentBL only.
        [AgentTool("create_application",
            "Step 2+4 — Build the database schema and transaction hierarchy from natural language requirements. " +
            "Runs the full pipeline: AI extracts schema, creates physical tables, " +
            "then creates the AppTransaction hierarchy with forms. " +
            "PREFER propose_schema + execute_approved_schema for new builds — they let the user review the schema first. " +
            "Use create_application only when skipping schema review is intentional. " +
            "Call AFTER create_app_package and AFTER any create_entity_* calls. " +
            "Pass entityMapJson to wire FK columns to entity dropdowns at creation time (eliminates the post-hoc set_field_entity pass). " +
            "On partial failure (tables created but transactions failed) all newly created tables are automatically rolled back. " +
            "Returns created table names, TransactionId(s), and success/error status.")]
        public async Task<string> CreateApplication(
            [AgentParam("Detailed natural-language description of what to build, including entity names, fields, and relationships.", isRequired: true)]
            string requirements,
            [AgentParam("The SaasApplicationId returned by create_app_package in this session. Required.", isRequired: true)]
            int? saasApplicationId = null,
            [AgentParam("Optional descriptive name for the root transaction, e.g. 'Sales Order Management'")]
            string appName = null,
            [AgentParam("JSON object mapping fields to EntityDataSource IDs — wires dropdowns at creation time. " +
                        "Keys: bare ColumnName, TableName.ColumnName, UnitName.ColumnName, or field:{fieldId}. " +
                        "Example: {\"ProductId\":42,\"Ord_Order.Status\":15,\"field:3122\":8}. " +
                        "This eliminates the need for separate set_field_entity calls after build.")]
            string entityMapJson = null)
        {
            try
            {
                var validErr = ValidateSaasApplicationId(saasApplicationId);
                if (validErr != null) return validErr;

                var request = new DbGenieCreateTransactionRequestDto
                {
                    RequirementsText     = requirements,
                    DataSourceRegisterId = _dataSourceId,
                    SchemaOwner          = _schemaOwner,
                    TransactionName      = appName,
                    SaasApplicationId    = saasApplicationId
                };

                var result = await AppDbGenieBL.CreateHierarchyTransactionFromRequirementsAsync(request)
                    .ConfigureAwait(false);

                // ── Auto-rollback on partial failure ─────────────────────────────
                // If extraction succeeded (tables list is known) but a later step failed,
                // the physical tables may already exist — drop them so the state is clean.
                if (!result.IsSuccess && result.SchemaExtraction?.Tables?.Count > 0)
                {
                    var rolledBack     = new List<string>();
                    var rollbackFailed = new List<string>();

                    foreach (var table in result.SchemaExtraction.Tables)
                    {
                        try
                        {
                            AppDbGenieBL.ExecuteSQL(new ExecuteSQLRequestDto
                            {
                                SQL = $"IF OBJECT_ID('[{_schemaOwner}].[{table.Name}]', 'U') IS NOT NULL DROP TABLE [{_schemaOwner}].[{table.Name}]",
                                DataSourceRegisterId = _dataSourceId,
                                RequireConfirmation  = false,
                                IsConfirmed          = true
                            });
                            rolledBack.Add(table.Name);
                        }
                        catch { rollbackFailed.Add(table.Name); }
                    }

                    return JsonConvert.SerializeObject(new
                    {
                        IsSuccess      = false,
                        Error          = result.Error,
                        RolledBack     = rolledBack,
                        RollbackFailed = rollbackFailed.Count > 0 ? rollbackFailed : null,
                        Note           = rolledBack.Count > 0
                            ? $"Partial failure auto-rolled back {rolledBack.Count} table(s). Retry from the beginning."
                            : "No tables were created before the failure — safe to retry."
                    }, Formatting.Indented);
                }

                // ── Entity map wiring (eliminates post-hoc set_field_entity calls) ──
                var entityWireResults = new List<object>();
                if (result.IsSuccess && !string.IsNullOrWhiteSpace(entityMapJson) && result.TransactionId > 0)
                    entityWireResults = EntityMapWiring.WireFromJson(result.TransactionId, entityMapJson, out _);

                return JsonConvert.SerializeObject(new
                {
                    result.IsSuccess,
                    result.Error,
                    result.TransactionId,
                    result.TransactionName,
                    TablesCreated = result.SchemaExtraction?.Tables?
                        .Select(t => new { t.Name, t.Description }).ToList(),
                    EntityWiring = entityWireResults.Count > 0 ? entityWireResults : null,
                    Script = result.CreatedTableScripts?.Length > 500
                        ? result.CreatedTableScripts.Substring(0, 500) + "..."
                        : result.CreatedTableScripts
                }, Formatting.Indented);
            }
            catch (Exception ex)
            {
                return JsonConvert.SerializeObject(new { IsSuccess = false, Error = ex.Message, StackTrace = ex.ToString() });
            }
        }

        // Legacy: Generic Agent reads tool description from AppAgentToolRegister DB; this attribute is used by AppBuilderAgentBL only.
        [AgentTool("create_search_view",
            "UI equivalent: Data Model Design toolbar button 'Add To App Menu' (MasterDetail type 1 and other main Transactions). " +
            "ONE-CLICK: QuickGenerateTransactionDefaultSeachNavigation — default Form (if needed) + Search + View + Navigation + Menu. " +
            "Pass the Material Product / peer Form transactionId after Path A DM exists. " +
            "Do NOT use add_transaction_to_menu for MasterDetail — that tool only accepts List/FolderList and will fail. " +
            "Call after create_application / propose_schema / create_hierarchy_from_tables when the Form should appear in the app sidebar.")]
        public string CreateSearchView(
            [AgentParam("The transaction ID to create the search view for", isRequired: true)]
            int transactionId)
        {
            try
            {
                var result = AppDatabaseViewBL.QuickGenerateTransactionDefaultSeachNavigation(transactionId);
                if (result == null)
                    return JsonConvert.SerializeObject(new { IsSuccess = false, Error = "Transaction not found" });

                return JsonConvert.SerializeObject(new
                {
                    IsSuccess = result.IsSuccessful,
                    Error     = result.ValidationResult?.Items?.FirstOrDefault()?.Message
                }, Formatting.Indented);
            }
            catch (Exception ex)
            {
                return JsonConvert.SerializeObject(new { IsSuccess = false, Error = ex.Message });
            }
        }

        // Legacy: Generic Agent reads tool description from AppAgentToolRegister DB; this attribute is used by AppBuilderAgentBL only.
        [AgentTool("create_transaction_from_table",
            "Create a single List AppTransaction from a PRE-EXISTING table when the user wants List Edit / flat grid " +
            "(lookups, or Import staging managed as List — not Master-Detail Form). " +
            "Unit PK: SQL PK, else InternalKeyId when present. " +
            "If the user/plan needs Master-Detail Form (parent+children), use create_hierarchy_from_tables instead — do not mismatch. " +
            "On Import staging (JsonImport___*): after List Edit + search, do NOT insert_mockup_data — rows come from Import/Workflow. " +
            "EntityInfo_* browse/nav; FORBIDDEN as Path A Call API peer. " +
            "ONLY for pre-existing tables. NEVER after create_application for the same tables.")]
        public string CreateTransactionFromTable(
            [AgentParam("Name of the existing database table", isRequired: true)] string tableName,
            [AgentParam("The SaasApplicationId returned by create_app_package. Required — call create_app_package first, then pass its SaasApplicationId here.", isRequired: true)] int? saasApplicationId = null,
            [AgentParam("Schema owner, e.g. 'dbo'. Leave empty to use the data source default.")] string schemaOwner = null)
        {
            try
            {
                var validErr = ValidateSaasApplicationId(saasApplicationId);
                if (validErr != null) return validErr;

                var owner = schemaOwner ?? _schemaOwner;

                // Refresh the in-memory schema cache so newly created tables are visible
                if (_dataSourceId.HasValue)
                    AppCacheManagerBL.RefreshOneCustomerDbRegAndFixtureCache(_dataSourceId);

                var result = AppTransactionBL.CreateDefaultListTransactionFromTableName(
                    tableName, _dataSourceId, owner, saasApplicationId);

                if (result == null)
                    return JsonConvert.SerializeObject(new { IsSuccess = false, Error = "Null result from BL" });

                if (result.Object == null)
                {
                    var messages = result.ValidationResult?.Items?
                        .Select(i => i.Message).ToList();
                    var errorDetail = (messages != null && messages.Count > 0)
                        ? string.Join("; ", messages)
                        : "Transaction was not created — table may not exist or already has a transaction";
                    return JsonConvert.SerializeObject(new { IsSuccess = false, Error = errorDetail });
                }

                return JsonConvert.SerializeObject(new
                {
                    IsSuccess       = true,
                    TransactionId   = result.Object.Id,
                    TransactionName = result.Object.TransactionName,
                    TableName       = tableName,
                    pathAPeerForbidden = true,
                    warning =
                        "EntityInfo_* scaffold created. Do NOT use as Path A Loop child / Call API destination. " +
                        "For Path A peer Form use propose_schema (FULL response fields) or create_hierarchy_from_tables / reuse Material Product (business name)."
                }, Formatting.Indented);
            }
            catch (Exception ex)
            {
                return JsonConvert.SerializeObject(new { IsSuccess = false, Error = ex.Message });
            }
        }

        // Legacy: Generic Agent reads tool description from AppAgentToolRegister DB; this attribute is used by AppBuilderAgentBL only.
        [AgentTool("create_hierarchy_from_tables",
            "Create a Master-Detail AppTransaction from existing tables when the user/plan wants Form / parent+children. " +
            "Import staging keys (if present): unit PK=InternalKeyId; child Link=InternalForeginKeyId→parent InternalKeyId (SQL FK optional). " +
            "If the user wants List Edit instead, use create_transaction_from_table — do not mismatch types. " +
            "On Import staging (JsonImport___*): after TX + search views, do NOT insert_mockup_data — rows come from Import/Workflow. " +
            "Provide master table, childTableNames, optional grandChildMapJson.")]
        public string CreateHierarchyFromTables(
            [AgentParam("Name of the root/master table (the top-level parent)", isRequired: true)]
            string masterTableName,
            [AgentParam("Comma-separated names of child tables that belong under the master, e.g. 'OrderLine,OrderPayment'")]
            string childTableNames = null,
            [AgentParam("The SaasApplicationId returned by create_app_package. Required — call create_app_package first, then pass its SaasApplicationId here.", isRequired: true)]
            int? saasApplicationId = null,
            [AgentParam("Display name for the transaction, e.g. 'Sales Order Management'. Defaults to master table name.")]
            string transactionName = null,
            [AgentParam("Schema owner, e.g. 'dbo'")]
            string schemaOwner = null,
            [AgentParam("JSON object mapping each child table name to a list of its grandchild table names. " +
                        "Format: {ChildTable:[GrandChild1,GrandChild2]}. " +
                        "Only needed when 3-level hierarchy (grandchild tables) exists.")]
            string grandChildMapJson = null)
        {
            try
            {
                var validErr = ValidateSaasApplicationId(saasApplicationId);
                if (validErr != null) return validErr;

                var owner = schemaOwner ?? _schemaOwner;

                // Parse grandchild map once so we can apply it below
                Dictionary<string, List<string>> grandChildMap = null;
                if (!string.IsNullOrWhiteSpace(grandChildMapJson))
                {
                    try
                    {
                        grandChildMap = JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(grandChildMapJson);
                    }
                    catch
                    {
                        return JsonConvert.SerializeObject(new
                        {
                            IsSuccess = false,
                            Error     = "grandChildMapJson is not valid JSON. Expected format: {\"ChildTable\":[\"GrandChild1\",\"GrandChild2\"]}"
                        });
                    }
                }

                var childList = new List<APP.Components.EntityDto.HierarchyChildTableDto>();
                if (!string.IsNullOrWhiteSpace(childTableNames))
                {
                    foreach (var name in childTableNames.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var trimmed = name.Trim();
                        if (string.IsNullOrEmpty(trimmed)) continue;

                        List<string> grandChildren = null;
                        grandChildMap?.TryGetValue(trimmed, out grandChildren);

                        childList.Add(new APP.Components.EntityDto.HierarchyChildTableDto
                        {
                            TableName            = trimmed,
                            GrandChildTableNames = grandChildren
                        });
                    }
                }

                // ── Rule 1: exclude child/grandchild tables that are already registered as
                //    DatabaseTable Entity Data Sources — those are reference/lookup tables
                //    that must be used as DDL fields, not as structural child units.
                var entityLinkedTables = new HashSet<string>(
                    AppEntityInfoBL.RetrieveAllAppEntityInfoDto()
                        .Where(e => e.EntityType == 1 && !string.IsNullOrEmpty(e.TableName))
                        .Select(e => e.TableName),
                    StringComparer.OrdinalIgnoreCase);

                var excludedAsEntities = childList
                    .Where(c => entityLinkedTables.Contains(c.TableName))
                    .Select(c => c.TableName)
                    .ToList();

                if (excludedAsEntities.Count > 0)
                {
                    // Remove entity-linked tables from child list
                    childList = childList.Where(c => !entityLinkedTables.Contains(c.TableName)).ToList();

                    // Also remove from grandchild lists within remaining children
                    foreach (var child in childList)
                    {
                        if (child.GrandChildTableNames != null)
                            child.GrandChildTableNames = child.GrandChildTableNames
                                .Where(g => !entityLinkedTables.Contains(g))
                                .ToList();
                    }
                }

                // ── Rule 2: every remaining child/grandchild must link to its parent.
                //    Accept: SQL FOREIGN KEY, OR Import staging InternalForeginKeyId → parent InternalKeyId.
                if (_dataSourceId.HasValue && childList.Count > 0)
                {
                    var fixture  = AppCacheManagerBL.GetOneDatabaseFixture(_dataSourceId.Value);
                    var fkErrors = new List<string>();

                    DatabaseTable LoadTbl(string name)
                    {
                        var pairs = new List<KeyValuePair<string, string>>
                        {
                            new KeyValuePair<string, string>(owner, name)
                        };
                        var dict = AppMetaDataBL.GetDatabaseTableSchemaDictionaryBySchemaOwnerTableNames(
                            pairs, _dataSourceId);
                        var key = AppMetaDataBL.GetOwnerTableKey(owner, name);
                        return dict != null && dict.ContainsKey(key) ? dict[key] : null;
                    }

                    var masterTbl = LoadTbl(masterTableName);

                    foreach (var child in childList)
                    {
                        var childTbl = LoadTbl(child.TableName);
                        bool ok = FkExists(fixture, child.TableName, masterTableName)
                            || AppTransactionBL.HasImportStagingParentLink(childTbl, masterTbl);
                        if (!ok)
                            fkErrors.Add($"Child table '{child.TableName}' has no SQL FK and no InternalForeginKeyId→InternalKeyId link to '{masterTableName}'.");

                        if (child.GrandChildTableNames != null)
                        {
                            foreach (var grandChild in child.GrandChildTableNames)
                            {
                                var grandTbl = LoadTbl(grandChild);
                                bool gOk = FkExists(fixture, grandChild, child.TableName)
                                    || AppTransactionBL.HasImportStagingParentLink(grandTbl, childTbl);
                                if (!gOk)
                                    fkErrors.Add($"Grandchild table '{grandChild}' has no SQL FK and no InternalForeginKeyId→InternalKeyId link to '{child.TableName}'.");
                            }
                        }
                    }

                    if (fkErrors.Count > 0)
                        return JsonConvert.SerializeObject(new
                        {
                            IsSuccess = false,
                            Error = "Cannot create hierarchy — child unit(s) have no link key to their parent unit. " +
                                    string.Join(" ", fkErrors) +
                                    " Need a SQL FK, or Import staging columns InternalKeyId (parent) + InternalForeginKeyId (child).",
                            ExcludedEntityTables = excludedAsEntities
                        });
                }

                var setupDto = new APP.Components.EntityDto.HierarchyTableSetupDto
                {
                    MasterTableName      = masterTableName,
                    ChildTables          = childList,
                    DataSourceRegisterId = _dataSourceId,
                    SchemaOwner          = owner,
                    TransactionName      = transactionName,
                    SaasApplicationId    = saasApplicationId
                };

                // Refresh the in-memory schema cache so newly created tables are visible
                if (_dataSourceId.HasValue)
                    AppCacheManagerBL.RefreshOneCustomerDbRegAndFixtureCache(_dataSourceId);

                var result = AppTransactionBL.CreateHierarchyTransactionFromTables(setupDto);

                if (result == null)
                    return JsonConvert.SerializeObject(new { IsSuccess = false, Error = "Null result from BL" });

                if (result.Object == null)
                {
                    var messages = result.ValidationResult?.Items?
                        .Select(i => i.Message).ToList();
                    var errorDetail = messages != null && messages.Count > 0
                        ? string.Join("; ", messages)
                        : "Transaction was not created";
                    return JsonConvert.SerializeObject(new { IsSuccess = false, Error = errorDetail });
                }

                // Reload and count units — ChildTables in the request can "succeed" while link-field
                // detection fails and children are dropped on save (e.g. parent PK Id vs StockMovementId).
                int txnId = Convert.ToInt32(result.Object.Id);
                AppCacheManagerBL.RefreshOnetHierarchyTranscation(txnId);
                var saved = AppTransactionBL.GetHierarchyTranscationFromDatabase(txnId);
                int unitCount = CountHierarchyUnits(saved);
                int expectedUnits = 1 + childList.Count + childList.Sum(c => c.GrandChildTableNames?.Count ?? 0);
                string linkWarning = null;
                if (unitCount < expectedUnits)
                {
                    linkWarning =
                        $"Expected {expectedUnits} unit(s) but transaction has {unitCount}. " +
                        "Child FK may not match parent PK (e.g. parent Id vs child StockMovementId). " +
                        "Ensure the child table has a FK column named {{ParentEntity}}Id pointing at the master.";
                }

                return JsonConvert.SerializeObject(new
                {
                    IsSuccess            = unitCount >= 2 || childList.Count == 0,
                    TransactionId        = result.Object.Id,
                    TransactionName      = result.Object.TransactionName,
                    MasterTable          = masterTableName,
                    UnitCount            = unitCount,
                    ChildTables          = childList.Select(c => new
                    {
                        c.TableName,
                        GrandChildren = c.GrandChildTableNames ?? new List<string>()
                    }).ToList(),
                    ExcludedEntityTables = excludedAsEntities,
                    Warning              = linkWarning,
                    Note = excludedAsEntities.Count > 0
                        ? $"Tables [{string.Join(", ", excludedAsEntities)}] were excluded from child units because they are registered Entity Data Sources. " +
                          "Wire their FK columns in the master unit as DDL fields using set_field_entity."
                        : linkWarning
                }, Formatting.Indented);
            }
            catch (Exception ex)
            {
                return JsonConvert.SerializeObject(new { IsSuccess = false, Error = ex.Message });
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // FK check helper — queries sys.foreign_keys to verify a FK exists from
        // childTable → parentTable.  Fails open so a query failure won't block.
        // ─────────────────────────────────────────────────────────────────────

        private static int CountHierarchyUnits(AppTransactionExDto tx) =>
            EntityMapWiring.FlattenUnits(tx?.AppTransactionUnitList).Count;

        private static bool FkExists(DatabaseFixture fixture, string childTable, string parentTable)
        {
            try
            {
                const string sql = @"
                    SELECT COUNT(1) AS FkCount
                    FROM sys.foreign_keys fk
                    JOIN sys.tables child_t  ON fk.parent_object_id     = child_t.object_id
                    JOIN sys.tables parent_t ON fk.referenced_object_id = parent_t.object_id
                    WHERE child_t.name  = @ChildTable
                      AND parent_t.name = @ParentTable";

                var pChild  = fixture.CreateParameter("@ChildTable");  pChild.Value  = childTable;
                var pParent = fixture.CreateParameter("@ParentTable"); pParent.Value = parentTable;

                var dt = fixture.RetriveDataTable(sql, new List<DbParameter> { pChild, pParent });
                return dt != null && dt.Rows.Count > 0 && Convert.ToInt32(dt.Rows[0]["FkCount"]) > 0;
            }
            catch
            {
                return true; // If we cannot query, allow through rather than false-blocking
            }
        }

        private static string ValidateSaasApplicationId(int? saasApplicationId)
            => AppBuilderValidation.ValidateSaasApplicationId(saasApplicationId);

        // ─────────────────────────────────────────────────────────────────────
        // create_list_edit_form — generate a MasterDetail edit form for a List transaction
        // ─────────────────────────────────────────────────────────────────────

        // Legacy: Generic Agent reads tool description from AppAgentToolRegister DB; this attribute is used by AppBuilderAgentBL only.
        [AgentTool("create_list_edit_form",
            "Create a MasterDetail edit form linked to an existing List-type transaction. " +
            "A List transaction (Data Model Type = 3. List) shows data in a grid. " +
            "Calling this tool generates the corresponding edit/create/delete form, " +
            "wires up the Create, Edit (Open), and Delete link-target actions automatically, " +
            "and adds the list transaction to the application's left navigation menu. " +
            "Call AFTER create_transaction_from_table or create_hierarchy_from_tables " +
            "when the resulting transaction is a List type. " +
            "If the List is EntityInfo_*, the Edit form is ALSO pathAPeerForbidden — never put Call API / Data Transfer Path A on it. " +
            "Returns the new MasterDetail TransactionId and FormId on success. " +
            "NOTE: The nav menu entry is created automatically — do NOT call create_search_view separately for this transaction.")]
        public string CreateListEditForm(
            [AgentParam("TransactionId of the existing List-type transaction to add an edit form to.", isRequired: true)]
            int listTransactionId)
        {
            try
            {
                var result = AppTransactionBL.CreateDefaultMasterDetailTransaction(listTransactionId, false);

                if (result == null)
                    return JsonConvert.SerializeObject(new { IsSuccess = false, Error = "Null result from BL" });

                if (result.Object == null)
                {
                    var messages = result.ValidationResult?.Items?
                        .Select(i => i.Message).ToList();
                    var errorDetail = messages != null && messages.Count > 0
                        ? string.Join("; ", messages)
                        : "Edit form was not created";
                    return JsonConvert.SerializeObject(new { IsSuccess = false, Error = errorDetail });
                }

                // Auto-add the list transaction to the app navigation menu so it appears
                // in the left sidebar below any previously created nav entries (e.g. the
                // master-detail transaction whose search view is created first).
                // QuickGenerateTransactionDefaultSeachNavigation is idempotent — it skips
                // creation if a nav entry for this search already exists.
                string navNote = null;
                try
                {
                    var navResult = AppDatabaseViewBL.QuickGenerateTransactionDefaultSeachNavigation(listTransactionId);
                    navNote = navResult?.IsSuccessful == true ? "Nav menu entry created." : "Nav menu entry skipped (may already exist).";
                }
                catch
                {
                    navNote = "Nav menu entry could not be created — call create_search_view manually if needed.";
                }

                var editName = result.Object.TransactionName ?? "";
                var forbidden = editName.StartsWith("EntityInfo_", StringComparison.OrdinalIgnoreCase)
                                || editName.IndexOf("EntityInfo_dbo_", StringComparison.OrdinalIgnoreCase) >= 0;
                return JsonConvert.SerializeObject(new
                {
                    IsSuccess            = true,
                    EditTransactionId    = result.Object.Id,
                    EditTransactionName  = result.Object.TransactionName,
                    FormId               = result.Object.FormId,
                    ListTransactionId    = listTransactionId,
                    NavMenuNote          = navNote,
                    pathAPeerForbidden   = forbidden,
                    warning = forbidden
                        ? "EntityInfo_* Edit scaffold — browse/nav only. Path A peer must be a business Data Model (propose_schema / hierarchy / Material Product), not this Edit TX."
                        : null
                }, Formatting.Indented);
            }
            catch (Exception ex)
            {
                return JsonConvert.SerializeObject(new { IsSuccess = false, Error = ex.Message });
            }
        }
    }
}
