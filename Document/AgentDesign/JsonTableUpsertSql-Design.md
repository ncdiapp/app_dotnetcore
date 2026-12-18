# 根据本地表结构和 JSON 生成 Upsert SQL

状态：代码已实现，V123 已纳入租户升级流程；本次未执行实际租户升级或部署。日期：2026-12-18。

## 统一名称与入口

| 入口 | 名称 |
| --- | --- |
| BL 方法 | `App.BL.TenantBusiness.AppTableDataSqlBL.GenerateTableUpsertQueryFromJsonArray` |
| Workflow / MasterDetail Command | `Generate Table Upsert SQL From Json Array`，ActionType **89** |
| Agent BuiltIn Tool | `generate_table_upsert_sql_from_json_array` |
| 已认证 POST API | `/webapi/TableDataSql/GenerateTableUpsertQueryFromJsonArray` |

这些入口调用同一个生成器，不依赖 PLM EntityMetaData、External DLL 或 ExternalMethodRegister。

```csharp
string sql = AppTableDataSqlBL.GenerateTableUpsertQueryFromJsonArray(
    "dbo.Customer",
    "[{\"CustomerId\":\"C001\",\"Name\":\"Updated\"}]");
```

业务输入只有表名和 JSON 数组文本，返回完整 SQL。两个参数的 BL/API 入口采用当前租户默认数据源；Command 从当前 Transaction.DataSourceFrom 取得数据源；Agent 使用服务器提供的 AgentToolContext.DataSourceId。调用者不能通过业务 JSON 自由传入连接字符串或其他租户身份。

内部详细结果为 `TableUpsertSqlResult(Sql, TableName, KeyColumns, SourceRowCount, SchemaFingerprint)`。`TableName` 是已限定 schema 的名称。SourceRowCount 是输入数量；执行生成 SQL 后才得到 InsertedCount / UpdatedCount。

## 数据语义

- 表必须已经存在；支持 `Table`（默认 dbo）、`schema.Table` 和括号限定名称。拒绝跨库名称、视图、临时表及任意 SQL。
- 根据 SQL Server 系统目录读取物理主键、精确类型、长度、precision/scale、collation、默认值和只读属性，支持复合主键。没有启用的物理 PK 时明确报 `TABLE_PRIMARY_KEY_REQUIRED`，不会猜测 Id。
- 更新只修改 JSON 对象提供的字段；省略字段保留原值；显式 null 设置 SQL NULL；不会删除记录。
- 新增时省略未提供的列，让数据库默认值生效。只有实际新增的行才需要补齐无默认值的必填列。
- 支持一个数组中各对象提供不同字段。普通 PK 的各分量必须提供且非 null。批内主键按 SQL 类型转换和目标 collation 比较后重复时，整个批次失败。
- 单列 identity PK：省略 ID 自动新增；提供 ID 只更新已有记录，找不到则报错。显式 null 不等于省略，不启用 IDENTITY_INSERT。其他 identity/复合 PK 组合明确拒绝。
- JSON 必须是对象数组；`[]` 返回零行 SQL。未知字段、重复属性、歧义列名、显式提交 computed/rowversion 等只读列均报错。JSON 字段名接受大小写不敏感匹配；目标表含仅大小写不同的列时拒绝生成。
- 返回的 SQL 从可执行语句开始，不添加首行注释；空数组直接返回 `SELECT 0 AS InsertedCount, 0 AS UpdatedCount;`。目标表不存在时明确报告表名，不再抛出空元数据 JSON 解析错误。
- 常见文本、整数、decimal/numeric、money、float/real、bit、GUID、date/time/datetime/datetime2/datetimeoffset 均使用真实类型。整数及 decimal 不经过 double；超精度、超范围、字符串超长或无法用目标 varchar 代码页表达时拒绝。部分校验发生在生成阶段，部分在 SQL 的写入前暂存阶段。
- 对象/数组值仅能保存到文本列，会序列化为 JSON 文本。binary、空间类型、sql_variant 等类型暂不支持写入；加密列、用户定义 SQL 类型和 temporal / memory-optimized / FileTable 表明确拒绝。
- datetime/date/datetime2 使用无时区 ISO 格式；datetimeoffset 要求显式偏移。超出目标时间精度的值不会静默舍入。

