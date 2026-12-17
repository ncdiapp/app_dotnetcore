# TenantDB_WORKFLOW9 单 Entity 导入排查

日期：2026-12-16。仅查询数据库、保存的对话和服务端日志；未修改测试数据库配置或执行新的 PLM 导入。本文不包含 API 访问令牌。

## 检查范围与当前状态

- Workflow：2267，`Import PLM PaymentType`；Import Task：72，Type 71。
- API Operation：20，`PLM_GetEntitySnapshot`；Import Setting：21，`PLM_GetEntitySnapshot_ImportSetting`。
- Workflow 会话：`workflow-config:15810:2267:editor:workflow:2267`，19 条消息。
- Import 会话：`09ea8ce9-7bbb-4eb7-b49a-1c4af97a95db`，32 条消息。
- 同时查看 Workflow Management 源会话，以及 2026-12-16 服务端 AgentLoop 日志。
- 当前 API 和 Import Setting 请求参数均为 `entityId=4`。
- 保存的真实响应：`EntityId=4`、`EntityCode=ProductType`、`KeyColumn=ProductType_Id`；ColumnList 也将 `ProductType_Id` 标记为 `IsKeyColumn=true`。
- 当前 Setting 21 仅 DataList 节点 CreateTable；映射表名 ProductType，TablePrefix 为 `PLM_`；逻辑键为 ProductType_Id。
- 实际表 `dbo.PLM____ProductType` 当前 20 行。查询 sys.indexes/sys.index_columns 未发现该表的主键或唯一索引。导入映射的逻辑键与 SQL 主键约束需分别验收。
- Workflow 2267 未开启 Iteration；Task 72 已绑定 Setting 21。

以上是当前状态，不代表上述配置均由 Agent 完成。对话中的人工修正、编辑器操作与 Agent 后续工具读回必须区分。

## 已证实的问题

### 1. handoff 丢失原始需求尾部

UniversalAgentWorkflowBL.AddUserRequestLine 先将用户整条输入压成一行并截至 450 字符；BuildEvidence 又优先将这条较短文本选为 GoalVerbatim。BuildOriginalUserRequestBlock 继续限制为 600/500 字符，却标注为“verbatim — keep ALL steps”。

本次源会话确实包含完整输入，Import 会话首条“Original user request”却在 API 介绍附近结束。位于输入最后的 EntityId=4、DataList、按 EntityCode 命名、ColumnList 主键规则未完整传过去。模型生成的 handoffSummary 保留了部分表名约束，但不能替代完整原文。

相关代码：`APP.BL/AIAgent/GenericAgent/UniversalAgentWorkflowBL.cs`，BuildEvidence、AddUserRequestLine、BuildOriginalUserRequestBlock。

### 2. 真实请求发送了未替换的占位符

Import 会话首次创建 API 20 时，api_cfg_upsert_api 接收 `entityId={entityid}`。api_cfg_capture_sample 的 requestInfo 证明实际请求仍包含该占位符，返回错误 `entityId is required.`。不是仅展示文本未替换。

后来出现用户消息“replace the {entityid} with the real entityid, which is 4, i have fixed it”。后续采样才成功。入口已有目标值，系统应保留并用于请求，不应依赖用户再次手动替换。

### 3. 推荐映射路径自动套用全量方案

Import 会话第 20、22 条消息的工具结果含 `autoApplied=true`、`mappingPlan=plan_full`、`patchesApplied=24`。Root、DataList 及 Relations 等节点被纳入通用方案。

ProposeMapping 的主要偏好分支是 full/lean，不会从自然语言约束自动生成“只导入 DataList、其余忽略”的确定映射。ApiTableImportConfigPlugin.ProposeMapping 在 UI 选择后会自动应用推荐方案。随后 Agent 调用 `import_cfg_apply_mapping_patch(settingParameterId=21,confirmed=true)`，没有 patchesJson、tablePrefix 或明确映射内容；工具再次生成 full proposal。

因此，已经明确的节点、表名、键规则没有成为工具执行前后的强约束。用户选择通用推荐按钮，并不能证明其放弃初始约束。最后的 DataList-only 配置不能归因于 Agent 自修复。

相关代码：`ApiProvider/ImportSettingConfigBL.cs` 的 ProposeMapping；`Plugins/ApiTableImportConfigPlugin.cs` 的 ProposeMapping、ApplyMappingPatch。

### 4. 实际表名拼接规则不等于用户要求

当前规则是 `TablePrefix + "___" + MappingToTableName`。所以 `PLM_` 与 `ProductType` 组合为 `PLM____ProductType`。这不是前端显示问题，SQL 中实际就是该名称。

