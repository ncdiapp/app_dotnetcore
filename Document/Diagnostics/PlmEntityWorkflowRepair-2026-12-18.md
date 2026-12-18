# PLM Workflow 修复与验证

数据库：`TenantDB_WORKFLOW10`；日期：2026-12-18。修复前的问题见 [审计报告](PlmEntityWorkflowAudit-2026-12-18.md)。

## 已应用的修复

- 保留现有 Plm_Brand、Plm_ComponentType；将 3804 的目标改为 `Plm_Brand__Entity_3804`，3806 改为 `Plm_ComponentType__Entity_3806`，并建立对应表。未修改来源 EntityCode 或 API JSON。
- 新建 12 张表：2 张撞名实体新表、3506/3834 的 2 张关系表，以及没有独立实体记录的 8 张系统关系表。
- 为 16 张已有关系表补齐复合主键，修复前检查空值、重复键、数据长度。保留原有数值类型及文本 collation，对无界文本键设置安全长度；原有 859 行关系数据保留。
- 重新生成并保存全部 **443 行 QueryCreateTable / QueryInsertData**；每一行包含自身及其全部直接 Relations。Association 从匹配自身 RelationEntityId 的 MappingData 取数。
- 更新 PLM 专用生成器：优先读取本地 ImportToTableName，关系引用也使用对应本地目标；系统别名缺少主键标记时，从真实物理主键补足，禁止猜测 Id。返回 SQL 没有首行注释。
- 4.4B 调用的 transaction 2255 / command 32 改为 External Method MasterDetail（38），绑定 GenerateOnePlmEntityInsertDataQuery（注册 ID 2）；随后原有 Save 命令继续保存结果。未配置的孤立 command 31 也补成合法的 GenerateAll 调用。
- 通用 GenerateTableUpsertQueryFromJsonArray 的两个输入契约保持不变。PLM 特有的 Relations 解析由 PLM 方法完成。

4.4A 的 GenerateAllPlmEntityInsertDataQuery 同样复用更新后的生成器，因此两种入口都遵守目标表覆盖和关系解析规则。

旧的 transaction 2246 建表 Workflow 使用 WorkflowAutomation 的 UserDefined 字段，不是实体表单，未将它强行切换到实体表单专用方法。当前实际表结构和所有已保存建表 SQL 已修复；此旧 Workflow 的 LLM 任务仍保留，后续新实体建表应使用包含 EntityMetaData / QueryCreateTable 的 PLM 专用入口，避免旧 LLM 再生成不完整草稿。

## 验证证据

| 检查 | 结果 |
| --- | --- |
| 实体数 / 有导入 SQL / 可重新生成 / 保存内容匹配 | 443 / 443 / 443 / 443 |
| 建表 SQL 保存内容匹配 | 443 / 443 |
| SQL 首行注释 | 0 |
| 源数据与物理结构校验 | 443 行通过 |
| 实际试执行生成的导入 SQL | 443 条全部成功 |
| 全批次之后核对源主键 | 42,276 条来源记录检查通过，包含多处重复携带的关系副本，不能当作独立新增行数 |
| 试写数据 | 在保存点内执行，核对后全部回滚 |
| 修复后再运行只读修复计划 | Changes=[]，无剩余结构/表名修复项 |
| 后端相关测试 | 67 项通过 |
| 原问题实际 PluginEntry 调用 | 1、3506、3673、3804、3806、188 均通过，输出匹配数据库 |
| Web / External DLL Release 编译 | 均为 0 warning、0 error |

结构、配置、SQL 文本修复已提交。正式业务数据导入没有随试运行提交；使用既有 **4.5 Execute All Entity Table Insert Query** 执行正式导入。

本地开发后端已替换 APP.BL.dll 和 ExternalDllRepository/APP.TechPack.dll 并重启，HTTP `/appai/health` 返回 200 / Healthy。刷新已打开的配置页面，让界面重新读取命令类型和名称。

## 可复现工具与备份

- [修复工具说明](../../tools/PlmWorkflowRepair/README.md)。默认只读计划，显式 --apply 才修改数据库；--validate-imports 在事务内试执行后回滚试写数据。
- [结构修复清单 JSON](PlmEntityWorkflowRepair-2026-12-18.json)，只含表名和统计，不含业务行值。
- 完整修复前快照位于本机 `%TEMP%/plm-workflow-repair-applied.json.before.json`，包含实体暂存数据及受影响命令配置，请按租户数据保管。
- 后端旧 DLL 位于本机 `%TEMP%/plm-backend-backup-20261218-171120`。
- 机器可读审计结果位于本机 `%TEMP%/plm-entity-workflow-audit-after-repair.json`。

目前 API 数据、已有物理表内容及升级后的 Workflow 配置均保留；没有清空或重建已有业务表。