生成 SQL 使用 OPENJSON（要求 SQL Server 2016+、数据库兼容级别至少 130）、UPDATE + INSERT、同一事务及匹配锁；外部已有事务时使用保存点，不提交调用方事务。结构变化或在错误数据库执行时会报错，要求重新生成。执行时仍可能触发外键、唯一约束、CHECK 和数据库触发器；失败会回滚自身事务，外部事务不可提交时由调用方回滚。

生成阶段只读取表结构。执行 SQL 是独立动作；直接执行 SQL 不会自动运行表单公式、BL 保存逻辑、审计或应用业务验证。身份验证采用现有租户会话机制；本功能没有另加业务行权限模型。

## Workflow / Transaction 配置

选择 Command Type **Generate Table Upsert SQL From Json Array**，配置两个输入和一个输出：

```json
{
  "TableNameInput": { "Source": "constant", "Value": "dbo.Customer" },
  "JsonArrayInput": { "Source": "field", "FieldId": 123 },
  "ResultFieldId": 456
}
```

配置保存在 `ActionAttribute.TableUpsertSql`。示例 ID 需要换成实际字段 ID。

输入来源均支持 `constant`、当前 master/sibling 的 `field`、当前循环的 `iterationKey`。后者显式读取 BatchCommandIterationRecordKey，不做 [LOOPKEY] 替换。

输出选择当前 master/sibling 的可编辑文本字段，推荐 NVARCHAR(MAX) 对应的 Memo。输出不能与任一输入字段重叠，也不能是 PK、只读或数据获取字段；已配置长度不足会报错并保留旧值。第一版不提供 ListEdit 命令，也不自动逐行处理明细网格；逐行调用需要外层循环。

`DataRetrieveType=1` 表示普通本地表字段（RelationalTable），允许作为输出；null/0 兼容旧配置，2/3/4 表示外部映射或查询来源，拒绝作为输出。已修正早期将所有非零值都误判为不可写的前后端校验；错误会列出输出字段 ID、数据库字段名及具体不合格属性。此修复无需修改字段的 DataRetrieveType。

成功后结果进入表单 DTO 并标记 dirty。若需要持久保存，后接 Save；若需要导入，后接独立 Execute SQL，并用现有字段 token 完整引用输出字段。

```text
API / 数据准备 -> JSON 字段 A
              -> Generate Table Upsert SQL From Json Array（表名 + A -> SQL 字段 B）
              -> Save（保存脚本时）
              -> Execute SQL（实际导入时）
```

Workflow 配置 Agent 的 add_task / workflow_config_one_task 支持 `tableUpsertSql`；预览、校验和实际保存都传递这三个绑定。

## API 与 Agent

API 使用现有会话认证，POST body：

```json
{
  "tableName": "dbo.Customer",
  "jsonArray": "[{\"CustomerId\":\"C001\",\"Name\":\"Updated\"}]"
}
```

API 成功返回 `{ "ok": true, "sql": "..." }`；输入/数据库错误返回 HTTP 400 和 `{ "ok": false, "error": "..." }`。

Agent Tool 使用相同的两个参数，返回 `ok/sql/table/keyColumns/sourceRowCount/schemaFingerprint` 或结构化错误。SQL 由确定性 C# 代码生成，不调用 LLM；但发送给 Agent 的输入 JSON 和完整输出 SQL 仍会占用工具上下文，不能承诺零 Token。受控数据引用/SQL 产物引用留待后续扩展。

工具注册、目录同步和固定 Agent 分配已纳入升级脚本：

`AppAI.Web/Migrations/V123__Table_Upsert_SQL_From_Json_Array_xhu.sql`

发布时脚本随 Migrations 复制，由现有 AppTenantMigrationRunnerBL 在正常租户升级时执行并记录版本；不再需要独立 Seed。工具位于专用 `platform-table-data-sql` Library，升级为库中已存在的以下三个 Agent 建立订阅，并补充使用说明：