按用户强调的动态命名规则，本轮应由真实响应推导 `Plm_ProductType`。Payment Type/PaymentType 来自 Entity 3541 的示例。输入也曾直接写 `Plm_PaymentType` 和 PK Id，这与实际 Entity 4 的元数据存在冲突；Agent 应显式指出冲突，或按已明确优先级采用真实响应规则，不能默默混合。

相关代码：`APP.BL/Integration/TSql/TSqlGeneratorSettings.cs`；`ImportSettingConfigBL.ExpectedStagingTableNames`。

### 5. Iteration 提示来自校验误判

WorkflowConfigPlugin.TryGetParentApiParamNames 只取 API QueryParams/PathParams 的键名，不区分固定值和未解析占位符。AppendRestApiRequiredParamIssues 因而把已配置固定值 4 的 entityId 也视为必须做字段映射的参数，并在未映射时附带 `REST_IMPORT_DETAIL_WITHOUT_LOOP`。

本次 Workflow 没有开启循环。对话中的 Iteration 部分来自这条过宽警告和通用恢复提示，并不代表单 Entity 导入业务上需要循环。

### 6. 字面值 4 被当成字段 ID 4，校验仍通过

Agent 写入 `optionsJson.queryParamMappings={"entityId":"4"}`。数据库 Task 72 的 ActionAttribute 实际为 `QueryParamMappingList=[{"Key":"entityId","Value":4}]`。

该 Value 表示 TransactionFieldId；-1 才表示 LoopKey。数据库中字段 4 是 Transaction 2246 的 Description，不属于 Workflow 2267；2267 的字段为 730–747。

运行时 BuildApiParamDictionaryFromFieldMappings 会读取字段 4 的值；如果当前 Form 中没有该字段，不添加覆盖参数。因此当前导入可能仍靠 API 自身保存的固定值 4 工作，不能将其解释为 Task 正确映射了常量。

校验仅判断非零映射值，未验证字段归属和有效取值路径，故错误配置消除了警告。`valid=true` 不是需求验收通过。

### 7. handoff 停止和恢复问题

已证实：最后一次 Import 对话再次请求 returnToCaller，工具拒绝，理由是 Setting 21 已在 caller Workflow 中，要求新建 detail setting。紧接着日志仍记录 `terminate=true after=propose_specialist_handoff`，以空 FinalResponse 结束。SharedAgentEngine.LooksLikeStopAfterTool 仅凭工具名就停止，不检查返回是否成功。失败之后 Agent 没有机会继续处理。

另一个源码风险：SharedAgentChat 的 late-arriving autoContinue effect 只依赖 autoContinueMessage；若消息到达时 history 未 ready、旧 run 仍 running 或共享 genericAgentSvc 仍 polling，就直接 return。状态随后变为可运行，并不保证该 effect 重试。切换 APP Tab 导致 boot/remount 后，另一恢复路径再次检查并继续，与用户现象一致。

前一项有本次日志证明；后一项是源码支持的竞态解释，尚未通过浏览器现场复现确认是每次卡顿的唯一原因。

### 8. 最终总结未与真实结果核对

总结称 Entity 4 为 Payment Type，称主键 Id，而真实样本是 ProductType / ProductType_Id。表名不满足 Plm_ + clean(EntityCode)。Agent 将“绑定已保存、结构校验通过”当作任务完成，未将结果逐项与用户目标比较，也未区分人工修正与自身动作。

## 修复顺序与验收

1. 保留完整原始需求及后续更正；显示摘要与传给工具/下游 Agent 的执行要求分别管理，不能以截断摘要替代执行要求。
2. 区分 API 固定值、字段映射、LoopKey、未解析模板；检查字段属于当前执行上下文。固定参数无需触发 Loop 警告。
3. 给通用 Import Agent/工具传入明确的节点范围、目标表名、列和键约束。已有明确约束时，full/lean 默认方案不得覆盖；手动编辑后的配置不得因空补丁调用重新生成。
4. 提供精确物理表名表达能力，并在 Sync 前返回最终表名进行校验；不改变已有设置的默认三下划线规则。
5. handoff 失败继续当前 Agent 处理；成功 return 应幂等；前端续跑按会话隔离，并在恢复条件满足后可靠触发。
6. 完成检查读回真实 API 参数、样本身份、DataList 映射、物理表名、逻辑键/SQL 主键、行数和 Workflow 绑定。总结只陈述已验证的结果。

上述修复应是通用 API/Import/Agent 能力，不应为 PLM Snapshot 新建专属 Import Setting 类型。新增 Call AI Agent Action 负责后台调用和编排，本身不能纠正配置工具里的语义与校验缺陷。

建议验收用三个不同结构的实体（包括空 DataList、不同主键），先单个完成且无需人工修正，再做小批量，最后验证 1,000 个。
