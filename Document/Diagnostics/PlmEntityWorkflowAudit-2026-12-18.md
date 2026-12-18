# PLM Workflow 结果检查

状态更新：以下为修复前的检查记录。问题已处理，结果见 [修复与验证记录](PlmEntityWorkflowRepair-2026-12-18.md)。

检查时间：2026-12-18；数据库：`TenantDB_WORKFLOW10`；源表：`dbo.PlmImportQuery_EntityTable`。

## 结论

结果还不完整。共 443 个实体，443 行都有建表 SQL，423 行有导入 SQL。423 条已保存导入 SQL 与当前生成器重新生成的结果一致，但其中 20 条关系实体 SQL 输入是空数组，实际只返回零行计数。

| 类别 | 实体数 | 结果 |
| --- | ---: | --- |
| 普通实体 | 403 | 通过当前结构、字段、主键重复及生成结果检查；364 个非空数据数组、39 个空数组 |
| 普通实体名称冲突 | 2 | 数据字段与撞名后共用的物理表不符，生成失败 |
| Association 空操作 | 20 | EntityDataCollection=[]，遗漏自身 Relations.MappingData 中的 1,417 条映射 |
| Association 无主键 | 16 | 物理表缺少 PK，生成失败；自身 MappingData 合计 859 条 |
| Association 缺表 | 2 | 物理表不存在，生成失败；目前自身 MappingData 均为空 |

此外，普通实体的 Relations 中还有 **8 类没有独立 Association 行的系统关系**；其中 6 类非空，按关系名称去重合计 **748 条映射**。只循环实体表并读取 EntityDataCollection 不会覆盖这些关系。

逐项清单见 [40 个问题实体 CSV](PlmEntityWorkflowAudit-2026-12-18-issues.csv)。CSV 的 MappingRows 只统计该 Association 自身的关系，避免重复计算其他实体中携带的关系副本。

## 两组名称冲突

443 行 ImportToTableName 均符合现有 Skill 命名规则，但清除标点的规则不能保证名称唯一。

| 共用目标表 | EntityId / EntityCode | 具体冲突 |
| --- | --- | --- |
| Plm_Brand | 3802 / Brand.；3804 / Brand | 物理表对应 3802，含 Brand Code、Brand Name 等列；3804 的 12 行包含 Brand 列，物理表没有该列 |
| Plm_ComponentType | 3720 / Component Type；3806 / Component Type. | 物理表对应 3720，含 Fabric Type；3806 的 58 行需要 Component Code、Component Type 列 |

总共发现 12 组共用表名，其中其余 10 组为 SystemTable 别名共用物理表。本次对共享来源主键的共同字段比较，未发现值冲突；这并不替代后续实际导入验证。

## 关系数据的问题

当前通用方法的两个输入是本地表名和 JSON 数组。配置把 EntityDataCollection 传给方法，因此 Association 的 [] 会生成合法的零行 SQL。真实数据需要从 EntityMetaData.Relations 中找到 RelationEntityId 等于当前 EntityId 的项，再读取 MappingData。

16 个无主键的关系实体：3519、3537、3650、3652、3666、3672、3673、3686、3716、3718、3731、3816、3820、3823、3825、3838。通用生成器要求真实物理主键，以确定哪些行更新、哪些行新增。

两个缺失的表：

- 3506：Plm_Relation_StyleClassification_StyleType。现有建表文本中的 CREATE TABLE 被包在注释中，属于占位内容。
- 3834：Plm_Relation_ProductType_ComponentTypesTest。现有文本因缺少列定义而 RAISERROR，没有有效建表语句。

这些旧建表文本没有完整利用 ColumnList 为空时的 Relations.MappingEntities。关系表应从关系映射定义确定列与复合键，并验证长度、可空性和既有数据后修正结构。

没有独立实体行的 8 类系统关系，按关系名称去重后的数据量如下：

| 关系 | 映射条数 |
| --- | ---: |
| Relation_CompanyDivision_ProductClass | 8 |
| Relation_ProductClass_ProductType | 140 |
| Relation_ProductClass_ProductClassGroup | 35 |
| Relation_SellingPeriod_Collection | 0 |
| Relation_SellingPeriod_Collection_Group | 0 |
| Relation_Dimension_DimentionDetail | 11 |
| Relation_SizeRun_SizeRunDetail | 156 |
| Relation_PDMSecurityGroup_PDMUser | 398 |

这里确认的是当前脚本未覆盖这些映射，未据此断言这些系统关系的物理表不存在。

## 建议修复顺序

1. 为两组撞名实体确定不同目标表名，并同步建表及导入配置。现有 Skill 规则需要增加明确的冲突处理规则，不能直接靠去除标点保证唯一。
2. 按 Relations.MappingEntities / MappingData 补齐关系表结构，修复 16 个缺主键的表及 2 个缺失表；对已有表先检查实际数据再进行结构修改。
3. 在 PLM 数据准备层分流：普通实体使用 EntityDataCollection；Association 使用自身 Relations.MappingData；没有独立实体行的系统关系按关系身份去重后单独处理。
4. 重新生成并保存 SQL，确认无错误后再执行导入。已有 PLM 专用 GenerateOnePlmEntityInsertDataQuery 已有关系解析逻辑，可作为适配层参考；通用表名+JSON 方法保持通用输入契约。

## 本次已完成的修改与验证范围

- 通用 SQL 生成器不再添加首行注释；空数组输出也直接从 SELECT 开始。
- 已清理真实数据库中 423 条 QueryInsertData 的已知固定首行注释。事务内逐行比较正文 SHA-256 后提交，正文未变；清理后 423 条仍全部匹配当前生成结果，首行注释剩余 0 条。未修改 QueryCreateTable 或物理业务表。
- 清理清单保存在本机临时目录的 plm-query-header-cleanup-manifest.json，记录 EntityId、移除的前缀和前后正文哈希。
- 423 个可生成批次的源主键按 SQL 类型与目标 collation 检查，重复主键组为 0。
- 后端功能、升级及只读审计共 34 项测试通过；Web Release 编译通过，0 警告、0 错误。
- 本次没有执行生成的导入 SQL，没有修改目标表结构，没有部署或重启应用。上述通过项指保存脚本、源 JSON 和当前物理结构检查通过，不代表已经核验实际导入后的所有目标行、触发器及约束行为。

可复现审计位于 `APP.BL.Tests/WorkflowConfig/PlmEntityWorkflowAuditTests.cs`。仅显式设置 PLM_SQL_VALIDATION_CONFIG、PLM_ENTITY_AUDIT_DATABASE、PLM_ENTITY_AUDIT_OUTPUT 后访问数据库；业务查询只读，不执行生成的 SQL。机器可读审计结果位于本机临时目录 plm-entity-workflow-audit.json。