- `app-builder`
- `app-workflow-configurator`
- `app-import-configurator`

其他 Agent 不因订阅通用 `platform-database` 而获得此工具。脚本兼容此前已执行独立 Seed 的环境：清除通用库中这个工具的旧注册，保留其他工具和订阅。重复执行不会重复增加订阅或提示词。升级后新开 Agent 会话加载；已有自定义工具排除配置仍按平台规则生效。

## 关键代码

- `APP.BL/TenantBusiness/AppTableDataSqlBL.cs`：公共 BL 入口、物理结构读取。
- `APP.BL/TenantBusiness/TableUpsertSqlGenerator.cs`：纯 SQL 生成器。
- `APP.BL/TenantBusiness/AppTableUpsertSqlCommandBL.cs`：字段绑定和输出赋值。
- `APP.Components.Dto/UserDefine/AppTrans/CommandTableUpsertSqlSettingDto.cs`：配置与校验。
- `AppReact/src/components/transaction/ApplicationFormBuilder/CommandEditorPart/TableUpsertSqlSection.tsx`：配置面板。
- `APP.BL/AIAgent/GenericAgent/Plugins/TableDataSqlPlugin.cs`：Agent BuiltIn 包装。
- `AppAI.Web/Controllers/TableDataSqlController.cs`：API。

## 验证结果

- 2026-12-18：上述后端功能测试、升级测试及显式启用的 PLM 只读审计合计 34 项通过；Release 编译通过。真实租户审计及已保存 SQL 首行注释清理详见 [PLM Workflow 审计报告](../Diagnostics/PlmEntityWorkflowAudit-2026-12-18.md)。
- 新功能后端 31 项测试通过，包含真实 SQL Server tempdb 隔离测试：长中文、单引号、decimal(38,8)、重跑、缺失/null、默认值、复合 PK、collation 重复键、varchar 编码/长度、日期/时间/GUID、identity、必填字段、回滚、外部事务、schema 漂移、Workflow 预览到实际保存链路，以及 DataRetrieveType=null/0/1 允许输出、2/3/4 拒绝并保留原值。
- 前端相关 2 个测试套件共 13 项通过；TypeScript `tsc --noEmit` 通过。
- Web Release 编译通过，0 warning / 0 error。
- V123 升级测试 2 项通过：首次安装及兼容旧 Seed 的环境均在隔离临时表上执行两次，验证工具/目录各一行、仅三个目标 Agent 获得订阅、提示词不重复、其他工具及订阅保留。已确认升级脚本复制到 Release 输出的 Migrations 目录。
- 完整 WorkflowConfig 回归首次运行 183 项：177 通过、6 失败。失败为：PromptAiLlmTests.One_request_expands_current_values_once_and_returns_reply_unchanged；WorkflowChangeSetTests.Invalid_operations_are_rejected_with_reason（A b key）；Add_task_71_refuses_missing_or_non_import_setting；Publish_to_menu_previews_the_menu_and_refuses_moving_application；WorkflowContractCatalogTests.Every_agent_visible_section_fits_the_tool_result_cap；ImportPaths_section_distinguishes_PathA_form_enrichment_from_PathB_pure_import。前四项对应未修改的既有行为；后两项提示 traps 段落超过测试的 6000 字符限制，本次未扩展处理这一既有目录问题。
- 没有运行租户业务表导入，没有部署/重启应用，也没有执行实际租户升级。SQL 集成测试只在 tempdb 创建唯一命名测试表或会话临时表，测试结束后删除。

复现后端测试：设置 `PLM_SQL_VALIDATION_CONFIG` 为本地 `AppAI.Web/appsettings.json` 的绝对路径，再运行 `dotnet test APP.BL.Tests/APP.BL.Tests.csproj --filter FullyQualifiedName~TableUpsertSqlFromJsonArrayTests`。未设置变量时，两项 SQL Server 测试不访问数据库，仅其余测试执行。
